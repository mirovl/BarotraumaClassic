using System.Reflection;
using Barotrauma;
using BarotraumaLegacyRestoration.Configuration;
using BarotraumaLegacyRestoration.Core;
using HarmonyLib;
using Microsoft.Xna.Framework.Graphics;

namespace BarotraumaLegacyRestoration.Menu;

[HarmonyPatch(typeof(MainMenuScreen))]
internal static class MainMenuPatches
{
    [HarmonyPatch(nameof(MainMenuScreen.Select))]
    [HarmonyPostfix]
    private static void SelectPostfix(MainMenuScreen __instance)
    {
        if (Plugin.Stopping) { return; }
        LegacyMainMenuRenderer.OnMainMenuSelected(__instance);
    }

    [HarmonyPatch(nameof(MainMenuScreen.Update))]
    [HarmonyPostfix]
    private static void UpdatePostfix(MainMenuScreen __instance, double deltaTime)
    {
        if (Plugin.Stopping) { return; }
        LegacyMainMenuRenderer.Update(__instance, (float)deltaTime);
    }

    [HarmonyPatch(nameof(MainMenuScreen.DrawBackground))]
    [HarmonyPrefix]
    private static bool DrawBackgroundPrefix(MainMenuScreen __instance, GraphicsDevice graphics, SpriteBatch spriteBatch)
    {
        if (Plugin.Stopping || !LegacyConfig.LegacyMenu) { return true; }
        return !LegacyMainMenuRenderer.DrawLegacyBackground(__instance, graphics, spriteBatch);
    }

    [HarmonyPatch("SelectTab", new[] { typeof(GUIButton), typeof(object) })]
    [HarmonyPostfix]
    private static void SelectTabPostfix(MainMenuScreen __instance)
    {
        if (Plugin.Stopping) { return; }
        if (LegacyConfig.LegacyMenu)
        {
            LegacyMainMenuRenderer.EnforceHiddenModernElements(__instance);
            LegacyMainMenuRenderer.SyncSelectedTabHighlight(__instance);
        }
        if (LegacyConfig.LegacyUI)
        {
            Campaign.LegacyCampaignFlowManager.ApplyToMainMenuCampaignSetup(__instance);
        }
    }

    [HarmonyPatch("SetMenuTabPositioning")]
    [HarmonyPostfix]
    private static void SetMenuTabPositioningPostfix(MainMenuScreen __instance)
    {
        if (Plugin.Stopping) { return; }
        if (LegacyConfig.LegacyMenu)
        {
            LegacyMainMenuRenderer.EnforceHiddenModernElements(__instance);
            LegacyMainMenuRenderer.PositionMenuTabsForLegacy(__instance);
        }
    }
}

/// <summary>
/// Patches MainMenuScreen.SelectTab(Tab) directly (private nested enum overload called by ReturnToMainMenu,
/// ShowTutorialSkipWarning, Credits close button, and SelectTab(GUIButton, object)).
/// Modern SelectTab(Tab) unconditionally sets titleText.Visible = true, leftTextFooterLayout.Visible = true,
/// and rightTextFooterLayout.Visible = true — this Postfix immediately re-enforces Legacy hiding on every switch!
/// </summary>
[HarmonyPatch]
internal static class MainMenuSelectTabEnumPatch
{
    private static MethodBase? TargetMethod()
    {
        System.Type? tabEnumType = typeof(MainMenuScreen).GetNestedType("Tab", BindingFlags.NonPublic | BindingFlags.Public);
        if (tabEnumType == null) { return null; }
        return AccessTools.Method(typeof(MainMenuScreen), "SelectTab", new[] { tabEnumType });
    }

    private static void Postfix(MainMenuScreen __instance)
    {
        if (Plugin.Stopping) { return; }
        if (LegacyConfig.LegacyMenu)
        {
            LegacyMainMenuRenderer.EnforceHiddenModernElements(__instance);
            LegacyMainMenuRenderer.SyncSelectedTabHighlight(__instance);
        }
        if (LegacyConfig.LegacyUI)
        {
            Campaign.LegacyCampaignFlowManager.ApplyToMainMenuCampaignSetup(__instance);
        }
    }
}
