using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

namespace LegacyAssetPipeline;

/// <summary>
/// v0.9.11.2: Direct 1:1 authentic Barotrauma Legacy inlays into exact modern atlas slots for:
/// - Inventory icons (InventoryIconAtlas.png, InventoryIconAtlas2.png) — uniform across Inventory,
///   Revolver 6-chambers, Containers, Store, Fabricator, Deconstructor, SubEditor &amp; Tooltips!
/// - Physical equipment &amp; all states (intact, damaged &lt;80%, broken 0%, aligned lit overlays):
///   CommandDevices.png, navigatorLights.png, reactor.png, oxygengenerator.png, Engines.png,
///   Pumps.png, FabricatorsAndDeconstructors.png, signalcomp.png, containers.png,
///   Turrets.png, TurretsAndDepthCharges.png, tools.png, weapons_new.png.
/// - Exact-dimension upscaled copies of the 7 OriginalLegacy light/background/creature textures
///   whose raw Legacy sizes differed from modern XML expectations (guarantees 0 dimension mismatches).
/// </summary>
internal static class LegacyAtlasInlays
{
    private static readonly Rectangle FlashlightIcon = new(704, 320, 64, 64);
    private static readonly Rectangle FlareIcon = new(640, 0, 64, 64);
    private static readonly Rectangle FuelRodIcon = new(576, 64, 64, 64);
    private static readonly Rectangle HeadsetIcon = new(256, 0, 64, 64);
    private static readonly Rectangle DivingMaskIcon = new(515, 322, 57, 62);
    private static readonly Rectangle HandcuffsIcon = new(192, 0, 64, 64);
    private static readonly Rectangle[] OriginalEdgeCells = { FlashlightIcon, FlareIcon, FuelRodIcon, HeadsetIcon, DivingMaskIcon, HandcuffsIcon };
    internal static bool UsesOriginalIconEdge(string sheet, int x, int y) =>
        sheet.Equals("Items/InventoryIconAtlas.png", StringComparison.OrdinalIgnoreCase) &&
        Array.Exists(OriginalEdgeCells, rect => rect.Contains(x, y));

    internal static readonly string[] InlaidAdaptedAtlasPaths =
    {
        "Items/Door/door.png",
        "Items/Door/hatch.png",
        "Items/Button/button.png",
        "Items/Ladder/ladder.png",
        "Items/InventoryIconAtlas.png",
        "Items/InventoryIconAtlas2.png",
        "Items/Command/CommandDevices.png",
        "Items/Command/navigatorLights.png",
        "Items/Reactor/reactor.png",
        "Items/OxygenGenerator/oxygengenerator.png",
        "Items/Engine/Engines.png",
        "Items/Pump/Pumps.png",
        "Items/Fabricators/FabricatorsAndDeconstructors.png",
        "Items/Electricity/signalcomp.png",
        "Items/Containers/containers.png",
        "Items/Weapons/Turrets.png",
        "Items/Weapons/TurretsAndDepthCharges.png",
        "Items/Tools/tools.png",
        "Items/Weapons/weapons_new.png",
        // v0.9.12: Authentic Legacy particles (bubbles, shrapnel, gibs, shockwave, sparks, spatter) & ocean/ice/seafloor/vegetation inlays
        "Particles/ParticleAtlas.png",
        "Particles/RisingBubbleSheet.png",
        "Map/Biomes/ColdCaverns/BackgroundChunks.png",
        "Map/Biomes/ColdCaverns/BackgroundElements1.png",
        "Map/Biomes/ColdCaverns/BackgroundElements2.png",
        "Map/Biomes/AphoticPlateau/LevelObjects.png",
    };

    internal static readonly (string ModernRel, string LegacyRel, string Category)[] ExactSizeLegacyRedirects =
    {
        ("Lights/light.png", "Lights/light.png", "Lighting"),
        ("Lights/lightcone.png", "Lights/lightcone.png", "Environment"),
        ("Lights/penumbra.png", "Lights/penumbra.png", "Environment"),
        ("Lights/divinghelmetlight.png", "Items/Diving/DivingSuitLight.png", "Environment"),
        ("BackgroundCreatures/bgFish1.png", "BackgroundSprites/bgFish1.png", "Environment"),
        ("Map/background.png", "Map/background.png", "Environment"),
        ("Map/background2.png", "Map/background2.png", "Environment"),
    };

    /// <summary>
    /// Ensures the 7 dimension-mismatched OriginalLegacy textures are saved at the exact modern
    /// width x height inside Content/Legacy/WorldAdapted so TextureLoader redirects NEVER cause
    /// SourceRect out-of-bounds clamping or 2x stretch on hot-load or explicit rects.
    /// Also generates Content/Legacy/Adapted/Lights/pointlight_legacy.png (1024x1024) via smooth
    /// Lanczos-3 resampling for authentic Legacy global radial falloff lighting!
    /// </summary>
    public static int GenerateExactSizeLegacyRedirects(string legacyContentDir, string modernContentDir, string legacyOutDir)
    {
        LegacyResampling.GenerateLegacyRadialLightTexture(legacyContentDir, legacyOutDir);

        int count = 0;
        string outBase = Path.Combine(legacyOutDir, "WorldAdapted");
        foreach (var (modernRel, legacyRel, _) in ExactSizeLegacyRedirects)
        {
            string modPath = Path.Combine(modernContentDir, modernRel.Replace('/', Path.DirectorySeparatorChar));
            string legPath = Path.Combine(legacyContentDir, legacyRel.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(modPath) || !File.Exists(legPath)) { continue; }

            int targetW, targetH;
            using (var modImg = Image.FromFile(modPath))
            {
                targetW = modImg.Width;
                targetH = modImg.Height;
            }

            string dstPath = Path.Combine(outBase, modernRel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(dstPath)!);

            // Use smooth Lanczos-3 zero-edge radial light for Lights/light.png too!
            if (modernRel.Equals("Lights/light.png", StringComparison.OrdinalIgnoreCase))
            {
                string radialPath = Path.Combine(legacyOutDir, "Adapted", "Lights", "pointlight_legacy.png");
                if (File.Exists(radialPath) && targetW == 1024 && targetH == 1024)
                {
                    File.Copy(radialPath, dstPath, overwrite: true);
                    count++;
                    continue;
                }
            }

            using var src = new Bitmap(legPath);
            using var dst = new Bitmap(targetW, targetH, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(dst))
            {
                g.Clear(Color.Transparent);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.SmoothingMode = SmoothingMode.HighQuality;
                using var attrs = new ImageAttributes();
                attrs.SetWrapMode(WrapMode.TileFlipXY);
                g.DrawImage(src, new Rectangle(0, 0, targetW, targetH), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel, attrs);
            }
            dst.Save(dstPath, ImageFormat.Png);
            count++;
        }
        return count;
    }

    public static void ApplyInlaysForAtlas(string relPath, Bitmap targetAtlas, string legacyContentDir)
    {
        string norm = relPath.Replace('\\', '/');
        if (norm.Equals("Items/InventoryIconAtlas.png", StringComparison.OrdinalIgnoreCase))
        {
            InlayInventoryIconAtlas(targetAtlas, legacyContentDir);
        }
        else if (norm.Equals("Items/InventoryIconAtlas2.png", StringComparison.OrdinalIgnoreCase))
        {
            InlayInventoryIconAtlas2(targetAtlas, legacyContentDir);
        }
        else if (norm.Equals("Items/Command/CommandDevices.png", StringComparison.OrdinalIgnoreCase))
        {
            InlayCommandDevices(targetAtlas, legacyContentDir);
        }
        else if (norm.Equals("Items/Command/navigatorLights.png", StringComparison.OrdinalIgnoreCase))
        {
            InlayNavigatorLights(targetAtlas);
        }
        else if (norm.Equals("Items/Reactor/reactor.png", StringComparison.OrdinalIgnoreCase))
        {
            InlayReactor(targetAtlas, legacyContentDir);
        }
        else if (norm.Equals("Items/OxygenGenerator/oxygengenerator.png", StringComparison.OrdinalIgnoreCase))
        {
            InlayOxygenGenerator(targetAtlas, legacyContentDir);
        }
        else if (norm.Equals("Items/Engine/Engines.png", StringComparison.OrdinalIgnoreCase))
        {
            InlayEngines(targetAtlas, legacyContentDir);
        }
        else if (norm.Equals("Items/Pump/Pumps.png", StringComparison.OrdinalIgnoreCase))
        {
            InlayPumps(targetAtlas, legacyContentDir);
        }
        else if (norm.Equals("Items/Fabricators/FabricatorsAndDeconstructors.png", StringComparison.OrdinalIgnoreCase))
        {
            InlayFabricators(targetAtlas, legacyContentDir);
        }
        else if (norm.Equals("Items/Electricity/signalcomp.png", StringComparison.OrdinalIgnoreCase))
        {
            InlaySignalAndPower(targetAtlas, legacyContentDir);
        }
        else if (norm.Equals("Items/Containers/containers.png", StringComparison.OrdinalIgnoreCase))
        {
            InlayContainers(targetAtlas, legacyContentDir);
        }
        else if (norm.Equals("Items/Weapons/Turrets.png", StringComparison.OrdinalIgnoreCase))
        {
            InlayTurrets(targetAtlas, legacyContentDir);
        }
        else if (norm.Equals("Items/Weapons/TurretsAndDepthCharges.png", StringComparison.OrdinalIgnoreCase))
        {
            InlayTurretsAndDepthCharges(targetAtlas, legacyContentDir);
        }
        else if (norm.Equals("Items/Tools/tools.png", StringComparison.OrdinalIgnoreCase))
        {
            InlayTools(targetAtlas, legacyContentDir);
        }
        else if (norm.Equals("Items/Weapons/weapons_new.png", StringComparison.OrdinalIgnoreCase))
        {
            InlayWeaponsNew(targetAtlas, legacyContentDir);
        }
        else if (norm.Equals("Particles/ParticleAtlas.png", StringComparison.OrdinalIgnoreCase))
        {
            InlayParticleAtlas(targetAtlas, legacyContentDir);
        }
        else if (norm.Equals("Particles/RisingBubbleSheet.png", StringComparison.OrdinalIgnoreCase))
        {
            InlayRisingBubbleSheet(targetAtlas, legacyContentDir);
        }
        else if (norm.Equals("Map/Biomes/ColdCaverns/BackgroundChunks.png", StringComparison.OrdinalIgnoreCase))
        {
            InlayColdCavernsBackgroundChunks(targetAtlas, legacyContentDir);
        }
        else if (norm.Equals("Map/Biomes/ColdCaverns/BackgroundElements1.png", StringComparison.OrdinalIgnoreCase))
        {
            InlayFullSheetLegacyBg(targetAtlas, legacyContentDir, "BackgroundSprites/ice.png", new Rectangle(0, 0, 668, 523));
        }
        else if (norm.Equals("Map/Biomes/ColdCaverns/BackgroundElements2.png", StringComparison.OrdinalIgnoreCase))
        {
            InlayFullSheetLegacyBg(targetAtlas, legacyContentDir, "BackgroundSprites/seafloor.png", new Rectangle(0, 443, 455, 1605));
        }
        else if (norm.Equals("Map/Biomes/AphoticPlateau/LevelObjects.png", StringComparison.OrdinalIgnoreCase))
        {
            InlayAphoticVegetation(targetAtlas, legacyContentDir);
        }
    }

    // =========================================================================
    // 1. INVENTORY ICON ATLASES (100% consistent across Inventory, Revolver, Store, Fabricator, SubEditor!)
    // =========================================================================
    private static void InlayInventoryIconAtlas(Bitmap atlas, string legDir)
    {
        using var g = CreateQualityGraphics(atlas);
        using var weapons = LoadIfExists(legDir, "Items/Weapons/weapons.png");
        using var tools = LoadIfExists(legDir, "Items/Tools/tools.png");
        using var sig = LoadIfExists(legDir, "Items/Electricity/signalcomp.png");
        using var ext = LoadIfExists(legDir, "Items/Tools/extinguisher.png");
        using var fuel = LoadIfExists(legDir, "Items/Reactor/fuelrod.png");
        using var hs = LoadIfExists(legDir, "Items/Jobgear/headset.png");
        using var idc = LoadIfExists(legDir, "Items/idcard.png");
        using var dmask = LoadIfExists(legDir, "Items/Diving/DivingMask.png");
        using var sec = LoadIfExists(legDir, "Items/Jobgear/securitygear.png");
        using var clown = LoadIfExists(legDir, "Items/Jobgear/clownshirt.png");

        // Firearms, melee, explosives, shells (note: revolverround 704,384,64,64 stays crisp Legacy-graded 64x64 brass cartridge!)
        InlayIcon(g, weapons, new(26, 97, 25, 19), new(128, 64, 64, 64), angleDeg: 0f);                                // revolver
        InlayIcon(g, weapons, new(62, 97, 44, 24), new(0, 64, 64, 64), angleDeg: 0f);                                  // syringegun
        InlayIcon(g, weapons, new(21, 0, 77, 22), new(770, 0, 58, 64), angleDeg: -35f);                                // stunbaton
        InlayIcon(g, weapons, new(98, 0, 11, 24), new(384, 0, 64, 64), angleDeg: 0f);                                  // stungrenade
        InlayIcon(g, weapons, new(98, 0, 11, 24), new(68, 320, 56, 64), angleDeg: 0f, rM: 1.25f, gM: 0.78f, bM: 0.58f);// incendiumgrenade
        InlayIcon(g, weapons, new(0, 50, 65, 7), new(320, 968, 55, 55), angleDeg: -40f);                               // spear
        InlayIcon(g, weapons, new(0, 97, 24, 8), new(768, 64, 64, 64), angleDeg: -12f);                                // c4block
        InlayIcon(g, weapons, new(0, 97, 24, 8), new(832, 64, 64, 64), angleDeg: -12f, rM: 1.08f, gM: 0.88f, bM: 0.72f);// compoundn
        InlayIcon(g, weapons, new(0, 97, 24, 8), new(960, 69, 64, 56), angleDeg: -12f, rM: 1.22f, gM: 0.72f, bM: 0.55f);// ic4block
        InlayIcon(g, weapons, new(0, 107, 14, 12), new(704, 64, 64, 64), angleDeg: 0f);                                // detonator
        InlayIcon(g, weapons, new(0, 58, 88, 20), new(64, 128, 64, 64), angleDeg: -35f);                               // railgunshell
        InlayIcon(g, weapons, new(0, 77, 88, 20), new(0, 128, 64, 64), angleDeg: -35f);                                // nuclearshell
        InlayIcon(g, weapons, new(0, 0, 20, 9), new(832, 0, 64, 64), angleDeg: -15f);                                  // batterycell
        InlayIcon(g, weapons, new(0, 0, 20, 9), new(514, 832, 62, 64), angleDeg: -15f, rM: 0.85f, gM: 1.15f, bM: 1.25f);// fulguriumbatterycell

        // Tools, tanks, rods, handheld gear
        InlayIcon(g, tools, new(0, 17, 41, 17), new(64, 64, 64, 64), angleDeg: -10f);                                  // weldingtool
        InlayIcon(g, tools, new(0, 0, 41, 16), new(704, 0, 64, 64), angleDeg: -10f);                                   // plasmacutter
        InlayIcon(g, tools, new(0, 50, 26, 7), new(450, 0, 64, 64), angleDeg: -38f);                                   // wrench
        InlayIcon(g, tools, new(0, 58, 31, 6), new(512, 0, 64, 64), angleDeg: -38f);                                   // screwdriver
        InlayIcon(g, tools, new(0, 65, 64, 12), new(576, 0, 64, 64), angleDeg: -38f);                                  // crowbar
        InlayIcon(g, tools, new(42, 0, 22, 9), new(64, 0, 64, 64), angleDeg: 0f);                                      // handheldsonar
        InlayIcon(g, tools, new(0, 36, 27, 11), FlashlightIcon, angleDeg: -32f);              // flashlight
        InlayIcon(g, tools, new(0, 38, 21, 7), FlareIcon, angleDeg: -35f, rM: 1.55f, gM: 0.65f, bM: 0.60f); // flare (distinct crimson cap)
        InlayIcon(g, tools, new(39, 31, 12, 33), new(896, 0, 64, 64), angleDeg: 0f);                                   // oxygentank
        InlayIcon(g, tools, new(52, 31, 12, 33), new(960, 0, 64, 64), angleDeg: 0f);                                   // weldingfueltank
        InlayIcon(g, tools, new(0, 77, 12, 33), new(319, 901, 61, 61), angleDeg: 0f);                                  // oxygenitetank
        InlayIcon(g, ext, new(0, 0, 34, 64), new(0, 0, 64, 64), angleDeg: 0f);                                         // extinguisher
        InlayIcon(g, fuel, new(0, 0, 8, 39), FuelRodIcon, angleDeg: -22f);                  // fuelrod

        // Wearable / personal items (rimOutline keeps dark headset & diving mask crystal clear on dark Legacy slots!)
        InlayIcon(g, hs, new(0, 0, 16, 16), HeadsetIcon, angleDeg: 0f, rM: 1.25f, gM: 1.30f, bM: 1.35f); // headset
        InlayIcon(g, idc, new(0, 0, 16, 16), new(192, 64, 64, 64), angleDeg: 0f);                                      // idcard
        InlayIcon(g, dmask, new(0, 0, 37, 38), DivingMaskIcon, angleDeg: 0f, rM: 1.20f, gM: 1.24f, bM: 1.28f); // divingmask
        InlayIcon(g, sec, new(0, 63, 32, 14), HandcuffsIcon, angleDeg: 0f);                    // handcuffs
        InlayIcon(g, clown, new(32, 50, 32, 14), new(769, 385, 64, 64), angleDeg: -10f);                               // bikehorn

        // Electrical & logic components
        InlayIcon(g, sig, new(32, 16, 16, 16), new(512, 64, 64, 64), angleDeg: 0f);                                    // fpgacircuit
        InlayIcon(g, sig, new(83, 105, 44, 22), new(448, 64, 64, 64), angleDeg: 0f);                                   // wire (white base -> tints cleanly per wire color!)
        InlayIcon(g, sig, new(0, 0, 16, 16), new(65, 391, 63, 52), angleDeg: 0f);                                      // andcomponent
        InlayIcon(g, sig, new(16, 0, 16, 16), new(129, 390, 64, 53), angleDeg: 0f);                                    // orcomponent
        InlayIcon(g, sig, new(32, 0, 16, 16), new(192, 390, 64, 53), angleDeg: 0f);                                    // notcomponent
        InlayIcon(g, sig, new(17, 80, 16, 16), new(575, 837, 65, 54), angleDeg: 0f);                                   // addercomponent
        InlayIcon(g, sig, new(48, 16, 16, 16), new(512, 388, 63, 57), angleDeg: 0f);                                   // relaycomponent
        InlayIcon(g, sig, new(16, 32, 16, 8), new(576, 388, 63, 57), angleDeg: 0f);                                    // delaycomponent
        InlayIcon(g, sig, new(0, 16, 16, 16), new(448, 388, 63, 57), angleDeg: 0f);                                    // signalcheckcomponent
        InlayIcon(g, sig, new(17, 64, 16, 16), new(325, 388, 59, 55), angleDeg: 0f);                                   // oscillator
        InlayIcon(g, sig, new(0, 32, 15, 19), new(384, 388, 64, 57), angleDeg: 0f);                                    // wificomponent
        InlayIcon(g, sig, new(97, 0, 31, 24), new(768, 256, 64, 64), angleDeg: 0f);                                    // oxygendetector
        InlayIcon(g, sig, new(65, 0, 31, 24), new(896, 256, 64, 64), angleDeg: 0f);                                    // waterdetector
        InlayIcon(g, sig, new(65, 24, 31, 24), new(832, 256, 64, 64), angleDeg: 0f);                                   // motiondetector
        InlayIcon(g, sig, new(32, 32, 32, 32), new(191, 127, 64, 64), angleDeg: 0f);                                   // emergencysiren
        InlayIcon(g, sig, new(34, 64, 23, 16), new(128, 127, 64, 64), angleDeg: 0f);                                   // alarmbuzzer
    }

    private static void InlayInventoryIconAtlas2(Bitmap atlas, string legDir)
    {
        using var g = CreateQualityGraphics(atlas);
        using var suit = LoadIfExists(legDir, "Items/Diving/DivingSuit.png");
        using var btn = LoadIfExists(legDir, "Items/Button/button.png");

        // Crisp Legacy Diving Suit chest+bronze helmet emblem (NOT a skinny 1:3 vertical sliver!)
        if (suit != null)
        {
            DrawLegacyDivingSuitIcon(g, suit, new Rectangle(0, 256, 128, 128), 1.0f, 1.0f, 1.0f);          // divingsuit
            DrawLegacyDivingSuitIcon(g, suit, new Rectangle(192, 384, 128, 128), 0.86f, 0.78f, 0.68f);     // abyssdivingsuit
            DrawLegacyDivingSuitIcon(g, suit, new Rectangle(128, 704, 128, 128), 0.96f, 0.78f, 0.76f);     // combatdivingsuit
        }

        InlayIcon(g, btn, new(24, 0, 12, 16), new(448, 192, 64, 64), angleDeg: 0f);                        // switch
    }

    internal static bool IsRestoredEquipmentPage(string relativePath) =>
        relativePath is "Items/Diving/DivingSuit_Item.png" or "Items/InventoryIconAtlas2.png" or "Items/Jobgear/MiscJobGear.png";

    internal static void PlaceEquipmentWorldSprites(string relativePath, Bitmap atlas, string legacyContent, string legacyOutDir)
    {
        if (relativePath == "Items/Jobgear/MiscJobGear.png")
        {
            using var clothing = new Bitmap(Path.Combine(legacyContent,"Items","Jobgear","engigear.png"));
            using var graphics = CreateQualityGraphics(atlas);
            // The same orange and blue source uniforms and variant tints as the worn limbs.
            void Fold(Rectangle cell, Rectangle sourceRect, float red, float green, float blue)
            {
                ClearSlot(graphics,cell);
                float fit = Math.Min((float)cell.Width/sourceRect.Width,(float)cell.Height/sourceRect.Height);
                var size = new Size((int)Math.Round(fit*sourceRect.Width),(int)Math.Round(fit*sourceRect.Height));
                var destination = new Rectangle(cell.X+(cell.Width-size.Width)/2,cell.Y+(cell.Height-size.Height)/2,size.Width,size.Height);
                using var crop = clothing.Clone(sourceRect,PixelFormat.Format32bppArgb);
                using var tint = CreateScaleAttributes(red,green,blue);
                graphics.DrawImage(crop,destination,0,0,crop.Width,crop.Height,GraphicsUnit.Pixel,tint);
            }
            var orange = new Rectangle(0,52,50,25);
            var blue = new Rectangle(53,50,51,25);
            Fold(new(375,293,121,64),orange,1f,1f,1f);
            Fold(new(511,293,119,57),orange,0.88f,0.86f,0.84f);
            Fold(new(513,9,117,55),blue,1f,1f,1f);
            Fold(new(637,7,121,56),blue,0.84f,0.90f,0.95f);
            return;
        }
        using var source = new Bitmap(Path.Combine(legacyContent, "Items", "Diving", "DivingSuit.png"));
        // World sprite in the original divinggear.xml. The inventory also drew this sprite.
        using var upright = source.Clone(new Rectangle(85, 0, 43, 128), PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(atlas);
        g.CompositingMode = CompositingMode.SourceCopy;
        g.InterpolationMode = InterpolationMode.HighQualityBilinear;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        void Place(Bitmap picture, Rectangle bounds, Rectangle destination)
        {
            g.FillRectangle(Brushes.Transparent, bounds);
            g.DrawImage(picture, destination, 0, 0, picture.Width, picture.Height, GraphicsUnit.Pixel);
        }
        if (relativePath == "Items/InventoryIconAtlas2.png")
        {
            Place(upright, new(0, 256, 128, 128), new(42, 256, 43, 128));
            return;
        }
        LegacyWorldAndUIGenerator.SaveRegularSuitRack(source, legacyOutDir);
        using var rack = (Bitmap)upright.Clone();
        rack.RotateFlip(RotateFlipType.Rotate180FlipNone);
        Place(rack, new(181, 0, 75, 193), new(186, 0, 65, 193));
        using var horizontal = (Bitmap)upright.Clone();
        horizontal.RotateFlip(RotateFlipType.Rotate90FlipNone);
        // The cargo crop (0,0,152,82) overlaps the loose item's crop (0,0,146,120).
        // Clear their union without touching adjacent cells; the complete suit fits in both.
        g.FillRectangle(Brushes.Transparent, new Rectangle(0, 0, 152, 82));
        Place(horizontal, new(0, 0, 146, 120), new(9, 38, 128, 43));
        Place(horizontal, new(0, 193, 230, 63), new(21, 193, 188, 63));
    }

    private static void DrawLegacyDivingSuitIcon(Graphics g, Bitmap suit, Rectangle slot, float rM, float gM, float bM)
    {
        ClearSlot(g, slot);
        // Compose iconic Legacy bronze-visor helmet (42,0,42,32) cleanly seated atop chest armor (42,27,42,43)
        Rectangle torsoDst = new(slot.X + 20, slot.Y + 48, 88, 72);
        Rectangle helmDst = new(slot.X + 26, slot.Y + 6, 76, 56);
        DrawTintedRectHD(g, suit, new Rectangle(42, 27, 42, 43), torsoDst, LegacyTextureEnhancer.EnhanceProfile.ToolsAndWeapons, rM, gM, bM);
        DrawTintedRectHD(g, suit, new Rectangle(42, 0, 42, 32), helmDst, LegacyTextureEnhancer.EnhanceProfile.ToolsAndWeapons, rM, gM, bM);
    }

    // =========================================================================
    // 2. PHYSICAL EQUIPMENT ATLASES (Intact + Damaged <80% + Broken 0% + Lit Overlays!)
    // =========================================================================
    // Stock navigation and standalone sonar share an overlapping wide source rectangle.
    // The historical hulls need distinct 64x128 faces while modern subs retain the wide layout.
    internal static void WriteHistoricalConsoleAtlas(string legacy, string output)
    {
        using var machine = new Bitmap(Path.Combine(legacy,"Items","machines.png"));
        using var atlas = new Bitmap(128,640,PixelFormat.Format32bppArgb);
        using var g = CreateQualityGraphics(atlas);
        for (int x = 0; x < 128; x += 64)
        {
            using var face = machine.Clone(new Rectangle(x,0,64,128),PixelFormat.Format32bppArgb);
            // Source DPI varies across the original files. Specify both rectangles in pixels.
            g.DrawImage(face,new Rectangle(x,0,64,128),0,0,64,128,GraphicsUnit.Pixel);
            for (int level = 1; level <= 2; level++)
            {
                float tint = level == 1 ? 0.78f : 0.46f;
                Rectangle cell = new(x,level*128,64,128);
                using var attributes = CreateScaleAttributes(tint,tint,tint);
                g.DrawImage(face,cell,0,0,64,128,GraphicsUnit.Pixel,attributes);
                DrawDamageScars(g,cell,heavy: level == 2);
            }
            // The powered screen keeps the phosphor relief of the original CRT.
            using var screenTint = CreateScaleAttributes(0.65f,0.65f,0.65f);
            g.DrawImage(face,new Rectangle(x+6,384+9,52,36),6,9,52,36,GraphicsUnit.Pixel,screenTint);
            using var indicator = new SolidBrush(Color.FromArgb(175,110,235,170));
            g.FillRectangle(indicator,x+7,512+47,3,2);
            g.FillRectangle(indicator,x+53,512+47,3,2);
        }
        atlas.Save(Path.Combine(output,"historical_consoles.png"),ImageFormat.Png);
    }

    private static void InlayCommandDevices(Bitmap atlas, string legDir)
    {
        using var mach = LoadIfExists(legDir, "Items/machines.png");
        if (mach == null) { return; }
        using var g = CreateQualityGraphics(atlas);

        // navterminal (0,0,384,304) + sonarmonitor shares top 0,0,384,212!
        // Compose authentic Legacy wide-bezel Navigation Terminal using Legacy machines.png (0,0,64,128)
        // with green radar CRT & status bay cleanly in top 212px and lower pedestal in 212..304.
        InlayConsoleThreeStates(g, mach, new Rectangle(0, 0, 64, 128),
            intact: new Rectangle(0, 0, 384, 304),
            damaged: new Rectangle(0, 320, 384, 304),
            broken: new Rectangle(0, 640, 384, 304),
            wideConsole: true);

        // shuttlenavterminal (400,0,288,240)
        InlayConsoleThreeStates(g, mach, new Rectangle(0, 0, 64, 128),
            intact: new Rectangle(400, 0, 288, 240),
            damaged: new Rectangle(400, 256, 288, 240),
            broken: new Rectangle(400, 512, 288, 240),
            wideConsole: true);

        // statusmonitor (700,0,160,128 / 700,124,160,128 / 856,0,160,128) — inset slightly so adjacent vanilla rects never clip each other!
        InlayConsoleThreeStates(g, mach, new Rectangle(64, 0, 64, 96),
            intact: new Rectangle(702, 2, 152, 120),
            damaged: new Rectangle(702, 128, 152, 120),
            broken: new Rectangle(860, 2, 154, 122),
            wideConsole: false);
    }

    private static void InlayConsoleThreeStates(
        Graphics g,
        Bitmap src,
        Rectangle srcRect,
        Rectangle intact,
        Rectangle damaged,
        Rectangle broken,
        bool wideConsole)
    {
        DrawConsoleChassis(g, src, srcRect, intact, wideConsole, damageLevel: 0);
        DrawConsoleChassis(g, src, srcRect, damaged, wideConsole, damageLevel: 1);
        DrawConsoleChassis(g, src, srcRect, broken, wideConsole, damageLevel: 2);
    }

    private static void DrawConsoleChassis(Graphics g, Bitmap src, Rectangle srcRect, Rectangle dst, bool wideConsole, int damageLevel)
    {
        ClearSlot(g, dst);
        float mult = damageLevel == 0 ? 1.0f : (damageLevel == 1 ? 0.78f : 0.46f);

        if (wideConsole)
        {
            // Dark riveted Legacy steel flank housing spanning full modern physical width so collisions/mounting match 1:1
            int flank = Math.Max(14, dst.Width / 9);
            Rectangle housing = new(dst.X + 4, dst.Y + 4, dst.Width - 8, dst.Height - 8);
            DrawRivetedHousing(g, housing, mult);

            // Center authentic Legacy tall console (machines.png) HD-upscaled with ConsoleAndCRT profile!
            int centerW = Math.Clamp((int)(dst.Height * 0.66f), dst.Width / 2, dst.Width - flank * 2);
            Rectangle centerDst = new(dst.X + (dst.Width - centerW) / 2, dst.Y + 4, centerW, dst.Height - 8);
            DrawTintedRectHD(g, src, srcRect, centerDst, LegacyTextureEnhancer.EnhanceProfile.ConsoleAndCRT, mult, mult, mult);

            // Flanking vertical conduit pipes & switch strips from Legacy machines.png bezel
            Rectangle leftWing = new(dst.X + 8, dst.Y + 14, Math.Max(8, centerDst.Left - dst.X - 12), dst.Height - 28);
            Rectangle rightWing = new(centerDst.Right + 4, dst.Y + 14, Math.Max(8, dst.Right - centerDst.Right - 12), dst.Height - 28);
            DrawConsoleSideWing(g, leftWing, mult);
            DrawConsoleSideWing(g, rightWing, mult);
        }
        else
        {
            DrawTintedRectHD(g, src, srcRect, new Rectangle(dst.X + 2, dst.Y + 2, dst.Width - 4, dst.Height - 4), LegacyTextureEnhancer.EnhanceProfile.ConsoleAndCRT, mult, mult, mult);
        }

        if (damageLevel > 0)
        {
            DrawDamageScars(g, dst, heavy: damageLevel >= 2);
        }
    }

    private static void InlayNavigatorLights(Bitmap atlas)
    {
        // Replace misaligned modern glowing display overlays on navigatorLights.png with crisp, aligned
        // Legacy green/cyan CRT phosphor glow rects matching our inlaid CommandDevices & Fabricators!
        using var g = CreateQualityGraphics(atlas);

        // navterminal steady (0,0,384,304) & blink (400,0,384,304)
        DrawAlignedConsoleLight(g, new Rectangle(0, 0, 384, 304), Color.FromArgb(145, 70, 210, 120), blinkDotOnly: false);
        DrawAlignedConsoleLight(g, new Rectangle(400, 0, 384, 304), Color.FromArgb(175, 110, 235, 170), blinkDotOnly: true);

        // shuttlenavterminal (256,320,288,240)
        DrawAlignedConsoleLight(g, new Rectangle(256, 320, 288, 240), Color.FromArgb(145, 70, 210, 120), blinkDotOnly: false);

        // statusmonitor (0,320,160,128)
        ClearSlot(g, new Rectangle(0, 320, 160, 128));
        using (var b = new SolidBrush(Color.FromArgb(140, 68, 210, 115)))
        {
            g.FillRectangle(b, 16, 332, 128, 46);
        }

        // fabricator (351,624,336,400 & 688,624,336,400), medicalfabricator (688,339,336,284), deconstructor (0,665,256,320)
        DrawAlignedMachineLight(g, new Rectangle(351, 624, 336, 400), Color.FromArgb(130, 85, 185, 235));
        DrawAlignedMachineLight(g, new Rectangle(688, 624, 336, 400), Color.FromArgb(110, 110, 210, 245));
        DrawAlignedMachineLight(g, new Rectangle(688, 339, 336, 284), Color.FromArgb(150, 75, 220, 235));
        DrawAlignedMachineLight(g, new Rectangle(0, 665, 256, 320), Color.FromArgb(120, 90, 195, 220));
    }

    private static void DrawAlignedConsoleLight(Graphics g, Rectangle slot, Color glow, bool blinkDotOnly)
    {
        ClearSlot(g, slot);
        int centerW = Math.Clamp((int)(slot.Height * 0.66f), slot.Width / 2, slot.Width - 28);
        int cx = slot.X + (slot.Width - centerW) / 2;
        using var br = new SolidBrush(glow);
        if (!blinkDotOnly)
        {
            // Legacy green CRT radar monitor at top of machines.png (0,0,64,128)
            g.FillRectangle(br, cx + (int)(centerW * 0.12f), slot.Y + (int)(slot.Height * 0.08f), (int)(centerW * 0.76f), (int)(slot.Height * 0.22f));
        }
        else
        {
            // Small blinking status LEDs right below CRT
            g.FillRectangle(br, cx + (int)(centerW * 0.18f), slot.Y + (int)(slot.Height * 0.36f), 8, 6);
            g.FillRectangle(br, cx + (int)(centerW * 0.72f), slot.Y + (int)(slot.Height * 0.36f), 8, 6);
        }
    }

    private static void DrawAlignedMachineLight(Graphics g, Rectangle slot, Color glow)
    {
        ClearSlot(g, slot);
        using var br = new SolidBrush(glow);
        int w = (int)(slot.Width * 0.42f);
        int h = (int)(slot.Height * 0.14f);
        g.FillRectangle(br, slot.X + (slot.Width - w) / 2, slot.Y + (int)(slot.Height * 0.10f), w, h);
    }

    private static void InlayReactor(Bitmap atlas, string legDir)
    {
        using var leg = LoadIfExists(legDir, "Items/Reactor/reactor.png");
        if (leg == null) { return; }
        using var g = CreateQualityGraphics(atlas);
        Rectangle src = new(0, 0, leg.Width, leg.Height);

        // reactor1 intact (0,0,522,336), damaged (0,338,522,336), broken (0,676,522,336) — 6px margin avoids LightSprite overlap at x=523!
        DrawMachineThreeStates(g, leg, src, new(0, 0, 522, 336), new(0, 338, 522, 336), new(0, 676, 522, 336));

        // Aligned blue & red glowing Legacy twin windows in reactor LightSprite slots (526,0,479,336 & 526,337,479,336)
        ClearSlot(g, new Rectangle(526, 0, 479, 336));
        ClearSlot(g, new Rectangle(526, 337, 479, 336));
        using (var blueGlow = new SolidBrush(Color.FromArgb(165, 70, 175, 255)))
        {
            g.FillRectangle(blueGlow, 523 + 178, 170, 54, 42);
            g.FillRectangle(blueGlow, 523 + 244, 170, 54, 42);
        }
        using (var redGlow = new SolidBrush(Color.FromArgb(185, 255, 68, 48)))
        {
            g.FillRectangle(redGlow, 523 + 178, 337 + 170, 54, 42);
            g.FillRectangle(redGlow, 523 + 244, 337 + 170, 54, 42);
        }
    }

    private static void InlayOxygenGenerator(Bitmap atlas, string legDir)
    {
        using var legO2 = LoadIfExists(legDir, "Items/OxygenGenerator/oxygengenerator.png");
        using var legVent = LoadIfExists(legDir, "Items/OxygenGenerator/vent.png");
        using var g = CreateQualityGraphics(atlas);

        if (legO2 != null)
        {
            Rectangle src = new(0, 0, legO2.Width, legO2.Height);
            DrawMachineThreeStates(g, legO2, src, new(0, 0, 416, 384), new(416, 0, 416, 384), new(0, 400, 416, 384));
        }
        if (legVent != null)
        {
            ReplaceFitExact(g, legVent, new Rectangle(0, 0, legVent.Width, legVent.Height), new Rectangle(848, 16, 143, 143), fillSlot: true);
        }
    }

    private static void InlayEngines(Bitmap atlas, string legDir)
    {
        using var leg = LoadIfExists(legDir, "Items/Engine/engine.png");
        if (leg == null) { return; }
        using var g = CreateQualityGraphics(atlas);

        Rectangle mainSrc = new(0, 0, 373, 113);
        Rectangle smallSrc = new(0, 115, 221, 70);

        // engine (0,0,659,317), damaged (1372,0,659,317), broken (3,1520,659,317)
        DrawMachineThreeStates(g, leg, mainSrc, new(0, 0, 659, 317), new(1372, 0, 659, 317), new(3, 1520, 659, 317));
        // largeengine (0,317,1613,592) — HD super-resolved intact + scarred patches!
        ClearSlot(g, new Rectangle(0, 317, 1613, 592));
        DrawTintedRectHD(g, leg, mainSrc, new Rectangle(12, 329, 1589, 568), LegacyTextureEnhancer.EnhanceProfile.HeavyMachinery, 1f, 1f, 1f);
        DrawMachineSingleState(g, leg, mainSrc, new Rectangle(749, 1557, 384, 376), damageLevel: 1, LegacyTextureEnhancer.EnhanceProfile.HeavyMachinery);
        DrawMachineSingleState(g, leg, mainSrc, new Rectangle(1187, 1490, 861, 558), damageLevel: 2, LegacyTextureEnhancer.EnhanceProfile.HeavyMachinery);
        // shuttleengine (1615,318,426,178)
        DrawMachineThreeStates(g, leg, smallSrc, new(1615, 318, 426, 178), new(1615, 501, 426, 178), new(1615, 684, 426, 178));

        // Clean aligned cyan indicator strips in Engine LightSprite slots (prevents floating modern engine headlights; height 586 avoids engine broken at y=1520!)
        DrawEngineLightSlot(g, new Rectangle(664, 0, 659, 317));
        DrawEngineLightSlot(g, new Rectangle(0, 933, 1613, 586));
        DrawEngineLightSlot(g, new Rectangle(1614, 867, 426, 178));
    }

    private static void DrawEngineLightSlot(Graphics g, Rectangle slot)
    {
        ClearSlot(g, slot);
        using var br = new SolidBrush(Color.FromArgb(135, 95, 195, 235));
        int w = Math.Max(14, slot.Width / 12);
        int h = Math.Max(10, slot.Height / 10);
        g.FillRectangle(br, slot.X + (int)(slot.Width * 0.42f), slot.Y + (int)(slot.Height * 0.42f), w, h);
    }

    private static void InlayPumps(Bitmap atlas, string legDir)
    {
        using var legBig = LoadIfExists(legDir, "Items/Pump/pump.png");
        using var legSmall = LoadIfExists(legDir, "Items/Pump/smallpump.png");
        using var g = CreateQualityGraphics(atlas);

        if (legBig != null)
        {
            Rectangle src = new(0, 0, legBig.Width, legBig.Height);
            DrawMachineThreeStates(g, legBig, src, new(0, 0, 400, 192), new(416, 0, 400, 192), new(416, 208, 400, 192));
        }
        if (legSmall != null)
        {
            Rectangle src = new(0, 0, 64, 48);
            DrawMachineThreeStates(g, legSmall, src, new(1, 264, 133, 89), new(134, 264, 133, 89), new(267, 264, 133, 89));
        }
    }

    private static void InlayFabricators(Bitmap atlas, string legDir)
    {
        using var mach = LoadIfExists(legDir, "Items/machines.png");
        if (mach == null) { return; }
        using var g = CreateQualityGraphics(atlas);

        // fabricator (0,624,336,400) -> Legacy machines.png (0,128,64,128)
        InlayConsoleThreeStates(g, mach, new Rectangle(0, 128, 64, 128),
            new(0, 624, 336, 400), new(336, 624, 336, 400), new(672, 624, 336, 400), wideConsole: true);

        // deconstructor (0,304,256,320) -> Legacy machines.png (64,128,64,128)
        InlayConsoleThreeStates(g, mach, new Rectangle(64, 128, 64, 128),
            new(0, 304, 256, 320), new(272, 304, 256, 320), new(544, 304, 256, 320), wideConsole: true);

        // medicalfabricator (0,0,336,288) -> Legacy machines.png (128,0,64,128)
        InlayConsoleThreeStates(g, mach, new Rectangle(128, 0, 64, 128),
            new(0, 0, 336, 288), new(336, 0, 336, 288), new(672, 0, 336, 288), wideConsole: true);
    }

    private static void InlaySignalAndPower(Bitmap atlas, string legDir)
    {
        using var g = CreateQualityGraphics(atlas);
        using var jb = LoadIfExists(legDir, "Items/Electricity/junctionbox.png");
        using var bat = LoadIfExists(legDir, "Items/Electricity/battery.png");
        using var scap = LoadIfExists(legDir, "Items/Electricity/supercapacitor.png");
        using var sig = LoadIfExists(legDir, "Items/Electricity/signalcomp.png");
        using var weap = LoadIfExists(legDir, "Items/Weapons/weapons.png");

        // Junction Box: ALL 3 AUTHENTIC ORIGINAL LEGACY STATES (intact, scorched, charred) — HD CabinetsAndPanels profile!
        if (jb != null)
        {
            ReplaceFitExact(g, jb, new(0, 0, 70, 84), new(264, 1, 110, 176), fillSlot: true, profile: LegacyTextureEnhancer.EnhanceProfile.CabinetsAndPanels);
            ReplaceFitExact(g, jb, new(71, 0, 70, 84), new(376, 1, 110, 176), fillSlot: true, profile: LegacyTextureEnhancer.EnhanceProfile.CabinetsAndPanels);
            ReplaceFitExact(g, jb, new(142, 0, 70, 84), new(488, 1, 110, 176), fillSlot: true, profile: LegacyTextureEnhancer.EnhanceProfile.CabinetsAndPanels);

            // Aligned junctionbox status LEDs (264,186,110,176 green power / 376,186,110,176 red overload)
            ClearSlot(g, new Rectangle(264, 186, 110, 176));
            ClearSlot(g, new Rectangle(376, 186, 110, 176));
            using (var gr = new SolidBrush(Color.FromArgb(190, 75, 225, 105)))
            {
                g.FillEllipse(gr, 264 + 84, 186 + 18, 12, 12);
            }
            using (var rd = new SolidBrush(Color.FromArgb(205, 240, 62, 50)))
            {
                g.FillEllipse(rd, 376 + 68, 186 + 18, 12, 12);
            }
        }

        // Battery, Shuttle Battery, Charging Dock (HD CabinetsAndPanels profile!)
        if (bat != null)
        {
            DrawMachineThreeStates(g, bat, new(0, 0, 58, 77), new(604, 0, 118, 159), new(722, 0, 118, 159), new(840, 0, 118, 159), LegacyTextureEnhancer.EnhanceProfile.CabinetsAndPanels);
            DrawMachineThreeStates(g, bat, new(0, 0, 58, 77), new(604, 207, 118, 124), new(722, 207, 118, 124), new(840, 207, 118, 124), LegacyTextureEnhancer.EnhanceProfile.CabinetsAndPanels);
            DrawMachineThreeStates(g, bat, new(0, 80, 58, 16), new(604, 163, 118, 32), new(722, 163, 118, 32), new(840, 163, 118, 32), LegacyTextureEnhancer.EnhanceProfile.CabinetsAndPanels);
        }

        // Supercapacitor
        if (scap != null)
        {
            DrawMachineThreeStates(g, scap, new(0, 0, scap.Width, scap.Height), new(512, 334, 154, 160), new(667, 334, 153, 160), new(822, 334, 154, 160), LegacyTextureEnhancer.EnhanceProfile.CabinetsAndPanels);
            ClearSlot(g, new Rectangle(358, 334, 153, 160));
            using var cy = new SolidBrush(Color.FromArgb(160, 85, 205, 245));
            g.FillRectangle(cy, 358 + 56, 334 + 26, 42, 14);
        }

        // Battery cells in world
        if (weap != null)
        {
            ReplaceFitExact(g, weap, new(0, 0, 20, 9), new(971, 1, 34, 21), fillSlot: false);
            ReplaceFitExact(g, weap, new(0, 0, 20, 9), new(968, 25, 37, 21), fillSlot: false, rM: 0.85f, gM: 1.15f, bM: 1.25f);
        }

        // Wall-mounted logic components, detectors, sirens, FPGA & wire
        if (sig != null)
        {
            ReplaceFitExact(g, sig, new(0, 0, 16, 16), new(0, 0, 32, 32), fillSlot: true);       // and
            ReplaceFitExact(g, sig, new(17, 80, 16, 16), new(96, 0, 32, 32), fillSlot: true);    // adder
            ReplaceFitExact(g, sig, new(16, 0, 16, 16), new(96, 32, 32, 32), fillSlot: true);    // or
            ReplaceFitExact(g, sig, new(32, 0, 16, 16), new(160, 32, 32, 32), fillSlot: true);   // not
            ReplaceFitExact(g, sig, new(48, 16, 16, 16), new(64, 128, 32, 32), fillSlot: true);  // relay
            ReplaceFitExact(g, sig, new(16, 32, 16, 8), new(96, 128, 32, 32), fillSlot: false);  // delay
            ReplaceFitExact(g, sig, new(0, 16, 16, 16), new(160, 128, 32, 32), fillSlot: true);  // signalcheck
            ReplaceFitExact(g, sig, new(17, 64, 16, 16), new(32, 160, 32, 32), fillSlot: true);  // oscillator
            ReplaceFitExact(g, sig, new(0, 32, 15, 19), new(64, 160, 32, 32), fillSlot: true);   // wifi
            ReplaceFitExact(g, sig, new(97, 0, 31, 24), new(48, 240, 48, 32), fillSlot: true);   // oxygendetector
            ReplaceFitExact(g, sig, new(65, 0, 31, 24), new(0, 240, 48, 32), fillSlot: true);    // waterdetector
            ReplaceFitExact(g, sig, new(65, 24, 31, 24), new(0, 288, 48, 48), fillSlot: true);   // motiondetector
            ReplaceFitExact(g, sig, new(32, 32, 32, 32), new(222, 72, 40, 62), fillSlot: false); // emergencysiren
            ReplaceFitExact(g, sig, new(34, 64, 23, 16), new(221, 138, 42, 57), fillSlot: false);// alarmbuzzer
            ReplaceFitExact(g, sig, new(32, 16, 16, 16), new(225, 33, 36, 36), fillSlot: true);  // fpgacircuit
            ReplaceFitExact(g, sig, new(83, 105, 44, 22), new(169, 224, 84, 32), fillSlot: false);// wire
        }
    }

    private static void InlayContainers(Bitmap atlas, string legDir)
    {
        using var g = CreateQualityGraphics(atlas);
        using var locker = LoadIfExists(legDir, "Items/Containers/locker.png");
        using var cabs = LoadIfExists(legDir, "Items/Containers/cabinets.png");
        using var crates = LoadIfExists(legDir, "Items/Containers/crates.png");

        if (locker != null)
        {
            Rectangle src = new(0, 0, locker.Width, locker.Height);
            // Full double-door locker & tall cabinets HD super-resolved with CabinetsAndPanels profile!
            ReplaceFitExact(g, locker, src, new(348, 2, 364, 373), fillSlot: true, profile: LegacyTextureEnhancer.EnhanceProfile.CabinetsAndPanels);
            ReplaceFitExact(g, locker, new(0, 0, 64, 128), new(1, 1, 175, 374), fillSlot: true, profile: LegacyTextureEnhancer.EnhanceProfile.CabinetsAndPanels);
            ReplaceFitExact(g, locker, new(0, 0, 64, 128), new(178, 1, 168, 377), fillSlot: true, profile: LegacyTextureEnhancer.EnhanceProfile.CabinetsAndPanels);
            ReplaceFitExact(g, locker, src, new(1, 380, 105, 160), fillSlot: true, rM: 0.78f, gM: 0.80f, bM: 0.84f, profile: LegacyTextureEnhancer.EnhanceProfile.CabinetsAndPanels);
        }
        if (cabs != null)
        {
            ReplaceFitExact(g, cabs, new(0, 0, 48, 64), new(815, 1, 208, 346), fillSlot: true, profile: LegacyTextureEnhancer.EnhanceProfile.CabinetsAndPanels);
            ReplaceFitExact(g, cabs, new(0, 64, 48, 64), new(889, 483, 125, 148), fillSlot: true, profile: LegacyTextureEnhancer.EnhanceProfile.CabinetsAndPanels);
            ReplaceFitExact(g, cabs, new(48, 0, 48, 128), new(889, 349, 120, 132), fillSlot: true, profile: LegacyTextureEnhancer.EnhanceProfile.CabinetsAndPanels);
        }
        if (crates != null)
        {
            ReplaceFitExact(g, crates, new(0, 0, 79, 35), new(407, 376, 152, 89), fillSlot: true, profile: LegacyTextureEnhancer.EnhanceProfile.CabinetsAndPanels);
            ReplaceFitExact(g, crates, new(81, 0, 47, 42), new(410, 466, 150, 88), fillSlot: true, profile: LegacyTextureEnhancer.EnhanceProfile.CabinetsAndPanels);
            ReplaceFitExact(g, crates, new(1, 36, 47, 42), new(562, 467, 148, 87), fillSlot: true, profile: LegacyTextureEnhancer.EnhanceProfile.CabinetsAndPanels);
        }
    }

    private static void InlayTurrets(Bitmap atlas, string legDir)
    {
        using var g = CreateQualityGraphics(atlas);
        using var rBase = LoadIfExists(legDir, "Items/Weapons/railgunbase.png");
        using var rBarrel = LoadIfExists(legDir, "Items/Weapons/railgunbarrel.png");

        if (rBase != null)
        {
            ReplaceFitExact(g, rBase, new(0, 0, rBase.Width, rBase.Height), new(4, 4, 504, 504), fillSlot: true);
        }
        if (rBarrel != null)
        {
            // Exact 2x match: Legacy railgunbarrel 125x336 -> Modern Turrets.png (512,0,250,672)!
            ReplaceFitExact(g, rBarrel, new(0, 0, rBarrel.Width, rBarrel.Height), new(512, 0, 250, 672), fillSlot: true);
        }
    }

    private static void InlayTurretsAndDepthCharges(Bitmap atlas, string legDir)
    {
        using var g = CreateQualityGraphics(atlas);
        using var rgEtc = LoadIfExists(legDir, "Items/Weapons/railgunetc.png");
        using var weapons = LoadIfExists(legDir, "Items/Weapons/weapons.png");

        if (rgEtc != null)
        {
            ReplaceFitExact(g, rgEtc, new(182, 0, 61, 97), new(2, 210, 134, 203), fillSlot: false);       // periscope
            ReplaceFitExact(g, rgEtc, new(64, 180, 47, 76), new(259, 1, 85, 149), fillSlot: true);        // depthchargetube
            ReplaceFitExact(g, rgEtc, new(0, 160, 61, 96), new(354, 2, 125, 188), fillSlot: true);        // depthchargeloader
        }
        if (weapons != null)
        {
            ReplaceFitExact(g, weapons, new(0, 58, 88, 20), new(2, 91, 215, 33), fillSlot: false);        // railgunshell
            ReplaceFitExact(g, weapons, new(0, 77, 88, 20), new(1, 131, 217, 33), fillSlot: false);       // nuclearshell
        }
    }

    private static void InlayTools(Bitmap atlas, string legDir)
    {
        using var g = CreateQualityGraphics(atlas);
        using var legTools = LoadIfExists(legDir, "Items/Tools/tools.png");
        using var legExt = LoadIfExists(legDir, "Items/Tools/extinguisher.png");
        using var legFuel = LoadIfExists(legDir, "Items/Reactor/fuelrod.png");
        using var legWeap = LoadIfExists(legDir, "Items/Weapons/weapons.png");

        if (legTools != null)
        {
            const LegacyTextureEnhancer.EnhanceProfile tp = LegacyTextureEnhancer.EnhanceProfile.ToolsAndWeapons;
            ReplaceFitExact(g, legTools, new(0, 17, 41, 17), new(0, 3, 152, 88), fillSlot: false, profile: tp);        // weldingtool
            ReplaceFitExact(g, legTools, new(0, 0, 41, 16), new(0, 166, 159, 87), fillSlot: false, profile: tp);       // plasmacutter
            ReplaceFitExact(g, legTools, new(0, 58, 31, 6), new(227, 188, 64, 14), fillSlot: false, profile: tp);      // screwdriver
            ReplaceFitExact(g, legTools, new(0, 50, 26, 7), new(161, 235, 64, 20), fillSlot: false, profile: tp);      // wrench
            ReplaceFitExact(g, legTools, new(0, 65, 64, 12), new(227, 225, 130, 30), fillSlot: false, profile: tp);    // crowbar
            ReplaceFitExact(g, legTools, new(42, 0, 22, 9), new(227, 163, 48, 24), fillSlot: false, profile: tp);      // handheldsonar
            ReplaceFitExact(g, legTools, new(0, 36, 27, 11), new(293, 185, 49, 18), fillSlot: false, profile: tp);     // flashlight
            ReplaceFitExact(g, legTools, new(0, 38, 21, 7), new(227, 204, 54, 18), fillSlot: false, rM: 1.45f, gM: 0.65f, bM: 0.60f, profile: tp); // flare
            ReplaceFitExact(g, legTools, new(39, 31, 12, 33), new(410, 71, 24, 66), fillSlot: false, profile: tp);     // oxygentank
            ReplaceFitExact(g, legTools, new(52, 31, 12, 33), new(436, 71, 22, 66), fillSlot: false, profile: tp);     // weldingfueltank
            ReplaceFitExact(g, legTools, new(0, 77, 12, 33), new(486, 71, 24, 64), fillSlot: false, profile: tp);      // oxygenitetank
        }
        if (legExt != null)
        {
            ReplaceFitExact(g, legExt, new(0, 0, 34, 64), new(161, 105, 64, 128), fillSlot: false, profile: LegacyTextureEnhancer.EnhanceProfile.ToolsAndWeapons);       // extinguisher
        }
        if (legFuel != null)
        {
            ReplaceFitExact(g, legFuel, new(0, 0, 8, 39), new(410, 1, 19, 68), fillSlot: false, profile: LegacyTextureEnhancer.EnhanceProfile.ToolsAndWeapons);          // fuelrod
        }
        if (legWeap != null)
        {
            ReplaceFitExact(g, legWeap, new(62, 97, 44, 24), new(0, 93, 149, 71), fillSlot: false, profile: LegacyTextureEnhancer.EnhanceProfile.ToolsAndWeapons);       // syringegun
        }
    }

    private static void InlayWeaponsNew(Bitmap atlas, string legDir)
    {
        using var g = CreateQualityGraphics(atlas);
        using var leg = LoadIfExists(legDir, "Items/Weapons/weapons.png");
        if (leg == null) { return; }

        const LegacyTextureEnhancer.EnhanceProfile tp = LegacyTextureEnhancer.EnhanceProfile.ToolsAndWeapons;
        ReplaceFitExact(g, leg, new(26, 97, 25, 19), new(0, 418, 76, 41), fillSlot: false, profile: tp);               // revolver
        ReplaceFitExact(g, leg, new(0, 25, 98, 25), new(0, 203, 181, 39), fillSlot: false, profile: tp);               // harpoongun
        ReplaceFitExact(g, leg, new(0, 50, 65, 7), new(85, 368, 168, 11), fillSlot: false, profile: tp);               // spear
        ReplaceFitExact(g, leg, new(21, 0, 77, 22), new(0, 0, 191, 63), fillSlot: false, profile: tp);                 // stunbaton
        ReplaceFitExact(g, leg, new(98, 0, 11, 24), new(130, 312, 27, 54), fillSlot: false, profile: tp);              // stungrenade
        ReplaceFitExact(g, leg, new(98, 0, 11, 24), new(188, 312, 26, 54), fillSlot: false, rM: 1.25f, gM: 0.78f, bM: 0.58f, profile: tp); // incendiumgrenade
        ReplaceFitExact(g, leg, new(0, 97, 24, 8), new(51, 478, 48, 33), fillSlot: false, profile: tp);                // c4block
        ReplaceFitExact(g, leg, new(0, 97, 24, 8), new(101, 476, 49, 34), fillSlot: false, rM: 1.08f, gM: 0.88f, bM: 0.72f, profile: tp); // compoundn
        ReplaceFitExact(g, leg, new(0, 97, 24, 8), new(152, 477, 50, 34), fillSlot: false, rM: 1.18f, gM: 0.80f, bM: 0.65f, profile: tp); // volatilecompoundn
        ReplaceFitExact(g, leg, new(0, 97, 24, 8), new(204, 476, 50, 34), fillSlot: false, rM: 1.22f, gM: 0.72f, bM: 0.55f, profile: tp); // ic4block
        ReplaceFitExact(g, leg, new(0, 107, 14, 12), new(215, 242, 41, 21), fillSlot: false, profile: tp);             // detonator
    }

    // =========================================================================
    // 3. AUTHENTIC LEGACY PARTICLES & BIOME BACKGROUND/VEGETATION INLAYS (v0.9.12)
    // =========================================================================
    private static void InlayParticleAtlas(Bitmap atlas, string legDir)
    {
        using var g = CreateQualityGraphics(atlas);
        using var shrapnel = LoadIfExists(legDir, "Particles/shrapnel.png");
        using var bubbles = LoadIfExists(legDir, "Particles/bubbles.png");
        using var explosion = LoadIfExists(legDir, "Particles/explosion.png");
        using var spatter = LoadIfExists(legDir, "Particles/spatter.png");

        // Modern ParticleAtlas.png (0,0,256,128) shares an EXACT 1:1 grid layout with Legacy Particles/shrapnel.png:
        //   y=0..64: explosiondebris/shrapnel (32x32), y=64..96: gibs/shards, y=96..128: waterdrop/blooddrop!
        if (shrapnel != null)
        {
            ReplaceFitExact(g, shrapnel, new Rectangle(0, 0, 256, 128), new Rectangle(0, 0, 256, 128), fillSlot: true, profile: null);
        }
        // Bubbles slot (270,5,103,119) <- Legacy Particles/bubbles.png (128x128)
        if (bubbles != null)
        {
            ReplaceFitExact(g, bubbles, new Rectangle(0, 0, bubbles.Width, bubbles.Height), new Rectangle(270, 5, 103, 119), fillSlot: false, profile: null);
        }
        // Shockwave (0,256,128,128) & sparks (392,83,106,16) <- Legacy Particles/explosion.png
        if (explosion != null)
        {
            ReplaceFitExact(g, explosion, new Rectangle(0, 128, 128, 128), new Rectangle(0, 256, 128, 128), fillSlot: true, profile: null);
            ReplaceFitExact(g, explosion, new Rectangle(128, 0, 128, 64), new Rectangle(392, 83, 106, 16), fillSlot: true, profile: null);
        }
        // Splash/blood cloud slots (256,128,128,128 & 384,128,128,128) <- Legacy Particles/spatter.png
        if (spatter != null)
        {
            ReplaceFitExact(g, spatter, new Rectangle(0, 0, 128, 128), new Rectangle(256, 128, 128, 128), fillSlot: false, rM: 0.92f, gM: 0.95f, bM: 1.0f, profile: null);
            ReplaceFitExact(g, spatter, new Rectangle(128, 0, 128, 128), new Rectangle(384, 128, 128, 128), fillSlot: false, rM: 0.92f, gM: 0.95f, bM: 1.0f, profile: null);
        }
    }

    private static void InlayRisingBubbleSheet(Bitmap atlas, string legDir)
    {
        using var bubbles = LoadIfExists(legDir, "Particles/bubbles.png");
        if (bubbles == null) { return; }
        using var g = CreateQualityGraphics(atlas);
        ClearSlot(g, new Rectangle(0, 0, atlas.Width, atlas.Height));

        // 4x4 animated rising bubble sprite sheet (each cell 256x256 in 1024x1024)
        int cellW = atlas.Width / 4;
        int cellH = atlas.Height / 4;
        for (int row = 0; row < 4; row++)
        {
            for (int col = 0; col < 4; col++)
            {
                int idx = row * 4 + col;
                float t = idx / 15f; // 0..1 life progression
                int bx = col * cellW;
                int by = row * cellH;
                float scale = 0.55f + 0.35f * MathF.Sin(t * MathF.PI);
                int w = Math.Max(32, (int)(cellW * scale));
                int h = Math.Max(32, (int)(cellH * scale));
                int yOff = (int)((0.5f - t) * cellH * 0.24f);
                int xOff = (int)(MathF.Sin(t * MathF.PI * 2f) * cellW * 0.08f);
                var dst = new Rectangle(bx + (cellW - w) / 2 + xOff, by + (cellH - h) / 2 + yOff, w, h);
                DrawTintedRect(g, bubbles, new Rectangle(0, 0, bubbles.Width, bubbles.Height), dst, 0.95f, 0.98f, 1.05f);
            }
        }
    }

    private static void InlayColdCavernsBackgroundChunks(Bitmap atlas, string legDir)
    {
        using var ice = LoadIfExists(legDir, "BackgroundSprites/ice.png");
        using var floor = LoadIfExists(legDir, "BackgroundSprites/seafloor.png");
        if (ice == null && floor == null) { return; }
        using var g = CreateQualityGraphics(atlas);

        // ColdCavernsObjects.xml slices BackgroundChunks.png (2048x1024) into 3 vertical columns:
        // (0,0,683,1024), (683,0,683,1024), (1365,0,683,1024)
        if (ice != null)
        {
            ReplaceFitExact(g, ice, new Rectangle(0, 0, 668, 523), new Rectangle(24, 96, 635, 832), fillSlot: false, rM: 0.78f, gM: 0.86f, bM: 0.96f);
            ReplaceFitExact(g, ice, new Rectangle(669, 0, 335, 513), new Rectangle(707, 64, 635, 896), fillSlot: false, rM: 0.78f, gM: 0.86f, bM: 0.96f);
        }
        if (floor != null)
        {
            ReplaceFitExact(g, floor, new Rectangle(463, 1329, 525, 719), new Rectangle(1389, 80, 635, 864), fillSlot: false, rM: 0.76f, gM: 0.84f, bM: 0.94f);
        }
    }

    private static void InlayFullSheetLegacyBg(Bitmap atlas, string legDir, string legacyRel, Rectangle srcRect)
    {
        using var src = LoadIfExists(legDir, legacyRel);
        if (src == null) { return; }
        using var g = CreateQualityGraphics(atlas);
        ReplaceFitExact(g, src, srcRect, new Rectangle(24, 24, atlas.Width - 48, atlas.Height - 48), fillSlot: false, rM: 0.74f, gM: 0.84f, bM: 0.95f);
    }

    private static void InlayAphoticVegetation(Bitmap atlas, string legDir)
    {
        using var v1 = LoadIfExists(legDir, "BackgroundSprites/vegetation.png");
        using var v2 = LoadIfExists(legDir, "BackgroundSprites/vegetation2.png");
        using var v3 = LoadIfExists(legDir, "BackgroundSprites/vegetation3.png");
        using var v4 = LoadIfExists(legDir, "BackgroundSprites/vegetation4.png");
        using var v5 = LoadIfExists(legDir, "BackgroundSprites/vegetation5.png");
        using var floor = LoadIfExists(legDir, "BackgroundSprites/seafloor.png");
        using var g = CreateQualityGraphics(atlas);

        // AphoticPlateauObjects.xml maps rows 0-1 of LevelObjects.png (2048x2048) to 8 bottom-anchored 512x512 flora/vent sprites!
        void FitBottom(Bitmap? src, Rectangle srcR, Rectangle slot)
        {
            if (src == null) { return; }
            srcR = Rectangle.Intersect(srcR, new Rectangle(0, 0, src.Width, src.Height));
            if (srcR.Width <= 0 || srcR.Height <= 0) { return; }
            ClearSlot(g, slot);
            float sc = Math.Min((slot.Width - 28f) / srcR.Width, (slot.Height - 28f) / srcR.Height);
            int w = Math.Max(8, (int)MathF.Round(srcR.Width * sc));
            int h = Math.Max(8, (int)MathF.Round(srcR.Height * sc));
            var dst = new Rectangle(slot.X + (slot.Width - w) / 2, slot.Bottom - h - 10, w, h);
            DrawTintedRect(g, src, srcR, dst, 0.82f, 0.90f, 0.98f);
        }

        FitBottom(v1, new Rectangle(775, 0, 249, 849), new Rectangle(0, 0, 512, 512));
        FitBottom(v1, new Rectangle(544, 0, 228, 561), new Rectangle(512, 0, 512, 512));
        FitBottom(v2, new Rectangle(0, 0, 525, 484), new Rectangle(1024, 0, 512, 512));
        FitBottom(v2, new Rectangle(449, 500, 252, 524), new Rectangle(1536, 0, 512, 512));
        if (v3 != null) { FitBottom(v3, new Rectangle(0, 0, v3.Width, v3.Height), new Rectangle(0, 512, 512, 512)); }
        FitBottom(v4, new Rectangle(0, 0, 818, 1024), new Rectangle(512, 512, 512, 512));
        FitBottom(v5, new Rectangle(0, 0, 555, 1024), new Rectangle(1024, 512, 512, 512));
        FitBottom(floor, new Rectangle(1030, 1245, 440, 803), new Rectangle(1536, 512, 512, 512));
    }

    // =========================================================================
    // Low-Level Graphics Helpers
    // =========================================================================
    private static Graphics CreateQualityGraphics(Bitmap bmp)
    {
        var g = Graphics.FromImage(bmp);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.SmoothingMode = SmoothingMode.HighQuality;
        return g;
    }

    private static Bitmap? LoadIfExists(string legDir, string relPath)
    {
        string p = Path.Combine(legDir, relPath.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(p) ? new Bitmap(p) : null;
    }

    private static void ClearSlot(Graphics g, Rectangle slot)
    {
        g.CompositingMode = CompositingMode.SourceCopy;
        using var br = new SolidBrush(Color.Transparent);
        g.FillRectangle(br, slot);
        g.CompositingMode = CompositingMode.SourceOver;
    }

    private static void InlayIcon(
        Graphics g,
        Bitmap? src,
        Rectangle srcRect,
        Rectangle slot,
        float angleDeg,
        float rM = 1f,
        float gM = 1f,
        float bM = 1f)
    {
        if (src == null) { return; }
        srcRect = Rectangle.Intersect(srcRect, new Rectangle(0, 0, src.Width, src.Height));
        if (srcRect.Width <= 0 || srcRect.Height <= 0) { return; }

        ClearSlot(g, slot);

        // Compute rotated bounding size so diagonal tools fill the 64x64 slot crisply with 4px margin
        float pad = 5f;
        float availW = Math.Max(8f, slot.Width - pad * 2f);
        float availH = Math.Max(8f, slot.Height - pad * 2f);
        float rad = MathF.Abs(angleDeg) * (MathF.PI / 180f);
        float cos = MathF.Cos(rad);
        float sin = MathF.Sin(rad);
        float rotW = srcRect.Width * cos + srcRect.Height * sin;
        float rotH = srcRect.Width * sin + srcRect.Height * cos;
        float scale = Math.Min(availW / Math.Max(1f, rotW), availH / Math.Max(1f, rotH));
        float drawW = srcRect.Width * scale;
        float drawH = srcRect.Height * scale;

        GraphicsState state = g.Save();
        try
        {
            g.SetClip(slot);
            g.TranslateTransform(slot.X + slot.Width * 0.5f, slot.Y + slot.Height * 0.5f);
            if (MathF.Abs(angleDeg) > 0.1f)
            {
                g.RotateTransform(angleDeg);
            }

            // Crisp nearest/HD choice: tiny pixel art (<=24px) stays NearestNeighbor; larger upscaled icons use edge-directed HD remaster
            bool tinyPixelArt = Math.Max(srcRect.Width, srcRect.Height) <= 24;
            Bitmap? hdIcon = null;
            Bitmap drawBmp = src;
            Rectangle drawSrc = srcRect;
            if (!tinyPixelArt && scale >= 1.15f)
            {
                int upW = Math.Max(srcRect.Width, (int)MathF.Ceiling(drawW));
                int upH = Math.Max(srcRect.Height, (int)MathF.Ceiling(drawH));
                hdIcon = LegacyTextureDegrader.PlaceOriginal(
                    src,
                    srcRect,
                    upW,
                    upH,
                    LegacyTextureEnhancer.EnhanceProfile.ToolsAndWeapons);
                drawBmp = hdIcon;
                drawSrc = new Rectangle(0, 0, hdIcon.Width, hdIcon.Height);
            }

            try
            {
                g.InterpolationMode = tinyPixelArt ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBicubic;

                RectangleF localDst = new(-drawW * 0.5f, -drawH * 0.5f, drawW, drawH);

                using var attrs = CreateScaleAttributes(rM, gM, bM);
                g.DrawImage(drawBmp, new PointF[]
                {
                    new(localDst.Left, localDst.Top),
                    new(localDst.Right, localDst.Top),
                    new(localDst.Left, localDst.Bottom)
                }, drawSrc, GraphicsUnit.Pixel, attrs);
            }
            finally
            {
                hdIcon?.Dispose();
            }
        }
        finally
        {
            g.Restore(state);
        }
    }

    private static void ReplaceFitExact(
        Graphics g,
        Bitmap src,
        Rectangle srcRect,
        Rectangle dstRect,
        bool fillSlot,
        float rM = 1f,
        float gM = 1f,
        float bM = 1f,
        LegacyTextureEnhancer.EnhanceProfile? profile = LegacyTextureEnhancer.EnhanceProfile.HeavyMachinery)
    {
        srcRect = Rectangle.Intersect(srcRect, new Rectangle(0, 0, src.Width, src.Height));
        if (srcRect.Width <= 0 || srcRect.Height <= 0) { return; }
        ClearSlot(g, dstRect);

        Rectangle drawRect = dstRect;
        if (!fillSlot)
        {
            float sc = Math.Min((float)dstRect.Width / srcRect.Width, (float)dstRect.Height / srcRect.Height);
            int w = Math.Max(1, (int)MathF.Round(srcRect.Width * sc));
            int h = Math.Max(1, (int)MathF.Round(srcRect.Height * sc));
            drawRect = new Rectangle(dstRect.X + (dstRect.Width - w) / 2, dstRect.Y + (dstRect.Height - h) / 2, w, h);
        }

        if (profile.HasValue)
        {
            DrawTintedRectHD(g, src, srcRect, drawRect, profile.Value, rM, gM, bM);
        }
        else
        {
            DrawTintedRect(g, src, srcRect, drawRect, rM, gM, bM);
        }
    }

    private static void DrawMachineThreeStates(
        Graphics g, Bitmap src, Rectangle srcRect,
        Rectangle intact, Rectangle damaged, Rectangle broken,
        LegacyTextureEnhancer.EnhanceProfile profile = LegacyTextureEnhancer.EnhanceProfile.HeavyMachinery)
    {
        DrawMachineSingleState(g, src, srcRect, intact, damageLevel: 0, profile);
        DrawMachineSingleState(g, src, srcRect, damaged, damageLevel: 1, profile);
        DrawMachineSingleState(g, src, srcRect, broken, damageLevel: 2, profile);
    }

    private static void DrawMachineSingleState(
        Graphics g, Bitmap src, Rectangle srcRect, Rectangle dst, int damageLevel,
        LegacyTextureEnhancer.EnhanceProfile profile = LegacyTextureEnhancer.EnhanceProfile.HeavyMachinery)
    {
        ClearSlot(g, dst);
        float mult = damageLevel == 0 ? 1.0f : (damageLevel == 1 ? 0.78f : 0.45f);
        DrawTintedRectHD(g, src, srcRect, dst, profile, mult, mult, mult);
        if (damageLevel > 0)
        {
            DrawDamageScars(g, dst, heavy: damageLevel >= 2);
        }
    }

    private static void DrawRivetedHousing(Graphics g, Rectangle rect, float mult)
    {
        int b1 = (int)(32 * mult), b2 = (int)(44 * mult), b3 = (int)(16 * mult);
        using var fill = new SolidBrush(Color.FromArgb(255, b1, b1 + 4, b1 + 8));
        using var bevel = new Pen(Color.FromArgb(255, b2 + 12, b2 + 18, b2 + 24), 2f);
        using var outline = new Pen(Color.FromArgb(255, b3, b3 + 2, b3 + 4), 2f);
        g.FillRectangle(fill, rect);
        g.DrawRectangle(bevel, rect.X + 2, rect.Y + 2, Math.Max(1, rect.Width - 4), Math.Max(1, rect.Height - 4));
        g.DrawRectangle(outline, rect);
    }

    private static void DrawConsoleSideWing(Graphics g, Rectangle wing, float mult)
    {
        if (wing.Width < 8 || wing.Height < 20) { return; }
        int c = (int)(26 * mult);
        using var bg = new SolidBrush(Color.FromArgb(255, c, c + 4, c + 8));
        using var vent = new SolidBrush(Color.FromArgb(255, (int)(12 * mult), (int)(15 * mult), (int)(18 * mult)));
        using var pen = new Pen(Color.FromArgb(255, (int)(54 * mult), (int)(66 * mult), (int)(78 * mult)), 1f);
        g.FillRectangle(bg, wing);
        g.DrawRectangle(pen, wing);
        int slitStep = Math.Max(8, wing.Height / 12);
        for (int y = wing.Y + 10; y < wing.Bottom - 10; y += slitStep)
        {
            g.FillRectangle(vent, wing.X + 4, y, Math.Max(2, wing.Width - 8), Math.Max(2, slitStep / 3));
        }
    }

    /// <summary>
    /// v0.9.12.1: Organic layered soot plumes + scratched metallic stress fractures (replaces flat
    /// translucent dark ovals from v0.9.12 with crisp industrial burn marks matching Legacy junctionbox!).
    /// </summary>
    private static void DrawDamageScars(Graphics g, Rectangle dst, bool heavy)
    {
        GraphicsState st = g.Save();
        try
        {
            g.SetClip(dst);

            // Soft radial-gradient soot plumes (multi-pass offset feathered plumes, NEVER flat solid ovals!)
            void DrawSootPlume(float cx, float cy, float rx, float ry, int maxAlpha)
            {
                using var gp = new GraphicsPath();
                gp.AddEllipse(cx - rx, cy - ry, rx * 2f, ry * 2f);
                using var pgb = new PathGradientBrush(gp)
                {
                    CenterColor = Color.FromArgb(maxAlpha, 10, 12, 14),
                    SurroundColors = new[] { Color.FromArgb(0, 10, 12, 14) }
                };
                g.FillPath(pgb, gp);
            }

            DrawSootPlume(dst.X + dst.Width * 0.36f, dst.Y + dst.Height * 0.68f, dst.Width * 0.32f, dst.Height * 0.28f, heavy ? 170 : 105);
            DrawSootPlume(dst.X + dst.Width * 0.62f, dst.Y + dst.Height * 0.56f, dst.Width * 0.24f, dst.Height * 0.26f, heavy ? 150 : 80);
            if (heavy)
            {
                DrawSootPlume(dst.X + dst.Width * 0.52f, dst.Y + dst.Height * 0.30f, dst.Width * 0.30f, dst.Height * 0.28f, 165);
                DrawSootPlume(dst.X + dst.Width * 0.26f, dst.Y + dst.Height * 0.34f, dst.Width * 0.22f, dst.Height * 0.24f, 130);
            }

            // Jagged multi-segment fractures with subtle metallic highlight glint beside the dark crevice
            using var glint = new Pen(Color.FromArgb(heavy ? 95 : 70, 155, 165, 175), 1.2f);
            using var crack = new Pen(Color.FromArgb(heavy ? 230 : 185, 8, 10, 12), heavy ? 2.2f : 1.5f);

            PointF[] mainCrack =
            {
                new(dst.X + dst.Width * 0.20f, dst.Y + dst.Height * 0.24f),
                new(dst.X + dst.Width * 0.34f, dst.Y + dst.Height * 0.39f),
                new(dst.X + dst.Width * 0.47f, dst.Y + dst.Height * 0.48f),
                new(dst.X + dst.Width * 0.42f, dst.Y + dst.Height * 0.64f),
                new(dst.X + dst.Width * 0.52f, dst.Y + dst.Height * 0.80f),
            };
            for (int i = 0; i < mainCrack.Length - 1; i++)
            {
                g.DrawLine(glint, mainCrack[i].X + 1.5f, mainCrack[i].Y + 1f, mainCrack[i + 1].X + 1.5f, mainCrack[i + 1].Y + 1f);
                g.DrawLine(crack, mainCrack[i], mainCrack[i + 1]);
            }

            if (heavy)
            {
                PointF[] branch =
                {
                    new(dst.X + dst.Width * 0.76f, dst.Y + dst.Height * 0.20f),
                    new(dst.X + dst.Width * 0.63f, dst.Y + dst.Height * 0.38f),
                    new(dst.X + dst.Width * 0.55f, dst.Y + dst.Height * 0.54f),
                    new(dst.X + dst.Width * 0.68f, dst.Y + dst.Height * 0.72f),
                };
                for (int i = 0; i < branch.Length - 1; i++)
                {
                    g.DrawLine(glint, branch[i].X + 1.5f, branch[i].Y + 1f, branch[i + 1].X + 1.5f, branch[i + 1].Y + 1f);
                    g.DrawLine(crack, branch[i], branch[i + 1]);
                }
            }
        }
        finally
        {
            g.Restore(st);
        }
    }

    private static void DrawTintedRectHD(
        Graphics g,
        Bitmap src,
        Rectangle srcRect,
        Rectangle dstRect,
        LegacyTextureEnhancer.EnhanceProfile profile,
        float rM,
        float gM,
        float bM)
    {
        srcRect = Rectangle.Intersect(srcRect, new Rectangle(0, 0, src.Width, src.Height));
        if (srcRect.Width <= 0 || srcRect.Height <= 0 || dstRect.Width <= 0 || dstRect.Height <= 0) { return; }

        using Bitmap hd = LegacyTextureDegrader.PlaceOriginal(src, srcRect, dstRect.Width, dstRect.Height, profile, rM, gM, bM);
        g.DrawImage(hd, dstRect, new Rectangle(0, 0, hd.Width, hd.Height), GraphicsUnit.Pixel);
    }

    private static void DrawTintedRect(Graphics g, Bitmap src, Rectangle srcRect, Rectangle dstRect, float rM, float gM, float bM)
    {
        srcRect = Rectangle.Intersect(srcRect, new Rectangle(0, 0, src.Width, src.Height));
        if (srcRect.Width <= 0 || srcRect.Height <= 0) { return; }
        using var attrs = CreateScaleAttributes(rM, gM, bM);
        g.DrawImage(src, dstRect, srcRect.X, srcRect.Y, srcRect.Width, srcRect.Height, GraphicsUnit.Pixel, attrs);
    }

    private static ImageAttributes CreateScaleAttributes(float rM, float gM, float bM)
    {
        var attrs = new ImageAttributes();
        attrs.SetWrapMode(WrapMode.TileFlipXY);
        attrs.SetColorMatrix(new ColorMatrix(new[]
        {
            new[] { rM, 0f, 0f, 0f, 0f },
            new[] { 0f, gM, 0f, 0f, 0f },
            new[] { 0f, 0f, bM, 0f, 0f },
            new[] { 0f, 0f, 0f, 1f, 0f },
            new[] { 0f, 0f, 0f, 0f, 1f }
        }));
        return attrs;
    }
}
