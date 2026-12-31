using System;
using System.Linq;
using System.Reflection;
using Barotrauma;
using Barotrauma.Plugins;
using BarotraumaLegacyRestoration.Compatibility;
using BarotraumaLegacyRestoration.Configuration;
using Microsoft.Xna.Framework;

namespace BarotraumaLegacyRestoration.Core;

public sealed partial class Plugin : IBarotraumaPlugin
{
    public static bool IsInitialized { get; private set; }
    public static bool IsContentLoaded { get; private set; }

    // BuildData.props pins the supported host. Never infer compatibility from the running game.
    private static readonly Version VerifiedGameVersion = ReadSupportedVersion();
    private static Version ReadSupportedVersion()
    {
        string? value = typeof(Plugin).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "GameVersion")?.Value;
        return Version.TryParse(value, out var version) ? version : new Version(0, 0, 0, 0);
    }
    private bool incompatibleGame;
    private int initStarted, disposeStarted;
    internal static volatile bool Stopping;

    public void Init()
    {
        if (System.Threading.Interlocked.Exchange(ref initStarted, 1) != 0) { return; }
        Stopping = false;
        incompatibleGame = GameMain.Version != VerifiedGameVersion;
        if (incompatibleGame)
        {
            Services.DebugConsole.NewMessage(
                ClassicText.Format("notice.version", "Barotrauma Classic disabled: game {0}; verified version {1}.", GameMain.Version, VerifiedGameVersion), Color.Yellow);
            return;
        }

        try
        {
            ContentPackage? ownPackage = Services.ContentPackageRetrieval.ContentPackage;
            LegacyPaths.Init(ownPackage);
            CompatibilityManager.OwnPackage = ownPackage;
            CompatibilityManager.RefreshPlan();
            if (GameMain.GameSession?.IsRunning == true) { CompatibilityManager.BeginRound(); }
            string settingsFolder = Services.SettingsService.SaveFolder;
            LegacyLogger.Init(settingsFolder);
            LegacySettingsMigration.Import(settingsFolder);
            string source = LegacyPaths.ModDir.Replace('\\', '/');
            string kind = source.Contains("/LocalMods/", StringComparison.OrdinalIgnoreCase) ? "LocalMods"
                : source.Contains("/WorkshopMods/", StringComparison.OrdinalIgnoreCase) ? "WorkshopMods" : "other";
            LegacyLogger.Info($"Classic package={ownPackage?.ModVersion} assembly={typeof(Plugin).Assembly.GetName().Version} game={GameMain.Version} source={kind} path={LegacyPaths.ModDir}");

            Services.ItemComponentRegistrar.RegisterItemComponents(typeof(Engineering.ClassicMount), typeof(Engineering.ClassicEngineeringUnit), typeof(Industry.ClassicIndustryUnit), typeof(Industry.ClassicSawPowerPack), typeof(Atmospherics.ClassicAirDevice), typeof(PhysicsFoundation.ClassicCurrentMeter), typeof(PhysicsFoundation.ClassicInclinometer), typeof(PhysicsFoundation.Ropes.ClassicDivingGear), typeof(PhysicsFoundation.Ropes.ClassicWinch));
            LegacyConfig.Init();
            RegisterDebugCommands();
            PhysicsFoundation.HullRoll.Register();
            PhysicsFoundation.DynamicOcean.Register();
            PhysicsFoundation.Ropes.RopeWorld.Register();

            InitClient();
            InitServer();

            Services.HarmonyProvider.PatchAll();
            IsInitialized = true;
            LegacyLogger.Info("Harmony patches applied and plugin initialized cleanly.");
        }
        catch (Exception ex)
        {
            LegacyLogger.Error("Fatal error during Plugin.Init", ex);
            throw;
        }
    }

    public void OnContentLoaded()
    {
        if (incompatibleGame) { return; }
#if CLIENT
        // FONT-1 (v0.9.12.3): on a cold start Barotrauma calls IBarotraumaPlugin.OnContentLoaded from the
        // background "Load" thread (GameMain.Load -> ContentPackageManager.Init -> PluginInfoFile.FinalizeLoad)
        // while the main thread keeps drawing LoadingScreen. Our client content step rebuilds fonts
        // (GUIStyle.RecalculateFonts -> GUIFontPrefab.LoadFont -> ScalableFont.Dispose), swaps sprite textures and
        // rebuilds menu GUI, so running it concurrently with LoadingScreen.Draw disposed font atlas pages between
        // the DrawChar guard and SpriteBatch.Draw ("Texture is disposed"). Vanilla's CrossThread queue is drained
        // at the very start of GameMain.Update (never inside Draw), so marshalling the whole step there makes it
        // strictly sequential with rendering. On the main thread (hot-load) the delegate runs immediately.
        if (!MainThreadDispatcher.IsMainThread) { LoadThreadMarshalCount++; }
        MainThreadDispatcher.RunAndWait(OnContentLoadedCore);
#else
        OnContentLoadedCore();
#endif
    }

    /// <summary>Number of OnContentLoaded calls that arrived off the main thread and were marshalled (diagnostics).</summary>
    public static int LoadThreadMarshalCount { get; private set; }

    private void OnContentLoadedCore()
    {
        if (Stopping || !IsInitialized || IsContentLoaded) { return; }
        try
        {
            LegacyConfig.RefreshLocalizedLabels();
            CompatibilityManager.InspectLoadedPackages();
            OnContentLoadedClient();
            OnContentLoadedServer();
            IsContentLoaded = true;
            LegacyLogger.Info("OnContentLoaded completed cleanly.");
        }
        catch (Exception ex)
        {
            LegacyLogger.Error("Error during Plugin.OnContentLoaded", ex);
        }
    }

    public void Dispose()
    {
        if (incompatibleGame || System.Threading.Interlocked.Exchange(ref disposeStarted, 1) != 0) { return; }
        Stopping = true;
#if CLIENT
        // FONT-1: UI restore rebuilds fonts and textures -> never run concurrently with Draw (see OnContentLoaded).
        MainThreadDispatcher.RunAndWait(DisposeCore);
#else
        DisposeCore();
#endif
    }

    private void DisposeCore()
    {
        IsContentLoaded = false;
        IsInitialized = false;
        LegacyLogger.Info("Disposing Barotrauma Classic...");
        try
        {
#if CLIENT
            Cleanup(nameof(Industry.TerrainExcavation), Industry.TerrainExcavation.Dispose);
#endif
    #if CLIENT
        Cleanup(nameof(Perception.Mind), Perception.Mind.Reset);
        Cleanup(nameof(PhysicsFoundation.Exertion), PhysicsFoundation.Exertion.Clear);
        Cleanup(nameof(PhysicsFoundation.CrewSafety), PhysicsFoundation.CrewSafety.Clear);
#endif
        Cleanup(nameof(PhysicsFoundation.Ropes.RopeWorld), PhysicsFoundation.Ropes.RopeWorld.Dispose);
            Cleanup(nameof(PhysicsFoundation.DynamicOcean), PhysicsFoundation.DynamicOcean.Clear);
            Cleanup(nameof(PhysicsFoundation.HullRoll), PhysicsFoundation.HullRoll.Dispose);
            Cleanup(nameof(DisposeClient), () => DisposeClient());
            Cleanup(nameof(DisposeServer), () => DisposeServer());
            Cleanup(nameof(CompatibilityManager), CompatibilityManager.Dispose);
            Cleanup(nameof(Atmospherics.Atmosphere), Atmospherics.Atmosphere.Clear);
            Cleanup(nameof(LegacyConfig), LegacyConfig.Dispose);
        }
        finally
        {
            LegacyPaths.Clear();
            IsContentLoaded = false;
            IsInitialized = false;
            LegacyLogger.Clear();
        }
    }

    private static void Cleanup(string owner, Action release)
    {
        try { release(); }
        catch (Exception ex) { LegacyLogger.Error($"Error releasing {owner}", ex); }
    }

    partial void InitClient();
    partial void InitServer();
    partial void OnContentLoadedClient();
    partial void OnContentLoadedServer();
    partial void DisposeClient();
    partial void DisposeServer();

    private static void RegisterDebugCommands()
    {
        Services.DebugConsole.RegisterCommand(
            "legacy_compat_status", "List active packages and effective Barotrauma Classic compatibility policies.",
            CommandFlags.DoNotRelayToServer, _ =>
            {
                foreach (string line in CompatibilityManager.Describe()) { Services.DebugConsole.NewMessage(line, Color.White); }
            });

        Services.DebugConsole.RegisterCommand(
            "legacy_status",
            "legacy_status: Displays Barotrauma Classic active modules, asset counts, and compatibility info.",
            CommandFlags.DoNotRelayToServer,
            _ =>
            {
                Services.DebugConsole.NewMessage("=== Barotrauma Classic Status ===", Color.LightSkyBlue);
                Services.DebugConsole.NewMessage($"ModDir: {LegacyPaths.ModDir}", Color.White);
                foreach ((string id, var setting) in LegacyConfig.Settings)
                {
                    Services.DebugConsole.NewMessage(
                        $"  {id,-30} = {(setting.Value ? "ON" : "OFF"),-3}  [{setting.SyncMode}]",
                        setting.Value ? Color.LightGreen : Color.Gray);
                }
                if (Gameplay.LegacySteeringManager.CompatibilityIssue is { } steeringIssue)
                {
                    Services.DebugConsole.NewMessage($"  Autopilot disabled: {steeringIssue}", Color.Yellow);
                }
                if (Gameplay.LegacyReactorMechanicsManager.CompatibilityIssue is { } reactorIssue)
                {
                    Services.DebugConsole.NewMessage($"  Reactor mechanics disabled: {reactorIssue}", Color.Yellow);
                }
                if (Gameplay.LegacyRevolverReloadHelper.CompatibilityIssue is { } revolverIssue)
                {
                    Services.DebugConsole.NewMessage($"  Legacy revolver layout disabled: {revolverIssue}", Color.Yellow);
                }
                if (Gameplay.LegacyRevolverRoundLayout.BindingIssue is { } roundLayoutIssue)
                {
                    Services.DebugConsole.NewMessage($"  Network revolver layout disabled: {roundLayoutIssue}", Color.Yellow);
                }
                Services.DebugConsole.NewMessage($"  Revolver layout: {(Gameplay.LegacyRevolverRoundLayout.UseSixChambers ? "6 x 1" : "1 x 6")}", Color.White);
                if (Campaign.LegacyCampaignGenerationManager.CompatibilityIssue is { } campaignIssue)
                {
                    Services.DebugConsole.NewMessage($"  Campaign generation disabled: {campaignIssue}", Color.Yellow);
                }
                if (Gameplay.LegacyRevolverRoundLayout.CapabilityBindingIssue is { } capabilityIssue)
                {
                    Services.DebugConsole.NewMessage($"  Network revolver capability unavailable: {capabilityIssue}", Color.Yellow);
                }
#if CLIENT
                Services.DebugConsole.NewMessage(Industry.TerrainExcavation.Status,Color.White);
#endif
        #if CLIENT
        if (PhysicsFoundation.EnvironmentBinding.Error is {} waterIssue) Services.DebugConsole.NewMessage(waterIssue, Color.Yellow);
#endif
        if (PhysicsFoundation.Ropes.RopeWorld.Error is {} ropeIssue) Services.DebugConsole.NewMessage(ropeIssue, Color.Yellow);
            if (PhysicsFoundation.HullRoll.BindingIssue is { } physicsIssue) Services.DebugConsole.NewMessage(physicsIssue, Color.Yellow);
    #if CLIENT
            Services.DebugConsole.NewMessage(Perception.Mind.Status, Color.White);
#endif
            PrintClientStatus();
            });

        Services.DebugConsole.RegisterCommand(
            "legacy_toggle",
            "legacy_toggle <setting_id> [on|off]: Toggles a Barotrauma Classic component at runtime.",
            CommandFlags.DoNotRelayToServer,
            args =>
            {
                if (args.Length == 0)
                {
                    Services.DebugConsole.NewMessage(ClassicText.Get("notice.settings", "Available settings: ") + string.Join(", ", LegacyConfig.Settings.Keys), Color.Yellow);
                    return;
                }
                bool? explicitVal = null;
                if (args.Length >= 2)
                {
                    if (args[1].Equals("on", StringComparison.OrdinalIgnoreCase) || args[1].Equals("true", StringComparison.OrdinalIgnoreCase) || args[1] == "1")
                    {
                        explicitVal = true;
                    }
                    else if (args[1].Equals("off", StringComparison.OrdinalIgnoreCase) || args[1].Equals("false", StringComparison.OrdinalIgnoreCase) || args[1] == "0")
                    {
                        explicitVal = false;
                    }
                    else
                    {
                        Services.DebugConsole.ThrowError(ClassicText.Get("notice.onoff", "Expected on or off."));
                        return;
                    }
                }
                if (LegacyConfig.TryToggle(args[0], explicitVal))
                {
                    Services.DebugConsole.NewMessage(ClassicText.Format("notice.toggled", "Toggled '{0}' -> {1}.", args[0], LegacyConfig.Settings[args[0]].Value ? "ON" : "OFF"), Color.LightGreen);
                }
                else
                {
                    string reason = LegacyConfig.Settings.ContainsKey(args[0])
                        ? ClassicText.Format("notice.denied", "This client cannot change '{0}'.", args[0])
                        : ClassicText.Format("notice.unknown", "Unknown Barotrauma Classic setting '{0}'.", args[0]);
                    Services.DebugConsole.ThrowError(reason);
                }
            },
            getValidArgs: () => new[] { LegacyConfig.Settings.Keys.ToArray(), new[] { "on", "off" } });

        Services.DebugConsole.RegisterCommand(
            "legacy_reload",
            "legacy_reload: Reapplies active Barotrauma Classic visual/audio/sprite modules.",
            CommandFlags.DoNotRelayToServer,
            _ =>
            {
                ReloadClientModules();
                Services.DebugConsole.NewMessage(ClassicText.Get("notice.refresh", "Barotrauma Classic modules refreshed."), Color.LightGreen);
            });

#if CLIENT
        Services.DebugConsole.RegisterCommand("legacy_art_profile",
            "legacy_art_profile Authentic|Vanilla|Hybrid [normal|gentle] [mods-on|mods-off] | export",
            CommandFlags.DoNotRelayToServer,args=>{
                try {Services.DebugConsole.NewMessage(Sprites.ArtPreferences.Configure(args),Color.LightBlue);}
                catch(Exception e){Services.DebugConsole.ThrowError(e.Message);}
            },getValidArgs:()=>new[]{new[]{"Authentic","Vanilla","Hybrid","export"},new[]{"normal","gentle"},new[]{"mods-on","mods-off"}});
#endif
        Services.DebugConsole.RegisterCommand(
            "legacy_asset_status",
            "legacy_asset_status: Displays Imported / Mapped / Bound / Used / ClientVerified asset summary (zero runtime overhead).",
            CommandFlags.DoNotRelayToServer,
            _ => PrintAssetStatus());

        Services.DebugConsole.RegisterCommand(
            "legacy_asset_trace",
            "legacy_asset_trace <id|path>, watch <id|path>, or stop. Reports selected resources and watched draw submissions.",
            CommandFlags.DoNotRelayToServer,
            args =>
            {
                if (args.Length == 0 || string.IsNullOrWhiteSpace(args[0]))
                {
                    Services.DebugConsole.NewMessage("Usage: legacy_asset_trace <id|path>, watch <id|path>, or stop", Color.Yellow);
                    return;
                }
                TraceAsset(string.Join(" ", args).Trim());
            });

        // v0.9.12.2 diagnostics (audit DOC-2/DOC-5, test methodology T-A*/T-D*)
        Services.DebugConsole.RegisterCommand(
            "legacy_dock_report",
            "legacy_dock_report: Prints which copy of the main submarine is loaded and the live state of its DockingPort/Door/Gap/Hull/Ladder/WayPoint objects.",
            CommandFlags.DoNotRelayToServer,
            _ =>
            {
                foreach (string line in Diagnostics.LegacyDockingDiagnostics.BuildReport(Submarine.MainSub))
                {
                    Services.DebugConsole.NewMessage(line, Color.LightBlue);
                    LegacyLogger.Info("[DockReport] " + line);
                }
            });

        Services.DebugConsole.RegisterCommand(
            "legacy_selftest",
            "legacy_selftest audio [destructive] | docking [cycle] | fonts: Runs in-game regression self-tests against the live game state. Destructive variants run only in a prepared test session (non-campaign, or a campaign save named *legacy_selftest*).",
            CommandFlags.DoNotRelayToServer,
            args => RunSelfTest(args),
            getValidArgs: () => new[] { new[] { "audio", "docking" }, new[] { "destructive", "cycle" } });
    }

    static partial void RunSelfTest(string[] args);
    static partial void PrintClientStatus();
    static partial void ReloadClientModules();
    static partial void PrintAssetStatus();
    static partial void TraceAsset(string query);
}
