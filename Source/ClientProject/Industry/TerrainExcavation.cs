using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using Barotrauma;
using BarotraumaLegacyRestoration.Configuration;
using BarotraumaLegacyRestoration.Core;
using FarseerPhysics;
using FarseerPhysics.Collision;
using FarseerPhysics.Dynamics;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Voronoi2;

namespace BarotraumaLegacyRestoration.Industry;

internal static class TerrainExcavation
{
    private static readonly FieldInfo Bodies=AccessTools.Field(typeof(Level),"bodies");
    private static readonly Dictionary<VoronoiCell,RockCell> cells=new();
    private static readonly HashSet<RockBox> cuts=new();
    private static RockMesh? mesh;
    private static Level? level;
    private static string? failure;
    private static double lastEdit = double.NegativeInfinity;
    internal static double LastRemovedArea { get; private set; }
    internal static double LastMilliseconds { get; private set; }
    internal static bool Excavated(RockBox box)=>cuts.Contains(box) || cuts.Contains(RockBox.At(box.Centre,Vector2.Zero));
    internal static bool Busy => mesh is { Ready:false } || GameMain.World.IsLocked || Timing.TotalTime-lastEdit<.10;
    internal static int Count => cuts.Count;
    internal static string Status => $"Terrain: {Count} cuts in {cells.Count} cells; last {LastMilliseconds:F1} ms; {failure ?? (GameMain.NetworkMember!=null?"multiplayer locked":LegacyConfig.TerrainSetting?.Value==true?"enabled":"disabled")}";
    // The generator marks even interior, upper-half cells OutsideLevel, then
    // clears the flag only on edges shared with path cells. A wall can have
    // both kinds of edge. Protect the actual footprint in Protected(), not the
    // whole Voronoi owner. Native barriers and extra walls are not cave cells.
    private static bool StaticRock(Fixture? fixture, VoronoiCell cell) =>
        fixture?.Body is { BodyType: BodyType.Static } body && body == cell.Body &&
        cell.CellType == CellType.Solid && cell.Translation == Vector2.Zero && !cell.IsDestructible;

    internal static bool Allowed(Level world,Fixture? fixture,RockBox box)
    {
        if(GameMain.NetworkMember!=null || world!=Level.Loaded || LegacyConfig.TerrainSetting?.Value!=true ||
            fixture?.UserData is not VoronoiCell cell || !StaticRock(fixture,cell)) return false;
        if(level!=world){Clear(false);level=world;}
        if(!RockMesh.Bound || Bodies==null){failure="terrain data bindings unavailable";return false;}
        if(failure!=null || cuts.Count>=4096 || cuts.Contains(box)) return false;
        if(!((List<Body>)Bodies.GetValue(world)!).Contains(cell.Body) || Protected(world,box))return false;
        try {mesh??=new RockMesh(world);}
        catch(Exception ex){failure=ex.Message;LegacyLogger.Error("Terrain preparation unavailable",ex);return false;}
        return true;
    }
    internal static void PrepareStep()
    {
        if(mesh is not { Ready:false } || failure!=null)return;
        try{mesh.PrepareStep();}
        catch(Exception ex){failure=ex.Message;LegacyLogger.Error("Terrain preparation failed",ex);}
    }
    private static bool Protected(Level world,RockBox box)
    {
        var p=box.Centre;
        if(box.Left<600 || box.Right>world.LevelData.Size.X-600 || box.Bottom<600 || box.Top>world.LevelData.Size.Y-600) return true;
        if(Vector2.DistanceSquared(p,world.StartPosition)<1800*1800 || Vector2.DistanceSquared(p,world.EndPosition)<1800*1800) return true;
        foreach(var s in Submarine.Loaded)
        {
            if(s.Info.Type==SubmarineType.Player && !s.Info.IsOutpost)continue;
            var r=s.Borders;
            var q=p-s.WorldPosition;
            if(q.X>=r.X-450 && q.X<=r.Right+450 && q.Y>=r.Y-r.Height-450 && q.Y<=r.Y+450)return true;
        }
        foreach(var ruin in world.Ruins)
        {
            var r=ruin.Area;
            if(p.X>=r.Left-400 && p.X<=r.Right+400 && p.Y>=r.Top-400 && p.Y<=r.Bottom+400) return true;
        }
        const Level.PositionType critical=Level.PositionType.Outpost|Level.PositionType.BeaconStation|Level.PositionType.Ruin|Level.PositionType.Wreck;
        foreach(var landmark in world.PositionsOfInterest)
            if((landmark.PositionType & critical)!=0 && Vector2.DistanceSquared(p,landmark.Position.ToVector2())<900*900)return true;
        return false;
    }
    internal static bool Cut(Level world,Fixture fixture,RockBox box)
    {
        if(!Allowed(world,fixture,box) || Busy) return false;
        var watch=Stopwatch.StartNew();
        var modified=new List<RockCell.Change>();
        try
        {
            var area=new AABB(ConvertUnits.ToSimUnits(new Vector2(box.Left,box.Bottom)),ConvertUnits.ToSimUnits(new Vector2(box.Right,box.Top)));
            var owners=new HashSet<VoronoiCell>();
            var bodies=(List<Body>)Bodies.GetValue(world)!;
            bool blocked=false;
            GameMain.World.QueryAABB(f=>{
                if(f.UserData is VoronoiCell owner)
                {
                    if(!StaticRock(f,owner) || !bodies.Contains(f.Body)){blocked=true;return false;}
                    owners.Add(owner);
                }
                if(f.Body.UserData is Item { IsSalvageMissionItem:true }) {blocked=true;return false;}
                return true;
            },ref area);
            if(blocked || !owners.Contains((VoronoiCell)fixture.UserData)) return false;
            foreach(var owner in owners)
            {
                if(!cells.TryGetValue(owner,out var c))c=new RockCell(owner);
                var plan=c.Prepare(box);
                if(plan!=null)modified.Add(plan);
            }
            if(modified.Count==0 || cells.Count+modified.Count>2048) return false;
            mesh ??= new RockMesh(world);
            using var geometry=new RockMesh.Change(mesh,box);
            try {foreach(var change in modified)change.Swap();}
            catch {for(int i=modified.Count-1;i>=0;i--)modified[i].Undo();throw;}
            foreach(var change in modified){change.Publish();cells[change.Owner.Cell]=change.Owner;}
            geometry.Publish();
            LastRemovedArea = modified.Sum(c => c.RemovedArea);
            cuts.Add(box);RockDecorations.Cut(world,box);RockWorkProgress.Completed(box);lastEdit=Timing.TotalTime;
            LastMilliseconds=watch.Elapsed.TotalMilliseconds;
            return true;
        }
        catch(TerrainLimitException){return false;}
        catch(Exception ex){failure=ex.GetType().Name+": "+ex.Message;LegacyLogger.Error("Terrain excavation suspended for this level",ex);return false;}
    }
    internal static bool Point(VoronoiCell cell,Vector2 point,ref bool result)
    {
        if(!cells.TryGetValue(cell,out var state))return true;
        result=state.Contains(point);return false;
    }
    internal static bool Normal(GraphEdge edge,VoronoiCell cell,ref Vector2 normal)
    {
        return cell==null || !cells.TryGetValue(cell,out var state) || !state.Normals.TryGetValue(edge,out normal);
    }
    internal static RockMesh? ForRenderer(LevelRenderer renderer)=>Count!=0 && level?.Renderer==renderer?mesh:null;
    internal static void End(Level ending){RockDecorations.Release(ending,false);if(level==ending)Clear(false);else TerrainWork.Reset();}
    internal static void Dispose(){RockDecorations.Release(Level.Loaded,true);Clear(true);}
    private static void Clear(bool restore)
    {
        if(restore && level!=null && level==Level.Loaded)foreach(var c in cells.Values)c.Restore();
        TerrainWork.Reset();
        LastRemovedArea=0;
        mesh?.Dispose();mesh=null;cells.Clear();cuts.Clear();level=null;failure=null;lastEdit=double.NegativeInfinity;LastMilliseconds=0;
    }
}

[HarmonyPatch(typeof(VoronoiCell),nameof(VoronoiCell.IsPointInside))]
static class ExcavatedCellQuery
{
    static bool Prefix(VoronoiCell __instance,Vector2 point,ref bool __result)=>TerrainExcavation.Point(__instance,point,ref __result);
}
[HarmonyPatch(typeof(GraphEdge),nameof(GraphEdge.GetNormal),new[]{typeof(VoronoiCell)})]
static class ExcavatedEdgeNormal
{
    static bool Prefix(GraphEdge __instance,VoronoiCell cell,ref Vector2 __result)=>TerrainExcavation.Normal(__instance,cell,ref __result);
}
[HarmonyPatch(typeof(Level),nameof(Level.Remove))]
static class ExcavationRoundEnd
{
    static void Prefix(Level __instance)=>TerrainExcavation.End(__instance);
}
[HarmonyPatch(typeof(LevelRenderer),nameof(LevelRenderer.RenderWalls))]
static class ExcavatedWallDrawing
{
    static void Prefix(LevelRenderer __instance,Camera cam,List<LevelWallVertexBuffer> ___vertexBuffers,out List<LevelWallVertexBuffer>? __state)
    {
        var mesh=TerrainExcavation.ForRenderer(__instance);
        __state=mesh?.Originals;
        mesh?.Select(cam,___vertexBuffers);
    }
    static void Finalizer(List<LevelWallVertexBuffer> ___vertexBuffers,List<LevelWallVertexBuffer>? __state)
    {
        if(__state==null)return;
        ___vertexBuffers.Clear();___vertexBuffers.AddRange(__state);
    }
}
