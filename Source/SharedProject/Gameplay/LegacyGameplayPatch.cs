using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BarotraumaLegacyRestoration.Core;
using Barotrauma;
using Barotrauma.Items.Components;
using BarotraumaLegacyRestoration.Configuration;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace BarotraumaLegacyRestoration.Gameplay;

/// <summary>
/// Selected Legacy gameplay refinements gated by the ServerAuthority 'legacy_gameplay' setting
/// so singleplayer and multiplayer stay cleanly synchronized without stripping modern mechanics.
/// </summary>
[HarmonyPatch(typeof(Controller))]
internal static class LegacyPeriscopeGameplayPatch
{
    [HarmonyPatch(nameof(Controller.SecondaryUse))]
    [HarmonyPostfix]
    private static void SecondaryUsePostfix(Controller __instance, float deltaTime, Character character)
    {
        if (!LegacyConfig.LegacyGameplay) { return; }
#if CLIENT
        // Exact Legacy Controller.cs line 214: snappy periscope camera offset lerp (10x/s)
        if (character != null && character == Character.Controlled && character.ViewTarget is Item focusItem)
        {
            Camera? cam = GameMain.GameScreen?.Cam;
            if (cam != null && focusItem.Prefab != null)
            {
                float targetOffset = focusItem.Prefab.OffsetOnSelected * focusItem.OffsetOnSelectedMultiplier;
                cam.OffsetAmount = MathHelper.Lerp(cam.OffsetAmount, targetOffset, MathHelper.Clamp(deltaTime * 10.0f, 0f, 1f));
            }
        }
#endif
    }
}

/// <summary>
/// Respects the ServerAuthority 'legacy_submarines' toggle (enabled by default):
/// When disabled, hides migrated original Legacy submarines ("... (Legacy)") from submarine
/// selection lists without removing any modern submarines.
/// </summary>
[HarmonyPatch(typeof(SubmarineInfo), nameof(SubmarineInfo.SavedSubmarines), MethodType.Getter)]
internal static class LegacySubmarinesFilterPatch
{
    private static void Postfix(ref IEnumerable<SubmarineInfo> __result)
    {
#if CLIENT
        // The network lobby's server list controls availability. Keep the local lookup complete
        // so advertised hashes can be matched before the server's settings snapshot arrives.
        if (GameMain.Client != null) { return; }
#endif
        if (LegacyConfig.LegacySubmarines || __result == null) { return; }
        if (string.IsNullOrEmpty(LegacyPaths.ModDir)) { return; }
        string fleetDirectory = Path.Combine(LegacyPaths.ContentDir, "Submarines", "Legacy");
        __result = __result.Where(s => !IsPackagedSubmarine(s?.FilePath, fleetDirectory));
    }

    private static bool IsPackagedSubmarine(string? file, string fleetDirectory)
    {
        if (string.IsNullOrEmpty(file)) { return false; }
        try
        {
            string relative = Path.GetRelativePath(fleetDirectory, file);
            return Path.GetFileName(relative) == relative &&
                   string.Equals(Path.GetExtension(relative), ".sub", StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException) { return false; }
        catch (IOException) { return false; }
        catch (NotSupportedException) { return false; }
    }
}
