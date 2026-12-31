using FarseerPhysics;
using System;
using System.Collections.Generic;
using System.Reflection;
using Barotrauma;
using Barotrauma.Items.Components;
using FarseerPhysics.Dynamics;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace BarotraumaLegacyRestoration.PhysicsFoundation;

internal static partial class HullRoll
{
    private static void BindShared()
    {
        BindDynamics();
        Hook(AccessTools.Method(typeof(Item),nameof(Item.FindHull),Type.EmptyTypes),nameof(InteriorItem));
        Hook(AccessTools.Method(typeof(Item),nameof(Item.UpdateTransform),Type.EmptyTypes),nameof(BeforeItemTransfer),nameof(AfterItemTransfer));
        Hook(AccessTools.Method(typeof(Ragdoll),"RefreshFloorY",new[]{typeof(float),typeof(bool)}),post:nameof(CheckSupport));
        Hook(AccessTools.Method(typeof(Ragdoll),"UpdateRagdoll"),nameof(SuspendLift),final:nameof(RestoreLift));
        Hook(AccessTools.Method(typeof(World),"Step",new[]{typeof(float)}),nameof(BeforeStep),nameof(AfterStep));
        Hook(AccessTools.Method(typeof(Submarine),"UpdateTransform"),post:nameof(Interpolate));
        Hook(AccessTools.Method(typeof(Submarine),"Remove",Type.EmptyTypes),nameof(Removing));
        Hook(AccessTools.Method(typeof(SubmarineBody),"SetPosition"),nameof(SetPosition));
        Hook(AccessTools.Method(typeof(DockingPort),"Dock",new[]{typeof(DockingPort)}),nameof(Dock));
        Hook(AccessTools.PropertyGetter(typeof(Entity),"WorldPosition"),post:nameof(EntityWorld));
        Hook(AccessTools.PropertyGetter(typeof(Ragdoll),"WorldPosition"),post:nameof(RagdollWorld));
        Hook(AccessTools.PropertyGetter(typeof(Limb),"WorldPosition"),post:nameof(LimbWorld));
        Hook(AccessTools.PropertyGetter(typeof(Character),"CursorWorldPosition"),post:nameof(EntityWorld));
        Hook(AccessTools.Method(typeof(Hull),"FindHull"),nameof(FindHull));
        Hook(AccessTools.Method(typeof(Hull),"FindHullUnoptimized"),nameof(FindUnoptimized));
        Hook(AccessTools.Method(typeof(Gap),"FindAdjacent"),nameof(Adjacent));
        Hook(AccessTools.Method(typeof(Item),"IsInsideTrigger",new[]{typeof(Vector2),typeof(Rectangle).MakeByRefType()}),nameof(Trigger));
        Hook(AccessTools.Method(typeof(Character),"CanInteractWith",new[]{typeof(Item),typeof(float).MakeByRefType(),typeof(bool),typeof(bool)}),
             nameof(LocalInteraction),final:nameof(EndLocal));
        Hook(AccessTools.Method(typeof(Turret),"GetBarrelFiringPosition"),post:nameof(Barrel));
        Hook(AccessTools.Method(typeof(Turret),"GetFixedFiringPosition"),post:nameof(Barrel));
        Hook(AccessTools.Method(typeof(Turret),"GetTransformedBarrelWorldPosition"),post:nameof(Barrel));
        Hook(AccessTools.Method(typeof(Turret),"Launch"),nameof(Launch));
        Hook(AccessTools.Method(typeof(Controller),"SecondaryUse"),nameof(ControllerLocal),post:nameof(ControllerCamera),final:nameof(EndLocal));
        Hook(AccessTools.Method(typeof(Ragdoll),"FindHull"),nameof(BeforeHullChange),nameof(AfterHullChange));
    }
    private static void Barrel(Turret __instance,ref Vector2 __result) => Correct(__instance.Item.Submarine,ref __result);
    private static void Launch(Turret __instance,ref float? launchRotation)
    {
        if (TryFrame(__instance.Item.Submarine,out var f)) launchRotation=(launchRotation??__instance.FiringRotation)-f.Angle;
    }
    private static void ControllerCamera(Controller __instance,Character? character,bool __result)
    {
#if CLIENT
        if (__result && character==Character.Controlled && character?.ViewTarget is Item focus &&
            Owns(__instance.Item.Submarine) && TryFrame(focus.Submarine,out var frame))
            GameMain.GameScreen.Cam.TargetPos=frame.WorldPoint(focus.Position);
#endif
    }
    private static void ControllerLocal(Controller __instance,Character? character,out bool __state)
    {
        __state=Local;
        if (Owns(__instance.Item.Submarine) && character?.Submarine==__instance.Item.Submarine) Local=true;
    }
    private static void Correct(Submarine? sub,ref Vector2 value)
    {
        if (!Local && TryFrame(sub,out var frame)) value=frame.RotateWorldPoint(value);
    }
    private static void EntityWorld(Entity __instance,ref Vector2 __result) => Correct(__instance.Submarine,ref __result);
    private static void RagdollWorld(Ragdoll __instance,ref Vector2 __result) => Correct(__instance.Character.Submarine,ref __result);
    private static void LimbWorld(Limb __instance,ref Vector2 __result) => Correct(__instance.character.Submarine,ref __result);
    private static void LocalInteraction(Character __instance,Item item,out bool __state)
    {
        __state=Local;
        if (Owns(item.Submarine) && item.Submarine==__instance.Submarine) Local=true;
    }
    private static void EndLocal(bool __state) => Local=__state;

    private static Vector2 GridPoint(Vector2 world,Submarine? sub)
    {
        if (sub==null) return world;
        return TryFrame(sub,out var frame) ? frame.InteriorPoint(world) : world-sub.Position;
    }
    private static bool Contains(Hull hull,Vector2 point,bool inclusive)
        => Submarine.RectContains(hull.Rect, GridPoint(point,hull.Submarine),inclusive);
    private static bool FindHull(Vector2 position,Hull? guess,bool useWorldCoordinates,bool inclusive,ref Hull? __result)
    {
        if (Vessel==null && tows.Count==0 || Local || !useWorldCoordinates) return true;
        if (guess!=null && Contains(guess,position,inclusive)) { __result=guess; return false; }
        foreach(var grid in Hull.EntityGrids)
        {
            var point=GridPoint(position,grid.Submarine);
            var entities=grid.GetEntities(point);
            if (entities==null) continue;
            foreach(var entity in entities)
                if (entity is Hull hull && Submarine.RectContains(hull.Rect,point,inclusive))
                { __result=hull; return false; }
        }
        __result=null; return false;
    }
    private static bool FindUnoptimized(Vector2 position,Hull? guess,bool useWorldCoordinates,bool inclusive,ref Hull? __result)
    {
        if (Vessel==null && tows.Count==0 || Local || !useWorldCoordinates) return true;
        if (guess!=null && Hull.HullList.Contains(guess) && Contains(guess,position,inclusive)) { __result=guess; return false; }
        foreach (var hull in Hull.HullList) if (Contains(hull,position,inclusive)) { __result=hull; return false; }
        __result=null; return false;
    }
    private static void Trigger(Item __instance,ref Vector2 worldPosition)
    {
        if (!Local && TryFrame(__instance.Submarine,out var frame)) worldPosition=frame.UnrotateWorldPoint(worldPosition);
    }
    private static bool Adjacent(IEnumerable<Gap> gaps,Vector2 worldPos,float allowedOrthogonalDist,bool allowRoomToRoom,ref Gap? __result)
    {
        if (Vessel==null && tows.Count==0 || Local) return true;
        foreach(var gap in gaps)
        {
            if (gap.Open==0 || gap.IsRoomToRoom && !allowRoomToRoom) continue;
            if (gap.ConnectedWall is { } wall)
            {
                int i=wall.FindSectionIndex(gap.Position);
                if (i>=0 && !wall.SectionBodyDisabled(i)) continue;
            }
            Vector2 point=GridPoint(worldPos,gap.Submarine);
            var r=gap.Rect;
            if ((gap.IsHorizontal || gap.IsDiagonal) && point.Y<r.Y && point.Y>r.Y-r.Height && Math.Abs(r.Center.X-point.X)<allowedOrthogonalDist ||
                (!gap.IsHorizontal || gap.IsDiagonal) && point.X>r.X && point.X<r.Right && Math.Abs(r.Y-r.Height/2-point.Y)<allowedOrthogonalDist)
            { __result=gap; return false; }
        }
        __result=null; return false;
    }
    // A live interior body already has local coordinates. In particular do not rely on
    // Entity.WorldPosition (which may have been inlined before late hook activation).
    private static bool InteriorItem(Item __instance,ref Hull? __result)
    {
        if(!Owns(__instance.Submarine) || __instance.ParentInventory!=null ||
           __instance.body is not { Enabled:true } body || body.Submarine!=__instance.Submarine)return true;
        var local=ConvertUnits.ToDisplayUnits(body.SimPosition);
        var h=Hull.FindHull(local,__instance.CurrentHull,useWorldCoordinates:false,inclusive:true);
        if(h==null || h.Submarine!=__instance.Submarine)return true;
        __instance.CurrentHull=__result=h;
        return false;
    }
    private readonly record struct BodyState(Submarine? Owner,Vector2 Position,Vector2 Velocity,float Angle,float Spin,bool Valid);
    private static void BeforeItemTransfer(Item __instance,out BodyState __state)
    {
        __state=default;
        if(Vessel==null && tows.Count==0 || __instance.ParentInventory!=null ||
           __instance.body is not {Enabled:true,BodyType:BodyType.Dynamic} p || p.Submarine!=__instance.Submarine)return;
        __state=new(p.Submarine,p.SimPosition,p.LinearVelocity,p.Rotation,p.AngularVelocity,true);
    }
    private static void AfterItemTransfer(Item __instance,BodyState __state)
    {
        if(!__state.Valid || __instance.Submarine==__state.Owner || __instance.body is not {} p ||
           !TryFrame(__state.Owner??__instance.Submarine,out var f))return;
        bool leaving=Owns(__state.Owner) && __instance.Submarine==null;
        if(!leaving && (__state.Owner!=null || !Owns(__instance.Submarine)))return;
        var ship=(__state.Owner??__instance.Submarine)!.PhysicsBody.FarseerBody;
        var origin=ship.GetLinearVelocityFromWorldPoint(ship.Position);
        var local=leaving?__state.Position:f.SimToInterior(__state.Position);
        __instance.SetTransform(leaving?f.SimToWorld(local):local,
            leaving?f.WorldAngle(__state.Angle):f.InteriorAngle(__state.Angle),findNewHull:false);
        p.LinearVelocity=leaving?f.WorldVelocity(__state.Velocity,local,origin,ship.AngularVelocity)
            :f.InteriorVelocity(__state.Velocity,local,origin,ship.AngularVelocity);
        p.AngularVelocity=__state.Spin+(leaving?ship.AngularVelocity:-ship.AngularVelocity);
        p.UpdateDrawPosition(false);
    }
    private static void BeforeHullChange(Ragdoll __instance,ref Vector2? worldPosition,out Submarine? __state)
    {
        __state=__instance.CurrentHull?.Submarine;
        if(!Local && worldPosition==null && TryFrame(__state,out var frame))
            worldPosition=frame.WorldPoint(ConvertUnits.ToDisplayUnits(__instance.Collider.SimPosition));
    }
    private static void AfterHullChange(Ragdoll __instance,Submarine? __state,bool setSubmarine)
    {
        var next=__instance.CurrentHull?.Submarine;
        if (!setSubmarine || next==__state || Vessel==null && tows.Count==0 || !Owns(next) && !Owns(__state)) return;
        // The native transition has already translated the bodies and added/subtracted submarine velocity.
        // Reconstruct each body's previous local pose and publish it once in the new frame.
        Vector2 oldOffset=__state?.Position ?? Vector2.Zero, newOffset=next?.Position ?? Vector2.Zero;
        bool leaving=Owns(__state);
        if (!TryFrame(leaving?__state:next,out var f)) return;
        var ship=(leaving?__state:next)!.PhysicsBody.FarseerBody;
        void Transfer(PhysicsBody p)
        {
            var b=p.FarseerBody;
            var worldChart=p.Position+newOffset;
            var interior=leaving ? worldChart-oldOffset : f.InteriorPoint(worldChart);
            var destination=leaving ? f.WorldPoint(interior)-newOffset : interior;
            // Ragdoll.Teleport translates all bodies but adjusts only limb velocities.
            var nativeDelta=ReferenceEquals(p,__instance.Collider)?Vector2.Zero:
                leaving && next==null?__state!.Velocity:__state==null && !leaving?-next!.Velocity:Vector2.Zero;
            var origin=ship.GetLinearVelocityFromWorldPoint(ship.Position);
            var relative=p.LinearVelocity-nativeDelta;
            var velocity=leaving ? f.WorldVelocity(relative,ConvertUnits.ToSimUnits(interior),origin,ship.AngularVelocity)
                : f.InteriorVelocity(relative,ConvertUnits.ToSimUnits(interior),origin,ship.AngularVelocity);
            b.SetTransform(ConvertUnits.ToSimUnits(destination),leaving?f.WorldAngle(b.Rotation):f.InteriorAngle(b.Rotation));
            b.LinearVelocity=velocity; b.AngularVelocity+=leaving?ship.AngularVelocity:-ship.AngularVelocity;
            p.UpdateDrawPosition(false);
        }
        Transfer(__instance.Collider);
        foreach(var limb in __instance.Limbs) if (!limb.IsSevered && limb.body!=null) Transfer(limb.body);
    }
}
