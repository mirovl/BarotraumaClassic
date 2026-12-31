using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using Barotrauma;
using Barotrauma.Items.Components;
using BarotraumaLegacyRestoration.Configuration;
using BarotraumaLegacyRestoration.Core;
using BarotraumaLegacyRestoration.UI;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace BarotraumaLegacyRestoration.HUD;

/// <summary>
/// Full authentic Barotrauma Legacy Sonar restoration (ported from BarotraumaLegacy
/// BarotraumaClient/Source/Items/Components/Machines/Radar.cs &amp; Content/Items/Engine/engine.xml),
/// gated independently by LegacyConfig.LegacySonar (Client-only, NoSync):
///   - Binds original imported Legacy textures (Content/Legacy/Items/Engine/pingCircle.png,
///     radarOverlay.png, radarBlip.png) directly onto every Sonar instance (Nav Terminal, Shuttle Nav,
///     standalone Sonar Monitor, and Handheld Sonar) with full snapshot/restore on toggle OFF.
///   - Suppresses modern busy teal compass backdrop (screenBackground) &amp; thick blurred lineSprite,
///     drawing Legacy's clean dark-abyssal circular scope, crisp 1.5px Color.LightBlue submarine hull
///     wireframe, and classic 5-stop cobalt->cyan->phosphor-green->hot-white echo gradient.
///   - Restores longer Legacy echo persistence across the ping cycle so cave walls and creatures linger naturally.
///   - Preserves 100% of modern missions, outposts, caves, beacons, enemy PvP markers, mineral scanner,
///     directional ping sector, zoom, transducers, and docking alignment indicators.
/// </summary>
internal static class LegacySonarManager
{
    private sealed class SonarSpriteSnapshot
    {
        public Sprite? OriginalPingCircle;
        public Sprite? OriginalScreenOverlay;
        public Sprite? OriginalScreenBackground;
        public Sprite? OriginalSonarBlip;
        public Sprite? OriginalLineSprite;
        public WeakReference<GUIFrame>? LastStyledStandaloneFrame;
        public bool Swapped;
    }

    private static readonly Type? SonarType = AccessTools.TypeByName("Barotrauma.Items.Components.Sonar");
    private static readonly Type? BlipTypeEnum = SonarType?.GetNestedType("BlipType", BindingFlags.Public | BindingFlags.NonPublic);
    private static readonly Type? SonarBlipType = AccessTools.TypeByName("Barotrauma.Items.Components.SonarBlip");

    private static readonly FieldInfo? PingCircleField = SonarType != null ? AccessTools.Field(SonarType, "pingCircle") : null;
    private static readonly FieldInfo? ScreenOverlayField = SonarType != null ? AccessTools.Field(SonarType, "screenOverlay") : null;
    private static readonly FieldInfo? ScreenBackgroundField = SonarType != null ? AccessTools.Field(SonarType, "screenBackground") : null;
    private static readonly FieldInfo? SonarBlipField = SonarType != null ? AccessTools.Field(SonarType, "sonarBlip") : null;
    private static readonly FieldInfo? LineSpriteField = SonarType != null ? AccessTools.Field(SonarType, "lineSprite") : null;
    private static readonly FieldInfo? SonarBlipsListField = SonarType != null ? AccessTools.Field(SonarType, "sonarBlips") : null;
    private static readonly FieldInfo? BlipColorGradientField = SonarType != null ? AccessTools.Field(SonarType, "blipColorGradient") : null;
    private static readonly FieldInfo? SonarListField = SonarType != null ? AccessTools.Field(SonarType, "SonarList") : null;
    private static readonly FieldInfo? ControlContainerField = SonarType != null ? AccessTools.Field(SonarType, "controlContainer") : null;
    private static readonly FieldInfo? IsConnectedToSteeringField = SonarType != null ? AccessTools.Field(SonarType, "isConnectedToSteering") : null;
    private static readonly FieldInfo? BlipFadeTimerField = SonarBlipType != null ? AccessTools.Field(SonarBlipType, "FadeTimer") : null;

    private static readonly ConditionalWeakTable<ItemComponent, SonarSpriteSnapshot> Snapshots = new();

    private static Sprite? legacyPingCircle;
    private static Sprite? legacyRadarOverlay;
    private static Sprite? legacyScreenBackground;
    private static Sprite? legacyRadarBlip;
    private static bool assetsLoaded;

    private static readonly Dictionary<object, (Color[] Original, Color[] Installed)> Gradients = new();
    private static bool gradientSwapped;

    // Exact Barotrauma Legacy Radar.cs:370 5-stop phosphor echo gradient
    internal static readonly Color[] LegacyDefaultBlipGradient =
    {
        Color.TransparentBlack,
        new Color(0, 50, 160),
        new Color(0, 133, 166),
        new Color(2, 159, 30),
        new Color(255, 255, 255)
    };

    // Harmonized Legacy-styled Destructible & Door gradients (so ice walls & closed doors stay distinct yet cohesive)
    internal static readonly Color[] LegacyDestructibleBlipGradient =
    {
        Color.TransparentBlack,
        new Color(72, 118, 86),
        new Color(185, 212, 135),
        new Color(240, 245, 200)
    };

    internal static readonly Color[] LegacyDoorBlipGradient =
    {
        Color.TransparentBlack,
        new Color(38, 72, 116),
        new Color(62, 128, 152),
        new Color(74, 166, 98),
        new Color(235, 245, 255)
    };

    internal static int SwappedSonarCount { get; private set; }
    internal static bool IsGradientApplied => gradientSwapped;
    internal static Sprite? LegacyScreenBackgroundSprite => legacyScreenBackground;

    // A reference accessor avoids two boxed floats per illuminated blip per HUD tick.
    // The delegate refers to the game type only, never to an individual blip.
    private static AccessTools.FieldRef<object, float>? fade;
    private static bool fadeFailed;

    public static void Init()
    {
        SwappedSonarCount = 0;
        fadeFailed = false;
        fade = null;
        if (BlipFadeTimerField is { IsStatic: false, IsInitOnly: false } field &&
            field.FieldType == typeof(float) && field.DeclaringType?.IsClass == true)
        {
            try { fade = AccessTools.FieldRefAccess<object, float>(field); }
            catch (Exception ex)
            {
                LegacyLogger.Warning($"Sonar fade accessor unavailable, using reflection: {ex.Message}");
            }
        }
        else
        {
            fadeFailed = true;
            LegacyLogger.Warning("SonarBlip.FadeTimer signature changed, retaining native fade.");
        }
    }

    public static void OnContentLoaded()
    {
        EnsureAssetsLoaded();
        ApplyOrRestoreBlipGradient(LegacyConfig.LegacySonar);
        ApplyOrRestoreAllLiveSonars(LegacyConfig.LegacySonar);
    }

    public static void OnSettingChanged(bool enabled)
    {
        EnsureAssetsLoaded();
        ApplyOrRestoreBlipGradient(enabled);
        ApplyOrRestoreAllLiveSonars(enabled);
    }

    public static void Dispose()
    {
        fade = null;
        fadeFailed = true;
        ApplyOrRestoreBlipGradient(false);
        ApplyOrRestoreAllLiveSonars(false);

        legacyPingCircle?.Remove();
        legacyRadarOverlay?.Remove();
        legacyScreenBackground?.Remove();
        legacyRadarBlip?.Remove();
        legacyPingCircle = null;
        legacyRadarOverlay = null;
        legacyScreenBackground = null;
        legacyRadarBlip = null;
        assetsLoaded = false;
        Snapshots.Clear();
        Gradients.Clear();
        gradientSwapped = false;
        SwappedSonarCount = 0;
    }

    private static void EnsureAssetsLoaded()
    {
        if (assetsLoaded) { return; }
        assetsLoaded = true;

        try
        {
            string engineDir = LegacyPaths.ResolveLegacy("Items/Engine");
            string pingPath = Path.Combine(engineDir, "pingCircle.png");
            string overlayPath = Path.Combine(engineDir, "radarOverlay.png");
            string bgPath = Path.Combine(engineDir, "radarBackground.png");
            string blipPath = Path.Combine(engineDir, "radarBlip.png");

            if (File.Exists(pingPath))
            {
                legacyPingCircle = new Sprite(pingPath, new Rectangle(0, 0, 512, 512)) { RelativeOrigin = new Vector2(0.5f, 0.5f) };
            }
            if (File.Exists(overlayPath))
            {
                legacyRadarOverlay = new Sprite(overlayPath, new Rectangle(0, 0, 1024, 1024)) { RelativeOrigin = new Vector2(0.5f, 0.5f) };
            }
            if (File.Exists(bgPath))
            {
                // Matches modern sonarBackground.png exact 1024x1024 coordinate space so Sonar.UpdateHUDComponentSpecific
                // & Sonar.MouseInDirectionalPingRing directional-ring radius math stays 100% accurate and non-null!
                legacyScreenBackground = new Sprite(bgPath, new Rectangle(0, 0, 1024, 1024)) { RelativeOrigin = new Vector2(0.5f, 0.5f) };
            }
            if (File.Exists(blipPath))
            {
                legacyRadarBlip = new Sprite(blipPath, new Rectangle(0, 0, 64, 64)) { RelativeOrigin = new Vector2(0.5f, 0.5f) };
            }

            LegacyLogger.Info(
                $"LegacySonarManager loaded authentic Legacy sprites: pingCircle={legacyPingCircle != null}, radarOverlay={legacyRadarOverlay != null}, radarBackground={legacyScreenBackground != null} ({legacyScreenBackground?.size.X}x{legacyScreenBackground?.size.Y}), radarBlip={legacyRadarBlip != null}.");
        }
        catch (Exception ex)
        {
            LegacyLogger.Warning($"LegacySonarManager failed loading Legacy radar textures: {ex.Message}");
        }
    }

    internal static void ApplyOrRestoreBlipGradient(bool enableLegacy)
    {
        if (BlipColorGradientField == null || BlipTypeEnum == null) { return; }

        try
        {
            if (BlipColorGradientField.GetValue(null) is not IDictionary dict) { return; }

            if (enableLegacy && (Plugin.Stopping || gradientSwapped)) { return; }
            if (enableLegacy)
            {
                SetGradientEntry(dict, "Default", LegacyDefaultBlipGradient);
                SetGradientEntry(dict, "Destructible", LegacyDestructibleBlipGradient);
                SetGradientEntry(dict, "Door", LegacyDoorBlipGradient);
                gradientSwapped = true;
            }
            else if (gradientSwapped || Gradients.Count != 0)
            {
                foreach (var (key, saved) in Gradients)
                {
                    if (ReferenceEquals(dict[key], saved.Installed))
                    {
                        dict[key] = saved.Original;
                    }
                }
                Gradients.Clear();
                gradientSwapped = false;
            }
        }
        catch (Exception ex)
        {
            LegacyLogger.Warning($"LegacySonarManager.ApplyOrRestoreBlipGradient failed: {ex.Message}");
        }
    }

    private static void SetGradientEntry(IDictionary dict, string enumName, Color[] colors)
    {
        if (BlipTypeEnum == null) { return; }
        if (!Enum.TryParse(BlipTypeEnum, enumName, ignoreCase: true, out object? key) || key == null) { return; }
        if (dict[key] is Color[] original && !Gradients.ContainsKey(key))
        {
            var installed = (Color[])colors.Clone();
            Gradients.Add(key, (original, installed));
            dict[key] = installed;
        }
    }

    internal static void ApplyOrRestoreAllLiveSonars(bool enableLegacy)
    {
        var seen = new HashSet<ItemComponent>();
        if (SonarListField?.GetValue(null) is IEnumerable list)
        {
            foreach (object? obj in list)
            {
                if (obj is ItemComponent comp)
                {
                    seen.Add(comp);
                    SyncSonarSprites(comp, enableLegacy);
                }
            }
        }

        // Include detached components without keeping an ever-growing weak reference list.
        foreach (var entry in Snapshots)
        {
            if (seen.Add(entry.Key)) { SyncSonarSprites(entry.Key, enableLegacy); }
        }
    }

    private static void RestoreSprite(ItemComponent sonar, FieldInfo? field, Sprite? installed, Sprite? original)
    {
        if (field != null && ReferenceEquals(field.GetValue(sonar), installed)) { field.SetValue(sonar, original); }
    }

    internal static void SyncSonarSprites(ItemComponent? sonar, bool enableLegacy)
    {
        if (sonar == null || SonarType == null || !SonarType.IsInstanceOfType(sonar)) { return; }

        try
        {
            if (enableLegacy && Plugin.Stopping) { return; }
            if (!enableLegacy && !Snapshots.TryGetValue(sonar, out _)) { return; }
            if (enableLegacy) { EnsureAssetsLoaded(); }
            SonarSpriteSnapshot snap = Snapshots.GetOrCreateValue(sonar);
            if (enableLegacy && !snap.Swapped)
            {
                snap.OriginalPingCircle = PingCircleField?.GetValue(sonar) as Sprite;
                snap.OriginalScreenOverlay = ScreenOverlayField?.GetValue(sonar) as Sprite;
                snap.OriginalScreenBackground = ScreenBackgroundField?.GetValue(sonar) as Sprite;
                snap.OriginalSonarBlip = SonarBlipField?.GetValue(sonar) as Sprite;
                snap.OriginalLineSprite = LineSpriteField?.GetValue(sonar) as Sprite;
            }

            if (enableLegacy)
            {
                if (!snap.Swapped)
                {
                    // Register before the first write so partial setup can also be unwound.
                    snap.Swapped = true;
                    SwappedSonarCount++;
                    if (legacyPingCircle != null) { PingCircleField?.SetValue(sonar, legacyPingCircle); }
                    if (legacyRadarOverlay != null) { ScreenOverlayField?.SetValue(sonar, legacyRadarOverlay); }
                    if (legacyRadarBlip != null) { SonarBlipField?.SetValue(sonar, legacyRadarBlip); }
                    // Nulling lineSprite activates Sonar.DrawLineSprite's crisp 1.5px Legacy GUI.DrawLine hull outline!
                    LineSpriteField?.SetValue(sonar, null);
                    // NEVER null screenBackground! Sonar.UpdateHUDComponentSpecific & MouseInDirectionalPingRing
                    // divide by screenBackground.size.X unconditionally whenever directionalPingButton != null.
                    // Replace with a real 1024x1024 Legacy dark-abyssal circular scope Sprite instead!
                    if (legacyScreenBackground != null && legacyScreenBackground.size.X > 0f)
                    {
                        ScreenBackgroundField?.SetValue(sonar, legacyScreenBackground);
                    }
                }

                // Standalone Sonar Monitor / Handheld Sonar control box gets Legacy notched framing (once per GuiFrame)
                bool connectedToSteering = IsConnectedToSteeringField?.GetValue(sonar) is bool cts && cts;
                if (!connectedToSteering && LegacyConfig.LegacyUI && sonar.GuiFrame != null && ControlContainerField?.GetValue(sonar) is GUIFrame)
                {
                    GUIFrame? prevStyled = null;
                    snap.LastStyledStandaloneFrame?.TryGetTarget(out prevStyled);
                    if (!ReferenceEquals(prevStyled, sonar.GuiFrame))
                    {
                        LegacyScreenLayoutManager.ApplyToMachineGuiFrame(sonar);
                        snap.LastStyledStandaloneFrame = new WeakReference<GUIFrame>(sonar.GuiFrame);
                    }
                }
            }
            else if (snap.Swapped)
            {
                if (legacyPingCircle != null) { RestoreSprite(sonar, PingCircleField, legacyPingCircle, snap.OriginalPingCircle); }
                if (legacyRadarOverlay != null) { RestoreSprite(sonar, ScreenOverlayField, legacyRadarOverlay, snap.OriginalScreenOverlay); }
                if (legacyScreenBackground != null) { RestoreSprite(sonar, ScreenBackgroundField, legacyScreenBackground, snap.OriginalScreenBackground); }
                if (legacyRadarBlip != null) { RestoreSprite(sonar, SonarBlipField, legacyRadarBlip, snap.OriginalSonarBlip); }
                RestoreSprite(sonar, LineSpriteField, null, snap.OriginalLineSprite);
                snap.LastStyledStandaloneFrame = null;
                snap.Swapped = false;
                SwappedSonarCount = Math.Max(0, SwappedSonarCount - 1);
            }
        }
        catch (Exception ex)
        {
            LegacyLogger.Warning($"LegacySonarManager.SyncSonarSprites failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Restores a Sonar's original sprites immediately before Sonar.RemoveComponentSpecific() disposes them,
    /// preventing shared static Legacy sprites from being disposed when an individual item/level unloads!
    /// </summary>
    internal static void RestoreBeforeRemoval(ItemComponent? sonar)
    {
        if (sonar == null) { return; }
        SyncSonarSprites(sonar, enableLegacy: false);
        Snapshots.Remove(sonar);
    }

    /// <summary>
    /// Synchronizes Legacy sprites and blip gradients right before Sonar.UpdateHUDComponentSpecific runs,
    /// guaranteeing screenBackground and sprites are valid before directional-ping/steerRadius math executes.
    /// </summary>
    internal static void OnUpdateSonarHudPrefix(ItemComponent? sonar)
    {
        if (sonar == null) { return; }
        if (!LegacyConfig.LegacySonar)
        {
            SyncSonarSprites(sonar, false);
            return;
        }

        SyncSonarSprites(sonar, true);
        if (!gradientSwapped)
        {
            ApplyOrRestoreBlipGradient(true);
        }
    }

    /// <summary>
    /// Ensures Legacy sonar sprites &amp; 5-stop phosphor gradient are synchronized before DrawSonar renders.
    /// The dark-abyssal circular scope backdrop is rendered natively by DrawSonar via legacyScreenBackground.
    /// </summary>
    internal static void OnDrawSonarPrefix(ItemComponent sonar, SpriteBatch spriteBatch, Rectangle rect)
    {
        _ = spriteBatch;
        _ = rect;

        if (!LegacyConfig.LegacySonar || sonar == null)
        {
            SyncSonarSprites(sonar, false);
            return;
        }

        SyncSonarSprites(sonar, true);
        if (!gradientSwapped)
        {
            ApplyOrRestoreBlipGradient(true);
        }
    }

    /// <summary>
    /// Restores Legacy Radar's longer phosphor echo persistence across the ping cycle so cave walls
    /// and creatures remain legible between sweeps rather than vanishing prematurely.
    /// </summary>
    internal static void OnUpdateSonarHudPostfix(ItemComponent sonar, float deltaTime)
    {
        if (!LegacyConfig.LegacySonar || sonar == null || deltaTime <= 0f || fadeFailed || BlipFadeTimerField == null) { return; }

        try
        {
            if (sonar.Item == null || sonar.Item.Condition < sonar.Item.MaxCondition * 0.5f) { return; }
            if (SonarBlipsListField?.GetValue(sonar) is not IList blips || blips.Count == 0) { return; }

            // Modern decays at 0.5/s at 100% condition; compensating +0.16/s restores Legacy's ~0.34/s slow phosphor decay!
            float bonus = MathHelper.Clamp(deltaTime * 0.16f, 0f, 0.05f);
            for (int i = 0; i < blips.Count; i++)
            {
                object? blip = blips[i];
                if (blip == null) { continue; }
                if (fade != null)
                {
                    ref float timer = ref fade(blip);
                    if (timer > 0.05f && timer < 1.95f) { timer += bonus; }
                }
                else if (BlipFadeTimerField.GetValue(blip) is float ft && ft > 0.05f && ft < 1.95f)
                {
                    BlipFadeTimerField.SetValue(blip, ft + bonus);
                }
            }
        }
        catch (Exception ex)
        {
            fadeFailed = true;
            LegacyLogger.Warning($"Sonar persistence unavailable, retaining native fade: {ex.Message}");
        }
    }
}

[HarmonyPatch]
internal static class LegacySonarDrawPatch
{
    private static MethodBase TargetMethod()
    {
        Type t = AccessTools.TypeByName("Barotrauma.Items.Components.Sonar")
            ?? throw new InvalidOperationException("Barotrauma.Items.Components.Sonar not found");
        return AccessTools.Method(t, "DrawSonar", new[] { typeof(SpriteBatch), typeof(Rectangle) })
            ?? throw new InvalidOperationException("Sonar.DrawSonar(SpriteBatch, Rectangle) not found");
    }

    private static void Prefix(ItemComponent __instance, SpriteBatch spriteBatch, Rectangle rect)
    {
        LegacySonarManager.OnDrawSonarPrefix(__instance, spriteBatch, rect);
    }

    private static void Postfix(ItemComponent __instance, SpriteBatch spriteBatch, Rectangle rect)
    {
        Perception.Mind.Sonar(__instance.Item,spriteBatch,rect);
    }
}

[HarmonyPatch]
internal static class LegacySonarUpdateHudPatch
{
    private static MethodBase TargetMethod()
    {
        Type t = AccessTools.TypeByName("Barotrauma.Items.Components.Sonar")
            ?? throw new InvalidOperationException("Barotrauma.Items.Components.Sonar not found");
        return AccessTools.Method(t, "UpdateHUDComponentSpecific", new[] { typeof(Character), typeof(float), typeof(Camera) })
            ?? throw new InvalidOperationException("Sonar.UpdateHUDComponentSpecific not found");
    }

    private static void Prefix(ItemComponent __instance)
    {
        LegacySonarManager.OnUpdateSonarHudPrefix(__instance);
    }

    private static void Postfix(ItemComponent __instance, float deltaTime)
    {
        LegacySonarManager.OnUpdateSonarHudPostfix(__instance, deltaTime);
    }
}

[HarmonyPatch]
internal static class LegacySonarRemovePatch
{
    private static MethodBase TargetMethod()
    {
        Type t = AccessTools.TypeByName("Barotrauma.Items.Components.Sonar")
            ?? throw new InvalidOperationException("Barotrauma.Items.Components.Sonar not found");
        return AccessTools.Method(t, "RemoveComponentSpecific", Type.EmptyTypes)
            ?? throw new InvalidOperationException("Sonar.RemoveComponentSpecific not found");
    }

    private static void Prefix(ItemComponent __instance)
    {
        LegacySonarManager.RestoreBeforeRemoval(__instance);
    }
}
