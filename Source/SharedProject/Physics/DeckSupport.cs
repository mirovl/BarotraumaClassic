using System;
using Barotrauma;
using BarotraumaLegacyRestoration.Animation;
using FarseerPhysics;
using Microsoft.Xna.Framework;

namespace BarotraumaLegacyRestoration.PhysicsFoundation;

internal static partial class HullRoll
{
    // Do not change the baseline upright controller or the owner of medical poses.
    // The game's transient stagger walk uses upright local motor axes.
    // Test the frame independently of animation selection to avoid recursion.
    internal static bool NeedsCeilingFrame(HumanoidAnimController a) =>
        Wide && Owns(a.CurrentHull?.Submarine) && !a.InWater && !a.IsClimbing &&
        a.Character.SelectedSecondaryItem==null && TryFrame(a.CurrentHull?.Submarine,out var frame) &&
        frame.InteriorVector(Vector2.UnitY).Y<.45f;
    internal static bool Steep(Ragdoll r,out Vector2 up)
    {
        up=Vector2.UnitY;
        if(!Owns(r.CurrentHull?.Submarine) || !Wide || r is not HumanoidAnimController anim ||
           !TryFrame(r.CurrentHull?.Submarine,out var f) || !LegacyHumanoidAnimEngine.ShouldUseLegacyEngine(anim))return false;
        up=f.InteriorVector(Vector2.UnitY);
        return up.Y<.45f;
    }
    private static void SuspendLift(Ragdoll __instance,ref bool ___levitatingCollider,out bool __state)
    {
        __state=___levitatingCollider && Steep(__instance,out _);
        if(__state)___levitatingCollider=false;
    }
    private static void RestoreLift(bool __state,ref bool ___levitatingCollider)
    {
        if(__state)___levitatingCollider=true;
    }
    private static void CheckSupport(Ragdoll __instance,ref bool ___onGround)
    {
        if(!Steep(__instance,out var up))return;
        ___onGround=up.Y<-.72f && Ceiling(__instance,out _);
    }
    internal static bool Ceiling(Ragdoll actor,out float distance)=>Ceiling(actor,out distance,out _);
    internal static bool Ceiling(Ragdoll actor,out float distance,out Vector2 surface)
    {
        Vector2 closestNormal=-Vector2.UnitY;
        var c=actor.Collider;
        float reach=c.Height*.5f+c.Radius+actor.ColliderHeightFromFloor+.12f;
        float closest=reach;
        bool hit=false;
        GameMain.World.RayCast((fixture,point,normal,fraction)=>
        {
            if(fixture.IsSensor || (fixture.CollisionCategories & Physics.CollisionWall)==0 ||
               normal.Y>-.72f || fixture.Body.UserData is Submarine)return -1;
            if(fraction*reach<=closest){closest=fraction*reach;closestNormal=normal;}
            hit=true;
            return fraction;
        },c.SimPosition,c.SimPosition+Vector2.UnitY*reach);
        distance=closest;surface=closestNormal;
        return hit;
    }
}
