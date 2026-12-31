using System;
using System.Collections.Generic;
using System.Linq;

namespace BarotraumaLegacyRestoration.Compatibility;

internal enum CompatibilityMode { Native, Yield, Merge, Conflict }
internal enum CompatibilityFeature { MedicalReductions, HealthWindow, SyringeDelivery, HumanAnimation,
    CampaignTopology, CampaignMapDisplay, OutpostAccess, CreatureDefinitions, EncounterSelection, ClassicMissions,
    AbandonedOutpostMission, InvertedControls, CrawlerFamily, PackageAudio }

internal sealed record PackageIdentity(string Name, string Id, string Version, bool Synced, string? ClinicalIssue, Barotrauma.ContentPackage? Package);
internal sealed record FeatureRule(CompatibilityFeature Feature, CompatibilityMode Mode, Func<string> DescribeReason)
{
    internal string Reason => DescribeReason();
}
internal sealed record AdapterDecision(string Name, IReadOnlyList<FeatureRule> Rules);

internal interface ICompatibilityAdapter
{
    AdapterDecision? Evaluate(IReadOnlyList<PackageIdentity> packages);
}

internal sealed class NeurotraumaAdapter : ICompatibilityAdapter
{
    internal const string Current = "3744761298";
    internal const string Archived = "3190189044";
    internal const string LuaCs = "2559634234";
    public AdapterDecision? Evaluate(IReadOnlyList<PackageIdentity> packages)
    {
        var providers = packages.Where(p => p.Id is Current or Archived).ToArray();
        if (providers.Length == 0) { return null; }
        bool known = providers.Length == 1 && providers[0] is { Id: Current, Version: "2.1.0", Synced: true, ClinicalIssue: null };
        string Scope() => providers.Length > 1 ? ClassicText.Get("compat.multiple", "Multiple medical providers are active.")
            : providers[0].Id == Archived ? ClassicText.Get("compat.archived", "Archived Lua Neurotrauma is unverified.")
            : providers[0].Version != "2.1.0" ? ClassicText.Format("compat.ntversion", "Unverified Neurotrauma CS version {0}.", providers[0].Version)
            : providers[0].ClinicalIssue ?? ClassicText.Get("compat.medicalsync", "Medical content is not synchronized.");
        return new("Neurotrauma", new FeatureRule[]
        {
            new(CompatibilityFeature.MedicalReductions, known ? CompatibilityMode.Merge : CompatibilityMode.Conflict,
                () => known ? ClassicText.Get("compat.medical", "Classic trauma, burns and hemostasis affect only internaldamage, burn and bleeding. Surgical conditions belong to Neurotrauma.")
                      : Scope() + ClassicText.Get("compat.withheld", " Broad Classic trauma, burn and bleeding reductions are withheld.")),
            new(CompatibilityFeature.HealthWindow, CompatibilityMode.Yield, () => ClassicText.Get("compat.health", "Classic yields affliction icon visibility. The Classic frame and health bars coexist with the separate Neurotrauma surgery panel.")),
            new(CompatibilityFeature.SyringeDelivery, CompatibilityMode.Native, () => ClassicText.Get("compat.syringe", "Classic vials and filled syringes retain native consumption, projectile and treatment delivery.")),
            new(CompatibilityFeature.HumanAnimation, CompatibilityMode.Merge, () => ClassicText.Get("compat.animation", "Neurotrauma prone and wheelchair animations use its controller. Ordinary locomotion stays with Classic."))
        });
    }
}

internal sealed class CompatibilityPlan
{
    private static readonly ICompatibilityAdapter[] Adapters = {
        new NeurotraumaAdapter(), new DynamicEuropaAdapter(), new BarotraumaticAdapter()
    };
    internal static readonly CompatibilityPlan Empty = Build(Array.Empty<PackageIdentity>());
    internal readonly PackageIdentity[] Packages;
    private readonly string[] protectedAudioRoots;

    internal bool IsProtectedAudio(string path)
    {
        if (protectedAudioRoots.Length == 0) { return false; }
        try
        {
            string full = System.IO.Path.GetFullPath(path).Replace('\\', '/');
            foreach (string root in protectedAudioRoots)
            {
                if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) { return true; }
            }
            return false;
        }
        catch (System.ArgumentException) { return false; }
        catch (System.IO.IOException) { return false; }
        catch (System.NotSupportedException) { return false; }
    }

    internal readonly Barotrauma.ContentPackage? DynamicEuropa;
    internal readonly Barotrauma.ContentPackage? MedicalProvider;
    internal readonly string[] ActiveAdapters;
    private readonly Dictionary<CompatibilityFeature, FeatureRule> rules = new();

    private CompatibilityPlan(PackageIdentity[] packages, AdapterDecision[] decisions)
    {
        Packages = packages;
        protectedAudioRoots = packages.Where(p => p.Id is BarotraumaticAdapter.Id or DynamicEuropaAdapter.Id && p.Package != null)
            .Select(p => System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(p.Package!.Path))!)
            .Select(dir => dir.Replace('\\', '/').TrimEnd('/') + "/").ToArray();
        DynamicEuropa = packages.FirstOrDefault(p => p.Id == DynamicEuropaAdapter.Id)?.Package;
        MedicalProvider = packages.FirstOrDefault(p => p.Id == NeurotraumaAdapter.Current)?.Package;
        ActiveAdapters = decisions.Select(d => d.Name).ToArray();
        foreach (var group in decisions.SelectMany(d => d.Rules.Select(r => (d.Name, Rule: r))).GroupBy(x => x.Rule.Feature))
        {
            var owners = group.Where(x => x.Rule.Mode != CompatibilityMode.Native).ToArray();
            rules[group.Key] = owners.Length > 1
                ? new(group.Key, CompatibilityMode.Conflict, () => ClassicText.Get("compat.competing", "Competing adapters: ") + string.Join(", ", owners.Select(x => x.Name)))
                : owners.Length == 1 ? owners[0].Rule : group.First().Rule;
        }
    }

    internal static CompatibilityPlan Build(IEnumerable<PackageIdentity> enabled)
    {
        var packages = enabled.OrderBy(p => p.Id, StringComparer.Ordinal).ThenBy(p => p.Version, StringComparer.Ordinal)
            .ThenBy(p => p.Name, StringComparer.Ordinal).ToArray();
        return new(packages, Adapters.Select(a => a.Evaluate(packages)).OfType<AdapterDecision>().ToArray());
    }

    internal CompatibilityMode Mode(CompatibilityFeature feature) =>
        rules.TryGetValue(feature, out var rule) ? rule.Mode : CompatibilityMode.Native;

    internal IEnumerable<string> Describe()
    {
        foreach (var p in Packages) { yield return ClassicText.Format("compat.package", "Package {0} [{1}] {2}, multiplayer content={3}", p.Name, p.Id, p.Version, p.Synced); }
        yield return ClassicText.Get("compat.adapters", "Adapters: ") + (ActiveAdapters.Length == 0 ? ClassicText.Get("compat.none", "none") : string.Join(", ", ActiveAdapters));
        yield return ClassicText.Get("compat.legend", "Native: original behavior. Yield: specialist mod takes over. Merge: both apply. Conflict: overlapping or unverified behavior.");
        foreach (var feature in Enum.GetValues<CompatibilityFeature>())
        {
            yield return rules.TryGetValue(feature, out var rule)
                ? $"{feature}: {rule.Mode}. {rule.Reason}" : $"{feature}: Native.";
        }
        if (Packages.Any(p => p.Id == NeurotraumaAdapter.Current) && !Packages.Any(p => p.Id == NeurotraumaAdapter.LuaCs))
        {
            yield return ClassicText.Get("compat.lua", "Neurotrauma CS declares LuaCs as a Workshop dependency. LuaCs package ID was not found. Check the external runtime.");
        }
    }
}
