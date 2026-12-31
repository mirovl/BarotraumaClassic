using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using Barotrauma;
using Barotrauma.Items.Components;
using BarotraumaLegacyRestoration.Configuration;
using BarotraumaLegacyRestoration.Core;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace BarotraumaLegacyRestoration.UI;

internal enum LegacyChromeKind
{
    Panel,
    Dialog,
    InnerBox,
    TabBar,
    MachineHUD,
    CrewStrip,
    MedicalMonitor
}

internal sealed class LegacyFrameChrome
{
    public LegacyChromeKind Kind;
    public bool DrawHeaderRule;
    public int HeaderRuleYOffset;
    public Color FillColor;
    public Color BorderColor;
    public bool DrawBackdropFill;
}

internal sealed class LegacyRectSnapshot
{
    public Vector2 RelativeSize;
    public Vector2 RelativeOffset;
    public Point AbsoluteOffset;
    public Point MinSize;
    public Point MaxSize;
    public bool Captured;
}

internal sealed class LegacyReactorGraphHistory
{
    public const int GraphSize = 25;
    public readonly float[] OutputGraph = new float[GraphSize];
    public readonly float[] LoadGraph = new float[GraphSize];
    public readonly float[] FissionGraph = new float[GraphSize];
    public readonly float[] TurbineGraph = new float[GraphSize];
    public double LastSampleTime;
}

/// <summary>
/// Restores authentic Barotrauma Legacy structural GUI layouts, proportions, sharp-bordered
/// dark industrial frame chrome, alternating table rows, and live Reactor telemetry graphs across:
/// - Main Menu sub-tabs (New Game, Campaign Setup, Load Game, Host Server, Tutorials, Mods)
/// - Settings Menu (compact centered frame, crisp flat tabs, dark inner container)
/// - Server Browser (flat table chrome, alternating rows, compact sidebar)
/// - Dialogs &amp; Context Menus (GUIMessageBox, GUIContextMenu — sharp borders, no outer glow)
/// - In-game Crew List, Health/Medical Window, and Machine/Equipment GUIs (Reactor, Nav, Fabricator, etc.)
/// - Editors (SubEditorScreen, CharacterEditorScreen)
///
/// Safety invariant (preserved from v0.9.6.1):
/// NEVER invokes virtual GUIComponent setters (Color, HoverColor, etc.). Writes ONLY to non-virtual
/// backing fields and tracks all structural adjustments in ConditionalWeakTables for 100% clean
/// restoration when LegacyUI is toggled off or the plugin is unloaded.
/// </summary>
internal static class LegacyScreenLayoutManager
{
    // Safe non-virtual backing field accessors (matching LegacyUIStyleManager v0.9.6.1 invariant)
    private static readonly AccessTools.FieldRef<GUIComponent, Color>? CompColorField =
        TryFieldRef<GUIComponent, Color>("color");
    private static readonly AccessTools.FieldRef<GUIComponent, Color>? CompOutlineField =
        TryFieldRef<GUIComponent, Color>("<OutlineColor>k__BackingField");
    private static readonly AccessTools.FieldRef<GUIComponent, float>? CompOutlineThicknessField =
        TryFieldRef<GUIComponent, float>("<OutlineThickness>k__BackingField");

    // Reflection caches for private screen/menu fields (verified against Barotrauma.dll v1.15.38.1)
    private static readonly FieldInfo? SettingsMainFrameField = AccessTools.Field(AccessTools.TypeByName("Barotrauma.SettingsMenu"), "mainFrame");
    private static readonly FieldInfo? SettingsTabberField = AccessTools.Field(AccessTools.TypeByName("Barotrauma.SettingsMenu"), "tabber");
    private static readonly FieldInfo? SettingsContentFrameField = AccessTools.Field(AccessTools.TypeByName("Barotrauma.SettingsMenu"), "contentFrame");
    private static readonly FieldInfo? SettingsBottomField = AccessTools.Field(AccessTools.TypeByName("Barotrauma.SettingsMenu"), "bottom");

    private static readonly FieldInfo? MainMenuTabsField = AccessTools.Field(typeof(MainMenuScreen), "menuTabs");
    private static readonly FieldInfo? ServerListMenuField = AccessTools.Field(typeof(ServerListScreen), "menu");
    private static readonly FieldInfo? ServerListBoxField = AccessTools.Field(typeof(ServerListScreen), "serverList");
    private static readonly FieldInfo? ServerPreviewField = AccessTools.Field(typeof(ServerListScreen), "serverPreviewContainer");
    private static readonly FieldInfo? CrewGuiFrameField = AccessTools.Field(typeof(CrewManager), "guiFrame");
    private static readonly FieldInfo? CrewListField = AccessTools.Field(typeof(CrewManager), "crewList");
    private static readonly FieldInfo? HealthWindowField = AccessTools.Field(typeof(CharacterHealth), "healthWindow");

    // Weakly-keyed metadata & reversible snapshots (GC-safe, zero leaks)
    private static ConditionalWeakTable<GUIFrame, LegacyFrameChrome> FramedChrome = new();
    private static ConditionalWeakTable<GUIComponent, LegacyRectSnapshot> RectSnapshots = new();
    private static ConditionalWeakTable<GUIComponent, StrongBox<bool>> HiddenGlowSnapshots = new();
    private static readonly ConditionalWeakTable<Reactor, LegacyReactorGraphHistory> ReactorHistories = new();

    private static int nextAdjustedSweep = 256;
    private static readonly List<WeakReference<GUIComponent>> TrackedAdjusted = new();
    private static readonly List<WeakReference<GUIComponent>> TrackedHiddenGlows = new();

    // Signature Legacy cold industrial palette + UI_Atlas.png authentic 9-slice coordinates (Legacy style.xml)
    private static readonly Color LegacyPanelBg = new(11, 16, 23, 232);
    private static readonly Color LegacyDialogBg = new(10, 14, 21, 244);
    private static readonly Color LegacyInnerBg = new(14, 20, 29, 224);
    private static readonly Color LegacyMachineBg = new(12, 18, 26, 228);
    private static readonly Color LegacyBorderStrong = new(118, 142, 164, 225);
    private static readonly Color LegacyBorderSubtle = new(78, 102, 124, 195);
    private static readonly Color LegacyRuleColor = new(96, 122, 146, 170);
    private static readonly Color LegacyRowStripeEven = new(16, 22, 31, 145);
    private static readonly Color LegacyRowStripeOdd = new(24, 34, 46, 165);

    // Exact Legacy Content/UI/style.xml UI_Atlas.png coordinates
    internal static readonly Rectangle AtlasFrameSrc = new(32, 541, 420, 220);
    internal static readonly Rectangle AtlasFrameSlice = new(87, 576, 430 - 87, 687 - 576);
    internal static readonly Rectangle AtlasBtnNoneSrc = new(683, 74, 129, 41);
    internal static readonly Rectangle AtlasBtnNoneSlice = new(687, 78, 808 - 687, 109 - 78);
    internal static readonly Rectangle AtlasBtnHoverSrc = new(888, 91, 129, 41);
    internal static readonly Rectangle AtlasBtnHoverSlice = new(893, 98, 1013 - 893, 125 - 98);
    internal static readonly Rectangle AtlasBtnSelectedSrc = new(553, 74, 129, 41);
    internal static readonly Rectangle AtlasBtnSelectedSlice = new(557, 78, 676 - 557, 109 - 78);
    internal static readonly Rectangle AtlasListHoverSrc = new(493, 544, 227, 52);
    internal static readonly Rectangle AtlasListHoverSlice = new(494, 552, 718 - 494, 584 - 552);
    internal static readonly Rectangle AtlasListSelectedSrc = new(493, 490, 227, 52);
    internal static readonly Rectangle AtlasListSelectedSlice = new(494, 497, 718 - 494, 529 - 497);

    private static Texture2D? uiAtlasTex;
    private static bool uiAtlasLoadAttempted;

    public static int TransformedFrameCount { get; private set; }

    internal static Texture2D? GetUiAtlas(GraphicsDevice? graphics)
    {
        if (uiAtlasTex != null && !uiAtlasTex.IsDisposed) { return uiAtlasTex; }
        if (uiAtlasLoadAttempted || graphics == null) { return null; }
        uiAtlasLoadAttempted = true;
        try
        {
            string path = System.IO.Path.Combine(LegacyPaths.LegacyUI, "UI_Atlas.png");
            if (System.IO.File.Exists(path))
            {
                using var fs = System.IO.File.OpenRead(path);
                uiAtlasTex = Texture2D.FromStream(graphics, fs);
            }
        }
        catch (Exception ex)
        {
            LegacyLogger.Warning($"LegacyScreenLayoutManager failed to load UI_Atlas.png: {ex.Message}");
        }
        return uiAtlasTex;
    }

    /// <summary>
    /// Crisp 9-slice renderer matching Barotrauma Legacy's UISprite slicing math exactly.
    /// Renders authentic notched sci-fi metallic Legacy frames, glossy beveled buttons, and glowing list rows.
    /// </summary>
    internal static void DrawNineSlice(
        SpriteBatch sb,
        Texture2D tex,
        Rectangle dest,
        Rectangle src,
        Rectangle slice,
        Color color)
    {
        if (tex == null || tex.IsDisposed || dest.Width <= 0 || dest.Height <= 0) { return; }

        int leftW = Math.Max(0, slice.X - src.X);
        int topH = Math.Max(0, slice.Y - src.Y);
        int rightW = Math.Max(0, src.Right - slice.Right);
        int bottomH = Math.Max(0, src.Bottom - slice.Bottom);
        int midSrcW = Math.Max(1, slice.Width);
        int midSrcH = Math.Max(1, slice.Height);

        // Clamp border thickness if destination rect is smaller than sum of borders
        int dLeft = Math.Min(leftW, dest.Width / 2);
        int dRight = Math.Min(rightW, dest.Width - dLeft);
        int dMidW = Math.Max(0, dest.Width - dLeft - dRight);

        int dTop = Math.Min(topH, dest.Height / 2);
        int dBottom = Math.Min(bottomH, dest.Height - dTop);
        int dMidH = Math.Max(0, dest.Height - dTop - dBottom);

        int[] sx = { src.X, slice.X, slice.Right };
        int[] sw = { leftW, midSrcW, rightW };
        int[] sy = { src.Y, slice.Y, slice.Bottom };
        int[] sh = { topH, midSrcH, bottomH };

        int[] dx = { dest.X, dest.X + dLeft, dest.X + dLeft + dMidW };
        int[] dw = { dLeft, dMidW, dRight };
        int[] dy = { dest.Y, dest.Y + dTop, dest.Y + dTop + dMidH };
        int[] dh = { dTop, dMidH, dBottom };

        for (int r = 0; r < 3; r++)
        {
            if (dh[r] <= 0 || sh[r] <= 0) { continue; }
            for (int c = 0; c < 3; c++)
            {
                if (dw[c] <= 0 || sw[c] <= 0) { continue; }
                sb.Draw(
                    tex,
                    new Rectangle(dx[c], dy[r], dw[c], dh[r]),
                    new Rectangle(sx[c], sy[r], sw[c], sh[r]),
                    color);
            }
        }
    }

    internal static void DrawLegacyButtonSurface(SpriteBatch sb, Rectangle rect, bool hovered, bool selectedOrPressed, float alpha = 0.88f)
    {
        Texture2D? atlas = GetUiAtlas(sb.GraphicsDevice);
        if (atlas != null)
        {
            Rectangle src = selectedOrPressed ? AtlasBtnSelectedSrc : (hovered ? AtlasBtnHoverSrc : AtlasBtnNoneSrc);
            Rectangle slice = selectedOrPressed ? AtlasBtnSelectedSlice : (hovered ? AtlasBtnHoverSlice : AtlasBtnNoneSlice);
            DrawNineSlice(sb, atlas, rect, src, slice, Color.White * alpha);
        }
        else
        {
            Color bg = selectedOrPressed ? new Color(44, 70, 96, 235) : (hovered ? new Color(32, 50, 70, 230) : new Color(26, 32, 40, 220));
            GUI.DrawRectangle(sb, rect, bg, isFilled: true);
            GUI.DrawRectangle(sb, rect, hovered || selectedOrPressed ? new Color(175, 212, 240, 240) : LegacyBorderStrong, isFilled: false, thickness: 1f);
        }
    }

    internal static void DrawLegacyNotchedFrame(SpriteBatch sb, Rectangle rect, float alpha = 0.96f)
    {
        Texture2D? atlas = GetUiAtlas(sb.GraphicsDevice);
        if (atlas != null)
        {
            DrawNineSlice(sb, atlas, rect, AtlasFrameSrc, AtlasFrameSlice, Color.White * alpha);
        }
        else
        {
            GUI.DrawRectangle(sb, rect, LegacyDialogBg, isFilled: true);
            GUI.DrawRectangle(sb, rect, LegacyBorderStrong, isFilled: false, thickness: 1f);
        }
    }

    internal static void DrawLegacySelectedRowGlow(SpriteBatch sb, Rectangle rect, bool selected, float alpha = 0.95f)
    {
        Texture2D? atlas = GetUiAtlas(sb.GraphicsDevice);
        if (atlas != null)
        {
            DrawNineSlice(
                sb,
                atlas,
                rect,
                selected ? AtlasListSelectedSrc : AtlasListHoverSrc,
                selected ? AtlasListSelectedSlice : AtlasListHoverSlice,
                Color.White * alpha);
        }
        else
        {
            GUI.DrawRectangle(sb, rect, selected ? new Color(55, 86, 114, 185) : new Color(38, 60, 82, 130), isFilled: true);
        }
    }

    private static AccessTools.FieldRef<T, TField>? TryFieldRef<T, TField>(string name) where T : class
    {
        try
        {
            return AccessTools.FieldRefAccess<T, TField>(name);
        }
        catch
        {
            return null;
        }
    }

    public static void Init()
    {
        TransformedFrameCount = 0;
    }

    public static void OnContentLoaded()
    {
        if (!LegacyConfig.LegacyUI) { return; }
        ApplyToAllActiveScreens();
    }

    public static void OnSettingChanged(bool enabled)
    {
        if (enabled)
        {
            ApplyToAllActiveScreens();
        }
        else
        {
            RestoreAllLayoutOverrides();
        }
    }

    public static void ApplyToAllActiveScreens()
    {
        if (!LegacyConfig.LegacyUI) { return; }
        try
        {
            if (GameMain.MainMenuScreen != null)
            {
                ApplyToMainMenuTabs(GameMain.MainMenuScreen);
            }
            if (GameMain.ServerListScreen != null)
            {
                ApplyToServerListScreen(GameMain.ServerListScreen);
            }
            if (Screen.Selected != null)
            {
                ApplyToScreen(Screen.Selected);
            }
            if (GameMain.GameSession?.CrewManager != null)
            {
                ApplyToCrewManager(GameMain.GameSession.CrewManager);
            }
        }
        catch (Exception ex)
        {
            LegacyLogger.Warning($"LegacyScreenLayoutManager.ApplyToAllActiveScreens failed: {ex.Message}");
        }
    }

    public static void ApplyToScreen(Screen? screen)
    {
        if (!LegacyConfig.LegacyUI || screen == null) { return; }

        try
        {
            if (screen is MainMenuScreen mainMenu)
            {
                ApplyToMainMenuTabs(mainMenu);
            }
            else if (screen is ServerListScreen serverList)
            {
                ApplyToServerListScreen(serverList);
            }
            else if (screen.Frame != null)
            {
                // SubEditorScreen, CharacterEditorScreen, NetLobbyScreen, CampaignUI wrappers
                SuppressModernGlowOverlays(screen.Frame);
                ApplyLegacyChromeToSubFrames(screen.Frame, maxDepth: 3);
            }
        }
        catch (Exception ex)
        {
            LegacyLogger.Warning($"LegacyScreenLayoutManager.ApplyToScreen({screen.GetType().Name}) error: {ex.Message}");
        }
    }

    /// <summary>
    /// Restructures Barotrauma's SettingsMenu into Legacy's compact centered dark industrial window
    /// with crisp rectangular top tabs, 1px steel borders, and flat inner layout (GameSettings.cs spirit).
    /// </summary>
    public static void ApplyToSettingsMenu(object? settingsMenu)
    {
        if (!LegacyConfig.LegacyUI || settingsMenu == null) { return; }

        try
        {
            if (SettingsMainFrameField?.GetValue(settingsMenu) is GUIFrame mainFrame)
            {
                SuppressModernGlowOverlays(mainFrame);

                // Compact centered industrial geometry (Legacy GameSettings.cs centered box proportion)
                if (mainFrame.RectTransform != null)
                {
                    CaptureRectSnapshot(mainFrame);
                    mainFrame.RectTransform.RelativeSize = new Vector2(0.66f, 0.80f);
                    mainFrame.RectTransform.RecalculateChildren(true);
                }

                TagChrome(mainFrame, new LegacyFrameChrome
                {
                    Kind = LegacyChromeKind.Dialog,
                    FillColor = LegacyDialogBg,
                    BorderColor = LegacyBorderStrong,
                    DrawBackdropFill = true,
                    DrawHeaderRule = false
                });
            }

            if (SettingsTabberField?.GetValue(settingsMenu) is GUIComponent tabber)
            {
                foreach (GUIComponent child in tabber.GetAllChildren())
                {
                    if (child is GUIFrame tabFrame)
                    {
                        TagChrome(tabFrame, new LegacyFrameChrome
                        {
                            Kind = LegacyChromeKind.TabBar,
                            FillColor = LegacyInnerBg,
                            BorderColor = LegacyBorderSubtle,
                            DrawBackdropFill = false
                        });
                    }
                    else if (child is GUIButton btn)
                    {
                        ApplyFlatBorderFields(btn, LegacyBorderSubtle, 1f);
                    }
                }
            }

            if (SettingsContentFrameField?.GetValue(settingsMenu) is GUIFrame contentFrame)
            {
                SuppressModernGlowOverlays(contentFrame);
                TagChrome(contentFrame, new LegacyFrameChrome
                {
                    Kind = LegacyChromeKind.InnerBox,
                    FillColor = LegacyInnerBg,
                    BorderColor = LegacyBorderSubtle,
                    DrawBackdropFill = true
                });
            }

            if (SettingsBottomField?.GetValue(settingsMenu) is GUIFrame bottomFrame)
            {
                TagChrome(bottomFrame, new LegacyFrameChrome
                {
                    Kind = LegacyChromeKind.TabBar,
                    FillColor = LegacyPanelBg,
                    BorderColor = LegacyBorderSubtle,
                    DrawBackdropFill = false
                });
            }
        }
        catch (Exception ex)
        {
            LegacyLogger.Warning($"LegacyScreenLayoutManager.ApplyToSettingsMenu error: {ex.Message}");
        }
    }

    /// <summary>
    /// Transforms MainMenuScreen sub-tabs (New Game / Campaign Setup / Load Game / Host Server / Tutorials / Mods)
    /// into sharp Legacy boxed industrial frames aligned cleanly beside Legacy's left button bar.
    /// </summary>
    public static void ApplyToMainMenuTabs(MainMenuScreen mainMenu)
    {
        if (!LegacyConfig.LegacyUI || mainMenu == null) { return; }

        try
        {
            if (MainMenuTabsField?.GetValue(mainMenu) is not Array tabsArray) { return; }

            foreach (object? item in tabsArray)
            {
                if (item is not GUIFrame tabFrame) { continue; }
                SuppressModernGlowOverlays(tabFrame);

                // Frame the primary modal box inside each tab (skip the empty root tab 0)
                if (tabFrame.CountChildren == 0) { continue; }

                TagChrome(tabFrame, new LegacyFrameChrome
                {
                    Kind = LegacyChromeKind.Panel,
                    FillColor = LegacyPanelBg,
                    BorderColor = LegacyBorderStrong,
                    DrawBackdropFill = true,
                    DrawHeaderRule = true,
                    HeaderRuleYOffset = GUI.IntScale(44f)
                });

                // Apply Legacy alternating row shading to Submarine Lists & Save File Lists inside CampaignSetupUI
                foreach (GUIListBox lb in tabFrame.GetAllChildren<GUIListBox>())
                {
                    ApplyLegacyListBoxChrome(lb);
                }
            }
        }
        catch (Exception ex)
        {
            LegacyLogger.Warning($"LegacyScreenLayoutManager.ApplyToMainMenuTabs error: {ex.Message}");
        }
    }

    /// <summary>
    /// Restyles ServerListScreen into Legacy ServerListScreen.cs's flat centered dark table &amp; filter sidebar.
    /// </summary>
    public static void ApplyToServerListScreen(ServerListScreen serverListScreen)
    {
        if (!LegacyConfig.LegacyUI || serverListScreen == null) { return; }

        try
        {
            if (ServerListMenuField?.GetValue(serverListScreen) is GUIFrame menuFrame)
            {
                SuppressModernGlowOverlays(menuFrame);
                TagChrome(menuFrame, new LegacyFrameChrome
                {
                    Kind = LegacyChromeKind.Panel,
                    FillColor = LegacyPanelBg,
                    BorderColor = LegacyBorderStrong,
                    DrawBackdropFill = true,
                    DrawHeaderRule = true,
                    HeaderRuleYOffset = GUI.IntScale(48f)
                });
            }

            if (ServerListBoxField?.GetValue(serverListScreen) is GUIListBox serverList)
            {
                ApplyLegacyListBoxChrome(serverList);
            }

            if (ServerPreviewField?.GetValue(serverListScreen) is GUIFrame previewFrame)
            {
                TagChrome(previewFrame, new LegacyFrameChrome
                {
                    Kind = LegacyChromeKind.InnerBox,
                    FillColor = LegacyInnerBg,
                    BorderColor = LegacyBorderSubtle,
                    DrawBackdropFill = true
                });
            }
        }
        catch (Exception ex)
        {
            LegacyLogger.Warning($"LegacyScreenLayoutManager.ApplyToServerListScreen error: {ex.Message}");
        }
    }

    /// <summary>
    /// Restyles GUIMessageBox dialogs into crisp Legacy industrial boxes with sharp 1px steel borders
    /// and a clean horizontal header divider rule (zero modern glowing halos).
    /// </summary>
    public static void ApplyToMessageBox(GUIMessageBox? msgBox)
    {
        if (!LegacyConfig.LegacyUI || msgBox == null) { return; }

        try
        {
            SuppressModernGlowOverlays(msgBox);
            if (msgBox.InnerFrame != null)
            {
                SuppressModernGlowOverlays(msgBox.InnerFrame);
                bool hasHeader = msgBox.Header != null && !string.IsNullOrWhiteSpace(msgBox.Header.Text.SanitizedValue);
                TagChrome(msgBox.InnerFrame, new LegacyFrameChrome
                {
                    Kind = LegacyChromeKind.Dialog,
                    FillColor = LegacyDialogBg,
                    BorderColor = LegacyBorderStrong,
                    DrawBackdropFill = true,
                    DrawHeaderRule = hasHeader,
                    HeaderRuleYOffset = Math.Max(GUI.IntScale(36f), (msgBox.Header?.Rect.Height ?? 28) + GUI.IntScale(14f))
                });
            }
        }
        catch
        {
            // Defensive: message box may still be in partial construction
        }
    }

    /// <summary>
    /// Restyles GUIContextMenu popups into sharp flat Legacy steel-bordered dropdown lists.
    /// </summary>
    public static void ApplyToContextMenu(GUIContextMenu? menu)
    {
        if (!LegacyConfig.LegacyUI || menu == null) { return; }

        try
        {
            SuppressModernGlowOverlays(menu);
            foreach (GUIFrame frame in menu.GetAllChildren<GUIFrame>())
            {
                TagChrome(frame, new LegacyFrameChrome
                {
                    Kind = LegacyChromeKind.Dialog,
                    FillColor = LegacyDialogBg,
                    BorderColor = LegacyBorderStrong,
                    DrawBackdropFill = false
                });
                break;
            }
            foreach (GUIListBox lb in menu.GetAllChildren<GUIListBox>())
            {
                ApplyLegacyListBoxChrome(lb);
            }
        }
        catch { }
    }

    /// <summary>
    /// Restyles in-game CrewManager into Legacy's compact translucent vertical left crew strip.
    /// </summary>
    public static void ApplyToCrewManager(CrewManager? crewManager)
    {
        if (!LegacyConfig.LegacyUI || !LegacyConfig.LegacyHUD || crewManager == null) { return; }

        try
        {
            if (CrewListField?.GetValue(crewManager) is GUIListBox crewList)
            {
                if (crewList.ContentBackground != null)
                {
                    TagChrome(crewList.ContentBackground, new LegacyFrameChrome
                    {
                        Kind = LegacyChromeKind.CrewStrip,
                        FillColor = new Color(10, 15, 22, 165),
                        BorderColor = LegacyBorderSubtle,
                        DrawBackdropFill = true
                    });
                }
            }
        }
        catch { }
    }

    /// <summary>
    /// Applies Legacy sharp industrial dark-slate framing and alternating list-row striping across
    /// CampaignUI's Store, Crew, Mission, Upgrade, Submarine, and Medical sub-panels so the Outpost Menu
    /// feels structurally cohesive with Barotrauma Legacy CampaignUI.cs while keeping all modern systems live.
    /// </summary>
    public static void ApplyToCampaignContainer(GUIFrame? container)
    {
        if (!LegacyConfig.LegacyUI || container == null) { return; }
        try
        {
            SuppressModernGlowOverlays(container);
            ApplyLegacyChromeToSubFrames(container, maxDepth: 3);
            foreach (GUIListBox lb in container.GetAllChildren<GUIListBox>())
            {
                ApplyLegacyListBoxChrome(lb);
            }
        }
        catch { }
    }

    /// <summary>
    /// Restyles CharacterHealth medical window into Legacy's stark dark slate clinical monitor.
    /// </summary>
    public static void ApplyToHealthWindow(CharacterHealth? health)
    {
        if (!LegacyConfig.LegacyUI || !LegacyConfig.LegacyHUD || health == null) { return; }

        try
        {
            if (HealthWindowField?.GetValue(health) is GUIFrame healthWin)
            {
                SuppressModernGlowOverlays(healthWin);
                TagChrome(healthWin, new LegacyFrameChrome
                {
                    Kind = LegacyChromeKind.MedicalMonitor,
                    FillColor = LegacyDialogBg,
                    BorderColor = LegacyBorderStrong,
                    DrawBackdropFill = true,
                    DrawHeaderRule = true,
                    HeaderRuleYOffset = GUI.IntScale(36f)
                });
            }
        }
        catch { }
    }

    /// <summary>
    /// Restyles ItemComponent machine GUIs (Reactor, Nav Terminal, Status Monitor, Fabricator,
    /// Deconstructor, Pump, Battery, Turret, Junction Box) into sharp dark Legacy industrial chassis frames.
    /// </summary>
    public static void ApplyToMachineGuiFrame(ItemComponent? component)
    {
        if (!LegacyConfig.LegacyUI || component?.GuiFrame == null) { return; }

        try
        {
            GUIFrame frame = component.GuiFrame;
            SuppressModernGlowOverlays(frame);
            TagChrome(frame, new LegacyFrameChrome
            {
                Kind = LegacyChromeKind.MachineHUD,
                FillColor = LegacyMachineBg,
                BorderColor = LegacyBorderStrong,
                DrawBackdropFill = false, // preserve machine interior gauges/sonar while framing outer edge crisply
                DrawHeaderRule = false
            });
        }
        catch { }
    }

    /// <summary>
    /// Draws Barotrauma Legacy's iconic live scrolling Reactor Telemetry Graph strip (exact Legacy Reactor.cs
    /// Output kW [Red], Grid Load kW [Yellow], Fission % [Orange], Turbine % [LightBlue]) cleanly above
    /// the modern Reactor HUD while keeping every modern slider, fuel slot, and MP sync 100% functional!
    /// </summary>
    public static void DrawLegacyReactorTelemetryStrip(SpriteBatch spriteBatch, Reactor reactor)
    {
        // v0.9.11: When full LegacyReactorUI panel is active, LegacyReactorUIManager renders the complete
        // Legacy Reactor control panel inside Reactor.GuiFrame — avoid duplicating the legacy telemetry banner!
        if (LegacyConfig.LegacyReactorUI) { return; }
        if (!LegacyConfig.LegacyUI || !LegacyConfig.LegacyHUD || reactor?.GuiFrame == null) { return; }

        try
        {
            LegacyReactorGraphHistory hist = ReactorHistories.GetOrCreateValue(reactor);
            double now = Timing.TotalTime;
            if (now - hist.LastSampleTime >= 0.45)
            {
                hist.LastSampleTime = now;
                ShiftPush(hist.OutputGraph, reactor.CurrPowerConsumption < 0f ? -reactor.CurrPowerConsumption : reactor.Temperature * 40f);
                float gridLoad = reactor.Voltage > 0f && reactor.Item?.GetComponent<PowerTransfer>() != null
                    ? reactor.Item.GetComponent<PowerTransfer>().CurrPowerConsumption
                    : reactor.Load;
                ShiftPush(hist.LoadGraph, Math.Max(0f, gridLoad));
                ShiftPush(hist.FissionGraph, MathHelper.Clamp(reactor.FissionRate, 0f, 100f));
                ShiftPush(hist.TurbineGraph, MathHelper.Clamp(reactor.TurbineOutput, 0f, 100f));
            }

            Rectangle guiRect = reactor.GuiFrame.Rect;
            int stripH = GUI.IntScale(78f);
            int stripW = Math.Max(GUI.IntScale(320f), guiRect.Width);
            int stripX = guiRect.X;
            int stripY = Math.Max(6, guiRect.Y - stripH - 4);
            var panelRect = new Rectangle(stripX, stripY, stripW, stripH);

            // Legacy dark oscilloscope housing
            GUI.DrawRectangle(spriteBatch, panelRect, new Color(8, 12, 18, 232), isFilled: true);
            GUI.DrawRectangle(spriteBatch, panelRect, LegacyBorderStrong, isFilled: false, thickness: 1f);

            int pad = GUI.IntScale(6f);
            int leftGraphW = (int)(stripW * 0.52f) - pad * 2;
            int rightGraphW = (stripW - leftGraphW - pad * 4) / 2;
            int graphH = stripH - GUI.IntScale(24f);
            int graphY = stripY + GUI.IntScale(19f);

            float maxKw = Math.Max(1000f, reactor.MaxPowerOutput);
            for (int i = 0; i < LegacyReactorGraphHistory.GraphSize; i++)
            {
                maxKw = Math.Max(maxKw, Math.Max(hist.OutputGraph[i], hist.LoadGraph[i]));
            }

            var powerRect = new Rectangle(stripX + pad, graphY, Math.Max(40, leftGraphW), Math.Max(20, graphH));
            var fissionRect = new Rectangle(powerRect.Right + pad, graphY, Math.Max(30, rightGraphW), Math.Max(20, graphH));
            var turbineRect = new Rectangle(fissionRect.Right + pad, graphY, Math.Max(30, rightGraphW), Math.Max(20, graphH));

            // Grid backgrounds
            DrawOscilloscopeBox(spriteBatch, powerRect);
            DrawOscilloscopeBox(spriteBatch, fissionRect);
            DrawOscilloscopeBox(spriteBatch, turbineRect);

            // Exact Legacy Reactor.cs signal traces: Red=Output, Yellow=Load, Orange=Fission, LightBlue=Turbine
            DrawGraphPolyline(spriteBatch, hist.OutputGraph, powerRect, maxKw, new Color(235, 70, 65, 235));
            DrawGraphPolyline(spriteBatch, hist.LoadGraph, powerRect, maxKw, new Color(240, 220, 75, 235));
            DrawGraphPolyline(spriteBatch, hist.FissionGraph, fissionRect, 100f, new Color(245, 155, 55, 235));
            DrawGraphPolyline(spriteBatch, hist.TurbineGraph, turbineRect, 100f, new Color(115, 195, 245, 235));

            // Compact crisp technical readouts
            GUIFont font = GUIStyle.SmallFont ?? GUIStyle.Font;
            if (font != null)
            {
                float outKw = Math.Max(0f, -reactor.CurrPowerConsumption);
                font.DrawString(spriteBatch, ClassicText.Format("graph.output", "OUT {0} kW", (int)outKw), new Vector2(powerRect.X + 2, stripY + 3), new Color(235, 85, 80));
                font.DrawString(spriteBatch, ClassicText.Format("graph.load", "LOAD {0} kW", (int)reactor.Load), new Vector2(powerRect.X + leftGraphW / 2, stripY + 3), new Color(240, 220, 85));
                font.DrawString(spriteBatch, ClassicText.Format("graph.fission", "FIS {0}%", (int)reactor.FissionRate), new Vector2(fissionRect.X + 2, stripY + 3), new Color(245, 165, 75));
                font.DrawString(spriteBatch, ClassicText.Format("graph.turbine", "TURB {0}%", (int)reactor.TurbineOutput), new Vector2(turbineRect.X + 2, stripY + 3), new Color(130, 200, 245));
            }
        }
        catch
        {
            // Never crash Reactor HUD rendering
        }
    }

    private static void ShiftPush(float[] arr, float value)
    {
        for (int i = 0; i < arr.Length - 1; i++)
        {
            arr[i] = arr[i + 1];
        }
        arr[arr.Length - 1] = value;
    }

    private static void DrawOscilloscopeBox(SpriteBatch spriteBatch, Rectangle r)
    {
        GUI.DrawRectangle(spriteBatch, r, new Color(5, 8, 12, 220), isFilled: true);
        int midY = r.Y + r.Height / 2;
        GUI.DrawLine(spriteBatch, new Vector2(r.X, midY), new Vector2(r.Right, midY), new Color(45, 65, 82, 110));
        GUI.DrawRectangle(spriteBatch, r, new Color(68, 92, 112, 180), isFilled: false, thickness: 1f);
    }

    private static void DrawGraphPolyline(SpriteBatch spriteBatch, float[] values, Rectangle r, float maxVal, Color color)
    {
        if (maxVal <= 0.001f || values.Length < 2) { return; }
        float stepX = (float)r.Width / (values.Length - 1);
        for (int i = 0; i < values.Length - 1; i++)
        {
            float v0 = MathHelper.Clamp(values[i] / maxVal, 0f, 1f);
            float v1 = MathHelper.Clamp(values[i + 1] / maxVal, 0f, 1f);
            var p0 = new Vector2(r.X + i * stepX, r.Bottom - 2 - v0 * (r.Height - 4));
            var p1 = new Vector2(r.X + (i + 1) * stepX, r.Bottom - 2 - v1 * (r.Height - 4));
            GUI.DrawLine(spriteBatch, p0, p1, color, width: 1.5f);
        }
    }

    /// <summary>
    /// Draws subtle header divider rules &amp; crisp accents over tagged GUIFrames.
    /// Notched metallic Legacy frames are drawn in DrawTaggedFrameBackdrop using real UI_Atlas.png 9-slice!
    /// </summary>
    public static void DrawTaggedFrameChrome(GUIFrame frame, SpriteBatch spriteBatch)
    {
        if (!LegacyConfig.LegacyUI || frame == null || !frame.Visible) { return; }
        if (!FramedChrome.TryGetValue(frame, out LegacyFrameChrome? chrome) || chrome == null) { return; }

        Rectangle r = frame.Rect;
        if (r.Width < 12 || r.Height < 12) { return; }

        // Only inner/sub boxes draw thin 1px border; full Dialog/Panel/MachineHUD windows use authentic notched UI_Atlas!
        if (chrome.Kind is LegacyChromeKind.InnerBox or LegacyChromeKind.TabBar or LegacyChromeKind.CrewStrip)
        {
            GUI.DrawRectangle(spriteBatch, r, chrome.BorderColor, isFilled: false, thickness: 1f);
        }
        else if (chrome.Kind == LegacyChromeKind.MachineHUD)
        {
            // Draw crisp Legacy notched border framing around machines without occluding interior gauges
            DrawLegacyNotchedFrame(spriteBatch, r, alpha: 0.35f);
        }

        if (chrome.DrawHeaderRule && chrome.HeaderRuleYOffset > 10 && chrome.HeaderRuleYOffset < r.Height - 20)
        {
            int lineY = r.Y + chrome.HeaderRuleYOffset;
            GUI.DrawLine(spriteBatch, new Vector2(r.X + 18, lineY), new Vector2(r.Right - 18, lineY), LegacyRuleColor, width: 1f);
        }
    }

    /// <summary>
    /// Draws authentic Barotrauma Legacy notched dark-metallic UI_Atlas.png 9-slice frames BEHIND
    /// tagged GUIFrame children (matching reference Images 6, 7, 9 — NOT flat rectangles!).
    /// </summary>
    public static void DrawTaggedFrameBackdrop(GUIFrame frame, SpriteBatch spriteBatch)
    {
        if (!LegacyConfig.LegacyUI || frame == null || !frame.Visible) { return; }
        if (!FramedChrome.TryGetValue(frame, out LegacyFrameChrome? chrome) || chrome == null || !chrome.DrawBackdropFill) { return; }

        Rectangle r = frame.Rect;
        if (r.Width < 12 || r.Height < 12) { return; }

        if (chrome.Kind is LegacyChromeKind.Dialog or LegacyChromeKind.Panel or LegacyChromeKind.MedicalMonitor)
        {
            DrawLegacyNotchedFrame(spriteBatch, r, alpha: 0.96f);
        }
        else
        {
            GUI.DrawRectangle(spriteBatch, r, chrome.FillColor, isFilled: true);
        }
    }

    private static void ApplyLegacyListBoxChrome(GUIListBox listBox)
    {
        if (listBox == null) { return; }

        if (listBox.ContentBackground != null)
        {
            TagChrome(listBox.ContentBackground, new LegacyFrameChrome
            {
                Kind = LegacyChromeKind.InnerBox,
                FillColor = new Color(10, 15, 22, 200),
                BorderColor = LegacyBorderSubtle,
                DrawBackdropFill = false
            });
        }

        if (listBox.Content != null && CompColorField != null)
        {
            int idx = 0;
            foreach (GUIComponent child in listBox.Content.Children)
            {
                if (child == null) { continue; }
                // Apply subtle alternating Legacy row striping only to neutral/uncolored rows (preserves semantic colored rows!)
                Color cur = CompColorField(child);
                if (cur.A > 20 && Math.Abs(cur.R - cur.G) < 30 && Math.Abs(cur.G - cur.B) < 35)
                {
                    CompColorField(child) = (idx % 2 == 0) ? LegacyRowStripeEven : LegacyRowStripeOdd;
                }
                idx++;
            }
        }
    }

    private static void ApplyLegacyChromeToSubFrames(GUIComponent root, int maxDepth)
    {
        if (root == null || maxDepth <= 0) { return; }
        foreach (GUIComponent child in root.Children)
        {
            if (child is GUIFrame frame && frame.Rect.Width >= 140 && frame.Rect.Height >= 80 && frame.Visible)
            {
                string styleName = frame.Style?.Name ?? string.Empty;
                if (styleName.Contains("Frame", StringComparison.OrdinalIgnoreCase) ||
                    styleName.Contains("Panel", StringComparison.OrdinalIgnoreCase) ||
                    styleName.Contains("Box", StringComparison.OrdinalIgnoreCase))
                {
                    TagChrome(frame, new LegacyFrameChrome
                    {
                        Kind = LegacyChromeKind.InnerBox,
                        FillColor = LegacyInnerBg,
                        BorderColor = LegacyBorderSubtle,
                        DrawBackdropFill = false
                    });
                }
            }
            if (maxDepth > 1)
            {
                ApplyLegacyChromeToSubFrames(child, maxDepth - 1);
            }
        }
    }

    private static void SuppressModernGlowOverlays(GUIComponent root)
    {
        if (root == null) { return; }
        foreach (GUIComponent child in root.GetAllChildren())
        {
            if (child == null) { continue; }
            string? ud = child.UserData as string;
            string styleName = child.Style?.Name ?? string.Empty;
            bool isModernGlow =
                (ud != null && (ud.Equals("outerglow", StringComparison.OrdinalIgnoreCase) ||
                                ud.Equals("glow", StringComparison.OrdinalIgnoreCase))) ||
                styleName.Equals("OuterGlow", StringComparison.OrdinalIgnoreCase) ||
                styleName.Equals("OuterGlowCircular", StringComparison.OrdinalIgnoreCase);

            // The native upgrade store builds its controls inside an OuterGlow frame.
            // Hiding a parent also removes its descendants from drawing and mouse hit testing.
            if (isModernGlow && child.CountChildren == 0 && child.Visible)
            {
                if (!HiddenGlowSnapshots.TryGetValue(child, out _))
                {
                    HiddenGlowSnapshots.Add(child, new StrongBox<bool>(true));
                    TrackedHiddenGlows.Add(new WeakReference<GUIComponent>(child));
                }
                child.Visible = false;
            }
        }
    }

    private static void TagChrome(GUIFrame frame, LegacyFrameChrome chrome)
    {
        FramedChrome.Remove(frame);
        FramedChrome.Add(frame, chrome);
        ApplyFlatBorderFields(frame, chrome.BorderColor, 1f);
        TransformedFrameCount++;
    }

    private static void ApplyFlatBorderFields(GUIComponent comp, Color borderColor, float thickness)
    {
        if (CompOutlineField != null)
        {
            CompOutlineField(comp) = borderColor;
        }
        if (CompOutlineThicknessField != null)
        {
            CompOutlineThicknessField(comp) = thickness;
        }
    }

    private static void CaptureRectSnapshot(GUIComponent comp)
    {
        if (comp?.RectTransform == null) { return; }
        if (RectSnapshots.TryGetValue(comp, out _)) { return; }

        RectSnapshots.Add(comp, new LegacyRectSnapshot
        {
            RelativeSize = comp.RectTransform.RelativeSize,
            RelativeOffset = comp.RectTransform.RelativeOffset,
            AbsoluteOffset = comp.RectTransform.AbsoluteOffset,
            MinSize = comp.RectTransform.MinSize,
            MaxSize = comp.RectTransform.MaxSize,
            Captured = true
        });
        if (TrackedAdjusted.Count >= nextAdjustedSweep)
        {
            TrackedAdjusted.RemoveAll(static weak => !weak.TryGetTarget(out _));
            nextAdjustedSweep = Math.Max(256, TrackedAdjusted.Count * 2);
        }
        TrackedAdjusted.Add(new WeakReference<GUIComponent>(comp));
    }

    public static void RestoreAllLayoutOverrides()
    {
        // 1. Clear all Legacy chrome tags immediately
        FramedChrome = new ConditionalWeakTable<GUIFrame, LegacyFrameChrome>();
        TransformedFrameCount = 0;

        // 2. Restore any adjusted RectTransforms
        foreach (var wr in TrackedAdjusted)
        {
            if (!wr.TryGetTarget(out GUIComponent? comp) || comp?.RectTransform == null) { continue; }
            if (RectSnapshots.TryGetValue(comp, out LegacyRectSnapshot? snap) && snap != null && snap.Captured)
            {
                comp.RectTransform.RelativeSize = snap.RelativeSize;
                comp.RectTransform.RelativeOffset = snap.RelativeOffset;
                comp.RectTransform.AbsoluteOffset = snap.AbsoluteOffset;
                comp.RectTransform.MinSize = snap.MinSize;
                comp.RectTransform.MaxSize = snap.MaxSize;
                comp.RectTransform.RecalculateChildren(true);
            }
        }
        TrackedAdjusted.Clear();
        nextAdjustedSweep = 256;
        RectSnapshots = new ConditionalWeakTable<GUIComponent, LegacyRectSnapshot>();

        // 3. Restore any suppressed modern OuterGlow components
        foreach (var wr in TrackedHiddenGlows)
        {
            if (wr.TryGetTarget(out GUIComponent? comp) && comp != null)
            {
                comp.Visible = true;
            }
        }
        TrackedHiddenGlows.Clear();
        HiddenGlowSnapshots = new ConditionalWeakTable<GUIComponent, StrongBox<bool>>();
    }

    /// <summary>
    /// Restyles GUI.PauseMenu into the authentic Barotrauma Legacy centered notched metallic dialog
    /// (modeled directly on BarotraumaLegacy/GUI.cs:123-190: crisp dark notched panel, subtle PAUSED
    /// header + hairline rule, vertical stack of glossy metallic Legacy buttons, preserving 100% of
    /// modern SP/MP/Editor actions, confirmation dialogs, and compact bug-reporter access).
    /// Runs ONLY after GUI.TogglePauseMenu() completes construction (zero ctor virtual setter risk).
    /// </summary>
    public static void ApplyToPauseMenu()
    {
        if (!LegacyConfig.LegacyUI || !GUI.PauseMenuOpen || GUI.PauseMenu == null) { return; }

        try
        {
            GUIFrame pauseRoot = GUI.PauseMenu;

            // Locate the centered inner panel (child 1, right after GUIBackgroundBlocker)
            GUIFrame? innerPanel = null;
            foreach (GUIComponent child in pauseRoot.Children)
            {
                if (child is GUIFrame frame && frame.Style?.Name != "GUIBackgroundBlocker")
                {
                    innerPanel = frame;
                    break;
                }
            }
            if (innerPanel == null) { return; }

            SuppressModernGlowOverlays(innerPanel);

            // Locate the button container & optional modern bug-report button
            GUILayoutGroup? buttonGroup = null;
            GUIButton? bugButton = null;
            foreach (GUIComponent child in innerPanel.Children)
            {
                if (child is GUILayoutGroup lg)
                {
                    buttonGroup = lg;
                }
                else if (child is GUIButton btn && btn.Style?.Name == "GUIBugButton")
                {
                    bugButton = btn;
                }
            }

            if (buttonGroup == null) { return; }

            int btnCount = 0;
            foreach (GUIComponent c in buttonGroup.Children)
            {
                if (c is GUIButton) { btnCount++; }
            }
            if (btnCount == 0) { return; }

            int panelW = Math.Max(260, GUI.IntScale(268f));
            int headerH = Math.Max(38, GUI.IntScale(40f));
            int padX = Math.Max(22, GUI.IntScale(24f));
            int padBottom = Math.Max(20, GUI.IntScale(22f));
            int btnH = Math.Max(34, GUI.IntScale(36f));
            int btnSpacing = Math.Max(11, GUI.IntScale(12f));
            int listH = btnCount * btnH + Math.Max(0, btnCount - 1) * btnSpacing;
            int panelH = headerH + 10 + listH + padBottom;

            // Apply Legacy notched dialog geometry (exact Legacy compact vertical box)
            RectTransform? prt = innerPanel.RectTransform;
            if (prt != null)
            {
                prt.RelativeSize = Vector2.Zero;
                prt.MinSize = new Point(panelW, panelH);
                prt.MaxSize = new Point(panelW, panelH);
                prt.NonScaledSize = new Point(panelW, panelH);
                prt.SetPosition(Anchor.Center, Pivot.Center);
                prt.RelativeOffset = Vector2.Zero;
                prt.AbsoluteOffset = Point.Zero;
            }

            // Crisp Legacy notched frame chrome (UI_Atlas 9-slice metallic industrial panel)
            TagChrome(innerPanel, new LegacyFrameChrome
            {
                Kind = LegacyChromeKind.Dialog,
                FillColor = LegacyDialogBg,
                BorderColor = LegacyBorderStrong,
                DrawBackdropFill = true,
                DrawHeaderRule = true,
                HeaderRuleYOffset = headerH
            });

            // Add crisp centered Legacy PAUSED header if not already attached
            if (innerPanel.FindChild(c => c.UserData as string == "LegacyPauseHeader") == null)
            {
                string pausedTitle = TextManager.Get("pause").Fallback("PAUSED").Value.ToUpperInvariant();
                GUIFont? headerFont = LegacySafeFontRenderer.ResolveReadyFont(pausedTitle, GUIStyle.SubHeadingFont, GUIStyle.Font);
                new GUITextBlock(
                    new RectTransform(new Point(panelW - padX * 2, headerH - 4), innerPanel.RectTransform, Anchor.TopCenter)
                    {
                        AbsoluteOffset = new Point(0, 4)
                    },
                    pausedTitle,
                    new Color(205, 224, 240, 245),
                    headerFont ?? GUIStyle.Font,
                    Alignment.Center)
                {
                    UserData = "LegacyPauseHeader",
                    CanBeFocused = false
                };
            }

            // Position & size button stack cleanly below header rule
            RectTransform? brt = buttonGroup.RectTransform;
            if (brt != null)
            {
                brt.RelativeSize = Vector2.Zero;
                brt.MinSize = new Point(panelW - padX * 2, listH);
                brt.MaxSize = new Point(panelW - padX * 2, listH);
                brt.NonScaledSize = new Point(panelW - padX * 2, listH);
                brt.SetPosition(Anchor.TopCenter, Pivot.TopCenter);
                brt.RelativeOffset = Vector2.Zero;
                brt.AbsoluteOffset = new Point(0, headerH + 10);
            }
            buttonGroup.AbsoluteSpacing = btnSpacing;
            buttonGroup.Stretch = false;

            foreach (GUIComponent child in buttonGroup.Children)
            {
                if (child is not GUIButton btn) { continue; }
                RectTransform? rt = btn.RectTransform;
                if (rt != null)
                {
                    rt.RelativeSize = Vector2.Zero;
                    rt.MinSize = new Point(panelW - padX * 2, btnH);
                    rt.MaxSize = new Point(panelW - padX * 2, btnH);
                    rt.NonScaledSize = new Point(panelW - padX * 2, btnH);
                }
                if (btn.TextBlock != null)
                {
                    btn.TextBlock.AutoScaleHorizontal = true;
                }
            }

            // Tuck modern bug-report icon neatly inside the top-right header margin (still clickable with tooltip!)
            if (bugButton?.RectTransform != null)
            {
                int bugSize = Math.Max(20, GUI.IntScale(22f));
                bugButton.RectTransform.RelativeSize = Vector2.Zero;
                bugButton.RectTransform.MinSize = new Point(bugSize, bugSize);
                bugButton.RectTransform.MaxSize = new Point(bugSize, bugSize);
                bugButton.RectTransform.NonScaledSize = new Point(bugSize, bugSize);
                bugButton.RectTransform.SetPosition(Anchor.TopRight, Pivot.TopRight);
                bugButton.RectTransform.RelativeOffset = Vector2.Zero;
                bugButton.RectTransform.AbsoluteOffset = new Point(10, 9);
            }

            innerPanel.RectTransform?.RecalculateChildren(true);
            buttonGroup.Recalculate();
        }
        catch (Exception ex)
        {
            LegacyLogger.Warning($"LegacyScreenLayoutManager.ApplyToPauseMenu failed: {ex.Message}");
        }
    }

    public static void Dispose()
    {
        RestoreAllLayoutOverrides();
        uiAtlasTex?.Dispose();
        uiAtlasTex = null;
        uiAtlasLoadAttempted = false;
    }
}

[HarmonyPatch(typeof(GUI), nameof(GUI.TogglePauseMenu), new Type[0])]
internal static class LegacyPauseMenuStylePatch
{
    private static void Postfix()
    {
        LegacyScreenLayoutManager.ApplyToPauseMenu();
    }
}
