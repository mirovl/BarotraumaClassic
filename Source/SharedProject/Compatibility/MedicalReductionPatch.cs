using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace BarotraumaLegacyRestoration.Compatibility;

// Preserve the native reducer, including limb selection, talent multipliers, treatment credit and dose division.
// The two StatusEffect call sites supply the item responsible for this particular dose (including timed doses).
[HarmonyPatch]
internal static class MedicalReductionPatch
{
    private static readonly MethodInfo Immediate = AccessTools.DeclaredMethod(typeof(StatusEffect), "Apply",
        new[] { typeof(float), typeof(Entity), typeof(IReadOnlyList<ISerializableEntity>), typeof(Vector2?) });
    private static readonly MethodInfo Timed = AccessTools.DeclaredMethod(typeof(StatusEffect), "UpdateAll", new[] { typeof(float) });
    private static readonly MethodInfo OnLimb = AccessTools.DeclaredMethod(typeof(CharacterHealth), nameof(CharacterHealth.ReduceAfflictionOnLimb));
    private static readonly MethodInfo OnAll = AccessTools.DeclaredMethod(typeof(CharacterHealth), nameof(CharacterHealth.ReduceAfflictionOnAllLimbs));
    private static readonly MethodInfo DurationUser = AccessTools.PropertyGetter(typeof(DurationListElement), nameof(DurationListElement.User));
    private static readonly FieldInfo DurationEntity = AccessTools.Field(typeof(DurationListElement), nameof(DurationListElement.Entity));
    private static bool immediateBound, timedBound;
    internal static string? BindingIssue => immediateBound && timedBound && ExactReductionPatch.Available ? null :
        $"StatusEffect immediate={immediateBound}, duration={timedBound}, exact reducer={ExactReductionPatch.Available}.";

    [ThreadStatic] private static CharacterHealth? scopedHealth;
    [ThreadStatic] private static Identifier exactCondition;

    private static IEnumerable<MethodBase> TargetMethods() =>
        new[] { Immediate, Timed }.OfType<MethodBase>();

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        var body = instructions.ToList();
        bool timed = original == Timed;
        if (timed) { timedBound = false; } else { immediateBound = false; }
        var sites = new List<(int Index, MethodInfo Wrapper)>();
        foreach (var (method, wrapper) in new[] { (OnLimb, nameof(ReduceLimb)), (OnAll, nameof(ReduceAll)) })
        {
            var indices = Enumerable.Range(0, body.Count).Where(i => body[i].Calls(method)).ToArray();
            if (indices.Length != 1) { return body; }
            int i = indices[0];
            if (body[i].blocks.Count != 0 || (timed &&
                (i < 2 || !body[i - 1].Calls(DurationUser) || !body[i - 2].IsLdloc() || DurationEntity?.FieldType != typeof(Entity))))
            {
                return body;
            }
            sites.Add((i, AccessTools.DeclaredMethod(typeof(MedicalReductionPatch), wrapper)));
        }
        foreach (var site in sites.OrderByDescending(s => s.Index))
        {
            var call = body[site.Index];
            var source = timed ? new CodeInstruction(body[site.Index - 2].opcode, body[site.Index - 2].operand)
                               : new CodeInstruction(OpCodes.Ldarg_2);
            source.labels.AddRange(call.labels);
            call.labels.Clear();
            call.opcode = OpCodes.Call;
            call.operand = site.Wrapper;
            body.Insert(site.Index, source);
            if (timed) { body.Insert(site.Index + 1, new CodeInstruction(OpCodes.Ldfld, DurationEntity)); }
        }
        if (timed) { timedBound = true; } else { immediateBound = true; }
        return body;
    }

    private static void ReduceAll(CharacterHealth health, Identifier group, float amount, ActionType? action, Character attacker, Entity source) =>
        Reduce(health, null, group, amount, action, attacker, source);

    private static void ReduceLimb(CharacterHealth health, Limb limb, Identifier group, float amount, ActionType? action, Character attacker, Entity source) =>
        Reduce(health, limb, group, amount, action, attacker, source);

    private static void Reduce(CharacterHealth health, Limb? limb, Identifier group, float amount, ActionType? action, Character attacker, Entity source)
    {
        var mode = CompatibilityManager.Active.Mode(CompatibilityFeature.MedicalReductions);
        var previousHealth = scopedHealth;
        var previousId = exactCondition;
        scopedHealth = null;
        try
        {
            if (mode != CompatibilityMode.Native && BindingIssue == null &&
                group.Value is "damage" or "burn" or "bleeding" &&
                source is Item item && CompatibilityManager.OwnPackage is { } own &&
                ReferenceEquals(item.Prefab.ContentPackage, own) && IsClassicMedicine(item.Prefab.Identifier))
            {
                if (mode != CompatibilityMode.Merge) { return; }
                exactCondition = group == "damage" ? "internaldamage".ToIdentifier() : group;
                scopedHealth = health;
            }
            if (limb == null) { health.ReduceAfflictionOnAllLimbs(group, amount, action, attacker); }
            else { health.ReduceAfflictionOnLimb(limb, group, amount, action, attacker); }
        }
        finally { scopedHealth = previousHealth; exactCondition = previousId; }
    }

    internal static bool IsClassicMedicine(Identifier id) => id.Value is "legacy_corrigodone" or "legacy_erythrozine"
        or "legacy_fibrinozine" or "legacy_chloromydride" or "legacy_auxiliorizine" or "legacy_medicalsyringe";

    internal static void Filter(CharacterHealth health, List<Affliction> matches)
    {
        if (!ReferenceEquals(scopedHealth, health)) { return; }
        scopedHealth = null;
        for (int i = matches.Count - 1; i >= 0; i--)
        {
            if (matches[i].Prefab.Identifier != exactCondition) { matches.RemoveAt(i); }
        }
    }
}

[HarmonyPatch]
internal static class ExactReductionPatch
{
    private static MethodInfo? TargetMethod() => AccessTools.DeclaredMethod(typeof(CharacterHealth), "ReduceMatchingAfflictions",
        new[] { typeof(float), typeof(ActionType?), typeof(Character) });
    internal static bool Available => Target != null && Matches?.FieldType == typeof(List<Affliction>);
    private static readonly MethodInfo? Target = TargetMethod();
    private static readonly FieldInfo? Matches = AccessTools.Field(typeof(CharacterHealth), "matchingAfflictions");
    private static bool Prepare() => Available;
    private static void Prefix(CharacterHealth __instance, List<Affliction> ___matchingAfflictions) =>
        MedicalReductionPatch.Filter(__instance, ___matchingAfflictions);
}
