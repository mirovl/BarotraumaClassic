using System.Globalization;
using Barotrauma;

namespace BarotraumaLegacyRestoration;

internal static class ClassicText
{
    internal static string Get(string tag, string fallback) =>
        TextManager.Get("legacyrestoration." + tag).Fallback(fallback).Value;

    internal static string Format(string tag, string fallback, params object?[] values) =>
        string.Format(CultureInfo.CurrentCulture, Get(tag, fallback), values);
}
