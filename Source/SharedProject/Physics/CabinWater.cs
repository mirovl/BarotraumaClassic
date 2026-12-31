#if CLIENT
using System;
using System.Collections.Generic;
using Barotrauma;
using Barotrauma.Items.Components;
using BarotraumaLegacyRestoration.Configuration;
using FarseerPhysics;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace BarotraumaLegacyRestoration.PhysicsFoundation;

internal sealed class CabinWater
{
    private static readonly Dictionary<Hull,CabinWater> Tanks=new();
    private const float Step=1f/30;
    private static float clock;
    private readonly Hull hull;
    internal readonly FreeSurface Surface = new();
    private float lastVolume;
    private Vector2 drift;
    private readonly Jet[] jets=new Jet[8];
    private struct Jet { internal int Id; internal Vector2 Point, Speed; internal float Lifetime; }
    internal static bool Enabled => EnvironmentBinding.Error==null && GameMain.NetworkMember==null && LegacyConfig.SpatialWaterSetting?.Value==true;
    internal static bool Eligible(Hull? h) => Enabled && h is { Removed:false, Volume:>0 } &&
        h.Submarine is { Removed:false } ship && ship.Info.Type==SubmarineType.Player;
    internal static Vector2 GravityUp(Hull h) => HullRoll.TryFrame(h.Submarine,out var frame)
        ? frame.InteriorVector(Vector2.UnitY) : Vector2.UnitY;

    private CabinWater(Hull h)
    {
        hull=h;
        lastVolume=h.WaterVolume;
        Surface.Advance(h.Size,lastVolume/h.Volume,GravityUp(h),0);
    }
    internal static CabinWater? Get(Hull? h)
    {
        if(!Eligible(h) || h!.WaterVolume<=0)return null;
        if(!Tanks.TryGetValue(h,out var tank))Tanks.Add(h,tank=new CabinWater(h));
        if(tank.lastVolume!=h.WaterVolume)
        {
            tank.lastVolume=h.WaterVolume;
            tank.Surface.Refill(h.Size,tank.lastVolume/h.Volume);
        }
        return tank;
    }
    internal static void Clear(){Tanks.Clear();clock=0;}
    internal static void Forget(Hull h)=>Tanks.Remove(h);
    internal float Depth(Vector2 local)=>new WetSeam(hull,Surface).Depth(local-hull.Position);

    // A filled room's roof is not a free surface. A swimmer straddling a hatch
    // remains submerged while the next cell (or the open ocean) is wet there.
    internal float SwimSurface(Vector2 p,float native)
    {
        float depth=Depth(p);
        var up=Surface.Up;
        float offset=up.Y>.5f?depth/up.Y:depth;
        float surface=p.Y+offset;
        if(depth>110 || depth < -160)return surface;
        foreach(var g in hull.ConnectedGaps)
        {
            if(g.Removed || g.Open<=.01f || g.Submarine!=hull.Submarine)continue;
            var r=g.Rect;
            var edge=p;
            if(g.IsHorizontal)
            {
                if(p.Y<r.Y-r.Height || p.Y>r.Y || Math.Abs(p.X-g.Position.X)>160)continue;
                edge.X=g.Position.X<hull.Position.X?hull.Rect.X:hull.Rect.Right;
            }
            else
            {
                if(p.X<r.X || p.X>r.Right || Math.Abs(p.Y-g.Position.Y)>160)continue;
                edge.Y=g.Position.Y<hull.Position.Y?hull.Rect.Y-hull.Rect.Height:hull.Rect.Y;
            }
            if(hull.WaterVolume<hull.Volume*.995f && Depth(edge)<-1)continue;
            if(!g.IsRoomToRoom)
            {
                if(g.ConnectedWall is {} wall)
                {
                    int section=wall.FindSectionIndex(g.Position);
                    if(section>=0 && !wall.SectionBodyDisabled(section))continue;
                }
                return Math.Max(surface,p.Y+160);
            }
            if(g.linkedTo.Count!=2 || (g.linkedTo[0]==hull?g.linkedTo[1]:g.linkedTo[0]) is not Hull other ||
               other.Submarine!=hull.Submarine || Get(other) is not {} next)continue;
            float head=next.Depth(edge);
            if(head<0)continue;
            if(!g.IsHorizontal && edge.Y>hull.Position.Y && up.Y>.5f)
            {
                surface=Math.Max(surface,edge.Y+head/Math.Max(.5f,next.Surface.Up.Y));
                if(other.WaterVolume>=other.Volume*.995f && hull.WaterVolume>=hull.Volume*.995f)
                    surface=Math.Max(surface,native);
            }
            else if(depth>=0 && up.Y<=.5f && head>=1)
                surface=Math.Max(surface,p.Y+Math.Min(110,head));
        }
        return surface;
    }
    internal static void Tick(float dt)
    {
        if(!Enabled){if(Tanks.Count>0)Clear();return;}
        clock+=Math.Min(.1f,dt);
        if(clock<Step)return;
        do
        {
            clock-=Step;
            foreach(var h in Hull.HullList)
            {
                if(h.WaterVolume<=0){Tanks.Remove(h);continue;}
                Get(h)?.Advance();
            }
        }while(clock>=Step);
    }
    private void Advance()
    {
        var up=GravityUp(hull)*9.81f;
        if(HullRoll.Owns(hull.Submarine) && HullRoll.Model(hull.Submarine) is {} d)
        {
            var r=ConvertUnits.ToSimUnits(hull.Position-hull.Submarine.HiddenSubPosition);
            float spin=hull.Submarine.PhysicsBody.AngularVelocity;
            up+=d.Acceleration+d.AngularAcceleration*new Vector2(-r.Y,r.X)-spin*spin*r;
        }
        var previous=Surface.Centroid;
        Surface.Advance(hull.Size,lastVolume/hull.Volume,up,Step);
        drift=Vector2.Lerp(drift,ConvertUnits.ToSimUnits(Surface.Centroid-previous)/Step,.3f);
        for(int i=0;i<jets.Length;i++)jets[i].Lifetime=Math.Max(0,jets[i].Lifetime-Step);
    }

    // Only observed volume changes at a real opening or pump inject momentum.
    internal void JetAt(int id,Vector2 point,Vector2 axis,float rate)
    {
        if(!float.IsFinite(rate) || rate<1 || axis.LengthSquared()<.01f)return;
        int slot=0;
        for(int i=0;i<jets.Length;i++)
        {
            if(jets[i].Id==id){slot=i;break;}
            if(jets[i].Lifetime<jets[slot].Lifetime)slot=i;
        }
        jets[slot]=new Jet{ Id=id,Point=point,Speed=Vector2.Normalize(axis)*Math.Min(6,MathF.Sqrt(rate)*.03f),Lifetime=.38f };
    }
    internal Vector2 Flow(Vector2 point)
    {
        var velocity=drift;
        foreach(var jet in jets)
        {
            if(jet.Lifetime<=0)continue;
            var arm=point-jet.Point;
            float weight=1/(1+arm.LengthSquared()/24000);
            velocity+=jet.Speed*(weight*jet.Lifetime/.38f);
        }
        return velocity;
    }
    internal void Push(PhysicsBody body,Vector2 point,float limit,bool swimmer=false)
    {
        if(Depth(point)<0 || !body.Enabled || body.Mass<=0)return;
        Vector2 flow=Flow(point);
        if(flow.LengthSquared()<.0001f)return;
        // The game already handles still-water drag. Blend only the moving-water part.
        // A swimmer already receives native still-water drag. Only entrain along
        // the jet, without adding a second brake across it or against its tail.
        float magnitude=flow.Length();
        var relative=flow-body.LinearVelocity;
        if(swimmer)
        {
            var axis=flow/magnitude;
            relative=axis*Math.Clamp(Vector2.Dot(relative,axis),0,2*magnitude);
        }
        var acceleration=relative*Math.Min(2f,magnitude*2);
        float speed=acceleration.Length();
        if(float.IsFinite(speed) && speed>0)
            body.ApplyForce(acceleration*(body.Mass*Math.Min(1,limit/speed)));
    }
}

[HarmonyPatch(typeof(Item),"IsInWater")]
internal static class WetItem
{
    private static bool Prefix(Item __instance,ref bool __result)
    {
        if(CabinWater.Get(__instance.CurrentHull) is not {} tank)return true;
        __result=tank.Depth(__instance.Position)>0;
        return false;
    }
}

[HarmonyPatch(typeof(Hull),nameof(Hull.ApplyFlowForces))]
internal static class WaterItemFlow
{
    private static bool Prefix(Hull __instance,Item item)
    {
        if(CabinWater.Get(__instance) is not {} tank)return true;
        if(item.ParentInventory==null && item.body!=null && item.GetComponent<Holdable>()?.Attached!=true)
            tank.Push(item.body,item.Position,6);
        return false;
    }
}

[HarmonyPatch(typeof(Ragdoll),"UpdateHullFlowForces")]
internal static class WaterSwimmerFlow
{
    private static bool Prefix(Ragdoll __instance,ref bool ___inWater)
    {
        if(CabinWater.Get(__instance.CurrentHull) is not {} tank)return true;
        var body=__instance.Collider;
        var point=ConvertUnits.ToDisplayUnits(body.SimPosition);
        if(tank.Surface.Up.Y<.95f || !Submarine.RectContains(__instance.CurrentHull.Rect,point,true))
            ___inWater=tank.SwimSurface(point,__instance.CurrentHull.Surface)>point.Y;
        if(!Submarine.RectContains(__instance.CurrentHull.Rect,point,true))return false;
        float response=1-Math.Clamp(__instance.Character.GetStatValue(StatTypes.FlowResistance),0,1);
        tank.Push(body,point,3*response,true);
        return false;
    }
}

[HarmonyPatch(typeof(Ragdoll),"GetWaterSurfaceAndCeilingY")]
internal static class SwimDepth
{
    private static void Postfix(Ragdoll __instance,ref (float WaterSurfaceY,float CeilingY) __result)
    {
        if(CabinWater.Get(__instance.CurrentHull) is not {} tank)return;
        var point=ConvertUnits.ToDisplayUnits(__instance.Collider.SimPosition);
        __result.WaterSurfaceY=tank.SwimSurface(point,__result.WaterSurfaceY);
    }
}

// Replace the three local Y comparisons, preserving native limb updates, splashes and breathing.
[HarmonyPatch(typeof(Ragdoll),nameof(Ragdoll.UpdateRagdoll))]
internal static class LimbWaterQueries
{
    private static float AtBody(Hull hull,Ragdoll ragdoll)
    {
        if(CabinWater.Get(hull) is not {} tank)return hull.Surface;
        var p=ConvertUnits.ToDisplayUnits(ragdoll.Collider.SimPosition);
        return tank.SwimSurface(p,hull.Surface);
    }
    private static float AtLimb(Hull hull,Limb limb) =>
        CabinWater.Get(hull) is {} tank ? limb.Position.Y+tank.Depth(limb.Position) : hull.Surface;

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var code=new List<CodeInstruction>(instructions);
        var reads=code.FindAll(i=>i.Calls(AccessTools.PropertyGetter(typeof(Hull),nameof(Hull.Surface))));
        int second=reads.Count==3?code.IndexOf(reads[1]):-1;
        if(second<4 || !code[second-3].Calls(AccessTools.PropertyGetter(typeof(Limb),nameof(Limb.Position))) ||
           !code[second-4].IsLdloc())
        {
            EnvironmentBinding.Error="Unexpected Ragdoll water checks. Spatial water disabled.";
            return code;
        }
        var limb=code[second-4];
        for(int i=2;i>=0;i--)
        {
            var read=reads[i];
            var arg=i==0?new CodeInstruction(System.Reflection.Emit.OpCodes.Ldarg_0):new CodeInstruction(limb.opcode,limb.operand);
            arg.MoveLabelsFrom(read);
            code.Insert(code.IndexOf(read),arg);
            read.opcode=System.Reflection.Emit.OpCodes.Call;
            read.operand=AccessTools.Method(typeof(LimbWaterQueries),i==0?nameof(AtBody):nameof(AtLimb));
        }
        return code;
    }
}

internal static class EnvironmentBinding
{
    internal static string? Error;
}

[HarmonyPatch(typeof(Pump),nameof(Pump.Update))]
internal static class WaterPump
{
    internal readonly record struct Intake(float Volume,bool Dry);
    private static void Prefix(Pump __instance,out Intake __state)
    {
        var item=__instance.Item;
        var h=item.CurrentHull;
        bool dry=CabinWater.Get(h) is {} tank && HullRoll.Owns(h.Submarine)
            && Math.Abs(MathHelper.WrapAngle(h.Submarine.PhysicsBody.Rotation))>.23f
            && tank.Depth(item.Position-Vector2.UnitY*(item.Rect.Height*.5f))<0;
        __state=new(h?.WaterVolume??0,dry);
    }
    private static void Postfix(Pump __instance,float deltaTime,Intake __state,ref float ___currFlow)
    {
        var item=__instance.Item;
        if(deltaTime<=0 || item.CurrentHull is not {} h || !CabinWater.Eligible(h))return;
        float delta=h.WaterVolume-__state.Volume;
        if(delta==0)return;
        if(delta<0 && __state.Dry)
        {
            h.WaterVolume=__state.Volume;
            ___currFlow=0;
            return;
        }
        CabinWater.Get(h)?.JetAt(item.ID,item.Position,(h.Position-item.Position)*Math.Sign(delta),Math.Abs(delta)/deltaTime);
    }
}

[HarmonyPatch(typeof(Gap),"UpdateRoomToOut")]
internal static class WaterBreach
{
    private static void Prefix(Hull hull1,out float __state)=>__state=hull1.WaterVolume;
    private static void Postfix(Gap __instance,Hull hull1,float deltaTime,float __state)
    {
        float change=hull1.WaterVolume-__state;
        if(deltaTime<=0 || change<=0)return;
        CabinWater.Get(hull1)?.JetAt(__instance.ID,__instance.Position,hull1.Position-__instance.Position,change/deltaTime);
    }
}

[HarmonyPatch(typeof(Gap),"UpdateRoomToRoom")]
internal static class WaterExchange
{
    private static bool Prefix(Gap __instance,float deltaTime,Hull hull1,Hull hull2,out float __state,
        ref Vector2 ___flowForce,ref Hull ___flowTargetHull)
    {
        __state=hull1.WaterVolume;
        if(!CabinWater.Eligible(hull1) || hull1.Submarine!=hull2.Submarine ||
            !HullRoll.Owns(hull1.Submarine) || !CabinWater.Eligible(hull2) ||
            Math.Abs(hull1.Submarine.PhysicsBody.Rotation)<.005f ||
            hull1.WaterVolume>=hull1.Volume || hull2.WaterVolume>=hull2.Volume)return true;
        var a=CabinWater.Get(hull1);
        var b=CabinWater.Get(hull2);
        ___flowForce=Vector2.Zero;
        if(a==null && b==null)return false;
        Vector2 up=CabinWater.GravityUp(hull1);
        var r=__instance.Rect;
        var edge=__instance.Position-new Vector2(Math.Sign(up.X)*r.Width,Math.Sign(up.Y)*r.Height)*.5f;
        // Use bulk heads, never the equalized surface trace at the joint.
        float head=Math.Max(0,a?.Surface.Depth(edge-hull1.Position)??0)-Math.Max(0,b?.Surface.Depth(edge-hull2.Position)??0);
        if(Math.Abs(head)<.1f)return false;
        var src=head>0?hull1:hull2;
        var dst=head>0?hull2:hull1;
        float aperture=__instance.Open*Math.Max(r.Width,r.Height);
        float amount=Math.Min(Math.Min(src.WaterVolume,dst.Volume-dst.WaterVolume),
            deltaTime*aperture*MathF.Sqrt(1960*Math.Abs(head))*.42f);
        if(amount<=0)return false;
        src.WaterVolume-=amount;
        dst.WaterVolume+=amount;
        ___flowTargetHull=dst;
        var direction=dst.Position-src.Position;
        if(direction.LengthSquared()>.01f)___flowForce=Vector2.Normalize(direction)*Math.Min(300,Math.Abs(head));
        return false;
    }
    private static void Postfix(Gap __instance,float deltaTime,Hull hull1,Hull hull2,float __state)
    {
        if(deltaTime<=0 || !CabinWater.Enabled || hull1.Submarine!=hull2.Submarine)return;
        float delta=hull1.WaterVolume-__state;
        if(delta==0)return;
        var axis=(hull1.Position-hull2.Position)*Math.Sign(delta);
        float flow=Math.Abs(delta)/deltaTime;
        CabinWater.Get(hull1)?.JetAt(__instance.ID,__instance.Position,axis,flow);
        CabinWater.Get(hull2)?.JetAt(__instance.ID,__instance.Position,axis,flow);
    }
}
#endif
