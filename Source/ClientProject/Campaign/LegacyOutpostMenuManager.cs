using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Barotrauma;
using BarotraumaLegacyRestoration.Configuration;
using BarotraumaLegacyRestoration.Core;
using BarotraumaLegacyRestoration.UI;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace BarotraumaLegacyRestoration.Campaign;

/// <summary>
/// Restores Barotrauma Legacy's unified station/outpost menu workflow while preserving 100% of
/// modern physical outposts, NPCs, quests, events, DLC, economy, reputation, pricing, and MP sync:
/// - Inside CampaignUI: attaches a sleek Legacy steel-blue outpost hub top bar (Map & Missions,
///   Stores with live multi-merchant selector, Crew Hiring, Upgrades & Repairs, Submarines, Medical Clinic,
///   Credits, and an "Explore Outpost" button to walk around the physical station freely).
/// - All service tabs delegate directly to CampaignMode.ShowNPCMenuInteraction(liveNpc, Character.Controlled, tab)
///   and CampaignUI.SelectTab — ZERO duplicated economy/store/crew/mission logic!
/// - Outside CampaignUI while docked at an outpost: shows a crisp Legacy "Outpost Menu" quick-access button
///   at top-center HUD (plus optional one-time auto-open on outpost arrival in SP so Legacy rhythm feels instant).
/// - Fully controlled by the `LegacyOutpostMenu` setting (enabled by default, cleanly removable on toggle-off).
/// </summary>
internal static class LegacyOutpostMenuManager
{
    private const string DrawUIHookId = "BarotraumaLegacyRestoration.OutpostMenu.DrawUI";
    private const string SelectTabHookId = "BarotraumaLegacyRestoration.OutpostMenu.SelectTab";

    private static readonly FieldInfo? CampaignUIContainerField = AccessTools.Field(typeof(CampaignMode), "campaignUIContainer");

    private static WeakReference<CampaignUI>? trackedCampaignUI;
    private static GUICustomComponent? stationBackdrop;
    private static GUIFrame? topNavBar;
    private static GUIFrame? merchantSubBar;
    private static GUITextBlock? locationHeaderText;
    private static GUITextBlock? creditsText;
    private static GUITextBlock? physicalNpcsText;
    private static readonly Dictionary<CampaignMode.InteractionType, GUIButton> TabButtons = new();
    private static readonly List<(GUIButton Button, Character Merchant)> MerchantButtons = new();

    // Quick-open HUD button shown while physically on an outpost (and CampaignUI is closed)
    private static GUIFrame? hudLaunchBar;
    private static GUIButton? hudLaunchButton;
    private static GUITextBlock? hudLaunchSubtitle;
    private static Level? lastAutoOpenedOutpostLevel;
    private static float outpostArrivalTimer;
    private static float refreshNpcTimer;
    private static Character? lastSelectedMerchant;

    // Legacy cold steel-blue palette matching Legacy CampaignUI
    private static readonly Color BarBg = new(10, 16, 24, 238);
    private static readonly Color BarBorder = new(96, 126, 152, 225);
    private static readonly Color TabBg = new(18, 28, 40, 225);
    private static readonly Color TabHoverBg = new(36, 56, 78, 242);
    private static readonly Color TabSelectedBg = new(48, 78, 108, 250);
    private static readonly Color TabDisabledBg = new(12, 16, 22, 165);
    private static readonly Color AccentBlue = new(165, 214, 248, 255);
    private static readonly Color TextNormal = new(190, 210, 228, 255);
    private static readonly Color TextBright = new(240, 248, 255, 255);
    private static readonly Color TextDisabled = new(96, 110, 124, 175);

    private static readonly (CampaignMode.InteractionType Tab, string TextKey, string Fallback)[] OutpostTabs =
    {
        (CampaignMode.InteractionType.Map,           "legacyrestoration.outpost.tab.map",     "Map & Missions"),
        (CampaignMode.InteractionType.Store,         "legacyrestoration.outpost.tab.store",   "Store"),
        (CampaignMode.InteractionType.Crew,          "legacyrestoration.outpost.tab.crew",    "Crew"),
        (CampaignMode.InteractionType.Upgrade,       "legacyrestoration.outpost.tab.upgrade", "Upgrades & Repair"),
        (CampaignMode.InteractionType.PurchaseSub,   "legacyrestoration.outpost.tab.subs",    "Submarines"),
        (CampaignMode.InteractionType.MedicalClinic, "legacyrestoration.outpost.tab.medical", "Medical"),
    };

    public static void Init()
    {
        Services.HookService.RegisterHook<PluginCampaignDrawUIDelegate>(OnCampaignDrawUI);
        Services.HookService.RegisterHook<PluginCampaignSelectTabDelegate>(OnCampaignSelectTab);
        Services.HookService.RegisterHook<PluginOnPostUpdateDelegate>(OnPostUpdate);
        lastAutoOpenedOutpostLevel = null;
        outpostArrivalTimer = 0f;
        refreshNpcTimer = 0f;
        lastSelectedMerchant = null;
    }

    private static void OnPostUpdate(float deltaTime)
    {
        if (GameMain.GameSession?.GameMode is CampaignMode campaign)
        {
            UpdateOutpostMenu(campaign, deltaTime);
        }
    }

    public static void OnSettingChanged(bool enabled)
    {
        if (!enabled)
        {
            RemoveTopBar();
            DisposeHudLaunchBar();
        }
        else if (GameMain.GameSession?.GameMode is CampaignMode campaign && campaign.CampaignUI != null)
        {
            BuildOutpostTopBar(campaign, campaign.CampaignUI);
        }
    }

    private static void OnCampaignDrawUI(CampaignMode campaign, CampaignUI ui)
    {
        if (!LegacyConfig.LegacyOutpostMenu) { return; }
        BuildOutpostTopBar(campaign, ui);
    }

    private static void OnCampaignSelectTab(CampaignUI ui, CampaignMode.InteractionType tab)
    {
        if (!LegacyConfig.LegacyOutpostMenu) { return; }
        if (topNavBar == null && ui?.Campaign != null)
        {
            BuildOutpostTopBar(ui.Campaign, ui);
        }
        RefreshTabStatesAndMerchants(ui?.Campaign, ui, tab);
    }

    public static void UpdateOutpostMenu(CampaignMode campaign, float deltaTime)
    {
        if (!LegacyConfig.LegacyOutpostMenu)
        {
            if (topNavBar != null) { RemoveTopBar(); }
            if (hudLaunchBar != null) { DisposeHudLaunchBar(); }
            return;
        }

        if (campaign == null || campaign.CampaignUI == null) { return; }

        bool onOutpost = IsOnActiveOutpost(campaign);
        if (!onOutpost)
        {
            if (topNavBar != null) { topNavBar.Visible = false; }
            if (merchantSubBar != null) { merchantSubBar.Visible = false; }
            outpostArrivalTimer = 0f;
            return;
        }

        // Ensure top navigation bar exists on current CampaignUI
        if (topNavBar == null || trackedCampaignUI == null || !trackedCampaignUI.TryGetTarget(out CampaignUI? prev) || prev != campaign.CampaignUI)
        {
            BuildOutpostTopBar(campaign, campaign.CampaignUI);
        }

        // One-time Legacy-style welcome open upon arriving at a new outpost in Singleplayer (player can close immediately to explore)
        if (!Compatibility.CompatibilityManager.UsePhysicalServices && GameMain.IsSingleplayer &&
            Level.Loaded != null &&
            Level.Loaded != lastAutoOpenedOutpostLevel &&
            !campaign.ShowCampaignUI &&
            Character.Controlled != null &&
            !Character.Controlled.IsDead &&
            !Character.Controlled.IsIncapacitated &&
            GUIMessageBox.MessageBoxes.Count == 0 &&
            Screen.Selected == GameMain.GameScreen)
        {
            outpostArrivalTimer += deltaTime;
            if (outpostArrivalTimer >= 1.25f)
            {
                lastAutoOpenedOutpostLevel = Level.Loaded;
                campaign.ShowCampaignUI = true;
                campaign.CampaignUI.SelectTab(CampaignMode.InteractionType.Map);
                RefreshTabStatesAndMerchants(campaign, campaign.CampaignUI, CampaignMode.InteractionType.Map);
            }
        }

        // Periodically refresh NPC service availability, balance, and talkable NPC count
        refreshNpcTimer -= deltaTime;
        if (refreshNpcTimer <= 0f)
        {
            refreshNpcTimer = 0.5f;
            if (campaign.ShowCampaignUI)
            {
                RefreshTabStatesAndMerchants(campaign, campaign.CampaignUI, campaign.CampaignUI.SelectedTab);
            }
            UpdateHudLaunchBar(campaign);
        }
    }

    public static void AddOutpostLaunchButtonToGUIUpdateList(CampaignMode campaign)
    {
        if (!LegacyConfig.LegacyOutpostMenu) { return; }
        if (!IsOnActiveOutpost(campaign) || campaign.ShowCampaignUI) { return; }
        if (GUI.DisableHUD || Screen.Selected != GameMain.GameScreen) { return; }
        if (Character.Controlled == null || Character.Controlled.IsDead) { return; }

        EnsureHudLaunchBar(campaign);
        hudLaunchBar?.AddToGUIUpdateList();
    }

    private static bool IsOnActiveOutpost(CampaignMode campaign)
    {
        return Level.Loaded != null &&
               Level.Loaded.Type == LevelData.LevelType.Outpost &&
               campaign.Map?.CurrentLocation != null;
    }

    private static void BuildOutpostTopBar(CampaignMode campaign, CampaignUI ui)
    {
        RemoveTopBar();
        trackedCampaignUI = new WeakReference<CampaignUI>(ui);

        GUIFrame? container = CampaignUIContainerField?.GetValue(campaign) as GUIFrame;
        if (container == null) { return; }

        // Structurally apply Legacy industrial dark-slate framing & alternating row striping to inner
        // CampaignUI Store / Crew / Mission / Upgrade / Medical / Submarine containers (not just a top nav bar!)
        if (LegacyConfig.LegacyUI)
        {
            LegacyScreenLayoutManager.ApplyToCampaignContainer(container);
        }

        stationBackdrop = new GUICustomComponent(new RectTransform(Vector2.One,container.RectTransform),
            LegacyCampaignMapManager.Lobby) { CanBeFocused = false };
        stationBackdrop.RectTransform.SetAsFirstChild();
        // Service screens draw their title inside the first tenth of the viewport.
        // Leave the native title and balance on their own row, also at high UI scale.
        int barH = Math.Min(GUI.IntScale(34f), GameMain.GraphicsHeight / 31);
        int barW = Math.Min(GameMain.GraphicsWidth - GUI.IntScale(24f), GUI.IntScale(1580f));

        topNavBar = new GUIFrame(
            new RectTransform(new Point(barW, barH), container.RectTransform, Anchor.TopCenter)
            {
                AbsoluteOffset = new Point(0, GUI.IntScale(1f))
            },
            style: null)
        {
            CanBeFocused = true
        };

        // Crisp Legacy steel-blue header frame backdrop
        new GUICustomComponent(new RectTransform(Vector2.One, topNavBar.RectTransform), (sb, c) =>
        {
            Rectangle r = c.Rect;
            GUI.DrawRectangle(sb, r, BarBg, isFilled: true);
            GUI.DrawRectangle(sb, r, BarBorder, isFilled: false, thickness: 1.5f);
            GUI.DrawRectangle(sb, new Rectangle(r.X + 1, r.Bottom - 2, Math.Max(1, r.Width - 2), 2), AccentBlue * 0.45f, isFilled: true);
        })
        { CanBeFocused = false };

        var row = new GUILayoutGroup(
            new RectTransform(new Vector2(0.985f, 0.94f), topNavBar.RectTransform, Anchor.Center),
            isHorizontal: true,
            childAnchor: Anchor.CenterLeft)
        {
            AbsoluteSpacing = GUI.IntScale(6f),
            Stretch = false
        };

        // Left: Current outpost name & credits summary
        var infoCol = new GUILayoutGroup(
            new RectTransform(new Vector2(0.20f, 1f), row.RectTransform),
            isHorizontal: true)
        {
            Stretch = true
        };

        locationHeaderText = new GUITextBlock(
            new RectTransform(new Vector2(0.69f, 1f), infoCol.RectTransform),
            campaign.Map?.CurrentLocation?.DisplayName ?? "Outpost",
            textColor: TextBright,
            font: GUIStyle.Font,
            textAlignment: Alignment.CenterLeft)
        {
            AutoScaleHorizontal = true
        };

        creditsText = new GUITextBlock(
            new RectTransform(new Vector2(0.29f, 1f), infoCol.RectTransform),
            CampaignUI.GetTotalBalance(),
            textColor: AccentBlue,
            font: GUIStyle.SmallFont,
            textAlignment: Alignment.CenterLeft)
        {
            AutoScaleHorizontal = true
        };

        // Center: Legacy Outpost Service Tabs (Map & Missions, Store, Crew, Upgrades & Repair, Submarines, Medical)
        var tabsGroup = new GUILayoutGroup(
            new RectTransform(new Vector2(0.62f, 1f), row.RectTransform),
            isHorizontal: true,
            childAnchor: Anchor.CenterLeft)
        {
            AbsoluteSpacing = GUI.IntScale(4f),
            Stretch = true
        };

        TabButtons.Clear();
        foreach (var (tab, textKey, fallback) in OutpostTabs)
        {
            LocalizedString label = TextManager.Get(textKey).Fallback(fallback);
            GUIButton btn = CreateLegacyNavButton(
                new RectTransform(new Vector2(1f / OutpostTabs.Length, 1f), tabsGroup.RectTransform),
                label,
                isPrimaryAction: false);

            CampaignMode.InteractionType capturedTab = tab;
            btn.OnClicked = (_, _) => HandleOutpostTabClick(campaign, ui, capturedTab);
            TabButtons[tab] = btn;
        }

        // Right: Physical NPC indicator + "Explore Outpost" (close CampaignUI to walk around physical station)
        var rightCol = new GUILayoutGroup(
            new RectTransform(new Vector2(0.165f, 1f), row.RectTransform),
            isHorizontal: true)
        {
            Stretch = true,
            AbsoluteSpacing = 1
        };

        GUIButton exploreBtn = CreateLegacyNavButton(
            new RectTransform(new Vector2(0.62f, 1f), rightCol.RectTransform),
            TextManager.Get("legacyrestoration.outpost.explore").Fallback("Explore Outpost"),
            isPrimaryAction: true);
        exploreBtn.OnClicked = (_, _) =>
        {
            campaign.ShowCampaignUI = false;
            return true;
        };

        physicalNpcsText = new GUITextBlock(
            new RectTransform(new Vector2(0.37f, 1f), rightCol.RectTransform),
            "",
            textColor: new Color(142, 174, 198, 220),
            font: GUIStyle.SmallFont,
            textAlignment: Alignment.Center)
        {
            AutoScaleHorizontal = true
        };

        // Secondary strip directly below top bar for switching between multiple merchants when on Store tab
        merchantSubBar = new GUIFrame(
            new RectTransform(new Point(Math.Min(barW, GUI.IntScale(820f)), GUI.IntScale(30f)), container.RectTransform, Anchor.TopCenter)
            {
                AbsoluteOffset = new Point(0, barH + GUI.IntScale(12f))
            },
            style: null)
        {
            Visible = false,
            CanBeFocused = true
        };

        RefreshTabStatesAndMerchants(campaign, ui, ui.SelectedTab);
    }

    private static GUIButton CreateLegacyNavButton(RectTransform rt, LocalizedString label, bool isPrimaryAction)
    {
        var btn = new GUIButton(rt, label, Alignment.Center, style: null)
        {
            ForceUpperCase = ForceUpperCase.No,
            TextColor = isPrimaryAction ? TextBright : TextNormal,
            HoverTextColor = TextBright,
            SelectedTextColor = TextBright,
            Color = Color.Transparent,
            HoverColor = Color.Transparent,
            SelectedColor = Color.Transparent,
            PressedColor = Color.Transparent
        };
        if (btn.TextBlock != null)
        {
            btn.TextBlock.Font = GUIStyle.SmallFont;
            btn.TextBlock.AutoScaleHorizontal = true;
            btn.TextBlock.Padding = new Vector4(4f, 1f, 4f, 1f);
            btn.TextBlock.DisabledColor = TextDisabled;
        }

        new GUICustomComponent(new RectTransform(Vector2.One, btn.RectTransform), (sb, _) =>
        {
            Rectangle r = btn.Rect;
            bool enabled = btn.Enabled;
            bool hot = enabled && (btn.State == GUIComponent.ComponentState.Hover || btn.State == GUIComponent.ComponentState.HoverSelected);
            bool sel = btn.Selected;

            if (!enabled)
            {
                GUI.DrawRectangle(sb, r, TabDisabledBg, isFilled: true);
                GUI.DrawRectangle(sb, r, new Color(56, 70, 84, 140), isFilled: false, thickness: 1f);
                return;
            }

            // Authentic Legacy 9-slice metallic UI_Atlas surface (consistent with Main Menu, Info, Settings & Outpost UI!)
            LegacyScreenLayoutManager.DrawLegacyButtonSurface(sb, r, hovered: hot, selectedOrPressed: sel, alpha: isPrimaryAction ? 0.94f : 0.88f);
            if (sel)
            {
                GUI.DrawRectangle(sb, new Rectangle(r.X + 2, r.Bottom - 3, Math.Max(1, r.Width - 4), 2), AccentBlue, isFilled: true);
            }
        })
        { CanBeFocused = false }.RectTransform.SetAsFirstChild();

        return btn;
    }

    private static bool HandleOutpostTabClick(CampaignMode campaign, CampaignUI ui, CampaignMode.InteractionType tab)
    {
        if (tab == CampaignMode.InteractionType.Map)
        {
            campaign.ShowCampaignUI = true;
            ui.SelectTab(CampaignMode.InteractionType.Map);
            RefreshTabStatesAndMerchants(campaign, ui, tab);
            return true;
        }

        if (Compatibility.CompatibilityManager.UsePhysicalServices) { return false; }
        Character? interactor = Character.Controlled;
        if (interactor == null || interactor.IsDead) { return false; }

        Character? npc = FindBestServiceNpc(campaign, tab);
        if (npc == null) { return false; }

        if (tab == CampaignMode.InteractionType.Store)
        {
            lastSelectedMerchant = npc;
        }

        // Delegate 100% to Barotrauma's official ShowNPCMenuInteraction — preserves pricing, reputation,
        // upgrade eligibility checks, MP sync (SendCrewState / RequestLatestPending), and keeps menu open!
        campaign.ShowNPCMenuInteraction(npc, interactor, tab);
        RefreshTabStatesAndMerchants(campaign, ui, ui.SelectedTab);
        return true;
    }

    private static void RefreshTabStatesAndMerchants(CampaignMode? campaign, CampaignUI? ui, CampaignMode.InteractionType activeTab)
    {
        if (campaign == null || ui == null || topNavBar == null) { return; }

        bool onOutpost = IsOnActiveOutpost(campaign);
        topNavBar.Visible = onOutpost;
        if (!onOutpost)
        {
            if (merchantSubBar != null) { merchantSubBar.Visible = false; }
            return;
        }

        Location? loc = campaign.Map?.CurrentLocation;
        if (locationHeaderText != null && loc != null)
        {
            locationHeaderText.Text = loc.DisplayName;
        }
        if (creditsText != null)
        {
            creditsText.Text = CampaignUI.GetTotalBalance();
        }

        // Scan live physical outpost NPCs so every button reflects true station availability & faction reputation
        var merchants = FindLiveServiceNpcs(campaign, CampaignMode.InteractionType.Store, out bool storeHostile);
        int talkNpcs = CountLiveTalkNpcs();
        if (physicalNpcsText != null)
        {
            physicalNpcsText.Text = TextManager.GetWithVariable(
                "legacyrestoration.outpost.physicalnpcs", "[count]", talkNpcs.ToString())
                .Fallback($"Station NPCs: {talkNpcs}");
        }

        foreach (var (tab, btn) in TabButtons)
        {
            btn.Visible = tab == CampaignMode.InteractionType.Map || !Compatibility.CompatibilityManager.UsePhysicalServices;
            btn.Selected = activeTab == tab;
            if (tab == CampaignMode.InteractionType.Map)
            {
                btn.Enabled = true;
                btn.ToolTip = string.Empty;
                continue;
            }

            var npcs = tab == CampaignMode.InteractionType.Store
                ? merchants
                : FindLiveServiceNpcs(campaign, tab, out bool tabHostile);

            bool hostileBlocked = tab == CampaignMode.InteractionType.Store ? storeHostile : IsAnyHostileBlocked(tab);
            bool available = npcs.Count > 0;
            if (tab == CampaignMode.InteractionType.Crew && loc?.Type != null && !loc.Type.HasHireableCharacters)
            {
                available = false;
            }

            btn.Enabled = available;
            if (!available)
            {
                btn.ToolTip = hostileBlocked
                    ? TextManager.Get("legacyrestoration.outpost.hostile").Fallback("Unavailable (hostile reputation)")
                    : TextManager.Get("legacyrestoration.outpost.unavailable").Fallback("Service unavailable at this outpost");
            }
            else
            {
                btn.ToolTip = string.Empty;
            }
        }

        RebuildMerchantSelector(campaign, ui, merchants, !Compatibility.CompatibilityManager.UsePhysicalServices && activeTab == CampaignMode.InteractionType.Store);
    }

    private static void RebuildMerchantSelector(CampaignMode campaign, CampaignUI ui, List<Character> merchants, bool show)
    {
        if (merchantSubBar == null) { return; }

        if (!show || merchants.Count <= 1)
        {
            merchantSubBar.Visible = false;
            return;
        }

        // Preserve focus and hover across periodic balance refreshes.
        bool sameList = merchantSubBar.Visible && MerchantButtons.Count == merchants.Count;
        for (int i = 0; sameList && i < merchants.Count; i++)
        {
            sameList = MerchantButtons[i].Merchant == merchants[i];
        }
        if (sameList)
        {
            foreach (var (button, merchant) in MerchantButtons) { button.Selected = merchant == lastSelectedMerchant; }
            return;
        }
        merchantSubBar.Visible = true;
        merchantSubBar.ClearChildren();
        MerchantButtons.Clear();

        new GUICustomComponent(new RectTransform(Vector2.One, merchantSubBar.RectTransform), (sb, c) =>
        {
            GUI.DrawRectangle(sb, c.Rect, new Color(8, 13, 20, 225), isFilled: true);
            GUI.DrawRectangle(sb, c.Rect, BarBorder * 0.85f, isFilled: false, thickness: 1f);
        })
        { CanBeFocused = false };

        var layout = new GUILayoutGroup(
            new RectTransform(new Vector2(0.98f, 0.86f), merchantSubBar.RectTransform, Anchor.Center),
            isHorizontal: true,
            childAnchor: Anchor.Center)
        {
            AbsoluteSpacing = GUI.IntScale(4f),
            Stretch = true
        };

        Location? loc = campaign.Map?.CurrentLocation;
        foreach (Character m in merchants)
        {
            string labelStr = loc?.GetStore(m.MerchantIdentifier)?.DisplayName?.Value
                ?? m.Info?.Job?.Name?.Value
                ?? m.Name;

            var btn = CreateLegacyNavButton(
                new RectTransform(new Vector2(1f / merchants.Count, 1f), layout.RectTransform),
                labelStr,
                isPrimaryAction: false);

            btn.Selected = lastSelectedMerchant == m;
            Character captured = m;
            btn.OnClicked = (_, _) =>
            {
                if (Character.Controlled == null) { return false; }
                lastSelectedMerchant = captured;
                campaign.ShowNPCMenuInteraction(captured, Character.Controlled, CampaignMode.InteractionType.Store);
                foreach (var (mb, mc) in MerchantButtons) { mb.Selected = mc == captured; }
                return true;
            };
            MerchantButtons.Add((btn, m));
        }
    }

    private static Character? FindBestServiceNpc(CampaignMode campaign, CampaignMode.InteractionType tab)
    {
        var npcs = FindLiveServiceNpcs(campaign, tab, out _);
        if (npcs.Count == 0) { return null; }
        if (tab == CampaignMode.InteractionType.Store && lastSelectedMerchant != null && npcs.Contains(lastSelectedMerchant))
        {
            return lastSelectedMerchant;
        }
        return npcs[0];
    }

    private static List<Character> FindLiveServiceNpcs(CampaignMode campaign, CampaignMode.InteractionType tab, out bool hostileBlocked)
    {
        hostileBlocked = false;
        var list = new List<Character>();
        var seenMerchants = new HashSet<Identifier>();

        foreach (Character c in Character.CharacterList)
        {
            if (c == null || c.Removed || c.IsDead || c.IsIncapacitated) { continue; }
            if (c.CampaignInteractionType != tab) { continue; }

            if (CampaignMode.HostileFactionDisablesInteraction(tab) &&
                c.AIController is HumanAIController hai &&
                hai.IsInHostileFaction())
            {
                hostileBlocked = true;
                continue;
            }

            if (tab == CampaignMode.InteractionType.Store)
            {
                if (c.MerchantIdentifier.IsEmpty) { continue; }
                if (campaign.Map?.CurrentLocation?.GetStore(c.MerchantIdentifier) == null) { continue; }
                if (!seenMerchants.Add(c.MerchantIdentifier)) { continue; }
            }

            list.Add(c);
        }
        return list;
    }

    private static bool IsAnyHostileBlocked(CampaignMode.InteractionType tab)
    {
        if (!CampaignMode.HostileFactionDisablesInteraction(tab)) { return false; }
        foreach (Character c in Character.CharacterList)
        {
            if (c != null && !c.Removed && !c.IsDead && c.CampaignInteractionType == tab &&
                c.AIController is HumanAIController hai && hai.IsInHostileFaction())
            {
                return true;
            }
        }
        return false;
    }

    private static int CountLiveTalkNpcs()
    {
        int count = 0;
        foreach (Character c in Character.CharacterList)
        {
            if (c != null && !c.Removed && !c.IsDead &&
                (c.CampaignInteractionType == CampaignMode.InteractionType.Talk ||
                 c.CampaignInteractionType == CampaignMode.InteractionType.Examine))
            {
                count++;
            }
        }
        return count;
    }

    private static void EnsureHudLaunchBar(CampaignMode campaign)
    {
        if (hudLaunchBar != null) { return; }

        // Exact Legacy SinglePlayerCampaign.cs:31 top-right metallic location/outpost button!
        // Avoids top-center collision with vanilla EndRoundButton and preserves clean Legacy HUD silhouette.
        int w = Math.Max(220, GUI.IntScale(248f));
        int h = Math.Max(34, GUI.IntScale(38f));
        hudLaunchBar = new GUIFrame(
            new RectTransform(new Point(w, h), GUI.Canvas, Anchor.TopRight)
            {
                AbsoluteOffset = new Point(Math.Max(16, GUI.IntScale(18f)), Math.Max(12, GUI.IntScale(14f)))
            },
            style: null);

        hudLaunchButton = CreateLegacyNavButton(
            new RectTransform(Vector2.One, hudLaunchBar.RectTransform),
            TextManager.Get("legacyrestoration.outpost.openmenu").Fallback("Outpost Menu"),
            isPrimaryAction: true);

        if (hudLaunchButton.TextBlock != null)
        {
            hudLaunchButton.TextBlock.TextAlignment = Alignment.TopCenter;
            hudLaunchButton.TextBlock.Padding = new Vector4(6f, 2f, 6f, 0f);
        }

        hudLaunchButton.OnClicked = (_, _) =>
        {
            if (GameMain.GameSession?.GameMode is CampaignMode activeCampaign && activeCampaign.CampaignUI != null)
            {
                activeCampaign.ShowCampaignUI = true;
                activeCampaign.CampaignUI.SelectTab(CampaignMode.InteractionType.Map);
                RefreshTabStatesAndMerchants(activeCampaign, activeCampaign.CampaignUI, CampaignMode.InteractionType.Map);
                return true;
            }
            return false;
        };

        hudLaunchSubtitle = new GUITextBlock(
            new RectTransform(new Vector2(1f, 0.42f), hudLaunchButton.RectTransform, Anchor.BottomCenter),
            "",
            textColor: AccentBlue * 0.92f,
            font: GUIStyle.SmallFont,
            textAlignment: Alignment.Center)
        {
            CanBeFocused = false,
            AutoScaleHorizontal = true
        };

        UpdateHudLaunchBar(campaign);
    }

    private static void UpdateHudLaunchBar(CampaignMode campaign)
    {
        if (hudLaunchButton == null || !IsOnActiveOutpost(campaign)) { return; }
        Location? loc = campaign.Map?.CurrentLocation;
        string prefix = TextManager.Get("legacyrestoration.outpost.openmenu").Fallback("Outpost Menu").Value;
        hudLaunchButton.Text = loc != null ? $"{prefix}: {loc.DisplayName}" : prefix;
        if (hudLaunchSubtitle != null)
        {
            hudLaunchSubtitle.Text = CampaignUI.GetTotalBalance();
        }
    }

    private static void RemoveTopBar()
    {
        if (stationBackdrop != null)
        {
            stationBackdrop.OnDraw = null;
            stationBackdrop.Parent?.RemoveChild(stationBackdrop);
            stationBackdrop = null;
        }
        if (topNavBar != null)
        {
            topNavBar.Parent?.RemoveChild(topNavBar);
            topNavBar = null;
        }
        if (merchantSubBar != null)
        {
            merchantSubBar.Parent?.RemoveChild(merchantSubBar);
            merchantSubBar = null;
        }
        TabButtons.Clear();
        MerchantButtons.Clear();
        locationHeaderText = null;
        creditsText = null;
        physicalNpcsText = null;
    }

    private static void DisposeHudLaunchBar()
    {
        if (hudLaunchBar != null)
        {
            hudLaunchBar.Parent?.RemoveChild(hudLaunchBar);
            hudLaunchBar = null;
        }
        hudLaunchButton = null;
        hudLaunchSubtitle = null;
    }

    public static void Dispose()
    {
        RemoveTopBar();
        DisposeHudLaunchBar();
        trackedCampaignUI = null;
        lastAutoOpenedOutpostLevel = null;
        lastSelectedMerchant = null;
    }
}

[HarmonyPatch(typeof(CampaignMode))]
internal static class LegacyOutpostCampaignPatches
{
    [HarmonyPatch("AddToGUIUpdateListGameModeSpecific")]
    [HarmonyPostfix]
    private static void AddToGUIUpdateListPostfix(CampaignMode __instance)
    {
        LegacyOutpostMenuManager.AddOutpostLaunchButtonToGUIUpdateList(__instance);
    }
}
