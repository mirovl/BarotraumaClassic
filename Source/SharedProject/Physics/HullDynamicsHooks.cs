using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using Barotrauma;
using Barotrauma.Items.Components;
using FarseerPhysics;
using FarseerPhysics.Dynamics;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace BarotraumaLegacyRestoration.PhysicsFoundation;

internal static partial class HullRoll
{
    private static Func<DockingPort,DockingPort?>? adjacent;
    private static AccessTools.FieldRef<Body,Vector2>? accumulatedForce;
    private static DockingPort? pendingPort, pendingTarget;
    private static float dockTime;

    private static void BindDynamics()
    {
        adjacent = AccessTools.Method(typeof(DockingPort),"FindAdjacentPort",Type.EmptyTypes)
            .CreateDelegate<Func<DockingPort,DockingPort?>>();
        accumulatedTorque=AccessTools.FieldRefAccess<Body,float>("_torque");
        accumulatedForce = AccessTools.FieldRefAccess<Body,Vector2>("_force");
        Hook(AccessTools.Method(typeof(SubmarineBody),"Update",new[]{typeof(float)}),nameof(MassUpdate));
        Hook(AccessTools.Method(typeof(SubmarineBody),"ApplyForce",new[]{typeof(Vector2)}),nameof(CentreBefore),nameof(CentreAfter));
        Hook(AccessTools.Method(typeof(SubmarineBody),"CalculateBuoyancy",Type.EmptyTypes),post:nameof(Buoyancy));
        Hook(AccessTools.Method(typeof(SubmarineBody),"ApplyImpact",new[]{typeof(float),typeof(Vector2),typeof(Vector2),typeof(bool)}),nameof(Impact));
        Hook(AccessTools.Method(typeof(Engine),"Update",new[]{typeof(float),typeof(Camera)}),transpiler:nameof(EngineCalls));
        Hook(AccessTools.PropertySetter(typeof(DockingPort),"Docked"),nameof(DockSwitch));
    }

    private static void MassUpdate(SubmarineBody __instance,float __0)
    {
        if (Owns(__instance.Submarine)) Model(__instance.Submarine)?.UpdateMass(__0);
    }

    private static void Buoyancy(SubmarineBody __instance,Vector2 __result)
    {
        if (Owns(__instance.Submarine)) Model(__instance.Submarine)?.DistributeBuoyancy(__result,returning && __instance.Submarine==Vessel);
    }

    private static void CentreBefore(SubmarineBody __instance,out Vector2 __state)
    {
        __state = returning && __instance.Submarine==Vessel ? accumulatedForce!(__instance.Body.FarseerBody) : Vector2.Zero;
    }

    private static void CentreAfter(SubmarineBody __instance,Vector2 __state)
    {
        if (!returning || __instance.Submarine!=Vessel) return;
        var body = __instance.Body.FarseerBody;
        var force = accumulatedForce!(body) - __state;
        var offset = body.WorldCenter - body.Position;
        body.ApplyTorque(offset.X * force.Y - offset.Y * force.X);
    }

    private static void Impact(SubmarineBody __instance,float impact)
    {
        // The native handler already gives the occupants a collision impulse above this threshold.
        if (impact >= 3 && Owns(__instance.Submarine)) Model(__instance.Submarine)?.NativeImpact();
    }

    private static IEnumerable<CodeInstruction> EngineCalls(IEnumerable<CodeInstruction> instructions)
    {
        var apply = AccessTools.Method(typeof(Submarine),"ApplyForce",new[]{typeof(Vector2)});
        int count = 0;
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(apply))
            {
                count++;
                yield return new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(instruction);
                yield return new CodeInstruction(OpCodes.Call,AccessTools.Method(typeof(HullRoll),nameof(EngineForce)));
            }
            else yield return instruction;
        }
        if (count != 1) throw new InvalidOperationException("Expected one native engine thrust call.");
    }

    private static void EngineForce(Submarine sub,Vector2 localForce,Engine engine)
    {
        if (!TryFrame(sub,out var frame) || Model(sub) is not { } dynamics)
        {
            sub.ApplyForce(localForce);
            return;
        }
        var body = sub.PhysicsBody.FarseerBody;
        var before = accumulatedForce!(body);
        sub.ApplyForce(frame.WorldVector(localForce));
        var accepted = accumulatedForce(body) - before;
        if (returning && sub==Vessel) { dynamics.EngineTorque = 0; return; }
        var lever = body.GetWorldVector(ConvertUnits.ToSimUnits(engine.Item.Position-sub.HiddenSubPosition));
        float correction = lever.X*accepted.Y - lever.Y*accepted.X;
        body.ApplyTorque(correction);
        var arm = body.Position + lever - body.WorldCenter;
        dynamics.EngineTorque = arm.X*accepted.Y-arm.Y*accepted.X;
    }

    // The pilot owns only angular acceleration. Never command linear speed,
    // a port signal, ballast or helm output here. Only Dock() grants consent.
    private static AccessTools.FieldRef<Body,float> accumulatedTorque=null!;
    private static DockingPort? nearPort, nearTarget;
    private static float scanIn, blockedTime;
    private static bool announcedReady, warnedBlocked;
    private static bool Pilot => nearPort!=null || pendingPort!=null;

    private static void LeaveApproach()
    {
        nearPort=nearTarget=null;
        announcedReady=warnedBlocked=false;
        scanIn=blockedTime=0;
    }

    private static bool Available(DockingPort port) =>
        !port.Item.Removed && !port.Docked && port.Item.Submarine is {Removed:false};
    private static bool Ready(Body body, float error) =>
        Math.Abs(error)<.00015f && Math.Abs(body.AngularVelocity)<.002f && (error==0f || Contacts(body)==0);

    private static void SelectApproach(Submarine sub,float dt)
    {
        if(pendingPort!=null)
        {
            if(pendingTarget==null || !Available(pendingPort) || !Available(pendingTarget) ||
                (dockTime-=dt)<=0 || Vector2.DistanceSquared(pendingPort.Item.WorldPosition,pendingTarget.Item.WorldPosition)>1200*1200)
            {
                WarnDock("expired");
                ClearDock();
            }
            else return;
        }
        if(!oceanDriving || returning || sub!=Submarine.MainSub || GameMain.NetworkMember!=null)
        {
            LeaveApproach();
            return;
        }
        if((scanIn-=dt)>0)return;
        DockingPort? selected=null, destination=null;
        float best=float.MaxValue;
        foreach(var a in DockingPort.List)
        {
            if(a.Item.Submarine!=sub || !Available(a))continue;
            int dir=a.GetDir();
            if(dir==0)continue;
            foreach(var b in DockingPort.List)
            {
                var station=b.Item.Submarine;
                if(station==null || !station.Info.IsOutpost || station.IsAboveLevel || !Available(b) ||
                   b.IsHorizontal!=a.IsHorizontal || station==sub)continue;
                // NPC outpost hatches normally forbid direct interaction. Steering
                // still uses them. FindAdjacentPort deprioritises them by 2x.

                bool tracking=a==nearPort && b==nearTarget;
                Vector2 delta=b.Item.WorldPosition-a.Item.WorldPosition;
                float d2=delta.LengthSquared();
                float rank=b.Item.NonInteractable?4*d2:d2;
                if(rank>=best || d2>(tracking?1350*1350:1000*1000) || b.GetDir()!=-dir)continue;
                float axial=dir*(a.IsHorizontal?delta.X:delta.Y);
                float lateral=Math.Abs(a.IsHorizontal?delta.Y:delta.X);
                if(axial<0 || lateral>(tracking?850:600))continue;
                // Don't capture a vessel just spawned or leaving the dock.
                float closing=Vector2.Dot(delta,sub.Velocity-station.Velocity)/Math.Max(1f,MathF.Sqrt(d2));
                if(closing < (tracking ? -.20f : .025f))continue;
                best=rank;selected=a;destination=b;
            }
        }
        if(selected!=nearPort || destination!=nearTarget)
        {
            LeaveApproach();
            nearPort=selected;nearTarget=destination;
            if(selected!=null)WarnDock("approach");
        }
        scanIn=.16f;
    }

    private static float DockAcceleration(Body body,float error,float dt,bool ready)
    {
        if(BlocksLevelling(body))
        {
            if((blockedTime+=dt)>.8f && !warnedBlocked){WarnDock("blocked");warnedBlocked=true;}
            return Math.Clamp(-5f*body.AngularVelocity,-1.2f,1.2f);
        }
        blockedTime=0;
        if(!announcedReady && ready && pendingPort==null)
        {
            WarnDock("ready");
            announcedReady=true;
        }
        // Compensate only known applied moments, never contact impulses.
        float external=accumulatedTorque(body)/Dynamics!.CentralInertia;
        float feedForward=float.IsFinite(external)?Math.Clamp(external,-.95f,.95f):0f;
        float requestedSpeed=Math.Clamp(error*2.35f,-.42f,.42f);
        return Math.Clamp(9.4f*(requestedSpeed-body.AngularVelocity)-feedForward,-1.4f,1.4f);
    }

    private static void ClearDock() { pendingPort = pendingTarget = null; dockTime = 0; }

    private static void WarnDock(string state)
    {
#if CLIENT
        // The native message strip scrolls text wider than one third of the screen.
        // Fit the localized line before enqueueing, without changing unrelated messages.
        var text = TextManager.Get("classicdynamics.dock."+state);
        int width = HUDLayoutSettings.MessageAreaTop.Width - GUI.IntScale(12);
        var font = GUIStyle.LargeFont.MeasureString(text.Value).X <= width ? GUIStyle.LargeFont :
            GUIStyle.Font.MeasureString(text.Value).X <= width ? GUIStyle.Font : GUIStyle.SmallFont;
        GUI.AddMessage(text,Color.Orange,4f,playSound:false,font:font);
#endif
    }

    private static bool Dock(DockingPort __instance,DockingPort target)
    {
        if(__instance.Item.Submarine is {} first && tows.ContainsKey(first) || target?.Item.Submarine is {} second && tows.ContainsKey(second))
        { WarnDock("align"); return false; }
        if (Vessel == null || !(Vessel==__instance.Item.Submarine || Vessel==target?.Item.Submarine)) return true;
        if (target == null || __instance.Item.Removed || target.Item.Removed) return false;
        if (pendingPort != __instance || pendingTarget != target)
        {
            pendingPort = __instance;
            pendingTarget = target;
            dockTime = 18f;
            WarnDock(BlocksLevelling(Vessel.PhysicsBody.FarseerBody) ? "blocked" : "align");
        }
        return false;
    }

    private static void DockSwitch(DockingPort __instance,bool __0)
    {
        if (!__0 && (__instance==pendingPort || __instance==pendingTarget)) ClearDock();
    }

    private static void CompleteDock()
    {
        var port = pendingPort;
        var target = pendingTarget;
        ClearDock();
        if (port == null || target == null || port.Item.Removed || target.Item.Removed) return;
        if (port.Docked || target.Docked || adjacent!(port) != target || port.Item.Submarine == target.Item.Submarine)
        {
            WarnDock("expired");
            return;
        }
        port.Dock(target);
    }
}
