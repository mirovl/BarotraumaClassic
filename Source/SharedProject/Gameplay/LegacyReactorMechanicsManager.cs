using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Barotrauma;
using Barotrauma.Items.Components;
using BarotraumaLegacyRestoration.Configuration;
using BarotraumaLegacyRestoration.Core;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace BarotraumaLegacyRestoration.Gameplay;

/// <summary>
/// Server-authoritative (Client + Server) restoration of Barotrauma Legacy Reactor mechanics
/// (compared directly against BarotraumaLegacy/BarotraumaShared/Source/Items/Components/Machines/Reactor.cs
/// and modern Barotrauma Reactor.cs + ReactorBase.cs), gated independently by
/// LegacyConfig.LegacyReactorMechanics (SettingSyncMode.ServerAuthority):
///   1. Proportional Legacy thermal curve: replaces modern's flat ±10/s bang-bang Temperature step
///      with smooth proportional thermal inertia (faster response under large heat imbalances, smooth
///      settling near equilibrium).
///   2. Snappier Legacy control tracking: FissionRate and TurbineOutput track TargetFissionRate and
///      TargetTurbineOutput more responsively so manual operation feels immediate and tactile.
///   3. Predictive Legacy AutoTemp: directly tracks grid Load with turbine output and uses predictive
///      thermal trajectory damping (projectedTemp = temp + deltaTemp * lead) to hold temperature cleanly
///      inside optimalTemperature without modern's sluggish 2%/s lag and junction-box surge spikes —
///      while strictly yielding whenever CurrentlyControlledBySignals is true (player-wired controllers!).
///   4. Vanilla overheat, fire and meltdown checks consume the Legacy temperature once per tick.
///   5. 100% compatible with modern 0..100 scales, PowerRange / MinMaxPowerOut electrical grids,
///      AvailableFuel rod depletion, PowerOn, CrewAIOperate, and ALL 11 modern wiring pins.
/// </summary>
internal static class LegacyReactorMechanicsManager
{
    private static readonly AccessTools.FieldRef<ReactorBase, float>? PrevAvailableFuelRef =
        TryFieldRef<ReactorBase, float>("prevAvailableFuel");
    private static readonly AccessTools.FieldRef<ReactorBase, float>? DegreeOfSuccessRef =
        TryFieldRef<ReactorBase, float>("degreeOfSuccess");
    private static readonly AccessTools.FieldRef<Reactor, float>? TemperatureBoostRef =
        TryFieldRef<Reactor, float>("temperatureBoost");

    private static readonly AccessTools.FieldRef<Reactor, Vector2>? OptimalTemperatureRef =
        TryFieldRef<Reactor, Vector2>("optimalTemperature");

    private static readonly AccessTools.FieldRef<Reactor, Vector2>? AllowedFissionRateRef =
        TryFieldRef<Reactor, Vector2>("allowedFissionRate");

    private static readonly Func<ReactorBase, float>? GetMaxOutput =
        AccessTools.Method(typeof(ReactorBase), "GetMaxOutput", Type.EmptyTypes) is { ReturnType: var returnType } method &&
        returnType == typeof(float) ? method.CreateDelegate<Func<ReactorBase, float>>() : null;

    internal static string? TemperatureBindingIssue { get; set; } = "Reactor.Update temperature write is unverified.";
    internal static string? FailureBindingIssue { get; set; } = "Reactor.UpdateFailures timer writes are unverified.";
    internal static string? CompatibilityIssue => TemperatureBindingIssue ?? FailureBindingIssue;

    internal static float MeltdownIncrement(float damaged, float intact, float condition) =>
        MathHelper.Lerp(damaged, intact, condition) * (UseLegacyFailures ? 2.15f : 1f);

    internal static float FireIncrement(float damaged, float intact, float condition) =>
        MathHelper.Lerp(damaged, intact, condition) * (UseLegacyFailures ? 1.35f : 1f);

    private static bool UseLegacyFailures => LegacyConfig.LegacyReactorMechanics && CompatibilityIssue == null;

    /// <summary>
    /// Pure Legacy proportional thermal step (0..100 temperature scale), exposed for deterministic testing.
    /// Replaces modern's flat ±10/s bang-bang step with Legacy-style proportional heat-imbalance response.
    /// </summary>
    internal static float ComputeLegacyThermalStep(
        float currentTemperature,
        float generatedHeat,
        float turbineOutput,
        float deltaTime)
    {
        if (deltaTime <= 0f) { return 0f; }
        float equilibrium = MathHelper.Clamp(generatedHeat - turbineOutput, 0f, 100f);
        float delta = equilibrium - currentTemperature;
        if (MathF.Abs(delta) < 0.001f) { return 0f; }

        // Proportional rate (0.55x imbalance/s, bounded 6..28/s): responsive under big swings, smooth near target
        float rate = MathHelper.Clamp(MathF.Abs(delta) * 0.55f, 6.0f, 28.0f);
        float maxStep = rate * deltaTime;
        return MathHelper.Clamp(delta, -maxStep, maxStep);
    }

    /// <summary>
    /// Pure predictive Legacy AutoTemp solver (BarotraumaLegacy/Reactor.cs:270-310 adapted cleanly to
    /// modern 0..100 Fission/Turbine/Temp scales), exposed for deterministic convergence verification.
    /// </summary>
    internal static (float NextTargetFission, float NextTargetTurbine) ComputeLegacyAutoTempTargets(
        float currentTargetFission,
        float currentTargetTurbine,
        float currentFission,
        float currentTurbine,
        float currentTemperature,
        float loadKw,
        float maxOutputKw,
        float availableFuel,
        Vector2 optimalTempRange,
        Vector2 allowedFissionRange,
        float speed,
        float deltaTime)
    {
        if (deltaTime <= 0f)
        {
            return (currentTargetFission, currentTargetTurbine);
        }

        // 1. Turbine smoothly tracks required Load % at crisp Legacy slew rate (avoids modern brownout/overvolt lag)
        float desiredTurbine = maxOutputKw > 0.01f
            ? MathHelper.Clamp((loadKw / maxOutputKw) * 100f, 0f, 100f)
            : 0f;
        float turbineSlew = MathF.Max(speed * 8.5f, 18.0f) * deltaTime;
        float nextTurbine = AdjustWithoutOvershoot(currentTargetTurbine, desiredTurbine, turbineSlew);
        nextTurbine = MathHelper.Clamp(nextTurbine, 0f, 100f);

        // 2. Predictive thermal equilibrium fission rate (Legacy lead = 0.45s prevents overshoot!)
        float targetTemp = (optimalTempRange.X + optimalTempRange.Y) * 0.5f;
        if (targetTemp <= 1f) { targetTemp = 50f; }

        float fuelFactor = MathF.Max(0.05f, (availableFuel / 100f) * 2.0f);
        float currentHeat = currentFission * (availableFuel / 100f) * 2.0f;
        float projectedTemp = MathHelper.Clamp(currentTemperature + (currentHeat - currentTurbine - currentTemperature) * 0.45f, 0f, 100f);

        // Steady-state fission to hold targetTemp at desiredTurbine + predictive temperature error feedback
        float steadyFission = (nextTurbine + targetTemp) / fuelFactor;
        float tempCorrection = (targetTemp - projectedTemp) * 0.55f / fuelFactor;
        float desiredFission = availableFuel <= 0.1f ? 0f : steadyFission + tempCorrection;

        // Clamp safely against overheating (never exceed allowedFissionRange.Y when already above targetTemp)
        float maxSafeFission = currentTemperature > targetTemp && allowedFissionRange.Y > 0f
            ? MathF.Min(100f, allowedFissionRange.Y)
            : 100f;
        desiredFission = MathHelper.Clamp(desiredFission, 0f, maxSafeFission);

        float fissionSlew = MathF.Max(speed * 7.5f, 16.0f) * deltaTime;
        float nextFission = AdjustWithoutOvershoot(currentTargetFission, desiredFission, fissionSlew);
        nextFission = MathHelper.Clamp(nextFission, 0f, 100f);

        return (nextFission, nextTurbine);
    }

    internal static void ApplyTemperature(Reactor reactor, float vanillaTemperature, float deltaTime)
    {
        if (!LegacyConfig.LegacyReactorMechanics || CompatibilityIssue != null || deltaTime <= 0f)
        {
            reactor.Temperature = vanillaTemperature;
            return;
        }

        float fuel = PrevAvailableFuelRef!(reactor);
        float boost = TemperatureBoostRef!(reactor);
        float tracking = MathHelper.Clamp(deltaTime * 1.35f, 0f, 0.45f);
        float fissionTarget = reactor.PowerOn ? MathF.Min(reactor.TargetFissionRate, fuel) : 0f;
        float turbineTarget = reactor.PowerOn ? reactor.TargetTurbineOutput : 0f;
        reactor.FissionRate = MathHelper.Lerp(reactor.FissionRate, fissionTarget, tracking);
        reactor.TurbineOutput = MathHelper.Lerp(reactor.TurbineOutput, turbineTarget, tracking);
        float baseHeat = reactor.FissionRate * (fuel / 100f) * 2f;
        float delta = ComputeLegacyThermalStep(
            reactor.Temperature, baseHeat + MathF.Min(boost, baseHeat), reactor.TurbineOutput, deltaTime);
        reactor.Temperature = MathHelper.Clamp(reactor.Temperature + delta, 0f, 100f);
    }

    internal static string? MissingThermalBinding =>
        PrevAvailableFuelRef == null ? "ReactorBase.prevAvailableFuel is unavailable." :
        TemperatureBoostRef == null ? "Reactor.temperatureBoost (float) is unavailable." :
        GetMaxOutput == null ? "ReactorBase.GetMaxOutput() -> float is unavailable." : null;

    internal static bool RunLegacyUpdateAutoTemp(Reactor reactor, float speed, float deltaTime, Character? operatingCharacter)
    {
        if (!LegacyConfig.LegacyReactorMechanics || CompatibilityIssue != null || reactor == null)
        {
            return true; // Run vanilla modern UpdateAutoTemp
        }

        // Preserve external player-wired reactor controllers (set_fissionrate / set_turbineoutput)
        if (reactor.CurrentlyControlledBySignals)
        {
            return false;
        }

        float deg = DegreeOfSuccessRef != null ? DegreeOfSuccessRef(reactor) : 0.5f;
        float effSpeed = operatingCharacter != null
            ? speed * MathHelper.Lerp(0.65f, 2.0f, deg)
            : speed;

        float maxOutput = GetMaxOutput?.Invoke(reactor) ?? reactor.MaxPowerOutput;
        float prevFuel = PrevAvailableFuelRef != null ? PrevAvailableFuelRef(reactor) : reactor.AvailableFuel;
        Vector2 optTemp = OptimalTemperatureRef != null ? OptimalTemperatureRef(reactor) : new Vector2(40f, 60f);
        Vector2 allowFission = AllowedFissionRateRef != null ? AllowedFissionRateRef(reactor) : new Vector2(10f, prevFuel);

        var (nextFission, nextTurbine) = ComputeLegacyAutoTempTargets(
            reactor.TargetFissionRate,
            reactor.TargetTurbineOutput,
            reactor.FissionRate,
            reactor.TurbineOutput,
            reactor.Temperature,
            reactor.Load,
            maxOutput,
            prevFuel,
            optTemp,
            allowFission,
            effSpeed,
            deltaTime);

        reactor.TargetFissionRate = nextFission;
        reactor.TargetTurbineOutput = nextTurbine;
        return false;
    }

    private static float AdjustWithoutOvershoot(float current, float target, float maxDelta)
    {
        if (target > current) { return MathF.Min(target, current + maxDelta); }
        return MathF.Max(target, current - maxDelta);
    }

    private static AccessTools.FieldRef<T, TField>? TryFieldRef<T, TField>(string name)
    {
        FieldInfo? f = AccessTools.Field(typeof(T), name);
        if (f == null) { return null; }
        try { return AccessTools.FieldRefAccess<T, TField>(f); }
        catch { return null; }
    }
}

[HarmonyPatch(typeof(Reactor))]
internal static class LegacyReactorMechanicsPatches
{
    [HarmonyPatch(nameof(Reactor.Update))]
    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> ReplaceTemperatureWrite(IEnumerable<CodeInstruction> instructions)
    {
        List<CodeInstruction> body = instructions.ToList();
        MethodInfo setter = AccessTools.PropertySetter(typeof(Reactor), nameof(Reactor.Temperature));
        int[] writes = Enumerable.Range(0, body.Count).Where(i => body[i].Calls(setter)).ToArray();
        LegacyReactorMechanicsManager.TemperatureBindingIssue = LegacyReactorMechanicsManager.MissingThermalBinding ??
            (writes.Length == 1 ? null : $"Expected one temperature write in Reactor.Update, found {writes.Length}.");
        if (LegacyReactorMechanicsManager.TemperatureBindingIssue is { } issue)
        {
            LegacyLogger.Warning(issue);
            return body;
        }

        CodeInstruction write = body[writes[0]];
        var loadDeltaTime = new CodeInstruction(OpCodes.Ldarg_1);
        loadDeltaTime.labels.AddRange(write.labels);
        loadDeltaTime.blocks.AddRange(write.blocks);
        write.labels.Clear();
        write.blocks.Clear();
        write.opcode = OpCodes.Call;
        write.operand = AccessTools.Method(typeof(LegacyReactorMechanicsManager), nameof(LegacyReactorMechanicsManager.ApplyTemperature));
        body.Insert(writes[0], loadDeltaTime);
        return body;
    }

    [HarmonyPatch("UpdateFailures", typeof(float))]
    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> ReplaceFailureIncrements(IEnumerable<CodeInstruction> instructions)
    {
        List<CodeInstruction> body = instructions.ToList();
        MethodInfo lerp = AccessTools.Method(typeof(MathHelper), nameof(MathHelper.Lerp),
            new[] { typeof(float), typeof(float), typeof(float) });

        int[] FindIncrement(string fieldName)
        {
            FieldInfo field = AccessTools.Field(typeof(Reactor), fieldName);
            return Enumerable.Range(0, Math.Max(0, body.Count - 2)).Where(i =>
                field?.FieldType == typeof(float) && body[i].Calls(lerp) &&
                body[i + 1].opcode == OpCodes.Add && body[i + 2].StoresField(field)).ToArray();
        }

        int[] meltdown = FindIncrement("meltDownTimer");
        int[] fire = FindIncrement("fireTimer");
        if (meltdown.Length != 1 || fire.Length != 1)
        {
            LegacyReactorMechanicsManager.FailureBindingIssue =
                $"Reactor.UpdateFailures timer increments: expected one each, found {meltdown.Length}/{fire.Length}.";
            LegacyLogger.Warning(LegacyReactorMechanicsManager.FailureBindingIssue);
            return body;
        }

        body[meltdown[0]].operand = AccessTools.Method(typeof(LegacyReactorMechanicsManager),
            nameof(LegacyReactorMechanicsManager.MeltdownIncrement));
        body[fire[0]].operand = AccessTools.Method(typeof(LegacyReactorMechanicsManager),
            nameof(LegacyReactorMechanicsManager.FireIncrement));
        LegacyReactorMechanicsManager.FailureBindingIssue = null;
        return body;
    }

    [HarmonyPatch(nameof(Reactor.UpdateAutoTemp))]
    [HarmonyPrefix]
    private static bool UpdateAutoTempPrefix(Reactor __instance, float speed, float deltaTime, Character? operatingCharacter)
    {
        return LegacyReactorMechanicsManager.RunLegacyUpdateAutoTemp(__instance, speed, deltaTime, operatingCharacter);
    }
}
