using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Barotrauma;
using BarotraumaLegacyRestoration.Configuration;
using BarotraumaLegacyRestoration.Core;
using BarotraumaLegacyRestoration.Rendering;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace BarotraumaLegacyRestoration.Campaign;

/// <summary>
/// Restores Barotrauma Legacy's direct singleplayer campaign launch without the modern mandatory
/// Crew Customization page or mandatory intro cutscene, while preserving the existing Legacy-framed
/// New Game UI layout and fixing text overlap/clipping on Russian and English localizations:
/// - Clicking "Next"/"Start" (or any SetPage(>0) transition) validates save name, selected submarine,
///   starting balance, content package requirements and shuttle warnings via vanilla FinishSetup,
///   auto-generates the starting crew via RandomizeCrew() when needed, and launches directly.
/// - Multiplayer character customization remains 100% untouched.
/// - Skips SinglePlayerCampaign's mandatory "campaignstart" SlideshowPlayer and 5-second locked
///   outpost zoom-out intro while preserving 100% of campaign init, crew, funds, outpost, missions,
///   saves, non-intro events, and the standalone Tutorial mode in the Main Menu.
/// - Rebalances the New Game submarine list rows (clean 2-line layout: Name + Price on line 1,
///   Class on line 2) and bottom bar (Initial Balance + Settings + Start) so zero text overlaps or clips.
/// </summary>
internal static class LegacyCampaignFlowManager
{
    private static readonly FieldInfo? MainMenuCampaignSetupField = AccessTools.Field(typeof(MainMenuScreen), "campaignSetupUI");
    private static readonly FieldInfo? SaveNameBoxField = AccessTools.Field(typeof(CampaignSetupUI), "saveNameBox");
    private static readonly FieldInfo? SeedBoxField = AccessTools.Field(typeof(CampaignSetupUI), "seedBox");
    private static readonly FieldInfo? SubListField = AccessTools.Field(typeof(SinglePlayerCampaignSetupUI), "subList");
    private static readonly FieldInfo? NextButtonField = AccessTools.Field(typeof(SinglePlayerCampaignSetupUI), "nextButton");
    private static readonly FieldInfo? CurrentPageField = AccessTools.Field(typeof(SinglePlayerCampaignSetupUI), "currentPage");
    private static readonly MethodInfo? FinishSetupMethod = AccessTools.Method(typeof(SinglePlayerCampaignSetupUI), "FinishSetup");
    private static readonly FieldInfo? ShowCampaignResetTextField =
        AccessTools.Field(AccessTools.TypeByName("Barotrauma.SinglePlayerCampaign"), "showCampaignResetText");

    private static readonly ConditionalWeakTable<GUIButton, object> WrappedCustomizeButtons = new();
    private static bool isLaunchingCampaign;

    internal static bool UserExplicitlyEditedCampaignSettings;

    internal static void ApplyToMainMenuCampaignSetup(MainMenuScreen? menu)
    {
        if (menu == null) { return; }
        if (MainMenuCampaignSetupField?.GetValue(menu) is SinglePlayerCampaignSetupUI ui)
        {
            ApplyLegacySinglePlayerSetupFixes(ui);
        }
    }

    /// <summary>
    /// Idempotently binds direct campaign launch on nextButton and fixes sub list row overlap
    /// &amp; starting balance text clipping WITHOUT altering the overall New Game screen layout.
    /// Safe to run on both pre-existing SinglePlayerCampaignSetupUI instances (already created
    /// before plugin load) and newly constructed ones.
    /// </summary>
    internal static void ApplyLegacySinglePlayerSetupFixes(SinglePlayerCampaignSetupUI? ui)
    {
        if (ui == null) { return; }
        try
        {
            BindNextAndSettingsButtons(ui);
            if (!LegacyConfig.LegacyUI) { return; }

            FixNewGameBottomBarLayout(ui);
            if (SubListField?.GetValue(ui) is GUIListBox subList)
            {
                FixSubListRowsLayout(subList);
            }
        }
        catch (Exception ex)
        {
            LegacyLogger.Warning($"LegacyCampaignFlowManager.ApplyLegacySinglePlayerSetupFixes failed: {ex.Message}");
        }
    }

    private static void BindNextAndSettingsButtons(SinglePlayerCampaignSetupUI ui)
    {
        // Track explicit user edits to Campaign Settings so TutorialEnabled is respected if user explicitly changed it
        if (ui.CampaignCustomizeButton is GUIButton custBtn &&
            custBtn.OnClicked != null &&
            !WrappedCustomizeButtons.TryGetValue(custBtn, out _))
        {
            GUIButton.OnClickedHandler origCustomize = custBtn.OnClicked;
            custBtn.OnClicked = (btn, data) =>
            {
                UserExplicitlyEditedCampaignSettings = true;
                return origCustomize(btn, data);
            };
            WrappedCustomizeButtons.Add(custBtn, new object());
        }

        if (NextButtonField?.GetValue(ui) is GUIButton nextBtn)
        {
            if (LegacyConfig.LegacyUI)
            {
                nextBtn.Text = TextManager.Get("StartCampaignButton");
                nextBtn.OnClicked = (btn, data) =>
                {
                    if (!LegacyConfig.LegacyUI)
                    {
                        ui.SetPage(1);
                        return false;
                    }
                    return LaunchCampaignDirectly(ui, btn, data);
                };
            }
            else
            {
                nextBtn.Text = TextManager.Get("Next");
                nextBtn.OnClicked = (_, _) =>
                {
                    ui.SetPage(1);
                    return false;
                };
            }
        }
    }

    /// <summary>
    /// Validates campaign parameters using Barotrauma's official checks, auto-generates the starting
    /// crew if needed, and starts the singleplayer campaign directly without opening Page 1
    /// (Crew Customization) or playing the mandatory intro cutscene.
    /// </summary>
    internal static bool LaunchCampaignDirectly(SinglePlayerCampaignSetupUI ui, GUIButton? btn, object? userdata)
    {
        if (ui == null || isLaunchingCampaign) { return false; }

        try
        {
            isLaunchingCampaign = true;

            // 1. Validate save name (FinishSetup also flashes red, checking early prevents unneeded crew regen)
            if (SaveNameBoxField?.GetValue(ui) is GUITextBox saveBox && string.IsNullOrWhiteSpace(saveBox.Text))
            {
                saveBox.Flash(GUIStyle.Red);
                return false;
            }

            // 2. Validate selected submarine & starting balance (official OnSubSelected affordability guard)
            if (SubListField?.GetValue(ui) is not GUIListBox subList || subList.SelectedData is not SubmarineInfo selectedSub)
            {
                return false;
            }
            if (!GameMain.DebugDraw && selectedSub.Price > CampaignSettings.CurrentSettings.InitialMoney)
            {
                new GUIMessageBox(TextManager.Get("error"), TextManager.Get("SubNotSelected"));
                return false;
            }

            // 3. Auto-generate randomized Legacy crew if missing or incomplete (zero mandatory customization screen!)
            bool crewValid = ui.CharacterMenus != null &&
                             ui.CharacterMenus.Length > 0 &&
                             ui.CharacterMenus.All(m => m?.CharacterInfo != null);
            if (!crewValid)
            {
                ui.RandomizeCrew();
            }

            // 4. Disable forced new-campaign tutorial dialog unless user explicitly configured Campaign Settings
            if (!UserExplicitlyEditedCampaignSettings && CampaignSettings.CurrentSettings.TutorialEnabled)
            {
                CampaignSettings cs = CampaignSettings.CurrentSettings;
                var tutField = AccessTools.Field(typeof(CampaignSettings), "<TutorialEnabled>k__BackingField");
                if (tutField != null)
                {
                    object boxed = cs;
                    tutField.SetValue(boxed, false);
                    CampaignSettings.CurrentSettings = (CampaignSettings)boxed;
                }
            }

            // 5. Delegate to official SinglePlayerCampaignSetupUI.FinishSetup for all standard validations:
            //    SubmarineClass check, MD5Hash check, RequiredContentPackages warning, Shuttle warning,
            //    SaveNameInUse check, and MainMenuScreen.StartGame -> LoadNewLevel().
            if (FinishSetupMethod != null)
            {
                return (bool)(FinishSetupMethod.Invoke(ui, new object?[] { btn, userdata }) ?? true);
            }
            return false;
        }
        catch (Exception ex)
        {
            LegacyLogger.Error("LegacyCampaignFlowManager.LaunchCampaignDirectly failed", ex);
            return false;
        }
        finally
        {
            isLaunchingCampaign = false;
        }
    }

    /// <summary>
    /// Rebalances the bottom row of Page 0 (InitialMoneyText + CampaignCustomizeButton + nextButton)
    /// so localized Russian text ("Начальный баланс: 3,500 кред.") fits completely with zero clipping.
    /// </summary>
    internal static void FixNewGameBottomBarLayout(SinglePlayerCampaignSetupUI ui)
    {
        GUITextBlock? moneyText = ui.InitialMoneyText;
        GUIButton? settingsBtn = ui.CampaignCustomizeButton;
        GUIButton? nextBtn = NextButtonField?.GetValue(ui) as GUIButton;

        if (moneyText?.Parent is not GUILayoutGroup bottomBar) { return; }

        bottomBar.RelativeSpacing = 0.02f;
        bottomBar.Stretch = false;

        // 0.45 + 0.02 + 0.24 + 0.02 + 0.27 = 1.00 (no overlap between balance text and Settings button!)
        moneyText.RectTransform.RelativeSize = new Vector2(0.45f, 1.0f);
        moneyText.Font = GUIStyle.SmallFont;
        moneyText.Wrap = false;
        moneyText.AutoScaleHorizontal = true;
        moneyText.TextAlignment = Alignment.CenterLeft;
        moneyText.Padding = new Vector4(2f, 0f, 6f, 0f);

        if (settingsBtn != null)
        {
            settingsBtn.RectTransform.RelativeSize = new Vector2(0.24f, 1.0f);
            if (settingsBtn.TextBlock != null)
            {
                settingsBtn.TextBlock.AutoScaleHorizontal = true;
            }
        }

        if (nextBtn != null)
        {
            nextBtn.RectTransform.RelativeSize = new Vector2(0.27f, 1.0f);
            if (nextBtn.TextBlock != null)
            {
                nextBtn.TextBlock.AutoScaleHorizontal = true;
            }
        }

        bottomBar.Recalculate();
    }

    /// <summary>
    /// Fixes overlapping submarine names, classes ("Разведывательная"), and prices ("5,500 кред.")
    /// inside SinglePlayerCampaignSetupUI.subList by giving each row clean 2-line geometry:
    ///   Line 1: Submarine Name (left, strictly truncated against measured price width) + Price (top-right)
    ///   Line 2: Submarine Class (bottom-left, full row width in SmallFont)
    /// </summary>
    internal static void FixSubListRowsLayout(GUIListBox subList)
    {
        if (subList?.Content == null) { return; }

        int rowHeight = Math.Max(44, GUI.IntScale(44f));
        int usableWidth = subList.Content.Rect.Width;
        if (usableWidth < 100)
        {
            usableWidth = Math.Max(Math.Max(190, GUI.IntScale(190f)), subList.Rect.Width - Math.Max(22, GUI.IntScale(22f)));
        }

        int padLeft = Math.Max(8, GUI.IntScale(8f));
        int padTop = Math.Max(4, GUI.IntScale(4f));
        int padPriceGap = Math.Max(14, GUI.IntScale(14f));
        int minPriceReserve = Math.Max(56, GUI.IntScale(56f));
        int defaultPriceReserve = Math.Max(78, GUI.IntScale(78f));

        foreach (GUIComponent child in subList.Content.Children)
        {
            if (child is not GUITextBlock row || row.UserData is not SubmarineInfo sub) { continue; }

            row.RectTransform.MinSize = new Point(0, rowHeight);
            row.RectTransform.MaxSize = new Point(int.MaxValue, rowHeight);
            row.RectTransform.RelativeSize = new Vector2(1.0f, 0.22f);
            row.TextAlignment = Alignment.TopLeft;
            row.Wrap = false;

            int priceReservedW = defaultPriceReserve;

            GUILayoutGroup? metaGroup = row.Children.OfType<GUILayoutGroup>().FirstOrDefault();
            if (metaGroup != null)
            {
                metaGroup.RectTransform.SetPosition(Anchor.TopLeft, Pivot.TopLeft);
                metaGroup.RectTransform.RelativeSize = Vector2.One;
                metaGroup.RectTransform.RelativeOffset = Vector2.Zero;
                metaGroup.RectTransform.AbsoluteOffset = Point.Zero;
                metaGroup.Stretch = true;

                var metaTexts = metaGroup.Children.OfType<GUITextBlock>().ToList();
                if (metaTexts.Count >= 1)
                {
                    // Child 0: Price (top-right on line 1)
                    GUITextBlock priceBlock = metaTexts[0];
                    priceBlock.RectTransform.RelativeSize = new Vector2(1.0f, 0.5f);
                    priceBlock.Font = GUIStyle.SmallFont;
                    priceBlock.TextAlignment = Alignment.CenterRight;
                    priceBlock.Padding = new Vector4(4f, 2f, 6f, 0f);
                    priceBlock.AutoScaleHorizontal = true;

                    if (priceBlock.Font != null && !string.IsNullOrEmpty(priceBlock.Text.SanitizedValue))
                    {
                        float measured = priceBlock.Font.MeasureString(priceBlock.Text.SanitizedValue).X;
                        priceReservedW = Math.Clamp((int)MathF.Ceiling(measured) + padPriceGap, minPriceReserve, usableWidth / 2);
                    }
                }
                if (metaTexts.Count >= 2)
                {
                    // Child 1: Submarine class (bottom-left on line 2, full row width — zero overlap with name or price!)
                    GUITextBlock classBlock = metaTexts[1];
                    classBlock.RectTransform.RelativeSize = new Vector2(1.0f, 0.5f);
                    classBlock.Font = GUIStyle.SmallFont;
                    classBlock.TextAlignment = Alignment.CenterLeft;
                    classBlock.Padding = new Vector4(padLeft, 0f, 6f, 2f);
                    classBlock.AutoScaleHorizontal = true;
                }
            }

            row.Padding = new Vector4(padLeft, padTop, priceReservedW, 0f);
            int maxNamePx = Math.Max(Math.Max(52, GUI.IntScale(52f)), usableWidth - priceReservedW - Math.Max(12, GUI.IntScale(12f)));
            if (row.Font != null)
            {
                row.Text = ToolBox.LimitString(sub.DisplayName.Value, row.Font, maxNamePx);
            }
            row.RectTransform.RecalculateChildren(true);
        }

        subList.RecalculateChildren();
        subList.UpdateScrollBarSize();
    }

    internal static IEnumerable<CoroutineStatus> FastLegacyInitialCameraTransition(object campaign)
    {
        while (GameMain.Instance.LoadingScreenOpen)
        {
            yield return CoroutineStatus.Running;
        }

        Character? controlled = Character.Controlled;
        if (controlled != null)
        {
            if (controlled.AIController != null)
            {
                controlled.AIController.Enabled = true;
            }
            controlled.SelectedItem = null;
            controlled.SelectedSecondaryItem = null;
        }

        Camera? cam = GameMain.GameScreen?.Cam;
        if (cam != null)
        {
            ISpatialEntity? focus = (ISpatialEntity?)controlled ?? Submarine.MainSub;
            if (focus != null)
            {
                cam.Position = focus.WorldPosition;
                cam.TargetPos = focus.WorldPosition;
            }
            LegacyCameraController.ApplyResolutionScale(cam);
            cam.Zoom = 1.0f;
            cam.UpdateTransform(interpolate: false);
        }

        GUI.PreventPauseMenuToggle = false;
        GUI.DisableHUD = false;
        ShowCampaignResetTextField?.SetValue(campaign, false);

        LegacyLogger.Info("LegacyCampaignFlowManager skipped mandatory campaign intro slideshow & zoom-out transition (direct Legacy gameplay entry).");
        yield return CoroutineStatus.Success;
    }

    internal static bool HandleSetPagePrefix(SinglePlayerCampaignSetupUI ui, int pageIndex)
    {
        if (!LegacyConfig.LegacyUI || pageIndex <= 0)
        {
            return true;
        }

        // Fail-safe: if anything (including an un-rebound Next button) attempts to advance to Page 1
        // (Crew Customization), keep page 0 active and launch the campaign directly with auto-generated crew!
        CurrentPageField?.SetValue(ui, 0);
        GUIButton? nextBtn = NextButtonField?.GetValue(ui) as GUIButton;
        LaunchCampaignDirectly(ui, nextBtn, nextBtn?.UserData);
        return false;
    }
}

[HarmonyPatch(typeof(SinglePlayerCampaignSetupUI), "CreateNewGameMenu")]
internal static class LegacySinglePlayerNewGamePatch
{
    private static void Postfix(SinglePlayerCampaignSetupUI __instance)
    {
        LegacyCampaignFlowManager.ApplyLegacySinglePlayerSetupFixes(__instance);
    }
}

[HarmonyPatch(typeof(SinglePlayerCampaignSetupUI), nameof(SinglePlayerCampaignSetupUI.SetPage))]
internal static class LegacySinglePlayerSkipCrewPagePatch
{
    private static bool Prefix(SinglePlayerCampaignSetupUI __instance, int pageIndex)
    {
        return LegacyCampaignFlowManager.HandleSetPagePrefix(__instance, pageIndex);
    }
}

[HarmonyPatch(typeof(SinglePlayerCampaignSetupUI), nameof(SinglePlayerCampaignSetupUI.UpdateSubList))]
internal static class LegacySinglePlayerSubListSyncPatch
{
    private static void Postfix(SinglePlayerCampaignSetupUI __instance)
    {
        LegacyCampaignFlowManager.ApplyLegacySinglePlayerSetupFixes(__instance);
    }
}

[HarmonyPatch(typeof(SinglePlayerCampaignSetupUI), nameof(SinglePlayerCampaignSetupUI.CreateDefaultSaveName))]
internal static class LegacySinglePlayerSaveNameSyncPatch
{
    private static void Postfix(SinglePlayerCampaignSetupUI __instance)
    {
        LegacyCampaignFlowManager.ApplyLegacySinglePlayerSetupFixes(__instance);
    }
}

[HarmonyPatch]
internal static class LegacySkipCampaignIntroCutscenePatch
{
    private static MethodBase TargetMethod()
    {
        Type t = AccessTools.TypeByName("Barotrauma.SinglePlayerCampaign")
            ?? throw new InvalidOperationException("Barotrauma.SinglePlayerCampaign not found");
        return AccessTools.Method(t, "DoInitialCameraTransition")
            ?? throw new InvalidOperationException("SinglePlayerCampaign.DoInitialCameraTransition not found");
    }

    private static bool Prefix(object __instance, ref IEnumerable<CoroutineStatus> __result)
    {
        if (LegacyConfig.LegacyUI || LegacyConfig.LegacyGameplay)
        {
            __result = LegacyCampaignFlowManager.FastLegacyInitialCameraTransition(__instance);
            return false;
        }
        return true;
    }
}

[HarmonyPatch(typeof(MainMenuScreen), "ShowTutorialSkipWarning")]
internal static class LegacySuppressTutorialSkipWarningPatch
{
    private static readonly MethodInfo? SelectTabEnumMethod =
        typeof(MainMenuScreen).GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            .FirstOrDefault(m => m.Name == "SelectTab" && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType.IsEnum);

    private static bool Prefix(MainMenuScreen __instance, object tabToContinueTo)
    {
        if (LegacyConfig.LegacyUI || LegacyConfig.LegacyGameplay)
        {
            GameSettings.Config newConfig = GameSettings.CurrentConfig;
            if (newConfig.TutorialSkipWarning)
            {
                newConfig.TutorialSkipWarning = false;
                GameSettings.SetCurrentConfig(in newConfig);
                GameSettings.SaveCurrentConfig();
            }
            SelectTabEnumMethod?.Invoke(__instance, new[] { tabToContinueTo });
            return false;
        }
        return true;
    }
}
