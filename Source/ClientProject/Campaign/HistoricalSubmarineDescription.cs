using System;
using System.IO;
using Barotrauma;
using BarotraumaLegacyRestoration.Core;
using HarmonyLib;

namespace BarotraumaLegacyRestoration.Campaign;

// The native key includes the whole display name, including spaces and "(Legacy)".
// TextPack uses XML element names as literal keys. Resolve only Classic's own catalogue files.
[HarmonyPatch(typeof(SubmarineInfo), nameof(SubmarineInfo.Description), MethodType.Getter)]
internal static class HistoricalSubmarineDescription
{
    private static void Postfix(SubmarineInfo __instance, ref LocalizedString __result)
    {
        string? stem = __instance.Name switch
        {
            "Vellamo (Legacy)" => "Vellamo",
            "Aegir Mark III (Legacy)" => "AegirMarkIII",
            "Nehalennia (Legacy)" => "Nehalennia",
            "The Blind Carp (Legacy)" => "TheBlindCarp",
            "The Nibbler (Legacy)" => "TheNibbler",
            _ => null
        };
        if (stem == null || string.IsNullOrEmpty(__instance.FilePath) || string.IsNullOrEmpty(LegacyPaths.ModDir)) { return; }
        string expected = Path.Combine(LegacyPaths.ContentDir, "Submarines", "Legacy", stem + ".sub");
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (string.Equals(Path.GetFullPath(__instance.FilePath), expected, comparison))
        {
            __result = TextManager.Get("legacyrestoration.shipdescription." + stem.ToLowerInvariant()).Fallback(__result);
        }
    }
}
