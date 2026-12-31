using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;

namespace BarotraumaLegacyRestoration.HUD;

// Only the raw native scope reads need arbitration. Network updates, target tracking and native GUI callbacks still run.
[HarmonyPatch]
internal static class LegacyScopeInput
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(Steering), nameof(Steering.UpdateHUDComponentSpecific));
        var sonar = typeof(Steering).Assembly.GetType("Barotrauma.Items.Components.Sonar");
        if (sonar != null) { yield return AccessTools.Method(sonar, nameof(Steering.UpdateHUDComponentSpecific)); }
    }

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var down = AccessTools.Method(typeof(PlayerInput), nameof(PlayerInput.PrimaryMouseButtonDown));
        var held = AccessTools.Method(typeof(PlayerInput), nameof(PlayerInput.PrimaryMouseButtonHeld));
        var wheel = AccessTools.PropertyGetter(typeof(PlayerInput), nameof(PlayerInput.ScrollWheelSpeed));
        foreach (var instruction in instructions)
        {
            string? method = instruction.Calls(down) ? nameof(Down) : instruction.Calls(held) ? nameof(Held)
                : instruction.Calls(wheel) ? nameof(Wheel) : null;
            if (method == null) { yield return instruction; continue; }
            yield return new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(instruction).MoveBlocksFrom(instruction);
            yield return CodeInstruction.Call(typeof(LegacyScopeInput), method);
        }
    }

    private static bool Blocked(ItemComponent c) => LegacyNavigationUI.BlocksScope(c as Steering ?? c.Item.GetComponent<Steering>());
    private static bool Down(ItemComponent c) => PlayerInput.PrimaryMouseButtonDown() && !Blocked(c);
    private static bool Held(ItemComponent c) => PlayerInput.PrimaryMouseButtonHeld() && !Blocked(c);
    private static int Wheel(ItemComponent c)
    {
        int delta = PlayerInput.ScrollWheelSpeed;
        return delta != 0 && Blocked(c) ? 0 : delta;
    }
}
