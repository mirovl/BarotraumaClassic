using System;
using System.IO;
using Barotrauma;

namespace BarotraumaLegacyRestoration.Core;

internal static class LegacyPaths
{
    public static string ModDir { get; private set; } = string.Empty;
    public static string ContentDir => Path.Combine(ModDir, "Content");
    public static string LegacyRoot => Path.Combine(ContentDir, "Legacy");
    public static string LegacyUI => Path.Combine(LegacyRoot, "UI");
    public static string LegacyFonts => Path.Combine(LegacyRoot, "Fonts");
    public static string LegacySounds => Path.Combine(LegacyRoot, "Sounds");
    public static string LegacyMusic => Path.Combine(LegacyRoot, "Sounds", "Music");
    public static string LegacyMap => Path.Combine(LegacyRoot, "Map");
    public static string LegacyLights => Path.Combine(LegacyRoot, "Lights");
    public static string LegacyParticles => Path.Combine(LegacyRoot, "Particles");
    public static string LegacyCharacters => Path.Combine(LegacyRoot, "Characters");
    public static string LegacyItems => Path.Combine(LegacyRoot, "Items");
    public static string LegacyStructures => Path.Combine(LegacyRoot, "Structures");
    public static string LegacyBackgroundSprites => Path.Combine(LegacyRoot, "BackgroundSprites");
    public static string SpriteManifestPath => Path.Combine(LegacyRoot, "sprite_manifest.xml");
    public static string SoundManifestPath => Path.Combine(LegacyRoot, "sound_manifest.xml");

    public static bool HasCollection { get; private set; }
    public static void Init(ContentPackage? package)
    {
        if (package != null && !string.IsNullOrWhiteSpace(package.Dir))
        {
            ModDir = Path.GetFullPath(package.Dir);
        }
        else
        {
            string? asmDir = Path.GetDirectoryName(typeof(LegacyPaths).Assembly.Location);
            ModDir = asmDir != null ? Path.GetFullPath(Path.Combine(asmDir, "..", "..")) : string.Empty;
        }
        HasCollection = File.Exists(SpriteManifestPath);
    }

    public static string Resolve(params string[] relativeSegments)
    {
        if (string.IsNullOrEmpty(ModDir)) { return string.Empty; }
        string current = ModDir;
        foreach (string seg in relativeSegments)
        {
            current = Path.Combine(current, seg);
        }
        return current;
    }

    public static string ResolveLegacy(string relativeUnderLegacy)
    {
        if (string.IsNullOrEmpty(relativeUnderLegacy)) { return string.Empty; }
        string normalized = relativeUnderLegacy.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        return Path.Combine(LegacyRoot, normalized);
    }

    public static bool Exists(string fullPath) => !string.IsNullOrEmpty(fullPath) && File.Exists(fullPath);

    public static void Clear()
    {
        HasCollection = false;
        ModDir = string.Empty;
    }
}
