using System;
using System.Collections.Generic;
using System.Linq;
using Barotrauma;
using Barotrauma.Networking;
using System.Collections.Immutable;
#if CLIENT
using HarmonyLib;
#endif
using BarotraumaLegacyRestoration.Core;

namespace BarotraumaLegacyRestoration.Compatibility;

internal static class CompatibilityManager
{
    private static readonly object Gate = new();
    private static volatile CompatibilityPlan active = CompatibilityPlan.Empty;
    private static CompatibilityPlan latest = CompatibilityPlan.Empty;
    private static bool inRound;
    internal static ContentPackage? OwnPackage { get; set; }
    internal static CompatibilityPlan Active => active;
    internal static bool YieldCampaignTopology => active.Mode(CompatibilityFeature.CampaignTopology) != CompatibilityMode.Native;
    internal static bool PreserveSpecialistMap => active.Mode(CompatibilityFeature.CampaignMapDisplay) != CompatibilityMode.Native;
    internal static bool UsePhysicalServices => active.Mode(CompatibilityFeature.OutpostAccess) != CompatibilityMode.Native;
    internal static bool YieldMedicalWindow => active.Mode(CompatibilityFeature.HealthWindow) != CompatibilityMode.Native;

#if CLIENT
    // The stock lobby accepts a local package by content hash. Its local manifest may have a different UGC ID.
    // Read the same peer advertisement used by the game instead of trusting the local label in that case.
    private static readonly System.Reflection.PropertyInfo? ClientPeer = AccessTools.Property(typeof(GameClient), "ClientPeer");
    private static readonly System.Reflection.PropertyInfo? AdvertisedPackages =
        ClientPeer == null ? null : AccessTools.Property(ClientPeer.PropertyType, "ServerContentPackages");
#endif
#if CLIENT
    internal static string? CheckNetworkFileGroups()
    {
        if (GameMain.Client is not { } client || ClientPeer?.GetValue(client) is not { } peer ||
            AdvertisedPackages?.GetValue(peer) is not ImmutableArray<ServerContentPackage> server || server.IsDefaultOrEmpty ||
            OwnPackage is not { } own) { return null; }
        return CheckAdvertisedGroups(own, server);
    }
#endif

    internal static string? CheckAdvertisedGroups(ContentPackage own, IEnumerable<ServerContentPackage> server)
    {
        // The native download lookup accepts a local copy with the same hash and a different UGC ID.
        // FileConditional matches the local ID. Compare the effective groups before creating network entities.
        bool localBt = own.DependenciesPresent.Any(d => d.DependencyIdentifier == "classic_barotraumatic");
        bool remoteBt = server.Any(p => p.UgcId == BarotraumaticAdapter.Id);
        bool localDe = own.DependenciesPresent.Any(d => d.DependencyIdentifier == "classic_dynamic_europa");
        bool remoteDe = server.Any(p => p.UgcId == DynamicEuropaAdapter.Id);
        if (localBt != remoteBt || (!localBt && localDe != remoteDe))
        {
            string workshop = localBt != remoteBt ? BarotraumaticAdapter.Id : DynamicEuropaAdapter.Id;
            return ClassicText.Format("compat.groups", "Different character files selected for Workshop {0}. Enable the matching Workshop package on client and server, then reconnect.", workshop);
        }
        return null;
    }

    internal static void RefreshPlan()
    {
#if CLIENT
        if (GameMain.Client is { } client && ClientPeer?.GetValue(client) is { } peer &&
            AdvertisedPackages?.GetValue(peer) is ImmutableArray<ServerContentPackage> server && !server.IsDefaultOrEmpty)
        {
            Publish(ResolveWithServer(ContentPackageManager.EnabledPackages.All, server));
            return;
        }
#endif
        Publish(Resolve(ContentPackageManager.EnabledPackages.All));
    }

    internal static CompatibilityPlan Resolve(IEnumerable<ContentPackage> packages) => ResolveWithServer(packages, null);

    internal static CompatibilityPlan ResolveWithServer(IEnumerable<ContentPackage> packages, IEnumerable<ServerContentPackage>? server)
    {
        return CompatibilityPlan.Build(packages.Select(p =>
        {
            string id = p.UgcId.TryUnwrap(out var ugc) ? ugc.StringRepresentation : "local";
            string version = p.ModVersion;
            if (server != null && p.HasMultiplayerSyncedContent)
            {
                var advertised = server.FirstOrDefault(remote => remote.Hash.Equals(p.Hash));
                id = advertised?.UgcId ?? "local-only";
                version = advertised?.Version ?? version;
            }
            return new PackageIdentity(p.Name, id, version, p.HasMultiplayerSyncedContent,
                id == NeurotraumaAdapter.Current ? MedicalContractIssue(p) : null, p);
        }));
    }

    private static string? MedicalContractIssue(ContentPackage package)
    {
        foreach (var (condition, group) in new[] { ("suturedw", "damage"), ("internaldamage", "damage"), ("bleedingnonstop", "bleeding") })
        {
            if (!AfflictionPrefab.Prefabs.TryGet(condition.ToIdentifier(), out var prefab)) { return ClassicText.Format("compat.condition", "Missing condition {0}.", condition); }
            if (!ReferenceEquals(prefab.ContentPackage, package) || prefab.AfflictionType != group)
            {
                return ClassicText.Format("compat.provider", "Unexpected {0} provider/type: {1}/{2}.", condition, prefab.ContentPackage?.Name, prefab.AfflictionType);
            }
        }
        return null;
    }

    internal static void Publish(CompatibilityPlan next)
    {
        lock (Gate)
        {
            latest = next;
            if (!inRound)
            {
                var oldMode = active.Mode(CompatibilityFeature.MedicalReductions);
                active = next;
                var newMode = next.Mode(CompatibilityFeature.MedicalReductions);
                if (oldMode != newMode && Plugin.IsInitialized)
                {
                    LegacyLogger.Info($"Active package refresh: medical policy {oldMode} -> {newMode}.");
                }
            }
        }
    }

    internal static void BeginRound()
    {
        lock (Gate)
        {
            if (inRound) { return; }
            active = latest;
            inRound = true;
        }
    }

    internal static void EndRound()
    {
        lock (Gate) { inRound = false; active = latest; }
    }

    private static readonly string[] CreatureIds = { "crawler", "charybdis", "endworm", "fractalguardian", "fractalguardian2",
        "husk", "moloch", "tigerthresher", "watcher", "crawler_hatchling", "doomworm", "fractalguardian3",
        "tigerthresher_hatchling", "legacycoelanth", "legacycarrier", "legacymantisclassic" };

    internal static IEnumerable<string> Describe()
    {
        lock (Gate)
        {
            var lines = active.Describe().ToList();
#if CLIENT
            if (CheckNetworkFileGroups() is { } mismatch) { lines.Add(ClassicText.Get("compat.network", "Network character definitions: Conflict. ") + mismatch); }
#endif
            if (active.DynamicEuropa != null || active.Mode(CompatibilityFeature.CreatureDefinitions) != CompatibilityMode.Native)
            {
                lines.AddRange(DescribeContentOwners());
            }
            lines.Add(inRound ? ClassicText.Get("compat.pinned", "Gameplay policy pinned for the current round.") : ClassicText.Get("compat.lobby", "Using the active lobby/content configuration."));
            if (inRound && !latest.Packages.SequenceEqual(active.Packages)) { lines.Add(ClassicText.Get("compat.pending", "Pending package change for the next round: ") + string.Join(", ", latest.Packages.Select(p => $"{p.Name} {p.Version} [{p.Id}]"))); }
            if (MedicalReductionPatch.BindingIssue is { } issue) { lines.Add(ClassicText.Get("compat.nativefallback", "MedicalReductions: Conflict. Native fallback: ") + issue); }
            return lines;
        }
    }

    internal static void AfterContentSort()
    {
        RefreshPlan();
        if (Plugin.IsInitialized && (active.DynamicEuropa != null || active.Mode(CompatibilityFeature.CreatureDefinitions) != CompatibilityMode.Native))
        {
            LegacyLogger.Info("Specialist prefab owners after native content sorting:");
            foreach (string line in DescribeContentOwners()) { LegacyLogger.Info(line); }
        }
    }

    private static IEnumerable<string> DescribeContentOwners()
    {
        foreach (string id in CreatureIds)
        {
            yield return CharacterPrefab.Prefabs.TryGet(id.ToIdentifier(), out var species)
                ? ClassicText.Format("compat.owner", "Species {0}: {1} ({2})", id, species.ContentPackage?.Name, species.ContentFile.Path.Value)
                : ClassicText.Format("compat.unavailable", "Species {0}: prefab unavailable.", id);
        }
        if (MissionPrefab.Prefabs.TryGet("abandonedoutposthumans".ToIdentifier(), out var mission))
        {
            yield return $"abandonedoutposthumans: {mission.ContentPackage?.Name}, {mission.Type}.";
        }
        if (active.Mode(CompatibilityFeature.InvertedControls) == CompatibilityMode.Conflict &&
            AfflictionPrefab.Prefabs.TryGet("invertcontrols".ToIdentifier(), out var condition))
        {
            yield return $"invertcontrols: {condition.ContentPackage?.Name}.";
        }
        if (MapGenerationParams.Instance is { } map)
        {
            yield return ClassicText.Format("compat.mapparams", "Map parameters: {0}, {1}x{2}, gates {3}.", map.ContentPackage?.Name, map.Width, map.Height, string.Join(",", map.GateCount));
        }
        if (OwnPackage is { } own)
        {
            int missions = MissionPrefab.Prefabs.Count(p => ReferenceEquals(p.ContentPackage, own));
            int sets = EventSet.Prefabs.Count(p => ReferenceEquals(p.ContentPackage, own));
            yield return ClassicText.Format("compat.registry", "Classic content in active registries: {0} missions, {1} encounter sets.", missions, sets);
        }
    }

    public static bool HasHomeAndHarborDlc { get; private set; }
    public static bool HasLuaCs { get; private set; }
    public static int EnabledModCount { get; private set; }
    public static readonly List<string> DetectedNotablePackages = new();

    public static void InspectLoadedPackages()
    {
        RefreshPlan();
        DetectedNotablePackages.Clear();
        var enabled = ContentPackageManager.EnabledPackages.All.ToList();
        EnabledModCount = enabled.Count;

        HasHomeAndHarborDlc = enabled.Any(p => string.Equals(System.IO.Path.GetFullPath(p.Path), System.IO.Path.GetFullPath(System.IO.Path.Combine("DLC", "Home & Harbor", "filelist.xml")), StringComparison.OrdinalIgnoreCase));
        HasLuaCs = enabled.Any(p => p.UgcId.TryUnwrap(out var id) && id.StringRepresentation == NeurotraumaAdapter.LuaCs);

        if (HasHomeAndHarborDlc) { DetectedNotablePackages.Add("Home & Harbor DLC"); }
        if (HasLuaCs) { DetectedNotablePackages.Add("LuaCsForBarotrauma (optional, not required)"); }

        var uiStyleMods = enabled
            .Where(p => p != ContentPackageManager.VanillaCorePackage &&
                        p != Services.ContentPackageRetrieval.ContentPackage &&
                        p.Files.Any(f => f is UIStyleFile))
            .Select(p => p.Name)
            .ToList();

        foreach (string name in uiStyleMods)
        {
            DetectedNotablePackages.Add($"External UIStyle mod: {name}");
        }

        if (active.ActiveAdapters.Length > 0)
        {
            foreach (var line in Describe().Where(line => !line.StartsWith("Package ", StringComparison.Ordinal)))
            {
                LegacyLogger.Info(line);
            }
        }
        LegacyLogger.Info(
            $"Compatibility scan: {EnabledModCount} active packages, Home&Harbor={HasHomeAndHarborDlc}, LuaCs={HasLuaCs}, ExternalUIMods={uiStyleMods.Count}.");
    }

    public static void Dispose()
    {
        lock (Gate) { inRound = false; active = latest = CompatibilityPlan.Empty; }
        OwnPackage = null;
        DetectedNotablePackages.Clear();
    }
}
