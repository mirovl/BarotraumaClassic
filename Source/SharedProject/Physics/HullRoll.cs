using FarseerPhysics;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.Plugins;
using BarotraumaLegacyRestoration.Configuration;
using BarotraumaLegacyRestoration.Core;
using FarseerPhysics.Dynamics;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace BarotraumaLegacyRestoration.PhysicsFoundation;

internal static partial class HullRoll
{
    internal const float Limit = MathF.PI / 15; // 12 degrees
    internal static Submarine? Vessel { get; private set; }
    private static float target, previous, drawAngle;
    private static bool returning, oceanDriving, wideLast;
    internal static VesselDynamics? Dynamics { get; private set; }
    private static bool Wide => LegacyConfig.WideRollSetting?.Value == true;
    private static float UprightError(float angle) => MathHelper.WrapAngle(-angle);
    private static Submarine? heldLevel;
    internal static bool IsLevelling => returning && Vessel!=null;
    private static bool LooseContact(Body ship,Body other) =>
        other.BodyType==BodyType.Dynamic && other.JointList==null &&
        other.Mass>0 && other.Mass<Math.Min(40f,ship.Mass*.001f) &&
        other.UserData is Item {ParentInventory:null} item &&
        item.body?.FarseerBody==other && item.GetComponent<Holdable>()?.Attached!=true;
    private static int Contacts(Body b)
    {
        int count=0;
        for(var e=b.ContactList;e!=null;e=e.Next)
            if(e.Contact.Enabled && e.Contact.IsTouching && !e.Contact.FixtureA.IsSensor && !e.Contact.FixtureB.IsSensor && !LooseContact(b,e.Other)) count++;
        return count;
    }
    private static bool BlocksLevelling(Body body)
    {
        float spin=Math.Sign(UprightError(body.Rotation));
        if(spin==0)return false;
        for(var edge=body.ContactList;edge!=null;edge=edge.Next)
        {
            var c=edge.Contact;
            if(LooseContact(body,edge.Other) || !c.Enabled || !c.IsTouching || c.FixtureA.IsSensor || c.FixtureB.IsSensor)continue;
            c.GetWorldManifold(out var normal,out var points);
            if(c.FixtureA.Body!=body)normal=-normal;
            for(int i=0;i<c.Manifold.PointCount;i++)
            {
                var arm=points[i]-body.WorldCenter;
                if(spin*(arm.X*normal.Y-arm.Y*normal.X)>.025f)return true;
            }
        }
        return false;
    }
    internal static string LevelStatus()
    {
        if(Vessel==null)return "horizontal / unowned";
        var b=Vessel.PhysicsBody.FarseerBody;
        return $"{((returning || Pilot) && BlocksLevelling(b)?"waiting for clearance":pendingPort!=null?"docking":Pilot?"port approach":returning?"levelling":oceanDriving?"ocean":"manual")}, angle {MathHelper.ToDegrees(b.Rotation):F2}°, contacts {Contacts(b)}, angular speed {b.AngularVelocity:F3} rad/s";
    }
    internal static void PrepareOcean(Submarine sub)
    {
        if(LegacyConfig.HullRollSetting?.Value!=true){heldLevel=null;return;}
        if(Vessel!=null || heldLevel==sub || BindingIssue!=null)return;
        if(!sub.PhysicsBody.FarseerBody.FixedRotation || Math.Abs(sub.PhysicsBody.Rotation)>.0001f || !EnsureHooks())return;
        Vessel=sub;sub.PhysicsBody.FarseerBody.FixedRotation=false;
        Dynamics = new VesselDynamics(sub);
        wideLast = Wide;
        previous=drawAngle=target=0;returning=false;oceanDriving=true;
    }
    private static readonly List<(MethodBase Original, MethodInfo Hook)> installed = new();
    private static Harmony? harmony;
    internal static string? BindingIssue { get; private set; }
    [ThreadStatic] internal static bool Local;
    internal static bool Owns(Submarine? sub) => sub!=null && (ReferenceEquals(sub,Vessel) || tows.ContainsKey(sub));
    internal static bool TryFrame(Submarine? sub, out VesselFrame frame, bool draw = false)
    {
        if (!Owns(sub) || sub!.Removed || sub.PhysicsBody == null) { frame = default; return false; }
        frame = new VesselFrame(sub.HiddenSubPosition, draw ? sub.DrawPosition + sub.HiddenSubPosition : sub.WorldPosition,
            draw ? (sub==Vessel?drawAngle:tows[sub].Interpolated) : sub.PhysicsBody.Rotation);
        return true;
    }

    internal static void Register()
    {
        Services.DebugConsole.RegisterCommand("legacy_roll", "legacy_roll angle <degrees> | torque <N*m> | level | ocean | status",
            CommandFlags.DoNotRelayToServer, args => Services.DebugConsole.NewMessage(Command(args),Color.LightBlue));
    }
    internal static string Command(string[] args)
    {
        if (args.Length == 1 && args[0] == "status")
            return BindingIssue ?? (Vessel == null ? "No active hull." : $"{Vessel.Info.Name}: {MathHelper.ToDegrees(Vessel.PhysicsBody.Rotation):F2} deg");
        if (args.Length == 1 && args[0] == "level")
        {
            heldLevel=Vessel; target = 0; returning = true;
            return "Level requested. Docking resumes when the hull is horizontal.";
        }
        if(args.Length==1 && args[0]=="ocean")
        {
            if(!DynamicOcean.Active || LegacyConfig.HullRollSetting?.Value!=true)return "Enable Dynamic Ocean and submarine dynamics first.";
            heldLevel=null;
            if(Vessel!=null){target=0;returning=false;oceanDriving=true;}
            return "Ocean torque armed for the undocked main submarine.";
        }
        if (args.Length != 2 || (args[0] != "angle" && args[0] != "torque") ||
            !float.TryParse(args[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !float.IsFinite(value))
            return "Usage: legacy_roll angle <-12..12> | torque <N*m> | level | status";
        if (args[0] == "angle" && Math.Abs(value) > (Wide ? 720 : 12)) return Wide ? "Diagnostic target must be within two turns." : "Enable full rotation for angles beyond 12 degrees.";
        if (LegacyConfig.HullRollSetting?.Value != true) return "Enable classic_hull_roll first.";
        var sub = Submarine.MainSub;
        if (GameMain.NetworkMember != null || GameMain.GameSession?.IsRunning != true || sub?.PhysicsBody == null ||
            sub.DockedTo.Any() || sub.PhysicsBody.FarseerBody.BodyType != BodyType.Dynamic)
            return "Requires an undocked moving-capable main submarine in single player.";
        if (!EnsureHooks()) return BindingIssue!;
        if (!Owns(sub))
        {
            Release();
            if (!sub.PhysicsBody.FarseerBody.FixedRotation || Math.Abs(sub.PhysicsBody.Rotation) > .0001f)
                return "Another controller owns the hull rotation.";
            Vessel = sub;
            sub.PhysicsBody.FarseerBody.FixedRotation = false;
            Dynamics = new VesselDynamics(sub);
            wideLast = Wide;
            previous = drawAngle = target = 0;
        }
        returning = false; oceanDriving=false;
        var body = sub.PhysicsBody.FarseerBody;
        body.Awake = true;
        if (args[0] == "angle") target = MathHelper.ToRadians(value);
        else body.ApplyTorque(Math.Clamp(value, -body.Inertia * 4, body.Inertia * 4));
        return $"Accepted {args[0]} {value} on {sub.Info.Name}.";
    }

    private static bool EnsureHooks()
    {
        if (BindingIssue != null) return false;
        if (harmony != null) return true;
        harmony = Services.HarmonyProvider.GetHarmony();
        try { BindShared(); BindClient(); return true; }
        catch (Exception ex)
        {
            BindingIssue = "Hull rotation unavailable: " + ex.GetBaseException().Message;
            RemoveHooks(); LegacyLogger.Error(BindingIssue, ex); return false;
        }
    }
    private static void Hook(MethodBase? original, string? pre=null, string? post=null, string? final=null, string? transpiler=null)
    {
        if (original == null) throw new MissingMethodException($"Missing target for {pre ?? post ?? final}");
        HarmonyMethod? Method(string? name)
            => name == null ? null : new HarmonyMethod(AccessTools.Method(typeof(HullRoll),name) ?? throw new MissingMethodException(name));
        var p = Method(pre); var q = Method(post); var f = Method(final); var trans = Method(transpiler);
        if (p!=null && final=="EndPaint") p.priority=Priority.First;
        harmony!.Patch(original, prefix:p, postfix:q, finalizer:f, transpiler:trans, ilmanipulator:null);
        foreach (var m in new[]{p,q,f,trans}) if (m != null) installed.Add((original,m.method));
    }
    private static void RemoveHooks()
    {
        foreach (var hook in installed) harmony?.Unpatch(hook.Original, hook.Hook);
        installed.Clear(); harmony = null;
    }
    internal static void Dispose()
    {
        ClearTows(); Release(); heldLevel=null; ClearDock(); RemoveHooks(); BindingIssue = null;
    }
    private static void Release()
    {
        LeaveApproach();
        Dynamics?.Restore(); Dynamics=null;
        if (Vessel?.PhysicsBody?.FarseerBody is { } b && !Vessel.Removed)
        {
            if (Contacts(b)==0 || b.Rotation==0f) b.SetTransform(b.Position,0f);
            b.AngularVelocity = 0; b.FixedRotation = true;
        }
        Vessel = null; previous = drawAngle = target = 0; returning = false; oceanDriving=false;
    }
    private static void BeforeStep(World __instance, float __0)
    {
        if(__instance==GameMain.World)StepTows(__instance,__0);
        var sub = Vessel;
        if (sub == null || __instance != GameMain.World) return;
        if (sub.Removed || sub.PhysicsBody == null || GameMain.NetworkMember != null || sub.DockedTo.Any())
        { ClearDock(); Release(); return; }
        var body = sub.PhysicsBody.FarseerBody;
        if (LegacyConfig.HullRollSetting?.Value != true || wideLast && !Wide && Math.Abs(body.Rotation)>Limit) returning = true;
        wideLast = Wide;
        previous = body.Rotation;
        float upright = UprightError(previous);
        SelectApproach(sub,__0);
        bool ready=(returning || Pilot) && Ready(body,upright);
        // Keep a pending request through a brief excursion from the capture window.
        // Recheck the native nearest-port query again after restoring the hull frame.
        if (ready && (pendingPort!=null ? adjacent!(pendingPort)==pendingTarget : returning))
        {
            Release();
            CompleteDock();
            return;
        }
        bool free = oceanDriving && !returning;
        float error = returning ? upright : free ? -MathF.Sin(previous) : target-previous;
        float accel = Math.Clamp((free?.32f:9f)*error-(free?1.12f:6f)*body.AngularVelocity, -1.4f,1.4f);
        if (!Wide && __0>0 && Math.Abs(previous)<=Limit)
            body.AngularVelocity=Math.Clamp(body.AngularVelocity, Math.Min(0,(-Limit-previous)/__0),Math.Max(0,(Limit-previous)/__0));
        else if (Wide)
            body.AngularVelocity=Math.Clamp(body.AngularVelocity,-1.2f,1.2f);
        if(Pilot) accel=DockAcceleration(body,upright,__0,ready);
        else if (returning && BlocksLevelling(body)) accel=Math.Clamp(-3*body.AngularVelocity,-1.4f,1.4f);
        var dynamics = Dynamics!;
        body.ApplyTorque(dynamics.CentralInertia*accel);
        if (!TryFrame(sub,out var frame)) return;
        InteriorForces(__instance,__0,sub,dynamics,frame);
    }
    private static void InteriorForces(World __instance,float __0,Submarine sub,VesselDynamics dynamics,VesselFrame frame)
    {
        dynamics.SampleAcceleration(__0,frame);
        Vector2 delta = frame.InteriorVector(__instance.Gravity)-__instance.Gravity;
        foreach (var p in PhysicsBody.List)
        {
            var b = p.FarseerBody;
            if (p.Submarine != sub || b == null || !b.Enabled || b.BodyType != BodyType.Dynamic) continue;
            if (p.UserData is Item item && (item.ParentInventory != null || item.GetComponent<Holdable>()?.Attached == true)) continue;
            Vector2 correction = dynamics.InertialAcceleration(p);
            if (!b.IgnoreGravity) correction += b.GravityScale*delta;
            if (correction.LengthSquared()>.0000001f) b.ApplyForce(b.Mass*correction,b.WorldCenter);
        }
    }
    private static void AfterStep(World __instance)
    {
        if (Vessel == null || __instance != GameMain.World) return;
        var b = Vessel.PhysicsBody.FarseerBody;
        if (Wide || Math.Abs(b.Rotation) <= Limit || returning && Math.Abs(previous)>Limit) return;
        // The next steps steer the hull back inside the envelope through collision response.
        if (Math.Sign(b.AngularVelocity)==Math.Sign(b.Rotation)) b.AngularVelocity = 0;
    }
    private static void Interpolate(Submarine __instance,bool interpolate)
    {
        if(tows.TryGetValue(__instance,out var t))t.Interpolated=interpolate?Timing.Interpolate(t.Previous,__instance.PhysicsBody.Rotation):__instance.PhysicsBody.Rotation;
        if (Vessel==__instance) drawAngle = interpolate ? Timing.Interpolate(previous,__instance.PhysicsBody.Rotation) : __instance.PhysicsBody.Rotation;
    }
    private static void Removing(Submarine __instance) { if(nearTarget?.Item.Submarine==__instance)LeaveApproach(); if(pendingPort?.Item.Submarine==__instance || pendingTarget?.Item.Submarine==__instance)ClearDock(); if(heldLevel==__instance)heldLevel=null; Untow(__instance); if (Vessel==__instance) Release(); }
    private static bool SetPosition(SubmarineBody __instance,Vector2 position)
    {
        if (!Owns(__instance.Submarine)) return true;
        __instance.Body.SetTransform(ConvertUnits.ToSimUnits(position),__instance.Body.Rotation);
        return false;
    }
    static partial void BindClient();
}
