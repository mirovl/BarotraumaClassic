using System;
using System.Runtime.CompilerServices;
using Barotrauma;
using Barotrauma.Items.Components;
using BarotraumaLegacyRestoration.Configuration;
using BarotraumaLegacyRestoration.Animation;
using BarotraumaLegacyRestoration.PhysicsFoundation.Ropes;
using FarseerPhysics;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Microsoft.Xna.Framework.Graphics;

namespace BarotraumaLegacyRestoration.PhysicsFoundation;

internal static class CrewSafety
{
    internal sealed class State
    {
        internal readonly Traction Grip=new();
        internal Item? Rail;
        internal Limb? Hand;
        internal float Offset, Stress;
        internal double Search, RetryGrip;
        internal bool SteepRoute;
        internal Vector2 Normal, Gravity, Hold;
        internal bool Driving, Secured;
        internal void Drop(){ Rail=null; Hand=null; Stress=0; }
    }
    private static ConditionalWeakTable<HumanoidAnimController,State> records=new();
    private static bool inUse;
    internal static bool Active=>GameMain.NetworkMember==null && LegacyConfig.CrewSetting?.Value==true &&
        GameMain.GameSession?.IsRunning==true && Level.Loaded!=null;
    private static readonly System.Collections.Generic.List<Item> rails=new();
    private static double scanAt;
    internal static void Clear(){records=new();rails.Clear();scanAt=0;inUse=false;}
    internal static State? Read(HumanoidAnimController a)=>records.TryGetValue(a,out var s)?s:null;
    private static bool Free(Character c,InvSlotType slot)=>c.Inventory?.GetItemInLimbSlot(slot)==null;
    private static Limb? Hand(HumanoidAnimController a){
        if(!a.Character.CanInteract || a.Character.LockHands)return null;
        var injury=Exertion.Ability(a.Character);
        if(injury.LeftArm>injury.RightArm+.15f && Free(a.Character,InvSlotType.RightHand) &&
           a.GetLimb(LimbType.RightHand) is {IsSevered:false} right)return right;
        if(Free(a.Character,InvSlotType.LeftHand) && a.GetLimb(LimbType.LeftHand) is {IsSevered:false} left)return left;
        return Free(a.Character,InvSlotType.RightHand)?a.GetLimb(LimbType.RightHand):null;
    }
    private static bool Vertical(Item x)=>x.Prefab.Identifier=="classicverticalrail";
    private static Vector2 Axis(Item x)=>Vertical(x)?Vector2.UnitY:Vector2.UnitX;
    private static float Span(Item x)=>ConvertUnits.ToSimUnits((Vertical(x)?x.Rect.Height:x.Rect.Width)*.373f);
    private static Vector2 Centre(Item x)=>ConvertUnits.ToSimUnits(x.Position);
    private static bool Usable(Item x,Character c)=>!x.Removed && (Vertical(x)||x.Prefab.Identifier=="classichandrail") &&
        x.Submarine==c.Submarine && ClassicDivingGear.Mounted(x) && x.IsInteractable(c);
    private static bool Reach(HumanoidAnimController a,Vector2 point)
    {
        if(a.GetLimb(LimbType.Torso) is not {} torso || Vector2.DistanceSquared(point,torso.SimPosition)>.96f*.96f)return false;
        if(Vector2.DistanceSquared(point,torso.SimPosition)<.00001f)return true;
        bool blocked=false;
        GameMain.World.RayCast((f,_,_,_)=>{
            if(f.IsSensor || f.Body.UserData is Submarine || (f.CollisionCategories & Physics.CollisionWall)==0)return -1;
            blocked=true;return 0;
        },torso.SimPosition,point);
        return !blocked;
    }
    private static Item? Nearest(HumanoidAnimController a,bool bot,out float offset)
    {
        offset=0;
        var c=a.Character;
        if(c.Submarine==null || a.IsClimbing || a.InWater || Hand(a)==null || a.GetLimb(LimbType.Torso) is not {} torso)return null;
        double now=Timing.TotalTimeUnpaused;
        if(now>=scanAt || scanAt>now+.4){
            scanAt=now+.25;rails.Clear();
            foreach(var item in Item.ItemList)
                if(Vertical(item) || item.Prefab.Identifier=="classichandrail")rails.Add(item);
        }
        if(rails.Count==0)return null;
        var focus=bot ? torso.SimPosition :
            CableEnd.Frame(c.Submarine).SimToInterior(ConvertUnits.ToSimUnits(GameMain.GameScreen.Cam.ScreenToWorld(PlayerInput.MousePosition)));
        float best=bot?.73f*.73f:.47f*.47f;
        Item? choice=null;
        foreach(var x in rails){
            if(!Usable(x,c))continue;
            var axis=Axis(x);var mid=Centre(x);
            float along=Math.Clamp(Vector2.Dot(focus-mid,axis),-Span(x),Span(x));
            var pos=mid+along*axis;
            float d=Vector2.DistanceSquared(pos,focus);
            if(d>=best || !Reach(a,pos))continue;
            best=d;choice=x;offset=along;
        }
        return choice;
    }
    private static void TryGrip(HumanoidAnimController a,State s,bool bot)
    {
        var item=Nearest(a,bot,out float offset);
        if(item==null)return;
        s.Rail=item;s.Offset=offset;s.Hand=Hand(a);s.Stress=0;
    }
    internal static void Input(Character c)
    {
        if(!Active || !PlayerInput.KeyHit(Keys.G) || c.SelectedCharacter!=null || c.AnimController is not HumanoidAnimController a ||
           !LegacyHumanoidAnimEngine.ShouldUseLegacyEngine(a) || c.IsRagdolled || c.SelectedSecondaryItem!=null)return;
        var s=records.GetOrCreateValue(a);
        if(s.Rail!=null)s.Drop();else TryGrip(a,s,false);
    }
    internal static void Hint(Character c,SpriteBatch batch)
    {
        if(!Active || GUI.KeyboardDispatcher.Subscriber!=null || c.AnimController is not HumanoidAnimController a ||
           !LegacyHumanoidAnimEngine.ShouldUseLegacyEngine(a) || a.InWater || a.IsClimbing || c.SelectedSecondaryItem!=null)return;
        bool gripping=Read(a)?.Rail!=null;
        if(!gripping && Nearest(a,false,out _)==null)return;
        GUI.DrawString(batch,new Vector2(26,Math.Min(GameMain.GraphicsHeight*.52f,GameMain.GraphicsHeight-360)),ClassicDivingGear.Label(gripping?"letgo":"grip"),
            Color.LightSteelBlue,new Color(11,20,21,197),5);
    }
    internal static float StairPitch(Structure stair)
        =>Traction.TreadAngle(stair.Bodies[0].Rotation,
            (stair.StairDirection==Direction.Right?1:-1)*stair.Prefab.StairAngle);

    internal static void Begin(HumanoidAnimController a,float dt)
    {
        if(!Active){if(inUse)Clear();return;}
        var c=a.Character;
        if(c==null || !c.IsHuman || c.Removed)return;
        if(a.SimplePhysicsEnabled || a.Frozen){if(Read(a) is {} prior){prior.Driving=false;prior.Drop();}return;}
        inUse=true;
        State? s=Read(a);
        if(s!=null){s.Driving=s.Secured=false;}
        if(c.Submarine is not {} sub || a.CurrentHull is not {} hull || a.InWater || a.IsClimbing || c.IsRagdolled ||
           !LegacyHumanoidAnimEngine.ShouldUseLegacyEngine(a) || c.SelectedSecondaryItem!=null || a.IsHangingWithRope ||
           !a.Collider.Enabled || !float.IsFinite(dt) || dt<=0 || dt>.25f){
            s?.Drop();return;
        }
        var model=HullRoll.Model(sub);
        var frame=CableEnd.Frame(sub);
        bool inverted=MathF.Cos(frame.Angle)<0;
        var up=frame.InteriorVector(Vector2.UnitY);
        Vector2 normal=LegacyHumanoidAnimEngine.ContactNormal(a);
        bool grounded=a.OnGround;
        if(inverted){
            grounded=up.Y<-.72f && HullRoll.Ceiling(a,out _,out normal);
            if(!grounded)normal=-Vector2.UnitY;
        }
        if(!grounded || !Cable.Valid(normal) || normal.LengthSquared()<.5f)
            normal=inverted?-Vector2.UnitY:Vector2.UnitY;
        normal.Normalize();
        // The real ramp normal still belongs to collisions, foot placement and
        // immersion. Only balance, traction and effort use the tread surface.
        var support=normal;
        if(!inverted && grounded && LegacyHumanoidAnimEngine.StandingStair(a) is {Bodies.Count:>0} stairs){
            float angle=stairs.Bodies[0].Rotation;
            if(normal.Y*MathF.Cos(angle)-normal.X*MathF.Sin(angle)>.999f){
                float pitch=StairPitch(stairs);
                support=new Vector2(-MathF.Sin(pitch),MathF.Cos(pitch));
            }
        }
        float grade=MathHelper.ToDegrees(MathF.Acos(Math.Clamp(Vector2.Dot(support,up),-1,1)));
        var accel=model?.InertialAcceleration(a.Collider)??Vector2.Zero;
        float shock=model?.Acceleration.Length()??0;
        if(model!=null)shock=Math.Max(shock,Math.Abs(model.AngularAcceleration)*Vector2.Distance(a.Collider.SimPosition,ConvertUnits.ToSimUnits(sub.HiddenSubPosition)));
        var tether=ClassicDivingGear.Attached(c);
        bool tight=tether?.Link is {} line && line.Applied>15 && tether.Kind!=ClassicDivingGear.Tow;
        if(s==null && grade<=15 && shock<5 && !tight)return;
        s??=records.GetOrCreateValue(a);
        s.Gravity=frame.InteriorVector(GameMain.World.Gravity)+accel;
        s.Normal=normal;
        if(c.IsBot && Timing.TotalTimeUnpaused>s.Search){
            s.Search=Timing.TotalTimeUnpaused+.45;
            // Existing paths outlive a change of grade. Replan on threshold
            // crossings, not every AI tick. Keep the current objective/order.
            if(c.AIController is HumanAIController bot && (grade>=58 && !s.SteepRoute || grade<38 && s.SteepRoute)){
                s.SteepRoute=grade>=58;
                if(bot.PathSteering is {} path && !path.IsCurrentNodeLadder && !path.IsNextNodeLadder)path.ResetPath();
            }
            if(grade>=43 && s.Rail==null && !tight && s.Search>s.RetryGrip &&
               !(c.AIController is HumanAIController route && (route.PathSteering?.IsCurrentNodeLadder==true || route.PathSteering?.IsNextNodeLadder==true)))
                TryGrip(a,s,true);
            if(grade<32)s.Drop();
        }
        if(s.Rail is {} rail){
            s.Hand=Hand(a);
            if(!Usable(rail,c) || s.Hand==null || !Reach(a,Centre(rail)+Axis(rail)*s.Offset))s.Drop();
        }
        s.Secured=tight || s.Rail!=null;
        var foot=a.Collider.Position-normal*ConvertUnits.ToDisplayUnits(a.Collider.Height*.5f+a.Collider.Radius+a.ColliderHeightFromFloor);
        float depth=hull.WaterVolume>0 ? (CabinWater.Get(hull)?.Depth(foot)??hull.Surface-foot.Y) : 0;
        float weakness=Math.Clamp(1-c.HealthPercentage*.01f,0,1);
        if(grade>15 || shock>5)weakness=Math.Max(weakness,Exertion.Ability(c).Instability);
        if(grade>28 || shock>5)weakness=Math.Min(1,weakness+.16f*Exertion.Strain(c));
        var tangent=new Vector2(support.Y,-support.X);
        var surge=Math.Abs(Vector2.Dot(accel,tangent));
        Exertion.Footing(c,grounded,grade,surge,shock);
        bool fell=s.Grip.Sample(dt,grade,grounded,surge,shock,a.Collider.LinearVelocity.X,weakness,depth*.01f,s.Secured,a.Crouching);
        s.Driving=grade>15 || s.Secured || shock>5;
        if(fell && !c.IsUnconscious && !c.IsDead && c.Stun<=0){
            // One finite native knockdown per loss of footing. Recovery never clears a medical stun.
            c.SetStun(.62f);
            s.Driving=false;
        }
    }

    // Only the walking motor changes. Current, gravity, inertia and line forces
    // are already present in Farseer and must remain visible after this update.
    internal static bool Drive(HumanoidAnimController a,float wish)
    {
        if(Read(a) is not {Driving:true} s || !Active || a.InWater || a.IsClimbing)return false;
        if(s.Rail!=null)return true;
        var b=a.Collider.FarseerBody;
        var v=b.LinearVelocity;
        float travel=s.Grip.Travel;
        if(travel<=0)return true;
        float friction=1-Traction.Ramp(29,57,s.Grip.Angle);
        float limit=friction*22f;
        if(s.Secured)limit=Math.Min(3,limit);
        if(a.Character.IsBot && s.Grip.Slipping && wish*s.Gravity.X<0)wish=0;
        float motor=Math.Clamp((wish*travel-v.X)*26,-limit,limit);
        b.ApplyForce(Vector2.UnitX*motor*b.Mass);
        return true;
    }
    internal static void Hands(HumanoidAnimController a,float dt)
    {
        if(Read(a) is not {Rail:{} x,Hand:{} hand} s || !s.Driving || !Active || a.InWater || a.IsClimbing ||
           !a.Character.CanMove || hand.IsSevered || !a.Collider.Enabled || x.Removed)return;
        var b=a.Collider.FarseerBody;
        var axis=Axis(x);
        var c=a.Character;
        float step=Vertical(x)?(c.IsKeyDown(InputType.Up)?1:c.IsKeyDown(InputType.Down)?-1:0):Math.Clamp(a.TargetMovement.X,-1,1);
        float next=Math.Clamp(s.Offset+step*dt*.61f,-Span(x),Span(x));
        var p=Centre(x)+axis*next;
        if(Reach(a,p))s.Offset=next;
        p=Centre(x)+axis*s.Offset;
        s.Hold=p;
        // A damped one-hand reaction at the capsule, limited by the rail condition.
        var demand=(p-b.WorldCenter)*36-b.LinearVelocity*9-s.Gravity;
        float max=18*Math.Clamp(x.ConditionPercentage*.018f,.2f,1)*Exertion.Ability(c).Grip(hand.type==LimbType.LeftHand);
        float magnitude=demand.Length();
        if(!float.IsFinite(magnitude) || magnitude>58){s.Drop();return;}
        s.Stress=Math.Max(0,s.Stress+dt*(magnitude>max*1.35f?1:-2));
        if(s.Stress>.32f){s.RetryGrip=Timing.TotalTimeUnpaused+2;s.Drop();return;}
        if(magnitude>max)demand*=max/magnitude;
        b.ApplyForce(b.Mass*demand);
        Exertion.Holding(c,demand.Length(),s.Gravity.X);
        if(!hand.Disabled){
            LegacyHumanoidAnimEngine.RunLegacyHandIK(a,hand,p,1);
            a.MoveLimb(hand,p,10f,pullFromCenter:true);
        }
    }
}

[HarmonyPatch(typeof(IndoorsSteeringManager),"GetNodePenalty")]
internal static class CrewGradeCost
{
    private static void Postfix(Character ___character,PathNode __0,PathNode __1,ref float? __result)
    {
        if(__result==null || !CrewSafety.Active || ___character is not {IsBot:true,AnimController:HumanoidAnimController a} ||
           !LegacyHumanoidAnimEngine.ShouldUseLegacyEngine(a) || a.InWater || a.IsClimbing ||
           __0.Waypoint?.Submarine is not {} sub || sub!=__1.Waypoint?.Submarine ||
           __0.Waypoint.Ladders!=null || __1.Waypoint.Ladders!=null || __1.Waypoint.IsInWater)return;
        var v=__1.Position-__0.Position;
        if(v.LengthSquared()<.0001f || Math.Abs(v.X)<.001f)return;
        // Do not penalize the built-in rise of a known stair flight twice.
        if(__0.Waypoint.Stairs is {Removed:false,Bodies.Count:>0} stairs && stairs==__1.Waypoint.Stairs){
            var pitch=CrewSafety.StairPitch(stairs);
            v=new Vector2(MathF.Cos(pitch),MathF.Sin(pitch))*Math.Sign(v.X);
        }
        var world=CableEnd.Frame(sub).WorldVector(v);
        float grade=MathHelper.ToDegrees(MathF.Atan2(world.Y,Math.Abs(world.X)));
        if(grade>58)__result=null;
        else if(grade>24)__result+=Traction.Ramp(24,56,grade)*35;
    }
}
