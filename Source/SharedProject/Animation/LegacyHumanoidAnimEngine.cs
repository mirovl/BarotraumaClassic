using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Barotrauma;
using Barotrauma.Extensions;
using Barotrauma.Items.Components;
using Barotrauma.Networking;
using BarotraumaLegacyRestoration.Configuration;
using BarotraumaLegacyRestoration.Core;
using FarseerPhysics;
using FarseerPhysics.Dynamics;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace BarotraumaLegacyRestoration.Animation;

/// <summary>
/// Authentic Barotrauma Legacy (v0.8.2.3+) human animation engine ported directly from
/// BarotraumaLegacy/BarotraumaShared/Source/Characters/Animation/HumanoidAnimController.cs
/// and Content/Characters/Human/human.xml.
///
/// Runs in SharedProject (both Client and DedicatedServer) and replaces modern
/// HumanoidAnimController.UpdateStanding, UpdateSwimming, AnimController.UpdateClimbing,
/// and AnimController.HandIK via Harmony Prefix (returning false) when LegacyAnimations is enabled,
/// eliminating all conflicting simultaneous modern/Legacy limb forces.
///
/// Key structural adaptations between Legacy (2-bone arm, 0-deg Foot, 1.0 scale) and Modern
/// (3-bone Arm->Forearm->Hand, 90-deg Foot SpriteOrientation, LimbScale=0.5, AngularDamping=50):
/// - Reversible per-ragdoll physics calibration: widens modern Hip [-12,+45] -> Legacy [-30,+110],
///   straightens Knee [-145,-5] -> [-120,0] and Elbow [5,170] -> [0,170], caps Ankle [-70,+30] -> [-70,+5],
///   widens Neck [-20,+45] -> [-55,+45], and lowers Arm/Forearm/Hand AngularDamping 50 -> 10
///   (close to Legacy 7) with matching calibrated LegacyHandIK torques so held/aimed items never oscillate.
/// - Converts Legacy Foot target angles by -Dir * Pi/2 to match Modern Foot SpriteOrientation=90.
/// - Preserves modern Collider.LinearVelocity / MovementSpeed / ClimbSpeed / ColliderIndex / DoHoldItem
///   GetAimWobble so gameplay pacing, diving suits, AI, and MP prediction stay intact.
/// - Cleanly falls back to vanilla for non-human creatures, incapacitated/stunned/dead ragdolls,
///   simple physics, AnimationTestPose, and special affliction/modded animations (Vomit/Spasm/DrunkenWalk).
/// </summary>
internal static class LegacyHumanoidAnimEngine
{
    // Exact Legacy human.xml constants (ConvertUnits = 100 px/m in both Legacy and Modern)
    // Calibrated in v0.9.10.1 to our Legacy-proportioned human skeleton (~160px tall vs Legacy 155px!):
    //   Neck->Waist = 48.5px (vs Modern 60.3px, Legacy 43px), Hip->Knee = 33.8px (vs Modern 38.4px, Legacy 29px)
    //   Straight leg height from floor to Torso center = 1.128m -> exact Legacy torsoposition="115" (1.15f)!
    internal const float LegacyWalkSpeed = 1.5f;
    internal const float LegacySwimSpeed = 2.0f;
    internal const float LegacyStepSizeX = 0.42f;           // human.xml: stepsize="42.0, 12.0"
    internal const float LegacyStepSizeY = 0.12f;
    internal const float LegacyWalkAnimSpeedDeg = 4.58f;    // human.xml: walkanimspeed="4.58"
    internal static readonly float LegacyWalkAnimSpeedRad = MathHelper.ToRadians(LegacyWalkAnimSpeedDeg);
    internal const float LegacyLegTorque = 15.0f;           // Calibrated Legacy shin kick (video-matched v0.9.10.2 knee tuck!)
    internal const float LegacyThighTorque = -5.0f;         // Calibrated Legacy running thigh swing (natural [-37..+88] deg stride!)
    internal const float LegacyHeadPosition = 1.50f;        // Calibrated zero-stress Legacy head height (human.xml: 1.54m)
    internal const float LegacyTorsoPosition = 1.15f;       // Exact Legacy human.xml torsoposition="115"
    internal const float LegacyCrouchTorsoPosition = 0.74f; // Calibrated Legacy one-knee crouch torso height
    internal const float LegacyCrouchHeadPosition = 1.09f;  // Zero-stress neck span above crouch torso
    internal const float LegacyClimbStepHeight = 0.30f;     // Legacy UpdateClimbing: ConvertUnits.ToSimUnits(30.0f)

    // Calibrated Legacy HumanDefaultRagdoll joint anchor Y offsets (unflipped atlas px before JointScale=0.5)
    internal const float LegacyNeckTorsoAnchorY = 54.0f;     // Modern: +67.14 -> lowers Head -6.6 world px onto slim Torso
    internal const float LegacyShoulderTorsoAnchorY = 35.0f; // Modern: +43.14 -> lowers Arms -4.1 world px to mid-thigh reach
    internal const float LegacyWaistTorsoAnchorY = -43.0f;   // Modern: -53.38 -> lifts Waist +5.2 world px (Torso span 60.3 -> 48.5px!)
    internal const float LegacyHipWaistAnchorY = -10.5f;     // Modern: -6.70  -> authentic Legacy waist-to-hip clearance
    internal const float LegacyHipThighAnchorY = 33.0f;      // Modern: +37.58 -> aligns thigh top cleanly to Legacy hip
    internal const float LegacyKneeThighAnchorY = -34.5f;    // Modern: -39.20 -> Thigh span 38.4 -> 33.8px (Legacy 29px x 1.09)

    // Reference limb masses for clean torque normalization without amplifying Modern's higher rectangle inertia
    private const float LegacyThighMass = 0.85f;
    private const float LegacyLegMass = 0.55f;

    // Legacy calibrated AngularDamping for arms/forearms/hands (Legacy=7, Modern=50)
    internal const float LegacyArmAngularDamping = 10.0f;

    // Slope thresholds matching modern collision geometry so characters never clip into steep terrain
    private static readonly float SlowlyWalkableSlopeNormalX = MathF.Sin(MathHelper.ToRadians(30f));
    private static readonly float SteepestWalkableSlopeNormalX = MathF.Sin(MathHelper.ToRadians(55f));
    private const float MaxSpeedOnStairs = 1.7f;
    private const float SteepSlopePushMagnitude = 1.7f;

    // Cached reflection metadata (validated by LegacyLifecycleVerifier Section 2)
    private static readonly FieldInfo? OverrideTargetMovementField = AccessTools.Field(typeof(Ragdoll), "overrideTargetMovement");
    private static readonly FieldInfo? FloorNormalField = AccessTools.Field(typeof(Ragdoll), "floorNormal");
    private static readonly FieldInfo? FloorFixtureField = AccessTools.Field(typeof(Ragdoll), "floorFixture");
    private static readonly FieldInfo? StandOnFloorYField = AccessTools.Field(typeof(Ragdoll), "standOnFloorY");
    private static readonly FieldInfo? SurfaceYField = AccessTools.Field(typeof(Ragdoll), "surfaceY");
    private static readonly FieldInfo? OnGroundField = AccessTools.Field(typeof(Ragdoll), "onGround");
    private static readonly FieldInfo? CurrentHullField = AccessTools.Field(typeof(Ragdoll), "currentHull");
    private static readonly FieldInfo? AimingField = AccessTools.Field(typeof(AnimController), "aiming");
    private static readonly FieldInfo? RightShoulderField = AccessTools.Field(typeof(AnimController), "rightShoulder");
    private static readonly FieldInfo? LeftShoulderField = AccessTools.Field(typeof(AnimController), "leftShoulder");
    private static readonly FieldInfo? UpperArmLengthField = AccessTools.Field(typeof(AnimController), "upperArmLength");
    private static readonly FieldInfo? ForearmLengthField = AccessTools.Field(typeof(AnimController), "forearmLength");
    private static readonly FieldInfo? PrevFootPosField = AccessTools.Field(typeof(AnimController), "prevFootPos");
    private static readonly FieldInfo? MovementLerpField = AccessTools.Field(typeof(HumanoidAnimController), "movementLerp");
    private static readonly FieldInfo? LowerLegLengthField = AccessTools.Field(typeof(HumanoidAnimController), "lowerLegLength");
    private static readonly PropertyInfo? WalkPosProp = AccessTools.Property(typeof(AnimController), nameof(AnimController.WalkPos));
    private static readonly PropertyInfo? RightHandIKPosProp = AccessTools.Property(typeof(AnimController), nameof(AnimController.RightHandIKPos));
    private static readonly PropertyInfo? LeftHandIKPosProp = AccessTools.Property(typeof(AnimController), nameof(AnimController.LeftHandIKPos));
    private static readonly PropertyInfo? AimingProp = AccessTools.Property(typeof(AnimController), "Aiming");
    private static readonly MethodInfo? RotateHeadMethod = AccessTools.Method(typeof(AnimController), "RotateHead", new[] { typeof(Limb) });
    private static readonly MethodInfo? CalculateLegLengthsMethod = AccessTools.Method(typeof(HumanoidAnimController), "CalculateLegLengths");

    // Fast zero-allocation field ref delegates
    private static readonly AccessTools.FieldRef<Ragdoll, Vector2?>? OverrideTargetMovementRef = TryFieldRef<Ragdoll, Vector2?>(OverrideTargetMovementField);
    private static readonly AccessTools.FieldRef<Ragdoll, Vector2>? FloorNormalRef = TryFieldRef<Ragdoll, Vector2>(FloorNormalField);
    private static readonly AccessTools.FieldRef<Ragdoll, Fixture>? FloorFixtureRef = TryFieldRef<Ragdoll, Fixture>(FloorFixtureField);
    private static readonly AccessTools.FieldRef<Ragdoll, float>? StandOnFloorYRef = TryFieldRef<Ragdoll, float>(StandOnFloorYField);
    private static readonly AccessTools.FieldRef<Ragdoll, float>? SurfaceYRef = TryFieldRef<Ragdoll, float>(SurfaceYField);
    private static readonly AccessTools.FieldRef<Ragdoll, bool>? OnGroundRef = TryFieldRef<Ragdoll, bool>(OnGroundField);
    private static readonly AccessTools.FieldRef<Ragdoll, Hull>? CurrentHullRef = TryFieldRef<Ragdoll, Hull>(CurrentHullField);
    private static readonly AccessTools.FieldRef<AnimController, LimbJoint>? RightShoulderRef = TryFieldRef<AnimController, LimbJoint>(RightShoulderField);
    private static readonly AccessTools.FieldRef<AnimController, LimbJoint>? LeftShoulderRef = TryFieldRef<AnimController, LimbJoint>(LeftShoulderField);
    private static readonly AccessTools.FieldRef<AnimController, float>? UpperArmLengthRef = TryFieldRef<AnimController, float>(UpperArmLengthField);
    private static readonly AccessTools.FieldRef<AnimController, float>? ForearmLengthRef = TryFieldRef<AnimController, float>(ForearmLengthField);
    private static readonly AccessTools.FieldRef<AnimController, float>? PrevFootPosRef = TryFieldRef<AnimController, float>(PrevFootPosField);
    private static readonly AccessTools.FieldRef<HumanoidAnimController, float>? MovementLerpRef = TryFieldRef<HumanoidAnimController, float>(MovementLerpField);
    private static readonly AccessTools.FieldRef<HumanoidAnimController, float>? LowerLegLengthRef = TryFieldRef<HumanoidAnimController, float>(LowerLegLengthField);

    private static readonly Action<AnimController, float>? SetWalkPosDelegate = CreatePropSetter<AnimController, float>(WalkPosProp);
    private static readonly Action<AnimController, Vector2>? SetRightHandIKPosDelegate = CreatePropSetter<AnimController, Vector2>(RightHandIKPosProp);
    private static readonly Action<AnimController, Vector2>? SetLeftHandIKPosDelegate = CreatePropSetter<AnimController, Vector2>(LeftHandIKPosProp);
    private static readonly Func<AnimController, bool>? GetAimingDelegate = CreatePropGetter<AnimController, bool>(AimingProp);
    private static readonly Action<AnimController, Limb>? RotateHeadDelegate = CreateMethodDelegate<Action<AnimController, Limb>>(RotateHeadMethod);

    // Reversible per-ragdoll physics + proportion calibration store (per-controller snapshots)
    private readonly record struct JointSnapshot(
        LimbJoint Joint,
        bool HasLimits,
        float UnflippedLowerRad,
        float UnflippedUpperRad,
        bool HasAnchors,
        Vector2 UnflippedAnchorA,
        Vector2 UnflippedAnchorB);
    private readonly record struct LimbPhysicsSnapshot(Limb Limb, float AngularDamping, float PullJointMaxForce);

    private sealed class RagdollCalibration
    {
        public bool Applied;
        public int LimbCount;
        public int JointCount;
        public readonly List<JointSnapshot> Joints = new();
        public readonly List<LimbPhysicsSnapshot> Limbs = new();
    }

    private static readonly ConditionalWeakTable<HumanoidAnimController, RagdollCalibration> Calibrations = new();
    private static readonly List<WeakReference<HumanoidAnimController>> TrackedRagdolls = new();
    private static readonly object SyncLock = new();
    private static int registrationsSincePrune;
    private static bool legLengthFailureLogged;

    public static int CalibratedRagdollCount
    {
        get
        {
            lock (SyncLock)
            {
                int active = 0;
                for (int i = TrackedRagdolls.Count - 1; i >= 0; i--)
                {
                    if (TrackedRagdolls[i].TryGetTarget(out var anim) && CanRestore(anim) &&
                        Calibrations.TryGetValue(anim, out var cal) &&
                        cal.Applied)
                    {
                        active++;
                    }
                    else if (anim == null || !CanRestore(anim))
                    {
                        TrackedRagdolls.RemoveAt(i);
                    }
                }
                return active;
            }
        }
    }

    public static void Init()
    {
        lock (SyncLock)
        {
            TrackedRagdolls.Clear();
        }
    }

    public static void OnSettingChanged(bool enabled)
    {
        lock (SyncLock)
        {
            for (int i = TrackedRagdolls.Count - 1; i >= 0; i--)
            {
                if (!TrackedRagdolls[i].TryGetTarget(out var anim) || !CanRestore(anim))
                {
                    TrackedRagdolls.RemoveAt(i);
                    continue;
                }

                if (enabled && (Compatibility.CompatibilityManager.Active.Mode(Compatibility.CompatibilityFeature.HumanAnimation) == Compatibility.CompatibilityMode.Native || !IsMedicalAnimation(anim.CurrentAnimationParams)))
                {
                    EnsureCalibrated(anim);
                }
                else
                {
                    RestoreRagdoll(anim);
                }
            }
        }
        LegacyLogger.Info($"LegacyHumanoidAnimEngine setting changed -> {(enabled ? "ON (Legacy Prefix engine active)" : "OFF (vanilla modern controller restored)")}.");
    }

    // A weak target can outlive Character.Remove. Ragdoll.Limbs itself logs an error
    // after teardown, so check the owner and collider before even reading that property.
    private static bool CanRestore(HumanoidAnimController anim) =>
        anim.Character is { Removed: false } owner && ReferenceEquals(owner.AnimController, anim)
        && anim.Collider is { Removed: false } && anim.LimbJoints != null;

    private static bool Live(Limb? limb) => limb is { Removed: false, body: { Removed: false } };

    public static void Dispose() => ReleaseRound();

    internal static void ReleaseRound()
    {
        lock (SyncLock)
        {
            for (int i = TrackedRagdolls.Count - 1; i >= 0; i--)
            {
                if (TrackedRagdolls[i].TryGetTarget(out var anim))
                {
                    RestoreRagdoll(anim);
                }
            }
            TrackedRagdolls.Clear();
            Calibrations.Clear();
            registrationsSincePrune = 0;
        }
    }

    internal static bool IsMedicalAnimation(AnimationParams? animation)
    {
        if (Compatibility.CompatibilityManager.Active.Mode(Compatibility.CompatibilityFeature.HumanAnimation) == Compatibility.CompatibilityMode.Native ||
            animation?.FileNameWithoutExtension is not string name ||
            !(name.StartsWith("HumanProne", StringComparison.OrdinalIgnoreCase) || name.StartsWith("HumanWheelchair", StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }
        return Compatibility.CompatibilityManager.Active.MedicalProvider is { } provider &&
            ReferenceEquals(animation.Path.ContentPackage, provider);
    }

    /// <summary>
    /// Determines whether the ported Legacy human animation engine should take full control
    /// of this character's standing/swimming/climbing/HandIK step.
    /// Falls back cleanly to modern vanilla for non-humans, incapacitated/ragdolled/dead characters,
    /// simple physics, AnimationTestPose, and special affliction/custom animations (Vomit/Spasm/DrunkenWalk/modded).
    /// </summary>
    internal static bool ShouldUseLegacyEngine(HumanoidAnimController? anim)
    {
        if (!LegacyConfig.LegacyAnimations || anim == null) { return false; }
        Character? ch = anim.Character;
        if (ch == null || ch.Removed || !ch.IsHuman) { return false; }
        if (anim.SimplePhysicsEnabled || anim.AnimationTestPose) { return false; }
        if (Compatibility.CompatibilityManager.Active.Mode(Compatibility.CompatibilityFeature.HumanAnimation) != Compatibility.CompatibilityMode.Native
            && IsMedicalAnimation(anim.CurrentAnimationParams))
        {
            RestoreRagdoll(anim);
            return false;
        }
        if (ch.IsDead || ch.IsIncapacitated || ch.Stun > 0f || !ch.CanMove) { return false; }
        if (anim.ForceSelectAnimationType != AnimationType.NotDefined) { return false; }

        // Preserve special affliction/comedic/modded animations (DrunkenWalk, Spasm, Vomit, JollyWalk, etc.)
        AnimationParams? currentParams = anim.CurrentAnimationParams;
        if (currentParams != null)
        {
            string? fn = currentParams.FileNameWithoutExtension;
            if (!string.IsNullOrEmpty(fn) && !fn.StartsWith("Human", StringComparison.OrdinalIgnoreCase))
            {
                // Impacts may select vanilla DrunkenWalk after the stun expires.
                // Keep its reduced target speed, but do not switch gravity and
                // walking axes back to upright against an inverted airlock door.
                return fn.Equals("DrunkenWalk",StringComparison.OrdinalIgnoreCase)
                    && PhysicsFoundation.HullRoll.NeedsCeilingFrame(anim);
            }
        }

        return true;
    }

    /// <summary>
    /// Reversibly applies Legacy joint limits and arm AngularDamping to a live human ragdoll.
    /// Captures exact unflipped vanilla values once so toggling LegacyAnimations OFF or disposing
    /// restores the ragdoll to 100% vanilla physics regardless of how many times the character flipped.
    /// </summary>
    internal static void EnsureCalibrated(HumanoidAnimController anim)
    {
        if (anim == null || !CanRestore(anim)) { return; }

        if (!Calibrations.TryGetValue(anim, out RagdollCalibration? cal))
        {
            cal = new RagdollCalibration();
            Calibrations.Add(anim, cal);
            lock (SyncLock)
            {
                if (++registrationsSincePrune >= 64)
                {
                    TrackedRagdolls.RemoveAll(static entry => !entry.TryGetTarget(out var tracked) ||
                        !CanRestore(tracked));
                    registrationsSincePrune = 0;
                }
                TrackedRagdolls.Add(new WeakReference<HumanoidAnimController>(anim));
            }
        }

        // Re-capture if ragdoll was recreated (Recreate() replaces Limb & LimbJoint instances)
        if (cal.Applied &&
            cal.LimbCount == anim.Limbs.Length &&
            cal.JointCount == anim.LimbJoints.Length &&
            (cal.Limbs.Count == 0 || anim.Limbs.Contains(cal.Limbs[0].Limb)))
        {
            return;
        }

        cal.Joints.Clear();
        cal.Limbs.Clear();
        cal.LimbCount = anim.Limbs.Length;
        cal.JointCount = anim.LimbJoints.Length;

        foreach (LimbJoint? joint in anim.LimbJoints)
        {
            if (joint == null || joint.IsSevered || joint.Joint == null) { continue; }

            float legacyLowerDeg = 0f, legacyUpperDeg = 0f;
            bool hasLimits = joint.weldJoint == null && joint.revoluteJoint != null &&
                             TryGetLegacyJointLimitsDegrees(joint, out legacyLowerDeg, out legacyUpperDeg);

            bool hasAnchors = TryGetLegacyJointAnchorYOverrides(joint, out float? anchorAYAtlas, out float? anchorBYAtlas);
            if (!hasLimits && !hasAnchors) { continue; }

            // Record unflipped (Dir >= 0) vanilla limits & anchors so Restore works after any number of Flips
            float sign = joint.Dir >= 0f ? 1f : -1f;
            float origLower = hasLimits ? (joint.Dir >= 0f ? joint.LowerLimit : -joint.UpperLimit) : 0f;
            float origUpper = hasLimits ? (joint.Dir >= 0f ? joint.UpperLimit : -joint.LowerLimit) : 0f;
            Vector2 origAnchorA = new Vector2(joint.LocalAnchorA.X * sign, joint.LocalAnchorA.Y);
            Vector2 origAnchorB = new Vector2(joint.LocalAnchorB.X * sign, joint.LocalAnchorB.Y);

            cal.Joints.Add(new JointSnapshot(joint, hasLimits, origLower, origUpper, hasAnchors, origAnchorA, origAnchorB));

            if (hasLimits)
            {
                ApplyJointLimits(joint, MathHelper.ToRadians(legacyLowerDeg), MathHelper.ToRadians(legacyUpperDeg));
            }
            if (hasAnchors)
            {
                float jointScale = (joint.Params != null && joint.ragdoll?.RagdollParams != null) ? joint.Scale : 0.5f;
                Vector2 newA = new Vector2(origAnchorA.X, anchorAYAtlas.HasValue ? ConvertUnits.ToSimUnits(anchorAYAtlas.Value * jointScale) : origAnchorA.Y);
                Vector2 newB = new Vector2(origAnchorB.X, anchorBYAtlas.HasValue ? ConvertUnits.ToSimUnits(anchorBYAtlas.Value * jointScale) : origAnchorB.Y);
                ApplyJointAnchors(joint, newA, newB);
            }
        }

        foreach (Limb? limb in anim.Limbs)
        {
            if (limb?.body?.FarseerBody == null || limb.Removed || limb.IsSevered) { continue; }
            bool isArmSegment = limb.type is LimbType.LeftArm or LimbType.RightArm
                or LimbType.LeftForearm or LimbType.RightForearm
                or LimbType.LeftHand or LimbType.RightHand;
            bool isCorePull = limb.type is LimbType.Torso or LimbType.Head or LimbType.Waist;
            if (!isArmSegment && !isCorePull) { continue; }

            float origDamping = limb.body.FarseerBody.AngularDamping;
            float origPullForce = limb.PullJointMaxForce;
            cal.Limbs.Add(new LimbPhysicsSnapshot(limb, origDamping, origPullForce));

            if (isArmSegment)
            {
                limb.body.FarseerBody.AngularDamping = LegacyArmAngularDamping;
            }
        }

        cal.Applied = true;
        TryRefreshLegLengths(anim);
    }

    internal static void RestoreRagdoll(HumanoidAnimController anim)
    {
        if (anim == null || !Calibrations.TryGetValue(anim, out RagdollCalibration? cal) || !cal.Applied)
        {
            return;
        }

        if (!CanRestore(anim))
        {
            Calibrations.Remove(anim);
            return;
        }

        foreach (var j in cal.Joints)
        {
            if (j.Joint == null || j.Joint.IsSevered || j.Joint.Joint == null ||
                !Live(j.Joint.LimbA) || !Live(j.Joint.LimbB) || !anim.LimbJoints.Contains(j.Joint)) { continue; }
            if (j.HasLimits && j.Joint.revoluteJoint != null)
            {
                ApplyJointLimits(j.Joint, j.UnflippedLowerRad, j.UnflippedUpperRad);
            }
            if (j.HasAnchors)
            {
                ApplyJointAnchors(j.Joint, j.UnflippedAnchorA, j.UnflippedAnchorB);
            }
        }

        foreach (var l in cal.Limbs)
        {
            if (Live(l.Limb) && l.Limb.body.FarseerBody != null && anim.Limbs.Contains(l.Limb))
            {
                l.Limb.body.FarseerBody.AngularDamping = l.AngularDamping;
                l.Limb.PullJointMaxForce = l.PullJointMaxForce;
            }
        }

        cal.Applied = false;
        TryRefreshLegLengths(anim);
    }

    private static void TryRefreshLegLengths(HumanoidAnimController anim)
    {
        try
        {
            if (CanRestore(anim) && anim.Limbs.All(Live) &&
                Live(anim.GetLimb(LimbType.RightFoot)) &&
                Live(anim.GetLimb(LimbType.RightLeg)) &&
                Live(anim.GetLimb(LimbType.RightThigh)))
            {
                if (CalculateLegLengthsMethod == null)
                {
                    throw new MissingMethodException(typeof(HumanoidAnimController).FullName, "CalculateLegLengths");
                }
                CalculateLegLengthsMethod.Invoke(anim, null);
            }
        }
        catch (Exception ex)
        {
            if (legLengthFailureLogged) { return; }
            legLengthFailureLogged = true;
            LegacyLogger.Warning($"Cannot refresh humanoid leg lengths: {ex.GetBaseException().Message}");
        }
    }

    /// <summary>
    /// Computes calibrated Legacy joint anchor Y offsets (in unflipped atlas px before JointScale=0.5)
    /// to eliminate Modern HumanDefaultRagdoll's +40% oversized torso span (60.3px -> 48.5px) and
    /// restore authentic Legacy head/torso/leg proportions (~160px total height vs Legacy 155px).
    /// </summary>
    private static bool TryGetLegacyJointAnchorYOverrides(LimbJoint joint, out float? anchorAYAtlas, out float? anchorBYAtlas)
    {
        anchorAYAtlas = null;
        anchorBYAtlas = null;
        LimbType a = joint.LimbA?.type ?? LimbType.None;
        LimbType b = joint.LimbB?.type ?? LimbType.None;

        // Neck (Torso <-> Head): drop Neck from +67.14 to +54.0 so Head & all headgear sit snugly on slim Torso
        if (a == LimbType.Torso && b == LimbType.Head) { anchorAYAtlas = LegacyNeckTorsoAnchorY; return true; }
        if (b == LimbType.Torso && a == LimbType.Head) { anchorBYAtlas = LegacyNeckTorsoAnchorY; return true; }

        // Waist (Torso <-> Waist WeldJoint): raise Waist from -53.38 to -43.0 (Torso span 120.5 -> 97 atlas px!)
        if (a == LimbType.Torso && b == LimbType.Waist) { anchorAYAtlas = LegacyWaistTorsoAnchorY; return true; }
        if (b == LimbType.Torso && a == LimbType.Waist) { anchorBYAtlas = LegacyWaistTorsoAnchorY; return true; }

        // Shoulders (Torso <-> LeftArm/RightArm): drop Shoulders from +43.14 to +35.0 so relaxed arms reach mid-thigh
        if (a == LimbType.Torso && b is LimbType.LeftArm or LimbType.RightArm) { anchorAYAtlas = LegacyShoulderTorsoAnchorY; return true; }
        if (b == LimbType.Torso && a is LimbType.LeftArm or LimbType.RightArm) { anchorBYAtlas = LegacyShoulderTorsoAnchorY; return true; }

        // Hips (Waist <-> LeftThigh/RightThigh): restore Legacy waist-to-hip clearance & thigh top
        if (a == LimbType.Waist && b is LimbType.LeftThigh or LimbType.RightThigh)
        {
            anchorAYAtlas = LegacyHipWaistAnchorY;
            anchorBYAtlas = LegacyHipThighAnchorY;
            return true;
        }
        if (b == LimbType.Waist && a is LimbType.LeftThigh or LimbType.RightThigh)
        {
            anchorBYAtlas = LegacyHipWaistAnchorY;
            anchorAYAtlas = LegacyHipThighAnchorY;
            return true;
        }

        // Knees (Thigh <-> Leg): slightly tighten Thigh length (38.4 -> 33.8 world px, matching Legacy leg ratio)
        if (a is LimbType.LeftThigh or LimbType.RightThigh && b is LimbType.LeftLeg or LimbType.RightLeg)
        {
            anchorAYAtlas = LegacyKneeThighAnchorY;
            return true;
        }
        if (b is LimbType.LeftThigh or LimbType.RightThigh && a is LimbType.LeftLeg or LimbType.RightLeg)
        {
            anchorBYAtlas = LegacyKneeThighAnchorY;
            return true;
        }

        return false;
    }

    private static void ApplyJointAnchors(LimbJoint joint, Vector2 unflippedA, Vector2 unflippedB)
    {
        float sign = joint.Dir >= 0f ? 1f : -1f;
        joint.LocalAnchorA = new Vector2(unflippedA.X * sign, unflippedA.Y);
        joint.LocalAnchorB = new Vector2(unflippedB.X * sign, unflippedB.Y);
    }

    private static bool TryGetLegacyJointLimitsDegrees(LimbJoint joint, out float lowerDeg, out float upperDeg)
    {
        lowerDeg = 0f;
        upperDeg = 0f;
        LimbType a = joint.LimbA?.type ?? LimbType.None;
        LimbType b = joint.LimbB?.type ?? LimbType.None;

        // Hip (Waist/Torso <-> Thigh): Legacy human.xml [-30, +120], Modern [-12, +45]
        if ((a is LimbType.Waist or LimbType.Torso && b is LimbType.LeftThigh or LimbType.RightThigh) ||
            (b is LimbType.Waist or LimbType.Torso && a is LimbType.LeftThigh or LimbType.RightThigh))
        {
            lowerDeg = -30f;
            upperDeg = 110f;
            return true;
        }

        // Knee (Thigh <-> Leg): Legacy human.xml [-120, 0], Modern [-145, -5]
        if ((a is LimbType.LeftThigh or LimbType.RightThigh && b is LimbType.LeftLeg or LimbType.RightLeg) ||
            (b is LimbType.LeftThigh or LimbType.RightThigh && a is LimbType.LeftLeg or LimbType.RightLeg))
        {
            lowerDeg = -120f;
            upperDeg = 0f;
            return true;
        }

        // Ankle (Leg <-> Foot): Legacy [20, 90] at 0-deg sprite -> [-70, 0] at Modern 90-deg sprite (+5 deg tolerance)
        if ((a is LimbType.LeftLeg or LimbType.RightLeg && b is LimbType.LeftFoot or LimbType.RightFoot) ||
            (b is LimbType.LeftLeg or LimbType.RightLeg && a is LimbType.LeftFoot or LimbType.RightFoot))
        {
            lowerDeg = -70f;
            upperDeg = 5f;
            return true;
        }

        // Elbow (Arm <-> Forearm): Legacy human.xml [5, 170]
        if ((a is LimbType.LeftArm or LimbType.RightArm && b is LimbType.LeftForearm or LimbType.RightForearm) ||
            (b is LimbType.LeftArm or LimbType.RightArm && a is LimbType.LeftForearm or LimbType.RightForearm))
        {
            lowerDeg = 5f;
            upperDeg = 170f;
            return true;
        }

        // Neck (Torso <-> Head): Legacy [-90, +45], Modern [-20, +45]
        if ((a == LimbType.Torso && b == LimbType.Head) || (b == LimbType.Torso && a == LimbType.Head))
        {
            lowerDeg = -55f;
            upperDeg = 45f;
            return true;
        }

        return false;
    }

    private static void ApplyJointLimits(LimbJoint joint, float unflippedLowerRad, float unflippedUpperRad)
    {
        if (joint.Dir >= 0f)
        {
            joint.LowerLimit = unflippedLowerRad;
            joint.UpperLimit = unflippedUpperRad;
        }
        else
        {
            joint.LowerLimit = -unflippedUpperRad;
            joint.UpperLimit = -unflippedLowerRad;
        }
    }

    // =========================================================================
    // 1. PORTED LEGACY UpdateStanding (HumanoidAnimController.cs:240-515)
    // =========================================================================
    // Use the fixture already chosen by Ragdoll. Running GetFloorY here would
    // mutate Stairs, OnGround and the floor normal used by the animation pass.
    internal static Structure? StandingStair(HumanoidAnimController a)
    {
        if (FloorFixtureRef == null || a.Stairs is not { Removed: false } stair ||
            stair.StairDirection == Direction.None || stair.Submarine != a.Character.Submarine) return null;
        var support = FloorFixtureRef(a);
        return support?.CollisionCategories == Barotrauma.Physics.CollisionStairs &&
               support.Body.UserData == stair ? stair : null;
    }

    internal static Vector2 ContactNormal(HumanoidAnimController a)=>FloorNormalRef!=null?FloorNormalRef(a):Vector2.UnitY;
    private static void SteepStance(HumanoidAnimController anim,Vector2 up)
    {
        var body=anim.Collider;
        float floor=0;
        bool support=up.Y<-.72f && PhysicsFoundation.HullRoll.Ceiling(anim,out floor);
        if(OnGroundRef!=null)OnGroundRef(anim)=support;
        // The native capsule is symmetric. Keep it upright in the local chart;
        // only its real support normal may authorize locomotion.
        var right=new Vector2(up.Y,-up.X);
        var centre=body.SimPosition;
        float pace=0;
        if(support)
        {
            up=-Vector2.UnitY;
            right=-Vector2.UnitX;
            float input=anim.TargetMovement.X;
            if(anim.Character!=Character.Controlled)input=-input;
            anim.movement=Vector2.Lerp(anim.movement,new Vector2(input,0),.24f);
            var v=body.LinearVelocity;
            float rest=body.Height*.5f+body.Radius+anim.ColliderHeightFromFloor;
            float lift=Math.Clamp((floor-rest)*6,-1.7f,1.2f);
#if CLIENT
            if(PhysicsFoundation.CrewSafety.Drive(anim,-anim.movement.X))
                v.X=body.LinearVelocity.X;
            else
#endif
                v.X+=Math.Clamp(-anim.movement.X-v.X,-.23f,.23f);
            v.Y+=Math.Clamp(lift-v.Y,-.3f,.3f);
            body.LinearVelocity=v;
            pace=Math.Min(1,Math.Abs(v.X));
            SetWalkPos(anim,anim.WalkPos-v.X*.067f);
        }
        else anim.movement=Vector2.Zero;
        float tilt=MathF.Atan2(-up.X,up.Y);
        float size=anim.Crouching?.68f:1;
        Pose(LimbType.Waist,-.07f*size,16);
        Pose(LimbType.Torso,.14f*size,46);
        Pose(LimbType.Head,.41f*size,27);
        void Pose(LimbType type,float height,float torque)
        {
            if(anim.GetLimb(type) is not {IsSevered:false,Disabled:false} limb)return;
            limb.PullJointEnabled=true;
            SetPullAnchorSafe(limb,centre+up*height);
            limb.body.SmoothRotate(tilt,torque);
        }
        if(!support)return;
        Foot(LimbType.LeftFoot,1);
        Foot(LimbType.RightFoot,-1);
        void Foot(LimbType type,float side)
        {
            if(anim.GetLimb(type) is not {IsSevered:false,Disabled:false} foot)return;
            float stride=(.12f+.24f*pace*MathF.Cos(anim.WalkPos))*side;
            float raise=.07f+Math.Max(0,side*MathF.Sin(anim.WalkPos))*pace*.15f;
#if CLIENT
            var gait=PhysicsFoundation.Exertion.Gait(anim.Character);
            if(gait.Limp){
                stride-=side*.24f*pace*MathF.Cos(anim.WalkPos)*gait.Guard(side>0);
                raise+=pace*.065f*gait.Flex(side>0);
            }
#endif
            anim.MoveLimb(foot,centre+right*stride-up*(floor-raise),9f,pullFromCenter:true);
            foot.body.SmoothRotate(tilt,18);
        }
    }

    internal static bool RunLegacyUpdateStanding(HumanoidAnimController anim)
    {
        if (!ShouldUseLegacyEngine(anim))
        {
            if (anim != null && !LegacyConfig.LegacyAnimations) { RestoreRagdoll(anim); }
            return true; // Run vanilla modern UpdateStanding
        }

        EnsureCalibrated(anim);
        if(PhysicsFoundation.HullRoll.Steep(anim,out var up))
        {
            SteepStance(anim,up);
            return false;
        }

        Character ch = anim.Character;
        Limb? leftFoot = anim.GetLimb(LimbType.LeftFoot);
        Limb? rightFoot = anim.GetLimb(LimbType.RightFoot);
        Limb? head = anim.GetLimb(LimbType.Head);
        Limb? torso = anim.GetLimb(LimbType.Torso);
        Limb? waist = anim.GetLimb(LimbType.Waist);
        Limb? leftHand = anim.GetLimb(LimbType.LeftHand);
        Limb? rightHand = anim.GetLimb(LimbType.RightHand);
        Limb? leftLeg = anim.GetLimb(LimbType.LeftLeg);
        Limb? rightLeg = anim.GetLimb(LimbType.RightLeg);
        Limb? leftThigh = anim.GetLimb(LimbType.LeftThigh);
        Limb? rightThigh = anim.GetLimb(LimbType.RightThigh);

        if (head == null || torso == null)
        {
            return false;
        }

        // Severed leg compensation (modern amputation compatibility)
        bool rightLegSevered = anim.GetLimb(LimbType.RightLeg, excludeSevered: false)?.IsSevered ?? false;
        bool leftLegSevered = anim.GetLimb(LimbType.LeftLeg, excludeSevered: false)?.IsSevered ?? false;
        bool eitherLegSevered = rightLegSevered || leftLegSevered;
        bool rightFootSevered = anim.GetLimb(LimbType.RightFoot, excludeSevered: false)?.IsSevered ?? false;
        bool leftFootSevered = anim.GetLimb(LimbType.LeftFoot, excludeSevered: false)?.IsSevered ?? false;
        bool eitherFootSevered = rightFootSevered || leftFootSevered;
        float lowerLegLen = LowerLegLengthRef != null ? LowerLegLengthRef(anim) : 0.41f;
        float severedLegOffset = eitherLegSevered ? lowerLegLen : (eitherFootSevered ? lowerLegLen * 0.2f : 0f);

        Vector2 floorNormal = FloorNormalRef != null ? FloorNormalRef(anim) : Vector2.UnitY;
        bool slowlyWalkableSlope = MathF.Abs(floorNormal.X) > SlowlyWalkableSlopeNormalX;
        bool walkingUphill = slowlyWalkableSlope && Math.Sign(floorNormal.X) == -Math.Sign(anim.TargetMovement.X);
        bool steepestSlope = MathF.Abs(floorNormal.X) > SteepestWalkableSlopeNormalX;

        if (anim.Stairs != null || walkingUphill)
        {
            anim.TargetMovement = new Vector2(
                MathHelper.Clamp(anim.TargetMovement.X, -MaxSpeedOnStairs, MaxSpeedOnStairs),
                anim.TargetMovement.Y);
        }

        Vector2 colliderPos = anim.GetColliderBottom() - Vector2.UnitY * severedLegOffset;
        Hull? currentHull = CurrentHullRef != null ? CurrentHullRef(anim) : anim.CurrentHull;

        // Legacy water-wading slowdown (HumanoidAnimController.cs:274-286)
        if (MathF.Abs(anim.TargetMovement.X) > 1.0f)
        {
            float slowdownAmount = 0.0f;
            if (currentHull != null)
            {
                float surfY = ConvertUnits.ToSimUnits(currentHull.Surface);
                if (SurfaceYRef != null) { SurfaceYRef(anim) = surfY; }
                float bottomY = MathF.Max(colliderPos.Y, ConvertUnits.ToSimUnits(currentHull.Rect.Y - currentHull.Rect.Height));
                slowdownAmount = MathHelper.Clamp((surfY - bottomY) / LegacyTorsoPosition, 0.0f, 1.0f) * 1.5f;
            }

            float maxSpeed = MathF.Max(anim.TargetMovement.Length() - slowdownAmount, 1.0f);
            anim.TargetMovement = Vector2.Normalize(anim.TargetMovement) * maxSpeed;
        }

        float walkPos = anim.WalkPos;
        float walkPosX = MathF.Cos(walkPos);
        float walkPosY = MathF.Sin(walkPos);

        // Legacy's input was normalized before the walk-speed multiplier. Modern input
        // is already a velocity. Sample last tick's velocity before movement smoothing.
        float previousCycleSpeed = anim.movement.X * LegacyWalkAnimSpeedRad;
        float legacyInput = anim.TargetMovement.X / LegacyWalkSpeed;
        float runningModifier = MathF.Max(1f, MathF.Min(MathF.Abs(legacyInput), 3f) / 1.5f);
        Vector2 stepSize = new Vector2(LegacyStepSizeX * walkPosX * runningModifier,
            LegacyStepSizeY * walkPosY * runningModifier * runningModifier);
        if (anim.Crouching)
        {
            stepSize *= 0.5f;
        }

        float footMid = colliderPos.X;
        float lerpAmt = MovementLerpRef != null ? MovementLerpRef(anim) : 0.4f;
        Vector2? overrideMove = OverrideTargetMovementRef != null ? OverrideTargetMovementRef(anim) : null;

        anim.movement = overrideMove ?? MathUtils.SmoothStep(anim.movement, anim.TargetMovement, lerpAmt);
        if (MathF.Abs(anim.movement.X) < 0.005f)
        {
            anim.movement.X = 0.0f;
        }
        anim.movement.Y = 0.0f;

        // Wrapped anti-twist leg recovery (v0.9.11):
        // Uses wrapped GetShortestAngle and NEVER mutates anim.TargetDir (unwrapped thigh-torso diffs > 5 rad after
        // a flip/recoil previously spammed TargetDir inversion every frame and broke turning when aiming weapons!).
        for (int i = 0; i < 2; i++)
        {
            Limb? thigh = i == 0 ? leftThigh : rightThigh;
            Limb? shin = i == 0 ? leftLeg : rightLeg;
            if (thigh == null || thigh.IsSevered) { continue; }

            float shortestAngle = MathUtils.GetShortestAngle(torso.Rotation, thigh.Rotation);
            if (MathF.Abs(shortestAngle) < 2.2f) { continue; }

            thigh.body.ApplyTorque(-shortestAngle * 8.0f);
            if (shin != null && !shin.IsSevered)
            {
                shin.body.ApplyTorque(shortestAngle * 6.0f);
            }
        }

        // Collider horizontal velocity (preserves exact Modern/MP speed & remote-player guard)
        bool moveCollider = GameMain.NetworkMember == null || !GameMain.NetworkMember.IsClient || !ch.IsRemotelyControlled;
        if (anim.OnGround && moveCollider)
        {
            float rotationFactor = MathF.Abs(MathF.Cos(anim.Collider.Rotation));
#if CLIENT
            if (!PhysicsFoundation.CrewSafety.Drive(anim,anim.movement.X*rotationFactor))
#endif
            anim.Collider.LinearVelocity = new Vector2(
                anim.movement.X * rotationFactor,
                anim.Collider.LinearVelocity.Y > 0.0f ? anim.Collider.LinearVelocity.Y * 0.5f : anim.Collider.LinearVelocity.Y);
        }

        // Steep-slope pushback (modern terrain collision safety)
        if (anim.Stairs == null && steepestSlope && Math.Sign(anim.TargetMovement.X) != Math.Sign(floorNormal.X))
        {
            anim.TargetMovement = new Vector2(Math.Sign(floorNormal.X) * SteepSlopePushMagnitude, anim.TargetMovement.Y);
            anim.movement = new Vector2(anim.TargetMovement.X, 0f);
        }

        // Legacy pull-joint upright suspension — ZERO sinusoidal vertical head/torso bounce!
        // (HumanoidAnimController.cs:343-378)
        float getUpSpeed = MathHelper.Clamp(0.3f * MathF.Max(head.SimPosition.Y - colliderPos.Y, 0.5f), 0.15f, 0.95f);

        // The modern short collider needs the paired crouching targets.
        float torsoPos = anim.Crouching ? LegacyCrouchTorsoPosition : LegacyTorsoPosition;
        float headPos = anim.Crouching ? LegacyCrouchHeadPosition : LegacyHeadPosition;

        bool isMovingHorizontally = !MathUtils.NearlyEqual(anim.TargetMovement.X, 0.0f) ||
                                    (overrideMove.HasValue && MathF.Abs(anim.movement.X) > 0.05f);

        float dir = anim.Dir;
        bool isAiming = IsAimingNow(anim, ch);

        // Stay in the existing grounded IK pass. Never sample the floor a second time.
        PhysicsFoundation.InjuryProfile gait=default;
#if CLIENT
        if(isMovingHorizontally && !overrideMove.HasValue && anim.OnGround && !anim.InWater &&
           !anim.IsClimbing && anim.Stairs==null && !walkingUphill)
            gait=PhysicsFoundation.Exertion.Gait(ch);
#endif
        float shift=0, guard=0;
        if(gait.Limp)
        {
            guard=(anim.Crouching?.4f:1)*PhysicsFoundation.EnergyBudget.Ramp(.035f,.46f,Math.Abs(anim.movement.X));
            shift=guard*(gait.Support(walkPosY)+gait.General*(.6f+.28f*walkPosX));
            torsoPos-=.108f*shift;
            headPos-=.136f*shift;
            footMid+=.044f*shift*dir;
        }

        if (!torso.Disabled)
        {
            torso.PullJointEnabled = true;
            torso.PullJointMaxForce = 700.0f * torso.Mass;
        }
        if (!head.Disabled)
        {
            head.PullJointEnabled = true;
            head.PullJointMaxForce = 700.0f * head.Mass;
        }
        if (waist != null && !waist.Disabled)
        {
            waist.PullJointEnabled = true;
            waist.PullJointMaxForce = 500.0f * waist.Mass;
        }

        // CRITICAL v0.9.10.1 STAIR FIX:
        // NEVER call Modern Ragdoll.GetFloorY() inside UpdateStanding! Unlike Legacy's read-only GetFloorY,
        // Modern GetFloorY resets onGround=false, Stairs=null, floorFixture=null and mutates floorNormal,
        // which caused walking DOWN stairs to trigger the airborne fall branch and slide down without stepping!
        // Use the already-computed anim.OnGround, anim.Stairs, anim.FloorY, and floorNormal cleanly.
        bool onSlope = MathF.Abs(anim.movement.X) > 0.01f &&
                       MathF.Abs(floorNormal.X) > 0.1f &&
                       Math.Sign(floorNormal.X) != Math.Sign(anim.movement.X);
        float floorPos = anim.FloorY;

        if (anim.Stairs != null || onSlope)
        {
            if (!torso.Disabled)
            {
                SetPullAnchorSafe(torso, new Vector2(
                    MathHelper.SmoothStep(torso.SimPosition.X, footMid + anim.movement.X * 0.25f, getUpSpeed * 0.8f),
                    MathHelper.SmoothStep(torso.SimPosition.Y, colliderPos.Y + torsoPos - MathF.Abs(walkPosX * 0.05f), MathF.Min(getUpSpeed * 2.0f, 1.0f))));
            }
            if (!head.Disabled)
            {
                SetPullAnchorSafe(head, new Vector2(
                    MathHelper.SmoothStep(head.SimPosition.X, footMid + anim.movement.X * (anim.Crouching ? 0.6f : 0.25f), getUpSpeed * 0.8f),
                    MathHelper.SmoothStep(head.SimPosition.Y, colliderPos.Y + headPos - MathF.Abs(walkPosX * 0.05f), MathF.Min(getUpSpeed * 2.0f, 1.0f))));
            }
            if (waist != null && !waist.Disabled)
            {
                SetPullAnchorSafe(waist, waist.SimPosition);
            }
        }
        else
        {
            if (!anim.OnGround)
            {
                anim.movement = Vector2.Zero;
            }

            if (!torso.Disabled)
            {
                SetPullAnchorSafe(torso, MathUtils.SmoothStep(
                    torso.SimPosition,
                    new Vector2(footMid + anim.movement.X * 0.2f, colliderPos.Y + torsoPos),
                    getUpSpeed));
            }
            if (!head.Disabled)
            {
                float headForward = anim.movement.X * (anim.Crouching && Math.Sign(anim.movement.X) == Math.Sign(dir) ? 0.6f : 0.2f);
                SetPullAnchorSafe(head, MathUtils.SmoothStep(
                    head.SimPosition,
                    new Vector2(footMid + headForward, colliderPos.Y + headPos),
                    MathF.Min(getUpSpeed * 1.2f, 1.0f)));
            }
            if (waist != null && !waist.Disabled)
            {
                SetPullAnchorSafe(waist, waist.SimPosition + anim.movement * 0.06f);
            }
        }

        // Stabilize the modern torso while the support foot changes at walking speed.
        // Scale the stabilizer down as the pull targets take over the running pose.
        if (!torso.Disabled)
        {
            bool backward = isMovingHorizontally && Math.Sign(anim.movement.X) != Math.Sign(dir);
            float pitch = !isMovingHorizontally ? 0f : (backward ? 0.04f : -0.07f * runningModifier) * dir;
            float torque = backward ? 48f : 45f / (runningModifier * runningModifier);
            if (anim.Crouching)
            {
                pitch = isMovingHorizontally ? (backward ? 0.05f : -0.22f) * dir : 0f;
                torque = 28f;
            }
            pitch-=.15f*shift*dir;
            torso.body.SmoothRotate(pitch, anim.Crouching || isMovingHorizontally ? torque : 65f);
        }
        if (!head.Disabled)
        {
            if (isAiming && RotateHeadDelegate != null)
            {
                RotateHeadDelegate(anim, head);
            }
            else
            {
                head.body.SmoothRotate(0.0f, 30.0f);
            }
        }

        // Legacy airborne fall (HumanoidAnimController.cs:380-390): only when truly airborne (NEVER while on Stairs!)
        if (!anim.OnGround && anim.Stairs == null)
        {
            Vector2 move = torso.PullJointWorldAnchorB - torso.SimPosition;
            if (MathUtils.IsValid(move) && move.LengthSquared() < 16.0f)
            {
                foreach (Limb? limb in anim.Limbs)
                {
                    if (limb != null && !limb.Removed && !limb.IsSevered && !limb.Disabled)
                    {
                        anim.MoveLimb(limb, limb.SimPosition + move, 15.0f, pullFromCenter: true);
                    }
                }
            }
            return false;
        }

        Vector2 waistPos = waist?.SimPosition ?? torso.SimPosition;

        // === MOVING HORIZONTALLY (Legacy HumanoidAnimController.cs:393-465) ===
        if (isMovingHorizontally)
        {
            float nextWalkPos = walkPos - previousCycleSpeed / runningModifier * 0.8f;
            // Shorten the loaded interval on the injured side without changing locomotion speed.
            if(guard>0)nextWalkPos-=previousCycleSpeed/runningModifier*.21f*guard*(gait.Right-gait.Left)*walkPosY;
            SetWalkPos(anim, nextWalkPos);

#if CLIENT
            float newSin = MathF.Sin(nextWalkPos);
#endif

            // Pure Legacy pull + foot rotation (NO Modern FootIK!)
            for (int i = -1; i < 2; i += 2)
            {
                Limb? foot = i == -1 ? leftFoot : rightFoot;
                Limb? leg = i == -1 ? leftLeg : rightLeg;
                if (foot == null || foot.IsSevered) { continue; }

#if CLIENT
                // Footstep sound at ground strike
                if ((i == 1 && Math.Sign(newSin) > 0 && Math.Sign(walkPosY) < 0) ||
                    (i == -1 && Math.Sign(newSin) < 0 && Math.Sign(walkPosY) > 0))
                {
                    anim.PlayImpactSound(foot);
                }
#endif

                if (foot.Disabled) { continue; }

                Vector2 footPos = stepSize * -i;
                // Original UpdateStanding modifies the shared step after the first
                // foot target is sampled. This preserves the asymmetric support phase.
                if (stepSize.Y < 0.0f) { stepSize.Y = -0.15f; }

                if (onSlope && anim.Stairs == null)
                {
                    footPos.Y *= 2.0f;
                }
                footPos.Y = MathF.Min(waistPos.Y - colliderPos.Y - 0.4f, footPos.Y);

                if(guard>0)
                {
                    bool left=i<0;
                    float flex=guard*gait.Flex(left);
                    footPos.X*=1-guard*gait.Guard(left);
                    // Ease off the painful foot and bend that knee, preserving ground contact on the other side.
                    footPos.Y+=flex*(.088f-.38f*footPos.Y);
                }
                Vector2 worldFootTarget = footPos + colliderPos;
                foot.DebugRefPos = colliderPos;
                foot.DebugTargetPos = worldFootTarget;

                // Exact Legacy pull force & pullFromCenter: true (slightly crisper grip on stairs)
                const float footPull = 15.0f;
                anim.MoveLimb(foot, worldFootTarget, footPull, pullFromCenter: true);

                // Converted Legacy foot angle for Modern 90-deg Foot SpriteOrientation
                float legRot = leg != null && !leg.IsSevered ? leg.body.Rotation : 0.0f;
                foot.body.SmoothRotate(legRot + 0.14f * dir, 18.0f * runningModifier);
            }

            float torqueMoveMag = MathF.Abs(anim.movement.X);

            // Calibrated Legacy running thigh swing torque (natural [-38..+68] deg stride without wild high kicks!)
            if (runningModifier > 1f)
            {
                if (walkPosY > 0.0f)
                {
                    if (leftThigh != null && !leftThigh.IsSevered && !leftThigh.Disabled)
                    {
                        float massScale = MathHelper.Clamp(leftThigh.Mass / LegacyThighMass, 0.5f, 1.35f);
                        leftThigh.body.ApplyTorque(-walkPosY * dir * torqueMoveMag * (1-guard*gait.Guard(true)) * LegacyThighTorque * massScale);
                    }
                }
                else
                {
                    if (rightThigh != null && !rightThigh.IsSevered && !rightThigh.Disabled)
                    {
                        float massScale = MathHelper.Clamp(rightThigh.Mass / LegacyThighMass, 0.5f, 1.35f);
                        rightThigh.body.ApplyTorque(walkPosY * dir * torqueMoveMag * (1-guard*gait.Guard(false)) * LegacyThighTorque * massScale);
                    }
                }
            }

            // Calibrated Legacy leading shin kick torque
            if (Math.Sign(walkPosX) != Math.Sign(anim.movement.X))
            {
                if (leftLeg != null && !leftLeg.IsSevered && !leftLeg.Disabled)
                {
                    float massScale = MathHelper.Clamp(leftLeg.Mass / LegacyLegMass, 0.5f, 1.35f);
                    leftLeg.body.ApplyTorque(-walkPosY * dir * torqueMoveMag * (1-guard*gait.Guard(true)) * LegacyLegTorque * massScale / runningModifier);
                }
            }
            else
            {
                if (rightLeg != null && !rightLeg.IsSevered && !rightLeg.Disabled)
                {
                    float massScale = MathHelper.Clamp(rightLeg.Mass / LegacyLegMass, 0.5f, 1.35f);
                    rightLeg.body.ApplyTorque(walkPosY * dir * torqueMoveMag * (1-guard*gait.Guard(false)) * LegacyLegTorque * massScale / runningModifier);
                }
            }

            Vector2 handOffset = new Vector2(-walkPosX * 0.4f, 0f);
            float lowerY = -1f + (runningModifier - 1f) * 0.8f;
            handOffset.Y = lowerY + MathF.Abs(MathF.Sin(nextWalkPos - MathF.PI * 1.5f) * 0.15f * runningModifier);
            Vector2 posAddition = new Vector2(-anim.movement.X * 0.015f * runningModifier, 0f);
            float handForce = 0.7f * runningModifier;

            if (rightHand != null && !rightHand.Disabled && !rightHand.IsSevered)
            {
                Vector2 target = torso.SimPosition + posAddition + new Vector2(
                    -handOffset.X,
                    (Math.Sign(walkPosX) == Math.Sign(dir)) ? handOffset.Y : lowerY);
                RunLegacyHandIK(anim, rightHand, target, handForce);
            }

            if (leftHand != null && !leftHand.Disabled && !leftHand.IsSevered)
            {
                Vector2 target = torso.SimPosition + posAddition + new Vector2(
                    handOffset.X,
                    (Math.Sign(walkPosX) == Math.Sign(-dir)) ? handOffset.Y : lowerY);
                RunLegacyHandIK(anim, leftHand, target, handForce);
            }

            return false;
        }

        // === STATIONARY STANDING / CROUCHING IDLE (Legacy HumanoidAnimController.cs:467-514) ===
        Vector2 com = anim.GetCenterOfMass();
        for (int i = -1; i < 2; i += 2)
        {
            Vector2 footPos;
            if (anim.Crouching)
            {
                int sign = Math.Sign(stepSize.X * i);
                if (sign == 0) { sign = i; }
                footPos = new Vector2(waistPos.X + sign * dir * 0.3f, colliderPos.Y - 0.1f);
            }
            else
            {
                // Clean stopping convergence: bring both feet neatly together beneath the hips regardless of stop walkPos phase!
                footPos = new Vector2(com.X + dir * 0.03f * i, colliderPos.Y - 0.1f);
            }

            if (anim.Stairs == null && !slowlyWalkableSlope)
            {
                footPos.Y = MathF.Max(MathF.Min(floorPos, footPos.Y + 0.5f), footPos.Y);
            }

            Limb? foot = i == -1 ? rightFoot : leftFoot;
            if (foot != null && !foot.Disabled && !foot.IsSevered)
            {
                foot.DebugRefPos = colliderPos;
                foot.DebugTargetPos = footPos;
                float pullStrength = MathHelper.Clamp(MathF.Abs(foot.SimPosition.X - footPos.X) * 140.0f, 8.0f, 42.0f);
                anim.MoveLimb(foot, footPos, pullStrength, pullFromCenter: true);
            }
        }

        // Feet flat on floor (Legacy Dir * Pi/2 converted for Modern 90-deg Foot SpriteOrientation -> 0.0f!)
        if (leftFoot != null && !leftFoot.Disabled && !leftFoot.IsSevered)
        {
            leftFoot.body.SmoothRotate(0.0f, 50.0f);
        }
        if (rightFoot != null && !rightFoot.Disabled && !rightFoot.IsSevered)
        {
            rightFoot.body.SmoothRotate(0.0f, 50.0f);
        }

        // Relaxed straight arms at sides (Legacy HumanoidAnimController.cs:499-513, bridged to 3-bone arm)
        if (rightHand != null && !rightHand.Disabled && !rightHand.IsSevered)
        {
            Limb? rightArm = anim.GetLimb(LimbType.RightArm);
            Limb? rightForearm = anim.GetLimb(LimbType.RightForearm);
            if (rightArm != null && !rightArm.IsSevered) { rightArm.body.SmoothRotate(0.0f, 20.0f); }
            if (rightForearm != null && !rightForearm.IsSevered) { rightForearm.body.SmoothRotate(0.0f, 10.0f); }
            rightHand.body.SmoothRotate(0.0f, 5.0f);
        }

        if (leftHand != null && !leftHand.Disabled && !leftHand.IsSevered)
        {
            Limb? leftArm = anim.GetLimb(LimbType.LeftArm);
            Limb? leftForearm = anim.GetLimb(LimbType.LeftForearm);
            if (leftArm != null && !leftArm.IsSevered) { leftArm.body.SmoothRotate(0.0f, 20.0f); }
            if (leftForearm != null && !leftForearm.IsSevered) { leftForearm.body.SmoothRotate(0.0f, 10.0f); }
            leftHand.body.SmoothRotate(0.0f, 5.0f);
        }

        return false;
    }

    // =========================================================================
    // 2. PORTED LEGACY UpdateSwimming (HumanoidAnimController.cs:591-771)
    // =========================================================================
    internal static bool RunLegacyUpdateSwimming(HumanoidAnimController anim)
    {
        if (!ShouldUseLegacyEngine(anim))
        {
            if (anim != null && !LegacyConfig.LegacyAnimations) { RestoreRagdoll(anim); }
            return true; // Run vanilla modern UpdateSwimming
        }

        EnsureCalibrated(anim);

        Character ch = anim.Character;
        anim.IgnorePlatforms = true;

        Limb? head = anim.GetLimb(LimbType.Head);
        Limb? torso = anim.GetLimb(LimbType.Torso);
        if (head == null || torso == null)
        {
            return false;
        }

        float surfaceLimiter = 1.0f;
        Hull? currentHull = CurrentHullRef != null ? CurrentHullRef(anim) : anim.CurrentHull;
        if (currentHull != null && ch.CurrentHull != null)
        {
            float surfY = anim.GetSurfaceY();
            float colliderHeadDisplayY = ConvertUnits.ToDisplayUnits(anim.Collider.SimPosition.Y + 0.4f);
            surfaceLimiter = MathF.Max(1.0f, colliderHeadDisplayY - surfY);
        }

        Limb? leftHand = anim.GetLimb(LimbType.LeftHand);
        Limb? rightHand = anim.GetLimb(LimbType.RightHand);
        Limb? leftFoot = anim.GetLimb(LimbType.LeftFoot);
        Limb? rightFoot = anim.GetLimb(LimbType.RightFoot);
        Limb? leftThigh = anim.GetLimb(LimbType.LeftThigh);
        Limb? rightThigh = anim.GetLimb(LimbType.RightThigh);
        Limb? leftLeg = anim.GetLimb(LimbType.LeftLeg);
        Limb? rightLeg = anim.GetLimb(LimbType.RightLeg);

        float rotationDeg = MathHelper.ToDegrees(MathHelper.WrapAngle(anim.Collider.Rotation));
        if (rotationDeg < 0.0f) { rotationDeg += 360.0f; }

        bool isAiming = IsAimingNow(anim, ch);
        bool controllerControlsPose =
            ch.SelectedItem?.GetComponent<Controller>()?.ControlCharacterPose == true ||
            ch.SelectedSecondaryItem?.GetComponent<Controller>()?.ControlCharacterPose == true;

        var swimInput=anim.TargetMovement;
        if(ch==Character.Controlled && PhysicsFoundation.HullRoll.TryFrame(anim.CurrentHull?.Submarine,out var frame))
        {
            // WASD is expressed in camera/world axes. Never rotate AI paths or write back the transformed input.
            swimInput=frame.InteriorVector(swimInput);
        }
        float targetSpeed = swimInput.Length();
        if (isAiming && !ch.IsRemotelyControlled && ch.FollowCursor && !controllerControlsPose)
        {
            // v0.9.11: Character.Control skips cursor TargetDir flipping while InWater; allow clean cursor-based
            // turning underwater when aiming handheld weapons (0.35m deadzone prevents jitter across vertical centerline).
            Vector2 aimMouseSim = ConvertUnits.ToSimUnits(ch.CursorPosition);
            float cursorDx = aimMouseSim.X - torso.SimPosition.X;
            if (cursorDx < -0.35f)
            {
                anim.TargetDir = Direction.Left;
            }
            else if (cursorDx > 0.35f)
            {
                anim.TargetDir = Direction.Right;
            }
        }
        else if (targetSpeed > 0.1f && !ch.IsRemotelyControlled && !isAiming && !anim.IsUsingItem && !controllerControlsPose)
        {
            if (rotationDeg > 20f && rotationDeg < 170f)
            {
                anim.TargetDir = Direction.Left;
            }
            else if (rotationDeg > 190f && rotationDeg < 340f)
            {
                anim.TargetDir = Direction.Right;
            }
        }

        float dir = anim.Dir;
        if (isAiming)
        {
            Vector2 mouseSim = ConvertUnits.ToSimUnits(ch.CursorPosition);
            Vector2 diff = (mouseSim - torso.SimPosition) * dir;
            if (diff.LengthSquared() > 0.16f)
            {
                float newRot = targetSpeed > 0.1f
                    ? MathHelper.WrapAngle(MathUtils.VectorToAngle(diff) - MathHelper.PiOver4 * dir)
                    : MathUtils.VectorToAngle(diff);
                anim.Collider.SmoothRotate(newRot, 5.0f * MathF.Max(ch.SpeedMultiplier, 0.5f));
            }
        }
        else if (targetSpeed > 0.1f)
        {
            float newRot = MathUtils.VectorToAngle(swimInput) - MathHelper.PiOver2;
            anim.Collider.SmoothRotate(newRot, 5.0f * MathF.Max(ch.SpeedMultiplier, 0.5f));
        }

        Vector2 forward = new Vector2(MathF.Sin(-anim.Collider.Rotation), MathF.Cos(-anim.Collider.Rotation));
        torso.body.SmoothRotate(anim.Collider.Rotation, 15.0f);
        torso.body.MoveToPos(anim.Collider.SimPosition + forward * 0.4f, 5.0f);

        if (!head.Disabled)
        {
            if (isAiming && RotateHeadDelegate != null)
            {
                RotateHeadDelegate(anim, head);
            }
            else
            {
                // Match Legacy forward swimming gaze (eyes looking ahead along swim direction, not down at ocean floor)
                head.body.SmoothRotate(anim.Collider.Rotation + 0.72f * dir, 12.0f);
            }
        }

        bool moveCollider = GameMain.NetworkMember == null || !GameMain.NetworkMember.IsClient || !ch.IsRemotelyControlled;
        float lerpAmt = MovementLerpRef != null ? MovementLerpRef(anim) : 0.4f;

        if (swimInput == Vector2.Zero)
        {
            anim.movement = MathUtils.SmoothStep(anim.movement, Vector2.Zero, 0.3f);
            if (moveCollider)
            {
                anim.Collider.LinearVelocity = Vector2.Lerp(anim.Collider.LinearVelocity, anim.movement, lerpAmt);
            }
            return false;
        }

        anim.movement = MathUtils.SmoothStep(anim.movement, swimInput, 0.3f);
        float walkPos = anim.WalkPos;

        // Legacy surface head-above-water behavior (HumanoidAnimController.cs:661-682)
        if (surfaceLimiter > 1.0f && swimInput.Y > 0.0f)
        {
            if (MathF.Abs(swimInput.X) < 0.01f)
            {
                head.body.SmoothRotate(0.0f, 5.0f);
                walkPos += 0.05f;
            }
            else
            {
                float horizSq = MathF.Max(0.0f, targetSpeed * targetSpeed - swimInput.Y * swimInput.Y);
                swimInput = new Vector2(
                    MathF.Sqrt(horizSq) * Math.Sign(swimInput.X),
                    MathF.Max(swimInput.Y, swimInput.Y * 0.2f));
                head.body.ApplyTorque(dir);
            }

            anim.movement.Y *= MathF.Max(0.0f, 1.0f - (surfaceLimiter - 1.0f) / 50.0f);
        }

        // Preserve exact Modern/MP swim speed on Collider
        if (moveCollider)
        {
            Vector2 targetVel = anim.movement;
            if (surfaceLimiter > 50.0f)
            {
                targetVel.Y = MathF.Min(anim.Collider.LinearVelocity.Y, anim.movement.Y);
            }
            anim.Collider.LinearVelocity = Vector2.Lerp(anim.Collider.LinearVelocity, targetVel, lerpAmt);
        }

        // Legacy swim cycle: Legacy used movement.Length()*0.2 before *swimSpeed(2.0) -> movement.Length()*0.10 in Modern
        walkPos += (anim.movement.Length() / LegacySwimSpeed) * 0.2f;
        SetWalkPos(anim, walkPos);

        // Exact Legacy loose flutter/scissor kick — NO Modern FootIK! (HumanoidAnimController.cs:690-717)
        Vector2 footPos = anim.Collider.SimPosition - forward * 0.4f;

        for (int i = -1; i < 2; i += 2)
        {
            Limb? thigh = i == -1 ? leftThigh : rightThigh;
            Limb? leg = i == -1 ? leftLeg : rightLeg;
            Limb? foot = i == -1 ? leftFoot : rightFoot;
            if (thigh == null || thigh.IsSevered) { continue; }

            float thighDiff = MathF.Abs(MathUtils.GetShortestAngle(torso.Rotation, thigh.Rotation));
            if (thighDiff > MathHelper.PiOver2)
            {
                float thighTorque = thighDiff * thigh.Mass * Math.Sign(torso.Rotation - thigh.Rotation) * 10.0f;
                thigh.body.ApplyTorque(thighTorque);
                if (leg != null && !leg.IsSevered) { leg.body.ApplyTorque(thighTorque); }
            }
            else
            {
                thigh.body.SmoothRotate(torso.Rotation + MathF.Sin(walkPos) * i * 0.3f, 2.0f);
            }

            // Streamlined flipper foot angle (Modern 90-deg Foot: -0.85 rad points toes smoothly behind shin)
            if (foot != null && !foot.Disabled && !foot.IsSevered && leg != null && !leg.IsSevered)
            {
                foot.body.SmoothRotate(leg.body.Rotation - 0.85f * dir, 3.0f);
            }
        }

        Vector2 transformedFootPos = Vector2.Transform(
            new Vector2(MathF.Sin(walkPos) * 0.5f, 0.0f),
            Matrix.CreateRotationZ(anim.Collider.Rotation));

        if (rightFoot != null && !rightFoot.Disabled && !rightFoot.IsSevered)
        {
            anim.MoveLimb(rightFoot, footPos - transformedFootPos, 1.0f);
        }
        if (leftFoot != null && !leftFoot.Disabled && !leftFoot.IsSevered)
        {
            anim.MoveLimb(leftFoot, footPos + transformedFootPos, 1.0f);
        }

        // Exact Legacy swimming arm strokes (HumanoidAnimController.cs:719-770)
        Vector2 handBase = (torso.SimPosition + head.SimPosition) * 0.5f;

        // Treading water at surface
        if (!anim.HeadInWater && MathF.Abs(swimInput.X) < 0.01f && swimInput.Y > 0.0f)
        {
            handBase.X += dir * 0.6f;
            const float wobbleAmount = 0.1f;

            if (rightHand != null && !rightHand.Disabled && !rightHand.IsSevered)
            {
                anim.MoveLimb(rightHand, new Vector2(
                    handBase.X + MathF.Sin(walkPos / 1.5f) * wobbleAmount,
                    handBase.Y + MathF.Sin(walkPos / 3.5f) * wobbleAmount - 0.25f), 1.5f);
            }
            if (leftHand != null && !leftHand.Disabled && !leftHand.IsSevered)
            {
                anim.MoveLimb(leftHand, new Vector2(
                    handBase.X + MathF.Sin(walkPos / 2.0f) * wobbleAmount,
                    handBase.Y + MathF.Sin(walkPos / 3.0f) * wobbleAmount - 0.25f), 1.5f);
            }
            return false;
        }

        handBase += head.LinearVelocity.ClampLength(1.5f) * 0.1f;

        float handCyclePos = walkPos * 0.5f * -dir;
        float handPosX = MathF.Cos(handCyclePos) * 0.4f;
        float handPosY = MathHelper.Clamp(MathF.Sin(handCyclePos) * 1.0f, -0.8f, 0.8f);
        Matrix rotationMatrix = Matrix.CreateRotationZ(torso.Rotation);

        if (rightHand != null && !rightHand.Disabled && !rightHand.IsSevered)
        {
            Vector2 rightHandOffset = new Vector2(-handPosX, -handPosY);
            rightHandOffset.X = dir > 0.0f ? MathF.Max(0.3f, rightHandOffset.X) : MathF.Min(-0.3f, rightHandOffset.X);
            rightHandOffset = Vector2.Transform(rightHandOffset, rotationMatrix);

            float rightStrength = 0.5f * MathF.Min(ch.SpeedMultiplier * (1.0f - ch.GetRightHandPenalty()), 1.0f);
            if (ch.Inventory?.GetItemInLimbSlot(InvSlotType.RightHand) != null)
            {
                rightStrength = MathF.Min(rightStrength, 0.12f);
            }
            RunLegacyHandIK(anim, rightHand, handBase + rightHandOffset, rightStrength);
        }

        if (leftHand != null && !leftHand.Disabled && !leftHand.IsSevered)
        {
            Vector2 leftHandOffset = new Vector2(handPosX, handPosY);
            leftHandOffset.X = dir > 0.0f ? MathF.Max(0.3f, leftHandOffset.X) : MathF.Min(-0.3f, leftHandOffset.X);
            leftHandOffset = Vector2.Transform(leftHandOffset, rotationMatrix);

            float leftStrength = 0.5f * MathF.Min(ch.SpeedMultiplier * (1.0f - ch.GetLeftHandPenalty()), 1.0f);
            if (ch.Inventory?.GetItemInLimbSlot(InvSlotType.LeftHand) != null)
            {
                leftStrength = MathF.Min(leftStrength, 0.12f);
            }
            RunLegacyHandIK(anim, leftHand, handBase + leftHandOffset, leftStrength);
        }

        return false;
    }

    // =========================================================================
    // 3. PORTED LEGACY UpdateClimbing (HumanoidAnimController.cs:773-905)
    // =========================================================================
    internal static bool RunLegacyUpdateClimbing(AnimController baseAnim)
    {
        if (baseAnim is not HumanoidAnimController anim || !ShouldUseLegacyEngine(anim))
        {
            return true; // Run vanilla modern UpdateClimbing
        }

        EnsureCalibrated(anim);

        Character ch = anim.Character;
        Ladder? ladder = ch.SelectedSecondaryItem?.GetComponent<Ladder>();
        if (ch.IsIncapacitated)
        {
            anim.Anim = AnimController.Animation.None;
            return false;
        }
        if (ladder == null)
        {
            anim.StopClimbing();
            return false;
        }

        if (OnGroundRef != null) { OnGroundRef(anim) = false; }
        anim.IgnorePlatforms = true;

        bool fastClimb = !ch.Params.ForceSlowClimbing && anim.IsMovingFast;
        GroundedMovementParams climbParams = fastClimb ? anim.RunParams : anim.WalkParams;
        bool slide = (climbParams.SlideSpeed > climbParams.ClimbSpeed && anim.TargetMovement.Y < -0.1f && fastClimb)
                     || anim.TargetMovement.Y < -1.1f * climbParams.ClimbSpeed;
        float maxClimbSpeed = fastClimb ? anim.RunParams.ClimbSpeed : Math.Min(1f, anim.WalkParams.ClimbSpeed);

        Vector2 tempTarget = anim.TargetMovement;
        tempTarget.Y = Math.Clamp(tempTarget.Y, slide ? -climbParams.SlideSpeed : -maxClimbSpeed, maxClimbSpeed);
        anim.movement = MathUtils.SmoothStep(anim.movement, tempTarget, 0.3f);

        Limb? leftFoot = anim.GetLimb(LimbType.LeftFoot);
        Limb? rightFoot = anim.GetLimb(LimbType.RightFoot);
        Limb? head = anim.GetLimb(LimbType.Head);
        Limb? torso = anim.GetLimb(LimbType.Torso);
        Limb? waist = anim.GetLimb(LimbType.Waist);
        Limb? leftHand = anim.GetLimb(LimbType.LeftHand) ?? anim.GetLimb(LimbType.LeftArm);
        Limb? rightHand = anim.GetLimb(LimbType.RightHand) ?? anim.GetLimb(LimbType.RightArm);

        Vector2 ladderSimPos = ConvertUnits.ToSimUnits(
            ladder.Item.Rect.X + ladder.Item.Rect.Width / 2.0f,
            ladder.Item.Rect.Y);
        Vector2 ladderSize = ConvertUnits.ToSimUnits(ladder.Item.Rect.Size.ToVector2());

        // Preserve modern multi-ladder vertical chaining
        Ladder? lowestLadder = FindLowestNearbyLadder(ch, ladder);
        if (lowestLadder != null && lowestLadder != ladder)
        {
            ladderSize.Y = ConvertUnits.ToSimUnits(
                ladder.Item.WorldRect.Y - (lowestLadder.Item.WorldRect.Y - lowestLadder.Item.Rect.Size.Y));
        }

        // Exact Legacy 30px ladder rung spacing
        const float stepHeight = LegacyClimbStepHeight;

        Hull? currentHull = CurrentHullRef != null ? CurrentHullRef(anim) : anim.CurrentHull;
        if (currentHull == null && ladder.Item.Submarine != null)
        {
            ladderSimPos += ladder.Item.Submarine.SimPosition;
        }
        else if (currentHull?.Submarine != null && currentHull.Submarine != ladder.Item.Submarine && ladder.Item.Submarine != null)
        {
            ladderSimPos += ladder.Item.Submarine.SimPosition - currentHull.Submarine.SimPosition;
        }
        else if (currentHull?.Submarine != null && ladder.Item.Submarine == null)
        {
            ladderSimPos -= currentHull.Submarine.SimPosition;
        }

        float dir = anim.Dir;
        float ladderBodyY = anim.Collider.SimPosition.Y - anim.ColliderHeightFromFloor;

        // CanInteractWith tests the character position in the transformed trigger.
        // Leave half the usable distance for the moving body, including mirrored ladders.
        float colliderX = ladderSimPos.X;
        if (ladder.Item.Prefab.Triggers.Length > 0)
        {
            Rectangle trigger = ladder.Item.TransformTrigger(ladder.Item.Prefab.Triggers[0]);
            float center = ladder.Item.Rect.X + ladder.Item.Rect.Width * 0.5f;
            float anchor = Math.Clamp(center, trigger.Left, trigger.Right);
            float edge = dir > 0 ? trigger.Left : trigger.Right;
            float inset = Math.Min(20f, Math.Abs(edge - anchor) * 0.5f);
            colliderX += ConvertUnits.ToSimUnits(anchor - center - dir * inset);
        }
        bool bothFeetSevered = rightFoot == null && leftFoot == null &&
                               anim.GetLimb(LimbType.RightFoot, excludeSevered: false) != null &&
                               anim.GetLimb(LimbType.LeftFoot, excludeSevered: false) != null;

        if (torso != null && !bothFeetSevered)
        {
            anim.MoveLimb(torso, new Vector2(ladderSimPos.X - 0.27f * dir, ladderBodyY + 0.7f), 10.5f);
        }
        if (head != null)
        {
            anim.MoveLimb(head, new Vector2(ladderSimPos.X - 0.27f * dir, ladderBodyY + 0.9f), 10.5f);
        }
        if (waist != null && !bothFeetSevered)
        {
            anim.MoveLimb(waist, new Vector2(ladderSimPos.X - 0.35f * dir, ladderBodyY + 0.6f), 10.5f);
        }

        anim.Collider.MoveToPos(new Vector2(colliderX, anim.Collider.SimPosition.Y), 10.5f);

        // Legacy alternating quantized hand rungs (HumanoidAnimController.cs:823-840)
        Vector2 handPos = new Vector2(
            ladderSimPos.X,
            anim.Collider.SimPosition.Y + 0.8f + anim.movement.Y * 0.1f - ladderSimPos.Y);
        handPos.Y = MathF.Min(-0.2f, handPos.Y) - anim.ColliderHeightFromFloor;

        bool isAiming = IsAimingNow(anim, ch);
        bool rightHoldPose = isAiming && ch.Inventory?.GetItemInLimbSlot(InvSlotType.RightHand)?.GetComponent<Holdable>()?.ControlPose == true && MathF.Abs(anim.movement.Y) <= 0.01f;
        bool leftHoldPose = isAiming && ch.Inventory?.GetItemInLimbSlot(InvSlotType.LeftHand)?.GetComponent<Holdable>()?.ControlPose == true && MathF.Abs(anim.movement.Y) <= 0.01f;

        if (!ch.LockHands && !rightHoldPose && rightHand != null)
        {
            float targetY = (slide ? handPos.Y : MathUtils.Round(handPos.Y, stepHeight * 2.0f)) + ladderSimPos.Y;
            anim.MoveLimb(rightHand, new Vector2(handPos.X, targetY), 5.2f);
            rightHand.body.ApplyTorque(dir * 2.0f);
        }
        if (!ch.LockHands && !leftHoldPose && leftHand != null)
        {
            float targetY = (slide ? handPos.Y : (MathUtils.Round(handPos.Y - stepHeight, stepHeight * 2.0f) + stepHeight)) + ladderSimPos.Y;
            anim.MoveLimb(leftHand, new Vector2(handPos.X, targetY), 5.2f);
            leftHand.body.ApplyTorque(dir * 2.0f);
        }

        // Legacy alternating quantized foot rungs + knee bend torque (HumanoidAnimController.cs:842-863)
        Vector2 footPos = new Vector2(
            handPos.X - dir * 0.05f,
            ladderBodyY + 0.2f - stepHeight * 2.7f - ladderSimPos.Y);

        Limb? leftLeg = anim.GetLimb(LimbType.LeftLeg);
        Limb? rightLeg = anim.GetLimb(LimbType.RightLeg);
        if (footPos.Y > -ladderSize.Y - 0.2f && leftFoot != null && rightFoot != null && leftLeg != null && rightLeg != null)
        {
            Limb refBody = waist ?? torso ?? anim.MainLimb;
            bool leftLegTwisted = MathF.Abs(leftLeg.body.Rotation - refBody.body.Rotation) > MathF.PI;
            bool rightLegTwisted = MathF.Abs(rightLeg.body.Rotation - refBody.body.Rotation) > MathF.PI;

            if (slide)
            {
                if (!leftLegTwisted)
                {
                    anim.MoveLimb(leftFoot, new Vector2(footPos.X, footPos.Y + ladderSimPos.Y), 15.5f, pullFromCenter: true);
                }
                if (!rightLegTwisted)
                {
                    anim.MoveLimb(rightFoot, new Vector2(footPos.X, footPos.Y + ladderSimPos.Y), 15.5f, pullFromCenter: true);
                }
            }
            else
            {
                float prevFoot = PrevFootPosRef != null ? PrevFootPosRef(anim) : footPos.Y;
                float leftRung = MathUtils.Round(footPos.Y + stepHeight, stepHeight * 2.0f) - stepHeight;
                float prevLeftRung = MathUtils.Round(prevFoot + stepHeight, stepHeight * 2.0f) - stepHeight;
                if (!leftLegTwisted)
                {
                    anim.MoveLimb(leftFoot, new Vector2(footPos.X, leftRung + ladderSimPos.Y), 15.5f, pullFromCenter: true);
                }

                float rightRung = MathUtils.Round(footPos.Y, stepHeight * 2.0f);
                float prevRightRung = MathUtils.Round(prevFoot, stepHeight * 2.0f);
                if (!rightLegTwisted)
                {
                    anim.MoveLimb(rightFoot, new Vector2(footPos.X, rightRung + ladderSimPos.Y), 15.5f, pullFromCenter: true);
                }

#if CLIENT
                if (MathF.Abs(leftRung - prevLeftRung) > stepHeight && leftFoot.LastImpactSoundTime < Timing.TotalTime - 0.4)
                {
                    SoundPlayer.PlaySound("footstep_armor_heavy", leftFoot.WorldPosition, hullGuess: currentHull);
                    leftFoot.LastImpactSoundTime = (float)Timing.TotalTime;
                }
                if (MathF.Abs(rightRung - prevRightRung) > stepHeight && rightFoot.LastImpactSoundTime < Timing.TotalTime - 0.4)
                {
                    SoundPlayer.PlaySound("footstep_armor_heavy", rightFoot.WorldPosition, hullGuess: currentHull);
                    rightFoot.LastImpactSoundTime = (float)Timing.TotalTime;
                }
#endif
                if (PrevFootPosRef != null) { PrevFootPosRef(anim) = footPos.Y; }
            }

            // Exact Legacy knee-bend torque
            if (!leftLegTwisted) { leftLeg.body.ApplyTorque(dir * -8.0f); }
            if (!rightLegTwisted) { rightLeg.body.ApplyTorque(dir * -8.0f); }
        }

        // Legacy vertical rung-cadence climb propulsion + modern floor safety
        float movementFactor = 0.8f + MathF.Abs(MathF.Sin((handPos.Y / stepHeight) * MathF.PI));
        Vector2 subSpeed = (currentHull != null || ladder.Item.Submarine == null) ? Vector2.Zero : ladder.Item.Submarine.Velocity;
        Vector2 climbForce = new Vector2(0.0f, anim.movement.Y) * movementFactor;
        if (!anim.InWater)
        {
            climbForce.Y += 0.3f * movementFactor;
        }
        if (ch.SimPosition.Y > ladderSimPos.Y)
        {
            climbForce.Y = MathF.Min(0.0f, climbForce.Y);
        }

        Fixture? floorFixture = FloorFixtureRef != null ? FloorFixtureRef(anim) : null;
        float standOnFloorY = StandOnFloorYRef != null ? StandOnFloorYRef(anim) : 0f;
        float minFloorClearance = anim.ColliderHeightFromFloor / 2.0f + anim.Collider.Height;
        if (floorFixture != null &&
            !floorFixture.CollisionCategories.HasFlag(Category.Cat4) &&
            !floorFixture.CollisionCategories.HasFlag(Category.Cat3) &&
            ch.SimPosition.Y < standOnFloorY + minFloorClearance)
        {
            climbForce.Y = MathHelper.Clamp((standOnFloorY + minFloorClearance - ch.SimPosition.Y) * 5.0f, climbForce.Y, 1.0f);
        }

        anim.Collider.ApplyForce((climbForce * 20.0f + subSpeed * 50.0f) * anim.Collider.Mass);

        // Legacy upright steady head on ladders (NO modern forced 45-deg upward stare!)
        if (head != null)
        {
            if (isAiming && RotateHeadDelegate != null)
            {
                RotateHeadDelegate(anim, head);
            }
            else if (anim.Anim == AnimController.Animation.UsingItemWhileClimbing && ch.SelectedItem != null)
            {
                Vector2 diff = (ch.SelectedItem.WorldPosition - head.WorldPosition) * dir;
                float targetRot = MathHelper.WrapAngle(MathUtils.VectorToAngle(diff) - MathHelper.PiOver4 * dir);
                head.body.SmoothRotate(targetRot, 20.0f);
            }
            else
            {
                head.body.SmoothRotate(0.0f, 10.0f);
            }
        }

        // Ladder exit (preserves modern trigger & MP remote control checks)
        if (ladder.Item.Prefab.Triggers.None())
        {
            ch.ReleaseSecondaryItem();
            return false;
        }

        bool isRemoteOnClient = GameMain.NetworkMember != null && GameMain.NetworkMember.IsClient && ch.IsRemotelyControlled;
        if (!isRemoteOnClient &&
            (ch.IsKeyDown(InputType.Left) || ch.IsKeyDown(InputType.Right)) &&
            !ch.IsKeyDown(InputType.Up) && !ch.IsKeyDown(InputType.Down))
        {
            ch.StopClimbing();
            anim.IgnorePlatforms = false;
        }

        return false;
    }

    // =========================================================================
    // 4. PORTED LEGACY HandIK (HumanoidAnimController.cs:1367-1390)
    //    Bridged cleanly to Modern's 3-bone Arm -> Forearm -> Hand + AngularDamping=10
    // =========================================================================
    internal static void RunLegacyHandIK(
        HumanoidAnimController anim,
        Limb hand,
        Vector2 pos,
        float force = 1.0f,
        float? explicitArmTorqueForce = null,
        float? explicitForearmTorqueForce = null,
        float? explicitHandTorqueForce = null,
        float maxAngularVelocity = float.PositiveInfinity)
    {
        if (anim == null || hand == null || !MathUtils.IsValid(pos)) { return; }

        bool isLeft = hand.type == LimbType.LeftHand;
        LimbJoint? shoulder = isLeft
            ? (LeftShoulderRef != null ? LeftShoulderRef(anim) : null)
            : (RightShoulderRef != null ? RightShoulderRef(anim) : null);
        Limb? arm = anim.GetLimb(isLeft ? LimbType.LeftArm : LimbType.RightArm);
        Limb? forearm = anim.GetLimb(isLeft ? LimbType.LeftForearm : LimbType.RightForearm);
        Limb? torso = anim.GetLimb(LimbType.Torso);

        if (arm == null || arm.IsSevered) { return; }

        Vector2 shoulderPos = shoulder != null ? shoulder.WorldAnchorA : (torso?.SimPosition ?? arm.SimPosition);
        if (isLeft)
        {
            SetLeftHandIKPosDelegate?.Invoke(anim, pos);
        }
        else
        {
            SetRightHandIKPosDelegate?.Invoke(anim, pos);
        }

        float upperLen = UpperArmLengthRef != null ? UpperArmLengthRef(anim) : 0.284f;
        float foreLen = ForearmLengthRef != null ? ForearmLengthRef(anim) : 0.288f;
        if (upperLen < 0.05f) { upperLen = 0.284f; }
        if (foreLen < 0.05f) { foreLen = 0.288f; }

        float c = Vector2.Distance(pos, shoulderPos);
        c = MathHelper.Clamp(c, MathF.Abs(upperLen - foreLen), upperLen + foreLen - 0.01f);

        float ang2 = MathUtils.VectorToAngle(pos - shoulderPos) + arm.Params.GetSpriteOrientation() - MathHelper.PiOver2;
        if (!MathUtils.IsValid(ang2)) { return; }

        // Wrap to nearest revolution of arm.Rotation so shoulders never spin 360 deg
        while (arm.Rotation - ang2 > MathF.PI) { ang2 += MathF.Tau; }
        while (arm.Rotation - ang2 < -MathF.PI) { ang2 -= MathF.Tau; }

        float dir = anim.Dir;
        float armAngle = MathUtils.SolveTriangleSSS(foreLen, upperLen, c) * dir;
        float handAngle = MathUtils.SolveTriangleSSS(upperLen, foreLen, c) * dir;

        float armTarget = ang2 - armAngle;
        float foreTarget = ang2 + handAngle;

        // Legacy SmoothRotate force scale (arm=20*f, forearm=65*f, wrist=28*f), calibrated for AngularDamping=10
        float armForce = explicitArmTorqueForce ?? (20.0f * force);
        float foreForce = explicitForearmTorqueForce ?? (65.0f * force);
        float wristForce = explicitHandTorqueForce ?? (28.0f * force);

        if (arm.body != null && MathF.Abs(arm.body.AngularVelocity) < maxAngularVelocity)
        {
            arm.body.SmoothRotate(armTarget, armForce, wrapAngle: false);
        }
        if (forearm?.body != null && !forearm.IsSevered && MathF.Abs(forearm.body.AngularVelocity) < maxAngularVelocity)
        {
            forearm.body.SmoothRotate(foreTarget, foreForce, wrapAngle: false);
        }
        if (hand.body != null && !hand.IsSevered && MathF.Abs(hand.body.AngularVelocity) < maxAngularVelocity)
        {
            hand.body.SmoothRotate(forearm != null ? foreTarget : ang2, wristForce, wrapAngle: false);
        }
    }

    /// <summary>
    /// Intercepts AnimController.HandIK for calibrated Legacy humans (e.g. from Modern DoHoldItem,
    /// LockHands, ApplyPose) so that Modern's ArmIKStrength*100*Mass torques (tuned for AngularDamping=50)
    /// are scaled cleanly to our Legacy AngularDamping=10 arm physics with zero oscillation.
    /// </summary>
    internal static bool InterceptHandIK(
        AnimController baseAnim,
        Limb hand,
        Vector2 pos,
        float armTorque,
        float handTorque,
        float maxAngularVelocity)
    {
        if (baseAnim is not HumanoidAnimController anim || !ShouldUseLegacyEngine(anim))
        {
            return true; // Run vanilla HandIK
        }

        EnsureCalibrated(anim);

        // Scale Modern IK strength inputs cleanly for AngularDamping=10:
        // DoHoldItem passes armTorque=3, handTorque=10 -> armForce=36, foreForce=75, wristForce=32 (zero overshoot!)
        float scaledArmForce = MathHelper.Clamp(armTorque * 12.0f, 8.0f, 55.0f);
        float scaledForeForce = MathHelper.Clamp(handTorque * 7.5f, 12.0f, 85.0f);
        float scaledWristForce = MathHelper.Clamp(handTorque * 3.2f, 8.0f, 35.0f);

        RunLegacyHandIK(anim, hand, pos, 1.0f, scaledArmForce, scaledForeForce, scaledWristForce, maxAngularVelocity);
        return false;
    }

    // =========================================================================
    // Helpers
    // =========================================================================
    private static bool IsAimingNow(HumanoidAnimController anim, Character ch)
    {
        if (GetAimingDelegate != null && GetAimingDelegate(anim)) { return true; }
        if (AimingField?.GetValue(anim) is bool b && b) { return true; }
        return anim.IsAiming || ch.IsKeyDown(InputType.Aim);
    }

    private static void SetWalkPos(AnimController anim, float value)
    {
        if (!MathUtils.IsValid(value)) { return; }
        if (SetWalkPosDelegate != null)
        {
            SetWalkPosDelegate(anim, value);
        }
        else
        {
            WalkPosProp?.SetValue(anim, value);
        }
    }

    private static void SetPullAnchorSafe(Limb limb, Vector2 target)
    {
        if (!MathUtils.IsValid(target)) { return; }
        if (Vector2.DistanceSquared(limb.PullJointWorldAnchorA, target) > 2000.0f) { return; }
        limb.PullJointWorldAnchorB = target;
    }

    private static Ladder? FindLowestNearbyLadder(Character character, Ladder currentLadder, float threshold = 16f)
    {
        foreach (Ladder item in Ladder.List)
        {
            if (item != currentLadder &&
                item.Item.IsInteractable(character) &&
                MathF.Abs(item.Item.WorldPosition.X - currentLadder.Item.WorldPosition.X) <= threshold &&
                item.Item.WorldPosition.Y <= currentLadder.Item.WorldPosition.Y &&
                (currentLadder.Item.WorldRect.Y - currentLadder.Item.Rect.Height - item.Item.WorldRect.Y) <= threshold)
            {
                return item;
            }
        }
        return null;
    }

    private static AccessTools.FieldRef<T, TField>? TryFieldRef<T, TField>(FieldInfo? field)
    {
        if (field == null) { return null; }
        try { return AccessTools.FieldRefAccess<T, TField>(field); }
        catch { return null; }
    }

    private static Action<T, TVal>? CreatePropSetter<T, TVal>(PropertyInfo? prop)
    {
        MethodInfo? setMethod = prop?.GetSetMethod(nonPublic: true);
        if (setMethod == null) { return null; }
        try { return (Action<T, TVal>)Delegate.CreateDelegate(typeof(Action<T, TVal>), setMethod); }
        catch { return null; }
    }

    private static Func<T, TVal>? CreatePropGetter<T, TVal>(PropertyInfo? prop)
    {
        MethodInfo? getMethod = prop?.GetGetMethod(nonPublic: true);
        if (getMethod == null) { return null; }
        try { return (Func<T, TVal>)Delegate.CreateDelegate(typeof(Func<T, TVal>), getMethod); }
        catch { return null; }
    }

    private static TDelegate? CreateMethodDelegate<TDelegate>(MethodInfo? method) where TDelegate : Delegate
    {
        if (method == null) { return null; }
        try { return (TDelegate)Delegate.CreateDelegate(typeof(TDelegate), method); }
        catch { return null; }
    }
}

// =========================================================================
// HARMONY PREFIX REPLACEMENT PATCHES (ZERO SIMULTANEOUS MODERN CONFLICT!)
// =========================================================================

[HarmonyPatch(typeof(HumanoidAnimController), "UpdateAnim")]
internal static class LegacyHumanoidUpdateAnimCalibrationPatch
{
#if CLIENT
    private static void Postfix(HumanoidAnimController __instance,float __0)=>PhysicsFoundation.CrewSafety.Hands(__instance,__0);
#endif
    private static void Prefix(HumanoidAnimController __instance,float __0)
    {
#if CLIENT
        if(__instance!=null)PhysicsFoundation.CrewSafety.Begin(__instance,__0);
#endif
        if (__instance == null) { return; }
        if (LegacyHumanoidAnimEngine.ShouldUseLegacyEngine(__instance))
        {
            LegacyHumanoidAnimEngine.EnsureCalibrated(__instance);
        }
        else if (!LegacyConfig.LegacyAnimations)
        {
            LegacyHumanoidAnimEngine.RestoreRagdoll(__instance);
        }
    }
}

[HarmonyPatch(typeof(HumanoidAnimController), "UpdateStanding")]
internal static class LegacyHumanoidStandingPrefixPatch
{
    private static bool Prefix(HumanoidAnimController __instance)
    {
        return LegacyHumanoidAnimEngine.RunLegacyUpdateStanding(__instance);
    }
}

[HarmonyPatch(typeof(HumanoidAnimController), "UpdateSwimming")]
internal static class LegacyHumanoidSwimmingPrefixPatch
{
    private static bool Prefix(HumanoidAnimController __instance)
    {
        return LegacyHumanoidAnimEngine.RunLegacyUpdateSwimming(__instance);
    }
}

[HarmonyPatch(typeof(AnimController), "UpdateClimbing")]
internal static class LegacyHumanoidClimbingPrefixPatch
{
    private static bool Prefix(AnimController __instance)
    {
        return LegacyHumanoidAnimEngine.RunLegacyUpdateClimbing(__instance);
    }
}

[HarmonyPatch(typeof(AnimController), nameof(AnimController.HandIK))]
internal static class LegacyHumanoidHandIKPrefixPatch
{
    private static bool Prefix(
        AnimController __instance,
        Limb hand,
        Vector2 pos,
        float armTorque,
        float handTorque,
        float maxAngularVelocity)
    {
        return LegacyHumanoidAnimEngine.InterceptHandIK(__instance, hand, pos, armTorque, handTorque, maxAngularVelocity);
    }
}
