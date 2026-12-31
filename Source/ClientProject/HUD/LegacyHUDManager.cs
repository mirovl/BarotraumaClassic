using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Barotrauma;
using BarotraumaLegacyRestoration.Configuration;
using BarotraumaLegacyRestoration.Core;
using BarotraumaLegacyRestoration.UI;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace BarotraumaLegacyRestoration.HUD;

/// <summary>
/// Faithfully restores Barotrauma Legacy's HUD overlays &amp; bottom-left industrial status strip:
/// - Anchored dynamically RIGHT ABOVE Legacy's compact bottom-left Inventory (zero overlap at any resolution/scale!)
/// - Legacy statusIcons.png (heart, lungs, bleeding droplets, pulsing lethal pressure warning)
/// - Compact clickable Medical [+] toggle + live modern Affliction Icons row (with hover tooltips + click-to-open Health Window)
///   so ZERO modern medical information is lost when vanilla's duplicate bottom-right health bar &amp; portrait card are hidden!
/// - Compact personal Wallet balance in Multiplayer Campaigns (replaces suppressed CharacterInfo.DrawForeground)
/// - Legacy hypoxia / unconscious full-screen tiled noise.png overlay
/// - Legacy full-screen damageOverlay.png hit flash
/// </summary>
internal static class LegacyHUDManager
{
    private static Texture2D? statusIconsTex;
    private static Texture2D? noiseOverlayTex;
    private static Texture2D? damageOverlayTex;
    private static bool texturesAttempted;

    private static readonly Rectangle HeartIconRect = new(0, 0, 13, 24);
    private static readonly Rectangle OxygenIconRect = new(17, 0, 20, 24);
    private static readonly Rectangle BloodDropRect = new(39, 3, 15, 19);
    private static readonly Rectangle PressureIconRect = new(0, 24, 24, 25);

    public static void Init()
    {
        texturesAttempted = false;
    }

    private static void EnsureLoaded(GraphicsDevice graphics)
    {
        if (texturesAttempted || graphics == null) { return; }
        texturesAttempted = true;
        statusIconsTex = LoadTex(graphics, Path.Combine(LegacyPaths.LegacyUI, "statusIcons.png"));
        noiseOverlayTex = LoadTex(graphics, Path.Combine(LegacyPaths.LegacyUI, "noise.png"));
        damageOverlayTex = LoadTex(graphics, Path.Combine(LegacyPaths.LegacyUI, "damageOverlay.png"));
    }

    private static Texture2D? LoadTex(GraphicsDevice graphics, string path)
    {
        if (!File.Exists(path)) { return null; }
        try
        {
            using var fs = File.OpenRead(path);
            return Texture2D.FromStream(graphics, fs);
        }
        catch (Exception ex)
        {
            LegacyLogger.Warning($"Failed to load HUD texture {path}: {ex.Message}");
            return null;
        }
    }

    public static void DrawLegacyHUD(SpriteBatch spriteBatch, Character character)
    {
        if (!LegacyConfig.LegacyHUD || GUI.DisableHUD || character == null || character.Removed) { return; }
        if (Screen.Selected == GameMain.SubEditorScreen) { return; }
        if (CharacterHUD.IsCampaignInterfaceOpen) { return; }

        EnsureLoaded(spriteBatch.GraphicsDevice);

        // 1. Legacy bottom-left status panel anchored cleanly above Legacy Inventory
        if (!character.IsDead && character.Stun <= 0.1f && !character.ShouldLockHud())
        {
            DrawLegacyStatusPanel(spriteBatch, character);
        }

        // 2. Legacy hypoxia / unconscious full-screen noise.png static overlay (exact Legacy CharacterHUD.cs lines 283-294)
        if (noiseOverlayTex != null && (character.IsUnconscious || (character.Oxygen < 80.0f && !character.IsDead)))
        {
            float alpha = character.IsUnconscious
                ? 0.55f
                : Math.Min((80.0f - character.Oxygen) / 50.0f, 0.55f);

            int tileW = noiseOverlayTex.Width;
            int tileH = noiseOverlayTex.Height;
            int offX = Rand.Int(tileW);
            int offY = Rand.Int(tileH);
            Color tint = Color.White * alpha;

            for (int x = -offX; x < GameMain.GraphicsWidth; x += tileW)
            {
                for (int y = -offY; y < GameMain.GraphicsHeight; y += tileH)
                {
                    spriteBatch.Draw(noiseOverlayTex, new Vector2(x, y), tint);
                }
            }
        }

        // 3. Legacy damageOverlay.png blood/impact vignette flash (exact Legacy CharacterHUD.cs lines 300-304)
        float dmgTimer = character.CharacterHealth?.DamageOverlayTimer ?? 0f;
        if (damageOverlayTex != null && dmgTimer > 0.01f)
        {
            float alpha = MathHelper.Clamp(dmgTimer * 0.85f, 0f, 0.85f);
            spriteBatch.Draw(
                damageOverlayTex,
                new Rectangle(0, 0, GameMain.GraphicsWidth, GameMain.GraphicsHeight),
                Color.White * alpha);
        }
    }

    private static void DrawLegacyStatusPanel(SpriteBatch spriteBatch, Character character)
    {
        int barW = Math.Max(104, GUI.IntScale(118f));
        int barH = Math.Max(16, GUI.IntScale(18f));
        int invTop = LegacyHUDWidgets.LastInventoryTopY > 40
            ? LegacyHUDWidgets.LastInventoryTopY
            : GameMain.GraphicsHeight - Math.Max(175, GUI.IntScale(180f));
        int leftAnchor = Math.Max(14, LegacyHUDWidgets.LastInventoryLeftX);
        int baseX = leftAnchor + Math.Max(28, GUI.IntScale(30f));

        // Position cleanly above the bottom-left inventory (exact Legacy spacing without overlap)
        int oxyY = invTop - barH - Math.Max(10, GUI.IntScale(12f));
        int healthY = oxyY - barH - Math.Max(6, GUI.IntScale(8f));

        float healthRatio = character.MaxVitality > 0f
            ? MathHelper.Clamp(character.Vitality / character.MaxVitality, 0f, 1f)
            : 0f;
        float oxyRatio = MathHelper.Clamp(character.Oxygen / 100.0f, 0f, 1f);

        bool mouseOnMedicalTrigger = false;
        Rectangle healthBarRect = new Rectangle(baseX, healthY, barW, barH);
        Rectangle oxyBarRect = new Rectangle(baseX, oxyY, barW, barH);

        // Compact clickable Medical [+] toggle button neatly anchored left of status strip (opens CharacterHealth window cleanly!)
        int medBtnSize = Math.Max(20, GUI.IntScale(22f));
        var medBtnRect = new Rectangle(leftAnchor, oxyY - 2, medBtnSize, medBtnSize);
        bool healthOpen = CharacterHealth.OpenHealthWindow == character.CharacterHealth;
        bool medHovered = medBtnRect.Contains(PlayerInput.MousePosition) && !GUI.InputBlockingMenuOpen && Inventory.SelectedSlot == null;
        if (character.CharacterHealth != null && character.CharacterHealth.UseHealthWindow && !character.DisableHealthWindow)
        {
            LegacyScreenLayoutManager.DrawLegacyButtonSurface(spriteBatch, medBtnRect, medHovered, healthOpen, alpha: 0.90f);
            // Crisp medical cross inside [+] button
            Color crossCol = healthRatio < 0.5f
                ? new Color(235, 70, 65, 255)
                : (healthOpen || medHovered ? Color.White : new Color(175, 212, 232, 240));
            int cx = medBtnRect.Center.X;
            int cy = medBtnRect.Center.Y;
            int arm = Math.Max(4, medBtnSize / 4);
            GUI.DrawRectangle(spriteBatch, new Rectangle(cx - arm, cy - 1, arm * 2 + 1, 3), crossCol, isFilled: true);
            GUI.DrawRectangle(spriteBatch, new Rectangle(cx - 1, cy - arm, 3, arm * 2 + 1), crossCol, isFilled: true);

            if (medHovered)
            {
                mouseOnMedicalTrigger = true;
                string keyText = GameSettings.CurrentConfig.KeyMap.KeyBindText(InputType.Health).Value;
                GUIComponent.DrawToolTip(spriteBatch, $"{TextManager.Get("Health").Fallback("Health")} ({keyText})", medBtnRect);
            }
        }

        // Oxygen bar (exact Legacy threshold: shown when < 99%)
        if (oxyRatio < 0.99f)
        {
            DrawLegacyBar(spriteBatch, oxyBarRect, oxyRatio, new Color(65, 130, 220, 235));
            if (statusIconsTex != null)
            {
                spriteBatch.Draw(statusIconsTex, new Vector2(baseX + barW + 6, oxyY - 3), OxygenIconRect, Color.White);
            }
        }

        // Health bar (exact Legacy threshold: shown when < 100%, clickable to open Health Window)
        if (healthRatio < 0.995f)
        {
            Color healthCol = Color.Lerp(new Color(220, 35, 35, 240), new Color(185, 55, 55, 235), healthRatio);
            DrawLegacyBar(spriteBatch, healthBarRect, healthRatio, healthCol);
            if (statusIconsTex != null)
            {
                spriteBatch.Draw(statusIconsTex, new Vector2(leftAnchor + 4, healthY - 3), HeartIconRect, Color.White);
            }
            if (healthBarRect.Contains(PlayerInput.MousePosition) && !GUI.InputBlockingMenuOpen && Inventory.SelectedSlot == null)
            {
                mouseOnMedicalTrigger = true;
                GUIComponent.DrawToolTip(spriteBatch, $"{TextManager.Get("Health").Fallback("Health")}: {(int)MathF.Round(healthRatio * 100f)}%", healthBarRect);
            }
        }

        int topCursorY = (healthRatio < 0.995f ? healthY : oxyY) - Math.Max(6, GUI.IntScale(8f));

        // Leave the native group intact and reserve its space above the bars.
        if (LegacyHUDWidgets.NativeStatus && character.CharacterHealth != null)
        {
            topCursorY -= PhysicsFoundation.ExertionFeedback.RowHeight(character.CharacterHealth);
        }
        else if (LegacyHUDWidgets.IsLegacyHudActive && character.CharacterHealth != null)
        {
            var visibleAfflictions = character.CharacterHealth
                .GetAllAfflictions()
                .Where(a => a != null && a.ShouldShowIcon(character) && a.Prefab?.Icon != null)
                .GroupBy(a => a.Prefab)
                .Select(g => (Prefab: g.Key, Strength: g.Sum(x => x.Strength)))
                .OrderByDescending(x => x.Strength / Math.Max(1f, x.Prefab.MaxStrength))
                .Take(8)
                .ToList();

            if (visibleAfflictions.Count > 0)
            {
                int iconSize = Math.Max(22, GUI.IntScale(24f));
                int iconGap = Math.Max(4, GUI.IntScale(5f));
                int rowY = topCursorY - iconSize;
                int ix = leftAnchor;

                foreach (var (prefab, strength) in visibleAfflictions)
                {
                    var box = new Rectangle(ix, rowY, iconSize, iconSize);
                    GUI.DrawRectangle(spriteBatch, box, new Color(12, 17, 24, 195), isFilled: true);

                    float frac = MathHelper.Clamp(strength / Math.Max(1f, prefab.MaxStrength), 0f, 1f);
                    Color borderCol = prefab.IsBuff
                        ? new Color(120, 210, 155, 240)
                        : Color.Lerp(new Color(220, 175, 70), new Color(225, 55, 50), frac);
                    GUI.DrawRectangle(spriteBatch, box, borderCol * 0.8f, isFilled: false, thickness: 1f);

                    Sprite? icon = prefab.Icon;
                    if (icon != null)
                    {
                        Color tint = prefab.IconColors is { Length: > 0 }
                            ? ToolBox.GradientLerp(frac, prefab.IconColors)
                            : borderCol;
                        float sc = Math.Min((iconSize - 4f) / Math.Max(1f, icon.size.X), (iconSize - 4f) / Math.Max(1f, icon.size.Y));
                        icon.Draw(spriteBatch, box.Center.ToVector2(), tint, icon.Origin, 0f, sc);
                    }

                    if (box.Contains(PlayerInput.MousePosition) && !GUI.InputBlockingMenuOpen && Inventory.SelectedSlot == null)
                    {
                        mouseOnMedicalTrigger = true;
                        int pct = (int)MathF.Round(frac * 100f);
                        GUIComponent.DrawToolTip(spriteBatch, $"{prefab.Name} ({pct}%)", box);
                    }

                    ix += iconSize + iconGap;
                }
                topCursorY = rowY - Math.Max(4, GUI.IntScale(6f));
            }
        }

        // Toggle Health Window when clicking [+] button, Health Bar, or any Affliction Icon
        if (mouseOnMedicalTrigger && PlayerInput.PrimaryMouseButtonClicked() && Inventory.DraggingItems.Count == 0 &&
            character.CharacterHealth != null && character.CharacterHealth.UseHealthWindow && !character.DisableHealthWindow)
        {
            CharacterHealth.OpenHealthWindow = CharacterHealth.OpenHealthWindow == character.CharacterHealth
                ? null
                : character.CharacterHealth;
        }

        // Bleeding droplets (exact Legacy CharacterHUD.cs lines 375-381)
        float bleeding = character.CharacterHealth?.GetAfflictionStrengthByType("bleeding".ToIdentifier()) ?? 0f;
        if (bleeding > 0.5f && statusIconsTex != null)
        {
            float dropCount = MathHelper.Clamp(bleeding / 12.0f, 0.5f, 5.0f);
            int dropY = topCursorY - 22;
            for (int i = 0; i < (int)Math.Ceiling(dropCount); i++)
            {
                float alpha = MathHelper.Clamp(dropCount - i, 0.25f, 1.0f);
                spriteBatch.Draw(
                    statusIconsTex,
                    new Vector2(leftAnchor + i * 20, dropY),
                    BloodDropRect,
                    Color.White * alpha);
            }
            topCursorY = dropY - 6;
        }

        // Pulsing lethal pressure warning (exact Legacy CharacterHUD.cs lines 383-399)
        float pressureFactor = character.CurrentHull == null
            ? 100.0f
            : Math.Min(character.CurrentHull.LethalPressure, 100.0f);
        if (character.PressureProtection > 0.0f) { pressureFactor = 0.0f; }

        if (pressureFactor > 0.0f && statusIconsTex != null)
        {
            float pulse = ((float)Math.Sin(Timing.TotalTime * 6.0) + 1.0f) * 0.5f;
            float alpha = MathHelper.Clamp(pulse, 0.2f, Math.Max(0.35f, pressureFactor / 100.0f));
            spriteBatch.Draw(
                statusIconsTex,
                new Vector2(leftAnchor, topCursorY - 28),
                PressureIconRect,
                Color.White * alpha);
        }

        // Multiplayer Campaign personal wallet readout (cleanly replaces suppressed CharacterInfo.DrawForeground)
        if (LegacyHUDWidgets.IsLegacyHudActive && GameMain.GameSession?.Campaign is MultiPlayerCampaign)
        {
            int balance = character.Wallet.Balance;
            string balStr = balance >= 1000000
                ? TextManager.Get("crewwallet.balance.toomuchtoshow").Value
                : TextManager.FormatCurrency(balance).Value;
            GUIFont? f = LegacySafeFontRenderer.ResolveReadyFont(balStr, GUIStyle.SmallFont, GUIStyle.Font);
            if (f != null)
            {
                int wx = LegacyHUDWidgets.LastInventoryRightX - (int)f.MeasureString(balStr).X - 6;
                int wy = oxyY + 2;
                GUI.DrawString(spriteBatch, new Vector2(Math.Max(baseX + barW + 12, wx), wy), balStr, new Color(168, 210, 238, 235), Color.Black * 0.8f, 1, f);
            }
        }
    }

    private static void DrawLegacyBar(SpriteBatch spriteBatch, Rectangle rect, float fill, Color fillColor)
    {
        // Legacy dark industrial progress bar with crisp 1px steel-blue border
        GUI.DrawRectangle(spriteBatch, rect, new Color(8, 12, 18, 200), isFilled: true);
        int innerW = Math.Max(0, (int)((rect.Width - 4) * MathHelper.Clamp(fill, 0f, 1f)));
        if (innerW > 0)
        {
            GUI.DrawRectangle(spriteBatch, new Rectangle(rect.X + 2, rect.Y + 2, innerW, rect.Height - 4), fillColor, isFilled: true);
        }
        GUI.DrawRectangle(spriteBatch, rect, new Color(115, 138, 158, 210), isFilled: false, thickness: 1f);
    }

    public static void DrawLegacySlotBackground(SpriteBatch spriteBatch, Rectangle slotRect, Color baseColor)
    {
        if (!LegacyConfig.LegacyHUD) { return; }
        GUI.DrawRectangle(spriteBatch, slotRect, new Color(14, 20, 28, 175), isFilled: true);
        GUI.DrawRectangle(spriteBatch, slotRect, new Color(92, 118, 140, 165), isFilled: false, thickness: 1f);
    }

    public static void Dispose()
    {
        statusIconsTex?.Dispose(); statusIconsTex = null;
        noiseOverlayTex?.Dispose(); noiseOverlayTex = null;
        damageOverlayTex?.Dispose(); damageOverlayTex = null;
        texturesAttempted = false;
    }
}
