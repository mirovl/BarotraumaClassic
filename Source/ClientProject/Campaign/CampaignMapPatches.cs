using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Barotrauma;
using BarotraumaLegacyRestoration.Core;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Chart = BarotraumaLegacyRestoration.Campaign.LegacyCampaignMapManager;

namespace BarotraumaLegacyRestoration.Campaign;

// Restrict replacements to the drawing calls in Map, never patch Sprite.Draw globally.
// Native navigation, tooltip hit tests, notifications, mission scripts and radiation still run.
[HarmonyPatch(typeof(Map))]
internal static class CampaignMapPatches
{
    internal static bool NodesReady, LinksReady;
    private static bool Painting() => Chart.Painting;
    private static Vector2 Drift(Vector2 native) => Chart.Painting ? Vector2.Zero : native;

    // DrawConnection positions its icons halfway between two *trimmed* crack segments.
    // Present the complete chord for marker layout, including the native tooltip positions.
    // Only the synchronous client draw reads this scratch list. No game list is changed.
    private static readonly List<Vector2[]> axis = new() { new Vector2[2], new Vector2[2] };
    private static List<Vector2[]> MarkerAxis(LocationConnection edge)
    {
        if (!Chart.Painting) return edge.CrackSegments;
        axis[0][0] = edge.Locations[0].MapPosition;
        axis[0][1] = axis[1][0] = edge.CenterPos;
        axis[1][1] = edge.Locations[1].MapPosition;
        return axis;
    }

    private static bool Stroke(CodeInstruction c) => c.operand is MethodInfo m &&
        m.DeclaringType == typeof(Sprite) && m.Name == "Draw" && !m.IsStatic && m.ReturnType == typeof(void);

    // Keep argument evaluation and the original overload intact on the vanilla branch.
    private static IEnumerable<CodeInstruction> Guard(CodeInstruction draw, ILGenerator il)
    {
        var original = il.DefineLabel();
        var next = il.DefineLabel();
        yield return CodeInstruction.Call(typeof(CampaignMapPatches), nameof(Painting)).MoveLabelsFrom(draw);
        yield return new CodeInstruction(OpCodes.Brfalse, original);
        int count = 1 + ((MethodInfo)draw.operand).GetParameters().Length;
        for (int i=0; i<count; i++) yield return new CodeInstruction(OpCodes.Pop);
        yield return new CodeInstruction(OpCodes.Br, next);
        yield return draw.WithLabels(original);
        yield return new CodeInstruction(OpCodes.Nop).WithLabels(next);
    }

    [HarmonyPatch("Draw"), HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> Symbols(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        var code = instructions.ToList();
        var links = AccessTools.Method(typeof(Map), "DrawConnection");
        var notices = AccessTools.Method(typeof(Map), "DrawNotificationIcons");
        var noise = AccessTools.Field(typeof(Map), "drawOffsetNoise");
        int a = code.FindIndex(i=>i.Calls(links)), b = code.FindIndex(i=>i.Calls(notices));
        NodesReady = a >= 0 && b > a && code.GetRange(a,b-a).Count(Stroke)==5 &&
                     code.Count(i=>i.StoresField(noise))==1;
        if (!NodesReady) LegacyLogger.Warning("Map.Draw signature changed. Keeping native map art.");
        for (int i=0; i<code.Count; i++)
        {
            if (NodesReady && code[i].StoresField(noise))
                yield return CodeInstruction.Call(typeof(CampaignMapPatches),nameof(Drift)).MoveLabelsFrom(code[i]);
            if (NodesReady && i>a && i<b && Stroke(code[i]))
            {
                foreach (var op in Guard(code[i],generator)) yield return op;
            }
            else yield return code[i];
        }
    }

    [HarmonyPatch("DrawConnection"), HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> StrokeOnly(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        var code = instructions.ToList();
        var segments = AccessTools.Field(typeof(LocationConnection),nameof(LocationConnection.CrackSegments));
        int stroke = code.FindIndex(Stroke);
        LinksReady = stroke >= 0 && code.Take(stroke).Count(i=>i.LoadsField(segments))==7;
        if (!LinksReady) LegacyLogger.Warning("Map.DrawConnection signature changed. Keeping native map art.");
        for (int i=0; i<code.Count; i++)
        {
            if (LinksReady && i<stroke && code[i].LoadsField(segments))
                yield return CodeInstruction.Call(typeof(CampaignMapPatches),nameof(MarkerAxis)).MoveLabelsFrom(code[i]);
            else if (LinksReady && i==stroke)
            {
                foreach (var op in Guard(code[i],generator)) yield return op;
            }
            else yield return code[i];
        }
    }

    [HarmonyPatch("Draw"), HarmonyPrefix]
    private static void Start(GUICustomComponent mapContainer) => Chart.Begin(mapContainer);

    [HarmonyPatch("Draw"), HarmonyPostfix]
    private static void End() => Chart.Painting = false;

    [HarmonyPatch("DrawDecorativeHUD"), HarmonyPrefix]
    private static bool DrawDecorativeHudPrefix() => !Chart.Painting;

    [HarmonyPatch("Update"), HarmonyPrefix]
    private static void Resize(GUICustomComponent mapContainer) => Chart.Arrange(mapContainer);
}
