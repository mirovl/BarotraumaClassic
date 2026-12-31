using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using BarotraumaLegacyRestoration.Configuration;
using BarotraumaLegacyRestoration.Core;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace BarotraumaLegacyRestoration.Rendering;

[HarmonyPatch(typeof(Limb), "CalculateDrawParameters")]
internal static class WearableAlignment
{
    private readonly record struct Anchor(Vector2 Position, float Scale);
    private static Dictionary<Rectangle, Anchor> gear = new();
    private static readonly Anchor[,] faces = new Anchor[2,8];

    private sealed record Source(bool Gear, bool Female, bool Male);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ContentPath, Source> Paths = new();

    private static Source Classify(ContentPath path)
    {
        var native = Path.GetFullPath("Content");
        string full = Path.GetFullPath(path.Value);
        bool Is(string relative) => string.Equals(full, Path.Combine(native, relative), StringComparison.OrdinalIgnoreCase);
        return new Source(Is(Path.Combine("Items","Jobgear","headgears.png")),
            Is(Path.Combine("Characters","Human","Human_female_heads.png")),
            Is(Path.Combine("Characters","Human","Human_male_heads.png")));
    }

    internal static void Load()
    {
        gear = new();
        if (!LegacyPaths.HasCollection) return;
        try
        {
            var root=XDocument.Load(LegacyPaths.ResolveLegacy("worn_headgear.xml")).Root!;
            Anchor Read(XElement x) => new(new Vector2((float)x.Attribute("x")!,(float)x.Attribute("y")!), (float)x.Attribute("scale")!);
            foreach (var x in root.Elements("Head"))
            { faces[(string?)x.Attribute("sex")=="female" ? 1 : 0,(int)x.Attribute("index")!] = Read(x); }
            var entries = new Dictionary<Rectangle, Anchor>();
            foreach (var x in root.Elements("Gear"))
            {
                int[] r=((string)x.Attribute("rect")!).Split(',').Select(int.Parse).ToArray();
                entries.Add(new Rectangle(r[0],r[1],r[2],r[3]),Read(x));
            }
            gear=entries;
        }
        catch (Exception ex) { LegacyLogger.Warning($"Worn headgear alignment unavailable: {ex.Message}"); }
    }

    private static void Postfix(Limb __instance, WearableSprite wearable,
        ref (Color FinalColor, Vector2 Origin, float Rotation, float Scale, float Depth) __result)
    {
        if (__instance.type != LimbType.Head || !LegacyConfig.LegacySprites || gear.Count == 0 ||
            wearable.WearableComponent?.Item.Prefab.ContentPackage != ContentPackageManager.VanillaCorePackage ||
            wearable.Sprite is not { } sprite || !gear.TryGetValue(sprite.SourceRect, out var item) ||
            sprite.FilePath is not { } wornPath || !Paths.GetValue(wornPath, Classify).Gear ||
            __instance.ActiveSprite?.FilePath is not { } headPath || __instance.character?.Info?.Head is not { } head)
        { return; }
        bool female = Paths.GetValue(headPath, Classify).Female;
        if (!female && !Paths.GetValue(headPath, Classify).Male) { return; }
        Point cell=head.SheetIndex.ToPoint();
        if ((uint)cell.X>=4 || (uint)cell.Y>=4) { return; }
        var face=faces[female ? 1 : 0,(cell.Y*4+cell.X)%8];
        if (face.Scale<=0 || item.Scale<=0) { return; }

        Vector2 origin=item.Position-face.Position*(item.Scale/face.Scale);
        if (__instance.body.Dir<0) { origin.X=sprite.SourceRect.Width-origin.X; }
        __result.Origin=origin;
        __result.Scale=__instance.Scale*__instance.TextureScale*face.Scale/item.Scale;
    }
}
