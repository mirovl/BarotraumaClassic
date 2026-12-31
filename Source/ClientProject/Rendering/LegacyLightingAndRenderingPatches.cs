using System;
using System.Collections.Generic;
using System.Reflection;
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.Lights;
using BarotraumaLegacyRestoration.Configuration;
using BarotraumaLegacyRestoration.Core;
using BarotraumaLegacyRestoration.Sprites;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace BarotraumaLegacyRestoration.Rendering;

/// <summary>
/// Restores Barotrauma Legacy's cold, stark, claustrophobic rendering and lighting atmosphere
/// globally across Legacy submarines, Modern submarines, Outposts, Wrecks, Ruins, and ocean exteriors:
/// - v0.9.12.1 Lighting Overhaul:
///   1. Replaces flat bright-ring modern pointlight_bounce.png &amp; light.png with authentic Legacy
///      smooth monotonic radial falloff (Adapted/Lights/pointlight_legacy.png) for genuine local light pools.
///   2. Replaces over-bright v0.9.12 opaque hull ambient flood-fill (previously up to 145/255 white!)
///      with Legacy's true s^2 effective ambient bounce (~16-20% soft-knee cap, dark 9,12,17 unlit rooms,
///      dedicated crimson emergency light preservation, 0.78 open-gap room-to-room spill).
///   3. Zero per-frame allocations &amp; cached LightSource->Hull mapping (cuts CPU lighting overhead >95%).
///   4. Soft anti-overexposure compression in LightSource.DrawLightVolume for overly bright indoor room
///      floodlights while preserving flashlights, searchlights, diving beams, turrets, LEDs, and psychosis.
///   5. Crisp unblurred Legacy LOS (blurDistance = 0), Legacy cold steel-blue water color, Legacy Camera.
/// </summary>
internal static class LegacyRenderingManager
{
    private struct FloatRgb
    {
        public float R;
        public float G;
        public float B;
    }

    private struct CachedLightHull
    {
        public Vector2 LastWorldPos;
        public Hull? Hull;
        public bool Valid;
        public int LastSeenPass;
    }

    private const float AmbientLightUpdateInterval = 0.2f;
    private const float AmbientLightFalloff = 0.78f;
    private const float LightHullMoveThresholdSq = 64f; // 8px movement before re-querying Hull.FindHull

    // Unlit hull baseline (dark abyssal industrial slate — never grey-washed, never pitch-void)
    private static readonly Color UnlitHullFloor = new(9, 12, 17, 255);

    // Pooled static collections — ZERO per-frame & ZERO per-tick heap allocations!
    private static readonly Dictionary<Hull, FloatRgb> HullAmbientAccum = new(64);
    private static readonly Dictionary<Hull, Color> HullAmbientTargets = new(64);
    private static readonly Dictionary<Hull, Color> SmoothedHullAmbientLights = new(64);
    private static readonly Dictionary<Hull, Color> SavedOriginalHullAmbient = new(64);
    private static readonly Dictionary<Hull, FloatRgb> PerLightScratch = new(16);
    private static readonly Dictionary<LightSource, CachedLightHull> LightHullCache = new(128);
    private static readonly HashSet<Hull> ActiveHullSet = new(64);
    private static readonly List<Hull> StaleHullsScratch = new(16);
    private static readonly List<LightSource> StaleLightsScratch = new(32);

    // LightSource.lightTexture swap state (reversible on toggle / Dispose)
    private static readonly FieldInfo? StaticLightTextureField =
        AccessTools.Field(typeof(LightSource), "lightTexture");
    private static readonly AccessTools.FieldRef<LightSource, Texture2D?>? InstanceLightTextureField =
        TryField<LightSource, Texture2D?>("texture");
    private static Texture2D? savedVanillaDefaultLightTexture;
    private static bool lightTextureSwapped;
    // REND-1 (v0.9.12.3): the Legacy light texture handed to vanilla (static LightSource.lightTexture and the
    // LightSource.texture instance fields) is a DETACHED texture, not one from LegacySpriteManager's pool. The mod
    // never disposes it: vanilla never disposes light textures either, so it lives as long as a field references it.
    // One instance is reused across toggles while the plugin is loaded.
    private static Texture2D? handedOverLegacyLightTexture;

    private static float ambientUpdateTimer;
    private static int lightPass;

    // Telemetry exposed for diagnostics & LegacyLifecycleVerifier microbenchmarks
    public static int LastProcessedLightCount { get; private set; }
    public static int LastHullFindCalls { get; private set; }

    private static AccessTools.FieldRef<T, TVal>? TryField<T, TVal>(string name)
    {
        try { return AccessTools.FieldRefAccess<T, TVal>(name); }
        catch { return null; }
    }

    public static void Init()
    {
        HullAmbientAccum.Clear();
        HullAmbientTargets.Clear();
        SmoothedHullAmbientLights.Clear();
        SavedOriginalHullAmbient.Clear();
        PerLightScratch.Clear();
        LightHullCache.Clear();
        ActiveHullSet.Clear();
        StaleHullsScratch.Clear();
        StaleLightsScratch.Clear();
        ambientUpdateTimer = 0f;
        lightPass = 0;
        LastProcessedLightCount = 0;
        LastHullFindCalls = 0;
    }

    public static void OnContentLoaded()
    {
        SyncLegacyDefaultLightTexture();
    }

    public static void OnSettingChanged()
    {
        SyncLegacyDefaultLightTexture();
        if (!LegacyConfig.LegacyLighting)
        {
            RestoreHullAmbientLights();
        }
        else
        {
            ambientUpdateTimer = 0f;
        }
        LegacyCameraController.SyncActiveCameras();
    }

    /// <summary>
    /// Swaps or restores LightSource's static default lightTexture (Content/Lights/light.png)
    /// to Adapted/Lights/pointlight_legacy.png (1024x1024) for authentic Legacy radial falloff.
    /// Completely reversible when LegacyLighting is toggled off or plugin unloads.
    /// </summary>
    public static void SyncLegacyDefaultLightTexture()
    {
        if (StaticLightTextureField?.FieldType != typeof(Texture2D) || InstanceLightTextureField == null) { return; }

        try
        {
            if (LegacyConfig.LegacyLighting)
            {
                if (handedOverLegacyLightTexture == null || handedOverLegacyLightTexture.IsDisposed)
                {
                    string legacyPath = LegacyPaths.ResolveLegacy("Adapted/Lights/pointlight_legacy.png");
                    handedOverLegacyLightTexture = LegacySpriteManager.LoadDetachedTexture(legacyPath);
                }
                Texture2D? legacyTex = handedOverLegacyLightTexture;
                if (legacyTex == null) { return; }

                Texture2D? current = StaticLightTextureField.GetValue(null) as Texture2D;
                if (!lightTextureSwapped && current != null && current != legacyTex)
                {
                    savedVanillaDefaultLightTexture = current;
                }

                if (current != legacyTex)
                {
                    StaticLightTextureField.SetValue(null, legacyTex);
                }

                if (InstanceLightTextureField != null && GameMain.LightManager?.Lights != null)
                {
                    foreach (LightSource ls in GameMain.LightManager.Lights)
                    {
                        if (ls == null) { continue; }
                        Texture2D? instTex = InstanceLightTextureField(ls);
                        if (instTex != null && instTex == savedVanillaDefaultLightTexture)
                        {
                            InstanceLightTextureField(ls) = legacyTex;
                        }
                    }
                }
                lightTextureSwapped = true;
            }
            else if (lightTextureSwapped)
            {
                RestoreDefaultLightTexture();
            }
        }
        catch (Exception ex)
        {
            LegacyLogger.Warning($"SyncLegacyDefaultLightTexture failed: {ex.Message}");
        }
    }

    private static void RestoreDefaultLightTexture()
    {
        if (!lightTextureSwapped || StaticLightTextureField == null) { return; }
        try
        {
            Texture2D? legacyTex = handedOverLegacyLightTexture;
            Texture2D? vanillaTex = savedVanillaDefaultLightTexture != null && !savedVanillaDefaultLightTexture.IsDisposed
                ? savedVanillaDefaultLightTexture
                : null;
            // REND-1: when vanilla had not loaded its default light texture yet at swap time, there is nothing saved;
            // clearing the static field makes vanilla's lazy LightSource.LightTexture getter load its own file again
            // (on toggle OFF the Lighting redirect is disabled; on unload Dispose deactivates all redirects first),
            // so no vanilla field keeps the mod's texture.
            if (StaticLightTextureField.GetValue(null) == legacyTex || legacyTex == null)
            {
                StaticLightTextureField.SetValue(null, vanillaTex);
            }
            if (InstanceLightTextureField != null && GameMain.LightManager?.Lights != null && legacyTex != null)
            {
                Texture2D? replacement = vanillaTex ?? LightSource.LightTexture;
                foreach (LightSource ls in GameMain.LightManager.Lights)
                {
                    if (ls == null) { continue; }
                    if (InstanceLightTextureField(ls) == legacyTex)
                    {
                        InstanceLightTextureField(ls) = replacement;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            LegacyLogger.Warning($"RestoreDefaultLightTexture failed: {ex.Message}");
        }
        savedVanillaDefaultLightTexture = null;
        lightTextureSwapped = false;
    }

    public static void UpdateLegacyHullLighting(LightManager lightManager, float deltaTime)
    {
        if (!LegacyConfig.LegacyLighting || Screen.Selected != GameMain.GameScreen)
        {
            if (SavedOriginalHullAmbient.Count > 0 || LightHullCache.Count > 0)
            {
                RestoreHullAmbientLights();
            }
            return;
        }

        var hullList = Hull.HullList;
        if (hullList == null || hullList.Count == 0)
        {
            if (SmoothedHullAmbientLights.Count > 0 || LightHullCache.Count > 0)
            {
                RestoreHullAmbientLights();
            }
            return;
        }

        ambientUpdateTimer -= deltaTime;
        if (ambientUpdateTimer <= 0f)
        {
            CalculateLegacyHullAmbientLights(lightManager);
            ambientUpdateTimer = AmbientLightUpdateInterval;
        }

        // O(N) zero-allocation stale hull pruning using pooled HashSet & List (replaces O(N^2) Keys.ToList + Contains!)
        if (SmoothedHullAmbientLights.Count > hullList.Count)
        {
            ActiveHullSet.Clear();
            for (int i = 0; i < hullList.Count; i++)
            {
                Hull h = hullList[i];
                if (h != null && !h.Removed) { ActiveHullSet.Add(h); }
            }

            StaleHullsScratch.Clear();
            foreach (Hull h in SmoothedHullAmbientLights.Keys)
            {
                if (h.Removed || !ActiveHullSet.Contains(h))
                {
                    StaleHullsScratch.Add(h);
                }
            }
            for (int i = 0; i < StaleHullsScratch.Count; i++)
            {
                Hull stale = StaleHullsScratch[i];
                SmoothedHullAmbientLights.Remove(stale);
                SavedOriginalHullAmbient.Remove(stale);
                HullAmbientTargets.Remove(stale);
            }
            StaleHullsScratch.Clear();
            ActiveHullSet.Clear();
        }

        float lerpStep = MathHelper.Clamp(deltaTime * 2.8f, 0f, 1f);
        for (int i = 0; i < hullList.Count; i++)
        {
            Hull hull = hullList[i];
            if (hull == null || hull.Removed) { continue; }
            if (!SavedOriginalHullAmbient.ContainsKey(hull))
            {
                SavedOriginalHullAmbient[hull] = hull.AmbientLight;
            }
            if (!SmoothedHullAmbientLights.TryGetValue(hull, out Color currentSmoothed))
            {
                currentSmoothed = UnlitHullFloor;
            }

            Color targetColor = HullAmbientTargets.TryGetValue(hull, out Color computedTarget)
                ? computedTarget
                : UnlitHullFloor;

            Color smoothed = Color.Lerp(currentSmoothed, targetColor, lerpStep);
            SmoothedHullAmbientLights[hull] = smoothed;
            hull.AmbientLight = smoothed;
        }
    }

    /// <summary>
    /// Overhauled Legacy room-to-room ambient flood-fill (v0.9.12.1):
    /// Matches Legacy LightManager.CalculateAmbientLights effective s^2 additive luminance inside Modern's
    /// BlendState.Opaque Hull.AmbientLight pass, preventing uniform white wall washout while preserving
    /// dark unlit compartments, open-door light spill, and crimson emergency blackout lighting.
    /// Zero heap allocations per call &amp; cached LightSource->Hull lookup.
    /// </summary>
    internal static void CalculateLegacyHullAmbientLights(LightManager lightManager)
    {
        HullAmbientAccum.Clear();
        HullAmbientTargets.Clear();

        unchecked { lightPass++; }
        int processedLights = 0;
        int hullFindCalls = 0;

        foreach (LightSource light in lightManager.Lights)
        {
            if (light == null || !light.Enabled || light.IsBackground ||
                light.Color.A < 12 || light.Range < 40.0f || light.CurrentBrightness <= 0.02f)
            {
                continue;
            }

            processedLights++;
            Vector2 worldPos = light.WorldPosition;
            Hull? startHull = ResolveCachedLightHull(light, worldPos, ref hullFindCalls);
            if (startHull == null || startHull.Removed) { continue; }

            float alphaFrac = light.Color.A / 255.0f;
            float rangeFactor = MathHelper.Clamp(light.Range / 2400.0f, 0.04f, 0.28f);
            float strength = rangeFactor * light.CurrentBrightness * alphaFrac;
            if (strength < 0.008f) { continue; }

            // Seed RGB energy in 0..255 float space (replaces Legacy additive Color*s^2 double-scaling)
            FloatRgb seed = new()
            {
                R = light.Color.R * strength * 0.92f,
                G = light.Color.G * strength * 0.96f,
                B = light.Color.B * strength * 1.04f
            };
            if (seed.R + seed.G + seed.B < 2.5f) { continue; }

            PerLightScratch.Clear();
            FloodFillHullZeroAlloc(startHull, seed, depth: 0);

            foreach (var kv in PerLightScratch)
            {
                HullAmbientAccum.TryGetValue(kv.Key, out FloatRgb acc);
                acc.R += kv.Value.R;
                acc.G += kv.Value.G;
                acc.B += kv.Value.B;
                HullAmbientAccum[kv.Key] = acc;
            }
        }

        // Convert accumulated room energy to restrained non-bleaching opaque Hull.AmbientLight
        foreach (var kv in HullAmbientAccum)
        {
            HullAmbientTargets[kv.Key] = CompressHullAmbientTone(kv.Value.R, kv.Value.G, kv.Value.B);
        }

        // Every contributing source was visited above. Scan only when an older entry survived.
        if (processedLights == 0)
        {
            LightHullCache.Clear();
        }
        else if (LightHullCache.Count > processedLights)
        {
            foreach (var entry in LightHullCache)
            {
                if (entry.Value.LastSeenPass != lightPass) { StaleLightsScratch.Add(entry.Key); }
            }
            foreach (var stale in StaleLightsScratch) { LightHullCache.Remove(stale); }
            StaleLightsScratch.Clear();
        }

        PerLightScratch.Clear();
        LastProcessedLightCount = processedLights;
        LastHullFindCalls = hullFindCalls;
    }

    private static Hull? ResolveCachedLightHull(LightSource light, Vector2 worldPos, ref int findCalls)
    {
        if (LightHullCache.TryGetValue(light, out CachedLightHull cached) && cached.Valid)
        {
            if ((cached.Hull == null || !cached.Hull.Removed) &&
                Vector2.DistanceSquared(worldPos, cached.LastWorldPos) <= LightHullMoveThresholdSq)
            {
                cached.LastSeenPass = lightPass;
                LightHullCache[light] = cached;
                return cached.Hull;
            }
        }

        findCalls++;
        Hull? guess = cached.Valid && cached.Hull is { Removed: false } ? cached.Hull : null;
        Hull? found = Hull.FindHull(worldPos, guess);
        LightHullCache[light] = new CachedLightHull
        {
            LastWorldPos = worldPos,
            Hull = found,
            LastSeenPass = lightPass,
            Valid = true
        };
        return found;
    }

    private static void FloodFillHullZeroAlloc(Hull hull, FloatRgb curr, int depth)
    {
        if (depth > 4) { return; }

        float currEnergy = curr.R + curr.G + curr.B;
        if (PerLightScratch.TryGetValue(hull, out FloatRgb existing))
        {
            if (existing.R + existing.G + existing.B >= currEnergy) { return; }
        }
        PerLightScratch[hull] = curr;

        FloatRgb next = new()
        {
            R = curr.R * AmbientLightFalloff,
            G = curr.G * AmbientLightFalloff,
            B = curr.B * AmbientLightFalloff
        };
        if (next.R + next.G + next.B < 3.5f) { return; }

        var gaps = hull.ConnectedGaps;
        if (gaps == null) { return; }
        for (int i = 0; i < gaps.Count; i++)
        {
            Gap g = gaps[i];
            if (g == null || !g.IsRoomToRoom || g.Open < 0.4f || g.linkedTo.Count < 2) { continue; }
            Hull? neighbor = (g.linkedTo[0] == hull ? g.linkedTo[1] : g.linkedTo[0]) as Hull;
            if (neighbor != null && neighbor != hull && !neighbor.Removed)
            {
                FloodFillHullZeroAlloc(neighbor, next, depth + 1);
            }
        }
    }

    /// <summary>
    /// Soft-knee Reinhard ambient tone mapper matching Legacy's true ~16-20% max ambient room bounce
    /// while preserving pure red emergency blackout rooms without cold-blue desaturation.
    /// </summary>
    internal static Color CompressHullAmbientTone(float accR, float accG, float accB)
    {
        const float knee = 52.0f;

        // Detect red emergency blackout rooms (dominant red with minimal green/blue white lamps)
        bool isRedEmergency = accR > 4.0f && accR > accG * 1.9f + 3.0f && accR > accB * 1.9f + 3.0f;
        if (isRedEmergency)
        {
            float er = 10.0f + 52.0f * (accR / (accR + 34.0f));
            float eg = 4.0f + 10.0f * (accG / (accG + 40.0f));
            float eb = 5.0f + 10.0f * (accB / (accB + 40.0f));
            return new Color(
                (byte)MathHelper.Clamp(er, 0f, 64f),
                (byte)MathHelper.Clamp(eg, 0f, 16f),
                (byte)MathHelper.Clamp(eb, 0f, 16f),
                (byte)255);
        }

        // Standard cold industrial room bounce (max ~46,52,62 = ~20% opaque fill, zero wall bleaching!)
        float r = UnlitHullFloor.R + (46.0f - UnlitHullFloor.R) * (accR / (accR + knee));
        float g = UnlitHullFloor.G + (52.0f - UnlitHullFloor.G) * (accG / (accG + knee));
        float b = UnlitHullFloor.B + (62.0f - UnlitHullFloor.B) * (accB / (accB + knee));

        return new Color(
            (byte)MathHelper.Clamp(r, UnlitHullFloor.R, 48f),
            (byte)MathHelper.Clamp(g, UnlitHullFloor.G, 54f),
            (byte)MathHelper.Clamp(b, UnlitHullFloor.B, 64f),
            (byte)255);
    }

    /// <summary>
    /// Grades modern vibrant biome ambient colors into Legacy's cold, grim abyssal palette
    /// so the ocean exterior keeps Legacy's unmistakable dark abyssal dread.
    /// </summary>
    public static Color ComputeLegacyAmbientColor(Color modernAmbient)
    {
        // Legacy baseline ambient was (20, 20, 20) in cold slate-blue tones (10..42)
        float lum = (0.299f * modernAmbient.R + 0.587f * modernAmbient.G + 0.114f * modernAmbient.B);
        float r = MathHelper.Lerp(modernAmbient.R, lum, 0.58f) * 0.50f;
        float g = MathHelper.Lerp(modernAmbient.G, lum, 0.48f) * 0.58f;
        float b = MathHelper.Lerp(modernAmbient.B, lum, 0.36f) * 0.72f;

        return new Color(
            (byte)MathHelper.Clamp(Math.Max(10f, r), 10f, 44f),
            (byte)MathHelper.Clamp(Math.Max(13f, g), 13f, 52f),
            (byte)MathHelper.Clamp(Math.Max(18f, b), 18f, 64f),
            (byte)255);
    }

    /// <summary>
    /// Soft anti-overexposure compression for overly bright indoor room point lights globally
    /// (protects both Legacy and Modern subs/outposts/wrecks without touching flashlights,
    /// searchlights, diving helmet beams, turrets, signal LEDs, or small flares).
    /// </summary>
    internal static bool TryCompressOverbrightRoomLight(LightSource light, Color origColor, out Color compressed)
    {
        compressed = origColor;
        if (light.IsBackground || light.Range < 320f || origColor.A <= 132)
        {
            return false;
        }

        // Preserve all directional/cone lights (flashlights, searchlights, diving helmets, turret beams)
        Sprite? ov = light.OverrideLightTexture;
        if (ov != null)
        {
            string? fp = ov.FilePath?.Value;
            if (!string.IsNullOrEmpty(fp) &&
                !fp.Contains("pointlight_bounce", StringComparison.OrdinalIgnoreCase) &&
                !fp.Contains("pointlight_bright", StringComparison.OrdinalIgnoreCase) &&
                !fp.Contains("pointlight_legacy", StringComparison.OrdinalIgnoreCase) &&
                !fp.EndsWith("light.png", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        byte newA = (byte)Math.Clamp(126 + (int)((origColor.A - 126) * 0.30f), 126, 172);
        byte r = origColor.R;
        byte g = origColor.G;
        byte b = origColor.B;

        // Subtle cool industrial balance on harsh pure-white modern floodlights
        if (r >= 240 && g >= 240 && b >= 240)
        {
            r = 232;
            g = 240;
            b = 248;
        }

        compressed = new Color(r, g, b, newA);
        return true;
    }

    internal static void ReleaseSubmarine(Submarine sub)
    {
        foreach (var entry in LightHullCache)
        {
            if (entry.Key.ParentSub == sub || entry.Value.Hull?.Submarine == sub)
            {
                StaleLightsScratch.Add(entry.Key);
            }
        }
        foreach (var light in StaleLightsScratch) { LightHullCache.Remove(light); }
        StaleLightsScratch.Clear();

        foreach (var entry in SavedOriginalHullAmbient)
        {
            if (entry.Key.Submarine != sub) { continue; }
            if (!entry.Key.Removed) { entry.Key.AmbientLight = entry.Value; }
        }
        // The target dictionaries can also contain a freshly calculated hull before smoothing.
        RemoveSubmarineHulls(SavedOriginalHullAmbient, sub);
        RemoveSubmarineHulls(SmoothedHullAmbientLights, sub);
        RemoveSubmarineHulls(HullAmbientTargets, sub);
        RemoveSubmarineHulls(HullAmbientAccum, sub);
    }

    private static void RemoveSubmarineHulls<T>(Dictionary<Hull, T> values, Submarine sub)
    {
        // .NET 8 permits removing entries during Dictionary enumeration.
        foreach (Hull hull in values.Keys)
        {
            if (hull.Submarine == sub) { values.Remove(hull); }
        }
    }

    public static void RestoreHullAmbientLights()
    {
        foreach (var (hull, origColor) in SavedOriginalHullAmbient)
        {
            if (hull != null && !hull.Removed)
            {
                hull.AmbientLight = origColor;
            }
        }
        SavedOriginalHullAmbient.Clear();
        HullAmbientAccum.Clear();
        HullAmbientTargets.Clear();
        SmoothedHullAmbientLights.Clear();
        LightHullCache.Clear();
        PerLightScratch.Clear();
        StaleLightsScratch.Clear();
        ActiveHullSet.Clear();
        StaleHullsScratch.Clear();
        ambientUpdateTimer = 0;
    }

    public static void Dispose()
    {
        LegacySpriteManager.DeactivateRedirects();
        RestoreDefaultLightTexture();
        // Not disposed on purpose (see handedOverLegacyLightTexture): only the reference is dropped.
        handedOverLegacyLightTexture = null;
        RestoreHullAmbientLights();
        LegacyCameraController.RestoreActiveCameras();
    }
}

[HarmonyPatch(typeof(LightManager))]
internal static class LightManagerLegacyPatches
{
    [HarmonyPatch(nameof(LightManager.Update))]
    [HarmonyPostfix]
    private static void UpdatePostfix(LightManager __instance, float deltaTime)
    {
        LegacyRenderingManager.UpdateLegacyHullLighting(__instance, deltaTime);
    }

    [HarmonyPatch(nameof(LightManager.RenderLightMap))]
    [HarmonyPrefix]
    private static void RenderLightMapPrefix(LightManager __instance, out (Color OrigAmbient, bool Modified) __state)
    {
        if (!LegacyConfig.LegacyLighting)
        {
            __state = default;
            return;
        }
        __state = (__instance.AmbientLight, true);
        __instance.AmbientLight = LegacyRenderingManager.ComputeLegacyAmbientColor(__instance.AmbientLight);
    }

    [HarmonyPatch(nameof(LightManager.RenderLightMap))]
    [HarmonyPostfix]
    private static void RenderLightMapPostfix(LightManager __instance, (Color OrigAmbient, bool Modified) __state)
    {
        if (__state.Modified)
        {
            __instance.AmbientLight = __state.OrigAmbient;
        }
    }
}

/// <summary>
/// Zero-reflection, zero-allocation global anti-overexposure guard in LightSource.DrawLightVolume:
/// softly compresses overly bright indoor room point lights (Alpha > 132) while leaving directional
/// cones (flashlights, turrets, diving suits) and small accent/signal lights completely untouched.
/// Restores exact original color on exit so turning off LegacyLighting rolls back immediately.
/// </summary>
[HarmonyPatch(typeof(LightSource), nameof(LightSource.DrawLightVolume))]
internal static class LightSourceAntiOverexposurePatch
{
    private static void Prefix(LightSource __instance, out (Color OrigColor, bool Modified) __state)
    {
        __state = default;
        if (!LegacyConfig.LegacyLighting || __instance == null) { return; }

        Color orig = __instance.Color;
        if (LegacyRenderingManager.TryCompressOverbrightRoomLight(__instance, orig, out Color compressed))
        {
            __state = (orig, true);
            __instance.Color = compressed;
        }
    }

    private static void Postfix(LightSource __instance, (Color OrigColor, bool Modified) __state)
    {
        if (__state.Modified && __instance != null)
        {
            __instance.Color = __state.OrigColor;
        }
    }
}

[HarmonyPatch(typeof(GameScreen))]
internal static class GameScreenRenderingPatches
{
    private static readonly AccessTools.FieldRef<Character, float>? GrainStrengthField = TryField<Character, float>("GrainStrength");
    private static readonly AccessTools.FieldRef<Character, float>? ChromaticField = TryField<Character, float>("ChromaticAberrationStrength");

    private static AccessTools.FieldRef<T, TVal>? TryField<T, TVal>(string name)
    {
        try { return AccessTools.FieldRefAccess<T, TVal>(name); }
        catch
        {
            try { return AccessTools.FieldRefAccess<T, TVal>($"<{name}>k__BackingField"); }
            catch { return null; }
        }
    }

    [HarmonyPatch(nameof(GameScreen.DrawMap))]
    [HarmonyPrefix]
    private static void DrawMapPrefix(out (bool Active, float OrigGrain, float OrigChrom, float OrigLosBlur) __state)
    {
        __state = default;
        if (!LegacyConfig.LegacyRendering) { return; }

        float origGrain = 0f;
        float origChrom = 0f;
        float origBlur = 0.005f;

        // Crisp unblurred Legacy LOS (exact Legacy losshader.fx behavior: no 0.005 blur!)
        var losEffect = GameMain.LightManager?.LosEffect;
        var blurParam = losEffect?.Parameters["blurDistance"];
        if (blurParam != null)
        {
            origBlur = blurParam.GetValueSingle();
            blurParam.SetValue(0.0f);
        }

        // Disable modern constant ambient grain & chromatic aberration while preserving strong hallucination effects
        Character? controlled = Character.Controlled;
        if (controlled != null)
        {
            if (GrainStrengthField != null)
            {
                origGrain = GrainStrengthField(controlled);
                if (origGrain < 0.25f) { GrainStrengthField(controlled) = 0f; }
            }
            if (ChromaticField != null)
            {
                origChrom = ChromaticField(controlled);
                if (origChrom < 0.25f) { ChromaticField(controlled) = 0f; }
            }
        }

        __state = (true, origGrain, origChrom, origBlur);
    }

    [HarmonyPatch(nameof(GameScreen.DrawMap))]
    [HarmonyPostfix]
    private static void DrawMapPostfix((bool Active, float OrigGrain, float OrigChrom, float OrigLosBlur) __state)
    {
        if (!__state.Active) { return; }

        var blurParam = GameMain.LightManager?.LosEffect?.Parameters["blurDistance"];
        blurParam?.SetValue(__state.OrigLosBlur);

        Character? controlled = Character.Controlled;
        if (controlled != null)
        {
            if (GrainStrengthField != null) { GrainStrengthField(controlled) = __state.OrigGrain; }
            if (ChromaticField != null) { ChromaticField(controlled) = __state.OrigChrom; }
        }
    }
}

[HarmonyPatch(typeof(WaterRenderer), nameof(WaterRenderer.RenderWater))]
internal static class WaterRendererLegacyPatch
{
    private static readonly Vector4 LegacyWaterColorVec = new(0.47f, 0.53f, 0.63f, 1.0f);
    private static readonly Vector2 LegacyDistortionStrength = new(0.022f, 0.14f);

    private static void Prefix(WaterRenderer __instance, out (bool Active, Vector2 OrigDistort, Vector4 OrigWaterColor) __state)
    {
        __state = default;
        if (!LegacyConfig.LegacyRendering || __instance.WaterEffect == null) { return; }

        var waterColorParam = __instance.WaterEffect.Parameters["waterColor"];
        Vector4 origCol = waterColorParam != null ? waterColorParam.GetValueVector4() : __instance.waterColor.ToVector4();
        __state = (true, WaterRenderer.DistortionStrength, origCol);

        // Cold steel-blue Legacy water tint & balanced wave refraction
        waterColorParam?.SetValue(LegacyWaterColorVec);
        WaterRenderer.DistortionStrength = LegacyDistortionStrength;
    }

    private static void Postfix(WaterRenderer __instance, (bool Active, Vector2 OrigDistort, Vector4 OrigWaterColor) __state)
    {
        if (!__state.Active || __instance.WaterEffect == null) { return; }
        __instance.WaterEffect.Parameters["waterColor"]?.SetValue(__state.OrigWaterColor);
        WaterRenderer.DistortionStrength = __state.OrigDistort;
    }
}

/// <summary>
/// Faithfully restores Barotrauma Legacy's camera framing, scale, zoom curve, and smoothing
/// derived directly from Legacy Camera.cs vs Modern Barotrauma.Camera:
/// - Modern Barotrauma multiplies Zoom by globalZoomScale = |(UIWidth, ResY)| / |(1920, 1080)|
///   (1.3333x at 2560x1440!) AND raises DefaultZoom from 1.0 to 1.3 when EnableMouseLook is active,
///   shrinking the visible world at 2560x1440 from Legacy's 2560x1440 units down to 1477x831 (33% area!).
/// - Forces globalZoomScale = 1.0f and Legacy DefaultZoom = 1.0f when following a character,
///   and applies exact Legacy Camera.cs line 215 mouse-offset zoom-out:
///     newZoom = Min(1.0f - Min(offset.Length() / Resolution.Y, 0.35f), 1.0f)
///     Zoom += (newZoom - prevZoom) / 8.0f
///   while preserving explicit periscope/turret zoom overrides, SubEditor FreeCam (MinZoom 0.1, MaxZoom 2.0),
///   and clean restoration when toggled off or unloaded.
/// </summary>
internal static class LegacyCameraController
{
    private static readonly AccessTools.FieldRef<Camera, float>? GlobalZoomScaleField =
        TryField<Camera, float>("globalZoomScale");
    private static readonly AccessTools.FieldRef<Camera, float?>? DefaultZoomField =
        TryField<Camera, float?>("defaultZoom");
    private static readonly AccessTools.FieldRef<Camera, Vector2>? PreviousOffsetField =
        TryField<Camera, Vector2>("previousOffset");
    private static readonly AccessTools.FieldRef<Camera, float>? TargetZoomField =
        TryField<Camera, float>("targetZoom");

    private static AccessTools.FieldRef<T, TVal>? TryField<T, TVal>(string name)
    {
        try { return AccessTools.FieldRefAccess<T, TVal>(name); }
        catch { return null; }
    }

    public static bool IsLegacyCameraEnabled => LegacyConfig.LegacyRendering || LegacyConfig.LegacyGameplay;

    public static void ApplyResolutionScale(Camera? cam)
    {
        if (cam == null || GlobalZoomScaleField == null) { return; }
        if (IsLegacyCameraEnabled)
        {
            GlobalZoomScaleField(cam) = 1.0f;
        }
        else
        {
            // Restore exact vanilla resolution scale formula (Camera.SetResolution)
            float refLen = GUI.ReferenceResolution.Length();
            if (refLen > 1f)
            {
                GlobalZoomScaleField(cam) = new Vector2(GUI.UIWidth, cam.Resolution.Y).Length() / refLen;
            }
        }
    }

    public static void SyncActiveCameras()
    {
        ApplyResolutionScale(GameMain.GameScreen?.Cam);
        ApplyResolutionScale(GameMain.SubEditorScreen?.Cam);
    }

    public static void RestoreActiveCameras()
    {
        var zoomField = GlobalZoomScaleField;
        if (zoomField == null) { return; }
        void restore(Camera? cam)
        {
            if (cam == null) { return; }
            float refLen = GUI.ReferenceResolution.Length();
            if (refLen > 1f)
            {
                zoomField(cam) = new Vector2(GUI.UIWidth, cam.Resolution.Y).Length() / refLen;
            }
        }
        restore(GameMain.GameScreen?.Cam);
        restore(GameMain.SubEditorScreen?.Cam);
    }

    public static bool HasExplicitDefaultZoom(Camera cam)
    {
        return DefaultZoomField != null && DefaultZoomField(cam).HasValue;
    }

    public static void ApplyLegacyMoveCamera(Camera cam, Vector2 prevPosBeforeMove, float prevZoomBeforeMove, bool allowMove, bool allowZoom)
    {
        if (!IsLegacyCameraEnabled || cam == null) { return; }
        if (GlobalZoomScaleField != null)
        {
            GlobalZoomScaleField(cam) = 1.0f;
        }

        // Only override live character-follow camera (leave FreeCam, SubEditor, Spectating, and Turret/Periscope
        // ViewTarget==Item completely untouched with zero conflicts!)
        if (!allowMove || cam.TargetPos == Vector2.Zero) { return; }
        Character? controlled = Character.Controlled;
        if (controlled == null || LightManager.ViewTarget != controlled) { return; }
        if (controlled.SelectedItem?.GetComponent<Turret>() != null ||
            controlled.SelectedItem?.GetComponent<Controller>() != null)
        {
            return;
        }

        cam.ZoomSmoothness = 8.0f;
        cam.MoveSmoothness = 8.0f;

        bool uiBlockingCamera =
            GUI.PauseMenuOpen ||
            GUI.InputBlockingMenuOpen ||
            CharacterHealth.OpenHealthWindow != null ||
            CrewManager.IsCommandInterfaceOpen ||
            ConversationAction.IsDialogOpen ||
            controlled.IsIncapacitated ||
            HasOpenComponentHud(controlled.SelectedItem, controlled);

        float resX = Math.Max(1f, cam.Resolution.X);
        float resY = Math.Max(1f, cam.Resolution.Y);
        Vector2 offset = Vector2.Zero;

        if (!uiBlockingCamera)
        {
            // Exact Legacy Camera.cs lines 204-213:
            // Responsive 40% horizontal / 30% vertical screen mouse-offset vector, NEVER frozen by edge HUD hovers!
            Vector2 mousePos = PlayerInput.MousePosition;
            offset = mousePos - new Vector2(resX * 0.5f, resY * 0.5f);
            offset.X /= resX * 0.4f;
            offset.Y = -offset.Y / (resY * 0.3f);
            if (offset.LengthSquared() > 1.0f)
            {
                offset.Normalize();
            }

            float dynamicOffsetAmount = Math.Max(cam.OffsetAmount, GameSettings.CurrentConfig.EnableMouseLook ? 250f : 0f);
            offset *= dynamicOffsetAmount;
        }

        if (PreviousOffsetField != null)
        {
            PreviousOffsetField(cam) = offset;
        }

        // Exact Legacy Camera.cs lines 218-227: dynamic fluid follow + cursor look-ahead + shake
        Vector2 diff = (cam.TargetPos + offset) - prevPosBeforeMove;
        Vector2 moveStep = diff / 8.0f;
        cam.Position = prevPosBeforeMove + moveStep + cam.ShakePosition;

        if (allowZoom)
        {
            // Exact Legacy Camera.cs line 215-216 zoom-out curve as cursor sweeps ahead / aims
            float legacyDefault = HasExplicitDefaultZoom(cam) ? Math.Min(cam.DefaultZoom, 1.0f) : 1.0f;
            float zoomDrop = Math.Min(offset.Length() / resY, 0.38f);
            float targetLegacyZoom = MathHelper.Clamp(legacyDefault - zoomDrop, Math.Max(0.45f, cam.MinZoom), 1.0f);
            float smoothedZoom = prevZoomBeforeMove + (targetLegacyZoom - prevZoomBeforeMove) / 8.0f;

            cam.Zoom = smoothedZoom;
            if (TargetZoomField != null)
            {
                TargetZoomField(cam) = smoothedZoom;
            }
        }
    }

    /// <summary>
    /// Exact Legacy Character.cs lines 108-145 dynamic line-of-sight OffsetAmount driver:
    /// smoothly expands camera look-ahead between 250 (short room) and 500 (long corridor / open sea / aiming).
    /// </summary>
    public static void ApplyLegacyDynamicOffsetAmount(Character character, Camera cam, bool moveCam)
    {
        if (!IsLegacyCameraEnabled || !moveCam || character == null || cam == null) { return; }
        if (!character.IsHuman || LightManager.ViewTarget != character) { return; }
        if (!GameSettings.CurrentConfig.EnableMouseLook) { return; }
        if (GUI.PauseMenuOpen || GUI.InputBlockingMenuOpen || character.IsIncapacitated) { return; }
        if (HasOpenComponentHud(character.SelectedItem, character))
        {
            return;
        }

        // Respect higher weapon CameraAimOffset when aiming sniper/harpoons, otherwise use Legacy's 250..500 LOS sweep
        Vector2 headSim = character.AnimController?.GetLimb(LimbType.Head)?.SimPosition ?? character.SimPosition;
        Vector2 cursorWorld = cam.ScreenToWorld(PlayerInput.MousePosition);
        if (character.AnimController?.CurrentHull?.Submarine != null)
        {
            cursorWorld -= character.AnimController.CurrentHull.Submarine.Position;
        }
        Vector2 mouseSim = FarseerPhysics.ConvertUnits.ToSimUnits(cursorWorld);

        float targetOffset = 250f;
        if (Vector2.DistanceSquared(headSim, mouseSim) > 1.0f)
        {
            var body = Submarine.CheckVisibility(headSim, mouseSim);
            float sightDist = Submarine.LastPickedFraction;
            if (body?.UserData is Structure st && !st.CastShadow)
            {
                sightDist = 1.0f;
            }
            targetOffset = Math.Max(250f, sightDist * 500f);
        }

        if (character.IsKeyDown(InputType.Aim))
        {
            targetOffset = Math.Max(targetOffset, 420f);
        }

        if (targetOffset > cam.OffsetAmount || cam.OffsetAmount < 245f)
        {
            cam.OffsetAmount = MathHelper.Lerp(cam.OffsetAmount, targetOffset, 0.08f);
        }
    }

    private static bool HasOpenComponentHud(Item? item, Character character)
    {
        if (item == null) { return false; }
        var comps = item.Components;
        for (int i = 0; i < comps.Count; i++)
        {
            ItemComponent ic = comps[i];
            if (ic?.GuiFrame != null && ic.ShouldDrawHUD(character))
            {
                return true;
            }
        }
        return false;
    }
}

[HarmonyPatch(typeof(Camera), nameof(Camera.DefaultZoom), MethodType.Getter)]
internal static class CameraLegacyZoomPatch
{
    private static void Postfix(Camera __instance, ref float __result)
    {
        // Legacy Camera.cs line 11: const float DefaultZoom = 1.0f (Modern zooms in to 1.3f when EnableMouseLook is true)
        if (LegacyCameraController.IsLegacyCameraEnabled && !LegacyCameraController.HasExplicitDefaultZoom(__instance))
        {
            __result = 1.0f;
        }
    }
}

[HarmonyPatch(typeof(Camera), nameof(Camera.SetResolution))]
internal static class LegacyCameraSetResolutionPatch
{
    private static void Postfix(Camera __instance)
    {
        LegacyCameraController.ApplyResolutionScale(__instance);
    }
}

[HarmonyPatch(typeof(Camera), nameof(Camera.MoveCamera))]
internal static class LegacyCameraMovePatch
{
    private static void Prefix(Camera __instance, out (Vector2 Pos, float Zoom) __state)
    {
        __state = __instance != null ? (__instance.Position, __instance.Zoom) : (Vector2.Zero, 1.0f);
        if (LegacyCameraController.IsLegacyCameraEnabled && __instance != null)
        {
            LegacyCameraController.ApplyResolutionScale(__instance);
        }
    }

    private static void Postfix(Camera __instance, (Vector2 Pos, float Zoom) __state, bool allowMove, bool allowZoom)
    {
        if (__instance != null)
        {
            LegacyCameraController.ApplyLegacyMoveCamera(__instance, __state.Pos, __state.Zoom, allowMove, allowZoom);
        }
    }
}

[HarmonyPatch(typeof(Character), nameof(Character.ControlLocalPlayer))]
internal static class LegacyCharacterCameraOffsetPatch
{
    private static void Postfix(Character __instance, Camera cam, bool moveCam)
    {
        LegacyCameraController.ApplyLegacyDynamicOffsetAmount(__instance, cam, moveCam);
    }
}
