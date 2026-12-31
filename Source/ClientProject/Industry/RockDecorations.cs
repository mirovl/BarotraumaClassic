using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Barotrauma;
using Barotrauma.Lights;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Voronoi2;

namespace BarotraumaLegacyRestoration.Industry;

// Remember the native generator's actual attachment, including prefabs with a random normal offset.
internal static class RockDecorations
{
    private sealed class State
    {
        internal readonly Dictionary<Point,List<(Vector2 point,LevelObject obj)>> Anchors=new();
        internal readonly HashSet<LevelObject> Hidden=new();
        internal readonly Dictionary<LightSource,bool> Lights=new();
    }
    private static readonly ConditionalWeakTable<Level,State> states=new();
    private static readonly Type? Spawn=AccessTools.Inner(typeof(LevelObjectManager),"SpawnPosition");
    private static readonly FieldInfo? Edge=Spawn==null?null:AccessTools.Field(Spawn,"GraphEdge");
    private static readonly FieldInfo? Types=Spawn==null?null:AccessTools.Field(Spawn,"SpawnPosTypes");
    private static readonly Action<LevelObject,bool>? SetVisible =
        AccessTools.PropertySetter(typeof(LevelObject),nameof(LevelObject.CanBeVisible))?.CreateDelegate<Action<LevelObject,bool>>();
    [ThreadStatic] internal static GraphEdge? Placing;
    private static Point Tile(Vector2 p)=>new((int)MathF.Floor(p.X/256),(int)MathF.Floor(p.Y/256));
    internal static GraphEdge? Attachment(object? position)
    {
        const LevelObjectPrefab.SpawnPosType walls=LevelObjectPrefab.SpawnPosType.Wall|LevelObjectPrefab.SpawnPosType.NestWall;
        return position!=null && Types?.GetValue(position) is List<LevelObjectPrefab.SpawnPosType> types && types.Any(type=>(type&walls)!=0)
            ? Edge?.GetValue(position) as GraphEdge:null;
    }
    internal static void Record(Level level,LevelObject obj)
    {
        if(SetVisible==null || !obj.CanBeVisible || Placing is not {} edge || obj.Position.Z>=0 || obj.PhysicsBody!=null || obj.Triggers?.Count>0)return;
        Vector2 a=edge.Point1, axis=edge.Point2-a, p=new(obj.Position.X,obj.Position.Y);
        if(axis.LengthSquared()<.01f)return;
        var support=a+axis*Math.Clamp(Vector2.Dot(p-a,axis)/axis.LengthSquared(),0,1);
        var state=states.GetOrCreateValue(level);
        var key=Tile(support);
        if(!state.Anchors.TryGetValue(key,out var anchors))state.Anchors.Add(key,anchors=new());
        anchors.Add((support,obj));
    }
    internal static void Cut(Level level,RockBox box)
    {
        if(!states.TryGetValue(level,out var state))return;
        var low=Tile(new(box.Left,box.Bottom));var high=Tile(new(box.Right,box.Top));
        for(int x=low.X;x<=high.X;x++)
        for(int y=low.Y;y<=high.Y;y++)
        {
            if(!state.Anchors.TryGetValue(new Point(x,y),out var anchors))continue;
            foreach(var (p,obj) in anchors)
            {
                if(p.X<box.Left || p.X>box.Right || p.Y<box.Bottom || p.Y>box.Top || !state.Hidden.Add(obj))continue;
                SetVisible!(obj,false);
                level.LevelObjectManager.ForceRefreshVisibleObjects=true;
                if(obj.LightSources==null)continue;
                foreach(var light in obj.LightSources)if(light!=null){state.Lights.TryAdd(light,light.Enabled);light.Enabled=false;}
            }
        }
    }
    internal static void Release(Level? level,bool restore)
    {
        if(level==null || !states.TryGetValue(level,out var state))return;
        if(restore)
        {
            foreach(var obj in state.Hidden)SetVisible!(obj,true);
            foreach(var pair in state.Lights)pair.Key.Enabled=pair.Value;
            if(state.Hidden.Count>0)level.LevelObjectManager.ForceRefreshVisibleObjects=true;
        }
        states.Remove(level);
    }
}
[HarmonyPatch(typeof(LevelObjectManager),"PlaceObject")]
internal static class RockAttachmentScope
{
    static void Prefix(object? spawnPosition,out GraphEdge? __state)
    {
        __state=RockDecorations.Placing;RockDecorations.Placing=RockDecorations.Attachment(spawnPosition);
    }
    static void Finalizer(GraphEdge? __state)=>RockDecorations.Placing=__state;
}
[HarmonyPatch(typeof(LevelObjectManager),"AddObject")]
internal static class RockAttachmentRegistration
{
    static void Postfix(LevelObject newObject,Level level)=>RockDecorations.Record(level,newObject);
}
