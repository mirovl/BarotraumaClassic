using System;
using System.Collections.Generic;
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
/// Full authentic Barotrauma Legacy Reactor control panel UI restoration (ported from BarotraumaLegacy
/// BarotraumaClient/Source/Items/Components/Machines/Reactor.cs), gated independently by
/// LegacyConfig.LegacyReactorUI (Client-only, NoSync):
///   - Hides modern semicircular dial / bottom-right graph panel (Reactor.paddedFrame) while keeping
///     the left-side 4-slot Fuel Rod rack (inventoryWindow) framed cleanly in Legacy notched chrome.
///   - Top-Left (54% x 54%, Legacy 400x250 proportions): Combined live 25-point oscilloscope graph with
///     Red Output (kW) &amp; Yellow Grid Load (kW) polylines + smooth horizontal scroll interpolation.
///   - Top-Right (42% x 54%): Red Output kW, Yellow Grid Load kW, color-graded Temperature bar with
///     optimal-zone markers &amp; Temp Boost [-]/[+] buttons, glossy Power ON/SCRAM button,
///     [x] Automatic Temp Control checkbox, and compact 2x4 Legacy warning indicator lamps.
///   - Bottom-Left (47% x 40%): Orange Fission Rate % readout + live 25-pt Orange graph + [-] / [+]
///     step buttons + clickable/draggable Legacy slider bar.
///   - Bottom-Right (47% x 40%): LightBlue Turbine / Cooling % readout + live 25-pt LightBlue graph +
///     [-] / [+] step buttons + clickable/draggable Legacy slider bar.
///   - Full MP synchronization (unsentChanges = true, LastUser = Character.Controlled) &amp; 100% reversible
///     at runtime when LegacyReactorUI is toggled OFF.
/// </summary>
internal static class LegacyReactorUIManager
{
    private const int GraphSize = 25;
    private const double GraphSampleInterval = 0.45;

    private sealed class ReactorUiState
    {
        public readonly float[] OutputGraph = new float[GraphSize];
        public readonly float[] LoadGraph = new float[GraphSize];
        public readonly float[] FissionGraph = new float[GraphSize];
        public readonly float[] TurbineGraph = new float[GraphSize];
        public double LastSampleTime;
        public GUIComponent? NativePanel;
        public bool SavedPaddedVisible = true;
        public GUIFrame? Frame;
        public bool DraggingFission;
        public bool DraggingTurbine;
        public GUICustomComponent? PanelHost;
    }

    private static readonly ConditionalWeakTable<Reactor, ReactorUiState> States = new();
    private static readonly List<WeakReference<Reactor>> TrackedReactors = new();

    private static readonly FieldInfo? PaddedFrameField = AccessTools.Field(typeof(Reactor), "paddedFrame");
    private static readonly FieldInfo? InventoryWindowField = AccessTools.Field(typeof(Reactor), "inventoryWindow");
    private static readonly FieldInfo? OptimalTempField = AccessTools.Field(typeof(Reactor), "optimalTemperature");
    private static readonly FieldInfo? AllowedTempField = AccessTools.Field(typeof(Reactor), "allowedTemperature");
    private static readonly FieldInfo? OptimalFissionField = AccessTools.Field(typeof(Reactor), "optimalFissionRate");
    private static readonly FieldInfo? OptimalTurbineField = AccessTools.Field(typeof(Reactor), "optimalTurbineOutput");
    private static readonly FieldInfo? MeltdownTimerField = AccessTools.Field(typeof(Reactor), "meltDownTimer");
    private static readonly FieldInfo? UnsentChangesField = AccessTools.Field(typeof(ReactorBase), "unsentChanges");
    private static readonly FieldInfo? SendUpdateTimerField = AccessTools.Field(typeof(ReactorBase), "sendUpdateTimer");
    private static readonly FieldInfo? PrevAvailableFuelField = AccessTools.Field(typeof(ReactorBase), "prevAvailableFuel");
    private static readonly FieldInfo? LastUserField = AccessTools.Field(typeof(ReactorBase), "lastUser");
    private static readonly MethodInfo? ApplyTempBoostMethod = AccessTools.Method(typeof(Reactor), "ApplyTemperatureBoost");

    // Authentic Barotrauma Legacy Reactor.cs signal colors
    private static readonly Color LegacyOutputRed = new(238, 72, 66);
    private static readonly Color LegacyLoadYellow = new(242, 224, 78);
    private static readonly Color LegacyFissionOrange = new(245, 158, 56);
    private static readonly Color LegacyTurbineBlue = new(118, 198, 248);
    private static readonly Color LegacyLabelText = new(186, 204, 218);
    private static readonly Color LegacyDisabledText = new(96, 110, 122);
    private static readonly Color LegacyBoxFill = new(12, 18, 26, 232);
    private static readonly Color LegacyBoxHover = new(28, 44, 62, 244);
    private static readonly Color LegacyBoxBorder = new(82, 108, 130, 225);
    private static readonly Color LegacyScopeBg = new(5, 9, 14, 238);
    private static readonly Color LegacyScopeGrid = new(44, 66, 86, 115);

    internal static int StyledReactorCount { get; private set; }

    public static void OnSettingChanged(bool enabled)
    {
        if (!enabled)
        {
            RestoreAll();
        }
    }

    public static void Dispose()
    {
        RestoreAll();
    }

    internal static void SyncAndUpdate(Reactor? reactor, float deltaTime)
    {
        if (reactor == null) { return; }
        if (reactor.GuiFrame == null) { RestoreOne(reactor); return; }

        if (!LegacyConfig.LegacyReactorUI)
        {
            RestoreOne(reactor);
            return;
        }

        try
        {
            if (PaddedFrameField?.GetValue(reactor) is not GUIComponent padded) { RestoreOne(reactor); return; }
            GUIFrame? invWin = InventoryWindowField?.GetValue(reactor) as GUIFrame;

            if (States.TryGetValue(reactor, out var previous) &&
                (previous.Frame != reactor.GuiFrame || previous.NativePanel != padded ||
                 (previous.PanelHost != null && previous.PanelHost.Parent != reactor.GuiFrame)))
            {
                RestoreOne(reactor);
            }
            if (!States.TryGetValue(reactor, out var state))
            {
                state = new ReactorUiState
                {
                    Frame = reactor.GuiFrame,
                    NativePanel = padded,
                    SavedPaddedVisible = padded.Visible
                };
                States.Add(reactor, state);
                TrackedReactors.Add(new WeakReference<Reactor>(reactor));
            }

            // Hide modern semicircular dial layout while keeping scrollbars/state objects live
            padded.Visible = false;

            // Keep left fuel-rod rack framed cleanly in Legacy notched metal
            if (invWin != null && LegacyConfig.LegacyUI)
            {
                LegacyScreenLayoutManager.ApplyToMachineGuiFrame(reactor);
            }

            // Keep keyboard WASD control locking identical to vanilla Reactor.UpdateHUDComponentSpecific
            if (reactor.GuiFrame.Rect.Contains(PlayerInput.MousePosition) &&
                !PlayerInput.KeyDown(InputType.Deselect) &&
                !PlayerInput.KeyHit(InputType.Deselect))
            {
                Character.DisableControls = true;
            }

            // Sample 25-point Legacy telemetry histories smoothly
            double now = Timing.TotalTime;
            if (state.LastSampleTime <= 0.0 || now - state.LastSampleTime >= GraphSampleInterval)
            {
                state.LastSampleTime = now;
                float outKw = reactor.CurrPowerConsumption < 0f ? -reactor.CurrPowerConsumption : 0f;
                ShiftPush(state.OutputGraph, outKw);
                ShiftPush(state.LoadGraph, MathF.Max(0f, reactor.Load));
                ShiftPush(state.FissionGraph, MathHelper.Clamp(reactor.FissionRate, 0f, 100f));
                ShiftPush(state.TurbineGraph, MathHelper.Clamp(reactor.TurbineOutput, 0f, 100f));
            }

            // Attach deterministic GUICustomComponent host inside Reactor.GuiFrame
            if (state.PanelHost == null || state.PanelHost.Parent != reactor.GuiFrame)
            {
                Reactor captured = reactor;
                state.PanelHost = new GUICustomComponent(
                    new RectTransform(Vector2.One, reactor.GuiFrame.RectTransform, Anchor.Center),
                    (sb, _) => DrawLegacyReactorPanel(sb, captured))
                {
                    UserData = "LegacyReactorPanelHost",
                    CanBeFocused = false
                };
                StyledReactorCount++;
            }
            state.PanelHost.Visible = true;
            _ = deltaTime;
        }
        catch (Exception ex)
        {
            RestoreOne(reactor);
            LegacyLogger.Warning($"LegacyReactorUIManager.SyncAndUpdate failed: {ex.Message}");
        }
    }

    private static void DrawLegacyReactorPanel(SpriteBatch sb, Reactor reactor)
    {
        if (!LegacyConfig.LegacyReactorUI || reactor?.GuiFrame == null || !reactor.GuiFrame.Visible) { return; }
        if (!States.TryGetValue(reactor, out ReactorUiState? state) || state == null) { return; }

        try
        {
            Rectangle frame = reactor.GuiFrame.Rect;
            if (frame.Width < 300 || frame.Height < 220) { return; }

            // 1. Authentic Legacy dark-metallic notched frame
            LegacyScreenLayoutManager.DrawLegacyNotchedFrame(sb, frame, alpha: 0.97f);

            int pad = Math.Max(14, GUI.IntScale(16f));
            int innerX = frame.X + pad;
            int innerY = frame.Y + pad;
            int innerW = frame.Width - pad * 2;
            int innerH = frame.Height - pad * 2;

            GUIFont? font = LegacySafeFontRenderer.ResolveReadyFont("Output", GUIStyle.SmallFont, GUIStyle.Font);
            GUIFont? headerFont = LegacySafeFontRenderer.ResolveReadyFont("REACTOR", GUIStyle.SubHeadingFont, GUIStyle.Font);

            bool inputAllowed = !GUI.PauseMenuOpen &&
                                !GUI.InputBlockingMenuOpen &&
                                !CrewManager.IsCommandInterfaceOpen &&
                                !GameSession.IsTabMenuOpen;
            bool clicked = inputAllowed && PlayerInput.PrimaryMouseButtonClicked();
            bool held = inputAllowed && PlayerInput.PrimaryMouseButtonHeld();
            if (!held)
            {
                state.DraggingFission = false;
                state.DraggingTurbine = false;
            }
            Point mouse = PlayerInput.MousePosition.ToPoint();

            int topH = (int)(innerH * 0.54f);
            int botY = innerY + topH + 10;
            int botH = Math.Max(80, innerH - topH - 10);

            int topLeftW = (int)(innerW * 0.54f);
            int topRightX = innerX + topLeftW + 12;
            int topRightW = Math.Max(140, innerW - topLeftW - 12);

            // =================================================================
            // 2. TOP-LEFT: LEGACY COMBINED RED OUTPUT + YELLOW LOAD GRAPH (400x250 proportions!)
            // =================================================================
            var mainGraphRect = new Rectangle(innerX, innerY + 18, topLeftW, Math.Max(60, topH - 20));
            if (font != null)
            {
                float outKw = MathF.Max(0f, -reactor.CurrPowerConsumption);
                LegacySafeFontRenderer.DrawString(sb, font, ClassicText.Format("reactor.output", "OUTPUT: {0} kW", (int)outKw), new Vector2(innerX + 2, innerY), LegacyOutputRed);
                LegacySafeFontRenderer.DrawString(sb, font, ClassicText.Format("reactor.load", "LOAD: {0} kW", (int)reactor.Load), new Vector2(innerX + topLeftW * 0.52f, innerY), LegacyLoadYellow);
            }

            float maxKw = MathF.Max(1000f, reactor.MaxPowerOutput);
            for (int i = 0; i < GraphSize; i++)
            {
                maxKw = MathF.Max(maxKw, MathF.Max(state.OutputGraph[i], state.LoadGraph[i]));
            }

            DrawOscilloscopeHousing(sb, mainGraphRect);
            DrawLegacyPolyline(sb, state.LoadGraph, mainGraphRect, maxKw, LegacyLoadYellow, 2.0f);
            DrawLegacyPolyline(sb, state.OutputGraph, mainGraphRect, maxKw, LegacyOutputRed, 2.0f);

            // =================================================================
            // 3. TOP-RIGHT: POWER / SCRAM, AUTOTEMP, TEMPERATURE BAR & WARNING LAMPS
            // =================================================================
            int ry = innerY;
            int btnH = Math.Max(26, GUI.IntScale(28f));

            // Power ON / SCRAM toggle button
            bool powerOn = reactor.PowerOn;
            string powerLabel = powerOn
                ? TextManager.Get("ReactorWarningSCRAM").Fallback("POWER: ON  [SCRAM]").Value
                : TextManager.Get("PowerLabel").Fallback("POWER: OFF  [START]").Value;
            Color powerAccent = powerOn ? new Color(92, 224, 128) : new Color(228, 92, 82);
            var powerRect = new Rectangle(topRightX, ry, topRightW, btnH);
            if (DrawLegacyToggleButton(sb, headerFont ?? font, powerRect, powerOn ? ClassicText.Get("reactor.on", "POWER ON") : ClassicText.Get("reactor.off", "POWER OFF"), powerAccent, powerOn, mouse, clicked))
            {
                reactor.PowerOn = !reactor.PowerOn;
                MarkReactorDirty(reactor);
            }
            _ = powerLabel;
            ry += btnH + 7;

            // [x] Automatic Temperature Control checkbox (exact Legacy Reactor.cs:115)
            int chkH = Math.Max(22, GUI.IntScale(22f));
            string autoLabel = TextManager.Get("ReactorAutoTemp").Fallback("Automatic Temp Control").Value;
            if (DrawLegacyCheckBox(sb, font, new Rectangle(topRightX, ry, topRightW, chkH), LegacySafeFontRenderer.TrimToWidth(autoLabel, font, topRightW - 24), reactor.AutoTemp, enabled: reactor.PowerOn, mouse, clicked))
            {
                reactor.AutoTemp = !reactor.AutoTemp;
                MarkReactorDirty(reactor);
            }
            ry += chkH + 7;

            // Temperature readout + color-graded Legacy temperature bar + Temp Boost [-]/[+]
            Vector2 optTemp = OptimalTempField?.GetValue(reactor) is Vector2 ot ? ot : new Vector2(30f, 70f);
            Vector2 allowTemp = AllowedTempField?.GetValue(reactor) is Vector2 at ? at : new Vector2(10f, 90f);
            int tempC = (int)(reactor.Temperature * 50f); // Classic 0..5000 deg display scale!
            if (font != null)
            {
                Color tCol = reactor.Temperature > allowTemp.Y ? LegacyOutputRed
                    : (reactor.Temperature > optTemp.Y ? LegacyFissionOrange
                    : (reactor.Temperature < optTemp.X ? LegacyTurbineBlue : new Color(115, 225, 138)));
                LegacySafeFontRenderer.DrawString(sb, font, ClassicText.Format("reactor.temp", "TEMP: {0} C  ({1}%)", tempC, (int)reactor.Temperature), new Vector2(topRightX, ry), tCol);
            }
            ry += 18;

            int boostBtnW = 22;
            var boostDownRect = new Rectangle(topRightX, ry, boostBtnW, 18);
            var boostUpRect = new Rectangle(topRightX + topRightW - boostBtnW, ry, boostBtnW, 18);
            var tempBarRect = new Rectangle(boostDownRect.Right + 4, ry, Math.Max(40, boostUpRect.Left - boostDownRect.Right - 8), 18);

            bool canBoost = reactor.PowerOn && reactor.AllowTemperatureBoost;
            if (DrawLegacyStepButton(sb, font, boostDownRect, "-", canBoost, mouse, clicked))
            {
                InvokeTempBoost(reactor, -25f);
            }
            DrawLegacyTemperatureBar(sb, tempBarRect, reactor.Temperature, optTemp);
            if (DrawLegacyStepButton(sb, font, boostUpRect, "+", canBoost, mouse, clicked))
            {
                InvokeTempBoost(reactor, 25f);
            }
            ry += 25;

            // Compact 2x4 Legacy Warning Lamps (preserves ALL 8 modern reactor warnings cleanly!)
            bool blink = Timing.TotalTime % 0.5 < 0.25 && reactor.PowerOn;
            float prevFuel = PrevAvailableFuelField?.GetValue(reactor) is float pf ? pf : reactor.AvailableFuel;
            float meltTimer = MeltdownTimerField?.GetValue(reactor) is float mt ? mt : 0f;
            float outPower = -reactor.CurrPowerConsumption;

            (string Label, bool Active, bool Critical)[] lamps =
            {
                (ClassicText.Get("reactor.lowtemp", "LOW TEMP"), reactor.Temperature < optTemp.X && blink, false),
                (ClassicText.Get("reactor.hot", "OVERHEAT"), reactor.Temperature > optTemp.Y && blink, true),
                (ClassicText.Get("reactor.melt", "MELTDOWN"), meltTimer > reactor.MeltdownDelay * 0.45f || (reactor.Item.Condition <= 0f && blink), true),
                (ClassicText.Get("reactor.scram", "SCRAM"), reactor.Temperature > 0.1f && !reactor.PowerOn, false),
                (ClassicText.Get("reactor.lowout", "LOW OUT"), outPower < reactor.Load * 0.9f && blink, false),
                (ClassicText.Get("reactor.highout", "HIGH OUT"), outPower > reactor.Load * 1.1f && blink, true),
                (ClassicText.Get("reactor.lowfuel", "LOW FUEL"), prevFuel < reactor.FissionRate && blink, false),
                (ClassicText.Get("reactor.nofuel", "NO FUEL"), prevFuel < reactor.FissionRate * 0.01f && blink, true)
            };

            int lampCols = 2;
            int lampRows = 4;
            int lampAvailH = Math.Max(44, (innerY + topH) - ry);
            int lampH = Math.Max(13, (lampAvailH - (lampRows - 1) * 3) / lampRows);
            int lampW = (topRightW - 4) / lampCols;

            for (int idx = 0; idx < lamps.Length; idx++)
            {
                int c = idx % lampCols;
                int r = idx / lampCols;
                var lr = new Rectangle(topRightX + c * (lampW + 4), ry + r * (lampH + 3), lampW, lampH);
                var (lText, lActive, lCrit) = lamps[idx];

                Color bg = lActive
                    ? (lCrit ? new Color(165, 34, 30, 235) : new Color(155, 112, 24, 235))
                    : new Color(10, 15, 22, 210);
                Color border = lActive
                    ? (lCrit ? new Color(255, 95, 85) : new Color(250, 210, 82))
                    : LegacyBoxBorder * 0.55f;
                Color txtCol = lActive ? Color.White : LegacyDisabledText;

                GUI.DrawRectangle(sb, lr, bg, isFilled: true);
                GUI.DrawRectangle(sb, lr, border, isFilled: false, thickness: 1f);
                if (font != null)
                {
                    Vector2 ts = font.MeasureString(lText);
                    LegacySafeFontRenderer.DrawString(sb, font, lText, new Vector2(lr.Center.X - ts.X * 0.5f, lr.Center.Y - ts.Y * 0.5f), txtCol);
                }
            }

            // =================================================================
            // 4. BOTTOM-LEFT: ORANGE FISSION RATE GRAPH + [-]/[+] + SLIDER
            // =================================================================
            int halfW = (innerW - 14) / 2;
            var fissionArea = new Rectangle(innerX, botY, halfW, botH);
            Vector2 optFission = OptimalFissionField?.GetValue(reactor) is Vector2 of ? of : new Vector2(20f, 70f);
            bool manualAllowed = reactor.PowerOn && !reactor.AutoTemp;

            DrawControlGraphPanel(
                sb,
                font,
                fissionArea,
                ClassicText.Format("reactor.fission", "FISSION RATE: {0}%  (TGT {1}%)", (int)reactor.FissionRate, (int)reactor.TargetFissionRate),
                LegacyFissionOrange,
                state.FissionGraph,
                reactor.TargetFissionRate,
                optFission,
                manualAllowed,
                mouse,
                clicked,
                held,
                ref state.DraggingFission,
                newTarget =>
                {
                    reactor.TargetFissionRate = MathHelper.Clamp(newTarget, 0f, 100f);
                    if (reactor.FissionRateScrollBar != null)
                    {
                        reactor.FissionRateScrollBar.BarScroll = reactor.TargetFissionRate / 100f;
                    }
                    MarkReactorDirty(reactor);
                });

            // =================================================================
            // 5. BOTTOM-RIGHT: LIGHTBLUE TURBINE / COOLING GRAPH + [-]/[+] + SLIDER
            // =================================================================
            var turbineArea = new Rectangle(innerX + halfW + 14, botY, innerW - halfW - 14, botH);
            Vector2 optTurbine = OptimalTurbineField?.GetValue(reactor) is Vector2 otu ? otu : new Vector2(0f, 100f);

            DrawControlGraphPanel(
                sb,
                font,
                turbineArea,
                ClassicText.Format("reactor.turbine", "TURBINE / COOLING: {0}%  (TGT {1}%)", (int)reactor.TurbineOutput, (int)reactor.TargetTurbineOutput),
                LegacyTurbineBlue,
                state.TurbineGraph,
                reactor.TargetTurbineOutput,
                optTurbine,
                manualAllowed,
                mouse,
                clicked,
                held,
                ref state.DraggingTurbine,
                newTarget =>
                {
                    reactor.TargetTurbineOutput = MathHelper.Clamp(newTarget, 0f, 100f);
                    if (reactor.TurbineOutputScrollBar != null)
                    {
                        reactor.TurbineOutputScrollBar.BarScroll = reactor.TargetTurbineOutput / 100f;
                    }
                    MarkReactorDirty(reactor);
                });
        }
        catch (Exception ex)
        {
            LegacyLogger.Warning($"LegacyReactorUIManager.DrawLegacyReactorPanel failed: {ex.Message}");
        }
    }

    private static void DrawControlGraphPanel(
        SpriteBatch sb,
        GUIFont? font,
        Rectangle area,
        string header,
        Color traceColor,
        float[] history,
        float targetValue,
        Vector2 optimalRange,
        bool manualEnabled,
        Point mouse,
        bool clicked,
        bool held,
        ref bool dragging,
        Action<float> onSetTarget)
    {
        int stepBtnW = 24;
        int headerH = 20;
        var minusRect = new Rectangle(area.Right - stepBtnW * 2 - 4, area.Y, stepBtnW, headerH);
        var plusRect = new Rectangle(area.Right - stepBtnW, area.Y, stepBtnW, headerH);

        if (font != null)
        {
            LegacySafeFontRenderer.DrawString(sb, font, LegacySafeFontRenderer.TrimToWidth(header, font, minusRect.Left - area.X - 6), new Vector2(area.X + 2, area.Y + 2), traceColor);
        }

        if (DrawLegacyStepButton(sb, font, minusRect, "-", manualEnabled, mouse, clicked))
        {
            onSetTarget(targetValue - 5f);
        }
        if (DrawLegacyStepButton(sb, font, plusRect, "+", manualEnabled, mouse, clicked))
        {
            onSetTarget(targetValue + 5f);
        }

        int sliderH = 18;
        var graphRect = new Rectangle(area.X, area.Y + headerH + 4, area.Width, Math.Max(36, area.Height - headerH - sliderH - 10));
        var sliderRect = new Rectangle(area.X, graphRect.Bottom + 5, area.Width, sliderH);

        DrawOscilloscopeHousing(sb, graphRect);

        // Subtle green optimal-zone horizontal band inside the oscilloscope
        float optLow = MathHelper.Clamp(optimalRange.X / 100f, 0f, 1f);
        float optHigh = MathHelper.Clamp(optimalRange.Y / 100f, 0f, 1f);
        if (optHigh > optLow + 0.01f)
        {
            int yTop = graphRect.Bottom - (int)(optHigh * graphRect.Height);
            int yBot = graphRect.Bottom - (int)(optLow * graphRect.Height);
            GUI.DrawRectangle(sb, new Rectangle(graphRect.X + 1, yTop, graphRect.Width - 2, Math.Max(2, yBot - yTop)), new Color(64, 196, 102, 34), isFilled: true);
        }

        DrawLegacyPolyline(sb, history, graphRect, 100f, traceColor, 2.0f);

        // Interactive Legacy horizontal bar slider beneath the graph
        GUI.DrawRectangle(sb, sliderRect, new Color(8, 13, 20, 232), isFilled: true);
        if (optHigh > optLow + 0.01f)
        {
            int ox1 = sliderRect.X + (int)(optLow * sliderRect.Width);
            int ox2 = sliderRect.X + (int)(optHigh * sliderRect.Width);
            GUI.DrawRectangle(sb, new Rectangle(ox1, sliderRect.Y + 1, Math.Max(2, ox2 - ox1), sliderRect.Height - 2), new Color(64, 196, 102, 55), isFilled: true);
        }

        float fillFrac = MathHelper.Clamp(targetValue / 100f, 0f, 1f);
        int fillW = (int)(fillFrac * (sliderRect.Width - 4));
        if (fillW > 0)
        {
            GUI.DrawRectangle(sb, new Rectangle(sliderRect.X + 2, sliderRect.Y + 3, fillW, sliderRect.Height - 6), traceColor * (manualEnabled ? 0.78f : 0.35f), isFilled: true);
        }

        int handleX = sliderRect.X + 2 + fillW;
        GUI.DrawRectangle(sb, new Rectangle(handleX - 3, sliderRect.Y + 1, 6, sliderRect.Height - 2), manualEnabled ? Color.White : LegacyDisabledText, isFilled: true);
        GUI.DrawRectangle(sb, sliderRect, manualEnabled && sliderRect.Contains(mouse) ? traceColor : LegacyBoxBorder, isFilled: false, thickness: 1f);

        if (manualEnabled)
        {
            if (clicked && sliderRect.Contains(mouse))
            {
                dragging = true;
            }
            if (dragging && held)
            {
                float frac = MathHelper.Clamp((float)(mouse.X - sliderRect.X) / Math.Max(1, sliderRect.Width), 0f, 1f);
                onSetTarget(frac * 100f);
            }
        }
    }

    private static void DrawLegacyTemperatureBar(SpriteBatch sb, Rectangle rect, float temp, Vector2 optimalRange)
    {
        GUI.DrawRectangle(sb, rect, new Color(8, 12, 18, 235), isFilled: true);

        float frac = MathHelper.Clamp(temp / 100f, 0f, 1f);
        int fillW = (int)(frac * (rect.Width - 2));
        if (fillW > 0)
        {
            Color fillCol = temp < 25f
                ? Color.Lerp(Color.RoyalBlue, LegacyTurbineBlue, temp / 25f)
                : (temp < 65f
                    ? Color.Lerp(LegacyTurbineBlue, new Color(88, 215, 118), (temp - 25f) / 40f)
                    : Color.Lerp(LegacyFissionOrange, LegacyOutputRed, MathHelper.Clamp((temp - 65f) / 25f, 0f, 1f)));
            GUI.DrawRectangle(sb, new Rectangle(rect.X + 1, rect.Y + 2, fillW, rect.Height - 4), fillCol, isFilled: true);
        }

        // Optimal range vertical marker ticks
        int xLow = rect.X + (int)(MathHelper.Clamp(optimalRange.X / 100f, 0f, 1f) * rect.Width);
        int xHigh = rect.X + (int)(MathHelper.Clamp(optimalRange.Y / 100f, 0f, 1f) * rect.Width);
        GUI.DrawLine(sb, new Vector2(xLow, rect.Y), new Vector2(xLow, rect.Bottom), Color.White * 0.85f, width: 1.5f);
        GUI.DrawLine(sb, new Vector2(xHigh, rect.Y), new Vector2(xHigh, rect.Bottom), Color.White * 0.85f, width: 1.5f);
        GUI.DrawRectangle(sb, rect, LegacyBoxBorder, isFilled: false, thickness: 1f);
    }

    private static void DrawOscilloscopeHousing(SpriteBatch sb, Rectangle r)
    {
        GUI.DrawRectangle(sb, r, LegacyScopeBg, isFilled: true);
        for (int i = 1; i <= 3; i++)
        {
            int gy = r.Y + (r.Height * i) / 4;
            GUI.DrawLine(sb, new Vector2(r.X + 1, gy), new Vector2(r.Right - 1, gy), LegacyScopeGrid, width: 1f);
        }
        for (int i = 1; i <= 3; i++)
        {
            int gx = r.X + (r.Width * i) / 4;
            GUI.DrawLine(sb, new Vector2(gx, r.Y + 1), new Vector2(gx, r.Bottom - 1), LegacyScopeGrid * 0.65f, width: 1f);
        }
        GUI.DrawRectangle(sb, r, new Color(165, 185, 200, 190), isFilled: false, thickness: 1f);
    }

    private static void DrawLegacyPolyline(SpriteBatch sb, float[] values, Rectangle r, float maxVal, Color color, float width)
    {
        if (maxVal <= 0.001f || values.Length < 2) { return; }
        float stepX = (float)(r.Width - 4) / (values.Length - 1);
        for (int i = 0; i < values.Length - 1; i++)
        {
            float v0 = MathHelper.Clamp(values[i] / maxVal, 0f, 1f);
            float v1 = MathHelper.Clamp(values[i + 1] / maxVal, 0f, 1f);
            var p0 = new Vector2(r.X + 2 + i * stepX, r.Bottom - 2 - v0 * (r.Height - 4));
            var p1 = new Vector2(r.X + 2 + (i + 1) * stepX, r.Bottom - 2 - v1 * (r.Height - 4));
            GUI.DrawLine(sb, p0, p1, color, width: width);
        }
    }

    private static bool DrawLegacyToggleButton(SpriteBatch sb, GUIFont? font, Rectangle rect, string label, Color accent, bool active, Point mouse, bool clicked)
    {
        bool hovered = rect.Contains(mouse);
        Color bg = hovered ? Color.Lerp(LegacyBoxHover, accent, 0.25f) : Color.Lerp(LegacyBoxFill, accent, active ? 0.20f : 0.10f);
        GUI.DrawRectangle(sb, rect, bg, isFilled: true);
        GUI.DrawRectangle(sb, rect, hovered ? Color.White : accent, isFilled: false, thickness: 1.5f);
        if (font != null)
        {
            Vector2 ts = font.MeasureString(label);
            LegacySafeFontRenderer.DrawString(sb, font, label, new Vector2(rect.Center.X - ts.X * 0.5f, rect.Center.Y - ts.Y * 0.5f), hovered ? Color.White : accent);
        }
        if (hovered && clicked)
        {
            SoundPlayer.PlayUISound(GUISoundType.UISwitch);
            return true;
        }
        return false;
    }

    private static bool DrawLegacyCheckBox(SpriteBatch sb, GUIFont? font, Rectangle rowRect, string label, bool isChecked, bool enabled, Point mouse, bool clicked)
    {
        bool hovered = enabled && rowRect.Contains(mouse);
        int bs = Math.Min(16, rowRect.Height - 4);
        var box = new Rectangle(rowRect.X + 2, rowRect.Center.Y - bs / 2, bs, bs);
        GUI.DrawRectangle(sb, box, hovered ? LegacyBoxHover : LegacyBoxFill, isFilled: true);
        GUI.DrawRectangle(sb, box, enabled ? (hovered ? LegacyTurbineBlue : LegacyBoxBorder) : LegacyBoxBorder * 0.45f, isFilled: false, thickness: 1f);
        if (isChecked)
        {
            GUI.DrawRectangle(sb, new Rectangle(box.X + 3, box.Y + 3, Math.Max(4, box.Width - 6), Math.Max(4, box.Height - 6)), enabled ? LegacyTurbineBlue : LegacyDisabledText, isFilled: true);
        }
        if (font != null)
        {
            Vector2 ts = font.MeasureString(label);
            LegacySafeFontRenderer.DrawString(sb, font, label, new Vector2(box.Right + 7, rowRect.Center.Y - ts.Y * 0.5f), !enabled ? LegacyDisabledText : (hovered ? Color.White : LegacyLabelText));
        }
        if (hovered && clicked)
        {
            SoundPlayer.PlayUISound(GUISoundType.Select);
            return true;
        }
        return false;
    }

    private static bool DrawLegacyStepButton(SpriteBatch sb, GUIFont? font, Rectangle rect, string label, bool enabled, Point mouse, bool clicked)
    {
        bool hovered = enabled && rect.Contains(mouse);
        GUI.DrawRectangle(sb, rect, hovered ? LegacyBoxHover : LegacyBoxFill, isFilled: true);
        GUI.DrawRectangle(sb, rect, enabled ? (hovered ? Color.White : LegacyBoxBorder) : LegacyBoxBorder * 0.4f, isFilled: false, thickness: 1f);
        if (font != null)
        {
            Vector2 ts = font.MeasureString(label);
            LegacySafeFontRenderer.DrawString(sb, font, label, new Vector2(rect.Center.X - ts.X * 0.5f, rect.Center.Y - ts.Y * 0.5f), enabled ? (hovered ? Color.White : LegacyLabelText) : LegacyDisabledText);
        }
        if (hovered && clicked)
        {
            SoundPlayer.PlayUISound(GUISoundType.Select);
            return true;
        }
        return false;
    }

    private static void MarkReactorDirty(Reactor reactor)
    {
        UnsentChangesField?.SetValue(reactor, true);
        if (LastUserField != null && Character.Controlled != null)
        {
            LastUserField.SetValue(reactor, Character.Controlled);
        }
    }

    private static void InvokeTempBoost(Reactor reactor, float amount)
    {
        UnsentChangesField?.SetValue(reactor, true);
        SendUpdateTimerField?.SetValue(reactor, 0f);
        ApplyTempBoostMethod?.Invoke(reactor, new object[] { amount });
    }

    private static void ShiftPush(float[] arr, float val)
    {
        for (int i = 0; i < arr.Length - 1; i++)
        {
            arr[i] = arr[i + 1];
        }
        arr[arr.Length - 1] = val;
    }


    public static void RestoreOne(Reactor? reactor)
    {
        if (reactor == null || !States.TryGetValue(reactor, out var state)) { return; }
        Release(reactor, state);
        for (int i = TrackedReactors.Count - 1; i >= 0; i--)
        {
            if (!TrackedReactors[i].TryGetTarget(out var tracked) || tracked == reactor)
            {
                TrackedReactors.RemoveAt(i);
            }
        }
    }

    private static void Release(Reactor reactor, ReactorUiState state)
    {
        if (state.NativePanel != null) { state.NativePanel.Visible = state.SavedPaddedVisible; }
        if (state.PanelHost is { } host)
        {
            host.Visible = false;
            host.OnDraw = null;
            host.RemoveFromGUIUpdateList();
            host.Parent?.RemoveChild(host);
            StyledReactorCount--;
        }
        States.Remove(reactor);
    }

    internal static void ReleaseSubmarine(Submarine sub)
    {
        for (int i = TrackedReactors.Count - 1; i >= 0; i--)
        {
            if (TrackedReactors[i].TryGetTarget(out var reactor))
            {
                if (reactor.Item?.Submarine != sub) { continue; }
                if (States.TryGetValue(reactor, out var state)) { Release(reactor, state); }
            }
            TrackedReactors.RemoveAt(i);
        }
    }

    public static void RestoreAll()
    {
        foreach (var weak in TrackedReactors)
        {
            if (weak.TryGetTarget(out var reactor) && States.TryGetValue(reactor, out var state))
            {
                Release(reactor, state);
            }
        }
        TrackedReactors.Clear();
        StyledReactorCount = 0;
    }

}

[HarmonyPatch(typeof(Reactor))]
internal static class LegacyReactorUIPatches
{
    [HarmonyPatch("RemoveComponentSpecific", new Type[] { })]
    [HarmonyPrefix]
    private static void RemovePrefix(Reactor __instance) =>
        MainThreadDispatcher.RunAndWait(() => LegacyReactorUIManager.RestoreOne(__instance));

    [HarmonyPatch(nameof(Reactor.UpdateHUDComponentSpecific))]
    [HarmonyPostfix]
    private static void UpdateHUDPostfix(Reactor __instance, float deltaTime)
    {
        LegacyReactorUIManager.SyncAndUpdate(__instance, deltaTime);
    }
}
