using System;
using Barotrauma;
using BarotraumaLegacyRestoration.Audio;
using BarotraumaLegacyRestoration.Campaign;
using BarotraumaLegacyRestoration.Configuration;
using BarotraumaLegacyRestoration.Gameplay;
using BarotraumaLegacyRestoration.HUD;
using BarotraumaLegacyRestoration.Menu;
using BarotraumaLegacyRestoration.Rendering;
using BarotraumaLegacyRestoration.Sprites;
using BarotraumaLegacyRestoration.UI;
using Microsoft.Xna.Framework;

namespace BarotraumaLegacyRestoration.Core;

public sealed partial class Plugin
{
    public static bool IsLateActivation { get; private set; }
    private static bool hotLoadSettledSynchronized;

    partial void InitClient()
    {
        // Detect late activation (enabling the mod from Mods menu after client startup)
        IsLateActivation = GameMain.MainMenuScreen != null && Timing.TotalTime > 3.0;
        hotLoadSettledSynchronized = false;

        LegacyMainMenuRenderer.Init();
        LegacyAudioManager.Init();
        LegacyUIStyleManager.Init();
        LegacyScreenLayoutManager.Init();
        LegacyHUDManager.Init();
        LegacyHUDWidgets.Init();
        LegacyNavigationUI.Init();
        LegacySonarManager.Init();
        LegacyCampaignMapManager.Init();
        LegacyOutpostMenuManager.Init();
        LegacySpriteManager.Init();
        LegacyHumanAnimationManager.Init();
        LegacyRenderingManager.Init();

        // Official Escape-key hook: closes mod overlays (LegacyCrewCommanderUI, standby Legacy Periscope)
        // cleanly before GameMain.Update evaluates GUI.TogglePauseMenu — never touching GUI.PreventPauseMenuToggle!
        Services.HookService.RegisterHook<PluginHandleEscapeKeyDelegate>(OnHandleEscapeKey);

        LegacyConfig.AnySettingChanged += OnClientSettingChanged;
    }

    internal static bool OnHandleEscapeKey()
    {
        // 1. Close Legacy Crew Commander overlay first (never opens Pause Menu simultaneously)
        if (LegacyCrewCommanderUI.TryHandleEscapeKey())
        {
            return true;
        }

        // 2. If not already in Pause/Settings, cleanly step off a Legacy Periscope first
        if (!GUI.PauseMenuOpen && !GUI.SettingsMenuOpen &&
            LegacyPeriscopeControlManager.TryHandleEscapeStepOff(Character.Controlled))
        {
            return true;
        }

        // 3. Let native Barotrauma handle CampaignUI / SelectedItem HUD / Health Window / Pause Menu toggle
        return false;
    }

    partial void OnContentLoadedClient()
    {
        if (IsLateActivation)
        {
            LegacyLogger.Info($"Late activation (hot-load) detected at t={Timing.TotalTime:F1}s — executing deterministic sprite, UI, menu, and audio synchronization.");
        }

        // Strict deterministic dependency order:
        // 1. Bind prefabs & swap already-loaded UI/Character/Jobgear/Environment atlases in Sprite.list FIRST
        LegacySpriteManager.OnContentLoaded();
        Rendering.HistoricalLightSprite.Refresh();
        Rendering.WearableAlignment.Load();
        // 2. Apply Legacy human walk/run/crouch/swim kinematics to cached AnimationParams
        LegacyHumanAnimationManager.OnContentLoaded();
        // 3. Apply 9-slice UI_Atlas styles, dark-text contrast fixes, cursors, RecalculateFonts, and live-screen refresh
        LegacyUIStyleManager.OnContentLoaded();
        LegacyScreenLayoutManager.OnContentLoaded();
        // 4. Build/refresh MainMenuScreen AFTER fonts & UI styles are ready
        LegacyWindowIconManager.SetEnabled(LegacyConfig.LegacyMenu);
        LegacyMainMenuRenderer.OnContentLoaded();
        LegacyMainMenuRenderer.ForceRefreshLayout();
        // 5. Campaign map, sonar, audio & lighting textures
        LegacyCampaignMapManager.OnContentLoaded();
        LegacySonarManager.OnContentLoaded();
        LegacyAudioManager.OnContentLoaded();
        LegacyRenderingManager.OnContentLoaded();
    }

    /// <summary>
    /// Invoked deterministically from MutableWorkshopMenu.Apply() Postfix right after Barotrauma
    /// finishes rebuilding the Mods list, DLC badges, and ModSettings tab following hot-load.
    /// Does not rely on arbitrary frame-delay timers.
    /// </summary>
    internal static void OnDeterministicHotLoadSettled()
    {
        if (Stopping || !IsContentLoaded) { return; }

        try
        {
            LegacySpriteManager.BindAllPrefabSprites();
            LegacySpriteManager.OnRedirectSettingsChanged();
            LegacyHumanAnimationManager.ApplyToAllCached();
            if (LegacyConfig.LegacyUI)
            {
                LegacyUIStyleManager.EnsureAppliedAndRefreshLiveScreens();
                LegacyUIStyleManager.RefreshSettingsMenu(null);
                LegacyScreenLayoutManager.ApplyToAllActiveScreens();
            }
            LegacyMainMenuRenderer.ForceRefreshLayout();
            LegacySonarManager.OnSettingChanged(LegacyConfig.LegacySonar);
            LegacyAudioManager.OnHotLoadRefresh();
            LegacyRenderingManager.OnSettingChanged();

            if (IsLateActivation && !hotLoadSettledSynchronized)
            {
                hotLoadSettledSynchronized = true;
                LegacyLogger.Info("Deterministic hot-load synchronization completed after MutableWorkshopMenu.Apply.");
            }
        }
        catch (Exception ex)
        {
            LegacyLogger.Warning($"Deterministic post-apply synchronization encountered an error: {ex.Message}");
        }
    }

    partial void DisposeClient()
    {
        LegacySpriteManager.DeactivateRedirects();
        Cleanup(nameof(Engineering.EngineeringVideo), Engineering.EngineeringVideo.Clear);
        hotLoadSettledSynchronized = false;
        LegacyConfig.AnySettingChanged -= OnClientSettingChanged;
        Cleanup(nameof(LegacyRenderingManager), LegacyRenderingManager.Dispose);
        Cleanup(nameof(LegacyHumanAnimationManager), LegacyHumanAnimationManager.Dispose);
        Cleanup(nameof(Rendering.HistoricalLightSprite), Rendering.HistoricalLightSprite.Clear);
        Cleanup(nameof(LegacyOutpostMenuManager), LegacyOutpostMenuManager.Dispose);
        Cleanup(nameof(LegacyCampaignMapManager), LegacyCampaignMapManager.Dispose);
        Cleanup(nameof(LegacyReactorUIManager), LegacyReactorUIManager.Dispose);
        Cleanup(nameof(LegacySonarManager), LegacySonarManager.Dispose);
        Cleanup(nameof(LegacyNavigationUI), LegacyNavigationUI.Dispose);
        Cleanup(nameof(LegacyHUDWidgets), LegacyHUDWidgets.Dispose);
        Cleanup(nameof(LegacyHUDManager), LegacyHUDManager.Dispose);
        Cleanup(nameof(LegacySettingsWindow), LegacySettingsWindow.Release);
        Cleanup(nameof(LegacyScreenLayoutManager), LegacyScreenLayoutManager.Dispose);
        Cleanup(nameof(LegacyAudioManager), LegacyAudioManager.Dispose);
        Cleanup(nameof(LegacyWindowIconManager), () => LegacyWindowIconManager.SetEnabled(false));
        Cleanup(nameof(LegacyMainMenuRenderer), LegacyMainMenuRenderer.Dispose);
        Cleanup(nameof(LegacyUIStyleManager), LegacyUIStyleManager.Dispose);
        Cleanup(nameof(LegacySpriteManager), LegacySpriteManager.Dispose);
    }

    private static void OnClientSettingChanged(string id, bool value)
    {
        if (Stopping) { return; }
        switch (id)
        {
            case "legacy_menu":
                LegacyWindowIconManager.SetEnabled(value);
                LegacyMainMenuRenderer.OnSettingChanged(value);
                break;
            case "legacy_music":
                LegacyAudioManager.OnMusicSettingChanged(value);
                break;
            case "legacy_sounds":
                LegacyAudioManager.OnSoundsSettingChanged(value);
                break;
            case "legacy_ui":
                if (!value) { LegacySettingsWindow.Release(); }
                LegacySpriteManager.OnRedirectSettingsChanged();
                LegacyUIStyleManager.OnSettingChanged(value);
                LegacyScreenLayoutManager.OnSettingChanged(value);
                LegacyMainMenuRenderer.ForceRefreshLayout();
                LegacyCampaignFlowManager.ApplyToMainMenuCampaignSetup(GameMain.MainMenuScreen);
                LegacyHUDWidgets.OnSettingChanged();
                break;
            case "legacy_hud":
                LegacyHUDWidgets.OnSettingChanged();
                break;
            case "legacy_campaign_map":
                LegacyCampaignMapManager.OnSettingChanged(value);
                break;
            case "legacy_outpost_menu":
                LegacyOutpostMenuManager.OnSettingChanged(value);
                break;
            case "legacy_navigation":
                LegacyNavigationUI.OnSettingChanged(value);
                break;
            case "legacy_sonar":
                LegacySonarManager.OnSettingChanged(value);
                LegacyAudioManager.OnSonarAudioSettingChanged();
                break;
            case "legacy_reactor_ui":
                LegacyReactorUIManager.OnSettingChanged(value);
                break;
            case "legacy_animations":
                LegacyHumanAnimationManager.OnSettingChanged(value);
                LegacySpriteManager.OnSettingChanged();
                break;
            case "legacy_sprites":
            case "legacy_environment":
            case "legacy_styled_modern_content":
                LegacySpriteManager.OnSettingChanged();
                break;
            case "legacy_lighting":
                LegacySpriteManager.OnSettingChanged();
                LegacyRenderingManager.OnSettingChanged();
                break;
            case "legacy_rendering":
            case "legacy_gameplay":
                LegacyRenderingManager.OnSettingChanged();
                break;
        }
    }

    static partial void PrintClientStatus()
    {
        Services.DebugConsole.NewMessage("  Art profile: " + ExperimentalArtCache.Status, Color.LightBlue);
        if (LegacyGuiImageSpriteOverridePatch.CompatibilityIssue is { } imageIssue)
        {
            Services.DebugConsole.NewMessage($"  GUIImage texture override disabled: {imageIssue}", Color.Yellow);
        }
        if (!LegacySafeFontRenderer.HasTextureBinding)
        {
            Services.DebugConsole.NewMessage("  Font atlas texture binding unavailable.", Color.Yellow);
        }
        Services.DebugConsole.NewMessage(
            $"  Mode: {(IsLateActivation ? "Hot-Load (Late Activation)" : "Cold Start")}, Menu ready: {LegacyMainMenuRenderer.IsReady}, UI styled: {LegacyUIStyleManager.IsApplied} (gen={LegacyUIStyleManager.StyleGeneration})",
            Color.LightBlue);
        Services.DebugConsole.NewMessage(
            $"  Sprites: {LegacySpriteManager.BoundSpriteCount} bound ({LegacySpriteManager.MappedItemCount} items, {LegacySpriteManager.MappedStructureCount} structs), HumanAnims: {LegacyHumanAnimationManager.StyledAnimCount}",
            Color.LightBlue);
        Services.DebugConsole.NewMessage(
            $"  Audio: {LegacyAudioManager.MusicTrackCount} music tracks, {LegacyAudioManager.SoundOverrideCount} sound overrides ({LegacyAudioManager.AppliedRoundSoundCount} RoundSounds), OutpostMenu={LegacyConfig.LegacyOutpostMenu}",
            Color.LightBlue);
        Services.DebugConsole.NewMessage(
            $"  Submarine Systems: NavUI={LegacyConfig.LegacyNavigation} ({LegacyNavigationUI.StyledTerminalCount}), Autopilot={LegacyConfig.LegacyAutopilot}, Sonar={LegacyConfig.LegacySonar} ({LegacySonarManager.SwappedSonarCount}), ReactorUI={LegacyConfig.LegacyReactorUI} ({LegacyReactorUIManager.StyledReactorCount}), ReactorMech={LegacyConfig.LegacyReactorMechanics}",
            Color.LightBlue);
    }

    static partial void ReloadClientModules()
    {
        LegacySpriteManager.BindAllPrefabSprites();
        LegacySpriteManager.OnSettingChanged();
        LegacyHumanAnimationManager.OnSettingChanged(LegacyConfig.LegacyAnimations);
        LegacyUIStyleManager.OnSettingChanged(LegacyConfig.LegacyUI);
        if (LegacyConfig.LegacyUI)
        {
            LegacyUIStyleManager.EnsureAppliedAndRefreshLiveScreens();
        }
        LegacyMainMenuRenderer.ForceRefreshLayout();
        LegacyAudioManager.OnMusicSettingChanged(LegacyConfig.LegacyMusic);
        LegacyAudioManager.OnSoundsSettingChanged(LegacyConfig.LegacySounds);
        LegacySonarManager.OnSettingChanged(LegacyConfig.LegacySonar);
        LegacyNavigationUI.OnSettingChanged(LegacyConfig.LegacyNavigation);
        LegacyReactorUIManager.OnSettingChanged(LegacyConfig.LegacyReactorUI);
        LegacyCampaignMapManager.OnSettingChanged(LegacyConfig.LegacyCampaignMap);
        LegacyOutpostMenuManager.OnSettingChanged(LegacyConfig.LegacyOutpostMenu);
        LegacyRenderingManager.OnSettingChanged();
    }

    static partial void RunSelfTest(string[] args)
    {
        try
        {
            Diagnostics.LegacySelfTest.Run(args);
        }
        catch (Exception ex)
        {
            Services.DebugConsole.ThrowError($"legacy_selftest failed: {ex}");
        }
    }

    static partial void PrintAssetStatus()
    {
        foreach (string line in LegacySpriteManager.BuildAssetStatusReport())
        {
            Services.DebugConsole.NewMessage(line, line.StartsWith("===", StringComparison.Ordinal) ? Color.LightSkyBlue : Color.White);
        }
    }

    static partial void TraceAsset(string query)
    {
        foreach (string line in LegacySpriteManager.BuildAssetTraceReport(query))
        {
            Services.DebugConsole.NewMessage(line, line.StartsWith("[TRACE]", StringComparison.Ordinal) ? Color.LightGreen : Color.LightBlue);
        }
    }
}


[HarmonyLib.HarmonyPatch(typeof(GameSession), nameof(GameSession.EndRound))]
internal static class RoundVisualCleanupPatch
{
    private static void Postfix() => MainThreadDispatcher.RunAndWait(() =>
    {
        LegacyReactorUIManager.RestoreAll();
        LegacyRenderingManager.RestoreHullAmbientLights();
        LegacyNavigationUI.ClearShuttleDiagnostics();
    });
}

[HarmonyLib.HarmonyPatch(typeof(Submarine), nameof(Submarine.Remove), new Type[] { })]
internal static class SubmarineVisualCleanupPatch
{
    private static void Prefix(Submarine __instance) => MainThreadDispatcher.RunAndWait(() =>
    {
        LegacyReactorUIManager.ReleaseSubmarine(__instance);
        LegacyRenderingManager.ReleaseSubmarine(__instance);
        LegacyNavigationUI.ReleaseSubmarine(__instance);
    });
}
