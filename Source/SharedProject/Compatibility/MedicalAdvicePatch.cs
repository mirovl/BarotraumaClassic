using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using Barotrauma;
using HarmonyLib;

namespace BarotraumaLegacyRestoration.Compatibility;

// The stock AI and medical interface cache advice by both condition and family. Expose a filtered view
// without writing to that cache. Reloading prefabs, reversing the policy or unloading the plugin is reversible.
[HarmonyPatch(typeof(AfflictionPrefab), nameof(AfflictionPrefab.TreatmentSuitabilities), MethodType.Getter)]
internal static class MedicalAdvicePatch
{
    private sealed record View(ImmutableDictionary<Identifier, float> Original, CompatibilityPlan Plan,
        ImmutableDictionary<Identifier, float> Filtered);
    private static readonly ConditionalWeakTable<AfflictionPrefab, View> Views = new();

    private static void Postfix(AfflictionPrefab __instance, ref ImmutableDictionary<Identifier, float> __result)
    {
        var plan = CompatibilityManager.Active;
        var mode = plan.Mode(CompatibilityFeature.MedicalReductions);
        if (mode == CompatibilityMode.Native || __result.Count == 0 || MedicalReductionPatch.BindingIssue != null ||
            __instance.AfflictionType.Value is not ("damage" or "burn" or "bleeding")) { return; }
        var exact = __instance.AfflictionType == "damage" ? "internaldamage".ToIdentifier() : __instance.AfflictionType;
        if (mode == CompatibilityMode.Merge && __instance.Identifier == exact) { return; }
        if (Views.TryGetValue(__instance, out var saved) && ReferenceEquals(saved.Plan, plan) && ReferenceEquals(saved.Original, __result))
        {
            __result = saved.Filtered;
            return;
        }

        var original = __result;
        var own = CompatibilityManager.OwnPackage;
        var filtered = original.RemoveRange(original.Keys.Where(id => MedicalReductionPatch.IsClassicMedicine(id) &&
            own != null && ItemPrefab.Prefabs.TryGet(id, out var item) && ReferenceEquals(item.ContentPackage, own)));
        Views.AddOrUpdate(__instance, new View(original, plan, filtered));
        __result = filtered;
    }
}

[HarmonyPatch(typeof(AfflictionPrefab), nameof(AfflictionPrefab.HasTreatments), MethodType.Getter)]
internal static class MedicalAdviceAvailabilityPatch
{
    private static void Postfix(AfflictionPrefab __instance, ref bool __result)
    {
        if (__result && CompatibilityManager.Active.Mode(CompatibilityFeature.MedicalReductions) != CompatibilityMode.Native &&
            __instance.AfflictionType.Value is "damage" or "burn" or "bleeding")
        {
            __result = __instance.TreatmentSuitabilities.Values.Any(score => score > 0);
        }
    }
}
