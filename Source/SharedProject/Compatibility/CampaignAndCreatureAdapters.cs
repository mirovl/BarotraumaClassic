using System.Collections.Generic;
using System.Linq;

namespace BarotraumaLegacyRestoration.Compatibility;

internal sealed class DynamicEuropaAdapter : ICompatibilityAdapter
{
    internal const string Id = "2532991202";
    public AdapterDecision? Evaluate(IReadOnlyList<PackageIdentity> packages)
    {
        var active = packages.Where(p => p.Id == Id).ToArray();
        if (active.Length == 0) { return null; }
        string VersionNote() => active.Length == 1 && active[0] is { Version: "2.0.286", Synced: true }
            ? ClassicText.Get("compat.deversion", "Inspected package version 2.0.286.") : ClassicText.Get("compat.deunknown", "Unverified package combination/version; conservative policy.");
        var rules = new List<FeatureRule>
        {
            new(CompatibilityFeature.CampaignTopology, CompatibilityMode.Yield, () => VersionNote() + ClassicText.Get("compat.topology", " Dynamic Europa supplies map dimensions, gates, locations and progression.")),
            new(CompatibilityFeature.CampaignMapDisplay, CompatibilityMode.Merge, () => ClassicText.Get("compat.mapdisplay", "Keep Classic frame and labels; preserve specialist map tiles, icons, routes, camera limits and indicators.")),
            new(CompatibilityFeature.OutpostAccess, CompatibilityMode.Merge, () => ClassicText.Get("compat.outpost", "Keep manual map access and Classic framing. Station services and scripted encounters use physical NPCs.")),
            new(CompatibilityFeature.CrawlerFamily, CompatibilityMode.Yield, () => ClassicText.Get("compat.crawler", "DE-Wastecrawler requires a Crawler rig compatible with its own skin. Native package priority selects the base.")),
            new(CompatibilityFeature.ClassicMissions, CompatibilityMode.Native, () => ClassicText.Get("compat.missions", "Classic contracts and their route predicates remain registered.")),
            new(CompatibilityFeature.AbandonedOutpostMission, CompatibilityMode.Yield, () => ClassicText.Get("compat.demission", "Dynamic Europa supplies abandonedoutposthumans."))
        };
        return new("Dynamic Europa", rules);
    }
}

internal sealed class BarotraumaticAdapter : ICompatibilityAdapter
{
    internal const string Id = "2518816103";
    public AdapterDecision? Evaluate(IReadOnlyList<PackageIdentity> packages)
    {
        var active = packages.Where(p => p.Id == Id).ToArray();
        if (active.Length == 0) { return null; }
        string VersionNote() => active.Length == 1 && active[0] is { Version: "1.0.282", Synced: true }
            ? ClassicText.Get("compat.btversion", "Inspected source package version 1.0.282.") : ClassicText.Get("compat.btunknown", "Unverified package combination/version; known overlap is withheld.");
        var rules = new List<FeatureRule>
        {
            new(CompatibilityFeature.CreatureDefinitions, CompatibilityMode.Merge, () => VersionNote() + ClassicText.Get("compat.species", " Native file groups yield overlapping species and release dependent vanilla variants. Classic Husk and three unique species stay registered.")),
            new(CompatibilityFeature.PackageAudio, CompatibilityMode.Yield, () => ClassicText.Get("compat.audio", "Keep package-owned sounds even when their basenames match Classic redirects.")),
            new(CompatibilityFeature.EncounterSelection, CompatibilityMode.Merge, () => ClassicText.Get("compat.encounters", "Barotraumatic owns its event settings and encounters. Additive Classic species encounters and missions remain available.")),
            new(CompatibilityFeature.AbandonedOutpostMission, CompatibilityMode.Yield, () => ClassicText.Get("compat.btmission", "Barotraumatic supplies abandonedoutposthumans."))
        };
        if (packages.Any(p => p.Id == NeurotraumaAdapter.Current))
        {
            rules.Add(new(CompatibilityFeature.InvertedControls, CompatibilityMode.Conflict,
                () => ClassicText.Get("compat.controls", "Barotraumatic and Neurotrauma CS both override invertcontrols. Native package priority selects the definition.")));
        }
        return new("Barotraumatic", rules);
    }
}
