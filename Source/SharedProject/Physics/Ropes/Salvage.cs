using System;
using System.Collections.Generic;
using System.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using BarotraumaLegacyRestoration.Atmospherics;
using FarseerPhysics;
using FarseerPhysics.Dynamics;
using FarseerPhysics.Dynamics.Joints;
using Microsoft.Xna.Framework;

namespace BarotraumaLegacyRestoration.PhysicsFoundation.Ropes;

// Read-only by value. IDs are meaningful only in the current level.
public readonly record struct TowSample(ushort Line,ushort Tug,ushort Target,bool Vessel,float Length,float Newtons);
public readonly record struct LiftSample(ushort Bag,ushort Cargo,float Gas,float Fill,float Newtons,float RiseMetres);
public sealed partial class ClassicDivingGear
{
    public static IEnumerable<TowSample> TowConnections(){
        foreach(var c in RopeWorld.Lines)
            if(c.Gear is {Kind:Tow} g && c.A.Owner is Submarine a && c.B.Owner is {} b && b is not Character)
                yield return new(g.Item.ID,a.ID,b.ID,b is Submarine,c.Shape.Length,c.Applied);
    }
    public static IEnumerable<LiftSample> LiftConnections(){
        foreach(var g in bags)
            if(g.Cargo is {} x && CableEnd.On(x).Sample(out var b))
                yield return new(g.Item.ID,x.ID,g.GasUnits,g.Fill,g.Lift,b.End.Point.Y-g.originY);
    }
    internal static bool TowFitting(Item x)=>Mounted(x) && x.Prefab.Identifier.Value is Eye or ClassicWinch.Tow or ClassicWinch.Large;
    private static bool Movable(Submarine? s)=>s is {Removed:false,PhysicsBody.FarseerBody:{Enabled:true,BodyType:BodyType.Dynamic}}
        && !s.Info.IsOutpost && !s.DockedTo.Any();
    internal static bool TowEligible(Entity? start,Entity? end)
    {
        if(start is not Item a || !TowFitting(a) || !Movable(a.Submarine))return false;
        if(end is Character)return true;
        if(end is not Item b || b==a)return false;
        if(!Mounted(b))return CableEnd.On(b).Sample(out _);
        return b.Prefab.Identifier==Eye && b.Submarine!=a.Submarine && Movable(b.Submarine);
    }
    internal float FittingLimit {
        get {
            float LimitAt(Entity? x)=>x is Item i && Mounted(i)?Math.Clamp(i.ConditionPercentage*.018f,.15f,1):1;
            return 72000*Math.Min(Math.Min(LimitAt(First),LimitAt(Second)),Math.Clamp(Item.ConditionPercentage*.018f,.15f,1));
        }
    }

    private static readonly List<ClassicDivingGear> bags=new(24);
    private WeldJoint? joint;
    internal Item? Cargo {get;private set;}
    private float gas,originY;
    [Serialize(0f,IsPropertySaveable.Yes)]
    public float GasUnits {get=>gas;set=>gas=float.IsFinite(value)?Math.Clamp(value,0,180):0;}
    internal float Lift {get;private set;}
    private bool HeavyBag=>Kind==IndustrialBag;
    private float Capacity=>HeavyBag?80:20;
    private float Pressure {
        get {
            float depth=Level.Loaded?.GetRealWorldDepth(Item.WorldPosition.Y)??0;
            return Math.Clamp(1+Math.Max(0,depth)*.0004f,1,2.25f);
        }
    }
    internal float Fill=>Math.Clamp(GasUnits/(Capacity*Pressure),0,1);
    internal float RatedLift=>HeavyBag?320:70;
    private static float DrawBottle(Item tank,float request){
        float before=tank.Condition;
        tank.Condition=Math.Max(0,before-request);
        return Math.Clamp(before-tank.Condition,0,request);
    }
    // Units are oxygen-tank condition points; a clean station uses the same
    // conversion as its suit regulator, never both sources for a single dose.
    private float Intake(Character c,float dt)
    {
        if(Item.ConditionPercentage<40)return 0;
        float request=Math.Min(Capacity*.24f*dt,Capacity*Pressure-gas);
        if(!(request>0))return 0;
        foreach(var tank in Item.OwnInventory.AllItems)
            if(!tank.Removed && tank.Prefab.Identifier=="oxygentank" && tank.Condition>0)return DrawBottle(tank,request);
        foreach(var x in Item.ItemList){
            if(x.Prefab.Identifier!=Station || !Mounted(x) || !Near(c,x,1.9f) ||
               Vector2.DistanceSquared(Metres(x),Metres(Item))>3.61f)continue;
            var feed=x.GetComponent<ClassicAirDevice>();
            if(feed?.Running==true && feed.TransferToBag(request) is var paid && paid>0)return paid;
        }
        return 0;
    }
    private static bool Near(Character c,Item x,float radius)
    {
        if(!CableEnd.On(c).Sample(out var a))return false;
        var pos=Metres(x);
        if(Vector2.DistanceSquared(a.End.Point,pos)>radius*radius)return false;
        var water=new CableWater();
        water.Frames(c.Submarine,x.Submarine);
        return !water.Trace(a.End.Point,pos,out _,out _);
    }
    private void ClipBag(Character c,Item? x,Vector2 from)
    {
        if(x==null || x.GetComponent<ClassicDivingGear>()?.IsBag==true || bags.Count>=24 ||
            !CableEnd.On(x).Sample(out var b) || b.Interior!=c.Submarine || !Near(c,x,1.55f))
        { Notice("liftselect");return; }
        RopeWorld.TrackLevel();
        Item.Drop(c);
        if(Item.ParentInventory!=null || !CableEnd.On(Item).Sample(out var a) || a.Interior!=b.Interior)return;
        var field=new CableWater();field.SetFrame(a.Interior);
        if(Vector2.DistanceSquared(a.End.Point,b.End.Point)>3.6f || field.Trace(a.End.Point,b.End.Point,out _,out _))return;
        // The shackle is closed at the current pose. Neither body is warped to the other.
        var eye=b.Body!.GetLocalPoint(b.Arm);
        joint=new WeldJoint(a.Body!,b.Body,a.Body!.GetLocalPoint(b.Arm),eye){CollideConnected=false};
        GameMain.World.Add(joint);
        originY=b.End.Point.Y;
        Cargo=x;bags.Add(this);
        IsActive=true;
    }
    private void UnclipBag()
    {
        if(joint==null)return;
        if(GameMain.World?.JointList.Contains(joint)==true)GameMain.World.Remove(joint);
        bags.Remove(this);Cargo=null;joint=null;Lift=0;
    }
    internal static void ClearBags(){
        while(bags.Count>0)bags[^1].UnclipBag();
    }
    internal static void CheckBagFrames()
    {
        for(int i=bags.Count-1;i>=0;i--){
            var g=bags[i];
            if(g.Cargo is not {} x || g.Item.Removed || x.Removed || g.Item.ParentInventory!=null || x.ParentInventory!=null ||
                !CableEnd.On(g.Item).Sample(out var a) || !CableEnd.On(x).Sample(out var b) ||
                a.Interior!=b.Interior || Vector2.DistanceSquared(a.End.Point,b.End.Point)>4 ||
                !GameMain.World.JointList.Contains(g.joint!))g.UnclipBag();
        }
    }
    private void UpdateBag(float dt)
    {
        if(!RopeWorld.Active){UnclipBag();return;}
        if(!(dt>0 && dt<=.25f))return;
        if(gas>0){
            float leak=Math.Clamp((75-Item.ConditionPercentage)/45,0,1)*Capacity*.22f;
            GasUnits=Math.Min(Capacity*Pressure,gas-leak*dt);
        }
        Lift=0;
        if(joint==null || Cargo==null || !Item.InWater || gas<=0 ||
            !CableEnd.On(Item).Sample(out var bag) || !CableEnd.On(Cargo).Sample(out var target) || bag.Interior!=target.Interior)return;
        var rb=bag.Body!;
        float mass=rb.Mass+target.Body!.Mass;
        int n=1;
        foreach(var g in bags)if(g!=this && g.Cargo==Cargo){mass+=g.Item.body.Mass;n++;}
        Vector2 flow=default;
        if(bag.Interior==null){if(DynamicOcean.Active)flow=DynamicOcean.EnvironmentalFlow(ConvertUnits.ToDisplayUnits(bag.End.Point));}
        else {
            flow=bag.Interior.PhysicsBody.FarseerBody.GetLinearVelocityFromWorldPoint(bag.End.Point);
#if CLIENT
            if(Item.CurrentHull is {} room && CabinWater.Get(room) is {} wet)
                flow+=CableEnd.Frame(bag.Interior).WorldVector(wet.Flow(Item.Position));
#endif
        }
        var relative=flow-bag.End.Velocity;
        if(!Cable.Valid(relative) || !float.IsFinite(mass) || mass<=0)return;
        float budget=mass/n;
        Lift=Math.Min(RatedLift*Fill,budget*12);
        // Additional drag of the inflated envelope only. Native drag and weight
        // of both bodies are still applied by Item.ApplyWaterForces.
        float drag=Math.Min(budget*5,MathF.Pow(Fill,.67f)*(HeavyBag?18:5)*relative.Length());
        var force=relative*drag+Vector2.UnitY*Lift;
        float cap=budget*15;
        if(force.LengthSquared()>cap*cap)force*=cap/force.Length();
        bag.Pull(force);
    }
}
