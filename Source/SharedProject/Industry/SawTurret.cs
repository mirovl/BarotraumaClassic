using Barotrauma.Items.Components;
using HarmonyLib;

namespace BarotraumaLegacyRestoration.Industry;

// The periscope's native position and trigger wires still go through Turret.ReceiveSignal.
// ClassicIndustryUnit pays the motor from its linked pack. Native projectile launch stays disabled.
[HarmonyPatch(typeof(Turret),"TryLaunch")]
internal static class SawTurret
{
    static bool Prefix(Turret __instance) => !ClassicIndustryUnit.IsSaw(__instance.Item);
}
