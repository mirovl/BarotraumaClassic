using System;
using System.Reflection;
using Barotrauma;
using BarotraumaLegacyRestoration.Configuration;
using BarotraumaLegacyRestoration.UI;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace BarotraumaLegacyRestoration.Menu;

/// <summary>
/// Faithfully restores Barotrauma Legacy's LoadingScreen.cs visual style across round transitions,
/// campaign starts, and level loading screens:
/// - Reuses the exact animated Legacy underwater canvas (titleBackground.png, swimming mudraptor,
///   waterbump wave distortion, dual-pass centered BAROTRAUMA logo).
/// - Displays Legacy centered "Loading XX %" / "Press any key" typography at Y=78% + sleek industrial progress bar.
/// - Preserves modern gameplay tips in a clean cold steel-blue Legacy frame at the bottom instead of modern
///   decorative yellow graphs, maps, and warm parchment overlays.
/// </summary>
[HarmonyPatch(typeof(LoadingScreen))]
internal static class LegacyLoadingScreenPatches
{
    private static readonly FieldInfo? DrawnField = AccessTools.Field(typeof(LoadingScreen), "drawn");
    private static readonly FieldInfo? SelectedTipField = AccessTools.Field(typeof(LoadingScreen), "selectedTip");
    private static readonly FieldInfo? SelectedTipStringField = AccessTools.Field(typeof(LoadingScreen), "selectedTipString");

    [HarmonyPatch(nameof(LoadingScreen.Draw))]
    [HarmonyPrefix]
    private static bool DrawPrefix(LoadingScreen __instance, SpriteBatch spriteBatch, GraphicsDevice graphics, float deltaTime)
    {
        if (!LegacyConfig.LegacyMenu) { return true; }
        if (__instance == null) { return true; }
        // Let vanilla handle splash videos and first-launch language selection prompt safely
        if (__instance.PlayingSplashScreen || __instance.WaitForLanguageSelection) { return true; }

        // CRITICAL: LoadingScreen.DoLoading coroutine waits until `drawn == true`!
        DrawnField?.SetValue(__instance, true);

        LegacyMainMenuRenderer.EnsureLoaded(graphics);
        if (!LegacyMainMenuRenderer.IsReady) { return true; }

        LegacyMainMenuRenderer.AdvanceAnimation(deltaTime);

        // FONT-1: resolve every font BEFORE SpriteBatch.Begin. GUIFont.GetFontForStr may run vanilla
        // GUIFontPrefab.LoadFont (language change), which disposes the previous ScalableFont; doing that after
        // glyphs of that font were queued into this deferred batch would hand a disposed atlas to SpriteBatch.
        // 1. Exact Legacy centered loading text at Y = 0.77 * Height (Legacy LoadingScreen.cs line 153-176)
        float loadState = __instance.LoadState;
        string loadText;
        if (loadState >= 100f)
        {
            loadText = TextManager.Get("PressAnyKey").Value;
        }
        else
        {
            loadText = TextManager.Get("Loading").Value;
            if (loadState >= 0f)
            {
                loadText += $" {(int)Math.Round(loadState)} %";
            }
        }

        float textY = GameMain.GraphicsHeight * 0.76f;
        ScalableFont? titleFont = LegacySafeFontRenderer.ResolveReadyScalableFont(
            loadText,
            GUIStyle.LargeFont,
            GUIStyle.SubHeadingFont,
            GUIStyle.Font,
            GUIStyle.SmallFont,
            GUIStyle.UnscaledSmallFont);
        string? tipText = ExtractTipText(__instance);
        ScalableFont? tipFont = !string.IsNullOrWhiteSpace(tipText)
            ? LegacySafeFontRenderer.ResolveReadyScalableFont(tipText, GUIStyle.Font, GUIStyle.SmallFont, GUIStyle.UnscaledSmallFont)
            : null;


        // Render exact Legacy LoadingScreen underwater canvas with centered emerging BAROTRAUMA logo
        LegacyMainMenuRenderer.DrawUnderwaterScene(
            graphics,
            spriteBatch,
            showTitle: true,
            loadingCenteredTitle: true,
            fadeOverlay: 0f);

        spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied, GUI.SamplerState);

        if (titleFont != null)
        {
            Vector2 textSize = titleFont.MeasureString(loadText);
            float pulse = loadState >= 100f
                ? 0.65f + 0.35f * MathF.Sin((float)Timing.TotalTime * 4.0f)
                : 0.95f;
            Vector2 pos = new Vector2(GameMain.GraphicsWidth * 0.5f - textSize.X * 0.5f, textY);
            // Subtle shadow for crisp legibility over ice light shaft
            titleFont.DrawString(spriteBatch, loadText, pos + new Vector2(2f, 2f), Color.Black * 0.75f);
            titleFont.DrawString(spriteBatch, loadText, pos, new Color(224, 238, 250, 255) * pulse);
            textY += textSize.Y + GUI.IntScale(12f);
        }
        else
        {
            textY += Math.Max(32f, GUI.IntScale(38f));
        }

        // 2. Crisp minimal Legacy industrial progress bar beneath percentage
        if (loadState >= 0f && loadState < 100f)
        {
            int barW = Math.Max(240, GUI.IntScale(420f));
            int barH = Math.Max(6, GUI.IntScale(8f));
            int barX = GameMain.GraphicsWidth / 2 - barW / 2;
            int barY = (int)textY;
            Rectangle barRect = new(barX, barY, barW, barH);
            GUI.DrawRectangle(spriteBatch, barRect, new Color(8, 13, 20, 220), isFilled: true);
            int fillW = (int)((barW - 2) * MathHelper.Clamp(loadState / 100f, 0f, 1f));
            if (fillW > 0)
            {
                GUI.DrawRectangle(spriteBatch, new Rectangle(barX + 1, barY + 1, fillW, Math.Max(1, barH - 2)), new Color(128, 178, 214, 240), isFilled: true);
            }
            GUI.DrawRectangle(spriteBatch, barRect, new Color(96, 126, 152, 220), isFilled: false, thickness: 1f);
            textY += barH + Math.Max(12, GUI.IntScale(18f));
        }
        else
        {
            textY += Math.Max(16, GUI.IntScale(22f));
        }

        // 3. Modern gameplay tip adapted cleanly into Legacy cold steel-blue style (fonts resolved above)
        if (!string.IsNullOrWhiteSpace(tipText) && tipFont != null)
        {
            float maxTipW = Math.Min(GameMain.GraphicsWidth * 0.58f, Math.Max(420f, GUI.IntScale(780f)));
            string wrapped = ToolBox.WrapText(tipText, maxTipW, tipFont);
            string[] lines = wrapped.Split('\n');
            float lineH = Math.Max(16f, tipFont.MeasureString("Ag").Y);
            float blockH = lines.Length * lineH;
            int padX = Math.Max(12, GUI.IntScale(18f));
            int padY = Math.Max(8, GUI.IntScale(10f));

            float maxLineW = 0f;
            foreach (string line in lines)
            {
                maxLineW = Math.Max(maxLineW, tipFont.MeasureString(line).X);
            }

            Rectangle tipBox = new(
                (int)(GameMain.GraphicsWidth * 0.5f - maxLineW * 0.5f) - padX,
                (int)textY - padY,
                (int)maxLineW + padX * 2,
                (int)blockH + padY * 2);

            GUI.DrawRectangle(spriteBatch, tipBox, new Color(10, 16, 24, 195), isFilled: true);
            GUI.DrawRectangle(spriteBatch, tipBox, new Color(84, 112, 138, 190), isFilled: false, thickness: 1f);

            for (int i = 0; i < lines.Length; i++)
            {
                Vector2 lw = tipFont.MeasureString(lines[i]);
                Vector2 linePos = new Vector2(GameMain.GraphicsWidth * 0.5f - lw.X * 0.5f, textY + i * lineH);
                tipFont.DrawString(spriteBatch, lines[i], linePos, new Color(180, 202, 222, 235));
            }
        }

        spriteBatch.End();
        spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied, GUI.SamplerState);
        GUI.DrawMessageBoxesOnly(spriteBatch);
        spriteBatch.End();
        return false;
    }

    private static string? ExtractTipText(LoadingScreen instance)
    {
        try
        {
            string? cached = SelectedTipStringField?.GetValue(instance) as string;
            if (!string.IsNullOrWhiteSpace(cached)) { return cached; }
            object? rich = SelectedTipField?.GetValue(instance);
            if (rich is RichString rs && !string.IsNullOrWhiteSpace(rs.SanitizedValue))
            {
                return rs.SanitizedValue;
            }
        }
        catch (System.Exception ex) { BarotraumaLegacyRestoration.Core.LegacyLogger.WarnOnce("Loading tip lookup", ex); }
        return null;
    }
}

/// <summary>
/// Harmonizes the end-of-round RoundSummary screen with Legacy's cold steel-blue palette.
/// </summary>
[HarmonyPatch(typeof(RoundSummary), nameof(RoundSummary.CreateSummaryFrame))]
internal static class LegacyRoundSummaryPatch
{
    private static void Postfix(GUIFrame? __result)
    {
        if (!LegacyConfig.LegacyUI || __result == null) { return; }

        try
        {
            foreach (GUIComponent child in __result.GetAllChildren())
            {
                if (child is GUITextBlock tb && tb.TextColor.R > tb.TextColor.B + 25 && tb.TextColor.G > 140)
                {
                    tb.TextColor = new Color((byte)184, (byte)206, (byte)226, tb.TextColor.A);
                }
            }
        }
        catch (System.Exception ex) { BarotraumaLegacyRestoration.Core.LegacyLogger.WarnOnce("Round summary styling", ex); }
    }
}
