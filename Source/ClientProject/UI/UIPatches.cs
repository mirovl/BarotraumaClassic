using System;
using System.Collections.Generic;
using System.Reflection;
using Barotrauma;
using Barotrauma.Steam;
using BarotraumaLegacyRestoration.Configuration;
using BarotraumaLegacyRestoration.Core;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace BarotraumaLegacyRestoration.UI;

[HarmonyPatch(typeof(GUIColor), nameof(GUIColor.Value), MethodType.Getter)]
internal static class GUIColorLegacyPatch
{
    private static readonly AccessTools.FieldRef<GUISelector<GUIColorPrefab>, Identifier>? IdField =
        TryCreateIdAccessor();

    private static AccessTools.FieldRef<GUISelector<GUIColorPrefab>, Identifier>? TryCreateIdAccessor()
    {
        try
        {
            return AccessTools.FieldRefAccess<GUISelector<GUIColorPrefab>, Identifier>("Identifier");
        }
        catch
        {
            return null;
        }
    }

    private static void Postfix(GUIColor __instance, ref Color __result)
    {
        if (!LegacyConfig.LegacyUI) { return; }

        Identifier id = IdField != null ? IdField(__instance) : __instance.Identifier;
        if (!id.IsEmpty && LegacyUIStyleManager.TryGetLegacyPaletteColor(id.Value, out Color legacyColor))
        {
            __result = legacyColor;
        }
    }
}

/// <summary>
/// Restores Barotrauma Legacy's lighter technical Exo2-Medium / Exo2-Light / Code Pro Bold fonts
/// while preserving 100% Cyrillic readability (Russian uses Exo2-Medium/Light + Oswald-Bold for LargeFont)
/// and preserving all CJK font overrides untouched.
/// </summary>
[HarmonyPatch(typeof(GUIFontPrefab), "GetFontFilePath")]
internal static class LegacyFontPrefabPatch
{
    private static void Postfix(ContentXElement element, ref string? __result)
    {
        if (!LegacyConfig.LegacyUI || string.IsNullOrEmpty(__result) || element == null) { return; }

        // Never override CJK / NotoSans or Russian Cyrillic Oswald-Bold overrides
        if (__result.Contains("NotoSans", StringComparison.OrdinalIgnoreCase) ||
            __result.Contains("Oswald", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        string tagName = element.Name.LocalName;
        if (tagName.Equals("Font", StringComparison.OrdinalIgnoreCase) &&
            __result.EndsWith("Exo2-SemiBold.otf", StringComparison.OrdinalIgnoreCase))
        {
            // Legacy GUI.cs line 74: Exo2-Medium.otf (full Latin + Cyrillic coverage)
            __result = "Content/Fonts/Exo2-Medium.otf";
        }
        else if ((tagName.Equals("SmallFont", StringComparison.OrdinalIgnoreCase) ||
                  tagName.Equals("UnscaledSmallFont", StringComparison.OrdinalIgnoreCase)) &&
                 __result.EndsWith("Exo2-SemiBold.otf", StringComparison.OrdinalIgnoreCase))
        {
            // Legacy GUI.cs line 75: Exo2-Light.otf (full Latin + Cyrillic coverage)
            __result = "Content/Fonts/Exo2-Light.otf";
        }
        else if (tagName.Equals("LargeFont", StringComparison.OrdinalIgnoreCase) &&
                 __result.EndsWith("BebasNeue-Regular.otf", StringComparison.OrdinalIgnoreCase) &&
                 !GameSettings.CurrentConfig.Language.ToString().Equals("Russian", StringComparison.OrdinalIgnoreCase))
        {
            // Legacy GUI.cs line 76: Code Pro Bold.otf for Latin; Russian keeps Oswald-Bold.ttf for Cyrillic clarity
            __result = "Content/Fonts/Code Pro Bold.otf";
        }
    }
}

/// <summary>
/// Sanitizes GUIComponent color backing fields directly after GUIComponent.ApplyStyle.
/// Writes ONLY to non-virtual backing fields (never calls virtual setters like Color/HoverColor),
/// making it 100% safe when invoked during base GUIComponent..ctor before derived constructors
/// (GUIListBox, GUIButton, GUITextBox, GUISelectionCarousel, etc.) finish initializing children.
/// </summary>
[HarmonyPatch(typeof(GUIComponent), nameof(GUIComponent.ApplyStyle))]
internal static class LegacyGUIComponentApplyStylePatch
{
    private static void Postfix(GUIComponent __instance)
    {
        if (!LegacyConfig.LegacyUI || __instance == null) { return; }
        LegacyUIStyleManager.SanitizeComponentColorFields(__instance);
    }
}

/// <summary>
/// Sanitizes GUITextBlock text-color backing fields directly after GUITextBlock.ApplyStyle.
/// Upgrades dark-teal button/tab/header text (16,34,33) on dark Legacy metal without virtual calls.
/// </summary>
[HarmonyPatch(typeof(GUITextBlock), nameof(GUITextBlock.ApplyStyle))]
internal static class LegacyGUITextBlockApplyStylePatch
{
    private static void Postfix(GUITextBlock __instance)
    {
        if (!LegacyConfig.LegacyUI || __instance == null) { return; }
        LegacyUIStyleManager.SanitizeTextBlockColorFields(__instance);
    }
}

/// <summary>
/// Deterministic screen-switch synchronization: whenever any screen (ServerListScreen, SubEditorScreen,
/// CharacterEditorScreen, NetLobbyScreen, MainMenuScreen, GameScreen, etc.) is selected and its recorded
/// style generation is behind LegacyUIStyleManager.StyleGeneration, refresh its component tree once.
/// Eliminates reliance on frame-delay polling for lazy or previously constructed screens.
/// </summary>
[HarmonyPatch(typeof(Screen), nameof(Screen.Select))]
internal static class LegacyScreenSelectStyleSyncPatch
{
    private static void Postfix(Screen __instance)
    {
        if (__instance == null) { return; }
        LegacyUIStyleManager.RefreshScreenIfStale(__instance);
        LegacyScreenLayoutManager.ApplyToScreen(__instance);
    }
}

/// <summary>
/// Structural Legacy layout patches for dialogs, context menus, frames, main menu tabs,
/// machine GUIs, and health monitor windows (v0.9.7).
/// </summary>
[HarmonyPatch(typeof(GUIFrame), "Draw")]
internal static class LegacyGUIFrameChromePatch
{
    private static void Prefix(GUIFrame __instance, SpriteBatch spriteBatch)
    {
        LegacyScreenLayoutManager.DrawTaggedFrameBackdrop(__instance, spriteBatch);
    }

    private static void Postfix(GUIFrame __instance, SpriteBatch spriteBatch)
    {
        LegacyScreenLayoutManager.DrawTaggedFrameChrome(__instance, spriteBatch);
    }
}

[HarmonyPatch]
internal static class LegacyMessageBoxChromePatch
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        return typeof(GUIMessageBox).GetConstructors(BindingFlags.Public | BindingFlags.Instance);
    }

    private static void Postfix(GUIMessageBox __instance)
    {
        LegacyScreenLayoutManager.ApplyToMessageBox(__instance);
    }
}

[HarmonyPatch]
internal static class LegacyContextMenuChromePatch
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        foreach (MethodInfo m in typeof(GUIContextMenu).GetMethods(BindingFlags.Public | BindingFlags.Static))
        {
            if (m.Name == nameof(GUIContextMenu.CreateContextMenu))
            {
                yield return m;
            }
        }
    }

    private static void Postfix(GUIContextMenu? __result)
    {
        LegacyScreenLayoutManager.ApplyToContextMenu(__result);
    }
}

[HarmonyPatch]
internal static class LegacyMainMenuTabLayoutPatch
{
    private static MethodBase TargetMethod()
    {
        Type tabEnum = typeof(MainMenuScreen).GetNestedType("Tab", BindingFlags.NonPublic | BindingFlags.Public)
            ?? throw new InvalidOperationException("MainMenuScreen.Tab not found");
        return AccessTools.Method(typeof(MainMenuScreen), "SelectTab", new[] { tabEnum })
            ?? throw new InvalidOperationException("MainMenuScreen.SelectTab(Tab) not found");
    }

    private static void Postfix(MainMenuScreen __instance)
    {
        LegacyScreenLayoutManager.ApplyToMainMenuTabs(__instance);
    }
}

[HarmonyPatch(typeof(ServerListScreen), "CreateUI")]
internal static class LegacyServerListLayoutPatch
{
    private static void Postfix(ServerListScreen __instance)
    {
        LegacyScreenLayoutManager.ApplyToServerListScreen(__instance);
    }
}

/// <summary>
/// Deterministic hot-load completion hook: MutableWorkshopMenu.Apply() runs PopulateInstalledModLists(),
/// RefreshDlcNotificationVisibility(), and SettingsMenu.RecreateModSettingsTab() immediately AFTER
/// ContentPackageManager.EnabledPackages.SetRegular() finishes invoking Plugin.OnContentLoaded().
/// Synchronizing right after Apply() finishes guarantees all rebuilt Mods/ModSettings controls,
/// live screens, atlases, menu layout, and music are 100% harmonized without relying on arbitrary frame delays.
/// </summary>
[HarmonyPatch]
internal static class LegacyWorkshopApplyHotLoadPatch
{
    private static MethodBase TargetMethod()
    {
        Type t = AccessTools.TypeByName("Barotrauma.Steam.MutableWorkshopMenu")
            ?? throw new InvalidOperationException("Barotrauma.Steam.MutableWorkshopMenu not found");
        return AccessTools.Method(t, "Apply")
            ?? throw new InvalidOperationException("Barotrauma.Steam.MutableWorkshopMenu.Apply not found");
    }

    private static void Postfix()
    {
        Plugin.OnDeterministicHotLoadSettled();
    }
}

/// <summary>
/// Deterministic SettingsMenu lifecycle hooks (SettingsMenu is internal in Barotrauma.dll):
/// harmonizes newly constructed SettingsMenu windows and switched/recreated tabs immediately.
/// </summary>
[HarmonyPatch]
internal static class LegacySettingsMenuCreatePatch
{
    private static MethodBase TargetMethod()
    {
        Type t = AccessTools.TypeByName("Barotrauma.SettingsMenu")
            ?? throw new InvalidOperationException("Barotrauma.SettingsMenu not found");
        return AccessTools.Method(t, "Create")
            ?? throw new InvalidOperationException("Barotrauma.SettingsMenu.Create not found");
    }

    private static void Postfix(object? __result)
    {
        if (!LegacyConfig.LegacyUI || !LegacyUIStyleManager.IsApplied || __result == null) { return; }
        LegacySettingsWindow.ResetMode();
        LegacyUIStyleManager.RefreshSettingsMenu(__result);
        LegacyScreenLayoutManager.ApplyToSettingsMenu(__result);
        LegacySettingsWindow.TryApplyLegacyTwoColumnSettings(__result);
    }
}

[HarmonyPatch]
internal static class LegacySettingsMenuSelectTabPatch
{
    private static MethodBase TargetMethod()
    {
        Type t = AccessTools.TypeByName("Barotrauma.SettingsMenu")
            ?? throw new InvalidOperationException("Barotrauma.SettingsMenu not found");
        return AccessTools.Method(t, "SelectTab")
            ?? throw new InvalidOperationException("Barotrauma.SettingsMenu.SelectTab not found");
    }

    private static void Postfix(object? __instance)
    {
        if (!LegacyConfig.LegacyUI || !LegacyUIStyleManager.IsApplied || __instance == null) { return; }
        LegacyUIStyleManager.RefreshSettingsMenu(__instance);
        LegacyScreenLayoutManager.ApplyToSettingsMenu(__instance);
    }
}
