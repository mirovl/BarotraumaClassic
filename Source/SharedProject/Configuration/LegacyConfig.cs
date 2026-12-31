using System;
using System.Collections.Generic;
using System.Xml.Linq;
using Barotrauma;
using Barotrauma.Networking;
using Barotrauma.Plugins;
using BarotraumaLegacyRestoration.Core;

namespace BarotraumaLegacyRestoration.Configuration;

internal sealed class LegacyToggleSetting : BooleanSetting, ISetting
{
    private bool localValue;
    public event Action<bool>? OnChanged;

    public LegacyToggleSetting(Identifier identifier, bool defaultValue, LocalizedString label)
        : base(identifier, defaultValue, label)
    {
        localValue = defaultValue;
    }

    bool ISetting.ShouldSave() => DefaultValue != localValue;

    public override void Save(XElement element) => element.SetAttributeValue("value", localValue);

    public override void Set(bool newValue)
    {
        bool prev = Value;
        base.Set(newValue);
#if CLIENT
        if (SyncMode != SettingSyncMode.ServerAuthority || GameMain.Client == null)
#endif
        {
            localValue = Value;
        }
        if (prev != Value)
        {
            OnChanged?.Invoke(Value);
        }
    }

    public override void Load(XElement element)
    {
        bool prev = Value;
        base.Load(element);
        localValue = Value;
        if (prev != Value)
        {
            OnChanged?.Invoke(Value);
        }
    }

    public override void ReadMessage(IReadMessage readMessage)
    {
        bool prev = Value;
        base.ReadMessage(readMessage);
#if SERVER
        localValue = Value;
#endif
        if (prev != Value)
        {
            OnChanged?.Invoke(Value);
        }
    }

    public override void ResetToDefault()
    {
        bool prev = Value;
        base.ResetToDefault();
        localValue = Value;
        if (prev != Value)
        {
            OnChanged?.Invoke(Value);
        }
    }

    public void ClearListeners()
    {
        OnChanged = null;
    }
}

internal static class LegacyConfig
{
    private static readonly Dictionary<string, LegacyToggleSetting> AllSettings = new(StringComparer.OrdinalIgnoreCase);

    public static event Action<string, bool>? AnySettingChanged;

    // Local presentation toggles (NoSync). Defaults live in registration below.
    public static LegacyToggleSetting LegacyMenuSetting { get; private set; } = null!;
    public static LegacyToggleSetting LegacySpritesSetting { get; private set; } = null!;
    public static LegacyToggleSetting LegacyEnvironmentSetting { get; private set; } = null!;
    public static LegacyToggleSetting LegacyUISetting { get; private set; } = null!;
    public static LegacyToggleSetting LegacyHUDSetting { get; private set; } = null!;
    public static LegacyToggleSetting LegacyCampaignMapSetting { get; private set; } = null!;
    public static LegacyToggleSetting LegacyMusicSetting { get; private set; } = null!;
    public static LegacyToggleSetting LegacySoundsSetting { get; private set; } = null!;
    public static LegacyToggleSetting LegacyLightingSetting { get; private set; } = null!;
    public static LegacyToggleSetting LegacyRenderingSetting { get; private set; } = null!;
    public static LegacyToggleSetting LegacyStyledModernContentSetting { get; private set; } = null!;
    public static LegacyToggleSetting LegacyOutpostMenuSetting { get; private set; } = null!;
    public static LegacyToggleSetting LegacyNavigationSetting { get; private set; } = null!;
    public static LegacyToggleSetting LegacySonarSetting { get; private set; } = null!;
    public static LegacyToggleSetting LegacyReactorUISetting { get; private set; } = null!;

    // Gameplay, physics and content toggles (ServerAuthority).
    public static LegacyToggleSetting LegacyAnimationsSetting { get; private set; } = null!;
    public static LegacyToggleSetting LegacyTurretMechanicsSetting { get; private set; } = null!;
    public static LegacyToggleSetting LegacyGameplaySetting { get; private set; } = null!;
    public static LegacyToggleSetting LegacySubmarinesSetting { get; private set; } = null!;
    public static LegacyToggleSetting LegacyCampaignGenerationSetting { get; private set; } = null!;
    public static LegacyToggleSetting LegacyAutopilotSetting { get; private set; } = null!;
    public static LegacyToggleSetting LegacyReactorMechanicsSetting { get; private set; } = null!;

    public static LegacyToggleSetting EngineeringProgramsSetting { get; private set; } = null!;
    public static bool EngineeringPrograms => EngineeringProgramsSetting?.Value ?? true;
    public static LegacyToggleSetting EngineeringBusSetting { get; private set; } = null!;
    public static bool EngineeringBus => EngineeringBusSetting?.Value ?? true;
    public static LegacyToggleSetting EngineeringVideoSetting { get; private set; } = null!;
    private static LegacyToggleSetting? randomized, vertical, environment, visuals;
    private static FloatSetting? intensity, variability, turbulence;
    internal static bool OceanRandomized => randomized?.Value ?? true;
    internal static bool OceanVertical => vertical?.Value ?? true;
    internal static bool OceanEnvironment => environment?.Value ?? true;
    internal static bool OceanVisual => visuals?.Value ?? true;
    private static float Scalar(FloatSetting? s) => s!=null && float.IsFinite(s.Value) ? Math.Clamp(s.Value,0,1.6f) : 1f;
    internal static float OceanGain => Scalar(intensity);
    internal static float OceanRate => Scalar(variability);
    internal static float OceanNoise => Scalar(turbulence);
    private static void RegisterOcean(ISettingsService service)
    {
        FloatSetting Slider(string id,string name)
        {
            string key="legacyrestoration.setting.classic_ocean_"+id;
            var s=new FloatSetting(("classic_ocean_"+id).ToIdentifier(),1f,TextManager.Get(key).Fallback(name))
            {
                ToolTip=TextManager.Get(key+".tooltip").Fallback(name),
                SyncMode=SettingSyncMode.NoSync, ShowInUI=true, UseSlider=true, StepValue=.1f,
                Range=new Microsoft.Xna.Framework.Vector2(0f,1.6f),IsAllowedToSet=static (_,_)=>true
            };
            service.RegisterSetting(s);
            return s;
        }
        randomized=RegisterClientToggle(service,"classic_ocean_random","Randomized round currents","Applies next round.");
        intensity=Slider("strength","Current strength");
        variability=Slider("rate","Current variability");
        turbulence=Slider("noise","Turbulence");
        vertical=RegisterClientToggle(service,"classic_ocean_vertical","Vertical currents","Enable updrafts and downdrafts.");
        environment=RegisterClientToggle(service,"classic_ocean_environment","Environmental currents","Affect exterior swimmers and loose objects.");
        visuals=RegisterClientToggle(service,"classic_ocean_visual","Current traces","Show drifting specks when diving.");
    }
    public static LegacyToggleSetting OceanSetting { get; private set; } = null!;
    public static LegacyToggleSetting WideRollSetting { get; private set; } = null!;
    public static LegacyToggleSetting HullRollSetting { get; private set; } = null!;
    public static LegacyToggleSetting AtmosphereSetting { get; private set; } = null!;
    public static LegacyToggleSetting PipeSetting { get; private set; } = null!;
    public static LegacyToggleSetting TemperatureSetting { get; private set; } = null!;
    public static LegacyToggleSetting SmokeSetting { get; private set; } = null!;
    public static LegacyToggleSetting ShowPipesSetting { get; private set; } = null!;
    public static LegacyToggleSetting SpatialWaterSetting { get; private set; } = null!;
    public static LegacyToggleSetting SpatialGasSetting { get; private set; } = null!;
    public static LegacyToggleSetting LimpSetting { get; private set; } = null!;
    public static LegacyToggleSetting InjurySetting { get; private set; } = null!;
#if CLIENT
    internal static LegacyToggleSetting PsychosisSetting { get; private set; } = null!;
    internal static LegacyToggleSetting PsychInstruments { get; private set; } = null!;
    internal static LegacyToggleSetting PsychFatigue { get; private set; } = null!;
    internal static LegacyToggleSetting PsychGentle { get; private set; } = null!;
    internal static LegacyToggleSetting OceanSonarSetting { get; private set; } = null!;
    internal static DisplaySetting StaminaDisplaySetting { get; private set; } = null!;
    internal static FloatSetting PsychIntensity { get; private set; } = null!;
#endif
    public static LegacyToggleSetting StaminaAlwaysSetting { get; private set; } = null!;
    public static LegacyToggleSetting StaminaSetting { get; private set; } = null!;
    public static LegacyToggleSetting FatigueSetting { get; private set; } = null!;
    public static LegacyToggleSetting EffortOxygenSetting { get; private set; } = null!;
    public static LegacyToggleSetting CrewSetting { get; private set; } = null!;
    public static LegacyToggleSetting RopeSetting { get; private set; } = null!;
    public static LegacyToggleSetting TerrainSetting { get; private set; } = null!;
    public static LegacyToggleSetting IndustrySetting { get; private set; } = null!;
    public static bool IndustryEnabled => IndustrySetting?.Value ?? true;
    public static bool EngineeringVideo => EngineeringVideoSetting?.Value ?? true;
    public static bool LegacyMenu => LegacyPaths.HasCollection && (LegacyMenuSetting?.Value ?? true);
    public static bool LegacySprites => LegacyPaths.HasCollection && (LegacySpritesSetting?.Value ?? true);
    public static bool LegacyEnvironment => LegacyPaths.HasCollection && (LegacyEnvironmentSetting?.Value ?? true);
    public static bool LegacyUI => LegacyPaths.HasCollection && (LegacyUISetting?.Value ?? true);
    public static bool LegacyHUD => LegacyPaths.HasCollection && (LegacyHUDSetting?.Value ?? true);
    public static bool LegacyCampaignMap => LegacyPaths.HasCollection && (LegacyCampaignMapSetting?.Value ?? true);
    public static bool LegacyMusic => LegacyPaths.HasCollection && (LegacyMusicSetting?.Value ?? true);
    public static bool LegacySounds => LegacyPaths.HasCollection && (LegacySoundsSetting?.Value ?? true);
    public static bool LegacyLighting => LegacyLightingSetting?.Value ?? true;
    public static bool LegacyRendering => LegacyRenderingSetting?.Value ?? true;
    public static bool LegacyAnimations => LegacyAnimationsSetting?.Value ?? true;
    public static bool LegacyTurretMechanics => LegacyTurretMechanicsSetting?.Value ?? true;
    public static bool LegacyGameplay => LegacyGameplaySetting?.Value ?? true;
    public static bool LegacySubmarines => LegacyPaths.HasCollection && (LegacySubmarinesSetting?.Value ?? true);
    public static bool LegacyCampaignGeneration => LegacyCampaignGenerationSetting?.Value ?? true;
    public static bool LegacyStyledModernContent => LegacyPaths.HasCollection && (LegacyStyledModernContentSetting?.Value ?? true);
    public static bool LegacyOutpostMenu => LegacyOutpostMenuSetting?.Value ?? true;
    public static bool LegacyNavigation => LegacyNavigationSetting?.Value ?? true;
    public static bool LegacyAutopilot => LegacyAutopilotSetting?.Value ?? true;
    public static bool LegacySonar => LegacySonarSetting?.Value ?? true;
    public static bool LegacyReactorUI => LegacyReactorUISetting?.Value ?? true;
    public static bool LegacyReactorMechanics => LegacyReactorMechanicsSetting?.Value ?? true;

    public static IReadOnlyDictionary<string, LegacyToggleSetting> Settings => AllSettings;

    public static void Init()
    {
        AllSettings.Clear();
        ISettingsService settingsService = Services.SettingsService;

        EngineeringProgramsSetting = RegisterServerToggle(settingsService, "classic_programs", "Engineering programs", "Run wired ship computers and programmable controllers.");
        EngineeringBusSetting = RegisterServerToggle(settingsService, "classic_bus", "Engineering data bus", "Enable wired multiplexers and receivers.");
        RegisterOcean(settingsService);
#if CLIENT
        Campaign.WorldSettings.Register(settingsService);
#endif
        OceanSetting = RegisterToggle(settingsService, "classic_dynamic_ocean", "Dynamic ocean", "Enable the exterior current field in single player.", SettingSyncMode.ServerAuthority, true);
        HullRollSetting = RegisterToggle(settingsService, "classic_hull_roll", "Submarine dynamics", "Enable physical trim and interior inertia in single player.", SettingSyncMode.ServerAuthority, true);
        WideRollSetting = RegisterToggle(settingsService, "classic_wide_roll", "Full rotation", "Allow large angles and full turns in single player.", SettingSyncMode.ServerAuthority, true);
        AtmosphereSetting = RegisterServerToggle(settingsService, "classic_atmosphere", "Extended atmosphere", "Track room gas composition and pressure.");
        PipeSetting = RegisterServerToggle(settingsService, "classic_pipes", "Gas pipes", "Enable flow through connected gas equipment.");
        TemperatureSetting = RegisterServerToggle(settingsService, "classic_temperature", "Compartment temperature", "Simulate heat in commissioned compartments.");
        SmokeSetting = RegisterServerToggle(settingsService, "classic_smoke", "Smoke and suppression", "Enable smoke, alarms and fixed fire suppression.");
        ShowPipesSetting = RegisterClientToggle(settingsService, "classic_showpipes", "Show gas pipes", "Show installed pipe routes in the world.");
        SpatialWaterSetting = RegisterClientToggle(settingsService, "classic_spatial_water", "Interior water dynamics", "Simulate free surfaces and internal currents in single player.");
        SpatialGasSetting = RegisterClientToggle(settingsService, "classic_spatial_gas", "Spatial smoke and steam", "Transport smoke, heat and vapor in single player.");
        LimpSetting = RegisterClientToggle(settingsService, "classic_limp", "Injury gait", "Adjust Classic footwork and posture to leg wounds and low health in single player.");
        InjurySetting = RegisterClientToggle(settingsService, "classic_injury_effects", "Health and physical ability", "Adjust effort, pace, balance and grip to injuries in single player.");
        StaminaSetting = RegisterClientToggle(settingsService, "classic_stamina", "Physical stamina", "Sustained exertion limits intense actions in single player.");
#if CLIENT
        PsychosisSetting = RegisterClientToggle(settingsService, "classic_psychosis", "Extended psychosis", "Additional perceptions during psychosis in single player.");
        PsychInstruments = RegisterClientToggle(settingsService, "classic_psych_instruments", "False readings", "Allow false warnings on your own instruments and CCTV.");
        PsychFatigue = RegisterClientToggle(settingsService, "classic_psych_fatigue", "Fatigue and psychosis", "Fatigue mildly amplifies existing psychosis.");
        PsychGentle = RegisterClientToggle(settingsService, "classic_psych_gentle", "Reduce flashes", "Smooth light changes and suppress interference.", defaultValue:false);
        PsychIntensity = new FloatSetting("classic_psych_intensity".ToIdentifier(),1f,
            TextManager.Get("legacyrestoration.setting.classic_psych_intensity").Fallback("Hallucination intensity"))
        {
            ToolTip=TextManager.Get("legacyrestoration.setting.classic_psych_intensity.tooltip").Fallback("Adjust the frequency and strength of additional effects."),
            SyncMode=SettingSyncMode.NoSync, ShowInUI=true, UseSlider=true, StepValue=.1f,
            Range=new Microsoft.Xna.Framework.Vector2(.4f,1.5f),
            IsAllowedToSet=static (_,_)=>true
        };
        settingsService.RegisterSetting(PsychIntensity);
        PsychosisSetting.OnChanged+=_=>Perception.Mind.Reset();
        OceanSonarSetting = RegisterClientToggle(settingsService, "classic_sonar_currents",
            "Ocean Current Sonar Visualization", "Show water currents on active submarine sonar in single player.");
        StaminaDisplaySetting = new DisplaySetting();
        settingsService.RegisterSetting(StaminaDisplaySetting);
        PsychInstruments.OnChanged+=_=>Perception.Mind.ClearInstruments();
#endif
        StaminaAlwaysSetting = RegisterClientToggle(settingsService, "classic_stamina_always", "Always show stamina", "Keep current and maximum stamina visible even when fully rested.", defaultValue: false);
        FatigueSetting = RegisterClientToggle(settingsService, "classic_fatigue", "Accumulated fatigue", "Long efforts reduce reserves. Rest on a bunk for faster recovery.");
        EffortOxygenSetting = RegisterClientToggle(settingsService, "classic_effort_oxygen", "Exertion and oxygen", "Increase oxygen use with effort by up to 16% in single player.");
        CrewSetting = RegisterClientToggle(settingsService, "classic_crew_safety", "Crew stability", "Model footing on slopes, impacts and handholds in single player.");
        RopeSetting = RegisterToggle(settingsService, "classic_rope_physics", "Cable physics", "Allow physical lines in single player. Disabling releases active lines.", SettingSyncMode.ServerAuthority, true);
        TerrainSetting = RegisterServerToggle(settingsService, "classic_terrain_deformation", "Drill cave rock", "Allow industrial drills to excavate cave walls for the current single-player voyage.");
        IndustrySetting = RegisterServerToggle(settingsService, "classic_industry", "Deep sea industry", "Enable industrial drilling, wreck recovery and ore processing.");
        EngineeringVideoSetting = RegisterServerToggle(settingsService, "classic_cctv", "Engineering CCTV", "Enable wired camera feeds and monitors.");
        LegacyMenuSetting = RegisterClientToggle(settingsService, "legacy_menu", "Legacy Menu",
            "Restores the animated Barotrauma Legacy underwater main menu with the swimming mudraptor and Legacy logo.");
        LegacySpritesSetting = RegisterClientToggle(settingsService, "legacy_sprites", "Legacy Sprites",
            "Restores Legacy character, creature, clothing, weapon, tool, item, and turret sprites.");
        LegacyEnvironmentSetting = RegisterClientToggle(settingsService, "legacy_environment", "Legacy Environment",
            "Restores Legacy submarine structures, walls, doors, ruins, level backgrounds, ice walls, and dust.");
        LegacyUISetting = RegisterClientToggle(settingsService, "legacy_ui", "Legacy UI",
            "Restores Legacy cold industrial steel-blue UI styling, UI_Atlas frames, buttons, fonts, and device panels.");
        LegacyHUDSetting = RegisterClientToggle(settingsService, "legacy_hud", "Legacy HUD",
            "Restores Legacy health/oxygen/bleeding/pressure HUD, hypoxia static noise, and damage overlay.");
        LegacyCampaignMapSetting = RegisterClientToggle(settingsService, "legacy_campaign_map", "Legacy Campaign Map",
            "Restores Legacy Europa ice surface, red fracture connections, and classic location markers.");
        LegacyMusicSetting = RegisterClientToggle(settingsService, "legacy_music", "Legacy Music",
            "Restores the original Legacy soundtrack and Legacy single-track music trigger logic.");
        LegacySoundsSetting = RegisterClientToggle(settingsService, "legacy_sounds", "Legacy Sounds",
            "Restores Legacy startup drone, water ambience, atmospheric, weapon, item, creature, and UI audio. UI, damage and ambience sounds switch immediately; item, machine and character sounds switch from the next round.");
        LegacyLightingSetting = RegisterClientToggle(settingsService, "legacy_lighting", "Legacy Lighting",
            "Restores Legacy cold ambient lighting, room-to-room hull light flood-fill, and Legacy player halo.");
        LegacyRenderingSetting = RegisterClientToggle(settingsService, "legacy_rendering", "Legacy Rendering",
            "Restores crisp Legacy LOS, cold steel-blue water refraction, Legacy camera zoom, and disables chromatic aberration/film grain.");
        LegacyAnimationsSetting = RegisterServerToggle(settingsService, "legacy_animations", "Legacy Animations [Server]",
            "Replaces modern human standing, walking, running, crouching, swimming, climbing, and HandIK logic with the ported Barotrauma Legacy animation engine on both client and server.");
        LegacyStyledModernContentSetting = RegisterClientToggle(settingsService, "legacy_styled_modern_content", "Legacy Styled Modern Content",
            "Uses offline-calibrated Legacy texture detail on supported modern item and creature sprites.");
        LegacyOutpostMenuSetting = RegisterClientToggle(settingsService, "legacy_outpost_menu", "Legacy Outpost Menu",
            "Provides a Legacy-styled unified outpost menu (Store, Crew, Missions, Upgrades/Repair, Submarines, Medical, Map) while keeping physical outposts fully explorable.");
        LegacyNavigationSetting = RegisterClientToggle(settingsService, "legacy_navigation", "Legacy Navigation Terminal",
            "Restores the original Barotrauma Legacy Navigation Terminal UI layout, compact autopilot checkboxes, green velocity/depth readouts, and direct steering vector reticle.");
        LegacySonarSetting = RegisterClientToggle(settingsService, "legacy_sonar", "Legacy Sonar",
            "Restores original Barotrauma Legacy sonar textures (pingCircle, radarOverlay, radarBlip), phosphor echo persistence, crisp submarine wireframe, and radar ping audio (the ping sound switches from the next round; visuals switch immediately).");
        LegacyReactorUISetting = RegisterClientToggle(settingsService, "legacy_reactor_ui", "Legacy Reactor UI",
            "Restores the original Barotrauma Legacy Reactor control panel with combined Red/Yellow Output & Load graph, Orange Fission and LightBlue Cooling graphs, and +/- controls.");

        LegacyTurretMechanicsSetting = RegisterServerToggle(settingsService, "legacy_turret_mechanics", "Legacy Turret Mechanics [Server]",
            "Restores Legacy hold-RMB periscope turret control, direct proportional turret rotation (no spring wobble/bounce), and Legacy top-center charge/ammo HUD. Synced in multiplayer.");
        LegacyGameplaySetting = RegisterServerToggle(settingsService, "legacy_gameplay", "Legacy Gameplay [Server]",
            "Restores selected Legacy gameplay refinements (individual 6-chamber revolver round loading, periscope responsiveness, camera feel). Synced in multiplayer.");
        LegacySubmarinesSetting = RegisterServerToggle(settingsService, "legacy_submarines", "Legacy Submarines [Server]",
            "Adds the migrated original 2017-2018 Barotrauma Legacy submarines (Vellamo, Aegir Mark III, Nehalennia, The Blind Carp, The Nibbler) to the selectable and purchasable fleet without removing modern submarines.");
        LegacyCampaignGenerationSetting = RegisterClientToggle(settingsService, "legacy_campaign_generation", "Classic Campaign Map",
            "Regional routes for new single-player campaigns. Select the world size before starting.");
        LegacyAutopilotSetting = RegisterServerToggle(settingsService, "legacy_autopilot", "Legacy Piloting & Autopilot [Server]",
            "Restores immediate Legacy manual steering response, full-speed Legacy autopilot navigation, responsive position holding, and wall avoidance while preserving modern docking and wiring. Synced in multiplayer.");
        LegacyReactorMechanicsSetting = RegisterServerToggle(settingsService, "legacy_reactor_mechanics", "Legacy Reactor Mechanics [Server]",
            "Restores proportional Legacy reactor thermal response, predictive AutoTemp stabilization, and sharper overheat/meltdown cadence while keeping modern electrical grids, fuel rods, and wiring compatible. Synced in multiplayer.");

        LegacyLogger.Info($"Registered {AllSettings.Count} configuration toggles.");
    }

    private static LegacyToggleSetting RegisterClientToggle(ISettingsService service, string id, string fallbackLabel, string fallbackTooltip, bool defaultValue = true)
    {
        return RegisterToggle(service, id, fallbackLabel, fallbackTooltip, SettingSyncMode.NoSync, defaultValue);
    }

    private static LegacyToggleSetting RegisterServerToggle(ISettingsService service, string id, string fallbackLabel, string fallbackTooltip)
    {
        return RegisterToggle(service, id, fallbackLabel, fallbackTooltip, SettingSyncMode.ServerAuthority);
    }

    private static LegacyToggleSetting RegisterToggle(
        ISettingsService service,
        string id,
        string fallbackLabel,
        string fallbackTooltip,
        SettingSyncMode syncMode, bool defaultValue = true)
    {
        LocalizedString label = TextManager.Get($"legacyrestoration.setting.{id}").Fallback(fallbackLabel);
        LocalizedString tooltip = TextManager.Get($"legacyrestoration.setting.{id}.tooltip").Fallback(fallbackTooltip);

        var setting = new LegacyToggleSetting(id.ToIdentifier(), defaultValue, label)
        {
            ShowInUI = LegacyPaths.HasCollection || id is not ("legacy_menu" or "legacy_sprites" or "legacy_environment" or "legacy_ui" or "legacy_hud" or "legacy_campaign_map" or "legacy_music" or "legacy_sounds" or "legacy_styled_modern_content" or "legacy_submarines"),
            ToolTip = tooltip,
            SyncMode = syncMode
        };

        if (syncMode == SettingSyncMode.ServerAuthority)
        {
            setting.IsAllowedToSet = static (_, client) =>
                client == null || client.HasPermission(ClientPermissions.ManageSettings) || client.HasPermission(ClientPermissions.ManageRound);
        }
        else
        {
            setting.IsAllowedToSet = static (_, _) => true;
        }

        setting.OnChanged += value =>
        {
            LegacyLogger.Info($"Setting '{id}' changed to {value}.");
            AnySettingChanged?.Invoke(id, value);
        };

        service.RegisterSetting(setting);
        AllSettings[id] = setting;
        return setting;
    }

    public static bool TryToggle(string id, bool? explicitValue = null)
    {
        if (!AllSettings.TryGetValue(id, out var setting))
        {
            return false;
        }
        bool next = explicitValue ?? !setting.Value;
#if CLIENT
        if (setting.SyncMode == SettingSyncMode.ServerAuthority && GameMain.Client is { } client &&
            (client.MyClient == null || !setting.IsAllowedToSet(setting, client.MyClient)))
        {
            return false;
        }
#endif
        setting.Set(next);
        if (setting.Value != next) { return false; }
        Services.SettingsService.Save();
        return true;
    }

    public static void RefreshLocalizedLabels()
    {
#if CLIENT
        if(PsychIntensity!=null){
            PsychIntensity.Label=TextManager.Get("legacyrestoration.setting.classic_psych_intensity").Fallback("Hallucination intensity");
            PsychIntensity.ToolTip=TextManager.Get("legacyrestoration.setting.classic_psych_intensity.tooltip").Fallback("Adjust the frequency and strength of additional effects.");
        }
#endif
        foreach ((string id, LegacyToggleSetting setting) in AllSettings)
        {
            LocalizedString label = TextManager.Get($"legacyrestoration.setting.{id}");
            if (label.Loaded) { setting.Label = label; }
            LocalizedString tooltip = TextManager.Get($"legacyrestoration.setting.{id}.tooltip");
            if (tooltip.Loaded) { setting.ToolTip = tooltip; }
        }
    }

    public static void Dispose()
    {
        AnySettingChanged = null;
        foreach (var setting in AllSettings.Values)
        {
            setting.ClearListeners();
        }
        AllSettings.Clear();
    }
}
