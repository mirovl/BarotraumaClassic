using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Barotrauma;
using Barotrauma.Items.Components;
using BarotraumaLegacyRestoration.UI;
using BarotraumaLegacyRestoration.Core;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace BarotraumaLegacyRestoration.HUD;

/// <summary>
/// Authentic Barotrauma Legacy Crew Commander overlay (modeled directly on BarotraumaLegacy/CrewCommander.cs)
/// integrated with 100% of Modern Barotrauma's OrderPrefab, multi-priority order slots, sub-options,
/// ship-item targeting (individual turrets, reactor, nav terminal, pumps), bot character switching,
/// emergency reports, and native Multiplayer OrderChatMessage synchronization via CrewManager.SetCharacterOrder.
///
/// Triggered by:
/// - Pressing C (InputType.CrewOrders) — replaces vanilla's overlapping crewArea slide-out completely;
/// - Clicking the circular segmented status/order ring on any row in Legacy's top-left Crew List.
/// Closed by pressing C, Escape, clicking Close, or clicking outside the command panel.
/// </summary>
internal static class LegacyCrewCommanderUI
{
    private enum FilterTab
    {
        All,
        Emergency,
        Operate,
        Maintenance,
        Power,
        Movement,
        Reports
    }

    private static readonly MethodInfo? SelectCharacterMethod =
        AccessTools.Method(typeof(CrewManager), "SelectCharacter", new[] { typeof(Character) });

    private static bool isOpen;
    private static readonly HashSet<Character> SelectedCrew = new();
    private static FilterTab activeTab = FilterTab.All;
    private static OrderPrefab? expandedOrder;
    private static Identifier selectedOption = Identifier.Empty;
    private static int crewScrollRow;
    private static int orderScrollRow;
    private static int optionOffset, targetOffset, optionMax, targetMax;
    private static Rectangle optionArea, targetArea;
    private static string statusMessage = string.Empty;
    private static double statusMessageUntil;
    private static Rectangle lastPanelRect;

    internal static bool IsOpen => isOpen;
    private static readonly LegacyPointerActions controls = new();
    private static GUIFrame? inputShield;
    private static Rectangle crewScrollArea, orderScrollArea;
    private static int crewScrollMax, orderScrollMax, layoutScale;
    private static Point layoutSize;
    private static double closedAt = double.NegativeInfinity;
    internal static bool BlocksWorld => isOpen || closedAt == Timing.TotalTime;

    internal static void AddInputShield()
    {
        if (!isOpen || GUI.Canvas == null) { return; }
        if (GUI.PauseMenuOpen || GUI.SettingsMenuOpen || GUIMessageBox.VisibleBox != null)
        {
            if (inputShield != null) { inputShield.Visible = false; inputShield.RemoveFromGUIUpdateList(); }
            controls.Cancel();
            return;
        }
        inputShield ??= new GUIFrame(new RectTransform(Vector2.One, GUI.Canvas), style: null,
            color: Color.Transparent) { CanBeFocused = true };
        inputShield.Visible = true;
        inputShield.AddToGUIUpdateList(order: 10);
    }

    public static void Init()
    {
        Close();
        SelectedCrew.Clear();
        activeTab = FilterTab.All;
        expandedOrder = null;
        selectedOption = Identifier.Empty;
        crewScrollRow = 0;
        orderScrollRow = 0;
        statusMessage = string.Empty;
        statusMessageUntil = 0.0;
    }

    public static void Dispose()
    {
        Init();
    }

    internal static void Close()
    {
        if (isOpen) { closedAt = Timing.TotalTime; }
        isOpen = false;
        controls.Reset();
        if (inputShield != null)
        {
            inputShield.Visible = false;
            inputShield.RemoveFromGUIUpdateList();
            inputShield.RectTransform.Parent = null;
            inputShield = null;
        }
        expandedOrder = null;
        selectedOption = Identifier.Empty;
    }

    internal static void Toggle(CrewManager? crewManager, bool playSound = false)
    {
        if (crewManager == null || !LegacyHUDWidgets.IsLegacyHudActive)
        {
            Close();
            return;
        }

        if (isOpen)
        {
            Close();
            if (playSound) { SoundPlayer.PlayUISound(GUISoundType.PopupMenu); }
            return;
        }

        if (!CrewManager.CanIssueOrders) { return; }

        isOpen = true;
        expandedOrder = null;
        selectedOption = Identifier.Empty;
        crewScrollRow = 0;
        orderScrollRow = 0;
        EnsureDefaultSelection(crewManager);
        if (playSound) { SoundPlayer.PlayUISound(GUISoundType.PopupMenu); }
    }

    internal static void OpenForCharacter(CrewManager? crewManager, Character? target)
    {
        if (crewManager == null || !LegacyHUDWidgets.IsLegacyHudActive || !CrewManager.CanIssueOrders)
        {
            return;
        }

        isOpen = true;
        expandedOrder = null;
        selectedOption = Identifier.Empty;
        SelectedCrew.Clear();
        if (target != null && !target.Removed && !target.IsDead)
        {
            SelectedCrew.Add(target);
        }
        else
        {
            EnsureDefaultSelection(crewManager);
        }
        SoundPlayer.PlayUISound(GUISoundType.PopupMenu);
    }

    private static void EnsureDefaultSelection(CrewManager crewManager)
    {
        SelectedCrew.RemoveWhere(c => c == null || c.Removed || c.IsDead);
        if (SelectedCrew.Count > 0) { return; }

        List<Character> alive = GetAliveCrew(crewManager);
        Character? firstBot = alive.FirstOrDefault(c => c != Character.Controlled);
        if (firstBot != null)
        {
            SelectedCrew.Add(firstBot);
        }
        else if (alive.Count > 0)
        {
            SelectedCrew.Add(alive[0]);
        }
    }

    internal static bool TryHandleEscapeKey()
    {
        if (!isOpen) { return false; }
        Close();
        if (GameMain.SoundManager != null)
        {
            SoundPlayer.PlayUISound(GUISoundType.PopupMenu);
        }
        return true;
    }

    internal static void Update(CrewManager? crewManager)
    {
        if (!isOpen) { return; }

        if (!LegacyHUDWidgets.IsLegacyHudActive ||
            crewManager == null ||
            GUI.DisableHUD ||
            GUI.PauseMenuOpen ||
            Screen.Selected != GameMain.GameScreen ||
            CharacterHUD.IsCampaignInterfaceOpen ||
            GameSession.IsTabMenuOpen ||
            !CrewManager.CanIssueOrders)
        {
            Close();
            return;
        }

        // NOTE (v0.9.11.1): Escape is consumed cleanly via Barotrauma's official PluginHandleEscapeKeyDelegate
        // (Plugin.OnHandleEscapeKey -> LegacyCrewCommanderUI.TryHandleEscapeKey) BEFORE GameMain.Update checks
        // GUI.TogglePauseMenu. NEVER mutate GUI.PreventPauseMenuToggle here — vanilla does not reset it per frame!

        // NOTE (v0.9.11): NEVER set Character.Controlled.FollowCursor = false here!
        // Modern Barotrauma initializes FollowCursor = true once and never resets it back to true,
        // so mutating FollowCursor permanently locks the player facing Direction.Right (breaking weapon turning).
        // LegacyCrewCommanderInputBlockPatch (GUI.InputBlockingMenuOpen = true) already cleanly suspends player controls.

        SelectedCrew.RemoveWhere(c => c == null || c.Removed || c.IsDead);
        UpdatePointer();
    }

    internal static void UpdatePointer()
    {
        if (!isOpen || GUIMessageBox.VisibleBox != null || GUI.SettingsMenuOpen || inputShield == null || GUI.MouseOn != inputShield ||
            layoutSize != new Point(GameMain.GraphicsWidth, GameMain.GraphicsHeight) || layoutScale != GUI.IntScale(100f))
        {
            controls.Cancel();
            return;
        }
        Point mouse = PlayerInput.MousePosition.ToPoint();
        int wheel = Math.Sign(PlayerInput.ScrollWheelSpeed);
        if (wheel != 0 && (optionArea.Contains(mouse) || targetArea.Contains(mouse)))
        {
            if (optionArea.Contains(mouse)) { optionOffset = Math.Clamp(optionOffset - wheel, 0, optionMax); }
            else { targetOffset = Math.Clamp(targetOffset - wheel, 0, targetMax); }
            controls.Reset();
            return;
        }
        if (wheel != 0 && (crewScrollArea.Contains(mouse) || orderScrollArea.Contains(mouse)))
        {
            if (crewScrollArea.Contains(mouse)) { crewScrollRow = Math.Clamp(crewScrollRow - wheel, 0, crewScrollMax); }
            else { orderScrollRow = Math.Clamp(orderScrollRow - wheel, 0, orderScrollMax); }
            controls.Reset();
            return;
        }
        if (!controls.Update(mouse, PlayerInput.PrimaryMouseButtonDown(), PlayerInput.PrimaryMouseButtonClicked()))
        {
            controls.Update(mouse, PlayerInput.SecondaryMouseButtonDown(), PlayerInput.SecondaryMouseButtonClicked(), right: true);
        }
    }

    internal static void DrawAndHandle(SpriteBatch spriteBatch, CrewManager? crewManager)
    {
        if (!isOpen || crewManager == null || !LegacyHUDWidgets.IsLegacyHudActive) { return; }
        if (GUI.DisableHUD || Screen.Selected != GameMain.GameScreen || CharacterHUD.IsCampaignInterfaceOpen)
        {
            Close();
            return;
        }

        int screenW = GameMain.GraphicsWidth;
        int screenH = GameMain.GraphicsHeight;

        // Exact BarotraumaLegacy/CrewCommander.cs:55 translucent dark backdrop
        GUI.DrawRectangle(spriteBatch, new Rectangle(0, 0, screenW, screenH), Color.Black * 0.64f, isFilled: true);

        int panelW = Math.Clamp((int)(screenW * 0.80f), Math.Min(screenW - 24, 780), 1140);
        int panelH = Math.Clamp((int)(screenH * 0.80f), Math.Min(screenH - 24, 520), 760);
        int panelX = (screenW - panelW) / 2;
        int panelY = (screenH - panelH) / 2;
        var panelRect = new Rectangle(panelX, panelY, panelW, panelH);
        lastPanelRect = panelRect;

        LegacyScreenLayoutManager.DrawLegacyNotchedFrame(spriteBatch, panelRect, alpha: 0.97f);

        int pad = Math.Max(14, GUI.IntScale(16f));
        int innerX = panelRect.X + pad;
        int innerW = panelRect.Width - pad * 2;
        int curY = panelRect.Y + pad;

        controls.BeginLayout();
        optionArea = targetArea = Rectangle.Empty;
        layoutSize = new Point(screenW, screenH);
        layoutScale = GUI.IntScale(100f);
        crewScrollArea = orderScrollArea = Rectangle.Empty;
        Point mouse = PlayerInput.MousePosition.ToPoint();

        // =====================================================================
        // HEADER BAR: Title + Quick Selection Controls
        // =====================================================================
        int headerH = Math.Max(28, GUI.IntScale(30f));
        string keyText = GameSettings.CurrentConfig.KeyMap.KeyBindText(InputType.CrewOrders).Value;
        string title = $"{TextManager.Get("Order").Fallback("Crew Orders").Value.ToUpperInvariant()}  [{keyText}]";
        GUIFont? titleFont = LegacySafeFontRenderer.ResolveReadyFont(title, GUIStyle.SubHeadingFont, GUIStyle.Font);
        GUIFont? smallFont = LegacySafeFontRenderer.ResolveReadyFont(title, GUIStyle.SmallFont, GUIStyle.Font);
        GUIFont? mainFont = LegacySafeFontRenderer.ResolveReadyFont(title, GUIStyle.Font, GUIStyle.SmallFont);

        if (titleFont != null)
        {
            titleFont.DrawString(spriteBatch, title, new Vector2(innerX + 2, curY + 2), new Color(185, 206, 224));
        }

        List<Character> crew = GetVisibleCrew(crewManager);
        List<Character> aliveBots = crew.Where(c => !c.IsDead && c != Character.Controlled).ToList();

        int qBtnH = Math.Max(22, GUI.IntScale(24f));
        int qBtnGap = 6;
        int qRight = innerX + innerW;

        // [Dismiss All] button
        int dismissW = Math.Max(108, GUI.IntScale(116f));
        var dismissAllRect = new Rectangle(qRight - dismissW, curY + 2, dismissW, qBtnH);
        qRight = dismissAllRect.X - qBtnGap;
        bool dismissAllHov = dismissAllRect.Contains(mouse);
        LegacyScreenLayoutManager.DrawLegacyButtonSurface(spriteBatch, dismissAllRect, dismissAllHov, false, alpha: 0.92f);
        GUI.DrawRectangle(spriteBatch, dismissAllRect, new Color(185, 65, 58, 165), isFilled: false, thickness: 1f);
        DrawCenteredText(spriteBatch, smallFont, TextManager.Get("OrderName.dismissed").Fallback("Dismiss").Value, dismissAllRect, dismissAllHov ? Color.White : new Color(230, 165, 160));
        controls.Add(dismissAllRect, "dismiss", () =>
        {
            DismissAllForSelected(crewManager);
        });

        // [Select All Bots] button
        int allBotsW = Math.Max(106, GUI.IntScale(114f));
        var allBotsRect = new Rectangle(qRight - allBotsW, curY + 2, allBotsW, qBtnH);
        qRight = allBotsRect.X - qBtnGap;
        bool allBotsHov = allBotsRect.Contains(mouse);
        bool allBotsSelected = aliveBots.Count > 0 && aliveBots.All(b => SelectedCrew.Contains(b));
        LegacyScreenLayoutManager.DrawLegacyButtonSurface(spriteBatch, allBotsRect, allBotsHov, allBotsSelected, alpha: 0.92f);
        DrawCenteredText(spriteBatch, smallFont, ClassicText.Get("crew.all", "All Crew"), allBotsRect, allBotsHov || allBotsSelected ? Color.White : new Color(185, 202, 216));
        controls.Add(allBotsRect, "all", () =>
        {
            SelectedCrew.Clear();
            foreach (Character bot in aliveBots.Count > 0 ? aliveBots : crew.Where(c => !c.IsDead))
            {
                SelectedCrew.Add(bot);
            }
            SoundPlayer.PlayUISound(GUISoundType.Select);
        });

        curY += headerH + 6;
        GUI.DrawLine(spriteBatch, new Vector2(innerX, curY), new Vector2(innerX + innerW, curY), new Color(78, 96, 114, 155), width: 1f);
        curY += 8;

        // =====================================================================
        // TOP ZONE: CREW CARDS (exact CrewCommander.cs:154-281 layout!)
        // =====================================================================
        int bottomReserve = Math.Max(42, GUI.IntScale(44f));
        int crewZoneH = Math.Clamp((int)(panelH * 0.34f), 156, 250);
        var crewZoneRect = new Rectangle(innerX, curY, innerW, crewZoneH);
        GUI.DrawRectangle(spriteBatch, crewZoneRect, new Color(8, 12, 16, 165), isFilled: true);
        GUI.DrawRectangle(spriteBatch, crewZoneRect, new Color(68, 86, 102, 140), isFilled: false, thickness: 1f);

        DrawCrewCards(spriteBatch, crewManager, crew, crewZoneRect, smallFont, mainFont, mouse);

        curY = crewZoneRect.Bottom + 10;

        // =====================================================================
        // CATEGORY FILTER BAR (integrates all modern OrderCategories + Reports!)
        // =====================================================================
        int tabH = Math.Max(24, GUI.IntScale(26f));
        DrawFilterTabs(spriteBatch, new Rectangle(innerX, curY, innerW, tabH), smallFont, mouse);
        curY += tabH + 8;

        // =====================================================================
        // MIDDLE/LOWER ZONE: ORDER GRID + INLINE SUB-OPTION / TARGET STRIP
        // =====================================================================
        int footerY = panelRect.Bottom - bottomReserve;
        int orderAreaTotalH = Math.Max(140, footerY - curY - 6);

        bool showSubStrip = expandedOrder != null;
        int subStripH = showSubStrip ? Math.Max(GUI.IntScale(88f), 36 + 2 * Math.Max(22, GUI.IntScale(24f))) : 0;
        int orderGridH = Math.Max(90, orderAreaTotalH - (showSubStrip ? subStripH + 8 : 0));

        var orderGridRect = new Rectangle(innerX, curY, innerW, orderGridH);
        GUI.DrawRectangle(spriteBatch, orderGridRect, new Color(8, 12, 16, 150), isFilled: true);
        GUI.DrawRectangle(spriteBatch, orderGridRect, new Color(68, 86, 102, 130), isFilled: false, thickness: 1f);

        List<OrderPrefab> filteredOrders = GetFilteredOrders(activeTab);
        DrawOrderGrid(spriteBatch, crewManager, filteredOrders, orderGridRect, smallFont, mouse);

        if (showSubStrip && expandedOrder != null)
        {
            var subRect = new Rectangle(innerX, orderGridRect.Bottom + 8, innerW, subStripH);
            DrawOrderOptionAndTargetStrip(spriteBatch, crewManager, expandedOrder, subRect, smallFont, mouse);
        }

        // =====================================================================
        // FOOTER BAR: Status feedback + Close button (CrewCommander.cs:58)
        // =====================================================================
        int closeW = Math.Max(104, GUI.IntScale(116f));
        int closeH = Math.Max(26, GUI.IntScale(28f));
        var closeRect = new Rectangle(panelRect.Center.X - closeW / 2, footerY + 6, closeW, closeH);
        bool closeHov = closeRect.Contains(mouse);
        LegacyScreenLayoutManager.DrawLegacyButtonSurface(spriteBatch, closeRect, closeHov, false, alpha: 0.95f);
        DrawCenteredText(spriteBatch, mainFont ?? smallFont, TextManager.Get("Close").Fallback("Close").Value, closeRect, closeHov ? Color.White : new Color(195, 210, 222));
        controls.Add(closeRect, "close", () =>
        {
            Close();
            SoundPlayer.PlayUISound(GUISoundType.PopupMenu);
        });

        if (smallFont != null)
        {
            string footerText = Timing.TotalTime < statusMessageUntil && !string.IsNullOrEmpty(statusMessage)
                ? statusMessage
                : BuildSelectionSummary();
            Color msgCol = Timing.TotalTime < statusMessageUntil ? new Color(130, 225, 160) : new Color(145, 168, 186);
            string clipped = TruncateText(smallFont, footerText, Math.Max(120, closeRect.X - innerX - 12));
            smallFont.DrawString(spriteBatch, clipped, new Vector2(innerX + 2, footerY + 12), msgCol);
        }
        controls.Add(new Rectangle(0, 0, screenW, panelY), "outside-top", Close);
        controls.Add(new Rectangle(0, panelRect.Bottom, screenW, screenH-panelRect.Bottom), "outside-bottom", Close);
        controls.Add(new Rectangle(0, panelY, panelX, panelH), "outside-left", Close);
        controls.Add(new Rectangle(panelRect.Right, panelY, screenW-panelRect.Right, panelH), "outside-right", Close);

    }

    private static void DrawCrewCards(
        SpriteBatch sb,
        CrewManager crewManager,
        List<Character> crew,
        Rectangle zone,
        GUIFont? smallFont,
        GUIFont? mainFont,
        Point mouse)
    {
        if (crew.Count == 0)
        {
            DrawCenteredText(sb, mainFont ?? smallFont, ClassicText.Get("crew.empty", "No crew available"), zone, new Color(135, 150, 165));
            return;
        }

        int pad = 8;
        int gap = 8;
        int cols = zone.Width >= 900 ? 4 : 3;
        int cardW = (zone.Width - pad * 2 - gap * (cols - 1)) / cols;
        int cardH = Math.Clamp((zone.Height - pad * 2 - gap) / 2, 76, 114);
        int visibleRows = Math.Max(1, (zone.Height - pad * 2 + gap) / (cardH + gap));
        int totalRows = (crew.Count + cols - 1) / cols;
        int maxScroll = Math.Max(0, totalRows - visibleRows);

        crewScrollArea = zone;
        crewScrollMax = maxScroll;
        crewScrollRow = Math.Clamp(crewScrollRow, 0, maxScroll);

        int startIdx = crewScrollRow * cols;
        int endIdx = Math.Min(crew.Count, startIdx + visibleRows * cols);

        for (int idx = startIdx; idx < endIdx; idx++)
        {
            Character c = crew[idx];
            int rel = idx - startIdx;
            int col = rel % cols;
            int row = rel / cols;
            var cardRect = new Rectangle(
                zone.X + pad + col * (cardW + gap),
                zone.Y + pad + row * (cardH + gap),
                cardW,
                cardH);

            bool isSelected = SelectedCrew.Contains(c);
            bool isControlled = c == Character.Controlled;
            bool hovered = cardRect.Contains(mouse);

            // Card background + Legacy CrewCommander gold/steel border
            Color bgCol = c.IsDead
                ? new Color(46, 16, 16, 185)
                : (isSelected ? new Color(28, 44, 58, 225) : (hovered ? new Color(24, 34, 44, 210) : new Color(15, 20, 26, 205)));
            GUI.DrawRectangle(sb, cardRect, bgCol, isFilled: true);

            Color borderCol = isSelected
                ? new Color(218, 182, 76, 245)
                : (isControlled ? new Color(115, 165, 205, 225) : new Color(82, 98, 114, 170));
            GUI.DrawRectangle(sb, cardRect, borderCol, isFilled: false, thickness: isSelected ? 2f : 1f);

            // Top row inside card: Legacy head portrait + Name/Job + optional SP Switch button
            int headerAreaH = Math.Min(42, cardH / 2 + 4);
            int portraitSz = Math.Max(26, Math.Min(34, headerAreaH - 6));
            Vector2 headCenter = new Vector2(cardRect.X + 6 + portraitSz * 0.5f, cardRect.Y + headerAreaH * 0.5f);
            c.Info?.DrawIcon(sb, headCenter, new Vector2(portraitSz, portraitSz), flip: false);

            // SP quick "Switch" button in top-right corner of bot cards
            int switchReserve = 0;
            Rectangle switchRect = Rectangle.Empty;
            bool canSwitch = !c.IsDead && !c.IsUnconscious && !isControlled && GameMain.NetworkMember == null && crewManager.AllowCharacterSwitch;
            if (canSwitch)
            {
                int swW = Math.Max(24, GUI.IntScale(24f));
                int swH = Math.Max(18, GUI.IntScale(19f));
                switchRect = new Rectangle(cardRect.Right - swW - 4, cardRect.Y + 4, swW, swH);
                switchReserve = swW + 8;
                bool swHov = switchRect.Contains(mouse);
                LegacyScreenLayoutManager.DrawLegacyButtonSurface(sb, switchRect, swHov, false, alpha: 0.9f);
                DrawCenteredText(sb, smallFont, ">", switchRect, swHov ? Color.White : new Color(175, 205, 225));
                if (swHov)
                {
                    GUIComponent.DrawToolTip(sb, TextManager.Get("inputtype.selectnextcharacter").Fallback("Take Control").Value, switchRect);
                }
                controls.Add(switchRect, ("switch", c), () =>
                {
                    SwitchToCharacter(crewManager, c);
                    Close();
                });
            }

            int textX = cardRect.X + 10 + portraitSz;
            int textMaxW = Math.Max(40, cardRect.Right - textX - 6 - switchReserve);
            if (smallFont != null)
            {
                string charName = TruncateText(smallFont, c.Info?.DisplayName ?? c.Name, textMaxW);
                Color nameCol = c.IsDead ? new Color(185, 110, 110) : (isControlled ? new Color(245, 220, 125) : Color.White);
                smallFont.DrawString(sb, charName, new Vector2(textX, cardRect.Y + 4), nameCol);

                string jobText = c.Info?.Job?.Name.Value ?? string.Empty;
                if (!string.IsNullOrEmpty(jobText))
                {
                    Color jobCol = c.Info?.Job?.Prefab?.UIColor ?? new Color(150, 172, 190);
                    string clippedJob = TruncateText(smallFont, jobText, textMaxW);
                    smallFont.DrawString(sb, clippedJob, new Vector2(textX, cardRect.Y + 19), Color.Lerp(jobCol, Color.White, 0.25f));
                }
            }

            // Thin vitality strip beneath card header
            float vitFrac = c.IsDead ? 0f : MathHelper.Clamp(c.Vitality / Math.Max(1f, c.MaxVitality), 0f, 1f);
            var vitBg = new Rectangle(cardRect.X + 4, cardRect.Y + headerAreaH - 3, cardRect.Width - 8, 3);
            GUI.DrawRectangle(sb, vitBg, Color.Black * 0.75f, isFilled: true);
            int vitW = (int)MathF.Round(vitBg.Width * vitFrac);
            if (vitW > 0)
            {
                Color vitCol = Color.Lerp(new Color(210, 42, 38), new Color(46, 185, 62), vitFrac);
                GUI.DrawRectangle(sb, new Rectangle(vitBg.X, vitBg.Y, vitW, vitBg.Height), vitCol, isFilled: true);
            }

            // Lower half of card: active orders with inline Priority ↑ & Dismiss × controls!
            int ordY = cardRect.Y + headerAreaH + 3;
            int ordZoneBottom = cardRect.Bottom - 3;


            IReadOnlyList<Order>? orders = c.Info?.CurrentOrders;
            if (orders != null && orders.Count > 0)
            {
                List<Order> sorted = orders
                    .Where(o => o != null && !o.IsDismissal)
                    .OrderByDescending(o => o.ManualPriority)
                    .Take(3)
                    .ToList();

                int rowH = Math.Max(16, (ordZoneBottom - ordY) / Math.Max(1, Math.Min(3, sorted.Count)));
                rowH = Math.Min(rowH, 20);

                for (int oi = 0; oi < sorted.Count && ordY + 14 <= ordZoneBottom; oi++)
                {
                    Order ord = sorted[oi];
                    var ordRow = new Rectangle(cardRect.X + 4, ordY, cardRect.Width - 8, rowH);
                    GUI.DrawRectangle(sb, ordRow, new Color(22, 30, 38, 175), isFilled: true);

                    // Order icon
                    int icoSz = Math.Max(12, rowH - 3);
                    if (ord.SymbolSprite != null)
                    {
                        float sc = icoSz / Math.Max(1f, Math.Max(ord.SymbolSprite.size.X, ord.SymbolSprite.size.Y));
                        ord.SymbolSprite.Draw(sb, new Vector2(ordRow.X + icoSz * 0.5f + 2, ordRow.Center.Y), ord.Color, ord.SymbolSprite.Origin, 0f, sc);
                    }

                    // Dismiss [x] button on right
                    int xBtnW = 16;
                    var xRect = new Rectangle(ordRow.Right - xBtnW - 1, ordRow.Y + 1, xBtnW, ordRow.Height - 2);
                    bool xHov = xRect.Contains(mouse);
                    GUI.DrawRectangle(sb, xRect, xHov ? new Color(185, 55, 50, 230) : new Color(90, 35, 35, 165), isFilled: true);
                    DrawCenteredText(sb, smallFont, "x", xRect, Color.White);
                    controls.Add(xRect, ("dismiss", c, ord), () =>
                    {
                        DismissSingleOrder(crewManager, c, ord);
                    });

                    // Priority bump [^] button next to [x] when multiple orders exist
                    int upReserve = xBtnW + 4;
                    if (oi > 0)
                    {
                        var upRect = new Rectangle(xRect.X - xBtnW - 2, ordRow.Y + 1, xBtnW, ordRow.Height - 2);
                        upReserve += xBtnW + 2;
                        bool upHov = upRect.Contains(mouse);
                        GUI.DrawRectangle(sb, upRect, upHov ? new Color(70, 125, 165, 225) : new Color(40, 58, 74, 165), isFilled: true);
                        DrawCenteredText(sb, smallFont, "^", upRect, Color.White);
                        controls.Add(upRect, ("promote", c, ord), () =>
                        {
                            PromoteOrderPriority(crewManager, c, ord);
                        });
                    }

                    if (smallFont != null)
                    {
                        string label = FormatActiveOrderLabel(ord);
                        int lblX = ordRow.X + icoSz + 6;
                        int lblMaxW = Math.Max(20, ordRow.Right - lblX - upReserve);
                        smallFont.DrawString(sb, TruncateText(smallFont, label, lblMaxW), new Vector2(lblX, ordRow.Y + 1), new Color(205, 220, 232));
                    }

                    ordY += rowH + 2;
                }
            }
            else if (smallFont != null && ordY + 14 <= ordZoneBottom)
            {
                string idleTxt = c.IsDead ? TextManager.Get("Dead").Fallback("Dead").Value : ClassicText.Get("crew.idle", "No active orders");
                smallFont.DrawString(sb, TruncateText(smallFont, idleTxt, cardRect.Width - 14), new Vector2(cardRect.X + 8, ordY + 2), new Color(115, 130, 145));
            }

            // Clicking card toggles crew selection (Shift+Click / normal click toggles cleanly for multi-select; right-click selects ONLY this character)
            if (!c.IsDead)
            {
                controls.Add(cardRect, c, () =>
                {
                    if (!SelectedCrew.Remove(c)) { SelectedCrew.Add(c); }
                    SoundPlayer.PlayUISound(GUISoundType.Select);
                });
                controls.Add(cardRect, c, () =>
                {
                    SelectedCrew.Clear();
                    SelectedCrew.Add(c);
                    SoundPlayer.PlayUISound(GUISoundType.Select);
                }, right: true);
            }
        }
    }

    private static void DrawFilterTabs(SpriteBatch sb, Rectangle bar, GUIFont? font, Point mouse)
    {
        (FilterTab Tab, string Label)[] tabs =
        {
            (FilterTab.All, TextManager.Get("All").Fallback("All").Value),
            (FilterTab.Emergency, TextManager.Get("OrderCategory.Emergency").Fallback("Emergency").Value),
            (FilterTab.Operate, TextManager.Get("OrderCategory.Operate").Fallback("Operate").Value),
            (FilterTab.Maintenance, TextManager.Get("OrderCategory.Maintenance").Fallback("Maintenance").Value),
            (FilterTab.Power, TextManager.Get("OrderCategory.Power").Fallback("Power").Value),
            (FilterTab.Movement, TextManager.Get("OrderCategory.Movement").Fallback("Movement").Value),
            (FilterTab.Reports, TextManager.Get("OrderCategory.Report").Fallback("Reports").Value)
        };

        int gap = 5;
        int tabW = (bar.Width - gap * (tabs.Length - 1)) / tabs.Length;
        for (int i = 0; i < tabs.Length; i++)
        {
            var r = new Rectangle(bar.X + i * (tabW + gap), bar.Y, tabW, bar.Height);
            bool selected = activeTab == tabs[i].Tab;
            bool hovered = r.Contains(mouse);
            LegacyScreenLayoutManager.DrawLegacyButtonSurface(sb, r, hovered, selected, alpha: 0.94f);
            if (selected)
            {
                GUI.DrawRectangle(sb, r, new Color(155, 195, 225, 225), isFilled: false, thickness: 1f);
            }
            DrawCenteredText(sb, font, TruncateText(font, tabs[i].Label, tabW - 8), r, selected || hovered ? Color.White : new Color(175, 192, 206));
            var tab = tabs[i].Tab;
            controls.Add(r, tab, () =>
            {
                activeTab = tab;
                orderScrollRow = 0;
                expandedOrder = null;
                selectedOption = Identifier.Empty;
                SoundPlayer.PlayUISound(GUISoundType.Select);
            });
        }
    }

    private static void DrawOrderGrid(
        SpriteBatch sb,
        CrewManager crewManager,
        List<OrderPrefab> orders,
        Rectangle area,
        GUIFont? smallFont,
        Point mouse)
    {
        if (orders.Count == 0)
        {
            DrawCenteredText(sb, smallFont, ClassicText.Get("crew.categoryempty", "No orders in this category"), area, new Color(135, 150, 165));
            return;
        }

        int pad = 8;
        int gap = 8;
        int minTileW = Math.Max(118, GUI.IntScale(128f));
        int cols = Math.Max(3, (area.Width - pad * 2 + gap) / (minTileW + gap));
        int tileW = (area.Width - pad * 2 - gap * (cols - 1)) / cols;
        int tileH = Math.Max(68, GUI.IntScale(74f));
        int visibleRows = Math.Max(1, (area.Height - pad * 2 + gap) / (tileH + gap));
        int totalRows = (orders.Count + cols - 1) / cols;
        int maxScroll = Math.Max(0, totalRows - visibleRows);

        orderScrollArea = area;
        orderScrollMax = maxScroll;
        orderScrollRow = Math.Clamp(orderScrollRow, 0, maxScroll);

        int startIdx = orderScrollRow * cols;
        int endIdx = Math.Min(orders.Count, startIdx + visibleRows * cols);

        for (int idx = startIdx; idx < endIdx; idx++)
        {
            OrderPrefab prefab = orders[idx];
            int rel = idx - startIdx;
            int col = rel % cols;
            int row = rel / cols;
            var tileRect = new Rectangle(
                area.X + pad + col * (tileW + gap),
                area.Y + pad + row * (tileH + gap),
                tileW,
                tileH);

            bool isExpanded = expandedOrder == prefab;
            bool hovered = tileRect.Contains(mouse);

            // Exact CrewCommander.cs:109-126 aesthetic: crisp icon above metallic order button!
            GUI.DrawRectangle(sb, tileRect, isExpanded ? new Color(28, 44, 58, 220) : new Color(14, 19, 25, 190), isFilled: true);
            GUI.DrawRectangle(sb, tileRect, isExpanded ? new Color(218, 182, 76, 235) : (hovered ? new Color(135, 168, 195, 220) : new Color(68, 84, 98, 145)), isFilled: false, thickness: isExpanded ? 2f : 1f);

            int btnH = Math.Max(22, GUI.IntScale(24f));
            var iconArea = new Rectangle(tileRect.X, tileRect.Y + 4, tileRect.Width, tileRect.Height - btnH - 8);
            var btnRect = new Rectangle(tileRect.X + 4, tileRect.Bottom - btnH - 3, tileRect.Width - 8, btnH);

            if (prefab.SymbolSprite != null)
            {
                float maxIco = Math.Max(22f, Math.Min(iconArea.Height, 40f));
                float sc = maxIco / Math.Max(1f, Math.Max(prefab.SymbolSprite.size.X, prefab.SymbolSprite.size.Y));
                Color icoCol = hovered || isExpanded ? Color.Lerp(prefab.Color, Color.White, 0.25f) : prefab.Color;
                prefab.SymbolSprite.Draw(sb, iconArea.Center.ToVector2(), icoCol, prefab.SymbolSprite.Origin, 0f, sc);
            }

            LegacyScreenLayoutManager.DrawLegacyButtonSurface(sb, btnRect, hovered, isExpanded, alpha: 0.94f);
            string name = prefab.Name.Value;
            DrawCenteredText(sb, smallFont, TruncateText(smallFont, name, btnRect.Width - 6), btnRect, hovered || isExpanded ? Color.White : new Color(190, 206, 218));

            if (hovered && smallFont != null)
            {
                bool hasOpts = prefab.Options.Length > 0;
                string tip = hasOpts ? $"{name} ({prefab.Options.Length})" : name;
                GUIComponent.DrawToolTip(sb, tip, tileRect);
            }

            controls.Add(tileRect, prefab, () =>
            {
                HandleOrderTileClick(crewManager, prefab);
            });
        }
    }

    private static void HandleOrderTileClick(CrewManager crewManager, OrderPrefab prefab)
    {
        if (prefab.TargetAllCharacters || prefab.IsReport)
        {
            IssueOrderToSelected(crewManager, prefab, Identifier.Empty, targetItem: null);
            expandedOrder = null;
            return;
        }

        List<Item> matchingItems = GetOrderTargetItems(prefab, Identifier.Empty);
        bool hasMultipleOptions = prefab.Options.Length > 0;
        bool hasMultipleTargets = matchingItems.Count > 1 || (prefab.MustSetTarget && matchingItems.Count > 0);

        if (hasMultipleOptions || hasMultipleTargets)
        {
            expandedOrder = prefab;
            optionOffset = targetOffset = 0;
            selectedOption = prefab.Options.Length > 0 ? prefab.Options[0] : Identifier.Empty;
            SoundPlayer.PlayUISound(GUISoundType.Select);
            return;
        }

        Item? singleTarget = matchingItems.Count == 1 ? matchingItems[0] : null;
        IssueOrderToSelected(crewManager, prefab, Identifier.Empty, singleTarget);
        expandedOrder = null;
    }

    private static void DrawOrderOptionAndTargetStrip(
        SpriteBatch sb,
        CrewManager crewManager,
        OrderPrefab prefab,
        Rectangle rect,
        GUIFont? smallFont,
        Point mouse)
    {
        GUI.DrawRectangle(sb, rect, new Color(14, 21, 28, 232), isFilled: true);
        GUI.DrawRectangle(sb, rect, new Color(145, 178, 205, 195), isFilled: false, thickness: 1f);

        int pad = 8;
        int curY = rect.Y + 6;
        int innerW = rect.Width - pad * 2;
        int x = rect.X + pad;

        if (smallFont != null)
        {
            string hdr = $"{prefab.Name.Value}:";
            smallFont.DrawString(sb, hdr, new Vector2(x, curY), new Color(220, 200, 125));
        }

        // Row 1: Sub-options (if any)
        curY += 19;
        int btnH = Math.Max(22, GUI.IntScale(24f));
        List<Item> targets = GetOrderTargetItems(prefab, selectedOption);

        if (prefab.Options.Length > 0)
        {
            int bx = x;
            int gap = 6;
            optionMax = prefab.Options.Length - 1;
            optionOffset = Math.Clamp(optionOffset, 0, optionMax);
            optionArea = new Rectangle(x, curY, innerW, btnH);
            for (int i = optionOffset; i < prefab.Options.Length; i++)
            {
                Identifier opt = prefab.Options[i];
                string optName = prefab.OptionNames.TryGetValue(opt, out LocalizedString? optLoc) && optLoc != null ? optLoc.Value : opt.Value;
                int bw = Math.Clamp((smallFont != null ? (int)smallFont.MeasureString(optName).X : 80) + 22, 84, 210);
                if (bx + bw > rect.Right - pad) { break; }

                var r = new Rectangle(bx, curY, bw, btnH);
                bool sel = selectedOption == opt;
                bool hov = r.Contains(mouse);
                LegacyScreenLayoutManager.DrawLegacyButtonSurface(sb, r, hov, sel, alpha: 0.95f);
                DrawCenteredText(sb, smallFont, TruncateText(smallFont, optName, bw - 8), r, sel || hov ? Color.White : new Color(185, 205, 220));

                controls.Add(r, (prefab, opt), () =>
                {
                    selectedOption = opt;
                    targetOffset = 0;
                    List<Item> optTargets = GetOrderTargetItems(prefab, opt);
                    if (optTargets.Count <= 1 && !prefab.MustSetTarget)
                    {
                        IssueOrderToSelected(crewManager, prefab, opt, optTargets.FirstOrDefault());
                        expandedOrder = null;
                    }
                    else
                    {
                        SoundPlayer.PlayUISound(GUISoundType.Select);
                    }
                });
                bx += bw + gap;
            }
            curY += btnH + 6;
        }

        // Row 2: Target items (exact Legacy CrewCommander.cs:85-96 per-item buttons: e.g. Coilgun #1, Coilgun #2, Reactor, Nav!)
        if (targets.Count > 0 && curY + btnH <= rect.Bottom - 2)
        {
            int bx = x;
            int gap = 6;

            // Optional [Any] button when order can be generalized
            if (prefab.CanBeGeneralized || !prefab.MustSetTarget)
            {
                string anyLbl = TextManager.Get("Any").Fallback("Any").Value;
                int anyW = Math.Max(66, (smallFont != null ? (int)smallFont.MeasureString(anyLbl).X : 45) + 18);
                var anyR = new Rectangle(bx, curY, anyW, btnH);
                bool anyHov = anyR.Contains(mouse);
                LegacyScreenLayoutManager.DrawLegacyButtonSurface(sb, anyR, anyHov, false, alpha: 0.95f);
                DrawCenteredText(sb, smallFont, anyLbl, anyR, anyHov ? Color.White : new Color(175, 215, 195));
                controls.Add(anyR, (prefab, "any"), () =>
                {
                    IssueOrderToSelected(crewManager, prefab, selectedOption, targetItem: null);
                    expandedOrder = null;
                });
                bx += anyW + gap;
            }

            targetMax = targets.Count - 1;
            targetOffset = Math.Clamp(targetOffset, 0, targetMax);
            targetArea = new Rectangle(x, curY, innerW, btnH);
            for (int i = targetOffset; i < targets.Count; i++)
            {
                Item it = targets[i];
                string itemLabel = FormatTargetItemLabel(it, i, targets.Count);
                int bw = Math.Clamp((smallFont != null ? (int)smallFont.MeasureString(itemLabel).X : 90) + 18, 86, 200);
                if (bx + bw > rect.Right - pad) { break; }

                var r = new Rectangle(bx, curY, bw, btnH);
                bool hov = r.Contains(mouse);
                LegacyScreenLayoutManager.DrawLegacyButtonSurface(sb, r, hov, false, alpha: 0.95f);
                DrawCenteredText(sb, smallFont, TruncateText(smallFont, itemLabel, bw - 8), r, hov ? Color.White : new Color(195, 212, 224));

                controls.Add(r, (prefab, it), () =>
                {
                    IssueOrderToSelected(crewManager, prefab, selectedOption, targetItem: it);
                    expandedOrder = null;
                });
                bx += bw + gap;
            }
        }
    }

    internal static void IssueOrderToSelected(CrewManager crewManager, OrderPrefab prefab, Identifier option, Item? targetItem)
    {
        if (crewManager == null || prefab == null) { return; }

        Character? giver = Character.Controlled;

        if (prefab.TargetAllCharacters || prefab.IsReport)
        {
            Entity? reportTarget = prefab.IsReport ? (Entity?)giver?.CurrentHull : targetItem;
            Order reportOrder = new Order(prefab, option, reportTarget, null, giver)
                .WithManualPriority(CharacterInfo.HighestManualOrderPriority)
                .WithOrderGiver(giver);
            crewManager.SetCharacterOrder(null, reportOrder, isNewOrder: true);
            SetStatus($"{prefab.Name.Value} -> {TextManager.Get("Crew").Fallback("Crew").Value}");
            SoundPlayer.PlayUISound(GUISoundType.ConfirmTransaction);
            return;
        }

        EnsureDefaultSelection(crewManager);
        List<Character> recipients = SelectedCrew.Where(c => c != null && !c.Removed && !c.IsDead).ToList();
        if (recipients.Count == 0)
        {
            SetStatus(ClassicText.Get("crew.select", "Select at least one crew member"));
            SoundPlayer.PlayUISound(GUISoundType.PickItemFail);
            return;
        }

        foreach (Character targetChar in recipients)
        {
            Order order = CreateOrderInstance(prefab, option, targetItem, giver);
            int priority = targetChar.Info?.GetManualOrderPriority(order) ?? CharacterInfo.HighestManualOrderPriority;
            order = order.WithManualPriority(priority).WithOrderGiver(giver);
            crewManager.SetCharacterOrder(targetChar, order, isNewOrder: true);
        }

        string optSuffix = !option.IsEmpty ? $" ({prefab.GetOptionName(option).Value})" : string.Empty;
        string itemSuffix = targetItem != null ? $" [{targetItem.Name}]" : string.Empty;
        string who = recipients.Count == 1 ? (recipients[0].Info?.DisplayName ?? recipients[0].Name) : ClassicText.Format("crew.count", "{0} crew", recipients.Count);
        SetStatus($"{prefab.Name.Value}{optSuffix}{itemSuffix} -> {who}");
        SoundPlayer.PlayUISound(GUISoundType.ConfirmTransaction);
    }

    private static Order CreateOrderInstance(OrderPrefab prefab, Identifier option, Item? targetItem, Character? giver)
    {
        if (prefab.TargetType == OrderPrefab.OrderTargetType.Position && giver != null)
        {
            return new Order(prefab, option, new OrderTarget(giver.WorldPosition, giver.CurrentHull), giver);
        }

        if (prefab.Identifier == "follow" && giver != null)
        {
            return new Order(prefab, option, giver, null, giver);
        }

        if (targetItem != null)
        {
            prefab.TryGetTargetItemComponent(targetItem, out ItemComponent? ic);
            return new Order(prefab, option, targetItem, ic, giver);
        }

        return new Order(prefab, option, (Entity?)null, (ItemComponent?)null, giver);
    }

    private static void DismissSingleOrder(CrewManager crewManager, Character targetChar, Order order)
    {
        try
        {
            if (order.IsDismissal) { return; }
            Order dismissal = order.GetDismissal().WithOrderGiver(Character.Controlled);
            crewManager.SetCharacterOrder(targetChar, dismissal, isNewOrder: true);
            SetStatus(ClassicText.Format("crew.dismiss", "Dismissed {0} ({1})", order.Name.Value, targetChar.Info?.DisplayName ?? targetChar.Name));
            SoundPlayer.PlayUISound(GUISoundType.Select);
        }
        catch (Exception ex) { LegacyLogger.Warning($"Crew order dismiss failed: {ex.Message}"); }
    }

    private static void PromoteOrderPriority(CrewManager crewManager, Character targetChar, Order order)
    {
        try
        {
            Order promoted = order.WithManualPriority(CharacterInfo.HighestManualOrderPriority).WithOrderGiver(Character.Controlled);
            crewManager.SetCharacterOrder(targetChar, promoted, isNewOrder: false);
            SetStatus(ClassicText.Format("crew.promote", "Priority #1: {0} ({1})", order.Name.Value, targetChar.Info?.DisplayName ?? targetChar.Name));
            SoundPlayer.PlayUISound(GUISoundType.Select);
        }
        catch (Exception ex) { LegacyLogger.Warning($"Crew order promote failed: {ex.Message}"); }
    }

    private static void DismissAllForSelected(CrewManager crewManager)
    {
        EnsureDefaultSelection(crewManager);
        int dismissed = 0;
        foreach (Character c in SelectedCrew.Where(ch => ch != null && !ch.Removed && !ch.IsDead).ToList())
        {
            List<Order>? active = c.Info?.CurrentOrders?.Where(o => o != null && !o.IsDismissal).ToList();
            if (active == null || active.Count == 0) { continue; }
            foreach (Order ord in active)
            {
                try
                {
                    crewManager.SetCharacterOrder(c, ord.GetDismissal().WithOrderGiver(Character.Controlled), isNewOrder: true);
                    dismissed++;
                }
                catch (Exception ex) { LegacyLogger.Warning($"Crew order dismiss selected failed: {ex.Message}"); }
            }
        }
        SetStatus(dismissed > 0 ? ClassicText.Format("crew.dismisscount", "Dismissed {0} active order(s)", dismissed) : ClassicText.Get("crew.nodismiss", "No active orders to dismiss"));
        SoundPlayer.PlayUISound(GUISoundType.Select);
    }

    private static void SwitchToCharacter(CrewManager crewManager, Character target)
    {
        try
        {
            if (SelectCharacterMethod != null)
            {
                SelectCharacterMethod.Invoke(crewManager, new object[] { target });
            }
            else
            {
                Character.Controlled = target;
            }
        }
        catch
        {
            Character.Controlled = target;
        }
    }

    private static List<Character> GetVisibleCrew(CrewManager crewManager)
    {
        CharacterTeamType myTeam = Character.Controlled?.TeamID ?? GameMain.Client?.MyClient?.TeamID ?? CharacterTeamType.Team1;
        return crewManager.GetCharacters()
            .Where(c => c != null && !c.Removed && c.Info != null && (c.TeamID == myTeam || c.TeamID == CharacterTeamType.FriendlyNPC))
            .ToList();
    }

    private static List<Character> GetAliveCrew(CrewManager crewManager)
    {
        return GetVisibleCrew(crewManager).Where(c => !c.IsDead).ToList();
    }

    private static List<OrderPrefab> GetFilteredOrders(FilterTab tab)
    {
        var result = new List<OrderPrefab>();
        foreach (OrderPrefab prefab in OrderPrefab.Prefabs)
        {
            if (prefab == null || prefab.Hidden || prefab.IsDismissal || prefab.IsIgnoreOrder || prefab.IsDeconstructOrder)
            {
                continue;
            }
            if (prefab.TraitorModeOnly)
            {
                continue;
            }

            if (tab == FilterTab.Reports)
            {
                if (!prefab.IsReport) { continue; }
            }
            else
            {
                if (prefab.IsReport) { continue; }
                if (tab != FilterTab.All)
                {
                    OrderCategory? wanted = tab switch
                    {
                        FilterTab.Emergency => OrderCategory.Emergency,
                        FilterTab.Operate => OrderCategory.Operate,
                        FilterTab.Maintenance => OrderCategory.Maintenance,
                        FilterTab.Power => OrderCategory.Power,
                        FilterTab.Movement => OrderCategory.Movement,
                        _ => null
                    };
                    if (wanted.HasValue && prefab.Category != wanted.Value)
                    {
                        continue;
                    }
                }
            }
            result.Add(prefab);
        }
        return result;
    }

    private static List<Item> GetOrderTargetItems(OrderPrefab prefab, Identifier option)
    {
        try
        {
            if (prefab.ItemComponentType == null && !prefab.TargetItems.Any() && !prefab.RequireItems.Any())
            {
                return new List<Item>();
            }
            return prefab.GetMatchingItems(mustBelongToPlayerSub: true, orderOption: option)
                .Where(it => it != null && !it.Removed)
                .Distinct()
                .Take(8)
                .ToList();
        }
        catch
        {
            return new List<Item>();
        }
    }

    private static string FormatTargetItemLabel(Item item, int index, int total)
    {
        string baseName = item.Name;
        string? room = item.CurrentHull?.DisplayName?.Value;
        if (!string.IsNullOrEmpty(room) && total > 1)
        {
            return $"{baseName} ({room})";
        }
        return total > 1 ? $"{baseName} #{index + 1}" : baseName;
    }

    private static string FormatActiveOrderLabel(Order order)
    {
        string name = order.Name.Value;
        if (!order.Option.IsEmpty)
        {
            string opt = order.GetOptionName(order.Option).Value;
            if (!string.IsNullOrEmpty(opt) && !string.Equals(opt, name, StringComparison.OrdinalIgnoreCase))
            {
                name = $"{name}: {opt}";
            }
        }
        if (order.TargetEntity is Item it && !string.IsNullOrEmpty(it.Name))
        {
            name = $"{name} [{it.Name}]";
        }
        return name;
    }

    private static string BuildSelectionSummary()
    {
        int count = SelectedCrew.Count(c => c != null && !c.Removed && !c.IsDead);
        if (count == 0) { return ClassicText.Get("crew.choose", "Click crew cards to select recipients, then choose an order."); }
        if (count == 1)
        {
            Character c = SelectedCrew.First(ch => ch != null && !ch.Removed && !ch.IsDead);
            return ClassicText.Format("crew.single", "Selected: {0}  (Click more cards for multi-select)", c.Info?.DisplayName ?? c.Name);
        }
        return ClassicText.Format("crew.multiple", "Selected: {0} crew members", count);
    }

    private static void SetStatus(string msg)
    {
        statusMessage = msg;
        statusMessageUntil = Timing.TotalTime + 4.5;
    }

    private static void DrawCenteredText(SpriteBatch sb, GUIFont? font, string text, Rectangle rect, Color color)
    {
        if (font == null || string.IsNullOrEmpty(text)) { return; }
        Vector2 sz = font.MeasureString(text);
        font.DrawString(sb, text, new Vector2(rect.Center.X - sz.X * 0.5f, rect.Center.Y - sz.Y * 0.5f), color);
    }

    private static string TruncateText(GUIFont? font, string text, int maxWidth)
    {
        if (font == null || string.IsNullOrEmpty(text) || maxWidth <= 10) { return text; }
        if (font.MeasureString(text).X <= maxWidth) { return text; }
        int len = text.Length;
        while (len > 2 && font.MeasureString(text.Substring(0, len) + "...").X > maxWidth)
        {
            len--;
        }
        return text.Substring(0, len) + "...";
    }
}
