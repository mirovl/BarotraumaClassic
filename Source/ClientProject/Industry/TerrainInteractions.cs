using System;
using System.Collections.Generic;
using Barotrauma;
using Barotrauma.Items.Components;
using FarseerPhysics;
using FarseerPhysics.Dynamics;
using FarseerPhysics.Dynamics.Contacts;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Voronoi2;

namespace BarotraumaLegacyRestoration.Industry;

// FixBody knows the accepted body, but not the beam segment. Preserve each native
// Repair call separately: the game also casts in nearby submarines' local frames.
[HarmonyPatch(typeof(RepairTool), "Repair", new Type[] {typeof(Vector2),typeof(Vector2),typeof(float),typeof(Character),typeof(float),typeof(List<Body>),typeof(float)})]
internal static class CutterBeam
{
    internal readonly record struct Segment(RepairTool? Tool,Vector2 Start,Vector2 End);
    [ThreadStatic] internal static Segment Current;
    private static void Prefix(RepairTool __instance,Vector2 rayStart,Vector2 rayEnd,float maxFraction,out Segment __state)
    {
        __state=Current;
        Current=default;
        if(!TerrainWork.Active || __instance.Item.Prefab.Identifier!="plasmacutter" ||
           __instance.Item.CurrentHull!=null || __instance.LevelWallFixAmount>=0 || !(maxFraction>0))return;
        Vector2 a=ConvertUnits.ToDisplayUnits(rayStart);
        Vector2 b=ConvertUnits.ToDisplayUnits(Vector2.Lerp(rayStart,rayEnd,Math.Min(1,maxFraction)));
        if(float.IsFinite(a.X+a.Y+b.X+b.Y) && Vector2.DistanceSquared(a,b)>.001f)
            Current=new(__instance,a,b);
    }
    private static void Finalizer(Segment __state) => Current=__state;
}

[HarmonyPatch(typeof(RepairTool),"FixBody")]
internal static class CutterRockContact
{
    static void Postfix(RepairTool __instance,Body targetBody,Vector2 hitPosition,float deltaTime)
    {
        var beam=CutterBeam.Current;
        if(beam.Tool!=__instance || targetBody?.UserData is not VoronoiCell)return;
        TerrainWork.Heat(__instance,targetBody,beam.Start,beam.End,hitPosition,deltaTime);
    }
}

[HarmonyPatch(typeof(Projectile),"HandleProjectileCollision")]
internal static class ProjectileRockContact
{
    private readonly record struct ImpactStart(int BlastSerial,Vector2 Position);
    static bool Prefix(Projectile __instance,Fixture target,out ImpactStart __state)
    {
        __state=new(TerrainWork.BlastSerial,__instance.Item.WorldPosition);
        return !RockCell.Retired(target);
    }
    static void Postfix(Projectile __instance,Fixture target,Vector2 collisionNormal,Vector2 velocity,bool __result,ImpactStart __state)
    {
        if(!__result || !TerrainWork.Active || target.UserData is not VoronoiCell ||
            target.Body==null || __instance.Attack==null || TerrainWork.BlastSerial!=__state.BlastSerial)return;
        float strength=Math.Max(__instance.Attack.GetLevelWallDamage(1f),__instance.Attack.GetStructureDamage(1f));
        if(strength<32)return;
        var axis=velocity.LengthSquared()>.01f?Vector2.Normalize(velocity):-collisionNormal;
        if(axis.LengthSquared()<.1f)return;
        axis.Normalize();
        Vector2 pos=__state.Position;
        if(TerrainWork.Ray(pos-axis*96,pos+axis*96,target.Body,out var f,out var hit))
            TerrainWork.Impact(f!,hit,axis,TerrainMethod.Projectile,strength);
    }
}

// A projectile can outlive the triangle it hit. Native Update dereferences lastTarget.Body.
[HarmonyPatch(typeof(Projectile),nameof(Projectile.Update))]
internal static class ProjectileTargetLifetime
{
    static void Prefix(ref Fixture? ___lastTarget)
    {
        if(RockCell.Retired(___lastTarget))___lastTarget=null;
    }
}

[HarmonyPatch(typeof(Explosion),nameof(Explosion.RangedStructureDamage))]
internal static class BlastRockContact
{
    static void Postfix(Vector2 worldPosition,float worldRange,float damage,float levelWallDamage,bool distanceFalloff)
    {
        float strength=Math.Max(levelWallDamage,damage);
        if(!TerrainWork.Active || !float.IsFinite(worldRange) || worldRange<8 || strength<18 ||
            Hull.FindHull(worldPosition)!=null)return;
        TerrainWork.BlastSerial++;
        float radius=Math.Min(worldRange,480);
        int rays=Math.Clamp((int)(radius/14),8,32);
        for(int i=0;i<rays;i++)
        {
            float angle=MathHelper.TwoPi*i/rays;
            var axis=new Vector2(MathF.Cos(angle),MathF.Sin(angle));
            // Back up across the contact plane when the detonation sits exactly on a surface.
            if(!TerrainWork.Ray(worldPosition-axis*2,worldPosition+axis*radius,null,out var f,out var hit))continue;
            float fraction=Vector2.Distance(worldPosition,hit)/worldRange;
            TerrainWork.Impact(f!,hit,axis,TerrainMethod.Explosion,strength*(distanceFalloff?Math.Clamp(1-fraction,0,1):1));
        }
    }
}

[HarmonyPatch(typeof(SubmarineBody),nameof(SubmarineBody.OnCollision))]
internal static class TerrainContacts
{
    private readonly record struct Sample(Contact Contact,Fixture Hull,Fixture Surface,Vector2 Hit,Vector2 Axis,float Closing,float Mass);
    private static readonly List<Sample> samples=new();
    private static readonly Dictionary<Contact,float> impulses=new();
    private static ContactManager? solver;
    internal static void Clear()
    {
        if(solver!=null)solver.PostSolve-=ObserveImpulse;
        solver=null;samples.Clear();impulses.Clear();
    }
    private static void ObserveImpulse(Contact contact,ContactVelocityConstraint constraint)
    {
        if(!impulses.TryGetValue(contact,out var previous))return;
        float amount=0;
        for(int i=0;i<constraint.pointCount;i++)amount+=constraint.points[i].normalImpulse;
        impulses[contact]=Math.Max(previous,amount);
    }
    static void Postfix(bool __result,Fixture f1,Fixture f2,Contact contact)
    {
        if(!__result || !TerrainWork.Active || GameMain.GameSession.RoundDuration<10 ||
            f2.UserData is not VoronoiCell || f2.IsSensor || samples.Count>=32 || contact.Manifold.PointCount==0)return;
        contact.GetWorldManifold(out var axis,out var points);
        if(contact.FixtureA!=f1)axis=-axis;
        var relative=f1.Body.GetLinearVelocityFromWorldPoint(points[0])-f2.Body.GetLinearVelocityFromWorldPoint(points[0]);
        float closing=Vector2.Dot(relative,axis);
        if(closing<6)return;
        if(solver==null){solver=GameMain.World.ContactManager;solver.PostSolve+=ObserveImpulse;}
        if(!impulses.TryAdd(contact,0))return;
        samples.Add(new(contact,f1,f2,ConvertUnits.ToDisplayUnits(points[0]),axis,closing,f1.Body.Mass));
    }
    internal static void Drain()
    {
        while(samples.Count>0)
        {
            int i=samples.Count-1;var s=samples[i];samples.RemoveAt(i);
            var c=s.Contact;
            if(s.Surface.Body==null || !c.Enabled ||
                !(c.FixtureA==s.Hull && c.FixtureB==s.Surface || c.FixtureB==s.Hull && c.FixtureA==s.Surface))continue;
            float impulse=impulses.GetValueOrDefault(c);
            float strength=Math.Min(s.Closing,impulse/Math.Max(1,s.Mass))*MathF.Sqrt(Math.Max(0,s.Mass))*.16f;
            TerrainWork.Impact(s.Surface,s.Hit,s.Axis,TerrainMethod.Collision,strength);
        }
        if(solver!=null)Clear();
    }
}

[HarmonyPatch(typeof(Level),nameof(Level.Update))]
internal static class TerrainWorkBoundary
{
    static void Postfix(Level __instance)=>TerrainWork.Update(__instance);
}
