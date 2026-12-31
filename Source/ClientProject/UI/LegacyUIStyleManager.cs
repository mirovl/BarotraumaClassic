using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using Barotrauma;
using BarotraumaLegacyRestoration.Configuration;
using BarotraumaLegacyRestoration.Core;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace BarotraumaLegacyRestoration.UI;

/// <summary>
/// Comprehensive Barotrauma Legacy GUI theme manager:
/// - Recursively themes ALL GUIComponentStyles AND their ChildStyles across every screen
///   (New Game, Campaign Setup, Load Game, Settings, Mods/Workshop, Crew, Store, Missions,
///   Upgrades/Repair, Editors, Server List, Lobby, Dialogs, Context Menus, Tooltips).
/// - Swaps all frames, panels, dialogs, buttons, tabs, sloped headers, listboxes, dropdowns,
///   textboxes, tickboxes, scrollbars, scrollbar thumbs, sliders, slider knobs, progress bars,
///   cancel/plus buttons to authentic 9-slice Legacy UI_Atlas.png sprites.
/// - LIFECYCLE SAFETY INVARIANT:
///   NEVER calls virtual color/outline property setters (Color, HoverColor, SelectedColor, PressedColor,
///   DisabledColor, OutlineColor) on GUIComponent instances — neither inside ApplyStyle hooks (which run
///   during base GUIComponent..ctor BEFORE derived types like GUIListBox, GUIButton, GUITextBox, and
///   GUISelectionCarousel initialize Content/frame/textBlock/TextBlock) nor during live tree refreshes.
///   All component mutations write directly to GUIComponent and GUITextBlock backing fields (mirroring
///   vanilla GUIComponent.ApplyStyle / GUITextBlock.ApplyStyle) and recursively visit child sub-components.
/// - Deterministic generation-tracked live screen refresh (Screen.Select, MutableWorkshopMenu.Apply,
///   SettingsMenu.Create/SelectTab) instead of fragile frame-delay timers.
/// - Fully snapshotted (including ConditionalWeakTable snapshots for unstyled components) and cleanly
///   reversible on toggle-off and plugin unload.
/// </summary>
internal static class LegacyUIStyleManager
{
    private readonly record struct SpriteSliceSpec(
        Rectangle SourceRect,
        Vector4? SliceBounds,
        bool? ForceMaintainAspect = null);

    // GUI states and child styles can alias both the wrapper and its Sprite.
    // Read each original exactly once, even when the last state wins visually.
    private sealed class SpriteBinding(Sprite sprite)
    {
        private readonly Texture2D? original = sprite.Texture;
        private readonly Rectangle rect = sprite.SourceRect;
        private readonly Vector2 size = sprite.size;
        private readonly Vector2 origin = sprite.RelativeOrigin;
        private Texture2D? installed;
        private Rectangle lastRect;
        private Vector2 lastSize;
        private Vector2? lastOrigin;

        public void Bind(Texture2D atlas, Rectangle area, Vector2? cursorOrigin)
        {
            if (installed != null && !OwnsTexture) { return; }
            installed = atlas;
            lastRect = area;
            lastSize = new Vector2(area.Width, area.Height);
            lastOrigin = cursorOrigin;
            SpriteTexField!.SetValue(sprite, atlas);
            SpriteRectField!.SetValue(sprite, area);
            sprite.size = lastSize;
            if (cursorOrigin.HasValue) { sprite.RelativeOrigin = cursorOrigin.Value; }
        }

        public bool OwnsTexture => installed != null && ReferenceEquals(SpriteTexField!.GetValue(sprite), installed);

        public void Restore()
        {
            if (!OwnsTexture) { return; }
            SpriteTexField!.SetValue(sprite, original);
            if (sprite.SourceRect == lastRect) { SpriteRectField!.SetValue(sprite, rect); }
            if (sprite.size == lastSize) { sprite.size = size; }
            if (lastOrigin.HasValue && sprite.RelativeOrigin == lastOrigin.Value) { sprite.RelativeOrigin = origin; }
        }
    }

    private sealed class SliceBinding(UISprite ui)
    {
        private readonly Sprite sprite = ui.Sprite;
        private readonly Rectangle[]? slices = ui.Slices;
        private readonly Point nonSliceSize = ui.NonSliceSize;
        private readonly bool aspect = ui.MaintainAspectRatio;
        private Rectangle[]? lastSlices;
        private Point lastSize;
        private bool lastAspect;

        public void Capture()
        {
            lastSlices = ui.Slices;
            lastSize = ui.NonSliceSize;
            lastAspect = ui.MaintainAspectRatio;
        }

        public void Restore()
        {
            if (!ReferenceEquals(ui.Sprite, sprite) || !SavedSprites.TryGetValue(sprite, out var owner) || !owner.OwnsTexture) { return; }
            if (ReferenceEquals(ui.Slices, lastSlices))
            {
                ui.Slices = slices;
                if (ui.NonSliceSize == lastSize) { ui.NonSliceSize = nonSliceSize; }
            }
            if (ui.MaintainAspectRatio == lastAspect) { UISpriteMaintainAspectField?.SetValue(ui, aspect); }
        }
    }

    private static void Bind(Sprite sprite, Texture2D texture, Rectangle rect, Vector2? cursorOrigin = null)
    {
        if (!SavedSprites.TryGetValue(sprite, out var link))
        {
            SavedSprites.Add(sprite, link = new SpriteBinding(sprite));
        }
        link.Bind(texture, rect, cursorOrigin);
    }

    private sealed class UnstyledColorSnapshot
    {
        public Color Color;
        public Color HoverColor;
        public Color SelectedColor;
        public Color PressedColor;
        public Color DisabledColor;
        public Color OutlineColor;
        public bool HasTextColors;
        public Color TextColor;
        public Color? HoverTextColor;
        public Color? PressedTextColor;
        public Color SelectedTextColor;
        public Color? HoverSelectedTextColor;
        public Color DisabledTextColor;
    }

    private static Texture2D? uiAtlasTexture;
    private static Texture2D? legacyCursorsTexture;
    private static bool applied;
    private static bool texturesAttempted;
    private static int styleGeneration;

    // GUIComponentStyle fields
    private static readonly FieldInfo? ColorField = AccessTools.Field(typeof(GUIComponentStyle), nameof(GUIComponentStyle.Color));
    private static readonly FieldInfo? HoverColorField = AccessTools.Field(typeof(GUIComponentStyle), nameof(GUIComponentStyle.HoverColor));
    private static readonly FieldInfo? PressedColorField = AccessTools.Field(typeof(GUIComponentStyle), nameof(GUIComponentStyle.PressedColor));
    private static readonly FieldInfo? SelectedColorField = AccessTools.Field(typeof(GUIComponentStyle), nameof(GUIComponentStyle.SelectedColor));
    private static readonly FieldInfo? DisabledColorField = AccessTools.Field(typeof(GUIComponentStyle), nameof(GUIComponentStyle.DisabledColor));
    private static readonly FieldInfo? TextColorField = AccessTools.Field(typeof(GUIComponentStyle), nameof(GUIComponentStyle.TextColor));
    private static readonly FieldInfo? HoverTextColorField = AccessTools.Field(typeof(GUIComponentStyle), nameof(GUIComponentStyle.HoverTextColor));
    private static readonly FieldInfo? PressedTextColorField = AccessTools.Field(typeof(GUIComponentStyle), nameof(GUIComponentStyle.PressedTextColor));
    private static readonly FieldInfo? SelectedTextColorField = AccessTools.Field(typeof(GUIComponentStyle), nameof(GUIComponentStyle.SelectedTextColor));
    private static readonly FieldInfo? HoverSelectedTextColorField = AccessTools.Field(typeof(GUIComponentStyle), nameof(GUIComponentStyle.HoverSelectedTextColor));
    private static readonly FieldInfo? DisabledTextColorField = AccessTools.Field(typeof(GUIComponentStyle), nameof(GUIComponentStyle.DisabledTextColor));
    private static readonly FieldInfo? OutlineColorField = AccessTools.Field(typeof(GUIComponentStyle), nameof(GUIComponentStyle.OutlineColor));

    // Direct non-virtual backing field accessors on GUIComponent (guaranteed safe during base..ctor!)
    private static readonly AccessTools.FieldRef<GUIComponent, Color> CompColorRef =
        AccessTools.FieldRefAccess<GUIComponent, Color>("color");
    private static readonly AccessTools.FieldRef<GUIComponent, Color> CompCurrentColorRef =
        AccessTools.FieldRefAccess<GUIComponent, Color>("_currentColor");
    private static readonly AccessTools.FieldRef<GUIComponent, Color> CompHoverColorRef =
        AccessTools.FieldRefAccess<GUIComponent, Color>("hoverColor");
    private static readonly AccessTools.FieldRef<GUIComponent, Color> CompSelectedColorRef =
        AccessTools.FieldRefAccess<GUIComponent, Color>("selectedColor");
    private static readonly AccessTools.FieldRef<GUIComponent, Color> CompPressedColorRef =
        AccessTools.FieldRefAccess<GUIComponent, Color>("pressedColor");
    private static readonly AccessTools.FieldRef<GUIComponent, Color> CompDisabledColorRef =
        AccessTools.FieldRefAccess<GUIComponent, Color>("disabledColor");
    private static readonly AccessTools.FieldRef<GUIComponent, Color> CompOutlineColorRef =
        AccessTools.FieldRefAccess<GUIComponent, Color>("<OutlineColor>k__BackingField");

    // Direct non-virtual backing field accessors on GUITextBlock
    private static readonly AccessTools.FieldRef<GUITextBlock, Color> TbTextColorRef =
        AccessTools.FieldRefAccess<GUITextBlock, Color>("textColor");
    private static readonly AccessTools.FieldRef<GUITextBlock, Color?> TbHoverTextColorRef =
        AccessTools.FieldRefAccess<GUITextBlock, Color?>("hoverTextColor");
    private static readonly AccessTools.FieldRef<GUITextBlock, Color?> TbPressedTextColorRef =
        AccessTools.FieldRefAccess<GUITextBlock, Color?>("pressedTextColor");
    private static readonly AccessTools.FieldRef<GUITextBlock, Color> TbSelectedTextColorRef =
        AccessTools.FieldRefAccess<GUITextBlock, Color>("selectedTextColor");
    private static readonly AccessTools.FieldRef<GUITextBlock, Color?> TbHoverSelectedTextColorRef =
        AccessTools.FieldRefAccess<GUITextBlock, Color?>("hoverSelectedTextColor");
    private static readonly AccessTools.FieldRef<GUITextBlock, Color> TbDisabledTextColorRef =
        AccessTools.FieldRefAccess<GUITextBlock, Color>("disabledTextColor");

    // Sprite / UISprite / internal SettingsMenu reflection accessors
    private static readonly FieldInfo? SpriteTexField = AccessTools.Field(typeof(Sprite), "<texture>k__BackingField");
    private static readonly FieldInfo? SpriteRectField = AccessTools.Field(typeof(Sprite), "sourceRect");
    private static readonly FieldInfo? UISpriteMaintainAspectField = AccessTools.Field(typeof(UISprite), "<MaintainAspectRatio>k__BackingField");
    private static readonly Type? SettingsMenuType = AccessTools.TypeByName("Barotrauma.SettingsMenu");
    private static readonly PropertyInfo? SettingsInstanceProp = SettingsMenuType != null ? AccessTools.Property(SettingsMenuType, "Instance") : null;
    private static readonly FieldInfo? SettingsMainFrameField = SettingsMenuType != null ? AccessTools.Field(SettingsMenuType, "mainFrame") : null;

    private static readonly Dictionary<Sprite, SpriteBinding> SavedSprites = new(ReferenceEqualityComparer.Instance);
    private static readonly Dictionary<UISprite, SliceBinding> SavedSlices = new(ReferenceEqualityComparer.Instance);
    private static readonly HashSet<GUIComponentStyle> SavedStyles = new(ReferenceEqualityComparer.Instance);
    private static readonly FieldInfo?[] ColorFields = { ColorField, HoverColorField, PressedColorField,
        SelectedColorField, DisabledColorField, TextColorField, HoverTextColorField, PressedTextColorField,
        SelectedTextColorField, HoverSelectedTextColorField, DisabledTextColorField, OutlineColorField };
    private static readonly List<(GUIComponentStyle Style, FieldInfo Field, Color Before, Color After)> ColorChanges = new();
    private static bool retiring;
    private static ConditionalWeakTable<Screen, StrongBox<int>> ScreenGenerations = new();
    private static readonly ConditionalWeakTable<GUIComponent, UnstyledColorSnapshot> LastColors = new();
    private static ConditionalWeakTable<GUIComponent, UnstyledColorSnapshot> SavedUnstyledColors = new();

    private static readonly Color LegacyTextNormal = new(176, 198, 218, 255);
    private static readonly Color LegacyTextHover = new(235, 246, 255, 255);
    private static readonly Color LegacyTextPressed = new(215, 234, 248, 255);
    private static readonly Color LegacyTextSelected = new(242, 250, 255, 255);
    private static readonly Color LegacyTextDisabled = new(110, 126, 142, 180);

    private static readonly Dictionary<string, Color> LegacyPalette = new(StringComparer.OrdinalIgnoreCase)
    {
        ["TextColorNormal"] = new Color(172, 192, 210, 255),
        ["TextColorBright"] = new Color(230, 242, 252, 255),
        ["TextColorDark"] = new Color(10, 15, 22, 240),
        ["TextColorDim"] = new Color(116, 134, 152, 195),
        ["ColorInventoryBackground"] = new Color(18, 25, 34, 235),
        ["ColorInventoryEmptyOverlay"] = new Color(76, 94, 112, 200),
        ["EquipmentSlotIconColor"] = new Color(74, 96, 118, 255),
        ["ColorReputationNeutral"] = new Color(172, 192, 210, 255),
        ["InteractionLabelColor"] = new Color(188, 212, 232, 255),
        ["InteractionLabelHoverColor"] = new Color(238, 248, 255, 255),
        ["Green"] = new Color(112, 196, 138, 255),
        ["Blue"] = new Color(110, 188, 228, 255),
        ["Orange"] = new Color(216, 148, 62, 255),
        ["Red"] = new Color(218, 78, 78, 255),
        ["HealthBarColorHigh"] = new Color(82, 142, 108, 255),
        ["ColorInventoryFull"] = new Color(102, 198, 138, 255),
        ["ColorInventoryHalf"] = new Color(216, 148, 62, 255),
        ["ColorInventoryEmpty"] = new Color(218, 78, 78, 255),
    };

    // Exact Legacy UI_Atlas.png specs from BarotraumaLegacy/Content/UI/style.xml + inspected UI_Atlas.png widgets
    private static readonly SpriteSliceSpec FrameSpec = new(new Rectangle(32, 541, 420, 220), new Vector4(87, 576, 430, 687), false);
    private static readonly SpriteSliceSpec FrameHeaderSpec = new(new Rectangle(32, 780, 420, 220), new Vector4(87, 853, 430, 929), false);
    private static readonly SpriteSliceSpec FrameTopSpec = new(new Rectangle(32, 705, 420, 55), new Vector4(87, 706, 430, 739), false);
    private static readonly SpriteSliceSpec FrameLeftSpec = new(new Rectangle(87, 541, 365, 220), new Vector4(88, 576, 430, 687), false);
    private static readonly SpriteSliceSpec FrameRightSpec = new(new Rectangle(32, 541, 395, 220), new Vector4(87, 576, 430, 687), false);
    private static readonly SpriteSliceSpec InnerFrameSpec = new(new Rectangle(466, 660, 275, 166), new Vector4(472, 666, 737, 820), false);
    private static readonly SpriteSliceSpec ToolTipSpec = new(new Rectangle(746, 704, 120, 120), new Vector4(754, 711, 865, 816), false);

    private static readonly SpriteSliceSpec ButtonNoneSpec = new(new Rectangle(683, 74, 129, 41), new Vector4(687, 78, 808, 109), false);
    private static readonly SpriteSliceSpec ButtonHoverSpec = new(new Rectangle(888, 91, 129, 41), new Vector4(893, 98, 1013, 125), false);
    private static readonly SpriteSliceSpec ButtonSelectedSpec = new(new Rectangle(553, 74, 129, 41), new Vector4(557, 78, 676, 109), false);

    private static readonly SpriteSliceSpec InputNoneSpec = new(new Rectangle(470, 599, 274, 52), new Vector4(480, 610, 731, 640), false);
    private static readonly SpriteSliceSpec InputHoverSpec = new(new Rectangle(470, 544, 274, 52), new Vector4(480, 552, 731, 584), false);
    private static readonly SpriteSliceSpec InputSelectedSpec = new(new Rectangle(470, 490, 274, 52), new Vector4(480, 497, 731, 529), false);

    private static readonly SpriteSliceSpec ListElemHoverSpec = new(new Rectangle(493, 544, 227, 52), new Vector4(494, 552, 718, 584), false);
    private static readonly SpriteSliceSpec ListElemSelectedSpec = new(new Rectangle(493, 490, 227, 52), new Vector4(494, 497, 718, 529), false);

    private static readonly SpriteSliceSpec TickNoneSpec = new(new Rectangle(991, 846, 23, 23), new Vector4(997, 852, 1006, 862), null);
    private static readonly SpriteSliceSpec TickHoverSpec = new(new Rectangle(991, 813, 23, 23), new Vector4(997, 818, 1006, 828), null);
    private static readonly SpriteSliceSpec TickSelectedSpec = new(new Rectangle(489, 943, 23, 23), new Vector4(494, 947, 506, 960), null);

    private static readonly SpriteSliceSpec ScrollHorizSpec = new(new Rectangle(0, 11, 307, 11), new Vector4(7, 13, 299, 20), false);
    private static readonly SpriteSliceSpec ScrollVertSpec = new(new Rectangle(986, 874, 11, 148), new Vector4(988, 881, 995, 1014), false);
    private static readonly SpriteSliceSpec SliderTrackSpec = new(new Rectangle(555, 61, 338, 13), new Vector4(558, 64, 889, 69), false);
    private static readonly SpriteSliceSpec SliderKnobNoneSpec = new(new Rectangle(805, 318, 26, 15), new Vector4(813, 318, 822, 332), false);
    private static readonly SpriteSliceSpec SliderKnobHoverSpec = new(new Rectangle(795, 518, 26, 15), new Vector4(803, 518, 812, 532), false);
    private static readonly SpriteSliceSpec ScrollThumbVertSpec = new(new Rectangle(949, 785, 10, 48), new Vector4(951, 791, 957, 826), false);

    private static readonly SpriteSliceSpec ProgressFrameSpec = new(new Rectangle(28, 430, 875, 49), null, false);
    private static readonly SpriteSliceSpec ProgressBarSpec = new(new Rectangle(0, 276, 859, 37), null, false);

    private static readonly SpriteSliceSpec CancelIconSpec = new(new Rectangle(965, 761, 27, 27), null, true);
    private static readonly SpriteSliceSpec PlusIconSpec = new(new Rectangle(798, 814, 19, 19), null, true);
    private static readonly SpriteSliceSpec TransparentPixelSpec = new(new Rectangle(0, 0, 1, 1), null, false);

    private static readonly Dictionary<string, SpriteSliceSpec> DirectStyleSpecs =
        new(StringComparer.OrdinalIgnoreCase)
        {
            // Main & secondary frames / dialogs
            ["GUIFrame"] = FrameSpec,
            ["GUIFrameLarge"] = FrameSpec,
            ["ItemUI"] = FrameSpec,
            ["GUIMessageBox"] = FrameSpec,
            ["DialogBox"] = FrameSpec,
            ["UpgradeUIFrame"] = FrameSpec,
            ["CircuitBoxFrame"] = FrameSpec,
            ["MainMenuGUIFrame"] = FrameSpec,
            ["GUIFrameHeader"] = FrameHeaderSpec,
            ["GUIFrameTop"] = FrameTopSpec,
            ["GUIFrameBottom"] = FrameTopSpec,
            ["CircuitBoxTop"] = FrameTopSpec,
            ["GUIFrameLeft"] = FrameLeftSpec,
            ["GUIFrameRight"] = FrameRightSpec,

            // Inner panels, headers, boxes, portraits
            ["InnerFrame"] = InnerFrameSpec,
            ["InnerFrameDark"] = InnerFrameSpec,
            ["InnerFrameRed"] = InnerFrameSpec,
            ["DigitalFrameDark"] = InnerFrameSpec,
            ["DigitalFrameLight"] = InnerFrameSpec,
            ["GUIFrameListBox"] = InnerFrameSpec,
            ["SerializableEntityEditor"] = InnerFrameSpec,
            ["TextFrame"] = InnerFrameSpec,
            ["OutlineFrame"] = InnerFrameSpec,
            ["InfoAreaPortraitBG"] = InnerFrameSpec,
            ["WalletPortraitBG"] = InnerFrameSpec,
            ["CrewListBackground"] = InnerFrameSpec,
            ["CommandBackground"] = InnerFrameSpec,
            ["SubtreeHeader"] = InnerFrameSpec,
            ["GUISlopedHeader"] = InnerFrameSpec,
            ["GUISlopedHeaderRight"] = InnerFrameSpec,

            // Tooltips & context menus
            ["GUIToolTip"] = ToolTipSpec,
            ["ContextMenu"] = ToolTipSpec,

            // Buttons & tabs (replaces modern rounded, sloped, bright-green & beige buttons)
            ["GUIButton"] = ButtonNoneSpec,
            ["GUIButtonSmall"] = ButtonNoneSpec,
            ["GUIButtonSmallFreeScale"] = ButtonNoneSpec,
            ["GUIButtonLarge"] = ButtonNoneSpec,
            ["GUIButtonFreeScale"] = ButtonNoneSpec,
            ["GUIButtonRound"] = ButtonNoneSpec,
            ["MainMenuGUIButton"] = ButtonNoneSpec,
            ["MainMenuNotificationButton"] = ButtonNoneSpec,
            ["MainMenuNotificationButtonLarge"] = ButtonNoneSpec,
            ["GUICharacterInfoButton"] = ButtonNoneSpec,
            ["GUIButtonToggle"] = ButtonNoneSpec,
            ["GUIButtonToggleLeft"] = ButtonNoneSpec,
            ["GUIButtonToggleRight"] = ButtonNoneSpec,
            ["GUITabButton"] = ButtonNoneSpec,
            ["TabMenuButton"] = ButtonNoneSpec,
            ["GUISlopedTabButtonLeft"] = ButtonNoneSpec,
            ["GUISlopedTabButtonMid"] = ButtonNoneSpec,
            ["GUISlopedTabButtonRight"] = ButtonNoneSpec,
            ["DeviceButton"] = ButtonNoneSpec,
            ["DeviceButtonFixedSize"] = ButtonNoneSpec,
            ["JobVariantButton"] = ButtonNoneSpec,
            ["ContextMenuOption"] = ButtonNoneSpec,
            ["ServerListContextMenuButton"] = ButtonNoneSpec,
            ["EndRoundButton"] = ButtonNoneSpec,
            ["EndRoundButton.Pulse"] = ButtonNoneSpec,
            ["TraitorVoteButton"] = ButtonNoneSpec,
            ["CPRButton"] = ButtonNoneSpec,

            // Utility icon buttons available natively in UI_Atlas.png
            ["GUICancelButton"] = CancelIconSpec,
            ["GUIPlusButton"] = PlusIconSpec,

            // Text inputs, dropdowns, checkboxes, list items
            ["GUITextBox"] = InputNoneSpec,
            ["GUITextBoxNoIcon"] = InputNoneSpec,
            ["GUIServerListTextBox"] = InputNoneSpec,
            ["GUIDropDown"] = InputNoneSpec,
            ["GUITickBox"] = TickNoneSpec,
            ["ViewedTickBox"] = TickNoneSpec,
            ["ListBoxElement"] = ListElemHoverSpec,
            ["ListBoxElementSquare"] = ListElemHoverSpec,
        };

    public static bool IsApplied => applied;
    public static int StyleGeneration => styleGeneration;

    public static void Init()
    {
        retiring = false;
        applied = false;
        texturesAttempted = false;
        styleGeneration = 0;
        ScreenGenerations = new ConditionalWeakTable<Screen, StrongBox<int>>();
        SavedUnstyledColors = new ConditionalWeakTable<GUIComponent, UnstyledColorSnapshot>();
    }

    public static void OnContentLoaded()
    {
        if (LegacyConfig.LegacyUI)
        {
            Apply();
        }
    }

    public static void OnSettingChanged(bool enabled)
    {
        if (enabled) { Apply(); }
        else { Restore(); }
    }

    public static void EnsureAppliedAndRefreshLiveScreens()
    {
        if (!LegacyConfig.LegacyUI) { return; }
        if (!applied)
        {
            Apply();
        }
        else
        {
            ApplyAllCursorStates();
            try { GUIStyle.RecalculateFonts(); } catch (Exception ex) { LegacyLogger.WarnOnce("GUI font recalculation", ex); }
            styleGeneration++;
            ReapplyToLiveScreens();
        }
    }

    public static bool TryGetLegacyPaletteColor(string identifier, out Color color)
    {
        if (!retiring && LegacyConfig.LegacyUI && LegacyPalette.TryGetValue(identifier, out color))
        {
            return true;
        }
        color = default;
        return false;
    }

    private static void EnsureTexturesLoaded()
    {
        if (texturesAttempted) { return; }
        GraphicsDevice? gd = GameMain.Instance?.GraphicsDevice;
        if (gd == null) { return; }

        texturesAttempted = true;
        uiAtlasTexture = LoadTex(gd, Path.Combine(LegacyPaths.LegacyUI, "UI_Atlas.png"));
        legacyCursorsTexture = LoadTex(gd, Path.Combine(LegacyPaths.LegacyUI, "LegacyCursors.png"))
            ?? LoadTex(gd, Path.Combine(LegacyPaths.LegacyUI, "cursor.png"));
    }

    private static Texture2D? LoadTex(GraphicsDevice gd, string path)
    {
        if (!File.Exists(path)) { return null; }
        try
        {
            using var fs = File.OpenRead(path);
            return Texture2D.FromStream(gd, fs);
        }
        catch (Exception ex)
        {
            LegacyLogger.Warning($"Failed to load Legacy UI texture '{path}': {ex.Message}");
            return null;
        }
    }

    public static void Apply()
    {
        if (retiring || applied) { return; }
        EnsureTexturesLoaded();
        int styledCount = 0;
        try
        {
            foreach (GUIComponentStyle style in GUIStyle.ComponentStyles)
            {
                if (style == null || string.IsNullOrEmpty(style.Name)) { continue; }
                styledCount += ApplyStyleRecursive(style, parentName: null, parentIsDarkControl: false);
            }
            ApplyAllCursorStates();
        }
        catch
        {
            Restore();
            throw;
        }

        applied = true;
        styleGeneration++;
        try { GUIStyle.RecalculateFonts(); } catch (Exception ex) { LegacyLogger.WarnOnce("GUI font recalculation", ex); }
        ReapplyToLiveScreens();
        LegacyLogger.Info($"LegacyUIStyleManager applied cohesive Legacy UI (9-slice UI_Atlas + child styles + dark-text contrast fix + 7 cursors + live refresh) to {styledCount} style nodes.");
    }

    private static int ApplyStyleRecursive(GUIComponentStyle style, string? parentName, bool parentIsDarkControl)
    {
        int count = 0;
        string name = style.Name ?? string.Empty;
        bool hasAtlasSwap = TryResolveAtlasSpec(name, parentName, out SpriteSliceSpec baseSpec, out string mode);
        bool isDarkControl = parentIsDarkControl || (hasAtlasSwap && (mode == "button" || mode == "frame" || mode == "input" || mode == "sliderknob"));

        if (!SavedStyles.Add(style)) { return 0; }
        if (hasAtlasSwap && uiAtlasTexture != null && SpriteTexField != null && SpriteRectField != null && style.Sprites != null)
        {
            foreach (var kvp in style.Sprites)
            {
                SpriteSliceSpec? stateSpec = ResolveStateSpec(mode, baseSpec, kvp.Key);
                if (!stateSpec.HasValue) { continue; }

                int spriteIdx = 0;
                foreach (UISprite uiSprite in kvp.Value)
                {
                    if (uiSprite?.Sprite == null) { continue; }
                    Sprite sp = uiSprite.Sprite;
                    if (!SavedSlices.TryGetValue(uiSprite, out var slice))
                    {
                        SavedSlices.Add(uiSprite, slice = new SliceBinding(uiSprite));
                    }

                    SpriteSliceSpec useSpec = (mode == "sliderknob" && spriteIdx > 0)
                        ? TransparentPixelSpec
                        : stateSpec.Value;

                    Bind(sp, uiAtlasTexture, useSpec.SourceRect);
                    try
                    {
                        if (useSpec.ForceMaintainAspect.HasValue && UISpriteMaintainAspectField != null)
                        {
                            UISpriteMaintainAspectField.SetValue(uiSprite, useSpec.ForceMaintainAspect.Value);
                        }

                        if (useSpec.SliceBounds.HasValue)
                        {
                            ApplyNineSlice(uiSprite, useSpec.SourceRect, useSpec.SliceBounds.Value);
                        }
                        else
                        {
                            uiSprite.Slices = null;
                            uiSprite.NonSliceSize = Point.Zero;
                        }
                    }
                    finally { slice.Capture(); }
                    spriteIdx++;
                }
            }
        }

        Span<Color> before = stackalloc Color[ColorFields.Length];
        for (int i = 0; i < before.Length; ++i)
        {
            if (ColorFields[i]?.GetValue(style) is Color color) { before[i] = color; }
        }
        try { ApplyColors(style, hasAtlasSwap, mode, name, isDarkControl); }
        finally
        {
            for (int i = 0; i < before.Length; ++i)
            {
                if (ColorFields[i] is { } field && field.GetValue(style) is Color color && color != before[i])
                {
                    ColorChanges.Add((style, field, before[i], color));
                }
            }
        }

        count++;
        if (style.ChildStyles != null)
        {
            foreach (var kvp in style.ChildStyles)
            {
                if (kvp.Value != null) { count += ApplyStyleRecursive(kvp.Value, name, isDarkControl); }
            }
        }
        return count;
    }

    private static void ApplyColors(GUIComponentStyle style, bool hasAtlasSwap, string mode, string name, bool isDarkControl)
    {
        if (hasAtlasSwap)
        {
            if (mode == "listboxelement")
            {
                ColorField?.SetValue(style, new Color((byte)18, (byte)28, (byte)38, style.Color.A > 0 ? Math.Min((byte)95, style.Color.A) : (byte)0));
                HoverColorField?.SetValue(style, new Color(210, 232, 248, 230));
                SelectedColorField?.SetValue(style, new Color(220, 240, 255, 245));
                PressedColorField?.SetValue(style, new Color(165, 200, 228, 220));
            }
            else if (name.Equals("MainMenuGUIButton", StringComparison.OrdinalIgnoreCase))
            {
                ColorField?.SetValue(style, new Color(215, 226, 236, 225));
                HoverColorField?.SetValue(style, new Color(235, 246, 255, 255));
                SelectedColorField?.SetValue(style, new Color(225, 240, 252, 255));
                PressedColorField?.SetValue(style, new Color(185, 205, 222, 245));
            }
            else if (name.StartsWith("GUISlopedHeader", StringComparison.OrdinalIgnoreCase))
            {
                ColorField?.SetValue(style, new Color(185, 204, 222, 242));
                HoverColorField?.SetValue(style, new Color(215, 232, 248, 248));
                SelectedColorField?.SetValue(style, new Color(205, 224, 240, 248));
                PressedColorField?.SetValue(style, new Color(165, 184, 202, 242));
            }
            else if (name.StartsWith("GUISlopedTabButton", StringComparison.OrdinalIgnoreCase))
            {
                ColorField?.SetValue(style, new Color(195, 210, 224, 240));
                HoverColorField?.SetValue(style, new Color(230, 242, 255, 250));
                SelectedColorField?.SetValue(style, new Color(235, 246, 255, 255));
                PressedColorField?.SetValue(style, new Color(175, 195, 212, 245));
            }
            else if (name.Equals("InnerFrameRed", StringComparison.OrdinalIgnoreCase))
            {
                ColorField?.SetValue(style, new Color(195, 120, 120, 235));
            }
            else if (mode == "frame" || mode == "button" || mode == "input" || mode == "tickbox" ||
                     mode == "scroll" || mode == "slider" || mode == "sliderknob" || mode == "progress" || mode == "icon")
            {
                NeutralizeMintOrWarmField(ColorField, style, style.Color, preferPureWhite: true);
                NeutralizeMintOrWarmField(HoverColorField, style, style.HoverColor, preferPureWhite: true);
                NeutralizeMintOrWarmField(SelectedColorField, style, style.SelectedColor, preferPureWhite: true);
                NeutralizeMintOrWarmField(PressedColorField, style, style.PressedColor, preferPureWhite: false);
            }
        }
        else
        {
            NeutralizeMintOrWarmField(ColorField, style, style.Color, preferPureWhite: false);
            NeutralizeMintOrWarmField(HoverColorField, style, style.HoverColor, preferPureWhite: false);
            NeutralizeMintOrWarmField(PressedColorField, style, style.PressedColor, preferPureWhite: false);
            NeutralizeMintOrWarmField(SelectedColorField, style, style.SelectedColor, preferPureWhite: false);
        }

        GradeTextField(TextColorField, style, style.TextColor, LegacyTextNormal, upgradeDarkText: isDarkControl);
        GradeTextField(HoverTextColorField, style, style.HoverTextColor, LegacyTextHover, upgradeDarkText: isDarkControl);
        GradeTextField(PressedTextColorField, style, style.PressedTextColor, LegacyTextPressed, upgradeDarkText: isDarkControl);
        GradeTextField(SelectedTextColorField, style, style.SelectedTextColor, LegacyTextSelected, upgradeDarkText: isDarkControl);
        GradeTextField(HoverSelectedTextColorField, style, style.HoverSelectedTextColor, LegacyTextSelected, upgradeDarkText: isDarkControl);
        if (isDarkControl && style.DisabledTextColor.A > 0 && IsDarkTealOrCharcoalText(style.DisabledTextColor))
        {
            DisabledTextColorField?.SetValue(style, LegacyTextDisabled);
        }

        if (style.OutlineColor.A > 0 && (IsWarmParchment(style.OutlineColor) || IsModernMintOrTeal(style.OutlineColor)))
        {
            OutlineColorField?.SetValue(style, new Color((byte)112, (byte)138, (byte)162, style.OutlineColor.A));
        }

    }

    private static bool TryResolveAtlasSpec(string name, string? parentName, out SpriteSliceSpec spec, out string mode)
    {
        if (parentName != null)
        {
            if (parentName.Equals("GUIScrollBar", StringComparison.OrdinalIgnoreCase))
            {
                if (name.Equals("GUIFrameHorizontal", StringComparison.OrdinalIgnoreCase))
                {
                    spec = ScrollHorizSpec; mode = "scroll"; return true;
                }
                if (name.Equals("GUIFrameVertical", StringComparison.OrdinalIgnoreCase))
                {
                    spec = ScrollVertSpec; mode = "scroll"; return true;
                }
                if (name.Equals("GUIButtonHorizontal", StringComparison.OrdinalIgnoreCase))
                {
                    spec = SliderKnobNoneSpec; mode = "sliderknob"; return true;
                }
                if (name.Equals("GUIButtonVertical", StringComparison.OrdinalIgnoreCase))
                {
                    spec = ScrollThumbVertSpec; mode = "scroll"; return true;
                }
            }

            if (parentName.Equals("GUISlider", StringComparison.OrdinalIgnoreCase))
            {
                if (name.Equals("GUIFrameHorizontal", StringComparison.OrdinalIgnoreCase))
                {
                    spec = SliderTrackSpec; mode = "slider"; return true;
                }
                if (name.Equals("GUIButtonHorizontal", StringComparison.OrdinalIgnoreCase))
                {
                    spec = SliderKnobNoneSpec; mode = "sliderknob"; return true;
                }
            }

            if (parentName.Equals("GUIProgressBar", StringComparison.OrdinalIgnoreCase))
            {
                if (name.Equals("GUIFrame", StringComparison.OrdinalIgnoreCase))
                {
                    spec = ProgressFrameSpec; mode = "progress"; return true;
                }
                if (name.Equals("Slider", StringComparison.OrdinalIgnoreCase))
                {
                    spec = ProgressBarSpec; mode = "progress"; return true;
                }
            }

            if (parentName.Equals("GUIListBox", StringComparison.OrdinalIgnoreCase) &&
                name.Equals("GUIFrame", StringComparison.OrdinalIgnoreCase))
            {
                spec = InnerFrameSpec; mode = "frame"; return true;
            }

            if (parentName.Equals("GUIDropDown", StringComparison.OrdinalIgnoreCase) &&
                name.Equals("GUIListBox", StringComparison.OrdinalIgnoreCase))
            {
                spec = InnerFrameSpec; mode = "frame"; return true;
            }

            if (parentName.StartsWith("GUIMessageBox", StringComparison.OrdinalIgnoreCase) &&
                name.Equals("GUIFrame", StringComparison.OrdinalIgnoreCase))
            {
                spec = FrameSpec; mode = "frame"; return true;
            }

            if (parentName.Equals("GUINumberInput", StringComparison.OrdinalIgnoreCase) &&
                name.Equals("GUITextBox", StringComparison.OrdinalIgnoreCase))
            {
                spec = InputNoneSpec; mode = "input"; return true;
            }
        }

        if (DirectStyleSpecs.TryGetValue(name, out spec))
        {
            if (name.Equals("GUITickBox", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("ViewedTickBox", StringComparison.OrdinalIgnoreCase))
            {
                mode = "tickbox";
            }
            else if (name.Equals("GUICancelButton", StringComparison.OrdinalIgnoreCase) ||
                     name.Equals("GUIPlusButton", StringComparison.OrdinalIgnoreCase))
            {
                mode = "icon";
            }
            else if (name.StartsWith("ListBoxElement", StringComparison.OrdinalIgnoreCase))
            {
                mode = "listboxelement";
            }
            else if (name.Contains("Button", StringComparison.OrdinalIgnoreCase) ||
                     name.Equals("ContextMenuOption", StringComparison.OrdinalIgnoreCase))
            {
                mode = "button";
            }
            else if (name.Contains("TextBox", StringComparison.OrdinalIgnoreCase) ||
                     name.Equals("GUIDropDown", StringComparison.OrdinalIgnoreCase))
            {
                mode = "input";
            }
            else
            {
                mode = "frame";
            }
            return true;
        }

        spec = default;
        mode = string.Empty;
        return false;
    }

    private static SpriteSliceSpec? ResolveStateSpec(string mode, SpriteSliceSpec baseSpec, GUIComponent.ComponentState state)
    {
        return mode switch
        {
            "button" => state switch
            {
                GUIComponent.ComponentState.Hover or GUIComponent.ComponentState.HoverSelected => ButtonHoverSpec,
                GUIComponent.ComponentState.Selected or GUIComponent.ComponentState.Pressed => ButtonSelectedSpec,
                _ => ButtonNoneSpec
            },
            "sliderknob" => state switch
            {
                GUIComponent.ComponentState.Hover or GUIComponent.ComponentState.Selected or GUIComponent.ComponentState.HoverSelected or GUIComponent.ComponentState.Pressed => SliderKnobHoverSpec,
                _ => SliderKnobNoneSpec
            },
            "input" => state switch
            {
                GUIComponent.ComponentState.Hover or GUIComponent.ComponentState.HoverSelected => InputHoverSpec,
                GUIComponent.ComponentState.Selected or GUIComponent.ComponentState.Pressed => InputSelectedSpec,
                _ => InputNoneSpec
            },
            "listboxelement" => state switch
            {
                GUIComponent.ComponentState.Hover or GUIComponent.ComponentState.HoverSelected => ListElemHoverSpec,
                GUIComponent.ComponentState.Selected or GUIComponent.ComponentState.Pressed => ListElemSelectedSpec,
                _ => null
            },
            "tickbox" => state switch
            {
                GUIComponent.ComponentState.Hover or GUIComponent.ComponentState.Pressed => TickHoverSpec,
                GUIComponent.ComponentState.Selected or GUIComponent.ComponentState.HoverSelected => TickSelectedSpec,
                _ => TickNoneSpec
            },
            _ => baseSpec
        };
    }

    private static void ApplyAllCursorStates()
    {
        if (legacyCursorsTexture == null || SpriteTexField == null || SpriteRectField == null || GUIStyle.CursorSprite == null)
        {
            return;
        }

        bool isFullAtlas = legacyCursorsTexture.Width >= 224 && legacyCursorsTexture.Height >= 32;

        (CursorState State, Rectangle Rect, Vector2 RelOrigin)[] cursorDefs =
        {
            (CursorState.Default,           new Rectangle(0,   0, 32, 32), new Vector2(0.03f, 0.03f)),
            (CursorState.Hand,              new Rectangle(32,  0, 32, 32), new Vector2(0.38f, 0.08f)),
            (CursorState.Move,              new Rectangle(64,  0, 32, 32), new Vector2(0.50f, 0.50f)),
            (CursorState.IBeam,             new Rectangle(96,  0, 32, 32), new Vector2(0.50f, 0.50f)),
            (CursorState.Dragging,          new Rectangle(128, 0, 32, 32), new Vector2(0.50f, 0.50f)),
            (CursorState.Waiting,           new Rectangle(160, 0, 32, 32), new Vector2(0.50f, 0.50f)),
            (CursorState.WaitingBackground, new Rectangle(192, 0, 32, 32), new Vector2(0.03f, 0.03f)),
        };

        foreach (var (state, rect, relOrigin) in cursorDefs)
        {
            try
            {
                Sprite? sp = GUIStyle.CursorSprite[state];
                if (sp == null) { continue; }
                Rectangle useRect = isFullAtlas
                    ? rect
                    : new Rectangle(0, 0, legacyCursorsTexture.Width, legacyCursorsTexture.Height);

                Bind(sp, legacyCursorsTexture, useRect, isFullAtlas ? relOrigin : Vector2.Zero);
            }
            catch (Exception ex) { LegacyLogger.Warning($"Cursor {state} binding failed: {ex.Message}"); }
        }
    }

    /// <summary>
    /// Deterministically refreshes a screen's live GUIComponent tree if its recorded styleGeneration
    /// lags behind the current styleGeneration (called from Screen.Select Postfix — zero frame polling!).
    /// </summary>
    public static void RefreshScreenIfStale(Screen? screen)
    {
        if (screen?.Frame == null || styleGeneration == 0) { return; }

        StrongBox<int> box = ScreenGenerations.GetOrCreateValue(screen);
        if (box.Value == styleGeneration) { return; }

        box.Value = styleGeneration;
        var visited = new HashSet<GUIComponent>();
        RefreshComponentTree(screen.Frame, visited);
    }

    /// <summary>
    /// Refreshes a live SettingsMenu instance (called deterministically from SettingsMenu.Create / SelectTab
    /// / RecreateModSettingsTab and MutableWorkshopMenu.Apply).
    /// </summary>
    public static void RefreshSettingsMenu(object? settingsMenuInstance)
    {
        object? target = settingsMenuInstance ?? SettingsInstanceProp?.GetValue(null);
        if (target != null && SettingsMainFrameField?.GetValue(target) is GUIComponent settingsFrame)
        {
            var visited = new HashSet<GUIComponent>();
            RefreshComponentTree(settingsFrame, visited);
        }
    }

    /// <summary>
    /// Non-destructively refreshes already-instantiated GUIComponents across ALL live screens,
    /// popups, dialogs, SettingsMenu, editors, and GUI.Canvas using direct backing-field updates
    /// (zero virtual setters, zero RectTransform changes).
    /// </summary>
    public static void ReapplyToLiveScreens()
    {
        try
        {
            Screen?[] screens =
            {
                GameMain.MainMenuScreen,
                GameMain.ServerListScreen,
                GameMain.NetLobbyScreen,
                GameMain.SubEditorScreen,
                GameMain.CharacterEditorScreen,
                GameMain.ParticleEditorScreen,
                GameMain.LevelEditorScreen,
                GameMain.SpriteEditorScreen,
                GameMain.EventEditorScreen,
                GameMain.ModDownloadScreen,
                GameMain.GameScreen,
            };

            var roots = new List<GUIComponent>();
            foreach (Screen? scr in screens)
            {
                if (scr?.Frame != null)
                {
                    roots.Add(scr.Frame);
                    ScreenGenerations.GetOrCreateValue(scr).Value = styleGeneration;
                }
            }

            AddIfNotNull(roots, GUIContextMenu.CurrentContextMenu);

            if (GUI.Canvas?.Children != null)
            {
                foreach (RectTransform childRt in GUI.Canvas.Children)
                {
                    AddIfNotNull(roots, childRt?.GUIComponent);
                }
            }

            object? settingsInst = SettingsInstanceProp?.GetValue(null);
            if (settingsInst != null && SettingsMainFrameField?.GetValue(settingsInst) is GUIComponent settingsFrame)
            {
                AddIfNotNull(roots, settingsFrame);
            }

            if (GUIMessageBox.MessageBoxes != null)
            {
                foreach (GUIComponent msg in GUIMessageBox.MessageBoxes)
                {
                    AddIfNotNull(roots, msg);
                }
            }

            var visited = new HashSet<GUIComponent>();
            foreach (GUIComponent root in roots)
            {
                RefreshComponentTree(root, visited);
            }
        }
        catch (Exception ex)
        {
            LegacyLogger.Warning($"LegacyUIStyleManager.ReapplyToLiveScreens encountered an error: {ex.Message}");
        }
    }

    private static void AddIfNotNull(List<GUIComponent> list, GUIComponent? comp)
    {
        if (comp != null) { list.Add(comp); }
    }

    internal static void RefreshComponentTree(GUIComponent comp, HashSet<GUIComponent> visited)
    {
        if (comp == null || !visited.Add(comp)) { return; }

        RefreshSingleComponent(comp);

        // Explicitly traverse known composite sub-components (including detached DropDown.ListBox & ListBox.Content)
        if (comp is GUIButton btn)
        {
            if (btn.Frame != null) { RefreshComponentTree(btn.Frame, visited); }
            if (btn.TextBlock != null) { RefreshComponentTree(btn.TextBlock, visited); }
        }
        else if (comp is GUITickBox tick)
        {
            if (tick.Box != null) { RefreshComponentTree(tick.Box, visited); }
            if (tick.TextBlock != null) { RefreshComponentTree(tick.TextBlock, visited); }
        }
        else if (comp is GUIScrollBar sb)
        {
            if (sb.Frame != null) { RefreshComponentTree(sb.Frame, visited); }
            if (sb.Bar != null) { RefreshComponentTree(sb.Bar, visited); }
        }
        else if (comp is GUIListBox lb)
        {
            if (lb.ContentBackground != null) { RefreshComponentTree(lb.ContentBackground, visited); }
            if (lb.Content != null) { RefreshComponentTree(lb.Content, visited); }
            if (lb.ScrollBar != null) { RefreshComponentTree(lb.ScrollBar, visited); }
        }
        else if (comp is GUITextBox tb)
        {
            if (tb.Frame != null) { RefreshComponentTree(tb.Frame, visited); }
            if (tb.TextBlock != null) { RefreshComponentTree(tb.TextBlock, visited); }
        }
        else if (comp is GUIDropDown dd)
        {
            if (dd.Button != null) { RefreshComponentTree(dd.Button, visited); }
            if (dd.ListBox != null) { RefreshComponentTree(dd.ListBox, visited); }
        }
        else if (comp is GUINumberInput ni)
        {
            if (ni.TextBox != null) { RefreshComponentTree(ni.TextBox, visited); }
            if (ni.PlusButton != null) { RefreshComponentTree(ni.PlusButton, visited); }
            if (ni.MinusButton != null) { RefreshComponentTree(ni.MinusButton, visited); }
        }

        if (comp.Children != null)
        {
            foreach (GUIComponent child in comp.Children)
            {
                RefreshComponentTree(child, visited);
            }
        }
    }

    internal static void RefreshSingleComponent(GUIComponent comp)
    {
        if (comp == null) { return; }

        GUIComponentStyle? style = comp.Style;
        if (!applied)
        {
            RestoreOwnedColors(comp, style);
            return;
        }
        if (style != null)
        {
            // Direct backing-field writes — NEVER call virtual Color/HoverColor/SelectedColor/PressedColor/OutlineColor setters!
            CompColorRef(comp) = style.Color;
            CompCurrentColorRef(comp) = style.Color;
            CompHoverColorRef(comp) = style.HoverColor;
            CompSelectedColorRef(comp) = style.SelectedColor;
            CompPressedColorRef(comp) = style.PressedColor;
            CompDisabledColorRef(comp) = style.DisabledColor;
            CompOutlineColorRef(comp) = style.OutlineColor;
            // Restore in place. A later owner can supply its own sprite dictionary or font.
            comp.sprites = style.Sprites;

            if (comp is GUITextBlock tb)
            {
                TbTextColorRef(tb) = style.TextColor;
                TbHoverTextColorRef(tb) = style.HoverTextColor;
                TbPressedTextColorRef(tb) = style.PressedTextColor;
                TbSelectedTextColorRef(tb) = style.SelectedTextColor;
                TbHoverSelectedTextColorRef(tb) = style.HoverSelectedTextColor;
                TbDisabledTextColorRef(tb) = style.DisabledTextColor;
                if (!style.Font.IsEmpty && GUIStyle.Fonts != null)
                {
                    Identifier fontKey = style.Font.AppendIfMissing("Font");
                    if (GUIStyle.Fonts.TryGetValue(fontKey, out var font) && font != null)
                    {
                        tb.Font = font;
                    }
                }
            }

            if (LegacyConfig.LegacyUI && applied)
            {
                SanitizeComponentColorFields(comp);
                if (comp is GUITextBlock textBlock)
                {
                    SanitizeTextBlockColorFields(textBlock);
                }
            }
        }
        else if (LegacyConfig.LegacyUI && applied)
        {
            SavedUnstyledColors.GetValue(comp, ReadColors);
            SanitizeComponentColorFields(comp);
            if (comp is GUITextBlock textBlock)
            {
                SanitizeTextBlockColorFields(textBlock);
            }
        }
        LastColors.AddOrUpdate(comp, ReadColors(comp));
    }

    private static UnstyledColorSnapshot ReadColors(GUIComponent comp)
    {
        var snap = new UnstyledColorSnapshot
        {
            Color = CompColorRef(comp),
            HoverColor = CompHoverColorRef(comp),
            SelectedColor = CompSelectedColorRef(comp),
            PressedColor = CompPressedColorRef(comp),
            DisabledColor = CompDisabledColorRef(comp),
            OutlineColor = CompOutlineColorRef(comp)
        };
        if (comp is GUITextBlock tb)
        {
            snap.HasTextColors = true;
            snap.TextColor = TbTextColorRef(tb);
            snap.HoverTextColor = TbHoverTextColorRef(tb);
            snap.PressedTextColor = TbPressedTextColorRef(tb);
            snap.SelectedTextColor = TbSelectedTextColorRef(tb);
            snap.HoverSelectedTextColor = TbHoverSelectedTextColorRef(tb);
            snap.DisabledTextColor = TbDisabledTextColorRef(tb);
        }
        return snap;
    }

    private static void RestoreOwnedColors(GUIComponent comp, GUIComponentStyle? style)
    {
        if (!LastColors.TryGetValue(comp, out var last)) { return; }
        LastColors.Remove(comp);
        SavedUnstyledColors.TryGetValue(comp, out var snap);
        SavedUnstyledColors.Remove(comp);
        if (style == null && snap == null) { return; }

        if (CompColorRef(comp) == last.Color) { CompColorRef(comp) = style != null ? style.Color : snap!.Color; }
        if (CompCurrentColorRef(comp) == last.Color) { CompCurrentColorRef(comp) = style != null ? style.Color : snap!.Color; }
        if (CompHoverColorRef(comp) == last.HoverColor) { CompHoverColorRef(comp) = style != null ? style.HoverColor : snap!.HoverColor; }
        if (CompSelectedColorRef(comp) == last.SelectedColor) { CompSelectedColorRef(comp) = style != null ? style.SelectedColor : snap!.SelectedColor; }
        if (CompPressedColorRef(comp) == last.PressedColor) { CompPressedColorRef(comp) = style != null ? style.PressedColor : snap!.PressedColor; }
        if (CompDisabledColorRef(comp) == last.DisabledColor) { CompDisabledColorRef(comp) = style != null ? style.DisabledColor : snap!.DisabledColor; }
        if (CompOutlineColorRef(comp) == last.OutlineColor) { CompOutlineColorRef(comp) = style != null ? style.OutlineColor : snap!.OutlineColor; }

        if (last.HasTextColors && comp is GUITextBlock tb)
        {
            if (TbTextColorRef(tb) == last.TextColor) { TbTextColorRef(tb) = style != null ? style.TextColor : snap!.TextColor; }
            if (TbHoverTextColorRef(tb) == last.HoverTextColor) { TbHoverTextColorRef(tb) = style != null ? style.HoverTextColor : snap!.HoverTextColor; }
            if (TbPressedTextColorRef(tb) == last.PressedTextColor) { TbPressedTextColorRef(tb) = style != null ? style.PressedTextColor : snap!.PressedTextColor; }
            if (TbSelectedTextColorRef(tb) == last.SelectedTextColor) { TbSelectedTextColorRef(tb) = style != null ? style.SelectedTextColor : snap!.SelectedTextColor; }
            if (TbHoverSelectedTextColorRef(tb) == last.HoverSelectedTextColor) { TbHoverSelectedTextColorRef(tb) = style != null ? style.HoverSelectedTextColor : snap!.HoverSelectedTextColor; }
            if (TbDisabledTextColorRef(tb) == last.DisabledTextColor) { TbDisabledTextColorRef(tb) = style != null ? style.DisabledTextColor : snap!.DisabledTextColor; }
        }
    }

    /// <summary>
    /// Safe non-virtual backing-field color sanitization for GUIComponent.
    /// Guaranteed safe to execute inside GUIComponent.ApplyStyle during base..ctor BEFORE derived
    /// constructors (GUIListBox, GUIButton, GUITextBox, GUISelectionCarousel, etc.) finish initializing
    /// internal child components.
    /// </summary>
    internal static void SanitizeComponentColorFields(GUIComponent comp)
    {
        if (!LegacyConfig.LegacyUI || !applied || comp == null) { return; }

        ref Color c = ref CompColorRef(comp);
        if (IsModernMintOrTeal(c) || IsWarmParchment(c))
        {
            c = new Color((byte)148, (byte)176, (byte)202, c.A);
            CompCurrentColorRef(comp) = c;
        }

        ref Color hc = ref CompHoverColorRef(comp);
        if (IsModernMintOrTeal(hc) || IsWarmParchment(hc))
        {
            hc = new Color((byte)208, (byte)228, (byte)245, hc.A);
        }

        ref Color sc = ref CompSelectedColorRef(comp);
        if (IsModernMintOrTeal(sc) || IsWarmParchment(sc))
        {
            sc = new Color((byte)195, (byte)220, (byte)242, sc.A);
        }

        ref Color pc = ref CompPressedColorRef(comp);
        if (IsModernMintOrTeal(pc) || IsWarmParchment(pc))
        {
            pc = new Color((byte)162, (byte)188, (byte)214, pc.A);
        }

        ref Color oc = ref CompOutlineColorRef(comp);
        if (oc.A > 0 && (IsModernMintOrTeal(oc) || IsWarmParchment(oc)))
        {
            oc = new Color((byte)112, (byte)138, (byte)162, oc.A);
        }
    }

    /// <summary>
    /// Safe non-virtual backing-field text-color sanitization for GUITextBlock.
    /// Upgrades dark-teal text (16,34,33) rendered over dark Legacy buttons/tabs/headers and
    /// harmonizes warm parchment / mint text colors without touching any virtual setters.
    /// </summary>
    internal static void SanitizeTextBlockColorFields(GUITextBlock tb)
    {
        if (!LegacyConfig.LegacyUI || !applied || tb == null) { return; }

        GUIComponent? parent = tb.RectTransform?.Parent?.GUIComponent;
        string? parentStyleName = parent?.Style?.Name;
        bool parentIsButtonOrHeader = parent is GUIButton ||
            (parentStyleName != null &&
             (parentStyleName.Contains("Button", StringComparison.OrdinalIgnoreCase) ||
              parentStyleName.Contains("Header", StringComparison.OrdinalIgnoreCase) ||
              parentStyleName.Contains("Tab", StringComparison.OrdinalIgnoreCase)));

        ref Color tc = ref TbTextColorRef(tb);
        if (IsWarmParchment(tc) || IsModernMintOrTeal(tc) ||
            (parentIsButtonOrHeader && IsDarkTealOrCharcoalText(tc)))
        {
            tc = new Color(LegacyTextNormal.R, LegacyTextNormal.G, LegacyTextNormal.B, tc.A);
        }

        ref Color? htc = ref TbHoverTextColorRef(tb);
        if (htc.HasValue && (IsWarmParchment(htc.Value) || IsModernMintOrTeal(htc.Value) ||
            (parentIsButtonOrHeader && IsDarkTealOrCharcoalText(htc.Value))))
        {
            htc = new Color(LegacyTextHover.R, LegacyTextHover.G, LegacyTextHover.B, htc.Value.A);
        }

        ref Color? ptc = ref TbPressedTextColorRef(tb);
        if (ptc.HasValue && (IsWarmParchment(ptc.Value) || IsModernMintOrTeal(ptc.Value) ||
            (parentIsButtonOrHeader && IsDarkTealOrCharcoalText(ptc.Value))))
        {
            ptc = new Color(LegacyTextPressed.R, LegacyTextPressed.G, LegacyTextPressed.B, ptc.Value.A);
        }

        ref Color stc = ref TbSelectedTextColorRef(tb);
        if (IsWarmParchment(stc) || IsModernMintOrTeal(stc) ||
            (parentIsButtonOrHeader && IsDarkTealOrCharcoalText(stc)))
        {
            stc = new Color(LegacyTextSelected.R, LegacyTextSelected.G, LegacyTextSelected.B, stc.A);
        }

        ref Color? hstc = ref TbHoverSelectedTextColorRef(tb);
        if (hstc.HasValue && (IsWarmParchment(hstc.Value) || IsModernMintOrTeal(hstc.Value) ||
            (parentIsButtonOrHeader && IsDarkTealOrCharcoalText(hstc.Value))))
        {
            hstc = new Color(LegacyTextSelected.R, LegacyTextSelected.G, LegacyTextSelected.B, hstc.Value.A);
        }

        ref Color dtc = ref TbDisabledTextColorRef(tb);
        if (parentIsButtonOrHeader && dtc.A > 0 && IsDarkTealOrCharcoalText(dtc))
        {
            dtc = new Color(LegacyTextDisabled.R, LegacyTextDisabled.G, LegacyTextDisabled.B, dtc.A);
        }
    }

    private static void NeutralizeMintOrWarmField(FieldInfo? field, GUIComponentStyle style, Color c, bool preferPureWhite)
    {
        if (field == null || c.A == 0) { return; }
        if (IsModernMintOrTeal(c))
        {
            Color target = preferPureWhite
                ? new Color((byte)235, (byte)242, (byte)248, c.A)
                : new Color((byte)146, (byte)176, (byte)202, c.A);
            field.SetValue(style, target);
        }
        else if (IsWarmParchment(c))
        {
            Color target = preferPureWhite
                ? new Color((byte)235, (byte)242, (byte)248, c.A)
                : new Color((byte)162, (byte)184, (byte)204, c.A);
            field.SetValue(style, target);
        }
    }

    private static void GradeTextField(FieldInfo? field, GUIComponentStyle style, Color c, Color legacyRgb, bool upgradeDarkText)
    {
        if (field == null || c.A == 0) { return; }
        if (IsWarmParchment(c) || IsModernMintOrTeal(c) || (upgradeDarkText && IsDarkTealOrCharcoalText(c)))
        {
            field.SetValue(style, new Color(legacyRgb.R, legacyRgb.G, legacyRgb.B, c.A));
        }
    }

    private static void ApplyNineSlice(UISprite uiSprite, Rectangle src, Vector4 sliceVec)
    {
        Rectangle center = new Rectangle(
            (int)sliceVec.X,
            (int)sliceVec.Y,
            Math.Max(1, (int)(sliceVec.Z - sliceVec.X)),
            Math.Max(1, (int)(sliceVec.W - sliceVec.Y)));

        uiSprite.NonSliceSize = new Point(src.Width - center.Width, src.Height - center.Height);
        var slices = new Rectangle[9];
        slices[0] = new Rectangle(src.Location, center.Location - src.Location);
        slices[1] = new Rectangle(center.X, slices[0].Y, center.Width, slices[0].Height);
        slices[2] = new Rectangle(center.Right, slices[0].Y, Math.Max(0, src.Right - center.Right), slices[0].Height);
        slices[3] = new Rectangle(slices[0].X, center.Y, slices[0].Width, center.Height);
        slices[4] = center;
        slices[5] = new Rectangle(slices[2].X, center.Y, slices[2].Width, center.Height);
        slices[6] = new Rectangle(slices[0].X, center.Bottom, slices[0].Width, Math.Max(0, src.Bottom - center.Bottom));
        slices[7] = new Rectangle(slices[1].X, center.Bottom, slices[1].Width, Math.Max(0, src.Bottom - center.Bottom));
        slices[8] = new Rectangle(slices[2].X, center.Bottom, slices[2].Width, Math.Max(0, src.Bottom - center.Bottom));
        uiSprite.Slices = slices;
    }

    public static void Restore()
    {
        if (!applied && SavedSprites.Count == 0 && SavedStyles.Count == 0) { return; }
        applied = false;
        foreach (var change in ColorChanges)
        {
            if (change.Field.GetValue(change.Style) is Color current && current == change.After)
            {
                change.Field.SetValue(change.Style, change.Before);
            }
        }
        ColorChanges.Clear();
        // Slice ownership must be checked before disconnecting the shared Sprite.
        foreach (var pair in SavedSlices) { pair.Value.Restore(); }
        foreach (var pair in SavedSprites) { pair.Value.Restore(); }
        LegacyLogger.Info($"Legacy UI unbound: {SavedStyles.Count} styles, {SavedSlices.Count} slices, {SavedSprites.Count} unique sprites.");
        SavedStyles.Clear();
        SavedSlices.Clear();
        SavedSprites.Clear();

        styleGeneration++;
        try { GUIStyle.RecalculateFonts(); } catch (Exception ex) { LegacyLogger.WarnOnce("GUI font recalculation", ex); }
        ReapplyToLiveScreens();
    }

    // Detects modern Barotrauma's warm parchment/beige/khaki tones (e.g. 228,217,167; 193,168,151; 159,151,116)
    internal static bool IsWarmParchment(Color c)
    {
        return c.A > 0 && c.R >= 120 && c.G >= 100 && c.B <= c.R - 14 && Math.Abs(c.R - c.G) <= 55;
    }

    // Detects modern Barotrauma's signature mint/teal/sage-green UI tints while preserving semantic alert greens and pure grays
    internal static bool IsModernMintOrTeal(Color c)
    {
        if (c.A == 0) { return false; }
        bool mint = c.G >= 110 && c.G > c.R + 12 && c.G > c.B + 8 && c.B >= 90 && c.R >= 70;
        bool slopedTeal = c.G >= 95 && c.B >= 90 && c.G > c.R + 18 && c.B > c.R + 14 && Math.Abs(c.G - c.B) <= 50;
        bool mutedSage = c.R >= 70 && c.R <= 155 && c.G >= c.R + 8 && c.G >= c.B && c.B >= c.R + 3 && (c.G - c.R) <= 45;
        bool menuNeonGreen = c.G >= 170 && c.B >= 110 && c.G > c.R + 80;
        return mint || slopedTeal || mutedSage || menuNeonGreen;
    }

    // Detects modern Barotrauma's dark teal text meant for bright modern mint/khaki buttons (e.g. 16,34,33; 14,35,33)
    internal static bool IsDarkTealOrCharcoalText(Color c)
    {
        return c.A >= 150 && c.R <= 55 && c.G <= 65 && c.B <= 65;
    }

    public static void Dispose()
    {
        retiring = true;
        Restore();
        LastColors.Clear();
        SavedUnstyledColors = new ConditionalWeakTable<GUIComponent, UnstyledColorSnapshot>();
        ScreenGenerations = new ConditionalWeakTable<Screen, StrongBox<int>>();
        uiAtlasTexture?.Dispose(); uiAtlasTexture = null;
        legacyCursorsTexture?.Dispose(); legacyCursorsTexture = null;
        texturesAttempted = false;
        styleGeneration = 0;
    }
}
