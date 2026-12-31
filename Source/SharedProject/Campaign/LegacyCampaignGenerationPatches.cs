using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Barotrauma;
using BarotraumaLegacyRestoration.Configuration;
using BarotraumaLegacyRestoration.Core;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Voronoi2;

namespace BarotraumaLegacyRestoration.Campaign;

/// <summary>Build positions and edges before the game assigns locations, gates, factions and campaign levels.</summary>
internal static class LegacyCampaignGenerationManager
{
    internal static readonly MethodInfo Generate = AccessTools.Method(typeof(Map), "Generate", new[] { typeof(CampaignMode) });
    private static readonly PropertyInfo Width = AccessTools.Property(typeof(Map),nameof(Map.Width));
    private static readonly PropertyInfo Height = AccessTools.Property(typeof(Map),nameof(Map.Height));
    internal static bool Bound;
    internal static string? CompatibilityIssue => !Bound ? "No unique map generation call sites." :
        Width?.CanWrite!=true || Height?.CanWrite!=true ? "Map dimensions are read-only." : null;

    internal sealed record Generation(Map Map, WorldProfile Profile, WorldGraph Graph, int OldWidth, int OldHeight);
    [ThreadStatic] internal static Generation? Current;
    [ThreadStatic] private static bool retryNative;
    private static readonly ConditionalWeakTable<Map,Metadata> MetadataByMap = new();
    private sealed record Metadata(string Value);
    internal static bool IsClassic(Map map) => MetadataByMap.TryGetValue(map,out _);
    internal static void Record(Map map,string value)
    {
        MetadataByMap.Remove(map);
        MetadataByMap.Add(map,new(value));
    }
    internal static string? Read(Map map) => MetadataByMap.TryGetValue(map,out var data) ? data.Value : null;

    internal static bool HasConflict()
    {
        if (Compatibility.CompatibilityManager.YieldCampaignTopology ||
            ContentPackageManager.EnabledPackages.Regular.Any(p=>p.UgcId.TryUnwrap(out var id) && id.StringRepresentation=="3855066522"))
            return true;
        var patches=Harmony.GetPatchInfo(Generate);
        if(patches==null) return false;
        // Pure observers (void prefixes without by-ref arguments) cannot cancel native generation.
        bool Foreign(Patch p)=>p.PatchMethod.DeclaringType?.Assembly!=typeof(LegacyCampaignGenerationManager).Assembly;
        return patches.Transpilers.Any(Foreign) || patches.Prefixes.Any(p=>Foreign(p) &&
            (p.PatchMethod.ReturnType==typeof(bool) || p.PatchMethod.GetParameters().Any(a=>a.ParameterType.IsByRef)));
    }

    internal static Generation? Begin(Map map, CampaignMode campaign)
    {
        if(retryNative || Current!=null) return null;
#if CLIENT
        if( !campaign.IsSinglePlayer || GameMain.Client!=null ||
           !LegacyConfig.LegacyCampaignGeneration || CompatibilityIssue!=null) return null;
        if(HasConflict())
        {
            LegacyLogger.Warning("Classic Campaign Map yielded to another active map generator.");
            return null;
        }
        var profile=WorldSettings.Selected;
        if(profile.Size==WorldSize.Vanilla) return null;
        var p=map.GenerationParams;
        var biomes=map.OrderedBiomes.ToList();
        if(p.DifficultyZones!=p.GateCount.Length || Math.Max(p.MinLocationDistance,p.MinConnectionDistance)>=WorldGraph.Clearance ||
            !Enumerable.Range(1,p.DifficultyZones).All(z=>biomes.Any(b=>b.AllowedZones.Contains(z)) &&
                 biomes.Where(b=>b.AllowedZones.Contains(z)).All(b=>b.IsEndBiome==(z==p.DifficultyZones))))
        {
            LegacyLogger.Warning("Custom biome or clearance rules require native map generation.");
            return null;
        }
        try
        {
            int finalCount=biomes.Where(b=>b.IsEndBiome).Max(b=>b.EndBiomeLocationCount);
            var graph=WorldGraph.Plan(map.Seed,profile,p.GateCount,finalCount);
            var state=new Generation(map,profile,graph,map.Width,map.Height);
            Width.SetValue(map,profile.Width);
            Height.SetValue(map,profile.Height);
            return state;
        }
        catch(ArgumentException ex){ LegacyLogger.Warning("Classic map plan declined: "+ex.Message); }
        catch(InvalidOperationException ex){ LegacyLogger.Warning("Classic map plan declined: "+ex.Message); }
#endif
        return null;
    }

    internal static List<GraphEdge> Edges(Voronoi source,List<Vector2> sites,int width,int height)
    {
        if(Current is not { Graph: var graph }) return source.MakeVoronoiGraph(sites,width,height);
        var result=new List<GraphEdge>(graph.Links.Count);
        foreach(var edge in graph.Links)
        {
            var a=graph.Points[edge.A];
            var b=graph.Points[edge.B];
            result.Add(new GraphEdge(new Vector2(a.X,a.Y),new Vector2(b.X,b.Y)));
        }
        return result;
    }

    internal static Location Populate(Vector2 position,int? zone,Identifier? biome,Random rng,bool requireOutpost,
        LocationType? forced,IEnumerable<Location>? locations)
    {
        // Keep registered weights and vanilla's later quota/desired position pass.
        if(Current is { } state && forced==null && zone<state.Map.GenerationParams.DifficultyZones &&
            state.Profile.Outposts>100 && rng.Next(100)<state.Profile.Outposts-100 &&
            LocationType.Prefabs.Any(t=>t.HasOutpost && t.AreaSettings.Any(s=>s.Matches(zone,biome) && s.Commonness>0)))
            requireOutpost=true;
        return Location.CreateRandom(position,zone,biome,rng,requireOutpost,forced,locations);
    }

    internal static void Finish(Generation state,CampaignMode campaign)
    {
        var map=state.Map;
        string? failure=WorldValidation.Check(map);
        if(failure!=null)
        {
            LegacyLogger.Warning($"Rejected map seed={map.Seed}: {failure}. Retrying native generation.");
            Width.SetValue(map,state.OldWidth);
            Height.SetValue(map,state.OldHeight);
            retryNative=true;
            try
            {
                Rand.SetSyncedSeed(ToolBox.StringToInt(map.Seed));
                Generate.Invoke(map,new object[]{campaign});
            }
            finally { retryNative=false; }
            return;
        }
        var p=state.Profile;
        Record(map,FormattableString.Invariant($"{WorldProfile.Format},{p.Size},{p.Width},{p.Height},{p.Density},{p.Outposts},{p.Routes}"));
        LegacyLogger.Info($"Classic Campaign Map {Read(map)} seed={map.Seed} nodes={map.Locations.Count} routes={map.Connections.Count}");
    }
}

[HarmonyPatch(typeof(Map),"Generate")]
internal static class LegacyCampaignGenerationPatch
{
    // Replace two calls in this method only. No global interception of level Voronoi or item/mission generation.
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var code=instructions.ToList();
        var edgeCall=AccessTools.Method(typeof(Voronoi),"MakeVoronoiGraph",new[]{typeof(List<Vector2>),typeof(int),typeof(int)});
        var locationCall=AccessTools.Method(typeof(Location),nameof(Location.CreateRandom));
        var edges=code.Where(i=>i.Calls(edgeCall)).ToList();
        var create=code.Where(i=>i.Calls(locationCall)).ToList();
        LegacyCampaignGenerationManager.Bound=edges.Count==1 && create.Count==1;
        if(LegacyCampaignGenerationManager.Bound)
        {
            Replace(edges[0],nameof(LegacyCampaignGenerationManager.Edges));
            Replace(create[0],nameof(LegacyCampaignGenerationManager.Populate));
        }
        return code;

        static void Replace(CodeInstruction site,string name)
        {
            site.opcode=System.Reflection.Emit.OpCodes.Call;
            site.operand=AccessTools.Method(typeof(LegacyCampaignGenerationManager),name);
        }
    }

    private static void Prefix(Map __instance,CampaignMode campaign,out LegacyCampaignGenerationManager.Generation? __state)
    {
        __state=LegacyCampaignGenerationManager.Begin(__instance,campaign);
        if(__state!=null) LegacyCampaignGenerationManager.Current=__state;
    }

    private static void Postfix(CampaignMode campaign,LegacyCampaignGenerationManager.Generation? __state)
    {
        if(__state==null) return;
        LegacyCampaignGenerationManager.Current=null;
        LegacyCampaignGenerationManager.Finish(__state,campaign);
    }

    private static void Finalizer(LegacyCampaignGenerationManager.Generation? __state)
    {
        if(__state!=null) LegacyCampaignGenerationManager.Current=null;
    }
}

[HarmonyPatch(typeof(Map),nameof(Map.Save),typeof(XElement))]
internal static class MapMetadataSave
{
    private static void Postfix(Map __instance,XElement __0)
    {
        if(LegacyCampaignGenerationManager.Read(__instance) is { } metadata)
            __0.Elements("map").LastOrDefault()?.SetAttributeValue("classicworld",metadata);
    }
}

[HarmonyPatch(typeof(Map),nameof(Map.Load),typeof(CampaignMode),typeof(XElement))]
internal static class MapMetadataLoad
{
    private static void Postfix(Map __result,XElement __1)
    {
        // Never re-run generation. All playable state belongs to native XML.
        if(__result!=null && __1.Attribute("classicworld")?.Value is { Length: >0 and <128 } metadata)
            LegacyCampaignGenerationManager.Record(__result,metadata);
    }
}
