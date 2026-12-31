using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Barotrauma;
using Barotrauma.Items.Components;
using BarotraumaLegacyRestoration.Configuration;
using BarotraumaLegacyRestoration.Core;
using BarotraumaLegacyRestoration.UI;
using FarseerPhysics;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace BarotraumaLegacyRestoration.HUD;

/// <summary>
/// Full authentic Barotrauma Legacy Navigation Terminal UI restoration &amp; Navigation/Status Monitor
/// separation (ported from BarotraumaLegacy BarotraumaClient/Source/Items/Components/Machines/Steering.cs
/// &amp; Radar.cs), gated independently by LegacyConfig.LegacyNavigation (Client-only, NoSync):
///   - Correct HudLayer Z-order (Item.UpdateHUD sorts descending by HudLayer: Steering=-1 draws BEFORE
///     Sonar=-2): BackdropHost attaches to steering.GuiFrame (-1, SetAsFirstChild) while ControlsHost
///     and transparent left/right input-focus shields attach to siblingSonar.GuiFrame (-2, topmost!).
///   - Top-left: high-contrast Legacy checkboxes ([x] Active Sonar, [x] Autopilot, Maintain Position / Start / End).
///   - Bottom-left: crisp phosphor-green Velocity X, Velocity Y, Depth, and Mode readouts.
///   - Center reticle: exact Legacy Steering.cs Gray current velocity line, LightGray target vector + 10x10 White
///     square handle + 20x20 Red hover outline box (plus Legacy orange Maintain Position crosshair).
///   - Right strip: compact Legacy-styled modern sonar controls (Zoom [-/+], Directional Ping, Mineral Scanner,
///     Dock/Undock + 4-way nudge pad) + dynamic non-overlapping CustomInterface auxiliary button panel.
///   - Strict Navigation vs Status Monitor separation:
///       * Navigation Terminal NEVER displays linked MiniMap simultaneously.
///       * On all subs with a dedicated Status Monitor (all 17 vanilla main subs + Legacy main subs),
///         MiniMap is completely absent from Navigation Terminal.
///       * ONLY on small shuttles / subs lacking any dedicated Status Monitor does Navigation Terminal show
///         a compact [STATUS]/[NAV] tab switch that cleanly swaps the center scope for live diagnostics.
///       * Status Monitor strips linked Steering/Sonar/CustomInterface so it displays pure hull, flooding,
///         damage, fire, equipment, and power diagnostics (UseAlternativeLayout = false).
///       * Standalone Sonar Monitor &amp; Handheld Sonar remain 100% untouched.
///   - 100% reversible at runtime: toggling LegacyNavigation OFF immediately restores vanilla modern layouts.
/// </summary>
internal static class LegacyNavigationUI
{
    private sealed class RectSnapshot
    {
        public Vector2 RelativeSize;
        public Vector2 RelativeOffset;
        public Point AbsoluteOffset;
        public Point MinSize;
        public Point MaxSize;
        public Anchor Anchor;
        public Pivot Pivot;
        public ScaleBasis ScaleBasis;
        public bool WasVisible;
        public bool Captured;
    }

    private sealed class NavUiState
    {
        public bool Applied;
        public int LastScreenW;
        public int LastScreenH;
        public int LastScale;
        public WeakReference<GUIFrame>? LastSteeringGuiFrame;
        public WeakReference<GUIFrame>? LastSonarGuiFrame;
        public RectSnapshot SteeringFrameSnap = new();
        public RectSnapshot SteerAreaSnap = new();
        public RectSnapshot SonarFrameSnap = new();
        public RectSnapshot SonarViewSnap = new();
        public RectSnapshot CustomInterfaceSnap = new();
        public bool SavedControlContainerVisible = true;
        public bool SavedStatusContainerVisible = true;
        public bool SavedDockingContainerVisible = true;
        public bool SavedTipContainerVisible = true;
        public bool SavedSonarControlContainerVisible = true;
        public bool CapturedVisibility;
        public bool Tracked;
        public bool StatusTabOpen;
        // Refreshed during layout on every HUD update. No long-lived ship references.
        public bool HasStatusMonitor;
        public GUICustomComponent? BackdropHost;
        public GUICustomComponent? ControlsHost;
        public GUIFrame? LeftFocusShield;
        public GUIFrame? RightFocusShield;
        // PR-4: clickable regions recorded by the Draw path; consumed exactly once by the Update path.
        public readonly LegacyPointerActions Controls = new();
        public Rectangle DrawnFrame;
        public int DrawnScale;
    }

    private sealed class StatusMonitorState
    {
        public GUICustomComponent? BackdropHost;
        public WeakReference<GUIFrame>? LastFrame;
        public bool Tracked;
    }

    private static readonly Identifier OxygenGenTag = "oxygengenerator".ToIdentifier();
    private static readonly List<Hull> PooledDiagHulls = new(8);
    private static readonly List<Item> PooledDiagMachines = new(32);
    private static Submarine? cachedDiagSub;
    private static double lastDiagRefreshTime;

    private static readonly ConditionalWeakTable<Steering, NavUiState> States = new();
    private static readonly List<WeakReference<Steering>> TrackedSteerings = new();
    private static readonly ConditionalWeakTable<MiniMap, StatusMonitorState> StatusMonitorStates = new();
    private static readonly List<WeakReference<MiniMap>> TrackedStatusMonitors = new();

    private static readonly Type? SonarType = AccessTools.TypeByName("Barotrauma.Items.Components.Sonar");
    private static readonly Type? CustomInterfaceType = AccessTools.TypeByName("Barotrauma.Items.Components.CustomInterface");

    // Item activeHUDs accessor for clean Navigation vs Status Monitor separation
    internal static readonly AccessTools.FieldRef<Item, List<ItemComponent>> ActiveHudsField =
        AccessTools.FieldRefAccess<Item, List<ItemComponent>>("activeHUDs");

    // Steering reflection accessors
    private static readonly FieldInfo? SteerAreaField = AccessTools.Field(typeof(Steering), "steerArea");
    private static readonly FieldInfo? StatusContainerField = AccessTools.Field(typeof(Steering), "statusContainer");
    private static readonly FieldInfo? DockingContainerField = AccessTools.Field(typeof(Steering), "dockingContainer");
    private static readonly FieldInfo? DockingButtonField = AccessTools.Field(typeof(Steering), "dockingButton");
    private static readonly FieldInfo? TipContainerField = AccessTools.Field(typeof(Steering), "tipContainer");
    private static readonly FieldInfo? ConnectedPortsField = AccessTools.Field(typeof(Steering), "connectedPorts");
    private static readonly FieldInfo? UnsentChangesField = AccessTools.Field(typeof(Steering), "unsentChanges");
    private static readonly FieldInfo? UserField = AccessTools.Field(typeof(Steering), "user");
    private static readonly FieldInfo? ControlledSubField = AccessTools.Field(typeof(Steering), "controlledSub");
    private static readonly FieldInfo? PosToMaintainField = AccessTools.Field(typeof(Steering), "posToMaintain");
    private static readonly FieldInfo? PressureWarningTextField = AccessTools.Field(typeof(Steering), "pressureWarningText");
    private static readonly FieldInfo? IceSpireWarningTextField = AccessTools.Field(typeof(Steering), "iceSpireWarningText");
    private static readonly MethodInfo? NudgeButtonClickedMethod = AccessTools.Method(typeof(Steering), "NudgeButtonClicked");

    // Sibling Sonar reflection accessors (Sonar is internal in Barotrauma.dll)
    private static readonly FieldInfo? SonarControlContainerField = SonarType != null ? AccessTools.Field(SonarType, "controlContainer") : null;
    private static readonly FieldInfo? SonarViewField = SonarType != null ? AccessTools.Field(SonarType, "sonarView") : null;
    private static readonly FieldInfo? SonarUnsentChangesField = SonarType != null ? AccessTools.Field(SonarType, "unsentChanges") : null;
    private static readonly FieldInfo? SonarCorrectionTimerField = SonarType != null ? AccessTools.Field(SonarType, "correctionTimer") : null;
    private static readonly FieldInfo? SonarUseDirectionalPingField = SonarType != null ? AccessTools.Field(SonarType, "useDirectionalPing") : null;
    private static readonly PropertyInfo? SonarCurrentModeProp = SonarType != null ? AccessTools.Property(SonarType, "CurrentMode") : null;
    private static readonly PropertyInfo? SonarZoomProp = SonarType != null ? AccessTools.Property(SonarType, "Zoom") : null;
    private static readonly PropertyInfo? SonarHasMineralScannerProp = SonarType != null ? AccessTools.Property(SonarType, "HasMineralScanner") : null;
    private static readonly PropertyInfo? SonarUseMineralScannerProp = SonarType != null ? AccessTools.Property(SonarType, "UseMineralScanner") : null;
    private static readonly PropertyInfo? SonarDisplayScaleProp = SonarType != null ? AccessTools.Property(SonarType, "DisplayScale") : null;
    private static readonly MethodInfo? SonarUpdateGuiElementsMethod = SonarType != null ? AccessTools.Method(SonarType, "UpdateGUIElements") : null;

    // CustomInterface reflection accessors
    private static readonly FieldInfo? CustomInterfaceElementsField = CustomInterfaceType != null ? AccessTools.Field(CustomInterfaceType, "uiElements") : null;
    private static readonly FieldInfo? CustomInterfaceContainerField = CustomInterfaceType != null ? AccessTools.Field(CustomInterfaceType, "uiElementContainer") : null;

    // High-contrast industrial palette matching Barotrauma Legacy Steering.cs
    private static readonly Color LegacyGreenReadout = new(132, 242, 152);
    private static readonly Color LegacyLabelText = new(220, 234, 244);
    private static readonly Color LegacyDisabledText = new(136, 154, 168);
    private static readonly Color LegacyAccentCyan = new(148, 214, 248);
    private static readonly Color LegacyBoxFill = new(16, 24, 34, 238);
    private static readonly Color LegacyBoxBorder = new(116, 150, 176, 242);
    private static readonly Color LegacyBoxHover = new(34, 56, 78, 248);
    private static readonly Color LegacyCheckFill = new(126, 224, 255, 255);
    private static readonly Color LegacyWarnAmber = new(242, 194, 92);
    private static readonly Color LegacyDangerRed = new(242, 92, 82);

    internal static int StyledTerminalCount { get; private set; }
    internal static int SeparatedHudFilterCount { get; private set; }

    public static void Init()
    {
        StyledTerminalCount = 0;
        SeparatedHudFilterCount = 0;
    }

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

    internal static ItemComponent? GetSiblingSonar(Item? item)
    {
        if (item == null || SonarType == null) { return null; }
        foreach (ItemComponent comp in item.Components)
        {
            if (comp != null && SonarType.IsInstanceOfType(comp))
            {
                return comp;
            }
        }
        return null;
    }

    internal static ItemComponent? GetSiblingCustomInterface(Item? item)
    {
        if (item == null || CustomInterfaceType == null) { return null; }
        foreach (ItemComponent comp in item.Components)
        {
            if (comp != null && CustomInterfaceType.IsInstanceOfType(comp))
            {
                return comp;
            }
        }
        return null;
    }

    internal static bool HasComponent<T>(Item? item) where T : ItemComponent
    {
        if (item == null) { return false; }
        var comps = item.Components;
        if (comps == null) { return false; }
        foreach (ItemComponent c in comps)
        {
            if (c is T) { return true; }
        }
        return false;
    }

    internal static bool IsSonarComponent(ItemComponent? comp)
        => comp != null && SonarType != null && SonarType.IsInstanceOfType(comp);

    internal static bool IsCustomInterfaceComponent(ItemComponent? comp)
        => comp != null && CustomInterfaceType != null && CustomInterfaceType.IsInstanceOfType(comp);

    /// <summary>
    /// Returns true if the given submarine has a dedicated standalone Status Monitor (MiniMap device
    /// distinct from Navigation Terminal). True on all 17 vanilla playable submarines + Vellamo, AegirMarkIII,
    /// Nehalennia; false on small shuttles (Hemulen, Selkie, Venture, TheBlindCarp, TheNibbler) where a compact
    /// [STATUS] tab toggle inside Navigation Terminal preserves player access to submarine diagnostics.
    /// </summary>
    internal static bool SubmarineHasSeparateStatusMonitor(Submarine? sub)
    {
        if (sub == null) { return false; }
        foreach (Item it in Item.ItemList)
        {
            if (it == null || it.Removed || it.Submarine != sub) { continue; }
            if (HasComponent<MiniMap>(it) && !HasComponent<Steering>(it))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Enforces strict Navigation Terminal vs Status Monitor separation on activeHUDs:
    ///   - Navigation Terminal (has Steering): never displays MiniMap simultaneously.
    ///   - Status Monitor (has MiniMap, no Steering): never displays Steering, Sonar, or CustomInterface.
    ///   - Standalone Sonar Monitor &amp; Handheld Sonar: completely untouched.
    /// </summary>
    internal static bool FilterActiveHudsForSeparation(Item? item)
    {
        if (!LegacyConfig.LegacyNavigation || item == null) { return false; }

        bool hasSteering = HasComponent<Steering>(item);
        bool hasMiniMap = HasComponent<MiniMap>(item);
        if (!hasSteering && !hasMiniMap) { return false; }

        List<ItemComponent>? huds = ActiveHudsField(item);
        if (huds == null || huds.Count == 0) { return false; }

        int removed = 0;
        if (hasSteering)
        {
            // Navigation Terminal: NEVER show linked or embedded MiniMap simultaneously!
            removed = huds.RemoveAll(c => c is MiniMap);
        }
        else if (hasMiniMap)
        {
            // Dedicated Status Monitor: show ONLY pure diagnostics (MiniMap), never linked Steering/Sonar/CustomInterface!
            removed = huds.RemoveAll(c => c is Steering || IsSonarComponent(c) || IsCustomInterfaceComponent(c));
        }

        if (removed > 0)
        {
            SeparatedHudFilterCount++;
            return true;
        }
        return false;
    }

    internal static void SyncStatusMonitorLayout(MiniMap? miniMap)
    {
        if (miniMap?.GuiFrame == null) { return; }

        if (!LegacyConfig.LegacyNavigation)
        {
            RestoreStatusMonitor(miniMap);
            return;
        }

        try
        {
            // Ensure dedicated Status Monitor uses full centered standalone layout (never squeezed side-by-side)
            if (miniMap.UseAlternativeLayout)
            {
                miniMap.UseAlternativeLayout = false;
            }

            StatusMonitorState st = StatusMonitorStates.GetOrCreateValue(miniMap);
            if (!st.Tracked)
            {
                TrackedStatusMonitors.Add(new WeakReference<MiniMap>(miniMap));
                st.Tracked = true;
            }

            GUIFrame? prevFrame = null;
            st.LastFrame?.TryGetTarget(out prevFrame);
            if (!ReferenceEquals(prevFrame, miniMap.GuiFrame))
            {
                st.BackdropHost = null;
                st.LastFrame = new WeakReference<GUIFrame>(miniMap.GuiFrame);
            }

            if (st.BackdropHost == null || st.BackdropHost.Parent != miniMap.GuiFrame)
            {
                MiniMap captured = miniMap;
                st.BackdropHost = new GUICustomComponent(
                    new RectTransform(Vector2.One, miniMap.GuiFrame.RectTransform, Anchor.Center),
                    (sb, _) =>
                    {
                        if (!LegacyConfig.LegacyNavigation || captured?.GuiFrame == null || !captured.GuiFrame.Visible) { return; }
                        Rectangle r = captured.GuiFrame.Rect;
                        if (r.Width < 120 || r.Height < 120) { return; }
                        LegacyScreenLayoutManager.DrawLegacyNotchedFrame(sb, r, alpha: 0.94f);
                    })
                {
                    UserData = "LegacyStatusMonitorBackdrop",
                    CanBeFocused = false
                };
                st.BackdropHost.RectTransform.SetAsFirstChild();
            }
            st.BackdropHost.Visible = true;
        }
        catch (Exception ex)
        {
            LegacyLogger.Warning($"LegacyNavigationUI.SyncStatusMonitorLayout failed: {ex.Message}");
        }
    }

    internal static void SyncLayout(Steering? steering)
    {
        if (steering?.GuiFrame == null) { return; }

        if (!LegacyConfig.LegacyNavigation)
        {
            RestoreOne(steering);
            return;
        }

        try
        {
            NavUiState state = States.GetOrCreateValue(steering);
            if (!state.Tracked)
            {
                TrackedSteerings.Add(new WeakReference<Steering>(steering));
                state.Tracked = true;
            }

            ItemComponent? siblingSonar = GetSiblingSonar(steering.Item);
            GUIComponent? steerArea = SteerAreaField?.GetValue(steering) as GUIComponent;
            GUIComponent? statusContainer = StatusContainerField?.GetValue(steering) as GUIComponent;
            GUIComponent? dockingContainer = DockingContainerField?.GetValue(steering) as GUIComponent;
            GUIComponent? tipContainer = TipContainerField?.GetValue(steering) as GUIComponent;
            GUIComponent? sonarControlContainer = siblingSonar != null ? SonarControlContainerField?.GetValue(siblingSonar) as GUIComponent : null;
            GUIComponent? sonarView = siblingSonar != null ? SonarViewField?.GetValue(siblingSonar) as GUIComponent : null;
            ItemComponent? customInterface = GetSiblingCustomInterface(steering.Item);

            // Detect GuiFrame recreation (e.g. RecreateGUIOnResolutionChange or UI reload)
            GUIFrame? prevSteerFrame = null;
            state.LastSteeringGuiFrame?.TryGetTarget(out prevSteerFrame);
            GUIFrame? prevSonarFrame = null;
            state.LastSonarGuiFrame?.TryGetTarget(out prevSonarFrame);
            if (state.CapturedVisibility &&
                (!ReferenceEquals(prevSteerFrame, steering.GuiFrame) || !ReferenceEquals(prevSonarFrame, siblingSonar?.GuiFrame)))
            {
                state.Controls.Reset();
                state.CapturedVisibility = false;
                state.Applied = false;
                state.StatusTabOpen = false;
                state.SteeringFrameSnap = new RectSnapshot();
                state.SteerAreaSnap = new RectSnapshot();
                state.SonarFrameSnap = new RectSnapshot();
                state.SonarViewSnap = new RectSnapshot();
                state.CustomInterfaceSnap = new RectSnapshot();
                state.BackdropHost = null;
                state.ControlsHost = null;
                state.LeftFocusShield = null;
                state.RightFocusShield = null;
            }

            if (!state.CapturedVisibility)
            {
                CaptureSnapshot(steering.GuiFrame, state.SteeringFrameSnap);
                CaptureSnapshot(steerArea, state.SteerAreaSnap);
                CaptureSnapshot(siblingSonar?.GuiFrame, state.SonarFrameSnap);
                CaptureSnapshot(sonarView, state.SonarViewSnap);
                CaptureSnapshot(customInterface?.GuiFrame, state.CustomInterfaceSnap);

                state.SavedControlContainerVisible = steering.ControlContainer?.Visible ?? true;
                state.SavedStatusContainerVisible = statusContainer?.Visible ?? true;
                state.SavedDockingContainerVisible = dockingContainer?.Visible ?? true;
                state.SavedTipContainerVisible = tipContainer?.Visible ?? true;
                state.SavedSonarControlContainerVisible = sonarControlContainer?.Visible ?? true;
                state.LastSteeringGuiFrame = new WeakReference<GUIFrame>(steering.GuiFrame);
                state.LastSonarGuiFrame = siblingSonar?.GuiFrame != null ? new WeakReference<GUIFrame>(siblingSonar.GuiFrame) : null;
                state.CapturedVisibility = true;
            }

            // Always keep modern bulky right-side panels hidden while LegacyNavigation is ON
            if (steering.ControlContainer != null) { steering.ControlContainer.Visible = false; }
            if (statusContainer != null) { statusContainer.Visible = false; }
            if (dockingContainer != null) { dockingContainer.Visible = false; }
            if (tipContainer != null) { tipContainer.Visible = false; }
            if (sonarControlContainer != null) { sonarControlContainer.Visible = false; }

            // If a dedicated Status Monitor exists on this sub, ensure shuttle fallback Status tab stays closed
            Submarine? sub = ControlledSubField?.GetValue(steering) as Submarine ?? steering.ControlledSub ?? steering.Item.Submarine;
            state.HasStatusMonitor = SubmarineHasSeparateStatusMonitor(sub);
            if (state.HasStatusMonitor)
            {
                state.StatusTabOpen = false;
            }

            // Toggle visibility of center scope cleanly when shuttle Status Diagnostics tab is open (never simultaneous!)
            if (steerArea != null) { steerArea.Visible = !state.StatusTabOpen; }
            if (sonarView != null) { sonarView.Visible = !state.StatusTabOpen; }

            // =========================================================================
            // CRITICAL Z-ORDER FIX (v0.9.11.2):
            // Item.UpdateHUD sorts activeHUDs DESCENDING by HudLayer:
            //   Steering (HudLayer = -1) draws FIRST  -> BackdropHost attaches HERE (SetAsFirstChild)!
            //   Sonar    (HudLayer = -2) draws LAST   -> ControlsHost + Left/Right Focus Shields attach HERE!
            // Previously BackdropHost was on Sonar (-2), painting a 96%-opaque dark curtain OVER ControlsHost (-1)!
            // =========================================================================
            GUIFrame backdropParent = steering.GuiFrame;
            GUIFrame controlsParent = siblingSonar?.GuiFrame ?? steering.GuiFrame;

            if (state.BackdropHost == null || state.BackdropHost.Parent != backdropParent)
            {
                Steering capturedSteering = steering;
                state.BackdropHost = new GUICustomComponent(
                    new RectTransform(Vector2.One, backdropParent.RectTransform, Anchor.Center),
                    (sb, _) => DrawConsoleBackdropOnly(sb, capturedSteering))
                {
                    UserData = "LegacyNavBackdrop",
                    CanBeFocused = false
                };
                state.BackdropHost.RectTransform.SetAsFirstChild();
            }
            state.BackdropHost.Visible = true;
            state.BackdropHost.RectTransform.SetAsFirstChild();

            // Left & right transparent focus-shield strips strictly outside the circular sonar/steering scope
            // so clicking/hovering checkboxes & buttons never leaks input through to the world or steering reticle!
            int sw = GameMain.GraphicsWidth;
            int sh = GameMain.GraphicsHeight;
            int consoleW = Math.Clamp((int)(sw * 0.64f), Math.Min(sw - 40, 740), Math.Min(sw - 40, 1080));
            int consoleH = Math.Clamp((int)(sh * 0.68f), Math.Min(sh - 80, 480), Math.Min(sh - 80, 720));
            int leftBandW = Math.Max(12, GUI.IntScale(14f)) + Math.Clamp((int)(consoleW * 0.24f), 170, 244);
            int rightBandW = Math.Max(12, GUI.IntScale(14f)) + Math.Clamp((int)(consoleW * 0.185f), 136, 196);

            EnsureFocusShield(ref state.LeftFocusShield, controlsParent, "LegacyNavLeftShield", Anchor.CenterLeft, Pivot.CenterLeft, leftBandW, consoleH);
            EnsureFocusShield(ref state.RightFocusShield, controlsParent, "LegacyNavRightShield", Anchor.CenterRight, Pivot.CenterRight, rightBandW, consoleH);

            if (state.ControlsHost == null || state.ControlsHost.Parent != controlsParent)
            {
                Steering capturedSteering = steering;
                state.ControlsHost = new GUICustomComponent(
                    new RectTransform(Vector2.One, controlsParent.RectTransform, Anchor.Center),
                    (sb, _) => DrawConsoleControlsOnly(sb, capturedSteering))
                {
                    UserData = "LegacyNavControls",
                    CanBeFocused = false
                };
            }
            state.ControlsHost.Visible = true;
            state.ControlsHost.RectTransform.SetAsLastChild();

            // Recompute centered Legacy terminal frame geometry whenever first applied or resolution changes
            if (!state.Applied || state.LastScreenW != sw || state.LastScreenH != sh || state.LastScale != GUI.IntScale(100f))
            {
                int offsetY = -Math.Max(14, (int)(sh * 0.035f));

                ApplyCenteredBox(steering.GuiFrame, consoleW, consoleH, offsetY);
                if (siblingSonar?.GuiFrame != null)
                {
                    ApplyCenteredBox(siblingSonar.GuiFrame, consoleW, consoleH, offsetY);
                }

                // Center circular scope cleanly inside the middle band (strictly between LeftShield & RightShield)
                int availScopeW = Math.Max(220, consoleW - leftBandW - rightBandW - 24);
                int availScopeH = Math.Max(220, consoleH - 36);
                int scopeDia = Math.Min(availScopeW, availScopeH);
                int scopeCenterOffsetX = (leftBandW - rightBandW) / 2;

                ApplyScopeRect(steerArea, scopeDia, scopeCenterOffsetX);
                ApplyScopeRect(sonarView, scopeDia, scopeCenterOffsetX);

                steering.SteerRadius = scopeDia * 0.44f;

                // Resize & style CustomInterface auxiliary button panel (Batteries / Discharge Coil / Reactor Shutdown)
                ConfigureCustomInterfacePanel(customInterface, sw, sh, consoleW, consoleH, offsetY);

                state.Applied = true;
                state.LastScreenW = sw;
                state.LastScreenH = sh;
                state.LastScale = GUI.IntScale(100f);
                StyledTerminalCount++;
            }
        }
        catch (Exception ex)
        {
            LegacyLogger.Warning($"LegacyNavigationUI.SyncLayout failed: {ex.Message}");
        }
    }

    private static void EnsureFocusShield(
        ref GUIFrame? shield,
        GUIFrame parent,
        string tag,
        Anchor anchor,
        Pivot pivot,
        int width,
        int height)
    {
        if (shield == null || shield.Parent != parent)
        {
            shield = new GUIFrame(
                new RectTransform(new Point(width, height), parent.RectTransform, anchor, pivot),
                style: null,
                color: Color.Transparent)
            {
                UserData = tag,
                CanBeFocused = true
            };
        }
        else
        {
            RectTransform rt = shield.RectTransform;
            rt.RelativeSize = Vector2.Zero;
            rt.MinSize = new Point(width, height);
            rt.MaxSize = new Point(width, height);
            rt.NonScaledSize = new Point(width, height);
            rt.SetPosition(anchor, pivot);
        }
        shield.Visible = true;
    }

    /// <summary>
    /// Dynamically sizes and styles CustomInterface (Batteries / Discharge Coil / Reactor Shutdown)
    /// from its actual child control count so Russian &amp; English labels NEVER overlap or clip.
    /// </summary>
    internal static (int Width, int Height, int ControlCount) ComputeCustomInterfaceDimensions(
        int screenW,
        int screenH,
        int consoleH,
        int controlCount)
    {
        int count = Math.Max(1, controlCount);
        int ciW = Math.Clamp((int)(screenW * 0.165f), 204, 256);
        const int rowHeight = 46;
        int maxH = Math.Min(Math.Max(180, consoleH), Math.Max(180, screenH - 180));
        int ciH = Math.Clamp(count * rowHeight + 32, 128, maxH);
        return (ciW, ciH, count);
    }

    private static void ConfigureCustomInterfacePanel(
        ItemComponent? customInterface,
        int sw,
        int sh,
        int consoleW,
        int consoleH,
        int offsetY)
    {
        if (customInterface?.GuiFrame?.RectTransform == null) { return; }

        GUILayoutGroup? layoutGroup = CustomInterfaceContainerField?.GetValue(customInterface) as GUILayoutGroup;
        int elemCount = 0;
        if (CustomInterfaceElementsField?.GetValue(customInterface) is System.Collections.ICollection col)
        {
            elemCount = col.Count;
        }
        else if (layoutGroup != null)
        {
            elemCount = layoutGroup.CountChildren;
        }
        else
        {
            elemCount = customInterface.GuiFrame.GetAllChildren<GUIButton>().Count() +
                        customInterface.GuiFrame.GetAllChildren<GUITickBox>().Count();
        }

        var (ciW, ciH, _) = ComputeCustomInterfaceDimensions(sw, sh, consoleH, elemCount);

        int ciX = (sw + consoleW) / 2 + 10;
        if (ciX + ciW > sw - 10)
        {
            ciX = Math.Max(10, (sw - consoleW) / 2 - ciW - 10);
        }
        int ciY = (sh - consoleH) / 2 + offsetY;
        int invTop = HUDLayoutSettings.InventoryTopY > 120 ? HUDLayoutSettings.InventoryTopY : sh - 120;
        if (ciY + ciH > invTop - 10)
        {
            ciY = Math.Max(16, invTop - ciH - 10);
        }

        RectTransform crt = customInterface.GuiFrame.RectTransform;
        crt.RelativeSize = Vector2.Zero;
        crt.MinSize = new Point(ciW, ciH);
        crt.MaxSize = new Point(ciW, ciH);
        crt.NonScaledSize = new Point(ciW, ciH);
        crt.SetPosition(Anchor.TopLeft, Pivot.TopLeft);
        crt.RelativeOffset = Vector2.Zero;
        crt.AbsoluteOffset = new Point(ciX, Math.Max(16, ciY));

        if (layoutGroup?.RectTransform != null)
        {
            layoutGroup.AbsoluteSpacing = 8;
            layoutGroup.RelativeSpacing = 0f;
            layoutGroup.Stretch = true;
            layoutGroup.RectTransform.RelativeSize = new Vector2(0.92f, 0.90f);
            layoutGroup.RectTransform.SetPosition(Anchor.Center, Pivot.Center);
        }

        GUIFont? smallFont = GUIStyle.SmallFont ?? GUIStyle.Font;
        foreach (GUIComponent child in customInterface.GuiFrame.GetAllChildren())
        {
            if (child is GUIButton btn)
            {
                btn.RectTransform.MinSize = new Point(0, 34);
                btn.RectTransform.MaxSize = new Point(int.MaxValue, 54);
                if (btn.Frame?.RectTransform != null)
                {
                    btn.Frame.RectTransform.MinSize = new Point(0, 34);
                    btn.Frame.RectTransform.MaxSize = new Point(int.MaxValue, 54);
                }
                if (btn.TextBlock != null)
                {
                    if (smallFont != null) { btn.TextBlock.Font = smallFont; }
                    btn.TextBlock.Wrap = true;
                    btn.TextBlock.AutoScaleHorizontal = true;
                    btn.TextBlock.AutoScaleVertical = true;
                    btn.TextBlock.TextAlignment = Alignment.Center;
                    btn.TextBlock.Padding = new Vector4(6f, 2f, 6f, 2f);
                }
            }
            else if (child is GUITickBox tb)
            {
                tb.RectTransform.MinSize = new Point(0, 30);
                tb.RectTransform.MaxSize = new Point(int.MaxValue, 46);
                if (tb.TextBlock != null)
                {
                    if (smallFont != null) { tb.TextBlock.Font = smallFont; }
                    tb.TextBlock.Wrap = true;
                    tb.TextBlock.AutoScaleHorizontal = true;
                    tb.TextBlock.Padding = new Vector4(4f, 1f, 4f, 1f);
                }
            }
        }

        crt.RecalculateChildren(true);
        layoutGroup?.Recalculate();
    }

    internal static void DrawConsoleBackdropOnly(SpriteBatch spriteBatch, Steering steering)
    {
        if (!LegacyConfig.LegacyNavigation || steering?.GuiFrame == null || !steering.GuiFrame.Visible) { return; }
        Rectangle frame = steering.GuiFrame.Rect;
        if (frame.Width < 200 || frame.Height < 160) { return; }
        LegacyScreenLayoutManager.DrawLegacyNotchedFrame(spriteBatch, frame, alpha: 0.96f);
    }

    /// <summary>
    /// PR-4: consumes a mouse click on the Legacy navigation controls from the Update path
    /// (Steering.UpdateHUDComponentSpecific postfix), exactly once per click, using the hit regions
    /// recorded by the most recent Draw.
    /// </summary>
    internal static bool BlocksScope(Steering? steering)
    {
        if (!LegacyConfig.LegacyNavigation || steering == null || !States.TryGetValue(steering, out var state) || !state.Applied)
        {
            return false;
        }
        GUIComponent? owner = GUI.MouseOn;
        if (state.StatusTabOpen || GUI.InputBlockingMenuOpen || (owner != null && (owner == state.LeftFocusShield || owner == state.RightFocusShield)))
        {
            return true;
        }
        if (owner == null || owner == steering.GuiFrame || owner == state.ControlsHost?.Parent) { return false; }
        return owner != SteerAreaField?.GetValue(steering) &&
            (GetSiblingSonar(steering.Item) is not { } sonar || owner != SonarViewField?.GetValue(sonar));
    }

    internal static void ProcessPendingInput(Steering? steering)
    {
        if (steering == null || !States.TryGetValue(steering, out var state)) { return; }
        GUIComponent? owner = GUI.MouseOn;
        bool ownsPoint = owner == state.LeftFocusShield || owner == state.RightFocusShield ||
            owner == state.ControlsHost?.Parent || owner == steering.GuiFrame;
        if (!LegacyConfig.LegacyNavigation || steering.GuiFrame is not { Visible: true, Enabled: true } frame ||
            state.DrawnFrame != frame.Rect || state.DrawnScale != GUI.IntScale(100f) ||
            GUI.InputBlockingMenuOpen || CrewManager.IsCommandInterfaceOpen || owner == null || !ownsPoint)
        {
            state.Controls.Cancel();
            return;
        }
        if (state.Controls.Update(PlayerInput.MousePosition.ToPoint(), PlayerInput.PrimaryMouseButtonDown(),
            PlayerInput.PrimaryMouseButtonClicked())) { SoundPlayer.PlayUISound(GUISoundType.Select); }

    }

    internal static void DrawConsoleControlsOnly(SpriteBatch spriteBatch, Steering steering)
    {
        if (!LegacyConfig.LegacyNavigation || steering?.GuiFrame == null || !steering.GuiFrame.Visible) { return; }

        try
        {
            Rectangle frame = steering.GuiFrame.Rect;
            if (frame.Width < 200 || frame.Height < 160) { return; }

            NavUiState state = States.GetOrCreateValue(steering);
            int pad = Math.Max(12, GUI.IntScale(14f));
            int leftW = Math.Clamp((int)(frame.Width * 0.24f), 170, 244);
            int rightW = Math.Clamp((int)(frame.Width * 0.185f), 136, 196);
            int leftX = frame.X + pad;
            int rightX = frame.Right - pad - rightW;
            int topY = frame.Y + pad;

            GUIFont? font = LegacySafeFontRenderer.ResolveReadyFont("Autopilot", GUIStyle.SmallFont, GUIStyle.Font);
            GUIFont? headerFont = LegacySafeFontRenderer.ResolveReadyFont("NAVIGATION", GUIStyle.SubHeadingFont, GUIStyle.Font);

            // PR-4: the Draw path only renders and records hit regions. Clicks are consumed in the Update path
            // (ProcessPendingInput), because Draw can run several times per fixed 60 Hz update step when FPS > 60,
            // which made PlayerInput.PrimaryMouseButtonClicked() fire the same click 2-3 times (toggling twice).
            state.Controls.BeginLayout();
            state.DrawnFrame = frame;
            state.DrawnScale = GUI.IntScale(100f);
            Point mouse = PlayerInput.MousePosition.ToPoint();

            // Subtle header title bar inside top-left
            if (headerFont != null)
            {
                string title = TextManager.Get("entityname.navterminal").Fallback("NAVIGATION").Value.ToUpperInvariant();
                LegacySafeFontRenderer.DrawString(spriteBatch, headerFont, LegacySafeFontRenderer.TrimToWidth(title, headerFont, leftW - 4), new Vector2(leftX, topY), LegacyAccentCyan);
            }
            GUI.DrawLine(spriteBatch, new Vector2(leftX, topY + 23), new Vector2(leftX + leftW - 4, topY + 23), LegacyBoxBorder * 0.85f, width: 1.5f);

            // =================================================================
            // 1. TOP-LEFT LEGACY CHECKBOXES (BarotraumaLegacy/Steering.cs:40-125)
            // =================================================================
            int y = topY + 32;
            int rowH = Math.Max(24, GUI.IntScale(25f));
            ItemComponent? siblingSonar = GetSiblingSonar(steering.Item);
            bool controlsDisabled = steering.DisableControls;

            if (siblingSonar != null && SonarCurrentModeProp != null)
            {
                object? curModeObj = SonarCurrentModeProp.GetValue(siblingSonar);
                bool isActiveSonar = curModeObj != null && string.Equals(curModeObj.ToString(), "Active", StringComparison.OrdinalIgnoreCase);
                string activeLabel = TextManager.Get("SonarActive").Fallback("Active Sonar").Value;
                DrawLegacyCheckBox(spriteBatch, font, new Rectangle(leftX, y, leftW - 4, rowH), LegacySafeFontRenderer.TrimToWidth(activeLabel, font, leftW - 30), isActiveSonar, enabled: !controlsDisabled, mouse, state, () =>
                {
                    ToggleSonarMode(siblingSonar, !isActiveSonar);
                });
                y += rowH + 6;
            }

            // [x] Autopilot master checkbox
            string autoLabel = TextManager.Get("SteeringAutoPilot").Fallback("Autopilot").Value;
            DrawLegacyCheckBox(spriteBatch, font, new Rectangle(leftX, y, leftW - 4, rowH), LegacySafeFontRenderer.TrimToWidth(autoLabel, font, leftW - 30), steering.AutoPilot, enabled: !controlsDisabled, mouse, state, () =>
            {
                steering.AutoPilot = !steering.AutoPilot;
                MarkSteeringDirty(steering);
            });
            y += rowH + 5;

            // Indented Autopilot sub-options (exact Legacy hierarchy!)
            int indent = 16;
            int subW = leftW - indent - 4;
            bool subEnabled = steering.AutoPilot && !controlsDisabled;

            string maintainLabel = TextManager.Get("SteeringMaintainPos").Fallback("Maintain position").Value;
            DrawLegacyCheckBox(spriteBatch, font, new Rectangle(leftX + indent, y, subW, rowH), LegacySafeFontRenderer.TrimToWidth(maintainLabel, font, subW - 28), steering.AutoPilot && steering.MaintainPos, subEnabled, mouse, state, () =>
            {
                steering.SetMaintainPosition();
                steering.LevelStartSelected = false;
                steering.LevelEndSelected = false;
                MarkSteeringDirty(steering);
            });
            y += rowH + 3;

            string startName = GameMain.GameSession?.StartLocation?.DisplayName.Value ?? TextManager.Get("Start").Fallback("Start").Value;
            DrawLegacyCheckBox(spriteBatch, font, new Rectangle(leftX + indent, y, subW, rowH), LegacySafeFontRenderer.TrimToWidth(startName, font, subW - 28), steering.AutoPilot && steering.LevelStartSelected, subEnabled, mouse, state, () =>
            {
                steering.SetDestinationLevelStart();
                MarkSteeringDirty(steering);
            });
            y += rowH + 3;

            Location? endLoc = GameMain.GameSession?.EndLocation;
            if (endLoc != null && !Level.IsLoadedOutpost)
            {
                string endName = endLoc.DisplayName.Value;
                DrawLegacyCheckBox(spriteBatch, font, new Rectangle(leftX + indent, y, subW, rowH), LegacySafeFontRenderer.TrimToWidth(endName, font, subW - 28), steering.AutoPilot && steering.LevelEndSelected, subEnabled, mouse, state, () =>
                {
                    steering.SetDestinationLevelEnd();
                    MarkSteeringDirty(steering);
                });
            }

            // =================================================================
            // 2. BOTTOM-LEFT LEGACY GREEN TELEMETRY READOUTS (Steering.cs:186-214)
            // =================================================================
            Submarine? sub = ControlledSubField?.GetValue(steering) as Submarine ?? steering.ControlledSub ?? steering.Item.Submarine;
            float velX = sub != null ? ConvertUnits.ToDisplayUnits(sub.Velocity.X * Physics.DisplayToRealWorldRatio) * 3.6f : 0f;
            if (sub != null && sub.FlippedX) { velX = -velX; }
            float velY = sub != null ? -ConvertUnits.ToDisplayUnits(sub.Velocity.Y * Physics.DisplayToRealWorldRatio) * 3.6f : 0f;

            string depthText;
            if (Level.Loaded != null && Level.Loaded.IsEndBiome)
            {
                depthText = (Timing.TotalTime % 5.0 < 0.5) ? Rand.Range(-9000, 9000).ToString() : ClassicText.Get("nav.error", "ERROR");
            }
            else
            {
                depthText = sub != null ? $"{(int)sub.RealWorldDepth} m" : "0 m";
            }

            string kph = TextManager.Get("KilometersPerHour").Fallback("km/h").Value;
            int readBoxH = Math.Max(102, rowH * 4 + 16);
            var readRect = new Rectangle(leftX, frame.Bottom - pad - readBoxH, leftW - 4, readBoxH);
            GUI.DrawRectangle(spriteBatch, readRect, new Color(6, 12, 18, 236), isFilled: true);
            GUI.DrawRectangle(spriteBatch, readRect, LegacyBoxBorder * 0.92f, isFilled: false, thickness: 1.5f);

            int ry = readRect.Y + 8;
            int rStep = (readBoxH - 16) / 4;
            if (font != null)
            {
                string modeStr = !steering.HasPower
                    ? TextManager.Get("SteeringNoPowerTip").Fallback("NO POWER").Value
                    : (steering.AutoPilot ? ClassicText.Get("nav.auto", "AUTOPILOT") : ClassicText.Get("nav.manual", "MANUAL"));
                Color modeCol = !steering.HasPower ? LegacyDangerRed : (steering.AutoPilot ? LegacyWarnAmber : LegacyGreenReadout);

                LegacySafeFontRenderer.DrawString(spriteBatch, font, ClassicText.Format("nav.vx", "VEL X: {0,5:0.0} {1}", velX, kph), new Vector2(readRect.X + 8, ry), LegacyGreenReadout);
                LegacySafeFontRenderer.DrawString(spriteBatch, font, ClassicText.Format("nav.vy", "VEL Y: {0,5:0.0} {1}", velY, kph), new Vector2(readRect.X + 8, ry + rStep), LegacyGreenReadout);
                LegacySafeFontRenderer.DrawString(spriteBatch, font, ClassicText.Format("nav.depth", "DEPTH: {0}", depthText), new Vector2(readRect.X + 8, ry + rStep * 2), LegacyGreenReadout);
                LegacySafeFontRenderer.DrawString(spriteBatch, font, LegacySafeFontRenderer.TrimToWidth(ClassicText.Format("nav.mode", "MODE: {0}", modeStr), font, readRect.Width - 14), new Vector2(readRect.X + 8, ry + rStep * 3), modeCol);
            }

            // =================================================================
            // 3. TOP-RIGHT COMPACT LEGACY SONAR CONTROLS + SHUTTLE-ONLY [STATUS] TAB
            // =================================================================
            int rColY = topY;
            if (headerFont != null)
            {
                LegacySafeFontRenderer.DrawString(spriteBatch, headerFont, ClassicText.Get("nav.sonar", "SONAR"), new Vector2(rightX, rColY), LegacyAccentCyan);
            }
            GUI.DrawLine(spriteBatch, new Vector2(rightX, topY + 23), new Vector2(rightX + rightW, topY + 23), LegacyBoxBorder * 0.85f, width: 1.5f);
            rColY = topY + 32;

            if (siblingSonar != null)
            {
                // Zoom [- ] 1.0x [ +]
                float curZoom = SonarZoomProp?.GetValue(siblingSonar) is float z ? z : 1.0f;
                int btnS = Math.Max(24, rowH);
                var minusRect = new Rectangle(rightX, rColY, btnS, btnS);
                var plusRect = new Rectangle(rightX + rightW - btnS, rColY, btnS, btnS);
                var zoomMidRect = new Rectangle(minusRect.Right + 3, rColY, Math.Max(36, plusRect.Left - minusRect.Right - 6), btnS);

                DrawLegacySmallButton(spriteBatch, font, minusRect, "-", enabled: !controlsDisabled && curZoom > 1.01f, mouse, state, () =>
                {
                    SetSonarZoom(siblingSonar, MathHelper.Clamp(curZoom - 0.5f, 1f, 4f));
                });
                GUI.DrawRectangle(spriteBatch, zoomMidRect, new Color(8, 14, 22, 236), isFilled: true);
                GUI.DrawRectangle(spriteBatch, zoomMidRect, LegacyBoxBorder * 0.85f, isFilled: false, thickness: 1f);
                if (font != null)
                {
                    string zText = $"{curZoom:0.0}x";
                    Vector2 zs = font.MeasureString(zText);
                    LegacySafeFontRenderer.DrawString(spriteBatch, font, zText, new Vector2(zoomMidRect.Center.X - zs.X * 0.5f, zoomMidRect.Center.Y - zs.Y * 0.5f), LegacyLabelText);
                }
                DrawLegacySmallButton(spriteBatch, font, plusRect, "+", enabled: !controlsDisabled && curZoom < 3.99f, mouse, state, () =>
                {
                    SetSonarZoom(siblingSonar, MathHelper.Clamp(curZoom + 0.5f, 1f, 4f));
                });
                rColY += btnS + 8;

                // [x] Directional Ping
                bool isDirectional = SonarUseDirectionalPingField?.GetValue(siblingSonar) is bool d && d;
                string dirLabel = TextManager.Get("SonarDirectionalPing").Fallback("Directional").Value;
                DrawLegacyCheckBox(spriteBatch, font, new Rectangle(rightX, rColY, rightW, rowH), LegacySafeFontRenderer.TrimToWidth(dirLabel, font, rightW - 26), isDirectional, enabled: !controlsDisabled, mouse, state, () =>
                {
                    ToggleSonarDirectional(siblingSonar, !isDirectional);
                });
                rColY += rowH + 5;

                // [x] Mineral Scanner (only shown when ship has upgrade!)
                bool hasMinerals = SonarHasMineralScannerProp?.GetValue(siblingSonar) is bool hm && hm;
                if (hasMinerals)
                {
                    bool useMinerals = SonarUseMineralScannerProp?.GetValue(siblingSonar) is bool um && um;
                    string minLabel = TextManager.Get("SonarMineralScanner").Fallback("Minerals").Value;
                    DrawLegacyCheckBox(spriteBatch, font, new Rectangle(rightX, rColY, rightW, rowH), LegacySafeFontRenderer.TrimToWidth(minLabel, font, rightW - 26), useMinerals, enabled: !controlsDisabled, mouse, state, () =>
                    {
                        ToggleSonarMineralScanner(siblingSonar, !useMinerals);
                    });
                    rColY += rowH + 5;
                }
            }

            // Shuttle-only compact [STATUS] / [NAV] tab switch (ONLY when sub has NO separate statusmonitor!)
            if (sub != null && !state.HasStatusMonitor)
            {
                rColY += 6;
                var tabRect = new Rectangle(rightX, rColY, rightW, 28);
                string tabLabel = state.StatusTabOpen
                    ? TextManager.Get("entityname.navterminal").Fallback("NAVIGATION").Value.ToUpperInvariant()
                    : TextManager.Get("entityname.statusmonitor").Fallback("STATUS").Value.ToUpperInvariant();
                Color tabAccent = state.StatusTabOpen ? LegacyGreenReadout : LegacyAccentCyan;
                DrawLegacyAccentButton(spriteBatch, font, tabRect, LegacySafeFontRenderer.TrimToWidth(tabLabel, font, tabRect.Width - 10), tabAccent, enabled: true, mouse, state, () =>
                {
                    state.StatusTabOpen = !state.StatusTabOpen;
                });
            }

            // =================================================================
            // 4. TOP-CENTER PRESSURE / ICE SPIRE WARNINGS (modern campaign alerts!)
            // =================================================================
            if (font != null)
            {
                int warnY = topY + 2;
                if (PressureWarningTextField?.GetValue(steering) is GUITextBlock pWarn && pWarn.Visible && !string.IsNullOrWhiteSpace(pWarn.Text.SanitizedValue))
                {
                    string wt = pWarn.Text.SanitizedValue;
                    Vector2 ws = font.MeasureString(wt);
                    var wr = new Rectangle((int)(frame.Center.X - ws.X * 0.5f) - 8, warnY, (int)ws.X + 16, (int)ws.Y + 6);
                    GUI.DrawRectangle(spriteBatch, wr, new Color(46, 12, 12, 232), isFilled: true);
                    GUI.DrawRectangle(spriteBatch, wr, LegacyDangerRed, isFilled: false, thickness: 1.5f);
                    LegacySafeFontRenderer.DrawString(spriteBatch, font, wt, new Vector2(wr.X + 8, wr.Y + 3), LegacyDangerRed);
                    warnY += wr.Height + 4;
                }
                if (IceSpireWarningTextField?.GetValue(steering) is GUITextBlock iWarn && iWarn.Visible && !string.IsNullOrWhiteSpace(iWarn.Text.SanitizedValue))
                {
                    string wt = iWarn.Text.SanitizedValue;
                    Vector2 ws = font.MeasureString(wt);
                    var wr = new Rectangle((int)(frame.Center.X - ws.X * 0.5f) - 8, warnY, (int)ws.X + 16, (int)ws.Y + 6);
                    GUI.DrawRectangle(spriteBatch, wr, new Color(42, 30, 10, 232), isFilled: true);
                    GUI.DrawRectangle(spriteBatch, wr, LegacyWarnAmber, isFilled: false, thickness: 1.5f);
                    LegacySafeFontRenderer.DrawString(spriteBatch, font, wt, new Vector2(wr.X + 8, wr.Y + 3), LegacyWarnAmber);
                }
            }

            // =================================================================
            // 5. SHUTTLE-ONLY DIAGNOSTICS VIEW (replaces center scope cleanly when [STATUS] tab is open)
            // =================================================================
            if (state.StatusTabOpen && sub != null)
            {
                int diagX = leftX + leftW + 10;
                int diagW = Math.Max(200, rightX - diagX - 10);
                var diagRect = new Rectangle(diagX, topY + 26, diagW, frame.Height - pad * 2 - 32);
                DrawShuttleDiagnosticsOverlay(spriteBatch, font, headerFont, diagRect, sub);
            }

            // =================================================================
            // 6. BOTTOM-RIGHT COMPACT DOCKING / UNDOCKING + NUDGE PAD
            // =================================================================
            List<DockingPort>? connectedPorts = ConnectedPortsField?.GetValue(steering) as List<DockingPort>;
            bool isDocked = connectedPorts != null && connectedPorts.Any(p => p != null && p.Docked);
            bool showDockPanel = steering.DockingModeEnabled || isDocked;

            if (showDockPanel)
            {
                int dockPanelH = Math.Max(136, GUI.IntScale(142f));
                var dockBox = new Rectangle(rightX, frame.Bottom - pad - dockPanelH, rightW, dockPanelH);
                GUI.DrawRectangle(spriteBatch, dockBox, new Color(8, 14, 22, 238), isFilled: true);
                GUI.DrawRectangle(spriteBatch, dockBox, LegacyBoxBorder, isFilled: false, thickness: 1.5f);

                bool aligned = steering.DockingModeEnabled && steering.ActiveDockingSource != null && steering.DockingTarget != null &&
                               MathF.Abs(steering.ActiveDockingSource.Item.WorldPosition.X - steering.DockingTarget.Item.WorldPosition.X) < steering.ActiveDockingSource.DistanceTolerance.X &&
                               MathF.Abs(steering.ActiveDockingSource.Item.WorldPosition.Y - steering.DockingTarget.Item.WorldPosition.Y) < steering.ActiveDockingSource.DistanceTolerance.Y;

                string dockLabel = isDocked
                    ? TextManager.Get("label.navterminalundock", "captain.undock").Fallback("UNDOCK").Value.ToUpperInvariant()
                    : TextManager.Get("label.navterminaldock", "captain.dock").Fallback("DOCK").Value.ToUpperInvariant();

                var dockBtnRect = new Rectangle(dockBox.X + 8, dockBox.Y + 8, dockBox.Width - 16, 30);
                Color dockAccent = isDocked
                    ? LegacyWarnAmber
                    : (aligned ? LegacyGreenReadout : LegacyAccentCyan);

                DrawLegacyAccentButton(spriteBatch, font, dockBtnRect, LegacySafeFontRenderer.TrimToWidth(dockLabel, font, dockBtnRect.Width - 8), dockAccent, enabled: !controlsDisabled, mouse, state, () =>
                {
                    if (DockingButtonField?.GetValue(steering) is GUIButton { Enabled: true } nativeDockBtn && nativeDockBtn.OnClicked != null)
                    {
                        nativeDockBtn.OnClicked(nativeDockBtn, nativeDockBtn.UserData);
                    }

                });

                // Compact 4-way Legacy nudge buttons (only needed while docking approach is active)
                if (!isDocked && steering.DockingModeEnabled)
                {
                    int nb = 26;
                    int cx = dockBox.Center.X;
                    int cy = dockBtnRect.Bottom + (dockBox.Bottom - dockBtnRect.Bottom) / 2;
                    var upRect = new Rectangle(cx - nb / 2, cy - nb - 4, nb, nb);
                    var downRect = new Rectangle(cx - nb / 2, cy + 4, nb, nb);
                    var leftRect = new Rectangle(cx - nb - 16, cy - nb / 2, nb, nb);
                    var rightRect = new Rectangle(cx + 16, cy - nb / 2, nb, nb);

                    DrawLegacySmallButton(spriteBatch, font, upRect, "^", !controlsDisabled, mouse, state, () => { InvokeNudge(steering, Vector2.UnitY); });
                    DrawLegacySmallButton(spriteBatch, font, downRect, "v", !controlsDisabled, mouse, state, () => { InvokeNudge(steering, -Vector2.UnitY); });
                    DrawLegacySmallButton(spriteBatch, font, leftRect, "<", !controlsDisabled, mouse, state, () => { InvokeNudge(steering, -Vector2.UnitX); });
                    DrawLegacySmallButton(spriteBatch, font, rightRect, ">", !controlsDisabled, mouse, state, () => { InvokeNudge(steering, Vector2.UnitX); });
                }
            }
        }
        catch (Exception ex)
        {
            LegacyLogger.Warning($"LegacyNavigationUI.DrawConsoleControlsOnly failed: {ex.Message}");
        }
    }

    private static void DrawShuttleDiagnosticsOverlay(
        SpriteBatch sb,
        GUIFont? font,
        GUIFont? headerFont,
        Rectangle area,
        Submarine sub)
    {
        GUI.DrawRectangle(sb, area, new Color(7, 13, 20, 242), isFilled: true);
        GUI.DrawRectangle(sb, area, LegacyBoxBorder, isFilled: false, thickness: 1.5f);

        int y = area.Y + 10;
        int x = area.X + 12;
        int innerW = area.Width - 24;

        if (headerFont != null)
        {
            string hdr = TextManager.Get("entityname.statusmonitor").Fallback("SUBMARINE STATUS").Value.ToUpperInvariant();
            LegacySafeFontRenderer.DrawString(sb, headerFont, LegacySafeFontRenderer.TrimToWidth(hdr, headerFont, innerW), new Vector2(x, y), LegacyAccentCyan);
            y += 24;
        }
        GUI.DrawLine(sb, new Vector2(x, y), new Vector2(x + innerW, y), LegacyBoxBorder * 0.7f, width: 1f);
        y += 8;

        if (font == null) { return; }

        // 1. Hull / Compartment diagnostics (flooding, oxygen, leaks, fires) — zero-alloc pooled list!
        PooledDiagHulls.Clear();
        var allHulls = Hull.HullList;
        for (int i = 0; i < allHulls.Count && PooledDiagHulls.Count < 8; i++)
        {
            Hull h = allHulls[i];
            if (h != null && !h.Removed && h.Submarine == sub)
            {
                PooledDiagHulls.Add(h);
            }
        }
        LegacySafeFontRenderer.DrawString(sb, font, ClassicText.Get("nav.compartments", "COMPARTMENTS (WATER / O2 / FIRE):"), new Vector2(x, y), LegacyAccentCyan);
        y += 20;

        for (int i = 0; i < PooledDiagHulls.Count; i++)
        {
            Hull h = PooledDiagHulls[i];
            if (y + 20 > area.Bottom - 92) { break; }
            string roomName = !string.IsNullOrWhiteSpace(h.DisplayName.Value) ? h.DisplayName.Value : (h.RoomName ?? ClassicText.Get("nav.hull", "Hull"));
            int waterPct = (int)Math.Clamp(h.WaterPercentage, 0f, 100f);
            int o2Pct = (int)Math.Clamp(h.OxygenPercentage, 0f, 100f);
            int fires = h.FireSources?.Count ?? 0;

            Color rowCol = fires > 0 ? LegacyDangerRed : (waterPct > 25 ? LegacyWarnAmber : LegacyGreenReadout);
            string summary = $"{LegacySafeFontRenderer.TrimToWidth(roomName, font, innerW * 0.44f)}: H2O {waterPct}% | O2 {o2Pct}%" + (fires > 0 ? " | " + ClassicText.Format("nav.fire", "FIRE({0})", fires) : "");
            LegacySafeFontRenderer.DrawString(sb, font, LegacySafeFontRenderer.TrimToWidth(summary, font, innerW), new Vector2(x + 4, y), rowCol);
            y += 19;
        }

        // 2. Key machinery / electrical condition diagnostics (cached 0.25s + zero-alloc in-place sort!)
        y = Math.Max(y + 8, area.Bottom - 96);
        GUI.DrawLine(sb, new Vector2(x, y - 4), new Vector2(x + innerW, y - 4), LegacyBoxBorder * 0.7f, width: 1f);
        LegacySafeFontRenderer.DrawString(sb, font, ClassicText.Get("nav.equipment", "EQUIPMENT & POWER CONDITION:"), new Vector2(x, y), LegacyAccentCyan);
        y += 20;

        double now = Timing.TotalTime;
        if (cachedDiagSub != sub || (now - lastDiagRefreshTime) >= 0.25)
        {
            cachedDiagSub = sub;
            lastDiagRefreshTime = now;
            PooledDiagMachines.Clear();
            var allItems = Item.ItemList;
            for (int i = 0; i < allItems.Count; i++)
            {
                Item it = allItems[i];
                if (it == null || it.Removed || it.Submarine != sub) { continue; }
                if (it.GetComponent<Reactor>() != null ||
                    it.GetComponent<Engine>() != null ||
                    it.GetComponent<Pump>() != null ||
                    it.HasTag(OxygenGenTag) ||
                    it.GetComponent<PowerTransfer>() != null ||
                    it.GetComponent<PowerContainer>() != null)
                {
                    PooledDiagMachines.Add(it);
                }
            }
            PooledDiagMachines.Sort((a, b) => a.ConditionPercentage.CompareTo(b.ConditionPercentage));
        }

        int shownMachines = Math.Min(4, PooledDiagMachines.Count);
        for (int i = 0; i < shownMachines; i++)
        {
            Item m = PooledDiagMachines[i];
            if (m == null || m.Removed) { continue; }
            if (y + 18 > area.Bottom - 6) { break; }
            int cond = (int)Math.Clamp(m.ConditionPercentage, 0f, 100f);
            Color c = cond < 35 ? LegacyDangerRed : (cond < 80 ? LegacyWarnAmber : LegacyGreenReadout);
            string line = $"{LegacySafeFontRenderer.TrimToWidth(m.Name, font, innerW * 0.65f)}: {cond}%";
            LegacySafeFontRenderer.DrawString(sb, font, line, new Vector2(x + 4, y), c);
            y += 18;
        }
    }

    /// <summary>
    /// Authentic Barotrauma Legacy Steering.DrawHUD vector reticle (BarotraumaLegacy/Steering.cs:225-261):
    /// Replaces modern SteeringIndicator sprite arrows with crisp Legacy velocity vectors, 10x10 White
    /// square handle, and 20x20 Red hover target box while preserving MaintainPos &amp; pressure/spire alerts.
    /// </summary>
    internal static bool TryDrawLegacySteeringReticle(Steering steering, SpriteBatch spriteBatch, Rectangle rect)
    {
        if (!LegacyConfig.LegacyNavigation || steering == null) { return false; }

        if (States.TryGetValue(steering, out NavUiState? st) && st != null && st.StatusTabOpen)
        {
            return true;
        }

        if (!steering.HasPower) { return true; }

        Vector2 center = rect.Center.ToVector2();
        float radius = MathF.Min(rect.Width, rect.Height) * 0.42f;
        Submarine? sub = ControlledSubField?.GetValue(steering) as Submarine ?? steering.ControlledSub ?? steering.Item.Submarine;

        // Subtle Legacy technical crosshair inside the sonar ring
        GUI.DrawLine(spriteBatch, new Vector2(center.X - radius, center.Y), new Vector2(center.X + radius, center.Y), Color.LightBlue * 0.16f, width: 1f);
        GUI.DrawLine(spriteBatch, new Vector2(center.X, center.Y - radius), new Vector2(center.X, center.Y + radius), Color.LightBlue * 0.16f, width: 1f);

        // 1. Current submarine velocity vector (exact Legacy Steering.cs:225 Color.Gray!)
        if (sub != null)
        {
            Vector2 curVel = sub.Velocity * 18f;
            if (curVel.LengthSquared() > radius * radius)
            {
                curVel = Vector2.Normalize(curVel) * radius;
            }
            Vector2 curEnd = new Vector2(center.X + curVel.X, center.Y - curVel.Y);
            GUI.DrawLine(spriteBatch, center, curEnd, Color.Gray * 0.92f, width: 2f);
        }

        // 2. Manual Steering vs Maintain Position Reticle
        if (!steering.AutoPilot)
        {
            Vector2 steerVec = MapSquareToCircle(steering.SteeringInput / 100f) * MathF.Min(100f, radius * 0.88f);
            Vector2 handlePos = new Vector2(center.X + steerVec.X, center.Y - steerVec.Y);

            // Actual smoothed target velocity (thin steel-blue line if lagging slightly)
            Vector2 actualVec = MapSquareToCircle(steering.TargetVelocity / 100f) * MathF.Min(92f, radius * 0.82f);
            Vector2 actualEnd = new Vector2(center.X + actualVec.X, center.Y - actualVec.Y);
            GUI.DrawLine(spriteBatch, center, actualEnd, Color.CadetBlue * 0.78f, width: 1.5f);

            // Exact Legacy target vector line (Color.LightGray) + 10x10 Color.White square handle!
            GUI.DrawLine(spriteBatch, center, handlePos, Color.LightGray, width: 1.5f);
            GUI.DrawRectangle(spriteBatch, new Rectangle((int)handlePos.X - 5, (int)handlePos.Y - 5, 10, 10), Color.White, isFilled: false, thickness: 1.5f);
            GUI.DrawRectangle(spriteBatch, new Rectangle((int)handlePos.X - 1, (int)handlePos.Y - 1, 2, 2), Color.White, isFilled: true);

            // Exact Legacy 20x20 Color.Red hover box when cursor is inside the steering scope!
            float mouseDistSq = Vector2.DistanceSquared(PlayerInput.MousePosition, center);
            if (mouseDistSq < radius * radius)
            {
                GUI.DrawRectangle(spriteBatch, new Rectangle((int)handlePos.X - 10, (int)handlePos.Y - 10, 20, 20), Color.Red * 0.92f, isFilled: false, thickness: 1.5f);
            }
        }
        else
        {
            // Autopilot target velocity line
            Vector2 autoVec = MapSquareToCircle(steering.TargetVelocity / 100f) * MathF.Min(92f, radius * 0.82f);
            Vector2 autoEnd = new Vector2(center.X + autoVec.X, center.Y - autoVec.Y);
            GUI.DrawLine(spriteBatch, center, autoEnd, new Color(224, 198, 102, 224), width: 1.5f);

            Vector2? posToMaintain = PosToMaintainField?.GetValue(steering) as Vector2? ?? steering.PosToMaintain;
            if (posToMaintain.HasValue && !steering.LevelStartSelected && !steering.LevelEndSelected && sub != null)
            {
                ItemComponent? sonar = GetSiblingSonar(steering.Item);
                float displayScale = sonar != null && SonarDisplayScaleProp?.GetValue(sonar) is float ds ? ds : 0.02f;
                Vector2 offset = (posToMaintain.Value - sub.WorldPosition) * displayScale;
                offset.Y = -offset.Y;
                if (offset.LengthSquared() > radius * radius)
                {
                    offset = Vector2.Normalize(offset) * radius;
                }
                Vector2 marker = center + offset;
                float pulse = 0.55f + 0.35f * MathF.Sin((float)Timing.TotalTime * 5f);
                Color col = Color.Orange * pulse;
                GUI.DrawLine(spriteBatch, center, marker, col * 0.55f, width: 1f);
                GUI.DrawLine(spriteBatch, marker - Vector2.UnitX * 9f, marker + Vector2.UnitX * 9f, col, width: 2f);
                GUI.DrawLine(spriteBatch, marker - Vector2.UnitY * 9f, marker + Vector2.UnitY * 9f, col, width: 2f);
                GUI.DrawRectangle(spriteBatch, new Rectangle((int)marker.X - 5, (int)marker.Y - 5, 10, 10), col, isFilled: false, thickness: 1.5f);
            }
        }

        return true;
    }

    private static Vector2 MapSquareToCircle(Vector2 v)
    {
        float x2 = v.X * v.X;
        float y2 = v.Y * v.Y;
        float len = MathF.Sqrt(x2 + y2);
        if (len < 0.0001f) { return Vector2.Zero; }
        float s = MathF.Sqrt(MathF.Max(0f, x2 + y2 - x2 * y2)) / len;
        return new Vector2(v.X * s, v.Y * s);
    }

    private static void DrawLegacyCheckBox(
        SpriteBatch sb,
        GUIFont? font,
        Rectangle rowRect,
        string label,
        bool isChecked,
        bool enabled,
        Point mouse,
        NavUiState state,
        Action onActivate,
        [CallerLineNumber] int controlId = 0)
    {
        bool hovered = enabled && rowRect.Contains(mouse);
        int boxSize = Math.Min(16, rowRect.Height - 6);
        var boxRect = new Rectangle(rowRect.X + 2, rowRect.Center.Y - boxSize / 2, boxSize, boxSize);

        if (hovered)
        {
            GUI.DrawRectangle(sb, rowRect, new Color(28, 46, 66, 128), isFilled: true);
        }
        GUI.DrawRectangle(sb, boxRect, hovered ? LegacyBoxHover : LegacyBoxFill, isFilled: true);
        GUI.DrawRectangle(sb, boxRect, enabled ? (hovered ? LegacyAccentCyan : LegacyBoxBorder) : LegacyBoxBorder * 0.6f, isFilled: false, thickness: 1.5f);
        if (isChecked)
        {
            var inner = new Rectangle(boxRect.X + 3, boxRect.Y + 3, Math.Max(4, boxRect.Width - 6), Math.Max(4, boxRect.Height - 6));
            GUI.DrawRectangle(sb, inner, enabled ? LegacyCheckFill : LegacyCheckFill * 0.55f, isFilled: true);
        }

        if (font != null)
        {
            Color textCol = !enabled ? LegacyDisabledText : (hovered ? Color.White : LegacyLabelText);
            Vector2 ts = font.MeasureString(label);
            LegacySafeFontRenderer.DrawString(sb, font, label, new Vector2(boxRect.Right + 7, rowRect.Center.Y - ts.Y * 0.5f), textCol);
        }

        if (enabled)
        {
            state.Controls.Add(rowRect, controlId, onActivate);
        }
    }

    private static void DrawLegacySmallButton(
        SpriteBatch sb,
        GUIFont? font,
        Rectangle rect,
        string label,
        bool enabled,
        Point mouse,
        NavUiState state,
        Action onActivate,
        [CallerLineNumber] int controlId = 0)
    {
        bool hovered = enabled && rect.Contains(mouse);
        GUI.DrawRectangle(sb, rect, hovered ? LegacyBoxHover : LegacyBoxFill, isFilled: true);
        GUI.DrawRectangle(sb, rect, enabled ? (hovered ? LegacyAccentCyan : LegacyBoxBorder) : LegacyBoxBorder * 0.5f, isFilled: false, thickness: 1.5f);
        if (font != null)
        {
            Vector2 ts = font.MeasureString(label);
            LegacySafeFontRenderer.DrawString(
                sb,
                font,
                label,
                new Vector2(rect.Center.X - ts.X * 0.5f, rect.Center.Y - ts.Y * 0.5f),
                enabled ? (hovered ? Color.White : LegacyLabelText) : LegacyDisabledText);
        }
        if (enabled)
        {
            state.Controls.Add(rect, controlId, onActivate);
        }
    }

    private static void DrawLegacyAccentButton(
        SpriteBatch sb,
        GUIFont? font,
        Rectangle rect,
        string label,
        Color accent,
        bool enabled,
        Point mouse,
        NavUiState state,
        Action onActivate,
        [CallerLineNumber] int controlId = 0)
    {
        bool hovered = enabled && rect.Contains(mouse);
        Color bg = hovered ? Color.Lerp(LegacyBoxHover, accent, 0.28f) : Color.Lerp(LegacyBoxFill, accent, 0.16f);
        GUI.DrawRectangle(sb, rect, bg, isFilled: true);
        GUI.DrawRectangle(sb, rect, enabled ? accent : LegacyBoxBorder * 0.5f, isFilled: false, thickness: 1.5f);
        if (font != null)
        {
            Vector2 ts = font.MeasureString(label);
            LegacySafeFontRenderer.DrawString(
                sb,
                font,
                label,
                new Vector2(rect.Center.X - ts.X * 0.5f, rect.Center.Y - ts.Y * 0.5f),
                enabled ? (hovered ? Color.White : accent) : LegacyDisabledText);
        }
        if (enabled)
        {
            state.Controls.Add(rect, controlId, onActivate);
        }
    }

    private static void MarkSteeringDirty(Steering steering)
    {
        UnsentChangesField?.SetValue(steering, true);
        UserField?.SetValue(steering, Character.Controlled);
    }

    private static void InvokeNudge(Steering steering, Vector2 dir)
    {
        if (NudgeButtonClickedMethod != null)
        {
            NudgeButtonClickedMethod.Invoke(steering, new object?[] { null, dir });
        }
        else
        {
            if (!steering.AutoPilot || !steering.MaintainPos)
            {
                steering.AutoPilot = true;
                steering.SetMaintainPosition();
            }
            steering.PosToMaintain = (steering.PosToMaintain ?? steering.Item.Submarine?.WorldPosition ?? steering.Item.WorldPosition) + dir * 250f;
            MarkSteeringDirty(steering);
        }
    }

    private static void ToggleSonarMode(ItemComponent sonar, bool active)
    {
        if (SonarCurrentModeProp == null) { return; }
        Type enumType = SonarCurrentModeProp.PropertyType;
        object? val = Enum.Parse(enumType, active ? "Active" : "Passive", ignoreCase: true);
        SonarCurrentModeProp.SetValue(sonar, val);
        MarkSonarDirty(sonar);
    }

    private static void SetSonarZoom(ItemComponent sonar, float zoom)
    {
        SonarZoomProp?.SetValue(sonar, zoom);
        MarkSonarDirty(sonar);
    }

    private static void ToggleSonarDirectional(ItemComponent sonar, bool enabled)
    {
        SonarUseDirectionalPingField?.SetValue(sonar, enabled);
        SonarUpdateGuiElementsMethod?.Invoke(sonar, null);
        MarkSonarDirty(sonar);
    }

    private static void ToggleSonarMineralScanner(ItemComponent sonar, bool enabled)
    {
        SonarUseMineralScannerProp?.SetValue(sonar, enabled);
        SonarUpdateGuiElementsMethod?.Invoke(sonar, null);
        MarkSonarDirty(sonar);
    }

    private static void MarkSonarDirty(ItemComponent sonar)
    {
        if (GameMain.Client != null)
        {
            SonarUnsentChangesField?.SetValue(sonar, true);
            SonarCorrectionTimerField?.SetValue(sonar, 1f);
        }
    }


    private static void ApplyCenteredBox(GUIFrame frame, int w, int h, int offsetY)
    {
        RectTransform? rt = frame.RectTransform;
        if (rt == null) { return; }
        rt.RelativeSize = Vector2.Zero;
        rt.MinSize = new Point(w, h);
        rt.MaxSize = new Point(w, h);
        rt.NonScaledSize = new Point(w, h);
        rt.SetPosition(Anchor.Center, Pivot.Center);
        rt.RelativeOffset = Vector2.Zero;
        rt.AbsoluteOffset = new Point(0, offsetY);
        rt.RecalculateChildren(true);
    }

    private static void ApplyScopeRect(GUIComponent? comp, int diameter, int offsetX)
    {
        RectTransform? rt = comp?.RectTransform;
        if (rt == null) { return; }
        rt.RelativeSize = Vector2.Zero;
        rt.ScaleBasis = ScaleBasis.Normal;
        rt.MinSize = new Point(diameter, diameter);
        rt.MaxSize = new Point(diameter, diameter);
        rt.NonScaledSize = new Point(diameter, diameter);
        rt.SetPosition(Anchor.Center, Pivot.Center);
        rt.RelativeOffset = Vector2.Zero;
        rt.AbsoluteOffset = new Point(offsetX, 0);
        rt.RecalculateChildren(true);
    }

    private static void CaptureSnapshot(GUIComponent? comp, RectSnapshot snap)
    {
        if (comp?.RectTransform == null || snap.Captured) { return; }
        RectTransform rt = comp.RectTransform;
        snap.RelativeSize = rt.RelativeSize;
        snap.RelativeOffset = rt.RelativeOffset;
        snap.AbsoluteOffset = rt.AbsoluteOffset;
        snap.MinSize = rt.MinSize;
        snap.MaxSize = rt.MaxSize;
        snap.Anchor = rt.Anchor;
        snap.Pivot = rt.Pivot;
        snap.ScaleBasis = rt.ScaleBasis;
        snap.WasVisible = comp.Visible;
        snap.Captured = true;
    }

    private static void RestoreSnapshot(GUIComponent? comp, RectSnapshot snap)
    {
        if (comp?.RectTransform == null || !snap.Captured) { return; }
        RectTransform rt = comp.RectTransform;
        rt.ScaleBasis = snap.ScaleBasis;
        rt.MinSize = snap.MinSize;
        rt.MaxSize = snap.MaxSize;
        rt.RelativeSize = snap.RelativeSize;
        rt.SetPosition(snap.Anchor, snap.Pivot);
        rt.RelativeOffset = snap.RelativeOffset;
        rt.AbsoluteOffset = snap.AbsoluteOffset;
        rt.RecalculateChildren(true);
    }

    public static void RestoreOne(Steering? steering)
    {
        if (steering == null) { return; }
        if (!States.TryGetValue(steering, out NavUiState? state) || state == null || !state.CapturedVisibility) { return; }

        try
        {
            ItemComponent? siblingSonar = GetSiblingSonar(steering.Item);
            GUIComponent? steerArea = SteerAreaField?.GetValue(steering) as GUIComponent;
            GUIComponent? statusContainer = StatusContainerField?.GetValue(steering) as GUIComponent;
            GUIComponent? dockingContainer = DockingContainerField?.GetValue(steering) as GUIComponent;
            GUIComponent? tipContainer = TipContainerField?.GetValue(steering) as GUIComponent;
            GUIComponent? sonarControlContainer = siblingSonar != null ? SonarControlContainerField?.GetValue(siblingSonar) as GUIComponent : null;
            GUIComponent? sonarView = siblingSonar != null ? SonarViewField?.GetValue(siblingSonar) as GUIComponent : null;
            ItemComponent? customInterface = GetSiblingCustomInterface(steering.Item);

            RestoreSnapshot(steering.GuiFrame, state.SteeringFrameSnap);
            RestoreSnapshot(steerArea, state.SteerAreaSnap);
            RestoreSnapshot(siblingSonar?.GuiFrame, state.SonarFrameSnap);
            RestoreSnapshot(sonarView, state.SonarViewSnap);
            RestoreSnapshot(customInterface?.GuiFrame, state.CustomInterfaceSnap);

            if (steering.ControlContainer != null) { steering.ControlContainer.Visible = state.SavedControlContainerVisible; }
            if (statusContainer != null) { statusContainer.Visible = state.SavedStatusContainerVisible; }
            if (dockingContainer != null) { dockingContainer.Visible = state.SavedDockingContainerVisible; }
            if (tipContainer != null) { tipContainer.Visible = state.SavedTipContainerVisible; }
            if (sonarControlContainer != null) { sonarControlContainer.Visible = state.SavedSonarControlContainerVisible; }
            if (steerArea != null) { steerArea.Visible = true; }
            if (sonarView != null) { sonarView.Visible = true; }

            if (steerArea != null)
            {
                steering.SteerRadius = steerArea.Rect.Width / 2f;
            }

            if (state.BackdropHost != null) { state.BackdropHost.Visible = false; }
            if (state.ControlsHost != null) { state.ControlsHost.Visible = false; }
            if (state.LeftFocusShield != null) { state.LeftFocusShield.Visible = false; }
            if (state.RightFocusShield != null) { state.RightFocusShield.Visible = false; }

            state.Controls.Reset();
            state.StatusTabOpen = false;
            state.Applied = false;
        }
        catch { }
    }

    private static void RestoreStatusMonitor(MiniMap? miniMap)
    {
        if (miniMap == null) { return; }
        if (StatusMonitorStates.TryGetValue(miniMap, out StatusMonitorState? st) && st?.BackdropHost != null)
        {
            st.BackdropHost.Visible = false;
        }
    }

    internal static void ClearShuttleDiagnostics()
    {
        cachedDiagSub = null;
        PooledDiagHulls.Clear();
        PooledDiagMachines.Clear();
        lastDiagRefreshTime = 0;
    }

    internal static void ReleaseSubmarine(Submarine sub)
    {
        if (cachedDiagSub == sub) { ClearShuttleDiagnostics(); }
    }

    public static void RestoreAll()
    {
        ClearShuttleDiagnostics();
        foreach (var wr in TrackedSteerings)
        {
            if (wr.TryGetTarget(out Steering? s) && s != null)
            {
                RestoreOne(s);
            }
        }
        TrackedSteerings.Clear();

        foreach (var wr in TrackedStatusMonitors)
        {
            if (wr.TryGetTarget(out MiniMap? mm) && mm != null)
            {
                RestoreStatusMonitor(mm);
            }
        }
        TrackedStatusMonitors.Clear();

        StyledTerminalCount = 0;
        SeparatedHudFilterCount = 0;
    }
}

[HarmonyPatch(typeof(Steering))]
internal static class LegacyNavigationUIPatches
{
    [HarmonyPatch(nameof(Steering.UpdateHUDComponentSpecific))]
    [HarmonyPostfix]
    private static void UpdateHUDPostfix(Steering __instance)
    {
        LegacyNavigationUI.SyncLayout(__instance);
        LegacyNavigationUI.ProcessPendingInput(__instance);
    }

    [HarmonyPatch(nameof(Steering.DrawHUD), new[] { typeof(SpriteBatch), typeof(Rectangle) })]
    [HarmonyPrefix]
    private static bool DrawHUDRectPrefix(Steering __instance, SpriteBatch spriteBatch, Rectangle rect)
    {
        if (!LegacyConfig.LegacyNavigation) { return true; }
        return !LegacyNavigationUI.TryDrawLegacySteeringReticle(__instance, spriteBatch, rect);
    }
}

/// <summary>
/// v0.9.11.2: Strictly separates Navigation Terminal (piloting/autopilot/sonar/docking) and Status Monitor
/// (pure hull/flooding/damage/fire/equipment/power diagnostics) without mutating submarine save files or
/// breaking standalone Sonar Monitors / Handheld Sonars.
/// </summary>
[HarmonyPatch(typeof(Item))]
internal static class LegacyNavStatusSeparationPatches
{
    private struct LinkSuppressionState
    {
        public List<(Item LinkedItem, bool OrigDisplaySideBySide)>? SuppressedLinks;
    }

    [HarmonyPatch(nameof(Item.UpdateHUD))]
    [HarmonyPrefix]
    private static void UpdateHudPrefix(Item __instance, out LinkSuppressionState __state)
    {
        __state = default;
        if (!LegacyConfig.LegacyNavigation || __instance == null || __instance.linkedTo == null || __instance.linkedTo.Count == 0)
        {
            return;
        }

        bool isNavTerminal = LegacyNavigationUI.HasComponent<Steering>(__instance);
        bool isDedicatedStatusMonitor = !isNavTerminal && LegacyNavigationUI.HasComponent<MiniMap>(__instance);
        if (!isNavTerminal && !isDedicatedStatusMonitor) { return; }

        foreach (MapEntity linked in __instance.linkedTo)
        {
            if (linked is not Item linkedItem || !linkedItem.DisplaySideBySideWhenLinked) { continue; }

            bool shouldSuppress = isNavTerminal
                ? LegacyNavigationUI.HasComponent<MiniMap>(linkedItem)
                : (LegacyNavigationUI.HasComponent<Steering>(linkedItem) || LegacyNavigationUI.GetSiblingSonar(linkedItem) != null);

            if (shouldSuppress)
            {
                __state.SuppressedLinks ??= new List<(Item, bool)>(2);
                __state.SuppressedLinks.Add((linkedItem, linkedItem.DisplaySideBySideWhenLinked));
                linkedItem.DisplaySideBySideWhenLinked = false;
            }
        }
    }

    [HarmonyPatch(nameof(Item.UpdateHUD))]
    [HarmonyPostfix]
    private static void UpdateHudPostfix(Item __instance, LinkSuppressionState __state)
    {
        if (__state.SuppressedLinks != null)
        {
            foreach (var (linkedItem, origFlag) in __state.SuppressedLinks)
            {
                linkedItem.DisplaySideBySideWhenLinked = origFlag;
            }
        }

        if (!LegacyConfig.LegacyNavigation || __instance == null) { return; }

        LegacyNavigationUI.FilterActiveHudsForSeparation(__instance);

        if (__instance.GetComponent<Steering>() == null)
        {
            MiniMap? mm = __instance.GetComponent<MiniMap>();
            if (mm != null)
            {
                LegacyNavigationUI.SyncStatusMonitorLayout(mm);
            }
        }
    }

    [HarmonyPatch(nameof(Item.AddToGUIUpdateList))]
    [HarmonyPrefix]
    private static void AddToGuiUpdateListPrefix(Item __instance)
    {
        if (!LegacyConfig.LegacyNavigation || __instance == null) { return; }
        LegacyNavigationUI.FilterActiveHudsForSeparation(__instance);
    }
}
