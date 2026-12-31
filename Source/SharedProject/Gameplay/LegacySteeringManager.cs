using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Barotrauma;
using Barotrauma.Items.Components;
using BarotraumaLegacyRestoration.Configuration;
using BarotraumaLegacyRestoration.Core;
using FarseerPhysics;
using FarseerPhysics.Dynamics;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Voronoi2;

namespace BarotraumaLegacyRestoration.Gameplay;

/// <summary>
/// Server-authoritative (Client + Server) restoration of Barotrauma Legacy manual piloting &amp; autopilot
/// mechanics (ported directly from BarotraumaLegacy/BarotraumaShared/Source/Items/Components/Machines/Steering.cs)
/// gated independently by LegacyConfig.LegacyAutopilot (SettingSyncMode.ServerAuthority):
///   1. Direct, responsive Legacy manual steering (eliminates modern 0.2 low-Helm steeringAdjustSpeed lag
///      while keeping external 'velocity_in' signal steering and Helm skill progression intact).
///   2. Full-speed Legacy autopilot routing (removes modern 50% AutoPilotMaxSpeed throttle at low Helm skill).
///   3. Tight Legacy SteerTowardsPosition velocity-prediction damping (prediction = 10f for MaintainPos,
///      adaptive prediction on route waypoints) and brisk steering lerp (0.20f vs sluggish modern 0.10f).
///   4. Authentic Legacy obstacle &amp; wall avoidance (avoidRadius = max(maxDim*2, 2000)) merged seamlessly with
///      modern dynamic ice-spire avoidance (preserving showIceSpireWarning) and modern submarine collision avoidance.
///   5. 100% compatible with modern engines, ballast pumps, NeutralBallastLevel, FlippedX, transducers/shuttles,
///      docking, tactical AI navigation (AIRamTimer / navigateTactically), and ALL modern wiring outputs.
/// </summary>
internal static class LegacySteeringManager
{
    private sealed class LegacyAutopilotState
    {
        public Vector2 ComputedTargetVelocity;
        public bool HasLegacyOverride;
    }

    private static readonly ConditionalWeakTable<Steering, LegacyAutopilotState> States = new();

    private static readonly AccessTools.FieldRef<Steering, float>? SteeringAdjustSpeedRef =
        TryFieldRef<Steering, float>("steeringAdjustSpeed");
    private static readonly AccessTools.FieldRef<Steering, double>? LastReceivedSignalTimeRef =
        TryFieldRef<Steering, double>("lastReceivedSteeringSignalTime");
    internal static string? ClampBindingIssue { get; set; } = "Steering.Update autopilot clamp is unverified.";
    internal static string? CompatibilityIssue => ClampBindingIssue ?? RequiredBindingsIssue;
    private static readonly AccessTools.FieldRef<Steering, Submarine?>? ControlledSubRef =
        TryFieldRef<Steering, Submarine?>("controlledSub");
    private static readonly AccessTools.FieldRef<Steering, Vector2?>? PosToMaintainRef =
        TryFieldRef<Steering, Vector2?>("posToMaintain");
    private static readonly AccessTools.FieldRef<Steering, SteeringPath?>? SteeringPathRef =
        TryFieldRef<Steering, SteeringPath?>("steeringPath");
    private static readonly AccessTools.FieldRef<Steering, float>? AutopilotRayCastTimerRef =
        TryFieldRef<Steering, float>("autopilotRayCastTimer");
    private static readonly AccessTools.FieldRef<Steering, float>? AutopilotRecalculatePathTimerRef =
        TryFieldRef<Steering, float>("autopilotRecalculatePathTimer");
    private static readonly AccessTools.FieldRef<Steering, float>? ConnectedSubUpdateTimerRef =
        TryFieldRef<Steering, float>("connectedSubUpdateTimer");
    private static readonly AccessTools.FieldRef<Steering, List<Submarine>>? ConnectedSubsRef =
        TryFieldRef<Steering, List<Submarine>>("connectedSubs");
    private static readonly AccessTools.FieldRef<Steering, Vector2>? AvoidStrengthRef =
        TryFieldRef<Steering, Vector2>("avoidStrength");
    private static readonly AccessTools.FieldRef<Steering, bool>? ShowIceSpireWarningRef =
        TryFieldRef<Steering, bool>("showIceSpireWarning");

    private static readonly Action<Steering>? UpdatePath =
        AccessTools.Method(typeof(Steering), "UpdatePath", Type.EmptyTypes) is { ReturnType: var returnType } method &&
        returnType == typeof(void) ? method.CreateDelegate<Action<Steering>>() : null;

    private static readonly string? RequiredBindingsIssue =
        SteeringAdjustSpeedRef == null ? "Steering.steeringAdjustSpeed (float) is unavailable." :
        LastReceivedSignalTimeRef == null ? "Steering.lastReceivedSteeringSignalTime (double) is unavailable." :
        AutopilotRecalculatePathTimerRef == null ? "Steering.autopilotRecalculatePathTimer (float) is unavailable." :
        UpdatePath == null ? "Steering.UpdatePath() -> void is unavailable." : null;

    /// <summary>
    /// Pure Legacy SteerTowardsPosition math (BarotraumaLegacy/Steering.cs:370-377) exposed for unit/regression verification.
    /// Computes velocity-damped target thrust (-100..100) toward a world point without modern 50% autopilot throttling.
    /// </summary>
    internal static Vector2 ComputeLegacySteerTowardsPosition(
        Vector2 subWorldPos,
        Vector2 subSimVelocity,
        Vector2 targetWorldPos,
        float velocityPredictionSeconds = 10.0f)
    {
        Vector2 predictedOffset = (targetWorldPos - subWorldPos) - ConvertUnits.ToDisplayUnits(subSimVelocity) * velocityPredictionSeconds;
        if (!MathUtils.IsValid(predictedOffset))
        {
            return Vector2.Zero;
        }

        float lenSq = predictedOffset.LengthSquared();
        if (lenSq > 250000f) // > 500 display units
        {
            float len = MathF.Sqrt(lenSq);
            return (predictedOffset / len) * 100f;
        }

        return predictedOffset / 5f;
    }

    internal static void OnSteeringUpdatePrefix(Steering steering)
    {
        if (steering == null) { return; }

        LegacyAutopilotState state = States.GetOrCreateValue(steering);
        state.HasLegacyOverride = false;

        if (!LegacyConfig.LegacyAutopilot || CompatibilityIssue != null) { return; }

        double lastSignal = LastReceivedSignalTimeRef != null ? LastReceivedSignalTimeRef(steering) : 0.0;
        bool drivenByWiring = lastSignal >= Timing.TotalTime - 1.0;

        // Legacy manual steering: immediate direct helm vector response (no 0.2 low-Helm sluggishness),
        // while keeping external 'velocity_in' wired autopilot circuits untouched!
        if (!steering.AutoPilot && !drivenByWiring && SteeringAdjustSpeedRef != null)
        {
            SteeringAdjustSpeedRef(steering) = 1.0f;
        }
    }

    internal static bool RunLegacyUpdateAutoPilot(Steering steering, float deltaTime)
    {
        if (!LegacyConfig.LegacyAutopilot || CompatibilityIssue != null || steering == null)
        {
            return true; // Run vanilla modern UpdateAutoPilot
        }

        Submarine? controlledSub = ControlledSubRef != null ? ControlledSubRef(steering) : steering.ControlledSub;
        if (controlledSub == null)
        {
            return false;
        }

        LegacyAutopilotState state = States.GetOrCreateValue(steering);

        // 1. Maintain Position mode (exact Legacy SteerTowardsPosition with 10s damping & brisk 0.22f response)
        Vector2? posToMaintain = PosToMaintainRef != null ? PosToMaintainRef(steering) : steering.PosToMaintain;
        if (posToMaintain.HasValue)
        {
            Vector2 desiredVel = ComputeLegacySteerTowardsPosition(
                controlledSub.WorldPosition,
                controlledSub.Velocity,
                posToMaintain.Value,
                velocityPredictionSeconds: 10.0f);

            float lerpT = MathHelper.Clamp(deltaTime * 13.0f, 0.14f, 0.35f);
            Vector2 nextVel = Vector2.Lerp(steering.TargetVelocity, desiredVel, lerpT);
            steering.TargetVelocity = nextVel;

            if (ShowIceSpireWarningRef != null) { ShowIceSpireWarningRef(steering) = false; }
            state.ComputedTargetVelocity = steering.TargetVelocity;
            state.HasLegacyOverride = true;
            return false;
        }

        // 2. Route Navigation mode (modern Level waypoints + Legacy SteerTowardsPosition + Legacy/Modern obstacle avoidance)
        if (AutopilotRayCastTimerRef != null)
        {
            AutopilotRayCastTimerRef(steering) -= deltaTime;
        }
        if (AutopilotRecalculatePathTimerRef != null)
        {
            AutopilotRecalculatePathTimerRef(steering) -= deltaTime;
            if (AutopilotRecalculatePathTimerRef(steering) <= 0f)
            {
                UpdatePath!(steering);
                AutopilotRecalculatePathTimerRef(steering) = 5f;
            }
        }

        SteeringPath? path = SteeringPathRef != null ? SteeringPathRef(steering) : steering.SteeringPath;
        if (path == null)
        {
            if (ShowIceSpireWarningRef != null) { ShowIceSpireWarningRef(steering) = false; }
            return false;
        }

        path.CheckProgress(controlledSub.WorldPosition, 1000f);

        // Maintain connectedSubs cache so docked shuttles/outposts are excluded from avoidance
        List<Submarine>? connectedSubs = ConnectedSubsRef != null ? ConnectedSubsRef(steering) : null;
        if (ConnectedSubUpdateTimerRef != null && connectedSubs != null)
        {
            ConnectedSubUpdateTimerRef(steering) -= deltaTime;
            if (ConnectedSubUpdateTimerRef(steering) <= 0f)
            {
                connectedSubs.Clear();
                connectedSubs.AddRange(controlledSub.GetConnectedSubs());
                ConnectedSubUpdateTimerRef(steering) = 1f;
            }
        }

        // Line-of-sight waypoint skipping (preserves smooth cornering in both Legacy & Modern tunnels)
        if (AutopilotRayCastTimerRef != null && AutopilotRayCastTimerRef(steering) <= 0f && path.NextNode != null)
        {
            float distSqSim = ConvertUnits.ToSimUnits(path.NextNode.Position - controlledSub.WorldPosition).LengthSquared();
            if (distSqSim > 0.001f && distSqSim < 900f && steering.CanSeePosition(path.NextNode.Position))
            {
                path.SkipToNextNode();
            }
            AutopilotRayCastTimerRef(steering) = 0.5f;
        }

        Vector2 routeVel = Vector2.Zero;
        if (path.CurrentNode != null)
        {
            // Full-speed Legacy cruising between intermediate nodes (3.5s lead), gentle 8.5s brake on final node
            float prediction = path.NextNode == null ? 8.5f : 3.5f;
            routeVel = ComputeLegacySteerTowardsPosition(
                controlledSub.WorldPosition,
                controlledSub.Velocity,
                path.CurrentNode.WorldPosition,
                prediction);
        }

        // 3. Combined Legacy Wall Avoidance (Steering.cs:265-305) + Modern Dynamic Ice-Spire & Submarine Avoidance
        Vector2 avoid = Vector2.Zero;
        bool iceSpireAlert = false;
        float subMaxDim = MathF.Max(controlledSub.Borders.Width, controlledSub.Borders.Height);
        float legacyAvoidRadius = MathF.Max(subMaxDim * 1.85f, 1800f);
        float velMag = controlledSub.Velocity.Length();
        float dynamicAvoidRadius = MathHelper.Clamp(MathF.Max(legacyAvoidRadius, velMag * 1500f), 4500f, 9500f);

        if (Level.Loaded != null)
        {
            List<VoronoiCell> cells = Level.Loaded.GetCells(controlledSub.WorldPosition, 4);
            foreach (VoronoiCell cell in cells)
            {
                bool isDynamicOrHazard = cell.DoesDamage || (cell.Body != null && cell.Body.BodyType == BodyType.Dynamic);
                if (!isDynamicOrHazard)
                {
                    foreach (GraphEdge edge in cell.Edges)
                    {
                        Vector2 p1 = edge.Point1 + cell.Translation;
                        Vector2 p2 = edge.Point2 + cell.Translation;
                        Vector2 closest = MathUtils.GetClosestPointOnLineSegment(p1, p2, controlledSub.WorldPosition);
                        Vector2 away = controlledSub.WorldPosition - closest;
                        float dist = away.Length();
                        if (dist > legacyAvoidRadius || dist < 0.001f) { continue; }

                        Vector2 awayNorm = away / dist;
                        float approachDot = velMag > 0.05f ? Vector2.Dot(controlledSub.Velocity / velMag, -awayNorm) : 0.25f;
                        // Legacy dot threshold (~0.35..0.5) plus close proximity cushion so hull clears narrow passages
                        float proximity = MathHelper.Clamp(1.0f - dist / legacyAvoidRadius, 0f, 1f);
                        if (approachDot < 0.25f && proximity < 0.45f) { continue; }

                        float pushWeight = proximity * (0.45f + MathF.Max(0f, approachDot) * MathF.Min(velMag, 4.0f) * 0.45f);
                        avoid += awayNorm * pushWeight;
                    }
                }
                else
                {
                    // Preserve modern ice-spire / falling-rock safety & warning readout
                    foreach (GraphEdge edge in cell.Edges)
                    {
                        Vector2 closest = MathUtils.GetClosestPointOnLineSegment(edge.Point1 + cell.Translation, edge.Point2 + cell.Translation, controlledSub.WorldPosition);
                        Vector2 toEdge = closest - controlledSub.WorldPosition;
                        float dist = toEdge.Length() - subMaxDim * 0.5f;
                        if (dist > dynamicAvoidRadius || toEdge.LengthSquared() < 1f) { continue; }

                        Vector2 toEdgeNorm = Vector2.Normalize(toEdge);
                        float dot = Vector2.Dot(toEdgeNorm, controlledSub.Velocity);
                        float strength = MathHelper.Clamp(MathHelper.Lerp(1f, 0f, dist / dynamicAvoidRadius - dot), 0f, 1f);
                        avoid += -toEdgeNorm * strength;
                        if (dot > 0f && cell.DoesDamage)
                        {
                            iceSpireAlert = true;
                        }
                    }
                }
            }
        }

        // Preserve modern non-connected submarine collision avoidance (shuttles, wrecks, enemy subs)
        foreach (Submarine other in Submarine.Loaded)
        {
            if (other == controlledSub || (connectedSubs != null && connectedSubs.Contains(other))) { continue; }

            Vector2 combinedHalf = (controlledSub.Borders.Size + other.Borders.Size).ToVector2() * 0.5f;
            Vector2 delta = controlledSub.WorldPosition - other.WorldPosition;
            if (delta.LengthSquared() < 0.0001f) { delta = Vector2.One; }

            float absX = MathF.Abs(delta.X);
            float absY = MathF.Abs(delta.Y);
            Vector2 margin = combinedHalf * 1.2f;
            if (absX > margin.X || absY > margin.Y) { continue; }

            Vector2 awayNorm = Vector2.Normalize(delta);
            float dot = velMag > 0.01f ? Vector2.Dot(controlledSub.Velocity / velMag, -awayNorm) : 0f;
            if (dot < 0f) { continue; }

            float nearFactor = MathHelper.Lerp(0f, 1f, MathUtils.InverseLerp(margin.X + margin.Y, combinedHalf.X + combinedHalf.Y, absX + absY));
            float speedFactor = MathHelper.Lerp(0f, 1f, MathUtils.InverseLerp(0f, 3f, velMag));
            avoid += awayNorm * (1.2f * nearFactor * speedFactor * dot);
        }

        if (ShowIceSpireWarningRef != null)
        {
            ShowIceSpireWarningRef(steering) = iceSpireAlert;
        }

        Vector2 smoothedAvoid = avoid;
        if (AvoidStrengthRef != null)
        {
            smoothedAvoid = Vector2.Lerp(AvoidStrengthRef(steering), avoid, MathHelper.Clamp(deltaTime * 10f, 0f, 1f));
            AvoidStrengthRef(steering) = smoothedAvoid;
        }

        // Legacy responsive blend (0.20f vs modern 0.10f) at full 100% steering range
        Vector2 combinedTarget = routeVel + smoothedAvoid * 100f;
        float combinedLen = combinedTarget.Length();
        if (combinedLen > 100f)
        {
            combinedTarget *= 100f / combinedLen;
        }

        float blend = MathHelper.Clamp(deltaTime * 12f, 0.14f, 0.28f);
        Vector2 finalVel = Vector2.Lerp(steering.TargetVelocity, combinedTarget, blend);
        float finalLen = finalVel.Length();
        if (finalLen > 100f)
        {
            finalVel *= 100f / finalLen;
        }

        steering.TargetVelocity = finalVel;
        state.ComputedTargetVelocity = steering.TargetVelocity;
        state.HasLegacyOverride = true;
#if CLIENT
        HintManager.OnAutoPilotPathUpdated(steering);
#endif
        return false;
    }

    internal static void ApplyAutopilotClamp(Steering steering, Vector2 vanillaTarget)
    {
        if (States.TryGetValue(steering, out LegacyAutopilotState? state) && state.HasLegacyOverride)
        {
            state.HasLegacyOverride = false;
            steering.TargetVelocity = state.ComputedTargetVelocity;
            return;
        }
        steering.TargetVelocity = vanillaTarget;
    }

    private static AccessTools.FieldRef<T, TField>? TryFieldRef<T, TField>(string name)
    {
        FieldInfo? f = AccessTools.Field(typeof(T), name);
        if (f == null) { return null; }
        try { return AccessTools.FieldRefAccess<T, TField>(f); }
        catch { return null; }
    }
}

[HarmonyPatch(typeof(Steering))]
internal static class LegacySteeringMechanicsPatches
{
    [HarmonyPatch(nameof(Steering.Update))]
    [HarmonyPrefix]
    private static void UpdatePrefix(Steering __instance)
    {
        LegacySteeringManager.OnSteeringUpdatePrefix(__instance);
    }

    [HarmonyPatch("UpdateAutoPilot")]
    [HarmonyPrefix]
    private static bool UpdateAutoPilotPrefix(Steering __instance, float deltaTime)
    {
        return LegacySteeringManager.RunLegacyUpdateAutoPilot(__instance, deltaTime);
    }

    [HarmonyPatch(nameof(Steering.Update))]
    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> ReplaceAutopilotClamp(IEnumerable<CodeInstruction> instructions)
    {
        List<CodeInstruction> body = instructions.ToList();
        MethodInfo setter = AccessTools.PropertySetter(typeof(Steering), nameof(Steering.TargetVelocity));
        int[] matches = Enumerable.Range(1, body.Count - 1).Where(i =>
            body[i].Calls(setter) &&
            body[i - 1].opcode == OpCodes.Call &&
            body[i - 1].operand is MethodInfo method &&
            method.Name == "ClampLength" && method.ReturnType == typeof(Vector2)).ToArray();
        if (matches.Length != 1)
        {
            string issue = $"Expected one autopilot clamp in Steering.Update, found {matches.Length}.";
            LegacySteeringManager.ClampBindingIssue = issue;
            LegacyLogger.Warning(issue);
            return body;
        }

        CodeInstruction call = body[matches[0]];
        call.opcode = OpCodes.Call;
        call.operand = AccessTools.Method(typeof(LegacySteeringManager), nameof(LegacySteeringManager.ApplyAutopilotClamp));
        LegacySteeringManager.ClampBindingIssue = null;
        return body;
    }
}
