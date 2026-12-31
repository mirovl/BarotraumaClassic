using System;
using System.Collections.Generic;
using System.Linq;
using Barotrauma;
using FarseerPhysics.Dynamics;
using Microsoft.Xna.Framework;
using BarotraumaLegacyRestoration.Configuration;
using BarotraumaLegacyRestoration.PhysicsFoundation.Ropes;

namespace BarotraumaLegacyRestoration.PhysicsFoundation;

// The main pilot retains its own roll controller. Auxiliary bodies acquire a
// separate inertia sample and frame while under tow and until safely level.
internal static partial class HullRoll
{
    private sealed class TowState(Submarine sub)
    {
        internal readonly VesselDynamics Dynamics=new(sub);
        internal float Previous, Interpolated;
    }
    private static readonly Dictionary<Submarine,TowState> tows=new();
    private static readonly List<Submarine> done=new();
    internal static VesselDynamics? Model(Submarine? sub)=>sub==null?null:sub==Vessel?Dynamics:tows.GetValueOrDefault(sub)?.Dynamics;
    internal static void TakeTow(Submarine s)
    {
        if(s==Vessel || s==Submarine.MainSub || tows.ContainsKey(s) || tows.Count>=16 ||
           LegacyConfig.HullRollSetting?.Value!=true || !EnsureHooks())return;
        var body=s.PhysicsBody.FarseerBody;
        if(!body.FixedRotation || Math.Abs(body.Rotation)>.0001f)return;
        body.FixedRotation=false;
        tows.Add(s,new TowState(s));
    }
    private static void Untow(Submarine s)
    {
        if(!tows.Remove(s,out var t) || s.Removed || s.PhysicsBody==null)return;
        t.Dynamics.Restore();
        var body=s.PhysicsBody.FarseerBody;
        body.AngularVelocity=0; body.FixedRotation=true;
    }
    internal static void ClearTows()
    {
        foreach(var s in tows.Keys.ToArray())Untow(s);
        done.Clear();
    }
    private static void StepTows(World w,float dt)
    {
        if(tows.Count==0 || dt<=0)return;
        foreach(var (s,t) in tows)
        {
            if(s.Removed || s.PhysicsBody==null || s.DockedTo.Any()){done.Add(s);continue;}
            var b=s.PhysicsBody.FarseerBody;
            t.Previous=b.Rotation;
            var upright=UprightError(t.Previous);
            bool active=false;
            if(RopeWorld.Active && LegacyConfig.HullRollSetting?.Value==true)
                foreach(var c in RopeWorld.Lines)
                    if(c.Gear?.Kind==ClassicDivingGear.Tow && c.B.Owner is not Character && (c.A.Owner==s || c.B.Owner==s)){active=true;break;}
            if(!active && Math.Abs(upright)<.0008f && Math.Abs(b.AngularVelocity)<.003f && Contacts(b)==0)
            {
                b.SetTransform(b.Position,0f);done.Add(s);continue;
            }
            float a=active?-.32f*MathF.Sin(t.Previous)-1.12f*b.AngularVelocity:
                BlocksLevelling(b)?-3*b.AngularVelocity:9*upright-6*b.AngularVelocity;
            if(!Wide && Math.Abs(t.Previous)>Limit*.8f)
                a-=Math.Sign(t.Previous)*Math.Min(1,12*(Math.Abs(t.Previous)-Limit*.8f));
            b.AngularVelocity=Math.Clamp(b.AngularVelocity,-1.2f,1.2f);
            if(!Wide && Math.Abs(t.Previous)>=Limit && t.Previous*b.AngularVelocity>0)b.AngularVelocity=0;
            b.ApplyTorque(t.Dynamics.CentralInertia*Math.Clamp(a,-1.4f,1.4f));
            if(TryFrame(s,out var f))InteriorForces(w,dt,s,t.Dynamics,f);
        }
        foreach(var s in done)Untow(s);
        done.Clear();
    }
}
