using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
/// Full Barotrauma Legacy In-Game HUD &amp; Inventory restoration + vanilla HUD remnant cleanup:
/// 1. Legacy Compact Bottom-Left Character Inventory (Image 3 &amp; BarotraumaLegacy/CharacterInventory.cs):
///    - Left vertical 3-slot body column (Head / InnerClothes / OuterClothes) backed by glowing
///      white human silhouette from inventoryIcons.png;
///    - Top row to the right (Headset, ID Card, Left Hand, Right Hand, Bag) with inventoryIcons.png icons;
///    - Compact 5x2 grid (10 dark-grey square slots with crisp 1px light-grey borders);
///    - Updates CharacterInventory.personalSlotArea so HideSlot NEVER hides equipment slots;
///    - Native-backed VisualSlot.Rect / InteractRect / SubInventoryDir = -1 (opens upward),
///      preserving 100% of drag-and-drop, double-click equip, sub-containers, hotkeys 1..0, and MP sync;
///    - Authentic Legacy inner condition &amp; contained-charge bars (top green/red battery/O2 strip,
///      bottom item condition strip), zero modern SlotSpriteSmall / LimbSlotIcons / EquipButton overlap;
///    - Clean side-by-side layout when looting/treating a SelectedCharacter (exact Legacy 320px offset).
/// 2. Legacy Top-Left Info Button + Crew List (Image 2 &amp; BarotraumaLegacy/GameSession.cs + CrewManager.cs):
///    - Metallic UI_Atlas "Info" button wired directly to GameSession.ToggleTabMenu() (Crew, Missions,
///      Talents, Event Log, Manage Players) with subtle unread notification indicator;
///    - Clean vertical crew list across ALL game modes: circular segmented vitality/order ring +
///      photorealistic Legacy head portrait + two-line First/Last name + steel-blue active bar;
///    - Click row to switch character (SP); click ring to open Command UI (Orders); mouse-wheel scrollable.
/// 3. Legacy Bottom-Center Interaction Prompt (Image 1 &amp; BarotraumaLegacy/CharacterHUD.cs:252-273).
/// 4. Vanilla GUI Remnant Elimination (Step 5):
///    - Hides dead/redundant GameSession top-left icon buttons (crewListButton, commandButton, tabMenuButton)
///      while keeping deathChoiceInfoFrame (MP respawn / Take Over Bot / HR Manager) 100% intact;
///    - Hides ONLY CrewManager.crewArea (keeping CrewManager.guiFrame &amp; ChatBox alive!);
///    - Docks ChatBox &amp; ReportButtonFrame cleanly to bottom-right (exact Legacy NetworkMember.cs:58),
///      eliminating bottom-left overlap with Legacy Inventory;
///    - Suppresses duplicate vanilla bottom-right portrait card &amp; health bar (re-routing medical access
///      to H key + clickable bottom-left Legacy Health/Affliction strip).
/// </summary>
internal static class LegacyHUDWidgets
{
    private static Texture2D? inventoryIconsTex;
    private static Texture2D? statusIconsTex;
    private static Texture2D? whitePixelTex;
    private static bool texturesAttempted;

    // Tracked geometry exported for LegacyHUDManager (so health/oxygen/afflictions sit cleanly above inventory)
    internal static int LastInventoryTopY { get; private set; }
    internal static int LastInventoryLeftX { get; private set; } = 14;
    internal static int LastInventoryRightX { get; private set; } = 360;
    internal static Rectangle LastInfoButtonRect { get; private set; }

    private static int crewScrollOffset;
    private static readonly List<(Rectangle RowRect, Rectangle RingRect, Character Char)> LastCrewRows = new();
    private static readonly List<Character> PooledCrewBuffer = new(16);

    // Reflection caches (verified against Barotrauma.dll v1.15.38.1)
    private static readonly FieldInfo? CrewGuiFrameField = AccessTools.Field(typeof(CrewManager), "guiFrame");
    private static readonly FieldInfo? CrewAreaField = AccessTools.Field(typeof(CrewManager), "crewArea");
    private static readonly FieldInfo? CrewListField = AccessTools.Field(typeof(CrewManager), "crewList");
    private static readonly FieldInfo? CrewListOpenStateField = AccessTools.Field(typeof(CrewManager), "crewListOpenState");
    private static readonly MethodInfo? CrewToggleCommandMethod = AccessTools.Method(typeof(CrewManager), "ToggleCommandUI");

    private static readonly FieldInfo? SessionCrewListBtnField = AccessTools.Field(typeof(GameSession), "crewListButton");
    private static readonly FieldInfo? SessionCommandBtnField = AccessTools.Field(typeof(GameSession), "commandButton");
    private static readonly FieldInfo? SessionTabMenuBtnField = AccessTools.Field(typeof(GameSession), "tabMenuButton");
    private static readonly FieldInfo? SessionTalentNotifField = AccessTools.Field(typeof(GameSession), "talentPointNotification");
    private static readonly FieldInfo? SessionEventLogNotifField = AccessTools.Field(typeof(GameSession), "eventLogNotification");
    private static readonly MethodInfo? SessionToggleTabMenuMethod = AccessTools.Method(typeof(GameSession), "ToggleTabMenu");

    private static readonly FieldInfo? InvVisualSlotsField = AccessTools.Field(typeof(Inventory), "visualSlots");
    private static readonly AccessTools.FieldRef<Inventory, Inventory.ItemSlot[]>? InvSlotsFieldRef =
        AccessTools.Field(typeof(Inventory), "slots") != null
            ? AccessTools.FieldRefAccess<Inventory, Inventory.ItemSlot[]>("slots")
            : null;
    private static readonly FieldInfo? InvSelectedSlotField = AccessTools.Field(typeof(Inventory), "selectedSlot");
    private static readonly FieldInfo? InvHighlightedSubSlotsField = AccessTools.Field(typeof(Inventory), "highlightedSubInventorySlots");
    private static readonly FieldInfo? InvAvailContextualOrderField = AccessTools.Field(typeof(Inventory), "availableContextualOrder");
    private static readonly FieldInfo? InvSlotIconTooltipField = AccessTools.Field(typeof(Inventory), "slotIconTooltip");
    private static readonly FieldInfo? InvPrevUIScaleField = AccessTools.Field(typeof(Inventory), "prevUIScale");
    private static readonly FieldInfo? InvPrevHUDScaleField = AccessTools.Field(typeof(Inventory), "prevHUDScale");

    private static readonly FieldInfo? CharInvPersonalSlotAreaField = AccessTools.Field(typeof(CharacterInventory), "personalSlotArea");
    private static readonly FieldInfo? CharInvScreenResField = AccessTools.Field(typeof(CharacterInventory), "screenResolution");
    private static readonly FieldInfo? CharInvCharacterField = AccessTools.Field(typeof(CharacterInventory), "character");
    private static readonly MethodInfo? CharInvSetSlotPositionsMethod = AccessTools.Method(typeof(CharacterInventory), "SetSlotPositions");
    private static readonly MethodInfo? CharInvGetQuickUseActionMethod = AccessTools.Method(typeof(CharacterInventory), "GetQuickUseAction");

    // Tracks each equipped hand item's originating Any pocket slot so hotkeys 1..0 and double-click unequip
    // return items to the exact pocket they were pulled from!
    private static readonly ConditionalWeakTable<CharacterInventory, Dictionary<Item, int>> HomePocketSlots = new();
    private static readonly List<WeakReference<CharacterInventory>> TrackedHandSlotInventories = new();
    private static bool inTwoHandDropRedirect;

    private static readonly FieldInfo? ChatOpenStateField = AccessTools.Field(typeof(ChatBox), "openState");
    private static readonly FieldInfo? ChatPopupOffsetField = AccessTools.Field(typeof(ChatBox), "popupMessageOffset");
    private static readonly MethodInfo? ChatSetUILayoutMethod = AccessTools.Method(typeof(ChatBox), "SetUILayout");

    private static readonly FieldInfo? HealthBarHolderField = AccessTools.Field(typeof(CharacterHealth), "healthBarHolder");
    private static readonly FieldInfo? HealthAfflictionContainerField = AccessTools.Field(typeof(CharacterHealth), "afflictionIconContainer");
    private static readonly FieldInfo? HealthHiddenAfflictionField = AccessTools.Field(typeof(CharacterHealth), "hiddenAfflictionIconContainer");

    private static readonly MethodInfo? PluginGetSlotBgHooksMethod =
        AccessTools.TypeByName("Barotrauma.PluginData")?.GetMethod("GetHooks", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
            ?.MakeGenericMethod(typeof(PluginDrawSlotBackgroundDelegate));
    private static readonly MethodInfo? PluginGetSlotFgHooksMethod =
        AccessTools.TypeByName("Barotrauma.PluginData")?.GetMethod("GetHooks", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
            ?.MakeGenericMethod(typeof(PluginDrawSlotForegroundDelegate));
    private static readonly PropertyInfo? HealingIsOnCooldownProp =
        AccessTools.Property(AccessTools.TypeByName("Barotrauma.HealingCooldown"), "IsOnCooldown");
    private static readonly PropertyInfo? HealingNormCooldownProp =
        AccessTools.Property(AccessTools.TypeByName("Barotrauma.HealingCooldown"), "NormalizedCooldown");

    private static readonly InvSlotType HealthOrProstheticMask =
        InvSlotType.HealthInterface |
        InvSlotType.RightHandProsthetic |
        InvSlotType.LeftHandProsthetic |
        InvSlotType.RightLegProsthetic |
        InvSlotType.LeftLegProsthetic;

    private static readonly InvSlotType PersonalSlotMask =
        InvSlotType.Head |
        InvSlotType.InnerClothes |
        InvSlotType.OuterClothes |
        InvSlotType.Headset |
        InvSlotType.Card |
        InvSlotType.Bag;

    private static bool prevLegacyHudActive;
    private static (Point Before, Point Applied)? slotSizeOverride;
    private static (int Before, int Applied)? inventoryTopOverride;

    private static void RestoreInventoryLayoutGlobals()
    {
        if (slotSizeOverride is { } slot && CharacterInventory.SlotSize == slot.Applied)
        {
            CharacterInventory.SlotSize = slot.Before;
        }
        if (inventoryTopOverride is { } top && HUDLayoutSettings.InventoryTopY == top.Applied)
        {
            HUDLayoutSettings.InventoryTopY = top.Before;
        }
        slotSizeOverride = null;
        inventoryTopOverride = null;
        LastInventoryTopY = 0;
    }

    internal static bool IsLegacyHudActive => LegacyConfig.LegacyHUD && LegacyConfig.LegacyUI;

    // The historical strip normally replaces the vanilla group. In native mode
    // retain CharacterHealth's real buttons, tooltips, intensity and ordering.
    internal static bool NativeStatus => IsLegacyHudActive && GameMain.NetworkMember == null &&
        LegacyConfig.StaminaSetting?.Value == true && LegacyConfig.StaminaDisplaySetting?.Mode == "native" &&
        !Compatibility.CompatibilityManager.YieldMedicalWindow;

    public static void Init()
    {
        texturesAttempted = false;
        crewScrollOffset = 0;
        LastCrewRows.Clear();
        LastInventoryTopY = 0;
        prevLegacyHudActive = IsLegacyHudActive;
        LegacyCrewCommanderUI.Init();
    }

    public static void OnSettingChanged()
    {
        try
        {
            bool active = IsLegacyHudActive;
            if (!active) { RestoreInventoryLayoutGlobals(); }
            if (GameMain.GameSession != null)
            {
                SyncVanillaTopLeftButtons(GameMain.GameSession);
                if (GameMain.GameSession.CrewManager != null)
                {
                    SyncModernCrewAndChatVisibility(GameMain.GameSession.CrewManager);
                    ChatBox? chat = GameMain.GameSession.CrewManager.ChatBox ?? GameMain.Client?.ChatBox;
                    if (!active && chat != null)
                    {
                        RestoreVanillaChatBoxLayout(chat);
                    }
                }
            }

            if (!active)
            {
                LegacyCrewCommanderUI.Close();
                RestoreAllHandSlotsToVanilla();
            }

            if (Character.Controlled != null)
            {
                SyncVanillaHealthBarVisibility(Character.Controlled.CharacterHealth);
                if (Character.Controlled.Inventory != null)
                {
                    SyncLegacyHandSlots(Character.Controlled.Inventory);
                    Character.Controlled.Inventory.RefreshSlotPositions();
                }
            }

            prevLegacyHudActive = active;
        }
        catch (Exception ex)
        {
            LegacyLogger.Warning($"LegacyHUDWidgets.OnSettingChanged error: {ex.Message}");
        }
    }

    private static void EnsureLoaded(GraphicsDevice graphics)
    {
        if (texturesAttempted || graphics == null) { return; }
        texturesAttempted = true;
        inventoryIconsTex = LoadTexSafe(graphics, Path.Combine(LegacyPaths.LegacyUI, "inventoryIcons.png"));
        statusIconsTex = LoadTexSafe(graphics, Path.Combine(LegacyPaths.LegacyUI, "statusIcons.png"));
        whitePixelTex = new Texture2D(graphics, 1, 1);
        whitePixelTex.SetData(new[] { Color.White });
    }

    private static Texture2D? LoadTexSafe(GraphicsDevice graphics, string path)
    {
        if (!File.Exists(path)) { return null; }
        try
        {
            using FileStream fs = File.OpenRead(path);
            return Texture2D.FromStream(graphics, fs);
        }
        catch { return null; }
    }

    // =========================================================================
    // 1. IMAGE 1: LEGACY INTERACTION PROMPT (CharacterHUD.cs:252-273)
    // =========================================================================
    public static void DrawLegacyInteractionPrompt(SpriteBatch spriteBatch, Character character)
    {
        if (!IsLegacyHudActive) { return; }
        if (character == null || character.IsUnconscious || character.Stun > 0f) { return; }
        if (character.SelectedCharacter != null || character.SelectedItem != null) { return; }
        if (character.FocusedItem == null) { return; }
        if (GUI.DisableHUD || GUI.InputBlockingMenuOpen) { return; }

        Item item = character.FocusedItem;
        List<ColoredText>? hudTexts = item.GetHUDTexts(character, recreateHudTexts: false);
        if (hudTexts == null || hudTexts.Count == 0) { return; }

        GUIFont? mainFont = LegacySafeFontRenderer.ResolveReadyFont(hudTexts[0].Text, GUIStyle.Font, GUIStyle.SmallFont);
        GUIFont? smallFont = LegacySafeFontRenderer.ResolveReadyFont(hudTexts[0].Text, GUIStyle.SmallFont, GUIStyle.Font);
        if (mainFont == null || smallFont == null) { return; }

        // Exact Legacy CharacterHUD.cs lines 256-272: bottom-center crisp white title + plain action lines below
        float centerX = GameMain.GraphicsWidth * 0.5f;
        int lineStep = Math.Max(22, GUI.IntScale(25f));
        float startY = GameMain.GraphicsHeight - Math.Max(52, GUI.IntScale(55f)) - Math.Max(0, hudTexts.Count - 1) * lineStep;

        string title = StripRichTags(hudTexts[0].Text ?? string.Empty);
        Vector2 titleSize = mainFont.MeasureString(title);
        Vector2 titlePos = new Vector2((int)(centerX - titleSize.X * 0.5f), (int)(startY - Math.Max(18, GUI.IntScale(20f))));
        GUI.DrawString(spriteBatch, titlePos, title, Color.White, Color.Black * 0.78f, 2, mainFont);

        float curY = titlePos.Y + Math.Max(26, GUI.IntScale(30f));
        for (int i = 1; i < hudTexts.Count; i++)
        {
            string line = StripRichTags(hudTexts[i].Text ?? string.Empty);
            if (string.IsNullOrWhiteSpace(line)) { continue; }
            Color col = hudTexts[i].Color;
            // Match Legacy's iconic crimson-red missing-tool/action prompt tint (Image 1: "Detach [Wrench]", "Rewire [Screwdriver]")
            if (col.R > 180 && col.G < 110 && col.B < 110)
            {
                col = new Color(210, 42, 42, 245);
            }
            else if (col.R > 160 && col.G > 160 && col.B > 160)
            {
                col = new Color(220, 228, 236, 240);
            }

            Vector2 lineSize = smallFont.MeasureString(line);
            Vector2 linePos = new Vector2((int)(centerX - lineSize.X * 0.5f), (int)curY);
            GUI.DrawString(spriteBatch, linePos, line, col, Color.Black * 0.78f, 2, smallFont);
            curY += lineStep;
        }
    }

    private static string StripRichTags(string text)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains('‖')) { return text; }
        var sb = new System.Text.StringBuilder(text.Length);
        bool inTag = false;
        foreach (char c in text)
        {
            if (c == '‖') { inTag = !inTag; continue; }
            if (!inTag) { sb.Append(c); }
        }
        return sb.ToString().Trim();
    }

    // =========================================================================
    // 2. VANILLA HUD REMNANT SYNCHRONIZER (STEP 5 — ZERO DEAD BUTTONS!)
    // =========================================================================

    /// <summary>
    /// Hides the 3 redundant vanilla top-left icon buttons (crewListButton, commandButton, tabMenuButton)
    /// whose functionality is fully provided by Legacy Info -> TabMenu, Legacy Crew List, and Legacy Status Ring -> Orders.
    /// Deliberately preserves GameSession.deathChoiceInfoFrame (MP respawn / Take Over Bot / HR Manager)!
    /// </summary>
    public static void SyncVanillaTopLeftButtons(GameSession? session)
    {
        if (session == null) { return; }
        bool hideVanilla = IsLegacyHudActive;

        if (SessionCrewListBtnField?.GetValue(session) is GUIButton crewBtn)
        {
            crewBtn.Visible = !hideVanilla;
        }
        if (SessionCommandBtnField?.GetValue(session) is GUIButton cmdBtn)
        {
            cmdBtn.Visible = !hideVanilla;
        }
        if (SessionTabMenuBtnField?.GetValue(session) is GUIButton tabBtn)
        {
            tabBtn.Visible = !hideVanilla;
        }
    }

    /// <summary>
    /// Hides ONLY CrewManager.crewArea AND its child crewList (never CrewManager.guiFrame!) so modern
    /// duplicate crew list NEVER appears on screen or inside GUI.updateList (even when C / Command UI is used!),
    /// while ChatBox and ReportButtonFrame stay 100% live and interactive!
    /// </summary>
    public static void SyncModernCrewAndChatVisibility(CrewManager? crewManager)
    {
        if (crewManager == null) { return; }

        // Always keep guiFrame visible so ChatBox & ReportButtonFrame are NEVER killed!
        if (CrewGuiFrameField?.GetValue(crewManager) is GUIFrame guiFrame && !guiFrame.Visible)
        {
            guiFrame.Visible = true;
        }

        bool hideModernCrewList = IsLegacyHudActive;

        if (CrewAreaField?.GetValue(crewManager) is GUIComponent crewArea)
        {
            bool campaignOpen = GameMain.GameSession?.GameMode is CampaignMode cm && (cm.ForceMapUI || cm.ShowCampaignUI);
            crewArea.Visible = !campaignOpen && !hideModernCrewList;

            // CRITICAL v0.9.10.2 fix: CrewManager.AddToGUIUpdateList resets crewArea.Visible=true right before
            // guiFrame.AddToGUIUpdateList(). Hiding crewList directly prevents ANY child row of vanilla crewArea
            // from ever entering GUI.updateList or drawing on top of our Legacy Crew List when C is pressed!
            if (CrewListField?.GetValue(crewManager) is GUIComponent crewList)
            {
                crewList.Visible = !hideModernCrewList;
            }
            if (hideModernCrewList)
            {
                foreach (GUIComponent child in crewArea.Children)
                {
                    if (child.Visible) { child.Visible = false; }
                }
                if (crewManager.IsCrewMenuOpen)
                {
                    crewManager.IsCrewMenuOpen = false;
                }
                CrewListOpenStateField?.SetValue(crewManager, 0f);
            }
        }
    }

    /// <summary>
    /// Suppresses vanilla's duplicate bottom-right healthBarHolder &amp; afflictionIconContainer while
    /// keeping CharacterHealth's full Medical Window (H / click), CPR button, and Suicide button 100% live.
    /// </summary>
    private sealed class IconVisibility
    {
        public bool Previous, Last;
    }

    private static readonly ConditionalWeakTable<GUIComponent, IconVisibility> MedicalIconVisibility = new();

    private static void SetAfflictionIcons(GUIComponent icons, bool? classicVisibility)
    {
        if (Compatibility.CompatibilityManager.YieldMedicalWindow)
        {
            if (MedicalIconVisibility.TryGetValue(icons, out var saved))
            {
                if (icons.Visible == saved.Last) { icons.Visible = saved.Previous; }
                MedicalIconVisibility.Remove(icons);
            }
            return;
        }
        if (classicVisibility is not bool visible) { return; }
        var state = MedicalIconVisibility.GetValue(icons, c => new IconVisibility { Previous = c.Visible });
        if (icons.Visible != state.Last) { state.Previous = icons.Visible; }
        state.Last = visible;
        icons.Visible = visible;
    }

    public static void SyncVanillaHealthBarVisibility(CharacterHealth? health)
    {
        if (health == null) { return; }
        bool hideVanillaBars = IsLegacyHudActive;

        if (HealthBarHolderField?.GetValue(health) is GUIComponent barHolder)
        {
            barHolder.Visible = !hideVanillaBars;
        }
        if (HealthAfflictionContainerField?.GetValue(health) is GUIComponent affCont)
        {
            SetAfflictionIcons(affCont, NativeStatus ? null : !hideVanillaBars);
        }
        if (HealthHiddenAfflictionField?.GetValue(health) is GUIComponent hiddenAff)
        {
            SetAfflictionIcons(hiddenAff, hideVanillaBars && !NativeStatus ? false : null);
        }
    }

    /// <summary>
    /// Docks Barotrauma's ChatBox &amp; ReportButtonFrame cleanly to the BOTTOM-RIGHT corner
    /// (exact Barotrauma Legacy NetworkMember.cs:58 position), clearing the entire bottom-left area
    /// for Legacy's compact Inventory &amp; Health/Oxygen bars with smooth right-edge slide open/close!
    /// </summary>
    public static void ApplyLegacyBottomRightChatLayout(ChatBox? chatBox)
    {
        if (chatBox?.GUIFrame == null) { return; }

        if (!IsLegacyHudActive)
        {
            if (prevLegacyHudActive)
            {
                RestoreVanillaChatBoxLayout(chatBox);
                prevLegacyHudActive = false;
            }
            return;
        }
        prevLegacyHudActive = true;

        try
        {
            int screenW = GameMain.GraphicsWidth;
            int screenH = GameMain.GraphicsHeight;
            int pad = Math.Max(10, GUI.IntScale(12f));
            int chatW = Math.Clamp((int)(screenW * 0.24f), Math.Max(300, GUI.IntScale(300f)), Math.Max(460, GUI.IntScale(460f)));
            int chatH = Math.Clamp((int)(screenH * 0.20f), Math.Max(130, GUI.IntScale(130f)), Math.Max(220, GUI.IntScale(220f)));

            float openState = ChatOpenStateField?.GetValue(chatBox) is float f ? MathHelper.Clamp(f, 0f, 1f) : (chatBox.ToggleOpen ? 1f : 0f);

            RectTransform rt = chatBox.GUIFrame.RectTransform;
            rt.SetPosition(Anchor.TopLeft, Pivot.TopLeft);
            rt.RelativeOffset = Vector2.Zero;
            rt.NonScaledSize = new Point(chatW, chatH);

            int openX = screenW - chatW - pad;
            int closedX = screenW + pad;
            int curX = (int)MathHelper.SmoothStep(closedX, openX, openState);
            int curY = screenH - chatH - pad;
            rt.AbsoluteOffset = new Point(curX, curY);

            // Slide incoming closed-chat popup messages LEFT onto screen from bottom-right (negative offset!)
            ChatPopupOffsetField?.SetValue(chatBox, -(float)(chatW + pad * 2));

            if (chatBox.ToggleButton != null)
            {
                int tbW = Math.Max(32, chatBox.ToggleButton.Rect.Width);
                int tbH = Math.Max(24, chatBox.ToggleButton.Rect.Height);
                int tbX = openState > 0.02f
                    ? Math.Max(pad, curX - tbW - 4)
                    : screenW - tbW - pad;
                int tbY = screenH - tbH - pad;
                chatBox.ToggleButton.RectTransform.SetPosition(Anchor.TopLeft, Pivot.TopLeft);
                chatBox.ToggleButton.RectTransform.RelativeOffset = Vector2.Zero;
                chatBox.ToggleButton.RectTransform.AbsoluteOffset = new Point(tbX, tbY);
            }

            // Tuck ReportButtonFrame cleanly above ChatBox toggle on bottom-right (never on top of Legacy Inventory!)
            GUIComponent? reportFrame = GameMain.GameSession?.CrewManager?.ReportButtonFrame;
            if (reportFrame != null)
            {
                int rfW = Math.Max(28, reportFrame.Rect.Width);
                int rfH = Math.Max(28, reportFrame.Rect.Height);
                int tbH = chatBox.ToggleButton?.Rect.Height ?? GUI.IntScale(36f);
                reportFrame.RectTransform.SetPosition(Anchor.TopLeft, Pivot.TopLeft);
                reportFrame.RectTransform.RelativeOffset = Vector2.Zero;
                reportFrame.RectTransform.AbsoluteOffset = new Point(screenW - rfW - pad, Math.Max(pad, screenH - tbH - rfH - pad * 2));
            }
        }
        catch
        {
            // Defensive during early chatbox initialization
        }
    }

    private static void RestoreVanillaChatBoxLayout(ChatBox chatBox)
    {
        try
        {
            ChatSetUILayoutMethod?.Invoke(chatBox, null);
        }
        catch { }
    }

    // =========================================================================
    // 3. IMAGE 2: LEGACY TOP-LEFT INFO BUTTON + CREW LIST
    // =========================================================================
    private static readonly LegacyPointerActions crewListControls = new();
    private static Rectangle crewListWheelArea;
    private static int crewListScrollMax;
    private static Point crewListScreen;
    private static int crewListScale;

    internal static void UpdateCrewListInput()
    {
        if (GUI.DisableHUD || GUI.DisableUpperHUD || GUI.InputBlockingMenuOpen || CrewManager.IsCommandInterfaceOpen ||
            GUI.MouseOn != null || Screen.Selected != GameMain.GameScreen || CharacterHUD.IsCampaignInterfaceOpen ||
            crewListScreen != new Point(GameMain.GraphicsWidth, GameMain.GraphicsHeight) || crewListScale != GUI.IntScale(100f))
        {
            crewListControls.Cancel();
            return;
        }
        var point = PlayerInput.MousePosition.ToPoint();
        if (crewListWheelArea.Contains(point) && PlayerInput.ScrollWheelSpeed != 0)
        {
            crewScrollOffset = Math.Clamp(crewScrollOffset - Math.Sign(PlayerInput.ScrollWheelSpeed), 0, crewListScrollMax);
            crewListControls.Reset();
            return;
        }
        crewListControls.Update(point, PlayerInput.PrimaryMouseButtonDown(), PlayerInput.PrimaryMouseButtonClicked());
    }

    public static void DrawAndHandleLegacyCrewList(SpriteBatch spriteBatch)
    {
        crewListControls.BeginLayout();
        crewListWheelArea = Rectangle.Empty;
        crewListScreen = new Point(GameMain.GraphicsWidth, GameMain.GraphicsHeight);
        crewListScale = GUI.IntScale(100f);
        if (!IsLegacyHudActive) { return; }
        if (GUI.DisableHUD || GUI.DisableUpperHUD || Screen.Selected != GameMain.GameScreen) { return; }
        if (CharacterHUD.IsCampaignInterfaceOpen) { return; }
        if (CoroutineManager.IsCoroutineRunning("LevelTransition") || CoroutineManager.IsCoroutineRunning("SubmarineTransition")) { return; }

        GameSession? session = GameMain.GameSession;
        CrewManager? crewManager = session?.CrewManager;
        if (session == null || crewManager == null) { return; }

        EnsureLoaded(spriteBatch.GraphicsDevice);
        SyncVanillaTopLeftButtons(session);
        SyncModernCrewAndChatVisibility(crewManager);

        if (CrewManager.IsCommandInterfaceOpen || LegacyCrewCommanderUI.IsOpen) { return; }

        int x = Math.Max(10, GUI.IntScale(12f));
        int y = Math.Max(10, GUI.IntScale(10f));
        int infoW = Math.Max(100, GUI.IntScale(116f));
        int infoH = Math.Max(22, GUI.IntScale(24f));
        LastInfoButtonRect = new Rectangle(x, y, infoW, infoH);

        // Exact Image 2 + Legacy GameSession.cs:117: metallic "Info" button wired directly to GameSession.ToggleTabMenu()!
        bool tabMenuOpen = GameSession.IsTabMenuOpen;
        bool infoHovered = LastInfoButtonRect.Contains(PlayerInput.MousePosition) && !GUI.InputBlockingMenuOpen;
        LegacyScreenLayoutManager.DrawLegacyButtonSurface(spriteBatch, LastInfoButtonRect, infoHovered, tabMenuOpen, alpha: 0.92f);

        // Surface modern unread notifications (Talent points / Event log) subtly inside the Info button so nothing is lost
        bool hasTalentNotif = (SessionTalentNotifField?.GetValue(session) as GUIComponent)?.Visible ?? false;
        bool hasEventNotif = (SessionEventLogNotifField?.GetValue(session) as GUIComponent)?.Visible ?? false;
        if (hasTalentNotif || hasEventNotif)
        {
            int dot = Math.Max(6, GUI.IntScale(7f));
            var dotRect = new Rectangle(LastInfoButtonRect.Right - dot - 6, LastInfoButtonRect.Center.Y - dot / 2, dot, dot);
            Color dotCol = hasTalentNotif ? new Color(110, 215, 255, 245) : new Color(235, 195, 75, 245);
            GUI.DrawRectangle(spriteBatch, dotRect, dotCol, isFilled: true);
        }

        string infoLabel = TextManager.Get("Info").Fallback("Info").Value;
        GUIFont? btnFont = LegacySafeFontRenderer.ResolveReadyFont(infoLabel, GUIStyle.SmallFont, GUIStyle.Font);
        if (btnFont != null)
        {
            Vector2 sz = btnFont.MeasureString(infoLabel);
            btnFont.DrawString(
                spriteBatch,
                infoLabel,
                new Vector2(LastInfoButtonRect.Center.X - sz.X * 0.5f, LastInfoButtonRect.Center.Y - sz.Y * 0.5f),
                infoHovered || tabMenuOpen ? Color.White : new Color(185, 200, 214));
        }

        crewListControls.Add(LastInfoButtonRect, session, () => SessionToggleTabMenuMethod?.Invoke(session, null));
        if (infoHovered)
        {
            string tip = TextManager.GetWithVariable("hudbutton.tabmenu", "[key]", GameSettings.CurrentConfig.KeyMap.KeyBindText(InputType.InfoTab)).Fallback("Info / Crew / Missions / Talents (Tab)").Value;
            GUIComponent.DrawToolTip(spriteBatch, tip, LastInfoButtonRect);

        }

        // Reuse pooled crew list buffer (zero per-frame heap allocation!)
        PooledCrewBuffer.Clear();
        foreach (Character c in crewManager.GetCharacters())
        {
            if (c != null && !c.Removed && c.Info != null)
            {
                PooledCrewBuffer.Add(c);
            }
        }
        List<Character> crew = PooledCrewBuffer;
        if (crew.Count == 0) { return; }

        LastCrewRows.Clear();
        int listTopY = y + infoH + Math.Max(34, GUI.IntScale(40f));
        int ringSize = Math.Max(28, GUI.IntScale(32f));
        int rowW = Math.Max(156, GUI.IntScale(172f));
        int rowH = Math.Max(38, GUI.IntScale(42f));
        int rowGap = Math.Max(5, GUI.IntScale(6f));
        int rowStep = rowH + rowGap;

        // Bound crew list cleanly above bottom-left health/inventory strip
        int maxListBottomY = (LastInventoryTopY > 0 ? LastInventoryTopY : GameMain.GraphicsHeight - 200) - Math.Max(110, GUI.IntScale(125f));
        int maxVisibleRows = Math.Max(1, (maxListBottomY - listTopY) / Math.Max(1, rowStep));

        // Allow clean mouse-wheel scrolling if crew count exceeds available vertical space
        var listBounds = new Rectangle(x, listTopY, ringSize + rowW + 16, Math.Max(rowH, maxListBottomY - listTopY));
        crewListWheelArea = listBounds;
        crewListScrollMax = Math.Max(0, crew.Count - maxVisibleRows);
        crewScrollOffset = Math.Clamp(crewScrollOffset, 0, Math.Max(0, crew.Count - maxVisibleRows));

        int listY = listTopY;
        int endIdx = Math.Min(crew.Count, crewScrollOffset + maxVisibleRows);
        GUIFont? nameFont = LegacySafeFontRenderer.ResolveReadyFont(crew[0].Info?.DisplayName ?? crew[0].Name, GUIStyle.SmallFont, GUIStyle.Font);

        for (int idx = crewScrollOffset; idx < endIdx; idx++)
        {
            Character c = crew[idx];
            var ringRect = new Rectangle(x, listY + (rowH - ringSize) / 2, ringSize, ringSize);
            var rowRect = new Rectangle(ringRect.Right + Math.Max(6, GUI.IntScale(8f)), listY, rowW, rowH);
            LastCrewRows.Add((rowRect, ringRect, c));

            bool isControlled = c == Character.Controlled;
            bool rowHovered = rowRect.Contains(PlayerInput.MousePosition) && !GUI.InputBlockingMenuOpen;
            bool ringHovered = ringRect.Contains(PlayerInput.MousePosition) && !GUI.InputBlockingMenuOpen;

            // 1. Left circular segmented vitality/order ring (exact Image 2!)
            float vitFrac = c.IsDead ? 0f : MathHelper.Clamp(c.Vitality / Math.Max(1f, c.MaxVitality), 0f, 1f);
            Color ringColor = c.IsDead
                ? new Color(165, 35, 35, 220)
                : (c.IsUnconscious
                    ? new Color(215, 145, 35, 235)
                    : Color.Lerp(new Color(220, 45, 40), new Color(36, 185, 42), vitFrac));

            Order? activeOrder = c.GetCurrentOrderWithTopPriority();
            DrawLegacyCrewStatusRing(spriteBatch, ringRect, ringColor, ringHovered, activeOrder);

            // 2. Glowing steel-blue UI_Atlas highlight bar on controlled/hovered row (exact Image 2!)
            if (isControlled || rowHovered)
            {
                LegacyScreenLayoutManager.DrawLegacySelectedRowGlow(spriteBatch, rowRect, selected: isControlled, alpha: isControlled ? 0.96f : 0.65f);
            }
            else if (c.IsDead)
            {
                GUI.DrawRectangle(spriteBatch, rowRect, new Color(90, 18, 18, 130), isFilled: true);
            }

            // 3. Small crisp photorealistic Legacy head portrait (34x34 scaled — exact Image 2!)
            int headSize = Math.Max(30, GUI.IntScale(34f));
            Vector2 headCenter = new Vector2(rowRect.X + Math.Max(20, GUI.IntScale(22f)), rowRect.Center.Y);
            c.Info?.DrawIcon(spriteBatch, headCenter, new Vector2(headSize, headSize), flip: false);

            // 4. Two-line First Name / Last Name (exact Legacy CrewManager.cs line 130: Name.Replace(' ', '\n'))
            if (nameFont != null)
            {
                string fullName = c.Info?.DisplayName ?? c.Name;
                int spaceIdx = fullName.IndexOf(' ');
                string twoLineName = spaceIdx > 0
                    ? fullName.Substring(0, spaceIdx) + "\n" + fullName.Substring(spaceIdx + 1)
                    : fullName;

                Color txtCol = c.IsDead
                    ? new Color(175, 110, 110, 210)
                    : (isControlled ? new Color(175, 198, 218, 255) : new Color(148, 166, 182, 235));
                nameFont.DrawString(
                    spriteBatch,
                    twoLineName,
                    new Vector2(rowRect.X + Math.Max(42, GUI.IntScale(46f)), rowRect.Y + Math.Max(3, GUI.IntScale(4f))),
                    txtCol);
            }

            // Tooltips + click actions
            if (ringHovered && !LegacyCrewCommanderUI.IsOpen)
            {
                string orderTip = activeOrder != null
                    ? $"{TextManager.Get("Order").Fallback("Order")}: {activeOrder.Name}  [{GameSettings.CurrentConfig.KeyMap.KeyBindText(InputType.CrewOrders)}]"
                    : TextManager.GetWithVariable("hudbutton.commandinterface", "[key]", GameSettings.CurrentConfig.KeyMap.KeyBindText(InputType.CrewOrders)).Fallback("Crew Orders (C)").Value;
                GUIComponent.DrawToolTip(spriteBatch, orderTip, ringRect);
            }

            if (CrewManager.CanIssueOrders)
                crewListControls.Add(ringRect, (c, true), () => LegacyCrewCommanderUI.OpenForCharacter(crewManager, c));
            if (!c.IsDead && !c.IsUnconscious && GameMain.NetworkMember == null && crewManager.AllowCharacterSwitch)
                crewListControls.Add(rowRect, (c, false), () => { if (!c.Removed && !c.IsDead) { Character.Controlled = c; } });

            listY += rowStep;
        }
    }

    private static void DrawLegacyCrewStatusRing(SpriteBatch sb, Rectangle rect, Color ringColor, bool hovered, Order? activeOrder)
    {
        Vector2 center = rect.Center.ToVector2();
        float radius = rect.Width * 0.44f;
        float thickness = Math.Max(2.5f, GUI.Scale * 3.0f);
        Color col = hovered ? Color.Lerp(ringColor, Color.White, 0.35f) : ringColor;

        // Segmented circular order/health ring (exact Image 2!)
        const int segments = 20;
        for (int i = 0; i < segments; i++)
        {
            if (i % 7 == 0) { continue; }
            float a0 = (i / (float)segments) * MathHelper.TwoPi;
            float a1 = ((i + 0.85f) / (float)segments) * MathHelper.TwoPi;
            Vector2 p0 = center + new Vector2(MathF.Cos(a0), MathF.Sin(a0)) * radius;
            Vector2 p1 = center + new Vector2(MathF.Cos(a1), MathF.Sin(a1)) * radius;
            GUI.DrawLine(sb, p0, p1, col, width: thickness);
        }

        // Draw active order symbol when ordered, otherwise iconic standing human silhouette inside the ring
        if (activeOrder?.SymbolSprite != null)
        {
            Sprite sym = activeOrder.SymbolSprite;
            float scale = (rect.Height * 0.56f) / Math.Max(1f, Math.Max(sym.size.X, sym.size.Y));
            sym.Draw(sb, center, activeOrder.Color, sym.Origin, 0f, scale);
        }
        else if (inventoryIconsTex != null)
        {
            float scale = (rect.Height * 0.52f) / 128f;
            sb.Draw(
                inventoryIconsTex,
                center,
                new Rectangle(0, 0, 56, 128),
                col,
                0f,
                new Vector2(28f, 64f),
                scale,
                SpriteEffects.None,
                0f);
        }
    }

    // =========================================================================
    // 4. IMAGE 3: NATIVE-BACKED LEGACY COMPACT BOTTOM-LEFT CHARACTER INVENTORY
    //    + FUNCTIONAL TWO-HAND-SLOT MECHANICS (v0.9.10.1)
    // =========================================================================

    private static bool IsManagedLegacyHandInventory(CharacterInventory? inv)
    {
        if (inv == null || inv.Owner is not Character ch || !ch.IsHuman) { return false; }
        if (inv.CurrentLayout == CharacterInventory.Layout.Center) { return false; }
        if (Screen.Selected != null && Screen.Selected == GameMain.SubEditorScreen && GameMain.SubEditorScreen.WiringMode) { return false; }
        return ch == Character.Controlled || Character.Controlled?.SelectedCharacter == ch;
    }

    private static void TrackHandSlotInventory(CharacterInventory inv)
    {
        for (int i = TrackedHandSlotInventories.Count - 1; i >= 0; i--)
        {
            if (!TrackedHandSlotInventories[i].TryGetTarget(out CharacterInventory? target))
            {
                TrackedHandSlotInventories.RemoveAt(i);
                continue;
            }
            if (ReferenceEquals(target, inv))
            {
                return;
            }
        }
        TrackedHandSlotInventories.Add(new WeakReference<CharacterInventory>(inv));
    }

    /// <summary>
    /// Synchronizes LeftHand &amp; RightHand HideIfEmpty state with Legacy HUD mode:
    /// Setting HideIfEmpty = false natively activates Barotrauma's physical hand-slot move semantics
    /// in CharacterInventory.TryPutItem (line 1819: removeItem = true when moving from Any into a visible hand slot),
    /// while restoring HideIfEmpty = true cleanly when LegacyHUD/LegacyUI is disabled or unloaded.
    /// </summary>
    public static void SyncLegacyHandSlots(CharacterInventory? inv)
    {
        if (inv == null || InvSlotsFieldRef == null) { return; }
        if (inv.Owner is not Character ch || !ch.IsHuman) { return; }

        bool legacyHands = IsLegacyHudActive && IsManagedLegacyHandInventory(inv);
        try
        {
            Inventory.ItemSlot[]? slots = InvSlotsFieldRef(inv);
            if (slots == null) { return; }

            bool targetHideIfEmpty = !legacyHands;
            for (int i = 0; i < slots.Length && i < inv.SlotTypes.Length; i++)
            {
                InvSlotType st = inv.SlotTypes[i];
                if (st == InvSlotType.LeftHand || st == InvSlotType.RightHand)
                {
                    if (slots[i].HideIfEmpty != targetHideIfEmpty)
                    {
                        slots[i].HideIfEmpty = targetHideIfEmpty;
                    }
                }
            }

            if (legacyHands)
            {
                TrackHandSlotInventory(inv);
            }
        }
        catch
        {
            // Defensive against partially constructed inventories
        }
    }

    internal static void RestoreAllHandSlotsToVanilla()
    {
        if (InvSlotsFieldRef == null) { return; }
        for (int idx = TrackedHandSlotInventories.Count - 1; idx >= 0; idx--)
        {
            if (!TrackedHandSlotInventories[idx].TryGetTarget(out CharacterInventory? inv) || inv == null)
            {
                TrackedHandSlotInventories.RemoveAt(idx);
                continue;
            }
            try
            {
                Inventory.ItemSlot[]? slots = InvSlotsFieldRef(inv);
                if (slots == null) { continue; }
                for (int i = 0; i < slots.Length && i < inv.SlotTypes.Length; i++)
                {
                    if (inv.SlotTypes[i] == InvSlotType.LeftHand || inv.SlotTypes[i] == InvSlotType.RightHand)
                    {
                        slots[i].HideIfEmpty = true;
                    }
                }
            }
            catch { }
        }
        TrackedHandSlotInventories.Clear();
    }

    /// <summary>
    /// Ensures LeftHand &amp; RightHand stay visible in Legacy mode even if a loaded vanilla save contains a
    /// dual-slotted item, while preserving native RightHand merging when both hands hold the same 2H item.
    /// </summary>
    public static void AdjustHideSlotForLegacyHands(CharacterInventory? inv, int i, ref bool hidden)
    {
        if (!hidden || !IsLegacyHudActive || !IsManagedLegacyHandInventory(inv) || inv == null) { return; }
        if (i < 0 || i >= inv.SlotTypes.Length) { return; }

        InvSlotType st = inv.SlotTypes[i];
        if (st != InvSlotType.LeftHand && st != InvSlotType.RightHand) { return; }

        if (InvVisualSlotsField?.GetValue(inv) is VisualSlot[] vs && i < vs.Length && vs[i].Disabled)
        {
            return;
        }

        if (st == InvSlotType.RightHand)
        {
            Item? rightItem = inv.GetItemAt(i);
            if (rightItem != null && inv.IsInLimbSlot(rightItem, InvSlotType.LeftHand))
            {
                // Merged 2-handed item: RightHand MUST remain hidden so merged LeftHand spans both slots!
                return;
            }
        }

        hidden = false;
    }

    private static Dictionary<Item, int> GetHomePocketMap(CharacterInventory inv) =>
        HomePocketSlots.GetValue(inv, _ => new Dictionary<Item, int>());

    private static void RememberHomePocketSlot(CharacterInventory inv, Item? item, int pocketSlot)
    {
        if (item == null || pocketSlot < 0 || pocketSlot >= inv.SlotTypes.Length || inv.SlotTypes[pocketSlot] != InvSlotType.Any)
        {
            return;
        }
        Dictionary<Item, int> map = GetHomePocketMap(inv);
        if (map.Count > 48)
        {
            List<Item> stale = map.Keys.Where(k => k == null || k.Removed || k.ParentInventory != inv).ToList();
            foreach (Item s in stale) { map.Remove(s); }
        }
        map[item] = pocketSlot;
    }

    private static int GetRememberedHomePocketSlot(CharacterInventory inv, Item? item)
    {
        if (item == null) { return -1; }
        if (HomePocketSlots.TryGetValue(inv, out Dictionary<Item, int>? map) && map.TryGetValue(item, out int slot))
        {
            if (slot >= 0 && slot < inv.SlotTypes.Length && inv.SlotTypes[slot] == InvSlotType.Any)
            {
                return slot;
            }
        }
        return -1;
    }

    private static void ForgetHomePocketSlot(CharacterInventory inv, Item? item)
    {
        if (item != null && HomePocketSlots.TryGetValue(inv, out Dictionary<Item, int>? map))
        {
            map.Remove(item);
        }
    }

    private static int FindCurrentAnyPocketSlot(CharacterInventory inv, Item item)
    {
        for (int i = 0; i < inv.Capacity && i < inv.SlotTypes.Length; i++)
        {
            if (inv.SlotTypes[i] == InvSlotType.Any && inv.GetItemsAt(i).Contains(item))
            {
                return i;
            }
        }
        return -1;
    }

    private static bool RequiresBothHands(Item item)
    {
        bool allowsBoth = false;
        bool allowsSingleHand = false;
        foreach (InvSlotType allowed in item.AllowedSlots)
        {
            if (allowed == (InvSlotType.LeftHand | InvSlotType.RightHand))
            {
                allowsBoth = true;
            }
            else if (allowed == InvSlotType.LeftHand || allowed == InvSlotType.RightHand)
            {
                allowsSingleHand = true;
            }
        }
        return allowsBoth && !allowsSingleHand;
    }

    private static bool AllowsAnyHandSlot(Item item)
    {
        foreach (InvSlotType allowed in item.AllowedSlots)
        {
            if (allowed.HasFlag(InvSlotType.LeftHand) || allowed.HasFlag(InvSlotType.RightHand))
            {
                return true;
            }
        }
        return false;
    }

    private static bool TryStowHandItemToPreferredPocket(CharacterInventory inv, Item heldItem, Character? user, bool allowFallbackAny)
    {
        if (heldItem == null || heldItem.IsStuckInHandSlot || !heldItem.AllowedSlots.Contains(InvSlotType.Any) || inv.IsInHealthInterfaceSlot(heldItem))
        {
            return false;
        }

        int homeSlot = GetRememberedHomePocketSlot(inv, heldItem);
        if (homeSlot >= 0 && inv.CanBePutInSlot(heldItem, homeSlot))
        {
            if (inv.TryPutItem(heldItem, homeSlot, allowSwapping: false, allowCombine: true, user))
            {
                ForgetHomePocketSlot(inv, heldItem);
                return true;
            }
        }

        if (allowFallbackAny)
        {
            if (inv.TryPutItem(heldItem, user, CharacterInventory.AnySlot))
            {
                ForgetHomePocketSlot(inv, heldItem);
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Runs BEFORE CharacterInventory.UpdateSlotInput:
    /// - Records the home pocket index of any occupied Any slot whose hotkey 1..0 was just hit;
    /// - Captures any EMPTY Any slot index whose hotkey 1..0 was hit so Postfix can cleanly stow
    ///   a held item back into that exact pocket without vanilla immediately re-equipping it on the same frame!
    /// </summary>
    public static int PrepareLegacySlotHotkeyInput(CharacterInventory? inv)
    {
        if (!IsLegacyHudActive || inv == null || inv.Locked || Character.Controlled?.Inventory != inv) { return -1; }
        if (!IsManagedLegacyHandInventory(inv)) { return -1; }
        if (GUI.KeyboardDispatcher.Subscriber != null || CrewManager.IsCommandInterfaceOpen) { return -1; }
        if (SubEditorScreen.IsSubEditor() && SubEditorScreen.SkipInventorySlotUpdate) { return -1; }

        SyncLegacyHandSlots(inv);

        if (InvVisualSlotsField?.GetValue(inv) is not VisualSlot[] visualSlots) { return -1; }

        int emptyHitSlot = -1;
        for (int i = 0; i < inv.Capacity && i < visualSlots.Length && i < inv.SlotTypes.Length; i++)
        {
            if (inv.SlotTypes[i] != InvSlotType.Any || visualSlots[i].InventoryKeyIndex < 0) { continue; }
            if (!PlayerInput.InventoryKeyHit(visualSlots[i].InventoryKeyIndex)) { continue; }

            Item? slotItem = inv.GetItemAt(i);
            if (slotItem != null)
            {
                RememberHomePocketSlot(inv, slotItem, i);
            }
            else if (emptyHitSlot == -1 && CharacterHealth.OpenHealthWindow == null)
            {
                emptyHitSlot = i;
            }
        }
        return emptyHitSlot;
    }

    /// <summary>
    /// Runs AFTER CharacterInventory.UpdateSlotInput:
    /// If the player pressed hotkey 1..0 on an empty pocket slot whose item is currently held in LeftHand or RightHand,
    /// cleanly stows that held item back into its home pocket slot (toggling equip/holster cleanly!).
    /// </summary>
    public static void CompleteLegacyEmptyPocketHotkeyToggle(CharacterInventory? inv, int emptyHitSlot)
    {
        if (emptyHitSlot < 0 || !IsLegacyHudActive || inv == null || inv.Locked || Character.Controlled?.Inventory != inv) { return; }
        if (emptyHitSlot >= inv.Capacity || inv.SlotTypes[emptyHitSlot] != InvSlotType.Any) { return; }
        if (inv.GetItemAt(emptyHitSlot) != null) { return; }

        Item? rightItem = inv.GetItemInLimbSlot(InvSlotType.RightHand);
        Item? leftItem = inv.GetItemInLimbSlot(InvSlotType.LeftHand);

        Item? toStow = null;
        if (rightItem != null && GetRememberedHomePocketSlot(inv, rightItem) == emptyHitSlot)
        {
            toStow = rightItem;
        }
        else if (leftItem != null && GetRememberedHomePocketSlot(inv, leftItem) == emptyHitSlot)
        {
            toStow = leftItem;
        }

        if (toStow == null || Inventory.DraggingItems.Contains(toStow) || toStow.IsStuckInHandSlot || !toStow.AllowedSlots.Contains(InvSlotType.Any))
        {
            return;
        }

        if (!inv.CanBePutInSlot(toStow, emptyHitSlot)) { return; }

        if (inv.TryPutItem(toStow, emptyHitSlot, allowSwapping: false, allowCombine: true, Character.Controlled))
        {
            ForgetHomePocketSlot(inv, toStow);
            if (InvVisualSlotsField?.GetValue(inv) is VisualSlot[] vs && emptyHitSlot < vs.Length)
            {
                vs[emptyHitSlot].ShowBorderHighlight(GUIStyle.Green, 0.1f, 0.4f);
            }
            CharacterInventory.PlayInventorySound(new[] { toStow }, success: true);
        }
    }

    /// <summary>
    /// Enhances CharacterInventory.QuickUseItem in Legacy two-hand-slot mode:
    /// - Double-clicking a held item in LeftHand/RightHand prefers returning it to its remembered home pocket slot;
    /// - Equipping from a pocket records its home slot and cleanly stows displaced hand items into their home pocket
    ///   (including stowing one hand before equipping a 2H item when both hands hold different 1H items!).
    /// Returns true to run vanilla QuickUseItem, false when fully handled.
    /// </summary>
    public static bool OnLegacyQuickUseItem(
        CharacterInventory? inv,
        Item item,
        bool allowEquip,
        bool allowInventorySwap,
        bool allowApplyTreatment,
        string? actionName,
        bool playSound)
    {
        if (!IsLegacyHudActive || inv == null || item == null || !IsManagedLegacyHandInventory(inv))
        {
            return true;
        }
        if (Screen.Selected is SubEditorScreen { WiringMode: false })
        {
            return true;
        }

        SyncLegacyHandSlots(inv);

        if (string.IsNullOrEmpty(actionName) && CharInvGetQuickUseActionMethod != null)
        {
            try
            {
                actionName = CharInvGetQuickUseActionMethod.Invoke(inv, new object[] { item, allowEquip, allowInventorySwap, allowApplyTreatment })?.ToString();
            }
            catch { }
        }

        if (actionName == "Unequip" &&
            item.ParentInventory == inv &&
            item.AllowedSlots.Contains(InvSlotType.Any) &&
            (inv.IsInLimbSlot(item, InvSlotType.LeftHand) || inv.IsInLimbSlot(item, InvSlotType.RightHand)))
        {
            int homeSlot = GetRememberedHomePocketSlot(inv, item);
            if (homeSlot >= 0 && inv.CanBePutInSlot(item, homeSlot))
            {
                bool stowed = inv.TryPutItem(item, homeSlot, allowSwapping: false, allowCombine: true, Character.Controlled);
                if (stowed)
                {
                    ForgetHomePocketSlot(inv, item);
                    if (InvVisualSlotsField?.GetValue(inv) is VisualSlot[] vs && homeSlot < vs.Length)
                    {
                        vs[homeSlot].ShowBorderHighlight(GUIStyle.Green, 0.1f, 0.4f);
                    }
                    Inventory.DraggingItems.Clear();
                    if (playSound)
                    {
                        CharacterInventory.PlayInventorySound(new[] { item }, success: true);
                    }
                    return false;
                }
            }
            return true;
        }

        if (actionName == "Equip" && item.ParentInventory == inv && AllowsAnyHandSlot(item))
        {
            int srcPocket = FindCurrentAnyPocketSlot(inv, item);
            if (srcPocket >= 0)
            {
                RememberHomePocketSlot(inv, item, srcPocket);
            }

            if (string.IsNullOrEmpty(item.Prefab.EquipConfirmationText) &&
                !item.IsStuckInHandSlot &&
                inv.Owner is Character ch)
            {
                Item? rightItem = inv.GetItemInLimbSlot(InvSlotType.RightHand);
                Item? leftItem = inv.GetItemInLimbSlot(InvSlotType.LeftHand);

                if (RequiresBothHands(item))
                {
                    bool hasBothLimbs = ch.AnimController?.GetLimb(LimbType.LeftHand) != null &&
                                        ch.AnimController?.GetLimb(LimbType.RightHand) != null;
                    if (hasBothLimbs)
                    {
                        // If BOTH hands hold distinct stowable items, free RightHand to its home/free pocket first
                        // so vanilla Equip() can cleanly swap LeftHand into srcPocket even when only 1 pocket is free!
                        if (rightItem != null && leftItem != null && rightItem != leftItem)
                        {
                            TryStowHandItemToPreferredPocket(inv, rightItem, Character.Controlled, allowFallbackAny: true);
                        }
                        else if (rightItem != null && rightItem == leftItem)
                        {
                            // Switching from one 2H item to another 2H item: prefer stowing old 2H item to its home pocket if empty
                            TryStowHandItemToPreferredPocket(inv, rightItem, Character.Controlled, allowFallbackAny: false);
                        }
                        else if (rightItem != null)
                        {
                            TryStowHandItemToPreferredPocket(inv, rightItem, Character.Controlled, allowFallbackAny: false);
                        }
                        else if (leftItem != null)
                        {
                            TryStowHandItemToPreferredPocket(inv, leftItem, Character.Controlled, allowFallbackAny: false);
                        }
                    }
                }
                else if (rightItem != null && leftItem != null)
                {
                    // Both hands are occupied when equipping a 1H item: if RightHand item's home pocket is free,
                    // stow it back to its own home pocket instead of dumping it into pocket slot 0!
                    bool hasRightLimb = ch.AnimController?.GetLimb(LimbType.RightHand) != null;
                    if (hasRightLimb && item.AllowedSlots.Any(a => a.HasFlag(InvSlotType.RightHand)))
                    {
                        TryStowHandItemToPreferredPocket(inv, rightItem, Character.Controlled, allowFallbackAny: false);
                    }
                }
            }
        }

        return true;
    }

    /// <summary>
    /// Enhances CharacterInventory.TryPutItem(Item, int, ...) in Legacy two-hand-slot mode:
    /// 1. Records home pocket slot when dragging an item directly from an Any pocket into LeftHand or RightHand;
    /// 2. Fixes vanilla's rejection when dragging a 2-handed item onto an EMPTY hand slot while the OTHER hand
    ///    holds a stowable 1-handed item (either stows the other hand to its preferred/free pocket, or redirects
    ///    the swap to the occupied hand slot so full-pocket 2H swaps work cleanly too!).
    /// </summary>
    public static bool OnLegacyTryPutItemByIndex(
        CharacterInventory? inv,
        Item? item,
        int index,
        bool allowSwapping,
        bool allowCombine,
        Character? user,
        bool createNetworkEvent,
        bool ignoreCondition,
        bool triggerOnInsertedEffects,
        bool ignoreStuckInHand,
        bool allowReplacingIntactLimb,
        ref bool result)
    {
        if (!IsLegacyHudActive || inv == null || item == null || !IsManagedLegacyHandInventory(inv))
        {
            return true;
        }

        SyncLegacyHandSlots(inv);

        if (index < 0 || index >= inv.Capacity || index >= inv.SlotTypes.Length)
        {
            return true;
        }

        InvSlotType targetType = inv.SlotTypes[index];
        if (targetType != InvSlotType.LeftHand && targetType != InvSlotType.RightHand)
        {
            return true;
        }

        if (item.ParentInventory == inv)
        {
            int srcPocket = FindCurrentAnyPocketSlot(inv, item);
            if (srcPocket >= 0)
            {
                RememberHomePocketSlot(inv, item, srcPocket);
            }
        }

        // Handle dragging a 2H item onto an empty hand slot while the OTHER hand holds a stowable 1H item
        if (!inTwoHandDropRedirect &&
            allowSwapping &&
            inv.GetItemAt(index) == null &&
            RequiresBothHands(item) &&
            !item.IsStuckInHandSlot)
        {
            InvSlotType otherType = targetType == InvSlotType.LeftHand ? InvSlotType.RightHand : InvSlotType.LeftHand;
            int otherIdx = inv.FindLimbSlot(otherType);
            Item? otherItem = otherIdx >= 0 ? inv.GetItemAt(otherIdx) : null;
            if (otherItem != null && otherItem != item && !otherItem.IsStuckInHandSlot && otherItem.AllowedSlots.Contains(InvSlotType.Any))
            {
                // First try stowing the obstructing hand item into its home pocket or any free pocket
                if (!TryStowHandItemToPreferredPocket(inv, otherItem, user, allowFallbackAny: true) &&
                    item.ParentInventory == inv)
                {
                    // All pockets full -> redirect to swap cleanly against the occupied other hand!
                    inTwoHandDropRedirect = true;
                    try
                    {
                        result = inv.TryPutItem(
                            item,
                            otherIdx,
                            allowSwapping: true,
                            allowCombine: false,
                            user,
                            createNetworkEvent,
                            ignoreCondition,
                            triggerOnInsertedEffects,
                            ignoreStuckInHand,
                            allowReplacingIntactLimb);
                        return false;
                    }
                    finally
                    {
                        inTwoHandDropRedirect = false;
                    }
                }
            }
        }

        return true;
    }

    /// <summary>
    /// Computes exact Legacy bottom-left 6x3 inventory slot rects, updates VisualSlot.Rect / InteractRect /
    /// SubInventoryDir = -1, merges LeftHand + RightHand into a single double-wide slot when holding 2H items,
    /// clears invisible modern EquipButtonRect hitboxes, AND updates CharacterInventory.personalSlotArea so
    /// HideSlot() NEVER hides Head/InnerClothes/OuterClothes/Headset/Card/Bag!
    /// Called from BOTH SetSlotPositions Postfix AND CreateSlots Postfix + verified in DrawOwn.
    /// </summary>
    public static bool ApplyLegacyInventorySlotLayout(CharacterInventory inv)
    {
        if (!IsLegacyHudActive || inv == null) { return false; }
        if (inv.Owner is not Character ch || !ch.IsHuman) { return false; }

        bool isPrimaryControlled = ch == Character.Controlled;
        bool isSecondarySelected = !isPrimaryControlled && Character.Controlled?.SelectedCharacter == ch;
        if (!isPrimaryControlled && !isSecondarySelected) { return false; }

        // Keep SubEditor wiring mode & Center layout untouched
        if (inv.CurrentLayout == CharacterInventory.Layout.Center) { return false; }
        if (Screen.Selected != null && Screen.Selected == GameMain.SubEditorScreen && GameMain.SubEditorScreen.WiringMode) { return false; }

        SyncLegacyHandSlots(inv);

        try
        {
            if (InvVisualSlotsField?.GetValue(inv) is not VisualSlot[] visualSlots || visualSlots.Length == 0) { return false; }

            int screenW = Math.Max(800, GameMain.GraphicsWidth);
            int screenH = Math.Max(600, GameMain.GraphicsHeight);
            int slotSize = Math.Max(38, GUI.IntScale(44f));
            int gap = Math.Max(6, GUI.IntScale(9f));
            int step = slotSize + gap;
            int colGap = Math.Max(12, GUI.IntScale(14f));
            int marginLeft = Math.Max(14, GUI.IntScale(14f));
            int marginBottom = Math.Max(14, GUI.IntScale(14f));

            // Single player block width: bodyCol (slotSize) + colGap + 5 columns (5*slotSize + 4*gap)
            int singleBlockW = slotSize + colGap + 5 * slotSize + 4 * gap;
            int bodyColX = isSecondarySelected
                ? marginLeft + singleBlockW + Math.Max(26, GUI.IntScale(28f))
                : marginLeft;

            int baseBottom = screenH - marginBottom;
            int row2Y = baseBottom - slotSize;   // Bottom row: OuterClothes + pocket 5..9
            int row1Y = row2Y - step;            // Middle row: InnerClothes + pocket 0..4
            int row0Y = row1Y - step;            // Top row: Head + Headset, Card, LeftHand, RightHand, Bag
            int rightStartX = bodyColX + slotSize + colGap;
            int halfGap = Math.Max(3, gap / 2);

            Rectangle personalBounds = Rectangle.Empty;
            int anyIdx = 0;
            int leftHandIdx = -1;
            int rightHandIdx = -1;

            for (int i = 0; i < inv.SlotPositions.Length && i < inv.SlotTypes.Length && i < visualSlots.Length; i++)
            {
                InvSlotType st = inv.SlotTypes[i];
                if (HealthOrProstheticMask.HasFlag(st))
                {
                    continue;
                }

                Vector2 pos;
                if (st == InvSlotType.Head)
                {
                    pos = new Vector2(bodyColX, row0Y);
                }
                else if (st == InvSlotType.InnerClothes)
                {
                    pos = new Vector2(bodyColX, row1Y);
                }
                else if (st == InvSlotType.OuterClothes)
                {
                    pos = new Vector2(bodyColX, row2Y);
                }
                else if (st == InvSlotType.Headset)
                {
                    pos = new Vector2(rightStartX, row0Y);
                }
                else if (st == InvSlotType.Card)
                {
                    pos = new Vector2(rightStartX + step, row0Y);
                }
                else if (st == InvSlotType.LeftHand)
                {
                    pos = new Vector2(rightStartX + step * 2, row0Y);
                    leftHandIdx = i;
                }
                else if (st == InvSlotType.RightHand)
                {
                    pos = new Vector2(rightStartX + step * 3, row0Y);
                    rightHandIdx = i;
                }
                else if (st == InvSlotType.Bag)
                {
                    pos = new Vector2(rightStartX + step * 4, row0Y);
                }
                else
                {
                    // Exact Legacy 5x2 pocket grid (rows 1 & 2, 5 columns — Image 3!)
                    int col = anyIdx % 5;
                    int row = anyIdx / 5;
                    int py = row == 0 ? row1Y : (row == 1 ? row2Y : row0Y - step * (row - 1));
                    pos = new Vector2(rightStartX + col * step, py);
                    anyIdx++;
                }

                inv.SlotPositions[i] = pos;
                var rect = new Rectangle((int)pos.X, (int)pos.Y, slotSize, slotSize);
                visualSlots[i].Rect = rect;
                visualSlots[i].InteractRect = new Rectangle(rect.X - halfGap, rect.Y - halfGap, rect.Width + halfGap * 2, rect.Height + halfGap * 2);
                visualSlots[i].SubInventoryDir = -1; // Always expand sub-inventories upward cleanly!
                visualSlots[i].DrawOffset = Vector2.Zero;

                if (PersonalSlotMask.HasFlag(st))
                {
                    personalBounds = personalBounds == Rectangle.Empty ? rect : Rectangle.Union(personalBounds, rect);
                }
            }

            // Exact Legacy CharacterInventory.MergeSlots(): when BOTH hands hold the same 2-handed item
            // (rifle, shotgun, crate, ammo box, diving scooter), merge LeftHand + RightHand visually & interactively!
            if (leftHandIdx >= 0 && rightHandIdx >= 0)
            {
                Item? leftItem = inv.GetItemAt(leftHandIdx);
                Item? rightItem = inv.GetItemAt(rightHandIdx);
                if (leftItem != null && leftItem == rightItem)
                {
                    visualSlots[leftHandIdx].Rect = Rectangle.Union(visualSlots[leftHandIdx].Rect, visualSlots[rightHandIdx].Rect);
                    visualSlots[leftHandIdx].InteractRect = Rectangle.Union(visualSlots[leftHandIdx].InteractRect, visualSlots[rightHandIdx].InteractRect);
                }
            }

            // CRITICAL FIX: Update CharacterInventory.personalSlotArea so HideSlot(i) does NOT hide our relocated personal slots!
            if (personalBounds != Rectangle.Empty && CharInvPersonalSlotAreaField != null)
            {
                personalBounds.Inflate(8, 8);
                CharInvPersonalSlotAreaField.SetValue(inv, personalBounds);
            }

            Point currentSize = CharacterInventory.SlotSize;
            Point nextSize = new Point(slotSize, slotSize);
            Point vanillaSize = slotSizeOverride is { } slot && currentSize == slot.Applied
                ? slot.Before : currentSize;
            slotSizeOverride = (vanillaSize, nextSize);
            CharacterInventory.SlotSize = nextSize;

            if (isPrimaryControlled)
            {
                LastInventoryTopY = row0Y;
                LastInventoryLeftX = bodyColX;
                LastInventoryRightX = rightStartX + 5 * slotSize + 4 * gap;
                int currentTop = HUDLayoutSettings.InventoryTopY;
                int nextTop = Math.Max(0, row0Y - Math.Max(12, GUI.IntScale(14f)));
                int vanillaTop = inventoryTopOverride is { } top && currentTop == top.Applied
                    ? top.Before : currentTop;
                inventoryTopOverride = (vanillaTop, nextTop);
                HUDLayoutSettings.InventoryTopY = nextTop;
            }

            return true;
        }
        catch (Exception ex)
        {
            LegacyLogger.Warning($"ApplyLegacyInventorySlotLayout failed: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Full Legacy replacement renderer for CharacterInventory.DrawOwn (Image 3):
    /// Draws glowing Legacy human body silhouette &amp; slot icons behind crisp dark-grey squares,
    /// delegates slot rendering to DrawLegacySlot, shows minimal L/R active hand indicator on pocket items,
    /// and preserves the Locked (handcuffed / lost hands) overlay + tooltips.
    /// Zero vanilla SlotSpriteSmall, zero double LimbSlotIcons, zero overlapping EquipButton dots!
    /// </summary>
    public static bool TryDrawLegacyCharacterInventory(SpriteBatch spriteBatch, CharacterInventory inv)
    {
        if (!IsLegacyHudActive || inv == null) { return false; }
        if (inv.Owner is not Character ch || !ch.IsHuman) { return false; }
        if (inv.CurrentLayout == CharacterInventory.Layout.Center) { return false; }
        if (Screen.Selected != null && Screen.Selected == GameMain.SubEditorScreen && GameMain.SubEditorScreen.WiringMode) { return false; }

        bool isPrimary = ch == Character.Controlled;
        bool isSecondary = !isPrimary && Character.Controlled?.SelectedCharacter == ch;
        if (!isPrimary && !isSecondary) { return false; }

        if ((!inv.AccessibleWhenAlive && !ch.IsDead && !inv.AccessibleByOwner) || inv.Capacity == 0)
        {
            return true;
        }

        EnsureLoaded(spriteBatch.GraphicsDevice);

        VisualSlot[]? visualSlots = InvVisualSlotsField?.GetValue(inv) as VisualSlot[];
        if (visualSlots == null || visualSlots.Length == 0)
        {
            inv.CreateSlots();
            visualSlots = InvVisualSlotsField?.GetValue(inv) as VisualSlot[];
            if (visualSlots == null || visualSlots.Length == 0) { return true; }
        }

        // Sync resolution/scale changes just like native DrawOwn
        Point prevRes = CharInvScreenResField?.GetValue(inv) is Point p ? p : Point.Zero;
        float prevUi = InvPrevUIScaleField?.GetValue(inv) is float u ? u : 0f;
        float prevHud = InvPrevHUDScaleField?.GetValue(inv) is float h ? h : 0f;
        if (GameMain.GraphicsWidth != prevRes.X || GameMain.GraphicsHeight != prevRes.Y ||
            Math.Abs(prevUi - Inventory.UIScale) > 0.001f || Math.Abs(prevHud - GUI.Scale) > 0.001f)
        {
            inv.CreateSlots();
            CharInvSetSlotPositionsMethod?.Invoke(inv, new object[] { inv.CurrentLayout });
            InvPrevUIScaleField?.SetValue(inv, Inventory.UIScale);
            InvPrevHUDScaleField?.SetValue(inv, GUI.Scale);
            visualSlots = InvVisualSlotsField?.GetValue(inv) as VisualSlot[];
            if (visualSlots == null) { return true; }
        }

        // Guarantee Legacy layout & personalSlotArea are active before drawing
        ApplyLegacyInventorySlotLayout(inv);

        // 1. Draw glowing human body silhouette BEHIND the 3 vertical body slots (Head -> InnerClothes -> OuterClothes)
        //    so equipped clothes sit cleanly on top of the outline (exact Image 3!)
        if (inventoryIconsTex != null)
        {
            Rectangle headRect = Rectangle.Empty;
            Rectangle outerRect = Rectangle.Empty;
            for (int i = 0; i < inv.SlotTypes.Length && i < visualSlots.Length; i++)
            {
                if (inv.SlotTypes[i] == InvSlotType.Head) { headRect = visualSlots[i].Rect; }
                else if (inv.SlotTypes[i] == InvSlotType.OuterClothes) { outerRect = visualSlots[i].Rect; }
            }

            if (headRect != Rectangle.Empty && outerRect != Rectangle.Empty)
            {
                float spanH = (outerRect.Bottom - headRect.Top) + 8f;
                float scale = spanH / 128f;
                Vector2 center = new Vector2(headRect.Center.X, (headRect.Top + outerRect.Bottom) * 0.5f);
                spriteBatch.Draw(
                    inventoryIconsTex,
                    center,
                    new Rectangle(0, 0, 56, 128),
                    new Color(220, 228, 236, 185),
                    0f,
                    new Vector2(28f, 64f),
                    scale,
                    SpriteEffects.None,
                    0f);
            }
        }

        // 2. Draw all visible slots via Legacy Inventory.DrawSlot (which also draws equipment slot icons BEHIND items!)
        Rectangle inventoryArea = Rectangle.Empty;
        for (int i = 0; i < inv.Capacity && i < visualSlots.Length; i++)
        {
            if (inv.HideSlot(i) || HealthOrProstheticMask.HasFlag(inv.SlotTypes[i]))
            {
                continue;
            }

            inventoryArea = inventoryArea == Rectangle.Empty
                ? visualSlots[i].InteractRect
                : Rectangle.Union(inventoryArea, visualSlots[i].InteractRect);

            Item? item = inv.GetItemAt(i);
            bool drawItem = !Inventory.DraggingItems.Any() ||
                            item == null ||
                            !Inventory.DraggingItems.Contains(item) ||
                            visualSlots[i].MouseOn();

            Inventory.DrawSlot(spriteBatch, inv, visualSlots[i], item, i, drawItem, inv.SlotTypes[i]);

            // Subtle compact L/R hand badge when a pocket item is actively held in a hand (modern quick-equip visibility without bulky dots!)
            if (item != null && drawItem && inv.SlotTypes[i] == InvSlotType.Any)
            {
                bool inLeft = inv.IsInLimbSlot(item, InvSlotType.LeftHand);
                bool inRight = inv.IsInLimbSlot(item, InvSlotType.RightHand);
                if (inLeft || inRight)
                {
                    Rectangle r = visualSlots[i].Rect;
                    r.Location += visualSlots[i].DrawOffset.ToPoint();
                    GUI.DrawRectangle(spriteBatch, r, new Color(180, 218, 245, 235), isFilled: false, thickness: 1.5f);

                    string tag = inLeft && inRight ? "LR" : (inLeft ? "L" : "R");
                    GUIFont? f = LegacySafeFontRenderer.ResolveReadyFont(tag, GUIStyle.SmallFont, GUIStyle.Font);
                    if (f != null)
                    {
                        Vector2 tsz = f.MeasureString(tag);
                        Vector2 tpos = new Vector2(r.Right - tsz.X - 3, r.Y + 2);
                        GUI.DrawRectangle(spriteBatch, new Rectangle((int)tpos.X - 2, (int)tpos.Y, (int)tsz.X + 4, (int)tsz.Y), new Color(14, 24, 34, 210), isFilled: true);
                        f.DrawString(spriteBatch, tag, tpos, new Color(185, 224, 250));
                    }
                }
            }
        }

        // 3. Secondary character header label when looting/treating another character
        if (isSecondary && inventoryArea != Rectangle.Empty)
        {
            string targetName = ch.Info?.DisplayName ?? ch.Name;
            GUIFont? f = LegacySafeFontRenderer.ResolveReadyFont(targetName, GUIStyle.SmallFont, GUIStyle.Font);
            if (f != null)
            {
                Vector2 tpos = new Vector2(inventoryArea.X, inventoryArea.Y - Math.Max(20, GUI.IntScale(22f)));
                GUI.DrawString(spriteBatch, tpos, targetName, new Color(210, 224, 238), Color.Black * 0.8f, 1, f);
            }
        }

        // 4. Preserve Locked overlay (handcuffs / lost hands) + tooltip
        if (inv.Locked && inventoryArea != Rectangle.Empty)
        {
            GUI.DrawRectangle(spriteBatch, inventoryArea, new Color(20, 24, 30, 145), isFilled: true);
            Sprite? lockSprite = GUIStyle.GetComponentStyle("LockIcon")?.GetDefaultSprite();
            lockSprite?.Draw(spriteBatch, inventoryArea.Center.ToVector2(), 0f, Math.Min((float)inventoryArea.Height / Math.Max(1f, lockSprite.size.Y) * 0.55f, 1f));
            if (inventoryArea.Contains(PlayerInput.MousePosition))
            {
                string lockKey = ch.LockHands ? "handcuffed" : (ch.BothHandsDisabled ? "inventorylocked.handslost" : string.Empty);
                if (!string.IsNullOrEmpty(lockKey))
                {
                    GUIComponent.DrawToolTip(spriteBatch, TextManager.Get(lockKey), new Rectangle(inventoryArea.Center - new Point(inventoryArea.Height / 2), new Point(inventoryArea.Height)));
                }
            }
        }

        return true;
    }

    /// <summary>
    /// Full Legacy replacement renderer for Inventory.DrawSlot (Image 3 &amp; Legacy Inventory.cs:427-466):
    /// Replaces modern SlotSpriteSmall, external indicator bars, and oversized overhanging hotkey tabs with
    /// crisp dark-grey squares, 1px borders, authentic Legacy inner top/bottom green/red condition strips,
    /// Legacy equipment icons, centered item sprites, stack counts, cooldown overlays, and official plugin hooks.
    /// </summary>
    public static bool TryDrawLegacyInventorySlot(
        SpriteBatch spriteBatch,
        Inventory? inventory,
        VisualSlot? slot,
        Item? item,
        int slotIndex,
        bool drawItem,
        InvSlotType type)
    {
        if (!IsLegacyHudActive || slot == null) { return false; }

        EnsureLoaded(spriteBatch.GraphicsDevice);

        Rectangle rect = slot.Rect;
        rect.Location += slot.DrawOffset.ToPoint();
        if (rect.Width <= 4 || rect.Height <= 4) { return true; }

        if (slot.HighlightColor.A > 0)
        {
            float inflate = (slot.HighlightColor.A / 255f) * slot.HighlightScaleUpAmount * 0.35f;
            rect.Inflate((int)(rect.Width * inflate), (int)(rect.Height * inflate));
        }

        ItemContainer? itemContainer = item?.GetComponent<ItemContainer>();
        bool isEquipSlot = type != InvSlotType.Any;
        bool isLocked = inventory != null && inventory.Locked;
        bool isNonPlayerItem = inventory?.Owner is Item { IsPlayerTeamInteractable: false };

        // Check valid drag-drop target
        bool canDropHere = false;
        if (Inventory.DraggingItems.Any() && inventory != null && slotIndex >= 0 && slotIndex < inventory.Capacity)
        {
            Item dragged = Inventory.DraggingItems.First();
            Item? existing = inventory.GetItemAt(slotIndex);
            if (inventory.CanBePutInSlot(dragged, slotIndex))
            {
                canDropHere = true;
            }
            else if (existing?.OwnInventory != null &&
                     existing.OwnInventory.CanBePut(dragged) &&
                     existing.OwnInventory.Container.AllowDragAndDrop &&
                     existing.OwnInventory.Container.DrawInventory)
            {
                canDropHere = true;
            }
        }

        Inventory.SlotReference? selectedRef = InvSelectedSlotField?.GetValue(null) as Inventory.SlotReference;
        bool isHovered = slot.MouseOn() || slot.IsHighlighted;
        bool isSubEditorDeleteHover = SubEditorScreen.IsSubEditor() && PlayerInput.IsCtrlDown() && selectedRef?.Slot == slot;

        // 1. Exact Image 3 square backdrop fill & crisp 1px light-grey border
        Color fillColor = isEquipSlot
            ? new Color(102, 108, 114, 120)
            : new Color(46, 48, 52, 178);

        if (isLocked || isNonPlayerItem)
        {
            fillColor = new Color(34, 36, 40, 145);
        }
        else if (isSubEditorDeleteHover)
        {
            fillColor = new Color(165, 38, 38, 165);
        }
        else if (isHovered && canDropHere && selectedRef?.Slot == slot)
        {
            fillColor = new Color(42, 138, 66, 155);
        }
        else if (isHovered)
        {
            fillColor = new Color(155, 52, 48, 125); // Authentic Legacy Inventory.cs:431 subtle red-tinted hover
        }

        bool isActiveHandSlot = item != null && drawItem && (type == InvSlotType.LeftHand || type == InvSlotType.RightHand);
        Color borderColor = (isHovered && canDropHere)
            ? new Color(105, 235, 130, 245)
            : (isHovered
                ? new Color(220, 232, 244, 245)
                : (isActiveHandSlot
                    ? new Color(188, 224, 248, 238)
                    : new Color(162, 168, 174, 210)));

        GUI.DrawRectangle(spriteBatch, rect, fillColor, isFilled: true);

        // 2. Draw Legacy equipment silhouette inside slot BEHIND item (Headset, Card, LeftHand, RightHand, Bag)
        if (isEquipSlot)
        {
            DrawLegacySlotIconInside(spriteBatch, rect, type, hasItem: item != null && drawItem);
        }
        else if (item == null || !drawItem)
        {
            Sprite? containerSlotIcon = (inventory as ItemInventory)?.Container?.GetSlotIcon(slotIndex);
            if (containerSlotIcon != null)
            {
                float iconScale = Math.Min((float)rect.Width / Math.Max(1f, containerSlotIcon.size.X), (float)rect.Height / Math.Max(1f, containerSlotIcon.size.Y)) * 0.72f;
                containerSlotIcon.Draw(spriteBatch, rect.Center.ToVector2(), new Color(165, 176, 186, 115), 0f, iconScale);
            }
        }

        // 3. Exact Legacy inner condition & contained-charge bars (Image 3: bright green top bar on Headset/battery/O2; bottom bar on damaged item!)
        if (item != null && drawItem)
        {
            int barH = Math.Max(4, Math.Min(7, rect.Height / 7));

            // Top inner bar: Contained item charge (Headset battery, Suit O2 tank, Gun magazine, Flashlight battery — exact Image 3!)
            if (itemContainer != null && itemContainer.ShowContainedStateIndicator && itemContainer.Capacity > 0)
            {
                float state = itemContainer.GetContainedIndicatorState();
                if (state >= 0f)
                {
                    float frac = MathHelper.Clamp(state, 0f, 1f);
                    var bgRect = new Rectangle(rect.X + 1, rect.Y + 1, Math.Max(1, rect.Width - 2), barH);
                    GUI.DrawRectangle(spriteBatch, bgRect, Color.Black * 0.82f, isFilled: true);

                    int fillW = (int)MathF.Round(bgRect.Width * frac);
                    if (fillW > 0)
                    {
                        Color barCol = Color.Lerp(new Color(220, 38, 34), new Color(30, 172, 38), frac);
                        if (frac < 0.25f && inventory == Character.Controlled?.Inventory && Character.Controlled != null && Character.Controlled.HasEquippedItem(item))
                        {
                            float pulse = 0.55f + 0.45f * MathF.Sin((float)Timing.TotalTime * 8f);
                            barCol = Color.Lerp(barCol, Color.White, pulse * 0.35f);
                        }
                        GUI.DrawRectangle(spriteBatch, new Rectangle(bgRect.X, bgRect.Y, fillW, bgRect.Height), barCol * 0.92f, isFilled: true);
                    }
                }
            }

            // Bottom inner bar: Item own durability/condition when below 100% (exact Legacy Inventory.cs:435-441)
            if (!item.IsFullCondition && !item.Prefab.HideConditionBar && (itemContainer == null || !itemContainer.ShowConditionInContainedStateIndicator))
            {
                float frac = MathHelper.Clamp(item.Condition / Math.Max(0.001f, item.MaxCondition), 0f, 1f);
                var bgRect = new Rectangle(rect.X + 1, rect.Bottom - barH - 1, Math.Max(1, rect.Width - 2), barH);
                GUI.DrawRectangle(spriteBatch, bgRect, Color.Black * 0.82f, isFilled: true);

                int fillW = (int)MathF.Round(bgRect.Width * frac);
                if (fillW > 0)
                {
                    Color barCol = Color.Lerp(new Color(220, 38, 34), new Color(38, 175, 44), frac);
                    GUI.DrawRectangle(spriteBatch, new Rectangle(bgRect.X, bgRect.Y, fillW, bgRect.Height), barCol * 0.90f, isFilled: true);
                }
            }

            // Subtle modern quality accent along bottom-left 3px corner (preserves quality tier info without gaudy glow)
            if (item.Quality > 0)
            {
                Color qCol = GUIStyle.GetQualityColor(item.Quality);
                GUI.DrawRectangle(spriteBatch, new Rectangle(rect.X + 1, rect.Bottom - 4, 6, 3), qCol * 0.85f, isFilled: true);
            }

            // Official third-party plugin hook compatibility
            if (inventory != null && PluginGetSlotBgHooksMethod?.Invoke(null, null) is IEnumerable<PluginDrawSlotBackgroundDelegate> bgHooks)
            {
                foreach (PluginDrawSlotBackgroundDelegate hook in bgHooks)
                {
                    hook(spriteBatch, inventory, slot, item, slotIndex, drawItem, type);
                }
            }
        }

        // Crisp 1px slot frame border + highlight flash border
        GUI.DrawRectangle(spriteBatch, rect, borderColor, isFilled: false, thickness: 1f);
        if (slot.HighlightColor.A > 5)
        {
            Rectangle hiRect = rect;
            hiRect.Inflate(2, 2);
            GUI.DrawRectangle(spriteBatch, hiRect, slot.HighlightColor, isFilled: false, thickness: 2f);
        }

        // 4. Item sprite + stack count + cooldown + status markers
        if (item != null && drawItem)
        {
            Sprite? itemSprite = item.OverrideInventorySprite ?? item.Prefab.InventoryIcon ?? item.Sprite;
            if (itemSprite != null)
            {
                float maxW = Math.Max(8f, rect.Width - 8f);
                float maxH = Math.Max(8f, rect.Height - 8f);
                float scale = Math.Min(Math.Min(maxW / Math.Max(1f, itemSprite.size.X), maxH / Math.Max(1f, itemSprite.size.Y)), 2f);
                Vector2 center = rect.Center.ToVector2();

                float rotate = slot.HighlightColor.A > 0
                    ? MathF.Sin(slot.HighlightTimer * MathHelper.TwoPi) * slot.HighlightTimer * 0.25f
                    : 0f;

                Color itemColor = itemSprite == item.Sprite ? item.GetSpriteColor() : item.GetInventoryIconColor();
                if (inventory != null)
                {
                    if (inventory.Locked || !item.IsInteractable(Character.Controlled) || item.IsStuckInHandSlot)
                    {
                        itemColor *= 0.5f;
                    }
                }

                bool dimForHealth = CharacterHealth.OpenHealthWindow != null &&
                                    !CharacterHealth.OpenHealthWindow.ProsthesisOverlayEnabled &&
                                    !item.UseInHealthInterface;
                if (dimForHealth)
                {
                    itemColor = Color.Lerp(itemColor, Color.TransparentBlack, 0.55f);
                }
                itemSprite.Draw(spriteBatch, center, itemColor, rotate, scale);
            }

            // Stolen / Ignored / Deconstruct tiny marker (preserves modern contextual orders & tooltips!)
            if (item.OrderedToBeIgnored && OrderPrefab.Prefabs.TryGet(Tags.IgnoreThis, out OrderPrefab? ignOrder))
            {
                DrawLegacySideBadge(spriteBatch, rect, ignOrder.SymbolSprite, isRight: true, TextManager.Get("tooltip.ignored"), ignOrder.Color, out bool on);
                if (on) { InvAvailContextualOrderField?.SetValue(null, ((Item, Identifier)?)(item, Tags.UnignoreThis)); }
            }
            else if (Item.DeconstructItems.Contains(item) && OrderPrefab.Prefabs.TryGet(Tags.DeconstructThis, out OrderPrefab? decOrder))
            {
                DrawLegacySideBadge(spriteBatch, rect, decOrder.SymbolSprite, isRight: true, TextManager.Get("tooltip.markedfordeconstruction"), GUIStyle.Red, out bool on);
                if (on) { InvAvailContextualOrderField?.SetValue(null, ((Item, Identifier)?)(item, Tags.DontDeconstructThis)); }
            }
            else if (item.Illegitimate && CharacterInventory.LimbSlotIcons.TryGetValue(InvSlotType.LeftHand, out Sprite? handIcon))
            {
                DrawLegacySideBadge(spriteBatch, rect, handIcon, isRight: false, TextManager.Get("tooltip.stolenitem"), GUIStyle.Red, out _);
            }

            if (inventory != null && PluginGetSlotFgHooksMethod?.Invoke(null, null) is IEnumerable<PluginDrawSlotForegroundDelegate> fgHooks)
            {
                foreach (PluginDrawSlotForegroundDelegate hook in fgHooks)
                {
                    hook(spriteBatch, inventory, slot, item, slotIndex, drawItem, type);
                }
            }

            // Stack count bottom-right
            int maxStack = item.Prefab.GetMaxStackSize(inventory);
            if (inventory is ItemInventory itemInv)
            {
                maxStack = Math.Min(maxStack, itemInv.Container.GetMaxStackSize(slotIndex));
            }
            if (maxStack > 1 && inventory != null && slotIndex >= 0 && slotIndex < inventory.Capacity)
            {
                IEnumerable<Item> stackItems = inventory.GetItemsAt(slotIndex);
                int count = slot.MouseOn()
                    ? stackItems.Count()
                    : stackItems.Count(it => !Inventory.DraggingItems.Contains(it));
                if (count > 1 || (count == 1 && (item.IsFullCondition || MathUtils.NearlyEqual(item.Condition, 0f))))
                {
                    string stackText = "x" + count;
                    GUIFont? font = LegacySafeFontRenderer.ResolveReadyFont(stackText, GUIStyle.SmallFont, GUIStyle.Font);
                    if (font != null)
                    {
                        Vector2 sz = font.MeasureString(stackText);
                        Vector2 pos = new Vector2(rect.Right - sz.X - 3f, rect.Bottom - sz.Y - 1f);
                        font.DrawString(spriteBatch, stackText, pos + Vector2.One, Color.Black);
                        font.DrawString(spriteBatch, stackText, pos, Color.White);
                    }
                }
            }

            // Medical cooldown sweep
            if (item.HasTag(Tags.MedicalItem) && HealingIsOnCooldownProp?.GetValue(null) is true)
            {
                float normCd = HealingNormCooldownProp?.GetValue(null) is float cd ? cd : 0f;
                RectangleF cdRect = rect;
                cdRect.Height *= normCd;
                cdRect.Y += rect.Height;
                GUI.DrawFilledRectangle(spriteBatch, cdRect, Color.White * 0.45f);
            }
        }

        // 5. Crisp minimal Legacy hotkey digit inside top-left corner (NO modern overhanging slotHotkeySprite tab!)
        if (inventory != null && !inventory.Locked && Character.Controlled?.Inventory == inventory &&
            slot.InventoryKeyIndex >= 0 && slot.InventoryKeyIndex < GameSettings.CurrentConfig.InventoryKeyMap.Bindings.Length)
        {
            string keyLabel = GameSettings.CurrentConfig.InventoryKeyMap.Bindings[slot.InventoryKeyIndex].Name.Value;
            if (!string.IsNullOrEmpty(keyLabel))
            {
                GUIFont? keyFont = LegacySafeFontRenderer.ResolveReadyFont(keyLabel, GUIStyle.SmallFont, GUIStyle.Font);
                if (keyFont != null)
                {
                    Vector2 kPos = new Vector2(rect.X + 3, rect.Y + 1);
                    keyFont.DrawString(spriteBatch, keyLabel, kPos + Vector2.One, Color.Black * 0.85f);
                    keyFont.DrawString(spriteBatch, keyLabel, kPos, new Color(175, 192, 208, 175));
                }
            }
        }

        return true;
    }

    private static void DrawLegacySlotIconInside(SpriteBatch sb, Rectangle rect, InvSlotType type, bool hasItem)
    {
        if (inventoryIconsTex != null)
        {
            float iconScale = rect.Height / 44f;
            int alpha = hasItem ? 55 : 165;
            Color tint = new Color(215, 224, 232, alpha);

            if (type == InvSlotType.Headset)
            {
                sb.Draw(inventoryIconsTex, rect.Center.ToVector2(), new Rectangle(57, 0, 31, 32), tint, 0f, new Vector2(15.5f, 16f), iconScale, SpriteEffects.None, 0f);
                return;
            }
            if (type == InvSlotType.Card)
            {
                sb.Draw(inventoryIconsTex, rect.Center.ToVector2(), new Rectangle(62, 36, 22, 18), tint, 0f, new Vector2(11f, 9f), iconScale, SpriteEffects.None, 0f);
                return;
            }
            if (type == InvSlotType.LeftHand)
            {
                // Merged 2-handed slot (exact Legacy CharacterInventory.MergeSlots): draw BOTH hand icons side-by-side!
                if (rect.Width > rect.Height + 6)
                {
                    int sq = rect.Height;
                    Vector2 leftCenter = new Vector2(rect.X + sq * 0.5f, rect.Center.Y);
                    Vector2 rightCenter = new Vector2(rect.Right - sq * 0.5f, rect.Center.Y);
                    sb.Draw(inventoryIconsTex, leftCenter, new Rectangle(92, 41, 36, 40), tint, 0f, new Vector2(18f, 20f), iconScale, SpriteEffects.None, 0f);
                    sb.Draw(inventoryIconsTex, rightCenter, new Rectangle(92, 0, 36, 40), tint, 0f, new Vector2(18f, 20f), iconScale, SpriteEffects.None, 0f);
                    return;
                }
                sb.Draw(inventoryIconsTex, rect.Center.ToVector2(), new Rectangle(92, 41, 36, 40), tint, 0f, new Vector2(18f, 20f), iconScale, SpriteEffects.None, 0f);
                return;
            }
            if (type == InvSlotType.RightHand)
            {
                sb.Draw(inventoryIconsTex, rect.Center.ToVector2(), new Rectangle(92, 0, 36, 40), tint, 0f, new Vector2(18f, 20f), iconScale, SpriteEffects.None, 0f);
                return;
            }
        }

        // Bag slot: draw subtle desaturated bag silhouette ONLY when empty so modern Bag slot stays clear and cohesive
        if (type == InvSlotType.Bag && !hasItem && CharacterInventory.LimbSlotIcons.TryGetValue(InvSlotType.Bag, out Sprite? bagIcon))
        {
            float sc = (rect.Width * 0.72f) / Math.Max(1f, bagIcon.size.X);
            bagIcon.Draw(sb, rect.Center.ToVector2(), new Color(180, 192, 204, 120), bagIcon.size / 2f, 0f, sc);
        }
    }

    private static void DrawLegacySideBadge(SpriteBatch sb, Rectangle rect, Sprite? icon, bool isRight, LocalizedString tooltip, Color color, out bool mouseOn)
    {
        mouseOn = false;
        if (icon == null) { return; }
        float sz = Math.Max(14f, 18f * GUI.Scale);
        Vector2 pos = new Vector2(isRight ? rect.Right - sz * 0.35f : rect.X + sz * 0.35f, rect.Bottom - sz * 0.9f);
        mouseOn = Vector2.Distance(PlayerInput.MousePosition, pos) < sz * 0.55f;
        if (mouseOn)
        {
            InvSlotIconTooltipField?.SetValue(null, tooltip);
            color = Color.Lerp(color, Color.White, 0.45f);
        }
        icon.Draw(sb, pos, color, 0f, sz / Math.Max(1f, icon.size.X));
    }

    public static void Dispose()
    {
        RestoreInventoryLayoutGlobals();
        foreach (var (component, snapshot) in MedicalIconVisibility)
        {
            if (component.Visible == snapshot.Last) { component.Visible = snapshot.Previous; }
        }
        MedicalIconVisibility.Clear();
        try
        {
            if (GameMain.GameSession != null)
            {
                if (SessionCrewListBtnField?.GetValue(GameMain.GameSession) is GUIButton cb) { cb.Visible = true; }
                if (SessionCommandBtnField?.GetValue(GameMain.GameSession) is GUIButton cmd) { cmd.Visible = true; }
                if (SessionTabMenuBtnField?.GetValue(GameMain.GameSession) is GUIButton tab) { tab.Visible = true; }
                if (GameMain.GameSession.CrewManager != null)
                {
                    if (CrewAreaField?.GetValue(GameMain.GameSession.CrewManager) is GUIComponent ca) { ca.Visible = true; }
                    if (CrewListField?.GetValue(GameMain.GameSession.CrewManager) is GUIComponent cl) { cl.Visible = true; }
                    ChatBox? chat = GameMain.GameSession.CrewManager.ChatBox ?? GameMain.Client?.ChatBox;
                    if (chat != null) { RestoreVanillaChatBoxLayout(chat); }
                }
            }
            LegacyCrewCommanderUI.Dispose();
            if (Character.Controlled?.CharacterHealth != null)
            {
                if (HealthBarHolderField?.GetValue(Character.Controlled.CharacterHealth) is GUIComponent bh) { bh.Visible = true; }
                if (HealthAfflictionContainerField?.GetValue(Character.Controlled.CharacterHealth) is GUIComponent ac) { ac.Visible = true; }
            }
            RestoreAllHandSlotsToVanilla();
            Character.Controlled?.Inventory?.RefreshSlotPositions();
        }
        catch { }

        inventoryIconsTex?.Dispose(); inventoryIconsTex = null;
        statusIconsTex?.Dispose(); statusIconsTex = null;
        whitePixelTex?.Dispose(); whitePixelTex = null;
        texturesAttempted = false;
        crewListControls.Reset();
        LastCrewRows.Clear();
    }
}
