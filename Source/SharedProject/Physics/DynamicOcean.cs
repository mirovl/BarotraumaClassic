using System;
using System.Globalization;
using System.Linq;
using System.Text;
using Barotrauma;
using Barotrauma.Plugins;
using BarotraumaLegacyRestoration.Configuration;
using BarotraumaLegacyRestoration.Core;
using FarseerPhysics;
using FarseerPhysics.Dynamics;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace BarotraumaLegacyRestoration.PhysicsFoundation;

internal static class DynamicOcean
{
    private static OceanField? field;
    private static double seconds;
    internal static Vector2 HullForce {get; private set;}
    internal static float HullTorque {get; private set;}
    internal static bool Active => GameMain.NetworkMember==null && Level.Loaded!=null &&
        LegacyConfig.OceanSetting?.Value==true && GameMain.GameSession?.IsRunning==true;
    private static uint? forced, last;
    internal static uint? OceanSeed=>field?.Seed;
    internal static double Seconds=>seconds;
    internal static bool Overlay {get;private set;}
    internal static readonly Vector2[] ForcePoints=new Vector2[6];
    private static uint NewSeed(Level level)
    {
        if(forced.HasValue)return forced.Value;
        if(!LegacyConfig.OceanRandomized){
            uint h=2166136261;
            foreach(char c in level.Seed+"|"+level.LevelData.Biome?.Identifier.Value)
                h=unchecked((h^c)*16777619);
            return h;
        }
        uint seed;
        do{ seed=(uint)System.Random.Shared.NextInt64(1L<<32); }while(seed==last);
        return seed;
    }
    private static void EnsureField()
    {
        if(field?.Level==Level.Loaded)return;
        var seed=NewSeed(Level.Loaded);
        bool usedOverride=forced.HasValue;
        field=new OceanField(Level.Loaded,seed);seconds=0;last=seed;
        // Consume the console override only after the level owns a valid field.
        forced=null;
        LegacyLogger.Info($"Dynamic Ocean · level={Level.Loaded.Seed} ocean={seed} forced={usedOverride}");
    }
#if CLIENT
    // Draw only. No particle, GPU allocation or simulation mutation in the HUD.
    private static readonly Vector2[] specks=new Vector2[48];
    private static double paintTime=-1;
    internal static void Draw(Microsoft.Xna.Framework.Graphics.SpriteBatch batch,Character viewer,Camera camera)
    {
        if(!Active||field==null||viewer!=Character.Controlled)return;
        if(Overlay){
            for(int y=1;y<14;y++)for(int x=1;x<22;x++){
                var a=new Vector2(GameMain.GraphicsWidth*x/22f,GameMain.GraphicsHeight*y/14f);
                var w=camera.ScreenToWorld(a);
                var v=field.Read(w,seconds,out var mix);
                v.Y=-v.Y;
                float speed=v.Length();
                if(speed<.04f){
                    if(!field.Level.IsPositionInsideWall(w))GUI.DrawLine(batch,a-Vector2.UnitX,a+Vector2.UnitX,Color.Gray,width:2);
                    continue;
                }
                var d=v/speed;var n=new Vector2(-d.Y,d.X);
                var b=a+d*(3+Math.Min(40,speed*12));
                var color=Color.Lerp(Color.LightBlue,Color.OrangeRed,Math.Min(1,speed*.3f+mix));
                GUI.DrawLine(batch,a,b,color,width:2);
                GUI.DrawLine(batch,b,b-d*4+n*3,color,width:2);
                GUI.DrawLine(batch,b,b-d*4-n*3,color,width:2);
            }
            if(HullForce!=Vector2.Zero || HullTorque!=0)
            foreach(var point in ForcePoints){
                var pos=camera.WorldToScreen(point);
                GUI.DrawLine(batch,pos-Vector2.UnitX*6,pos+Vector2.UnitX*6,Color.Lime,width:2);
                GUI.DrawLine(batch,pos-Vector2.UnitY*6,pos+Vector2.UnitY*6,Color.Lime,width:2);
            }
        }
        if(!LegacyConfig.OceanVisual || viewer.Submarine!=null || viewer.CurrentHull!=null || !viewer.InWater)return;
        // An exterior diver sees a small, local cloud. Recycle invisibly outside the fade radius.
        var centre=viewer.WorldPosition;
        float dt=(float)(seconds-paintTime);
        bool reset=paintTime<0 || dt<0 || dt>.5f;
        paintTime=seconds;
        for(int i=0;i<specks.Length;i++){
            ref var w=ref specks[i];
            if(reset || Vector2.DistanceSquared(w,centre)>360000){
                float a=i*2.4f+(float)(seconds*.12);
                w=centre+new Vector2(MathF.Cos(a),MathF.Sin(a))*(reset?70+11*i:580);
            }
            var flow=field.Sample(w,seconds);
            if(!reset)w+=ConvertUnits.ToDisplayUnits(flow)*dt;
            float fade=Math.Clamp(1-Vector2.Distance(w,centre)/540,0,1);
            if(fade<=0 || flow.LengthSquared()<.01f || Hull.FindHull(w)!=null)continue;
            var p=camera.WorldToScreen(w);
            GUI.DrawLine(batch,p,p+new Vector2(flow.X,-flow.Y)*1.8f,Color.LightSteelBlue*(.28f*fade),width:1);
        }
    }
#endif
    // Instruments and the hull see the field even when environmental forces are off.
    // Outside bodies, rope drag and the diver's effort must use the same policy.
    internal static Vector2 EnvironmentalFlow(Vector2 world)
        => LegacyConfig.OceanEnvironment ? Flow(world) : Vector2.Zero;

    internal static Vector2 Flow(Vector2 world)
    {
        if(!Active)return Vector2.Zero;
        EnsureField();return field!.Sample(world,seconds);
    }
    internal static void Clear(){
#if CLIENT
        paintTime=-1;
#endif
        Overlay=false;field=null;seconds=0;HullForce=Vector2.Zero;HullTorque=0;}
    internal static void Register() => Services.DebugConsole.RegisterCommand("legacy_ocean","legacy_ocean status | map | seed <uint32|auto> | overlay <on|off>",
        CommandFlags.DoNotRelayToServer,args=>Services.DebugConsole.NewMessage(Describe(args),Color.LightBlue));
    private static string Describe(string[] args)
    {
        if(args.Length==2 && args[0]=="seed"){
            if(args[1]=="auto")forced=null;
            else if(uint.TryParse(args[1],NumberStyles.None,CultureInfo.InvariantCulture,out var seed))forced=seed;
            else return "Expected uint32 or auto.";
            return "Next level only · "+(forced?.ToString()??"configured mode");
        }
        if(args.Length==2 && args[0]=="overlay"){
            Overlay=args[1]=="on";
            return "Ocean vectors · "+Overlay;
        }
        if(!Active)return "Dynamic Ocean inactive. Requires an enabled single-player level.";
        var sub=Submarine.MainSub;
        var centre=Character.Controlled?.WorldPosition??sub?.WorldPosition??Vector2.Zero;
        if(args.Length==1 && args[0]=="map")
        {
            var sb=new StringBuilder("Ocean vectors (world m/s). North at top. Cells spaced 10 m; centre = observer.\n");
            for(int y=2;y>=-2;y--){
                for(int x=-2;x<=2;x++){
                    var v=Flow(centre+ConvertUnits.ToDisplayUnits(new Vector2(10*x,10*y)));
                    string dir=v.Length()<.04?"·":new[]{"E","NE","N","NW","W","SW","S","SE"}[((int)MathF.Round(MathF.Atan2(v.Y,v.X)*4/MathF.PI)+8)%8];
                    sb.AppendFormat(CultureInfo.InvariantCulture,"{0,2} {1:0.0}  ",dir,v.Length());
                }
                sb.AppendLine();
            }
            return sb.ToString();
        }
        var speed=Flow(centre);
        return FormattableString.Invariant($"Dynamic Ocean · {Level.Loaded.Seed} · ocean {OceanSeed} t={seconds:F2}s · vx {speed.X:F2}, vy {speed.Y:F2} m/s · hull force ({HullForce.X:F1}, {HullForce.Y:F1}) N · moment {HullTorque:F1} N·m · {HullRoll.LevelStatus()}");
    }

    [HarmonyPatch(typeof(World),nameof(World.Step),typeof(float))]
    private static class Clock
    {
        private static void Prefix(World __instance,float __0)
        {
            if(__instance!=GameMain.World || !Active)return;
            EnsureField();seconds+=__0;
        }
    }
    [HarmonyPatch(typeof(Level),nameof(Level.Remove))]
    private static class Unload
    {
        private static void Prefix(Level __instance){if(field?.Level==__instance)Clear();}
    }

    private static float SignedSquare(float v)=>v*Math.Abs(v);
    private static Vector2 Drag(Vector2 velocity)=>new(.01f*SignedSquare(velocity.X),.05f*SignedSquare(velocity.Y));
    private static Vector2 Bound(Vector2 delta,float max)
    {
        float sq=delta.LengthSquared();
        if(!float.IsFinite(sq))return Vector2.Zero;
        return sq>max*max?delta*(max/MathF.Sqrt(sq)):delta;
    }

    [HarmonyPatch(typeof(SubmarineBody),nameof(SubmarineBody.Update))]
    private static class VesselDrag
    {
        private static void Postfix(SubmarineBody __instance)
        {
            Submarine sub=__instance.Submarine;
            if (sub==Submarine.MainSub && GameMain.NetworkMember==null && GameMain.GameSession?.IsRunning==true
                && sub.Info.IsPlayer && !sub.DockedTo.Any() && __instance.Body.BodyType==BodyType.Dynamic)
                HullRoll.PrepareOcean(sub);
            if(!Active)return;
            var body=__instance.Body.FarseerBody;
            if(sub==Submarine.MainSub){HullForce=Vector2.Zero;HullTorque=0;}
            if(!sub.Info.IsPlayer || sub.DockedTo.Any() || !body.Enabled || body.BodyType!=BodyType.Dynamic)return;
            var centre=body.LocalCenter;
            var size=ConvertUnits.ToSimUnits(new Vector2(__instance.Borders.Width,__instance.Borders.Height));
            Vector2 sum=Vector2.Zero;
            float moment=0;
            bool levelling = HullRoll.IsLevelling && HullRoll.Vessel==sub;
            // Each pair straddles the native centre of mass. Uniform force on a resting hull cancels moment.
            for(int y=-1;y<=1;y+=2)for(int x=-1;x<=1;x++)
            {
                var point=body.GetWorldPoint(centre+size*new Vector2(x*.34f,y*.32f));
                if(sub==Submarine.MainSub)ForcePoints[(y+1)*3/2+x+1]=ConvertUnits.ToDisplayUnits(point);
                var water=Flow(ConvertUnits.ToDisplayUnits(point));
                var velocity=body.GetLinearVelocityFromWorldPoint(point);
                // The native Update already applied the centre drag for still water.
                var correction=Drag(water-velocity)+Drag(body.LinearVelocity);
                var force=Bound(correction,.95f)*(body.Mass/6);
                // The one-argument Farseer overload applies at the transform origin, which can be off-centre.
                body.ApplyForce(force, levelling ? body.WorldCenter : point);
                sum+=force;
                if(!body.FixedRotation && !levelling){
                    var arm=point-body.WorldCenter;
                    moment+=arm.X*force.Y-arm.Y*force.X;
                }
            }
            if(sub==Submarine.MainSub){HullForce=sum;HullTorque=moment;}
        }
    }

    [HarmonyPatch(typeof(PhysicsBody),nameof(PhysicsBody.ApplyWaterForces))]
    private static class SwimmerDrag
    {
        private static void Postfix(PhysicsBody __instance)
        {
            if(!Active || !LegacyConfig.OceanEnvironment || __instance.Submarine!=null)return;
            var character=__instance.UserData switch { Character c=>c, Limb l=>l.character, _=>null };
            if(character==null || character.Submarine!=null || character.CurrentHull!=null || character.Removed)return;
            var rb=__instance.FarseerBody;
            if(!rb.Enabled || rb.BodyType!=BodyType.Dynamic)return;
            var velocity=rb.LinearVelocity;
            var relative=Flow(ConvertUnits.ToDisplayUnits(rb.WorldCenter))-velocity;
            float area=4*Math.Max(__instance.Height+2*__instance.Radius,__instance.Height);
            var correction=(relative*relative.Length()+velocity*velocity.Length())*area;
            rb.ApplyForce(Bound(correction,rb.Mass*2));
        }
    }
    [HarmonyPatch(typeof(Item),"ApplyWaterForces")]
    private static class LooseItemDrag
    {
        private static void Postfix(Item __instance)
        {
            if(!Active || !LegacyConfig.OceanEnvironment || __instance.ParentInventory!=null || __instance.Submarine!=null || __instance.CurrentHull!=null)return;
            var p=__instance.body;
            if(p==null || !p.Enabled || p.BodyType!=BodyType.Dynamic || p.Density<=0 || p.FarseerBody.IsBullet)return;
            var rb=p.FarseerBody;
            var front=p.GetLocalFront();
            var velocity=rb.GetLinearVelocityFromLocalPoint(front);
            var relative=Flow(ConvertUnits.ToDisplayUnits(rb.WorldCenter))-velocity;
            var old=rb.LinearVelocity.LengthSquared()>.001f?velocity*velocity.Length():Vector2.Zero;
            var correction=(relative*relative.Length()+old)*(__instance.WaterDragCoefficient*p.Mass/p.Density*Physics.NeutralDensity);
            rb.ApplyForce(Bound(correction,p.Mass*2),rb.GetWorldPoint(-front*.01f));
        }
    }
}
