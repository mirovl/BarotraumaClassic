using System;
using System.Collections.Generic;
using System.Linq;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace BarotraumaLegacyRestoration.Campaign;

internal static class WorldValidation
{
    // Called after native gate, faction, quota and endgame assignment, before the first save.
    internal static string? Check(Map map)
    {
        if(map.EndLocations.Count==0 || map.Locations.Count==0) return "Missing endpoint";
        var start=map.Locations.MinBy(l=>l.MapPosition.X)!;
        if(!start.Type.HasOutpost || start.Connections.Count(c=>!c.Locked)<2) return "Invalid departure";
        int last=map.GenerationParams.DifficultyZones;
        if(map.EndLocations.Count!=map.EndLocations[0].Biome.EndBiomeLocationCount ||
           map.EndLocations.Any(l=>!l.Biome.IsEndBiome || map.GetZoneIndex(l.MapPosition.X)!=last) ||
           map.EndLocations.Skip(1).Any(l=>l.Connections.Count!=0)) return "Incorrect scripted end sequence";
        var ids=map.Locations.Select((l,i)=>(l,i)).ToDictionary(x=>x.l,x=>x.i);
        var distinct=new HashSet<(int,int)>();
        var gates=new int[last];
        foreach(var edge in map.Connections)
        {
            var a=edge.Locations[0]; var b=edge.Locations[1];
            if(!ids.TryGetValue(a,out int i) || !ids.TryGetValue(b,out int j) || i==j ||
               !distinct.Add((Math.Min(i,j),Math.Max(i,j))) || !a.Connections.Contains(edge) ||
               !b.Connections.Contains(edge) || edge.LevelData==null) return "Invalid connection";
            int x=map.GetZoneIndex(a.MapPosition.X), y=map.GetZoneIndex(b.MapPosition.X);
            int boundary=Math.Min(x,y);
            if(Math.Abs(x-y)>1) return "Skipped region";
            if(x==y || Math.Max(x,y)==last) continue;
            if(map.GenerationParams.GateCount[boundary]>0 && (!edge.Locked || !(x<y?a:b).IsGateBetweenBiomes))
                return "Unlocked biome shortcut";
            gates[boundary]++;
        }
        for(int i=1;i<last-1;i++)
            if(gates[i]!=Math.Max(1,map.GenerationParams.GateCount[i])) return "Gate count differs";
        for(int i=0;i<map.Locations.Count;i++)
        {
            var pos=map.Locations[i].MapPosition;
            if(!(pos.X>0 && pos.X<map.Width && pos.Y>0 && pos.Y<map.Height)) return "Out of bounds";
            for(int j=0;j<i;j++)
                if(Vector2.DistanceSquared(pos,map.Locations[j].MapPosition)<WorldGraph.Clearance*WorldGraph.Clearance)
                    return "Location clearance";
        }
        // Simulate each permitted frontier independently, without changing actual locks or reputation.
        for(int through=1;through<last;through++)
        {
            var visited=new HashSet<Location>{start};
            var queue=new Queue<Location>();
            queue.Enqueue(start);
            while(queue.TryDequeue(out var here))
                foreach(var c in here.Connections)
                {
                    var next=c.OtherLocation(here);
                    if(c.Locked && Math.Min(map.GetZoneIndex(here.MapPosition.X),map.GetZoneIndex(next.MapPosition.X))>=through)
                        continue;
                    if(visited.Add(next))queue.Enqueue(next);
                }
            foreach(var l in map.Locations)
            {
                if(l.Biome.IsEndBiome) continue;
                int zone=map.GetZoneIndex(l.MapPosition.X);
                if(zone<=through && !visited.Contains(l))return "Inaccessible region";
                if(zone>through && map.GenerationParams.GateCount[through]>0 && visited.Contains(l))return "Gate bypass";
            }
            if(through==last-1 && !visited.Contains(map.EndLocations[0])) return "Final approach disconnected";
        }
        return null;
    }
}