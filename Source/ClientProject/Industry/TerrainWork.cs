using System;
using System.Collections.Generic;
using Barotrauma;
using Barotrauma.Items.Components;
using BarotraumaLegacyRestoration.Configuration;
using FarseerPhysics;
using FarseerPhysics.Dynamics;
using Microsoft.Xna.Framework;
using Voronoi2;

namespace BarotraumaLegacyRestoration.Industry;

internal enum TerrainMethod { Drill, Saw, Cutter, Projectile, Explosion, Collision }

internal static class TerrainWork
{
    internal static bool Active => Level.Loaded != null && GameMain.NetworkMember == null &&
        LegacyConfig.TerrainSetting?.Value == true && GameMain.GameSession != null;
    internal static float Hardness(Level level) => level.LevelData.Biome.Identifier == "coldcaverns" ? 1f : 5f/3f;
    private readonly record struct Job(RockBox Box, Vector2 Hit, Vector2 Axis, Fixture Fixture, TerrainMethod Source, double Expires);
    
    private static readonly List<Job> waiting = new();
    private static readonly Dictionary<ushort,double> cutterProgress = new();
    private static readonly double[,] recovered = new double[6,2];
    private static int products, loose, industrialStone;
    internal static int Products => products;
    internal static int Queued => waiting.Count;
    internal static int BlastSerial { get; set; }
    internal static void Reset()
    {
        waiting.Clear(); cutterProgress.Clear(); RockWorkProgress.Reset(); Array.Clear(recovered); products=loose=industrialStone=0;
        TerrainContacts.Clear();
    }

    internal static bool Ray(Vector2 from,Vector2 to,Body? required,out Fixture? surface,out Vector2 point)
    {
        Fixture? found=null; Vector2 hit=default;
        if (from==to) {surface=null;point=default;return false;}
        GameMain.World.RayCast((f,p,normal,t) => {
            if(f.IsSensor || f.UserData is not VoronoiCell || required!=null && f.Body!=required) return -1;
            found=f;hit=ConvertUnits.ToDisplayUnits(p);return t;
        },ConvertUnits.ToSimUnits(from),ConvertUnits.ToSimUnits(to),Category.Cat8|Category.Cat1);
        surface=found; point=hit;return found!=null;
    }

    // Match PickBodies(allowInsideFixture: true). A plain Farseer ray only
    // reports entries and can skip the triangle containing the actual nozzle.
    // Use this path only for a zero-fraction hit already accepted by FixBody.
    private static Fixture? AtNozzle(Body target, Vector2 simPoint)
    {
        Fixture? found=null;
        Vector2 epsilon=Vector2.One*.001f;
        var bounds=new FarseerPhysics.Collision.AABB(simPoint-epsilon,simPoint+epsilon);
        target.GetTransform(out var transform);
        GameMain.World.QueryAABB(f=>{
            if(f.Body!=target || f.IsSensor || f.UserData is not VoronoiCell ||
               !f.Shape.TestPoint(ref transform,ref simPoint))return true;
            found=f;
            return false;
        },ref bounds);
        return found;
    }

    internal static void Heat(RepairTool tool,Body target,Vector2 start,Vector2 end,Vector2 pickedSim,float dt)
    {
        if(!float.IsFinite(dt) || dt<=0 || !float.IsFinite(pickedSim.X+pickedSim.Y))return;
        Vector2 hit=ConvertUnits.ToDisplayUnits(pickedSim);
        Fixture? f=hit==start ? AtNozzle(target,pickedSim) : null;
        // A body may contain several cells. Keep the nearest real fixture for
        // ordinary contacts, within exactly the segment used by RepairTool.
        if(f==null && (!Ray(start,end,null,out f,out hit) || f?.Body!=target))return;
        var direction=Vector2.Normalize(end-start);
        var box=RockBox.At(hit,direction,48);
        var level=Level.Loaded;
        if(!TerrainExcavation.Allowed(level,f,box))return;
        ushort id=tool.Item.ID;
        double now=Timing.TotalTime;
        if(cutterProgress.TryGetValue(id,out var previous) && previous==now)return;
        if(cutterProgress.Count>=64 && !cutterProgress.ContainsKey(id))return;
        cutterProgress[id]=now;
        float work=Math.Min(dt,.1f)*Math.Clamp(-tool.LevelWallFixAmount/5f,.2f,2f)/(3.6f*Hardness(level));
        if(RockWorkProgress.Add(box,work,hit)<1f)return;
        Enqueue(f!,box,hit,direction,TerrainMethod.Cutter);
    }

    internal static void Impact(Fixture f,Vector2 hit,Vector2 axis,TerrainMethod method,float strength)
    {
        if(!Active || !float.IsFinite(strength) || axis.LengthSquared()<.001f) return;
        float threshold=method==TerrainMethod.Explosion?18:32;
        if(strength<threshold*Hardness(Level.Loaded))return;
        axis.Normalize();
        var box=RockBox.At(hit,axis,96);
        if(TerrainExcavation.Allowed(Level.Loaded,f,box))Enqueue(f,box,hit,axis,method);
    }

    private static void Enqueue(Fixture f,RockBox box,Vector2 hit,Vector2 axis,TerrainMethod method)
    {
        if(waiting.Count>=64 || waiting.Exists(j=>j.Box==box))return;
        waiting.Add(new(box,hit,axis,f,method,Timing.TotalTime+3));
    }

    internal static void Update(Level level)
    {
        if(!Active){ waiting.Clear();cutterProgress.Clear();TerrainContacts.Clear();return; }
        TerrainExcavation.PrepareStep();
        RockWorkProgress.PruneBars();
        TerrainContacts.Drain();
        if(cutterProgress.Count>0)
        {
            // Recycle abandoned progress without retaining tools or characters.
            ushort expired=0;bool found=false;
            foreach(var pair in cutterProgress)if(Timing.TotalTime-pair.Value>1){expired=pair.Key;found=true;break;}
            if(found)cutterProgress.Remove(expired);
        }
        if(TerrainExcavation.Busy)return;
        while(waiting.Count>0)
        {
            var j=waiting[0];waiting.RemoveAt(0);
            if(j.Expires<Timing.TotalTime)continue;
            var fixture=j.Fixture;
            if(fixture.Body==null && !Ray(j.Hit-j.Axis*4,j.Hit+j.Axis*4,null,out fixture,out _))continue;
            if(Commit(level,fixture!,j.Box,j.Source,j.Hit-j.Axis*12,null))break;
        }
    }

    internal static bool Commit(Level level,Fixture fixture,RockBox box,TerrainMethod method,Vector2 drop,Item? rig)
    {
        if(!TerrainExcavation.Cut(level,fixture,box))return false;
        // Credit only the physical intersection published by this successful transaction.
        bool ice=false;
        foreach(var cave in level.Caves)
        {
            if(cave.CaveGenerationParams.Identifier=="icecave" && cave.Area.Contains(box.Centre.ToPoint())){ice=true;break;}
        }
        if(Entity.Spawner==null || products>=256)return true;
        bool industrial=method is TerrainMethod.Drill or TerrainMethod.Saw;
        double unit=industrial ? 7600 : method==TerrainMethod.Cutter ? 11500 : 54000;
        ref double credit=ref recovered[(int)method,ice?1:0];
        credit+=Math.Min(TerrainExcavation.LastRemovedArea,(box.Right-box.Left)*(box.Top-box.Bottom));
        int count=(int)(credit/unit);
        credit-=count*unit;
        for(int i=0;i<count && products<256;i++)
        {
            string id=ice?"classiccaveice":"classiccaverock";
            if(!ice && industrial && ++industrialStone%29==0)id="iron";
            var prefab=ItemPrefab.Prefabs[id.ToIdentifier()];
            if(rig?.OwnInventory is {} inv && inv.CanProbablyBePut(prefab))
                Entity.Spawner.AddItemToSpawnQueue(prefab,inv,spawnIfInventoryFull:false);
            else if(loose<64){Entity.Spawner.AddItemToSpawnQueue(prefab,drop);loose++;}
            else break;
            products++;
        }
        return true;
    }
}
