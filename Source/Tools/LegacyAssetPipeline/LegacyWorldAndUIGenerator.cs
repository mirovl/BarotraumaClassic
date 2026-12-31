using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace LegacyAssetPipeline;

/// <summary>
/// Generates v0.9.6 Legacy Restoration assets:
/// 1. Cold graphite/steel-blue adapted modern UI atlases (eliminating leftover warm khaki/mint icon buttons).
/// 2. Full 512x256 Modern-ragdoll-aligned Legacy Jobgear &amp; Diving Suit wearable atlases + Legacy headgears.png.
/// 3. Minimalist industrial airlock diving suit wall brackets + upright standing Legacy diving suit sprites.
/// </summary>
internal static class LegacyWorldAndUIGenerator
{
    private readonly record struct TintTransform(float R, float G, float B, float Contrast = 1.0f, float Brightness = 0.0f);

    private static readonly TintTransform NeutralTint = new(1.0f, 1.0f, 1.0f);

    internal static InventoryIconQuality? GenerateAll(string legacyContentDir, string modernContentDir, string legacyOutDir)
    {
        GenerateLegacyAdaptedUIAtlases(modernContentDir, legacyOutDir);
        ComposeLegacyJobgearAndDivingAtlases(legacyContentDir, modernContentDir, legacyOutDir);
        GenerateLegacyDivingSuitPlacementAssets(legacyContentDir, legacyOutDir);
        LegacyAtlasInlays.GenerateExactSizeLegacyRedirects(legacyContentDir, modernContentDir, legacyOutDir);
        return GenerateLegacyWorldAndEquipmentAtlases(legacyContentDir, modernContentDir, legacyOutDir);
    }

    internal static InventoryIconQuality? GenerateWorldAndEquipmentAtlasesOnly(string legacyContentDir, string modernContentDir, string legacyOutDir)
    {
        int exact = LegacyAtlasInlays.GenerateExactSizeLegacyRedirects(legacyContentDir, modernContentDir, legacyOutDir);
        Console.WriteLine($"Generated {exact} exact-dimension OriginalLegacy light/background/creature redirects in Content/Legacy/WorldAdapted.");
        return GenerateLegacyWorldAndEquipmentAtlases(legacyContentDir, modernContentDir, legacyOutDir);
    }

    // =========================================================================
    // 1. Cold Steel-Blue Adapted Modern UI Atlases
    // =========================================================================
    internal static readonly string[] AdaptedUIAtlasNames =
    {
        "CampaignUIAtlas2.png",
        "CampaignUIAtlas.png",
        "UIAtlasGeneral.png",
        "UIAtlasFrames.png",
        "UIAtlasDevices.png",
        "InventoryUIAtlas.png",
        "SettingsMenuAtlas.png",
        "CommandUIAtlas.png",
        "MainIconsAtlas.png",
        "StatusMonitorUI.png",
        "UIAtlasSubEditor.png",
        "WeaponUI.png",
        "MissionIcons.png",
        "MissionIcons2.png",
        "ContainerIndicators.png",
        "UIPositionIndicators.png",
        "UI_MainMenu.png",
    };

    private static void GenerateLegacyAdaptedUIAtlases(string modernContentDir, string legacyOutDir)
    {
        string uiIn = Path.Combine(modernContentDir, "UI");
        string uiOut = Path.Combine(legacyOutDir, "UI", "ModernAdapted");
        Directory.CreateDirectory(uiOut);

        int count = 0;
        foreach (string name in AdaptedUIAtlasNames)
        {
            string src = Path.Combine(uiIn, name);
            if (!File.Exists(src)) { continue; }
            using var bmp = new Bitmap(src);
            using var graded = GradeModernUIAtlasToLegacy(bmp, isSettingsAtlas: name.Equals("SettingsMenuAtlas.png", StringComparison.OrdinalIgnoreCase));
            graded.Save(Path.Combine(uiOut, name), ImageFormat.Png);
            count++;
        }

        Console.WriteLine($"Generated {count} Legacy-graded modern UI atlases in Content/Legacy/UI/ModernAdapted.");
    }

    internal static Bitmap GradeModernUIAtlasToLegacy(Bitmap source, bool isSettingsAtlas)
    {
        var dst = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(dst))
        {
            g.DrawImage(source, 0, 0, source.Width, source.Height);
        }

        var rect = new Rectangle(0, 0, dst.Width, dst.Height);
        BitmapData data = dst.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        int byteCount = Math.Abs(data.Stride) * dst.Height;
        byte[] buf = new byte[byteCount];
        Marshal.Copy(data.Scan0, buf, 0, byteCount);

        for (int i = 0; i < buf.Length; i += 4)
        {
            byte b = buf[i];
            byte g = buf[i + 1];
            byte r = buf[i + 2];
            byte a = buf[i + 3];
            if (a < 4) { continue; }

            // Preserve pure/near-white icon glyphs and crisp black borders
            int max = Math.Max(r, Math.Max(g, b));
            int min = Math.Min(r, Math.Min(g, b));
            int chroma = max - min;

            // Preserve semantic alert red (e.g. Fire Crew / Cancel danger red) and pure yellow/amber warnings
            bool isSemanticRed = r > 125 && r > g + 35 && r > b + 35;
            bool isSemanticYellow = r > 180 && g > 160 && b < 75;
            if (isSemanticRed || isSemanticYellow)
            {
                // Slightly cool/darken modern reds/yellows so they sit harmonically on dark Legacy steel
                buf[i + 2] = (byte)Math.Clamp((int)(r * 0.90f), 0, 255);
                buf[i + 1] = (byte)Math.Clamp((int)(g * 0.86f), 0, 255);
                buf[i]     = (byte)Math.Clamp((int)(b * 0.92f), 0, 255);
                continue;
            }

            // Convert warm olive/khaki/parchment/beige (r >= g > b) and modern mint/teal/sage (g >= r && g >= b)
            // into Legacy's signature cold dark graphite / steel-blue industrial palette!
            bool isWarmKhakiOrBeige = chroma >= 8 && r >= b + 8 && g >= b + 6 && r < 245;
            bool isMintOrTeal = chroma >= 10 && g >= r + 6 && (b >= r || isSettingsAtlas);

            if (isWarmKhakiOrBeige || isMintOrTeal)
            {
                float lum = (0.299f * r + 0.587f * g + 0.114f * b) / 255f;
                // Push midtones darker like Legacy's dark metallic charcoal buttons while keeping highlights legible
                float shaped = lum < 0.72f
                    ? MathF.Pow(lum, 1.24f) * 0.86f
                    : 0.62f + (lum - 0.72f) * 1.18f;
                shaped = Math.Clamp(shaped, 0f, 1f);

                int nr = Math.Clamp((int)Math.Round(shaped * 214f), 0, 255);
                int ng = Math.Clamp((int)Math.Round(shaped * 232f), 0, 255);
                int nb = Math.Clamp((int)Math.Round(shaped * 252f), 0, 255);
                buf[i + 2] = (byte)nr;
                buf[i + 1] = (byte)ng;
                buf[i]     = (byte)nb;
            }
            else if (chroma <= 12 && max > 40 && max < 225)
            {
                // Subtle cool steel tint on neutral grey bevels
                buf[i + 2] = (byte)Math.Clamp((int)(r * 0.92f), 0, 255);
                buf[i + 1] = (byte)Math.Clamp((int)(g * 0.97f), 0, 255);
                buf[i]     = (byte)Math.Clamp((int)(b * 1.05f), 0, 255);
            }
        }

        Marshal.Copy(buf, 0, data.Scan0, byteCount);
        dst.UnlockBits(data);
        return dst;
    }

    // =========================================================================
    // 2. Legacy 512x256 Jobgear, Diving Suits, and Headgears.png
    // =========================================================================
    internal static void ComposeLegacyJobgearAndDivingAtlasesOnly(string legacyContentDir, string modernContentDir, string legacyOutDir)
    {
        ComposeLegacyJobgearAndDivingAtlases(legacyContentDir, modernContentDir, legacyOutDir);
    }

    private static void ComposeLegacyJobgearAndDivingAtlases(string legacyContentDir, string modernContentDir, string legacyOutDir)
    {
        string humanDir = Path.Combine(legacyContentDir, "Characters", "Human");
        string jobDir = Path.Combine(legacyContentDir, "Items", "Jobgear");
        string divDir = Path.Combine(legacyContentDir, "Items", "Diving");

        string outJobDir = Path.Combine(legacyOutDir, "Items", "Jobgear", "ModernAtlases");
        string outDivDir = Path.Combine(legacyOutDir, "Items", "Diving", "ModernAtlases");
        Directory.CreateDirectory(outJobDir);
        Directory.CreateDirectory(outDivDir);

        string baseTorsoPath = Path.Combine(humanDir, "torso.png");
        string baseLegsPath = Path.Combine(humanDir, "legs.png");
        if (!File.Exists(baseTorsoPath) || !File.Exists(baseLegsPath)) { return; }

        using var baseTorso = new Bitmap(baseTorsoPath);
        using var baseLegs = new Bitmap(baseLegsPath);

        int composed = 0;

        // Assistant & Commoners (classic Legacy white shirt + grey trousers + muted industrial variations)
        SaveWearableAtlas(Path.Combine(outJobDir, "Assistant.png"), g => DrawBaseHumanClothing(g, baseTorso, baseLegs, NeutralTint, NeutralTint)); composed++;
        SaveWearableAtlas(Path.Combine(outJobDir, "Commoner1.png"), g => DrawBaseHumanClothing(g, baseTorso, baseLegs, new(0.84f, 0.87f, 0.90f), new(0.76f, 0.79f, 0.82f))); composed++;
        SaveWearableAtlas(Path.Combine(outJobDir, "Commoner2.png"), g => DrawBaseHumanClothing(g, baseTorso, baseLegs, new(0.70f, 0.78f, 0.86f), new(0.68f, 0.72f, 0.78f))); composed++;
        SaveWearableAtlas(Path.Combine(outJobDir, "Commoner3.png"), g => DrawBaseHumanClothing(g, baseTorso, baseLegs, new(0.74f, 0.78f, 0.74f), new(0.64f, 0.67f, 0.70f))); composed++;
        SaveWearableAtlas(Path.Combine(outJobDir, "Commoner4.png"), g => DrawBaseHumanClothing(g, baseTorso, baseLegs, new(0.62f, 0.66f, 0.72f), new(0.55f, 0.58f, 0.62f))); composed++;
        SaveWearableAtlas(Path.Combine(outJobDir, "commoner_5.png"), g => DrawBaseHumanClothing(g, baseTorso, baseLegs, new(0.78f, 0.74f, 0.70f), new(0.60f, 0.62f, 0.66f))); composed++;
        SaveWearableAtlas(Path.Combine(outJobDir, "Prisoner.png"), g => DrawBaseHumanClothing(g, baseTorso, baseLegs, new(0.95f, 0.62f, 0.34f), new(0.88f, 0.56f, 0.30f))); composed++;
        SaveWearableAtlas(Path.Combine(outJobDir, "bandit_1.png"), g => DrawBaseHumanClothing(g, baseTorso, baseLegs, new(0.45f, 0.48f, 0.52f), new(0.40f, 0.42f, 0.46f))); composed++;
        SaveWearableAtlas(Path.Combine(outJobDir, "bandit_2.png"), g => DrawBaseHumanClothing(g, baseTorso, baseLegs, new(0.54f, 0.44f, 0.44f), new(0.42f, 0.44f, 0.48f))); composed++;

        // v0.9.11 Final Head-Calibrated Legacy Proportions (anchored to original 22.5x24.25 world px Legacy head — head NEVER rescaled!):
        //   Torso (origin 216,96): Neck=(206,42), Shoulder=(206,61), Waist=(215,139); Head chin sits at y_atlas≈45, neck extends to y=54.
        //     -> Collar starts cleanly at y=44 (just below chin, tucking neck cleanly behind collar!) down to Waist+4 (y=143):
        //        50x99 atlas px (25x49.5 world px) — eliminates hunch-necked collar overlap & oversized torso vs Legacy head!
        //   Waist: Waist=(216,224) -> Hip=(214,234.5) -> 56x46 (28x23 world px, cleanly wider than 50px Torso with zero overhang!)
        //   Thigh: Hip=(38,31) -> Knee=(38,98.5) -> 48x95 (24x47.5 world px, full joint coverage!)
        //   Leg/Shin: Knee=(39,151) -> Ankle=(41,233) -> 40x105 (20x52.5 world px, full joint coverage!)
        //   Arm: Shoulder=(305,19) -> Elbow=(305,76) -> 32x74 (16x37 world px)
        //   Forearm: Elbow=(306,107) -> Wrist=(303,157) -> 24x61 (12x30.5 world px)
        //   Hand: Wrist=(299,171) -> 24x32 (12x16 world px) | Foot: Ankle=(303,234) -> 46x31 (23x15.5 world px)
        Rectangle uniTorso   = new(191, 44, 50, 103);   // y=44..147: collar cleanly below chin (y=45), coat hem covers waist joint seamlessly!
        Rectangle uniWaist   = new(193, 206, 46, 42);   // y=206..248: streamlined pelvis flush with coat & 48px thigh (zero side bulge!)
        Rectangle uniRThigh  = new(16, 17, 48, 95);     // y=17..112: +14px above Hip(31), +13.5px below Knee(98.5)!
        Rectangle uniLThigh  = new(96, 17, 48, 95);
        Rectangle uniRLeg    = new(20, 139, 40, 105);   // y=139..244: +12px above Knee(151), +11px below Ankle(233)!
        Rectangle uniLLeg    = new(100, 139, 40, 105);
        Rectangle uniRArm    = new(289, 11, 32, 74);    // y=11..85: +8px above Shoulder(19), +9px below Elbow(76)!
        Rectangle uniLArm    = new(353, 11, 32, 74);
        Rectangle uniRFore   = new(293, 98, 24, 61);    // y=98..159: +9px above Elbow(107), +2px past Wrist(157)!
        Rectangle uniLFore   = new(357, 98, 24, 61);
        Rectangle uniRHand   = new(292, 164, 24, 32);   // y=164..196: +7px above Wrist(171)!
        Rectangle uniLHand   = new(356, 164, 24, 32);
        Rectangle uniRFoot   = new(282, 219, 46, 31);   // y=219..250: overlaps Ankle(234) & rests flat on sole!
        Rectangle uniLFoot   = new(346, 219, 46, 31);

        // Captain (Legacy captainTorso.png + captainLegs.png — clean cells, zero white-shirt/grey-pants bleed,
        // tailored pelvis, trimmed shin cuff, full gold-striped sleeve in forearm, REAL Legacy hands in hand slots!)
        string capTorsoPath = Path.Combine(jobDir, "captainTorso.png");
        string capLegsPath = Path.Combine(jobDir, "captainLegs.png");
        if (File.Exists(capTorsoPath) && File.Exists(capLegsPath))
        {
            using var capTorso = new Bitmap(capTorsoPath);
            using var capLegs = new Bitmap(capLegsPath);

            void DrawCaptain(Graphics g, TintTransform tint)
            {
                // Torso: Legacy navy double-breasted captain coat (stops cleanly at waist joint)
                DrawLimbPairOrSingle(g, capTorso, new Rectangle(0, 3, 30, 58), uniTorso, null, tint);
                // Waist: rounded navy coat-hem & slate trouser pelvis (clipped cleanly to an oval pelvis, never a raw square!)
                DrawRoundedPelvis(g, capLegs, new Rectangle(54, 38, 24, 24), uniWaist, tint);
                // Thighs & Shins: slate-blue captain trousers (trim bottom shoe lump y=38..49 off shin so boot attaches cleanly!)
                DrawLimbPairOrSingle(g, capLegs, new Rectangle(52, 34, 28, 46), uniRThigh, uniLThigh, tint);
                DrawLimbPairOrSingle(g, capLegs, new Rectangle(31, 0, 21, 39), uniRLeg, uniLLeg, tint);
                // Arms & gold-striped Forearm cuffs
                DrawLimbPairOrSingle(g, capTorso, new Rectangle(30, 0, 17, 42), uniRArm, uniLArm, tint);
                DrawLimbPairOrSingle(g, capTorso, new Rectangle(47, 0, 15, 39), uniRFore, uniLFore, tint);
                // Real Legacy hands (from torso.png 49,32,13,17 — NEVER jacket sleeve cuffs!) & dress black boots
                DrawLimbPairOrSingle(g, baseTorso, new Rectangle(49, 32, 13, 17), uniRHand, uniLHand, NeutralTint);
                using var bootCrop = CropAndRotate270(baseLegs, new Rectangle(35, 53, 16, 25));
                DrawLimbPairOrSingle(g, bootCrop, new Rectangle(0, 0, bootCrop.Width, bootCrop.Height), uniRFoot, uniLFoot, NeutralTint);
            }

            SaveWearableAtlas(Path.Combine(outJobDir, "captain_1.png"), g => DrawCaptain(g, NeutralTint)); composed++;
            SaveWearableAtlas(Path.Combine(outJobDir, "captain_2.png"), g => DrawCaptain(g, new(0.82f, 0.88f, 0.96f))); composed++;
            SaveWearableAtlas(Path.Combine(outJobDir, "captain_3.png"), g => DrawCaptain(g, new(0.74f, 0.78f, 0.82f))); composed++;
            SaveWearableAtlas(Path.Combine(outJobDir, "captain_separatist_1.png"), g => DrawCaptain(g, new(0.76f, 0.72f, 0.70f))); composed++;
            SaveWearableAtlas(Path.Combine(outJobDir, "captain_separatist_2.png"), g => DrawCaptain(g, new(0.68f, 0.68f, 0.72f))); composed++;
            SaveWearableAtlas(Path.Combine(outJobDir, "captain_separatist_3.png"), g => DrawCaptain(g, new(0.72f, 0.66f, 0.64f))); composed++;
            SaveWearableAtlas(Path.Combine(outJobDir, "administrator.png"), g => DrawCaptain(g, new(0.72f, 0.76f, 0.84f))); composed++;
            SaveWearableAtlas(Path.Combine(outJobDir, "quartermaster.png"), g => DrawCaptain(g, new(0.84f, 0.82f, 0.76f))); composed++;
            SaveWearableAtlas(Path.Combine(outJobDir, "crewchief.png"), g => DrawCaptain(g, new(0.78f, 0.84f, 0.90f))); composed++;
            SaveWearableAtlas(Path.Combine(outJobDir, "VIP1.png"), g => DrawCaptain(g, new(0.88f, 0.86f, 0.80f))); composed++;
            SaveWearableAtlas(Path.Combine(outJobDir, "VIP2.png"), g => DrawCaptain(g, new(0.78f, 0.82f, 0.88f))); composed++;
            SaveWearableAtlas(Path.Combine(outJobDir, "VIP3.png"), g => DrawCaptain(g, new(0.82f, 0.76f, 0.76f))); composed++;
        }

        // Engineer & Mechanic (Legacy white shirt sleeves/hands/boots + engigear.png Orange/Blue Jumpsuit!)
        string engiPath = Path.Combine(jobDir, "engigear.png");
        if (File.Exists(engiPath))
        {
            using var engi = new Bitmap(engiPath);

            void DrawJumpsuit(Graphics g, int yOffset, TintTransform tint)
            {
                // White shirt collar visible cleanly inside sleeveless vest opening + arms/forearms/hands/boots
                DrawLimbPairOrSingle(g, baseTorso, new Rectangle(0, 12, 29, 44), new Rectangle(193, 45, 46, 92), null, NeutralTint);
                DrawLimbPairOrSingle(g, engi, new Rectangle(0, yOffset, 32, 51), uniTorso, null, tint);
                DrawLimbPairOrSingle(g, engi, new Rectangle(81, yOffset, 30, 26), uniWaist, null, tint);
                DrawLimbPairOrSingle(g, engi, new Rectangle(53, yOffset, 27, 49), uniRThigh, uniLThigh, tint);
                DrawLimbPairOrSingle(g, engi, new Rectangle(33, yOffset, 20, 51), uniRLeg, uniLLeg, tint);
                DrawLimbPairOrSingle(g, baseTorso, new Rectangle(30, 2, 17, 39), uniRArm, uniLArm, NeutralTint);
                DrawLimbPairOrSingle(g, baseTorso, new Rectangle(49, 2, 13, 30), uniRFore, uniLFore, NeutralTint);
                DrawLimbPairOrSingle(g, baseTorso, new Rectangle(49, 31, 13, 18), uniRHand, uniLHand, NeutralTint);
                using var bootCrop = CropAndRotate270(baseLegs, new Rectangle(35, 53, 16, 25));
                DrawLimbPairOrSingle(g, bootCrop, new Rectangle(0, 0, bootCrop.Width, bootCrop.Height), uniRFoot, uniLFoot, NeutralTint);
            }

            SaveWearableAtlas(Path.Combine(outJobDir, "engineer_1.png"), g => DrawJumpsuit(g, 0, NeutralTint)); composed++;
            SaveWearableAtlas(Path.Combine(outJobDir, "engineer_2.png"), g => DrawJumpsuit(g, 0, new(0.88f, 0.86f, 0.84f))); composed++;
            SaveWearableAtlas(Path.Combine(outJobDir, "engineer_separatist_1.png"), g => DrawJumpsuit(g, 0, new(0.82f, 0.78f, 0.74f))); composed++;
            SaveWearableAtlas(Path.Combine(outJobDir, "engineer_separatist_2.png"), g => DrawJumpsuit(g, 0, new(0.76f, 0.74f, 0.76f))); composed++;
            SaveWearableAtlas(Path.Combine(outJobDir, "miner.png"), g => DrawJumpsuit(g, 0, new(0.76f, 0.74f, 0.72f))); composed++;

            SaveWearableAtlas(Path.Combine(outJobDir, "mechanic_1.png"), g => DrawJumpsuit(g, 77, NeutralTint)); composed++;
            SaveWearableAtlas(Path.Combine(outJobDir, "mechanic_2.png"), g => DrawJumpsuit(g, 77, new(0.84f, 0.90f, 0.95f))); composed++;
            SaveWearableAtlas(Path.Combine(outJobDir, "mechanic_separatist_1.png"), g => DrawJumpsuit(g, 77, new(0.76f, 0.80f, 0.84f))); composed++;
            SaveWearableAtlas(Path.Combine(outJobDir, "mechanic_separatist_2.png"), g => DrawJumpsuit(g, 77, new(0.72f, 0.74f, 0.78f))); composed++;
        }

        // Doctor / Medic (Legacy doctorgear.png white lab coat with red cross + green surgical gloves + sage trousers)
        string docPath = Path.Combine(jobDir, "doctorgear.png");
        if (File.Exists(docPath))
        {
            using var doc = new Bitmap(docPath);

            void DrawDoctor(Graphics g, TintTransform tint)
            {
                DrawLimbPairOrSingle(g, doc, new Rectangle(0, 0, 31, 58), uniTorso, null, tint);
                DrawRoundedPelvis(g, doc, new Rectangle(2, 66, 20, 22), uniWaist, tint);
                DrawLimbPairOrSingle(g, doc, new Rectangle(0, 61, 24, 46), uniRThigh, uniLThigh, tint);
                // Trim black sock lump y=99..108 off sage shin so black boot attaches cleanly
                DrawLimbPairOrSingle(g, doc, new Rectangle(26, 61, 17, 38), uniRLeg, uniLLeg, tint);
                DrawLimbPairOrSingle(g, doc, new Rectangle(33, 0, 17, 40), uniRArm, uniLArm, tint);
                // White coat sleeve (51,0,15,34) in forearm + actual green surgical glove (51,33,15,14) in hand!
                DrawLimbPairOrSingle(g, doc, new Rectangle(51, 0, 15, 34), uniRFore, uniLFore, tint);
                DrawLimbPairOrSingle(g, doc, new Rectangle(51, 33, 15, 14), uniRHand, uniLHand, tint);
                using var bootCrop = CropAndRotate270(baseLegs, new Rectangle(35, 53, 16, 25));
                DrawLimbPairOrSingle(g, bootCrop, new Rectangle(0, 0, bootCrop.Width, bootCrop.Height), uniRFoot, uniLFoot, NeutralTint);
            }

            SaveWearableAtlas(Path.Combine(outJobDir, "Medic1.png"), g => DrawDoctor(g, NeutralTint)); composed++;
            SaveWearableAtlas(Path.Combine(outJobDir, "Medic2.png"), g => DrawDoctor(g, new(0.92f, 0.96f, 0.98f))); composed++;
            SaveWearableAtlas(Path.Combine(outJobDir, "Medic_separatist_01.png"), g => DrawDoctor(g, new(0.86f, 0.88f, 0.86f))); composed++;
            SaveWearableAtlas(Path.Combine(outJobDir, "Medic_separatist_02.png"), g => DrawDoctor(g, new(0.80f, 0.84f, 0.84f))); composed++;
            SaveWearableAtlas(Path.Combine(outJobDir, "MedicalOfficer.png"), g => DrawDoctor(g, new(0.86f, 0.92f, 0.96f))); composed++;
            SaveWearableAtlas(Path.Combine(outJobDir, "researcher.png"), g => DrawDoctor(g, new(0.88f, 0.90f, 0.94f))); composed++;
        }

        // Security Officer (Legacy dark charcoal tactical undershirt/pants + securitygear.png black ballistic armor vest & shoulder)
        string secPath = Path.Combine(jobDir, "securitygear.png");
        if (File.Exists(secPath))
        {
            using var sec = new Bitmap(secPath);

            void DrawSecurity(Graphics g, TintTransform baseTint, TintTransform armorTint)
            {
                DrawBaseHumanClothing(g, baseTorso, baseLegs, baseTint, baseTint);
                // Ballistic armor vest fits cleanly over head-calibrated Legacy torso (collar at y=43, zero face overlap)
                DrawLimbPairOrSingle(g, sec, new Rectangle(0, 0, 38, 58), new Rectangle(188, 43, 56, 102), null, armorTint);
                // Tactical shoulder armor pad on upper arms
                DrawLimbPairOrSingle(g, sec, new Rectangle(41, 0, 21, 21), new Rectangle(287, 10, 36, 36), new Rectangle(351, 10, 36, 36), armorTint);
            }

            SaveWearableAtlas(Path.Combine(outJobDir, "SecurityOfficer1.png"), g => DrawSecurity(g, new(0.42f, 0.46f, 0.52f), NeutralTint)); composed++;
            SaveWearableAtlas(Path.Combine(outJobDir, "SecurityOfficer2.png"), g => DrawSecurity(g, new(0.36f, 0.42f, 0.48f), new(0.92f, 0.95f, 1.0f))); composed++;
            SaveWearableAtlas(Path.Combine(outJobDir, "SecurityOfficer3.png"), g => DrawSecurity(g, new(0.48f, 0.48f, 0.50f), new(0.88f, 0.88f, 0.92f))); composed++;
            SaveWearableAtlas(Path.Combine(outJobDir, "SecurityOfficer_separatist_1.png"), g => DrawSecurity(g, new(0.46f, 0.42f, 0.42f), new(0.86f, 0.84f, 0.82f))); composed++;
            SaveWearableAtlas(Path.Combine(outJobDir, "SecurityOfficer_separatist_2.png"), g => DrawSecurity(g, new(0.40f, 0.42f, 0.40f), new(0.84f, 0.86f, 0.84f))); composed++;
            SaveWearableAtlas(Path.Combine(outJobDir, "SecurityOfficer_separatist_3.png"), g => DrawSecurity(g, new(0.44f, 0.40f, 0.44f), new(0.82f, 0.82f, 0.86f))); composed++;
            SaveWearableAtlas(Path.Combine(outJobDir, "securitypatrol.png"), g => DrawSecurity(g, new(0.38f, 0.44f, 0.52f), NeutralTint)); composed++;
            SaveWearableAtlas(Path.Combine(outJobDir, "watchman.png"), g => DrawSecurity(g, new(0.44f, 0.46f, 0.48f), new(0.84f, 0.86f, 0.90f))); composed++;
        }

        // Clown (Legacy clownshirt.png + clownpants.png)
        string clownShirtPath = Path.Combine(jobDir, "clownshirt.png");
        string clownPantsPath = Path.Combine(jobDir, "clownpants.png");
        if (File.Exists(clownShirtPath) && File.Exists(clownPantsPath))
        {
            using var cs = new Bitmap(clownShirtPath);
            using var cp = new Bitmap(clownPantsPath);

            void DrawClown(Graphics g, TintTransform tint)
            {
                DrawLimbPairOrSingle(g, cs, new Rectangle(0, 3, 30, 58), uniTorso, null, tint);
                DrawRoundedPelvis(g, cp, new Rectangle(4, 6, 30, 24), uniWaist, tint);
                DrawLimbPairOrSingle(g, cp, new Rectangle(0, 0, 38, 50), new Rectangle(15, 16, 50, 97), new Rectangle(95, 16, 50, 97), tint);
                DrawLimbPairOrSingle(g, cp, new Rectangle(37, 0, 28, 42), new Rectangle(19, 139, 42, 105), new Rectangle(99, 139, 42, 105), tint);
                DrawLimbPairOrSingle(g, cs, new Rectangle(30, 0, 17, 42), uniRArm, uniLArm, tint);
                DrawLimbPairOrSingle(g, cs, new Rectangle(47, 0, 15, 30), uniRFore, uniLFore, tint);
                // Real white clown glove (47,30,15,19) in hand!
                DrawLimbPairOrSingle(g, cs, new Rectangle(47, 30, 15, 19), uniRHand, uniLHand, tint);
                using var shoeCrop = CropAndRotate270(cp, new Rectangle(65, 41, 15, 39));
                DrawLimbPairOrSingle(g, shoeCrop, new Rectangle(0, 0, shoeCrop.Width, shoeCrop.Height), new Rectangle(277, 217, 54, 33), new Rectangle(341, 217, 54, 33), tint);
            }

            SaveWearableAtlas(Path.Combine(outJobDir, "clown.png"), g => DrawClown(g, NeutralTint)); composed++;
            SaveWearableAtlas(Path.Combine(outJobDir, "clown_rare.png"), g => DrawClown(g, new(0.86f, 0.80f, 0.94f))); composed++;
        }

        // Legacy Diving Suits (512x256 wearables aligned 1:1 to vanilla reg_DivingSuit.png limb boxes!)
        string suitPath = Path.Combine(divDir, "DivingSuit.png");
        if (File.Exists(suitPath))
        {
            using var suit = new Bitmap(suitPath);

            void DrawLegacyDivingSuitWearable(Graphics g, TintTransform tint)
            {
                // Chest armor (42,27,42,43 -> neck ring cleanly at y=42 under visor, covers Waist(139)) + hexagonal groin plate
                DrawLimbPairOrSingle(g, suit, new Rectangle(42, 27, 42, 43), new Rectangle(185, 42, 62, 104), null, tint);
                DrawLimbPairOrSingle(g, suit, new Rectangle(42, 66, 42, 31), new Rectangle(189, 202, 54, 45), null, tint);
                // Thighs & shin armor aligned to calibrated Hip(31)->Knee(98.5) and Knee(151)->Ankle(233)
                DrawLimbPairOrSingle(g, suit, new Rectangle(22, 0, 18, 44), new Rectangle(15, 16, 50, 96), new Rectangle(95, 16, 50, 96), tint);
                DrawLimbPairOrSingle(g, suit, new Rectangle(17, 47, 21, 51), new Rectangle(20, 138, 40, 106), new Rectangle(100, 138, 40, 106), tint);
                // Upper arms, armored forearms (0,78,15,32), actual 5-finger black gloves (0,108,15,20)
                DrawLimbPairOrSingle(g, suit, new Rectangle(0, 0, 19, 43), new Rectangle(287, 9, 34, 78), new Rectangle(351, 9, 34, 78), tint);
                DrawLimbPairOrSingle(g, suit, new Rectangle(0, 78, 15, 32), new Rectangle(291, 97, 26, 62), new Rectangle(355, 97, 26, 62), tint);
                DrawLimbPairOrSingle(g, suit, new Rectangle(0, 108, 15, 20), new Rectangle(291, 163, 26, 35), new Rectangle(355, 163, 26, 35), tint);
                // Heavy armored boot rotated 90 deg CCW so sole sits flat at bottom & toe points right
                using var bootCrop = CropAndRotate270(suit, new Rectangle(30, 100, 20, 25));
                DrawLimbPairOrSingle(g, bootCrop, new Rectangle(0, 0, bootCrop.Width, bootCrop.Height), new Rectangle(280, 217, 50, 34), new Rectangle(344, 217, 50, 34), tint);
            }

            SaveWearableAtlas(Path.Combine(outDivDir, "reg_DivingSuit.png"), g => DrawLegacyDivingSuitWearable(g, NeutralTint)); composed++;
            SaveWearableAtlas(Path.Combine(outDivDir, "Abyss_DivingSuit.png"), g => DrawLegacyDivingSuitWearable(g, new(0.86f, 0.78f, 0.68f, 1.08f))); composed++;
            SaveWearableAtlas(Path.Combine(outDivDir, "combat_DivingSuit.png"), g => DrawLegacyDivingSuitWearable(g, new(0.95f, 0.78f, 0.78f, 1.06f))); composed++;
            SaveWearableAtlas(Path.Combine(outDivDir, "RespawnSuit.png"), g => DrawLegacyDivingSuitWearable(g, new(1.06f, 1.02f, 0.88f))); composed++;
            SaveWearableAtlas(Path.Combine(outDivDir, "Broken_DivingSuit.png"), g => DrawLegacyDivingSuitWearable(g, new(0.76f, 0.68f, 0.64f, 0.95f))); composed++;
        }

        // Compose Legacy-patched headgears.png (512x768) preserving every modern headgear slot & LightComponent alignment
        ComposeLegacyHeadgearsAtlas(legacyContentDir, modernContentDir, Path.Combine(outJobDir, "headgears.png"));
        composed++;

        Console.WriteLine($"Composed {composed} Legacy 512x256 Jobgear, Diving Suit, and Headgear atlases.");
    }

    private static void ComposeLegacyHeadgearsAtlas(string legacyContentDir, string modernContentDir, string outPath)
    {
        string modernHeadgears = Path.Combine(modernContentDir, "Items", "Jobgear", "headgears.png");
        if (!File.Exists(modernHeadgears)) { return; }

        using var baseImg = new Bitmap(modernHeadgears);
        using var atlas = GradeModernUIAtlasToLegacy(baseImg, isSettingsAtlas: false);
        using var g = Graphics.FromImage(atlas);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.SmoothingMode = SmoothingMode.HighQuality;

        string jobDir = Path.Combine(legacyContentDir, "Items", "Jobgear");
        string divDir = Path.Combine(legacyContentDir, "Items", "Diving");

        // 1. Legacy Diving Suit Bronze-Visor Helmets into all diving suit helmet slots
        string suitPath = Path.Combine(divDir, "DivingSuit.png");
        if (File.Exists(suitPath))
        {
            using var suit = new Bitmap(suitPath);
            Rectangle legacyHelmetRect = new(42, 0, 42, 32);

            ReplaceHeadgearSlot(g, suit, legacyHelmetRect, new Rectangle(5, 4, 92, 94), NeutralTint);                       // Regular Diving Suit
            ReplaceHeadgearSlot(g, suit, legacyHelmetRect, new Rectangle(104, 4, 96, 96), new(0.74f, 0.66f, 0.62f));        // Broken Diving Suit
            ReplaceHeadgearSlot(g, suit, legacyHelmetRect, new Rectangle(326, 0, 103, 103), new(0.98f, 0.80f, 0.78f));      // Combat Diving Suit
            ReplaceHeadgearSlot(g, suit, legacyHelmetRect, new Rectangle(0, 409, 103, 103), new(0.84f, 0.78f, 0.70f));      // Abyss Diving Suit
            ReplaceHeadgearSlot(g, suit, legacyHelmetRect, new Rectangle(100, 409, 103, 103), new(1.06f, 1.02f, 0.88f));    // Respawn Diving Suit
        }

        // 2. Legacy Diving Mask (clear wider bounds so modern left strap sliver does not remain)
        string maskPath = Path.Combine(divDir, "DivingMask.png");
        if (File.Exists(maskPath))
        {
            using var mask = new Bitmap(maskPath);
            g.CompositingMode = CompositingMode.SourceCopy;
            using (var clearBrush = new SolidBrush(Color.Transparent))
            {
                g.FillRectangle(clearBrush, new Rectangle(216, 320, 82, 76));
            }
            g.CompositingMode = CompositingMode.SourceOver;
            ReplaceHeadgearSlot(g, mask, new Rectangle(0, 0, mask.Width, mask.Height), new Rectangle(226, 326, 69, 68), NeutralTint);
        }

        // 3. Legacy Captain's Cap into Captain's Cap 1, 2, 3
        string capPath = Path.Combine(jobDir, "captainhat.png");
        if (File.Exists(capPath))
        {
            using var cap = new Bitmap(capPath);
            Rectangle tightCap = FindTightBounds(cap);
            ReplaceHeadgearSlot(g, cap, tightCap, new Rectangle(12, 130, 89, 50), NeutralTint);
            ReplaceHeadgearSlot(g, cap, tightCap, new Rectangle(114, 129, 83, 48), new(0.88f, 0.92f, 0.98f));
            ReplaceHeadgearSlot(g, cap, tightCap, new Rectangle(212, 119, 90, 53), new(0.80f, 0.84f, 0.88f));
        }

        // 4. Legacy Ballistic Helmet into Ballistic Helmet 1 & 2
        string secPath = Path.Combine(jobDir, "securitygear.png");
        if (File.Exists(secPath))
        {
            using var sec = new Bitmap(secPath);
            Rectangle legacyHelm = new(39, 31, 29, 22);
            ReplaceHeadgearSlot(g, sec, legacyHelm, new Rectangle(7, 215, 85, 68), NeutralTint);
            ReplaceHeadgearSlot(g, sec, legacyHelm, new Rectangle(112, 213, 82, 94), new(0.88f, 0.92f, 0.96f));
        }

        // 5. Legacy Health Scanner HUD
        string docPath = Path.Combine(jobDir, "doctorgear.png");
        if (File.Exists(docPath))
        {
            using var doc = new Bitmap(docPath);
            ReplaceHeadgearSlot(g, doc, new Rectangle(0, 120, 20, 8), new Rectangle(115, 349, 75, 26), NeutralTint);
        }

        // 6. Legacy Clown Mask
        string clownMaskPath = Path.Combine(jobDir, "clownmask.png");
        if (File.Exists(clownMaskPath))
        {
            using var cm = new Bitmap(clownMaskPath);
            ReplaceHeadgearSlot(g, cm, FindTightBounds(cm), new Rectangle(414, 318, 89, 71), NeutralTint);
        }

        // 7. Legacy Headset
        string headsetPath = Path.Combine(jobDir, "headset.png");
        if (File.Exists(headsetPath))
        {
            using var hs = new Bitmap(headsetPath);
            ReplaceHeadgearSlot(g, hs, FindTightBounds(hs), new Rectangle(26, 317, 51, 64), NeutralTint);
        }

        atlas.Save(outPath, ImageFormat.Png);
    }

    private static void ReplaceHeadgearSlot(Graphics g, Bitmap src, Rectangle srcRect, Rectangle slotRect, TintTransform tint)
    {
        g.CompositingMode = CompositingMode.SourceCopy;
        using (var clearBrush = new SolidBrush(Color.Transparent))
        {
            g.FillRectangle(clearBrush, slotRect);
        }
        g.CompositingMode = CompositingMode.SourceOver;
        DrawTintedFit(g, src, srcRect, slotRect, tint, brightnessMult: 1.0f);
    }

    // =========================================================================
    // 3. Legacy Diving Suit Standing Sprites & Minimalist Airlock Wall Brackets
    // =========================================================================
    private static void GenerateLegacyDivingSuitPlacementAssets(string legacyContentDir, string legacyOutDir)
    {
        string suitPath = Path.Combine(legacyContentDir, "Items", "Diving", "DivingSuit.png");
        string outDivDir = Path.Combine(legacyOutDir, "Items", "Diving");
        string outContDir = Path.Combine(legacyOutDir, "Items", "Containers");
        Directory.CreateDirectory(outDivDir);
        Directory.CreateDirectory(outContDir);

        // A. Minimalist dark industrial steel wall mounting rail / floor stand (99x256, matches divingsuitlocker!)
        //    Replaces modern bulky windowed cabinet with an authentic Legacy open airlock standing bracket
        //    so Legacy diving suits stand openly upright against the wall while preserving 100% O2 refill & wiring!
        GenerateSuitWallBracket(Path.Combine(outContDir, "LegacySuitBracket.png"), wrecked: false);
        GenerateSuitWallBracket(Path.Combine(outContDir, "LegacySuitBracketWrecked.png"), wrecked: true);

        // B. Full-height upright standing Legacy Diving Suit sprites (96x224) from Legacy DivingSuit.png (85,0,43,128)
        if (File.Exists(suitPath))
        {
            using var suit = new Bitmap(suitPath);
            Rectangle standingSrc = new(85, 0, 43, 128);

            SaveRegularSuitRack(suit, legacyOutDir);
            SaveStandingSuit(Path.Combine(outDivDir, "LegacyStandingSuit_Abyss.png"), suit, standingSrc, new(0.86f, 0.78f, 0.68f, 1.08f));
            SaveStandingSuit(Path.Combine(outDivDir, "LegacyStandingSuit_Combat.png"), suit, standingSrc, new(0.96f, 0.76f, 0.76f, 1.06f));
            SaveStandingSuit(Path.Combine(outDivDir, "LegacyStandingSuit_Respawn.png"), suit, standingSrc, new(1.06f, 1.02f, 0.88f));
            SaveStandingSuit(Path.Combine(outDivDir, "LegacyStandingSuit_Broken.png"), suit, standingSrc, new(0.74f, 0.66f, 0.62f, 0.94f));
        }

        Console.WriteLine("Generated Legacy airlock diving suit wall brackets and standing diving suit sprites.");
    }

    private static void GenerateSuitWallBracket(string outPath, bool wrecked)
    {
        using var bmp = new Bitmap(99, 256, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.Transparent);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        Color steelDark = wrecked ? Color.FromArgb(245, 36, 30, 28) : Color.FromArgb(245, 28, 34, 42);
        Color steelMid = wrecked ? Color.FromArgb(250, 58, 46, 40) : Color.FromArgb(250, 48, 58, 70);
        Color steelHi = wrecked ? Color.FromArgb(230, 88, 70, 56) : Color.FromArgb(230, 84, 98, 114);
        Color outline = Color.FromArgb(255, 10, 13, 18);
        Color brass = wrecked ? Color.FromArgb(230, 96, 68, 42) : Color.FromArgb(235, 138, 114, 72);

        using var darkBrush = new SolidBrush(steelDark);
        using var midBrush = new SolidBrush(steelMid);
        using var hiBrush = new SolidBrush(steelHi);
        using var brassBrush = new SolidBrush(brass);
        using var outlinePen = new Pen(outline, 2f);
        using var hosePen = new Pen(Color.FromArgb(235, 22, 26, 32), 5f);
        using var hoseHiPen = new Pen(Color.FromArgb(140, 68, 78, 90), 1.5f);

        // 1. Slim vertical rear wall rail (center x=41..58, y=14..242) — leaves airlock wall visible around the suit!
        Rectangle spine = new(42, 16, 15, 224);
        g.FillRectangle(darkBrush, spine);
        g.FillRectangle(midBrush, new Rectangle(45, 18, 6, 220));
        g.DrawRectangle(outlinePen, spine);

        // 2. Top compact O2 recharge manifold box (x=20..79, y=10..34)
        Rectangle manifold = new(20, 10, 59, 24);
        g.FillRectangle(midBrush, manifold);
        g.FillRectangle(hiBrush, new Rectangle(22, 12, 55, 4));
        g.DrawRectangle(outlinePen, manifold);

        // Small industrial O2 pressure dial & status rivet
        g.FillEllipse(brassBrush, 27, 15, 13, 13);
        g.DrawEllipse(outlinePen, 27, 15, 13, 13);
        g.FillEllipse(new SolidBrush(wrecked ? Color.FromArgb(180, 70, 55, 45) : Color.FromArgb(220, 165, 205, 225)), 30, 18, 7, 7);

        // Mounting bolts on manifold
        foreach (int bx in new[] { 46, 56, 66 })
        {
            g.FillRectangle(darkBrush, bx, 17, 5, 10);
            g.DrawRectangle(new Pen(outline, 1f), bx, 17, 5, 10);
        }

        // 3. Slim curved O2 recharge hose tucked along left side of rail
        Point[] hosePts = wrecked
            ? new[] { new Point(28, 34), new Point(16, 68), new Point(24, 118), new Point(14, 165) }
            : new[] { new Point(28, 34), new Point(17, 58), new Point(21, 95), new Point(36, 112) };
        g.DrawCurve(hosePen, hosePts);
        g.DrawCurve(hoseHiPen, hosePts);

        // 4. Open shoulder support bar & collar clamp (x=14..85, y=54..66) — holds suit upright in open air!
        Rectangle crossbar = new(14, 54, 71, 10);
        g.FillRectangle(midBrush, crossbar);
        g.FillRectangle(hiBrush, new Rectangle(16, 55, 67, 3));
        g.DrawRectangle(outlinePen, crossbar);

        // Small retaining hooks at left/right ends
        g.FillRectangle(darkBrush, 14, 50, 7, 18);
        g.DrawRectangle(outlinePen, 14, 50, 7, 18);
        g.FillRectangle(darkBrush, 78, 50, 7, 18);
        g.DrawRectangle(outlinePen, 78, 50, 7, 18);

        // 5. Lower waist strap bracket (y=138..146)
        g.FillRectangle(darkBrush, 24, 138, 51, 8);
        g.DrawRectangle(outlinePen, 24, 138, 51, 8);

        // 6. Low heavy industrial floor base plate (x=8..91, y=236..253) — suit boots stand right on this!
        Rectangle basePlate = new(8, 236, 83, 17);
        g.FillRectangle(midBrush, basePlate);
        g.FillRectangle(hiBrush, new Rectangle(10, 238, 79, 4));
        g.FillRectangle(darkBrush, new Rectangle(12, 246, 75, 5));
        g.DrawRectangle(outlinePen, basePlate);

        // Subtle steel rivets on floor plate
        foreach (int rx in new[] { 14, 81 })
        {
            g.FillEllipse(darkBrush, rx, 241, 4, 4);
        }

        bmp.Save(outPath, ImageFormat.Png);
    }

    internal static void SaveRegularSuitRack(Bitmap source, string legacyOutDir)
    {
        // The loose Legacy sprite stores the visor at the lower end of the source rectangle.
        using var display = source.Clone(new Rectangle(85, 0, 43, 128), PixelFormat.Format32bppArgb);
        display.RotateFlip(RotateFlipType.Rotate180FlipNone);
        string directory = Path.Combine(legacyOutDir, "Items", "Diving");
        Directory.CreateDirectory(directory);
        SaveStandingSuit(Path.Combine(directory, "LegacyStandingSuit_Reg.png"), display,
            new Rectangle(0, 0, display.Width, display.Height), NeutralTint);
    }

    private static void SaveStandingSuit(string outPath, Bitmap suitAtlas, Rectangle srcRect, TintTransform tint)
    {
        // Exact 77x209 dimensions match modern "Diving Suit Behind Window" 1:1 so feet rest directly on
        // LegacySuitBracket.png's floor plate (y=236) with zero stretch or offset distortion!
        using var bmp = new Bitmap(77, 209, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.Transparent);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.SmoothingMode = SmoothingMode.HighQuality;

        DrawTintedFit(g, suitAtlas, srcRect, new Rectangle(3, 2, 71, 205), tint, brightnessMult: 1.0f);
        bmp.Save(outPath, ImageFormat.Png);
    }

    // =========================================================================
    // 4. Direct Original Legacy Inlays (Doors, Hatches, Buttons, Lamps, Ladders)
    //    + Legacy Industrial Surface Resynthesis for 55+ Modern World/Equipment/Outpost Atlases
    // =========================================================================
    internal static readonly (string ModernRelPath, string Category)[] AdaptedWorldAndEquipmentAtlases =
    {
        // Doors, Hatches, Docking, Buttons, Lights, Ladders, Electrical (with direct Legacy inlays where available)
        ("Items/Door/door.png", "Environment"),
        ("Items/Door/hatch.png", "Environment"),
        ("Items/Door/dockingport.png", "Environment"),
        ("Items/Door/dockingportlights.png", "Environment"),
        ("Items/Button/button.png", "Environment"),
        ("Items/Electricity/lamp.png", "Environment"),
        ("Items/Electricity/lightsprite.png", "Environment"),
        ("Items/Electricity/detectors.png", "Item"),
        ("Items/Electricity/signalcomp.png", "Item"),
        ("Items/Electricity/PowerDistributor.png", "Item"),
        ("Items/Electricity/wire.png", "Item"),
        ("Items/Electricity/wire2.png", "Item"),
        ("Items/Ladder/ladder.png", "Environment"),

        // Containers, Lockers, Machines, Command, Fabricators, Turrets, Weapons, Tools, Meds, Icons
        ("Items/Containers/containers.png", "Item"),
        ("Items/Containers/containers2.png", "Item"),
        ("Items/Containers/containers2a.png", "Item"),
        ("Items/Containers/Lockers.png", "Item"),
        ("Items/Containers/UnitLoadDevice.png", "Item"),
        ("Items/Reactor/reactor.png", "Item"),
        ("Items/Engine/Engines.png", "Item"),
        ("Items/Pump/Pumps.png", "Item"),
        ("Items/Pump/Pumps2.png", "Item"),
        ("Items/OxygenGenerator/oxygengenerator.png", "Item"),
        ("Items/Command/CommandDevices.png", "Item"),
        ("Items/Command/NavUI.png", "Item"),
        ("Items/Fabricators/FabricatorsAndDeconstructors.png", "Item"),
        ("Items/Weapons/Turrets.png", "Item"),
        ("Items/Weapons/TurretsAndDepthCharges.png", "Item"),
        ("Items/Weapons/Loaders.png", "Item"),
        ("Items/Weapons/weapons_new.png", "Item"),
        ("Items/Tools/tools.png", "Item"),
        ("Items/Medical/Medicines.png", "Item"),
        ("Items/Materials/CraftingElements1.png", "Item"),
        ("Items/Materials/CraftingElements2.png", "Item"),
        ("Items/Materials/Minerals.png", "Item"),
        ("Items/MachineInterface.png", "Item"),
        ("Items/connectionpanel.png", "Item"),
        ("Items/InventoryIconAtlas.png", "Item"),
        ("Items/InventoryIconAtlas2.png", "Item"),

        // Submarine & Outpost Walls, Floors, Ceilings, Backgrounds, Windows, Deco, Ruins
        ("Map/ExteriorWallsA.png", "Environment"),
        ("Map/ExteriorWallsABack.png", "Environment"),
        ("Map/LargeInsideWalls.png", "Environment"),
        ("Map/ShuttleWalls.png", "Environment"),
        ("Map/FinsA.png", "Environment"),
        ("Map/SubRearBow3.png", "Environment"),
        ("Map/SubWindows.png", "Environment"),
        ("Map/BackgroundWalls.png", "Environment"),
        ("Map/backgroundwalls1.png", "Environment"),
        ("Map/backgroundwalls2.png", "Environment"),
        ("Map/backgroundwalls3.png", "Environment"),
        ("Map/DecorativeVentilation.png", "Environment"),
        ("Map/MiscStructures.png", "Environment"),
        ("Map/MiscStructures2.png", "Environment"),
        ("Map/SubmarineDeco.png", "Environment"),
        ("Map/OutpostExterior01.png", "Environment"),
        ("Map/OutpostWall_A.png", "Environment"),
        ("Map/OpbgMaintenanceBay.png", "Environment"),
        ("Map/OpbgShop.png", "Environment"),
        ("Map/AlienWallSet1.png", "Environment"),
        ("Map/AlienWallSet2.png", "Environment"),
        ("Map/AlienRuins_Backgrounds.png", "Environment"),
        ("Map/AlienRuins_LevelAssets1.png", "Environment"),
        ("Map/AlienBackground1.png", "Environment"),
        ("Map/AlienBackground2.png", "Environment"),
        ("Map/AlienBackground3.png", "Environment"),

        // Biome Cave Walls & Level Environment (ALL active biomes + backgrounds + hazards!)
        ("Map/Biomes/DestroyedWall.png", "Environment"),
        ("Map/Biomes/DestructibleWall.png", "Environment"),
        ("Map/Biomes/DestructibleWallEdge.png", "Environment"),
        ("Map/Biomes/ColdCaverns/LevelWall.png", "Environment"),
        ("Map/Biomes/ColdCaverns/LevelWallEdge.png", "Environment"),
        ("Map/Biomes/ColdCaverns/BackgroundChunks.png", "Environment"),
        ("Map/Biomes/ColdCaverns/BackgroundElements1.png", "Environment"),
        ("Map/Biomes/ColdCaverns/BackgroundElements2.png", "Environment"),
        ("Map/Biomes/ColdCaverns/WallEdgeChunks.png", "Environment"),
        ("Map/Biomes/EuropanRidge/LevelWall.png", "Environment"),
        ("Map/Biomes/EuropanRidge/LevelWallEdge.png", "Environment"),
        ("Map/Biomes/EuropanRidge/BackgroundChunks.png", "Environment"),
        ("Map/Biomes/EuropanRidge/LevelObjects.png", "Environment"),
        ("Map/Biomes/AphoticPlateau/LevelWall.png", "Environment"),
        ("Map/Biomes/AphoticPlateau/LevelWallEdge.png", "Environment"),
        ("Map/Biomes/AphoticPlateau/BackgroundChunks.png", "Environment"),
        ("Map/Biomes/AphoticPlateau/LevelObjects.png", "Environment"),
        ("Map/Biomes/BioluminescentCave/LevelWall.png", "Environment"),
        ("Map/Biomes/BioluminescentCave/LevelWallEdge.png", "Environment"),
        ("Map/Biomes/BioluminescentCave/BackgroundChunks.png", "Environment"),
        ("Map/Biomes/BioluminescentCave/LevelObjects.png", "Environment"),
        ("Map/Biomes/CrystalCave/LevelWall.png", "Environment"),
        ("Map/Biomes/CrystalCave/LevelWallEdge.png", "Environment"),
        ("Map/Biomes/CrystalCave/BackgroundChunks.png", "Environment"),
        ("Map/Biomes/CrystalCave/CaveHazards.png", "Environment"),
        ("Map/Biomes/CrystalCave/LevelObjects.png", "Environment"),
        ("Map/Biomes/CrystalCave/WallEdgeChunks.png", "Environment"),
        ("Map/Biomes/ForestCave/LevelWall.png", "Environment"),
        ("Map/Biomes/ForestCave/LevelWallEdge.png", "Environment"),
        ("Map/Biomes/ForestCave/CaveHazards.png", "Environment"),
        ("Map/Biomes/HydrothermalWastes/LevelWall.png", "Environment"),
        ("Map/Biomes/HydrothermalWastes/LevelWallEdge.png", "Environment"),
        ("Map/Biomes/HydrothermalWastes/BackgroundChunks.png", "Environment"),
        ("Map/Biomes/HydrothermalWastes/LevelObjects.png", "Environment"),
        ("Map/Biomes/HydrothermalWastes/WallEdgeChunks.png", "Environment"),
        ("Map/Biomes/IceCave/LevelWall.png", "Environment"),
        ("Map/Biomes/IceCave/LevelWallEdge.png", "Environment"),
        ("Map/Biomes/IceCave/BackgroundChunks.png", "Environment"),
        ("Map/Biomes/IceCave/WallEdgeChunks.png", "Environment"),
        ("Map/Biomes/MushroomCave/LevelWall.png", "Environment"),
        ("Map/Biomes/MushroomCave/LevelWallEdge.png", "Environment"),
        ("Map/Biomes/MushroomCave/CaveHazards.png", "Environment"),
        ("Map/Biomes/MushroomCave/LevelObjects.png", "Environment"),
        ("Map/Biomes/MushroomCave/WallEdgeChunks.png", "Environment"),
        ("Map/Biomes/NestObjects/NestObjects.png", "Environment"),
        ("Map/Biomes/RockCave/LevelWall.png", "Environment"),
        ("Map/Biomes/RockCave/LevelWallEdge.png", "Environment"),
        ("Map/Biomes/RockCave/BackgroundChunks.png", "Environment"),
        ("Map/Biomes/RockCave/WallEdgeChunks.png", "Environment"),
        ("Map/Biomes/TheGreatSea/LevelWall.png", "Environment"),
        ("Map/Biomes/TheGreatSea/LevelWallEdge.png", "Environment"),
        ("Map/Biomes/TheGreatSea/GreatSeaBackgroundChunks.png", "Environment"),
        ("Map/Biomes/TheGreatSea/LevelObjects.png", "Environment"),
        ("Map/Biomes/TheGreatSea/WallEdgeChunks.png", "Environment"),

        // ALL 35 Outpost Art & Abandoned Outpost Atlases (eliminates bright modern vending machines, posters, WC doors, walls, shops!)
        ("Map/Outposts/AbandonedOutpost/HumanEnemyA.png", "Environment"),
        ("Map/Outposts/AbandonedOutpost/MonsterScumsA.png", "Environment"),
        ("Map/Outposts/AbandonedOutpost/RustedDecalItem.png", "Environment"),
        ("Map/Outposts/AbandonedOutpost/RustedDecalWall.png", "Environment"),
        ("Map/Outposts/Art/AdminResidentAssets.png", "Environment"),
        ("Map/Outposts/Art/ArmoryColonyModule.png", "Environment"),
        ("Map/Outposts/Art/CafeteriaGardenAssets.png", "Environment"),
        ("Map/Outposts/Art/ClownDistrict.png", "Environment"),
        ("Map/Outposts/Art/EngineerColonyModule.png", "Environment"),
        ("Map/Outposts/Art/EngineerColonyModule2.png", "Environment"),
        ("Map/Outposts/Art/EngineerColonyModule3.png", "Environment"),
        ("Map/Outposts/Art/Event_pic1.png", "Environment"),
        ("Map/Outposts/Art/Event_pic2.png", "Environment"),
        ("Map/Outposts/Art/Event_pic3.png", "Environment"),
        ("Map/Outposts/Art/Event_pic4.png", "Environment"),
        ("Map/Outposts/Art/FactionItems.png", "Environment"),
        ("Map/Outposts/Art/GenericAssets2.png", "Environment"),
        ("Map/Outposts/Art/GenericWalls.png", "Environment"),
        ("Map/Outposts/Art/GenericWalls2.png", "Environment"),
        ("Map/Outposts/Art/HumanResourcesAssets.png", "Environment"),
        ("Map/Outposts/Art/HuskDistrict.png", "Environment"),
        ("Map/Outposts/Art/IapetusStatue.png", "Environment"),
        ("Map/Outposts/Art/ManagerOfficeAssets.png", "Environment"),
        ("Map/Outposts/Art/MedBayAssets.png", "Environment"),
        ("Map/Outposts/Art/MedicalColonyAssets.png", "Environment"),
        ("Map/Outposts/Art/MedicalItemResearch.png", "Environment"),
        ("Map/Outposts/Art/MedicalItemResearchLights.png", "Environment"),
        ("Map/Outposts/Art/MiningMachine.png", "Environment"),
        ("Map/Outposts/Art/ResearchBackgroundWalls.png", "Environment"),
        ("Map/Outposts/Art/SeparatistOutpost.png", "Environment"),
        ("Map/Outposts/Art/Shop.png", "Environment"),
        ("Map/Outposts/Art/SignAssets.png", "Environment"),
        ("Map/Outposts/Art/Storage.png", "Environment"),
        ("Map/Outposts/Art/TunnelIceWalls.png", "Environment"),
        ("Map/Outposts/Art/TunnelWalls.png", "Environment"),

        // ALL 9 Shipwreck Atlases + Additional Map/Ruin/Label Atlases
        ("Items/Shipwrecks/BackgroundStructuresWrecked.png", "Environment"),
        ("Items/Shipwrecks/DecorativeVentilationWrecked.png", "Environment"),
        ("Items/Shipwrecks/ExteriorWallsAWrecked.png", "Environment"),
        ("Items/Shipwrecks/FinsA_Wrecked.png", "Environment"),
        ("Items/Shipwrecks/MiscWrecked.png", "Environment"),
        ("Items/Shipwrecks/ShuttleWallsWrecked.png", "Environment"),
        ("Items/Shipwrecks/ShuttleWallsWrecked2.png", "Environment"),
        ("Items/Shipwrecks/TurretsWrecked.png", "Environment"),
        ("Items/Shipwrecks/Wall_C_wrecked.png", "Environment"),
        ("Map/ruins.png", "Environment"),
        ("Map/AlienShrine.png", "Environment"),
        ("Map/AlienBackground1End.png", "Environment"),
        ("Map/LabelLetters.png", "Environment"),
        ("Map/LabelLetters2.png", "Environment"),
        ("Map/LabelIcons.png", "Environment"),
        ("Map/MapAtlas.png", "UI"),
        ("Map/MapHUD.png", "UI"),

        // Remaining Equipment, Diving, Command, Reactor, Workstations, Jobgear Items & Special Armor/Exosuits, Alien & Gardening
        ("Items/Workstations/workstations.png", "Item"),
        ("Items/Labels/labels.png", "Item"),
        ("Items/Misc/Misc.png", "Item"),
        ("Items/SearchLight/SearchLightBase.png", "Item"),
        ("Items/Containers/DivingSuitLocker.png", "Item"),
        ("Items/Diving/DivingSuit_Item.png", "Item"),
        ("Items/Diving/Abyss_DivingSuit_Items.png", "Item"),
        ("Items/Diving/Combat_DivingSuit_Items.png", "Item"),
        ("Items/Diving/RespawnSuit_Items.png", "Item"),
        ("Items/Diving/Broken_DivingSuit_contained.png", "Item"),
        ("Items/Diving/Scooter.png", "Item"),
        ("Items/Diving/MakeshiftArmor.png", "Item"),
        ("Items/Jobgear/OutfitIcons.png", "Item"),
        ("Items/Jobgear/MiscJobGear.png", "Item"),
        ("Items/Jobgear/TalentGear.png", "Item"),
        ("Items/Jobgear/AlienGear.png", "Item"),
        ("Items/Jobgear/Cultist/cultist.png", "Item"),
        ("Items/Jobgear/Cultist/cultist2.png", "Item"),
        ("Items/Jobgear/Engineer/pucs.png", "Item"),
        ("Items/Jobgear/Engineer/PUCS_Items.png", "Item"),
        ("Items/Jobgear/Mechanic/Exosuit.png", "Item"),
        ("Items/Jobgear/Mechanic/safetyharness.png", "Item"),
        ("Items/Jobgear/Security/riotgear.png", "Item"),
        ("Items/Jobgear/Security/SecurityVest.png", "Item"),
        ("Items/Jobgear/Security/slipsuit.png", "Item"),
        ("Items/Jobgear/Security/Slipsuit_Items.png", "Item"),
        ("Items/Jobgear/Clown/ClownExoSuit.png", "Item"),
        ("Items/Command/sonarBackground.png", "Item"),
        ("Items/Command/directionalPingBackground.png", "Item"),
        ("Items/Command/directionalPingButton.png", "Item"),
        ("Items/Command/directionalPingCircle.png", "Item"),
        ("Items/Command/navigatorLights.png", "Item"),
        ("Items/Command/navigatorLightsBlinking.png", "Item"),
        ("Items/Reactor/device_schematics.png", "Item"),
        ("Items/Reactor/Meter.png", "Item"),
        ("Items/Alien/AlienMaterials.png", "Item"),
        ("Items/Alien/AlienRuins_Items.png", "Item"),
        ("Items/Alien/AlienRuins_Items_02.png", "Item"),
        ("Items/Alien/AlienRuins_Items_03.png", "Item"),
        ("Items/Alien/AlienRuins_Items_04.png", "Item"),
        ("Items/Alien/AlienRuins_Items_Destroyed.png", "Item"),
        ("Items/Alien/AlienTurret.png", "Item"),
        ("Items/Alien/EndRuin_Items.png", "Item"),
        ("Items/Alien/guardianpod.png", "Item"),
        ("Items/Gardening/ballastflora.png", "Item"),
        ("Items/Gardening/ballastflorabranches.png", "Item"),
        ("Items/Gardening/ballastflorabranches_burned.png", "Item"),
        ("Items/Gardening/branches.png", "Item"),
        ("Items/Gardening/PlantsItems.png", "Item"),
        ("Items/Gardening/PlantsItems2.png", "Item"),
        ("Particles/ParticleAtlas.png", "Environment"),
        ("Particles/RisingBubbleSheet.png", "Environment"),
        ("Particles/ExplosionAtlas.png", "Environment"),
    };

    internal static InventoryIconQuality? GenerateLegacyWorldAndEquipmentAtlases(string legacyContentDir, string modernContentDir, string legacyOutDir, bool inventoryOnly = false, bool suitOnly = false)
    {
        string outBase = Path.Combine(legacyOutDir, "WorldAdapted");
        Directory.CreateDirectory(outBase);

        // Extract authentic Legacy industrial steel micro-grain texture (128x128 tile) from Legacy structures2.png
        byte[,] metalGrain = ExtractLegacyMetalGrainTile(Path.Combine(legacyContentDir, "Map", "structures2.png"));
        if (LegacyTextureDegrader.Hd) { LegacyTextureEnhancer.SetMetalGrainTile(metalGrain); }
        var quality=LegacyTextureDegrader.Hd ? null : new LegacyTextureDegrader(legacyContentDir,modernContentDir,legacyOutDir);
        var mixed=LegacyAtlasInlays.InlaidAdaptedAtlasPaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        mixed.UnionWith(new[]{"Items/Door/door.png","Items/Door/hatch.png","Items/Button/button.png","Items/Ladder/ladder.png"});

        int generated = 0;
        foreach (var (relPath, _) in AdaptedWorldAndEquipmentAtlases)
        {
            if (suitOnly && !LegacyAtlasInlays.IsRestoredEquipmentPage(relPath)) { continue; }
            if (inventoryOnly && relPath != "Items/InventoryIconAtlas.png") { continue; }
            string modernSrc = Path.Combine(modernContentDir, relPath.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(modernSrc)) { continue; }

            string dstPath = Path.Combine(outBase, relPath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(dstPath)!);

            // Direct 1:1 original Legacy textures where dimensions and layout match exactly
            if (relPath.Equals("Items/Electricity/lamp.png", StringComparison.OrdinalIgnoreCase))
            {
                string legLamp = Path.Combine(legacyContentDir, "Items", "Electricity", "lamp.png");
                if (File.Exists(legLamp)) { File.Copy(legLamp, dstPath, true); generated++; continue; }
            }
            if (relPath.Equals("Items/Electricity/lightsprite.png", StringComparison.OrdinalIgnoreCase))
            {
                string legLight = Path.Combine(legacyContentDir, "Items", "Electricity", "lightsprite.png");
                if (File.Exists(legLight)) { File.Copy(legLight, dstPath, true); generated++; continue; }
            }

            using var srcBmp = new Bitmap(modernSrc);
            bool isIconAtlas = relPath.Contains("InventoryIconAtlas", StringComparison.OrdinalIgnoreCase) ||
                               relPath.Contains("NavUI", StringComparison.OrdinalIgnoreCase);

            using var resynth = ResynthesizeLegacyIndustrialAtlas(srcBmp, metalGrain, isIconAtlas);

            var before=quality!=null && mixed.Contains(relPath) ? new LegacyWallMaterials.Pixels(resynth) : null;

            void Inlay(Bitmap target)
            {
            // Apply high-priority direct original Legacy art inlays into exact modern atlas slots!
            if (relPath.Equals("Items/Door/door.png", StringComparison.OrdinalIgnoreCase))
            {
                InlayLegacyDoorAtlas(target, Path.Combine(legacyContentDir, "Items", "Door", "door.png"));
            }
            else if (relPath.Equals("Items/Door/hatch.png", StringComparison.OrdinalIgnoreCase))
            {
                InlayLegacyHatchAtlas(target, Path.Combine(legacyContentDir, "Items", "Door", "hatch.png"));
            }
            else if (relPath.Equals("Items/Button/button.png", StringComparison.OrdinalIgnoreCase))
            {
                InlayLegacyButtonAtlas(target, Path.Combine(legacyContentDir, "Items", "Button", "button.png"));
            }
            else if (relPath.Equals("Items/Ladder/ladder.png", StringComparison.OrdinalIgnoreCase))
            {
                InlayLegacyLadderAtlas(target, Path.Combine(legacyContentDir, "Items", "Ladder", "ladder.png"));
            }
            else
            {
                LegacyAtlasInlays.ApplyInlaysForAtlas(relPath, target, legacyContentDir);
            }

            }
            Inlay(resynth);
            quality?.Apply(relPath,srcBmp,resynth,before);
            if (quality!=null && LegacyCoverage.Crops.Contains(relPath))
            {
                LegacyTextureEnhancer.SetMetalGrainTile(metalGrain);
                LegacyTextureDegrader.Hd=true;
                try
                {
                    using var silhouette=ResynthesizeLegacyIndustrialAtlas(srcBmp, metalGrain, isIconAtlas);
                    Inlay(silhouette);
                    LegacyCoverage.Apply(relPath,resynth,silhouette,quality.Geometry);
                }
                finally { LegacyTextureDegrader.Hd=false; }
            }
            // The four regular-suit item crops supersede the silhouette contract of the folded modern suit.
            if (LegacyAtlasInlays.IsRestoredEquipmentPage(relPath))
            {
                LegacyAtlasInlays.PlaceEquipmentWorldSprites(relPath, resynth, legacyContentDir, legacyOutDir);
            }
            resynth.Save(dstPath, ImageFormat.Png);
            generated++;
        }

        if (inventoryOnly || suitOnly) { return quality?.Icons; }
        LegacyWallMaterials.Generate(legacyContentDir, modernContentDir, legacyOutDir);
        quality?.ExtraSheets();
        quality?.Finish();

        // Retire the obsolete whole-sheet filter. LegacyWallSections contains only registered crops.
        string staleTestroom = Path.Combine(outBase, "Map", "testroom.png");
        if (File.Exists(staleTestroom)) { File.Delete(staleTestroom); }

        Console.WriteLine($"Generated {generated} Legacy-inlaid & industrial-resynthesized World/Equipment/Outpost/Biome atlases in Content/Legacy/WorldAdapted.");
        if (quality == null) { InventoryIconQuality.Clear(legacyOutDir); }
        return quality?.Icons;
    }

    private static byte[,] ExtractLegacyMetalGrainTile(string legacyStructuresPath)
    {
        var tile = new byte[128, 128];
        if (File.Exists(legacyStructuresPath))
        {
            using var bmp = new Bitmap(legacyStructuresPath);
            int sx = Math.Min(128, Math.Max(0, bmp.Width - 128));
            int sy = Math.Min(128, Math.Max(0, bmp.Height - 128));
            for (int y = 0; y < 128; y++)
            {
                for (int x = 0; x < 128; x++)
                {
                    Color c = bmp.GetPixel((sx + x) % bmp.Width, (sy + y) % bmp.Height);
                    int lum = c.A > 128 ? (c.R * 3 + c.G * 6 + c.B) / 10 : 128;
                    tile[x, y] = (byte)Math.Clamp(lum, 64, 192);
                }
            }
        }
        else
        {
            for (int y = 0; y < 128; y++)
            {
                for (int x = 0; x < 128; x++)
                {
                    uint h = (uint)((x * 374761393 + y * 668265263) ^ 0x5bd1e995);
                    h = (h ^ (h >> 13)) * 1274126177;
                    tile[x, y] = (byte)(110 + ((h >> 24) & 31));
                }
            }
        }
        return tile;
    }

    /// <summary>
    /// Genuine Legacy Industrial Surface Resynthesis (NOT flat color tinting!):
    /// 1. Converts warm beige/khaki/olive/muddy modern painted surfaces into Legacy's heavy dark gunmetal steel,
    ///    cold weathered slate, oxidized iron, and deep abyssal blue-grey while preserving semantic hazard stripes,
    ///    glowing LEDs, medical red crosses, and UI displays.
    /// 2. Overlays authentic metallic micro-grit sampled from Legacy structures2.png (soft-light modulation).
    /// 3. Applies a 3x3 Sobel edge-bevel pass to replace soft painterly gradients with Legacy's crisp dark-outlined
    ///    welded steel plate seams and metallic edge highlights.
    /// </summary>
    private static Bitmap ResynthesizeLegacyIndustrialAtlas(Bitmap source, byte[,] metalGrain, bool gentleMode)
    {
        int w = source.Width;
        int h = source.Height;
        var dst = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(dst))
        {
            g.DrawImage(source, 0, 0, w, h);
        }

        var rect = new Rectangle(0, 0, w, h);
        BitmapData data = dst.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        int stride = Math.Abs(data.Stride);
        int byteCount = stride * h;
        byte[] srcBuf = new byte[byteCount];
        byte[] outBuf = new byte[byteCount];
        Marshal.Copy(data.Scan0, srcBuf, 0, byteCount);
        Buffer.BlockCopy(srcBuf, 0, outBuf, 0, byteCount);

        // Precompute grayscale luminance for 3x3 Sobel bevel detection
        byte[] lumMap = new byte[w * h];
        for (int y = 0; y < h; y++)
        {
            int rowOff = y * stride;
            int lumOff = y * w;
            for (int x = 0; x < w; x++)
            {
                int idx = rowOff + x * 4;
                if (srcBuf[idx + 3] < 8) { continue; }
                lumMap[lumOff + x] = (byte)((srcBuf[idx + 2] * 30 + srcBuf[idx + 1] * 59 + srcBuf[idx] * 11) / 100);
            }
        }

        float grainStrength = gentleMode ? 0.14f : 0.28f;
        float edgeStrength = gentleMode ? 0.14f : 0.26f;

        for (int y = 0; y < h; y++)
        {
            int rowOff = y * stride;
            for (int x = 0; x < w; x++)
            {
                int idx = rowOff + x * 4;
                byte a = srcBuf[idx + 3];
                if (a < 8) { continue; }

                byte b = srcBuf[idx];
                byte g = srcBuf[idx + 1];
                byte r = srcBuf[idx + 2];

                int max = Math.Max(r, Math.Max(g, b));
                int min = Math.Min(r, Math.Min(g, b));
                int chroma = max - min;
                float lum = (0.299f * r + 0.587f * g + 0.114f * b) / 255f;

                // Preserve pure glowing semantic indicators (bright red alarms/crosses, neon green/cyan LEDs, bright hazard yellow)
                bool isGlowGreenCyan = g > 175 && g > r + 45;
                bool isAlertRed = r > 155 && r > g + 55 && r > b + 55;
                bool isHazardYellow = r > 175 && g > 145 && b < 75 && chroma > 95;

                float nr = r, ng = g, nb = b;
                if (isGlowGreenCyan || isAlertRed || isHazardYellow)
                {
                    // Slightly deepen contrast so lights & hazard stripes pop cleanly on dark Legacy metal
                    nr = r * 0.94f;
                    ng = g * 0.92f;
                    nb = b * 0.95f;
                }
                else
                {
                    // Legacy heavy steel/gunmetal surface transformation:
                    // Desaturate warm modern olive/tan/khaki/rusty-beige walls & cabinets toward cold industrial gunmetal
                    float satKeep = (r >= g && g >= b && chroma > 10) ? 0.36f : 0.54f;
                    float gray = lum * 255f;
                    nr = gray + (r - gray) * satKeep;
                    ng = gray + (g - gray) * satKeep;
                    nb = gray + (b - gray) * satKeep;

                    // Legacy high-contrast dark metallic tone curve (deeper shadows, crisp steel highlights)
                    float contrast = gentleMode ? 1.12f : 1.24f;
                    float darkBias = gentleMode ? 0.92f : 0.84f;
                    nr = ((nr - 118f) * contrast + 112f) * darkBias * 0.91f;
                    ng = ((ng - 118f) * contrast + 114f) * darkBias * 0.97f;
                    nb = ((nb - 118f) * contrast + 118f) * darkBias * 1.07f;

                    // Authentic Legacy metallic micro-grain overlay sampled from structures2.png
                    float grain = (metalGrain[x & 127, y & 127] - 128f) * grainStrength;
                    nr += grain;
                    ng += grain;
                    nb += grain * 1.05f;
                }

                // 3x3 Sobel crisp metallic plate seam / bevel enhancement (interior pixels)
                if (x > 0 && x < w - 1 && y > 0 && y < h - 1 && a > 200)
                {
                    int p00 = lumMap[(y - 1) * w + (x - 1)];
                    int p10 = lumMap[(y - 1) * w + x];
                    int p20 = lumMap[(y - 1) * w + (x + 1)];
                    int p01 = lumMap[y * w + (x - 1)];
                    int p21 = lumMap[y * w + (x + 1)];
                    int p02 = lumMap[(y + 1) * w + (x - 1)];
                    int p12 = lumMap[(y + 1) * w + x];
                    int p22 = lumMap[(y + 1) * w + (x + 1)];

                    int gx = -p00 + p20 - 2 * p01 + 2 * p21 - p02 + p22;
                    int gy = -p00 - 2 * p10 - p20 + p02 + 2 * p12 + p22;
                    float grad = MathF.Sqrt(gx * gx + gy * gy) * 0.125f;

                    if (grad > 10f)
                    {
                        // Directional metallic bevel: upper-left light edge slight lift, dark crevice deepened
                        float dirSign = (gx + gy) > 0 ? -1.0f : 0.45f;
                        float delta = Math.Min(grad, 55f) * edgeStrength * dirSign;
                        nr += delta;
                        ng += delta;
                        nb += delta;
                    }
                }

                outBuf[idx + 2] = (byte)Math.Clamp((int)Math.Round(nr), 0, 255);
                outBuf[idx + 1] = (byte)Math.Clamp((int)Math.Round(ng), 0, 255);
                outBuf[idx]     = (byte)Math.Clamp((int)Math.Round(nb), 0, 255);
            }
        }

        Marshal.Copy(outBuf, 0, data.Scan0, byteCount);
        dst.UnlockBits(data);
        return dst;
    }

    private static void InlayLegacyDoorAtlas(Bitmap modernDoor, string legacyDoorPath)
    {
        if (!File.Exists(legacyDoorPath)) { return; }
        using var leg = new Bitmap(legacyDoorPath);
        using var g = Graphics.FromImage(modernDoor);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        // Direct Legacy door.png (256x256) strip inlays into modern door.png (512x512) exact doors.xml slots:
        // Door frame (0,0,49,416), Windowed leaf (106,0,50,416), Solid leaf (158,0,42,416),
        // Welded seam (203,0,65,377), Broken solid (271,0,121,416), Broken windowed (392,0,120,416)
        ReplaceSlotExact(g, leg, new Rectangle(0, 0, 48, 208),   new Rectangle(0, 0, 49, 416));
        ReplaceSlotExact(g, leg, new Rectangle(55, 0, 21, 208),  new Rectangle(106, 0, 50, 416));
        ReplaceSlotExact(g, leg, new Rectangle(79, 0, 21, 208),  new Rectangle(158, 0, 42, 416));
        ReplaceSlotExact(g, leg, new Rectangle(100, 0, 32, 188), new Rectangle(203, 0, 65, 377));
        ReplaceSlotExact(g, leg, new Rectangle(133, 0, 60, 208), new Rectangle(271, 0, 121, 416));
        ReplaceSlotExact(g, leg, new Rectangle(193, 0, 60, 208), new Rectangle(392, 0, 120, 416));
    }

    private static void InlayLegacyHatchAtlas(Bitmap modernHatch, string legacyHatchPath)
    {
        if (!File.Exists(legacyHatchPath)) { return; }
        using var leg = new Bitmap(legacyHatchPath);
        using var g = Graphics.FromImage(modernHatch);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        // Modern hatch.png (512x512) matches Legacy hatch.png (256x256) scaled 2x cleanly across frame, leaf, welded & broken strips!
        ReplaceSlotExact(g, leg, new Rectangle(0, 0, 128, 49),   new Rectangle(0, 0, 256, 98));
        ReplaceSlotExact(g, leg, new Rectangle(128, 0, 128, 19), new Rectangle(256, 0, 256, 38));
        ReplaceSlotExact(g, leg, new Rectangle(0, 50, 114, 38),  new Rectangle(0, 100, 227, 75));
        ReplaceSlotExact(g, leg, new Rectangle(128, 22, 128, 57), new Rectangle(256, 45, 256, 114));
    }

    private static void InlayLegacyButtonAtlas(Bitmap modernButton, string legacyButtonPath)
    {
        if (!File.Exists(legacyButtonPath)) { return; }
        using var leg = new Bitmap(legacyButtonPath);
        using var g = Graphics.FromImage(modernButton);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        // Legacy iconic cyan-screen keypad button (0,0,24,26) -> modern wall button & doorwbuttons slot (28,70,34,51)!
        ReplaceSlotExact(g, leg, new Rectangle(0, 0, 24, 26), new Rectangle(28, 70, 34, 51));
        // Legacy grey steel toggle switch (25,0,12,18) -> modern switch slot (4,49,22,40)!
        ReplaceSlotExact(g, leg, new Rectangle(25, 0, 12, 18), new Rectangle(4, 49, 22, 40));
    }

    private static void InlayLegacyLadderAtlas(Bitmap modernLadder, string legacyLadderPath)
    {
        if (!File.Exists(legacyLadderPath)) { return; }
        using var leg = new Bitmap(legacyLadderPath);
        using var g = Graphics.FromImage(modernLadder);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        // Modern ladder.png (64x256) uses left strip (0,0,34,256) for steel ladder rails
        ReplaceSlotExact(g, leg, new Rectangle(0, 0, leg.Width, leg.Height), new Rectangle(6, 0, 26, 256));
    }

    private static void ReplaceSlotExact(Graphics g, Bitmap src, Rectangle srcRect, Rectangle dstRect)
    {
        srcRect = Rectangle.Intersect(srcRect, new Rectangle(0, 0, src.Width, src.Height));
        if (srcRect.Width <= 0 || srcRect.Height <= 0 || dstRect.Width <= 0 || dstRect.Height <= 0) { return; }
        g.CompositingMode = CompositingMode.SourceCopy;
        using (var clear = new SolidBrush(Color.Transparent))
        {
            g.FillRectangle(clear, dstRect);
        }
        g.CompositingMode = CompositingMode.SourceOver;
        using Bitmap hd = LegacyTextureDegrader.PlaceOriginal(
            src, srcRect, dstRect.Width, dstRect.Height, LegacyTextureEnhancer.EnhanceProfile.CabinetsAndPanels);
        g.DrawImage(hd, dstRect, new Rectangle(0, 0, hd.Width, hd.Height), GraphicsUnit.Pixel);
    }

    // =========================================================================
    // Shared Composition Helpers
    // =========================================================================
    private static void SaveWearableAtlas(string outPath, Action<Graphics> drawAction)
    {
        using var atlas = new Bitmap(512, 256, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(atlas);
        g.Clear(Color.Transparent);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.SmoothingMode = SmoothingMode.HighQuality;
        drawAction(g);
        atlas.Save(outPath, ImageFormat.Png);
    }

    private static void DrawBaseHumanClothing(Graphics g, Bitmap torso, Bitmap legs, TintTransform torsoTint, TintTransform legsTint)
    {
        DrawLimbPairOrSingle(g, torso, new Rectangle(0, 10, 29, 48), new Rectangle(191, 44, 50, 103), null, torsoTint);
        DrawLimbPairOrSingle(g, legs, new Rectangle(0, 0, 32, 29), new Rectangle(193, 206, 46, 42), null, legsTint);
        DrawLimbPairOrSingle(g, legs, new Rectangle(0, 32, 26, 48), new Rectangle(16, 17, 48, 95), new Rectangle(96, 17, 48, 95), legsTint);
        DrawLimbPairOrSingle(g, legs, new Rectangle(32, 0, 22, 48), new Rectangle(20, 139, 40, 105), new Rectangle(100, 139, 40, 105), legsTint);
        DrawLimbPairOrSingle(g, torso, new Rectangle(30, 2, 17, 39), new Rectangle(289, 11, 32, 74), new Rectangle(353, 11, 32, 74), torsoTint);
        DrawLimbPairOrSingle(g, torso, new Rectangle(49, 2, 13, 30), new Rectangle(293, 98, 24, 61), new Rectangle(357, 98, 24, 61), NeutralTint);
        DrawLimbPairOrSingle(g, torso, new Rectangle(49, 31, 13, 18), new Rectangle(292, 164, 24, 32), new Rectangle(356, 164, 24, 32), NeutralTint);
        using var bootCrop = CropAndRotate270(legs, new Rectangle(35, 53, 16, 25));
        DrawLimbPairOrSingle(g, bootCrop, new Rectangle(0, 0, bootCrop.Width, bootCrop.Height), new Rectangle(282, 219, 46, 31), new Rectangle(346, 219, 46, 31), NeutralTint);
    }

    private static void DrawRoundedPelvis(Graphics g, Image src, Rectangle srcRect, Rectangle dstBounds, TintTransform tint)
    {
        GraphicsState state = g.Save();
        try
        {
            using var path = new GraphicsPath();
            int r = Math.Min(dstBounds.Width, dstBounds.Height) / 2;
            path.AddArc(dstBounds.X, dstBounds.Y, r, r, 180, 90);
            path.AddArc(dstBounds.Right - r, dstBounds.Y, r, r, 270, 90);
            path.AddArc(dstBounds.Right - r, dstBounds.Bottom - r, r, r, 0, 90);
            path.AddArc(dstBounds.X, dstBounds.Bottom - r, r, r, 90, 90);
            path.CloseFigure();
            g.SetClip(path, CombineMode.Replace);
            DrawTintedFill(g, src, srcRect, dstBounds, tint, 0.94f);
            using var beltPen = new Pen(Color.FromArgb(140, 12, 16, 22), 2f);
            g.DrawLine(beltPen, dstBounds.X + 4, dstBounds.Y + 3, dstBounds.Right - 4, dstBounds.Y + 3);
        }
        finally
        {
            g.Restore(state);
        }
    }

    private static void DrawTintedFill(Graphics g, Image src, Rectangle srcRect, Rectangle dstBounds, TintTransform tint, float brightnessMult)
    {
        srcRect = Rectangle.Intersect(srcRect, new Rectangle(0, 0, src.Width, src.Height));
        if (srcRect.Width <= 0 || srcRect.Height <= 0) { return; }
        float mr = tint.R * brightnessMult * tint.Contrast;
        float mg = tint.G * brightnessMult * tint.Contrast;
        float mb = tint.B * brightnessMult * tint.Contrast;
        float offset = (1f - tint.Contrast) * 0.5f + tint.Brightness;
        using var attrs = new ImageAttributes();
        var cm = new ColorMatrix(new[]
        {
            new[] { mr, 0f, 0f, 0f, 0f },
            new[] { 0f, mg, 0f, 0f, 0f },
            new[] { 0f, 0f, mb, 0f, 0f },
            new[] { 0f, 0f, 0f, 1f, 0f },
            new[] { offset, offset, offset, 0f, 1f }
        });
        attrs.SetColorMatrix(cm);
        g.DrawImage(src, dstBounds, srcRect.X, srcRect.Y, srcRect.Width, srcRect.Height, GraphicsUnit.Pixel, attrs);
    }

    private static void DrawLimbPairOrSingle(
        Graphics g,
        Image src,
        Rectangle srcRect,
        Rectangle rightDst,
        Rectangle? leftDst,
        TintTransform tint)
    {
        bool horizontal = rightDst.Width > rightDst.Height;
        DrawTintedJointSpanned(g, src, srcRect, rightDst, tint, brightnessMult: 1.0f, spanVertical: !horizontal);
        if (leftDst.HasValue)
        {
            DrawTintedJointSpanned(g, src, srcRect, leftDst.Value, tint, brightnessMult: 0.78f, spanVertical: !horizontal);
        }
    }

    private static void DrawTintedJointSpanned(
        Graphics g,
        Image src,
        Rectangle srcRect,
        Rectangle dstBounds,
        TintTransform tint,
        float brightnessMult,
        bool spanVertical)
    {
        srcRect = Rectangle.Intersect(srcRect, new Rectangle(0, 0, src.Width, src.Height));
        if (srcRect.Width <= 0 || srcRect.Height <= 0) { return; }

        if (src is Bitmap bmpSrc)
        {
            Rectangle tight = FindTightBoundsInRegion(bmpSrc, srcRect, alphaThreshold: 14);
            if (tight.Width > 0 && tight.Height > 0)
            {
                srcRect = tight;
            }
        }

        int w, h, x, y;
        if (spanVertical)
        {
            // Vertical limbs MUST span 100% of joint-to-joint dstBounds.Height so no joint ever disconnects!
            h = dstBounds.Height;
            float propW = srcRect.Width * ((float)h / srcRect.Height);
            w = Math.Clamp((int)Math.Round(propW), Math.Max(8, (int)Math.Round(dstBounds.Width * 0.78f)), dstBounds.Width);
            x = dstBounds.X + (dstBounds.Width - w) / 2;
            y = dstBounds.Y;
        }
        else
        {
            // Horizontal limbs (Boots/Waist) span 100% width and anchor cleanly to bottom sole / pelvis center!
            w = dstBounds.Width;
            float propH = srcRect.Height * ((float)w / srcRect.Width);
            h = Math.Clamp((int)Math.Round(propH), Math.Max(8, (int)Math.Round(dstBounds.Height * 0.80f)), dstBounds.Height);
            x = dstBounds.X;
            y = dstBounds.Bottom - h;
        }

        float mr = tint.R * brightnessMult * tint.Contrast;
        float mg = tint.G * brightnessMult * tint.Contrast;
        float mb = tint.B * brightnessMult * tint.Contrast;
        float offset = (1f - tint.Contrast) * 0.5f + tint.Brightness;

        using var attrs = new ImageAttributes();
        attrs.SetWrapMode(WrapMode.TileFlipXY);
        var cm = new ColorMatrix(new[]
        {
            new[] { mr, 0f, 0f, 0f, 0f },
            new[] { 0f, mg, 0f, 0f, 0f },
            new[] { 0f, 0f, mb, 0f, 0f },
            new[] { 0f, 0f, 0f, 1f, 0f },
            new[] { offset, offset, offset, 0f, 1f }
        });
        attrs.SetColorMatrix(cm);

        g.DrawImage(src, new Rectangle(x, y, w, h), srcRect.X, srcRect.Y, srcRect.Width, srcRect.Height, GraphicsUnit.Pixel, attrs);
    }

    private static Rectangle FindTightBoundsInRegion(Bitmap bmp, Rectangle region, byte alphaThreshold)
    {
        int minX = region.Right, minY = region.Bottom, maxX = region.Left - 1, maxY = region.Top - 1;
        for (int y = region.Top; y < region.Bottom; y++)
        {
            for (int x = region.Left; x < region.Right; x++)
            {
                if (bmp.GetPixel(x, y).A > alphaThreshold)
                {
                    if (x < minX) minX = x;
                    if (y < minY) minY = y;
                    if (x > maxX) maxX = x;
                    if (y > maxY) maxY = y;
                }
            }
        }
        if (maxX < minX || maxY < minY) { return region; }
        return new Rectangle(minX, minY, maxX - minX + 1, maxY - minY + 1);
    }

    private static void DrawTintedFit(
        Graphics g,
        Image src,
        Rectangle srcRect,
        Rectangle dstBounds,
        TintTransform tint,
        float brightnessMult)
    {
        srcRect = Rectangle.Intersect(srcRect, new Rectangle(0, 0, src.Width, src.Height));
        if (srcRect.Width <= 0 || srcRect.Height <= 0) { return; }

        float scale = Math.Min((float)dstBounds.Width / srcRect.Width, (float)dstBounds.Height / srcRect.Height);
        int w = Math.Max(1, (int)Math.Round(srcRect.Width * scale));
        int h = Math.Max(1, (int)Math.Round(srcRect.Height * scale));
        int x = dstBounds.X + (dstBounds.Width - w) / 2;
        int y = dstBounds.Y + (dstBounds.Height - h) / 2;

        float mr = tint.R * brightnessMult * tint.Contrast;
        float mg = tint.G * brightnessMult * tint.Contrast;
        float mb = tint.B * brightnessMult * tint.Contrast;
        float offset = (1f - tint.Contrast) * 0.5f + tint.Brightness;

        using var attrs = new ImageAttributes();
        var cm = new ColorMatrix(new[]
        {
            new[] { mr, 0f, 0f, 0f, 0f },
            new[] { 0f, mg, 0f, 0f, 0f },
            new[] { 0f, 0f, mb, 0f, 0f },
            new[] { 0f, 0f, 0f, 1f, 0f },
            new[] { offset, offset, offset, 0f, 1f }
        });
        attrs.SetColorMatrix(cm);

        g.DrawImage(src, new Rectangle(x, y, w, h), srcRect.X, srcRect.Y, srcRect.Width, srcRect.Height, GraphicsUnit.Pixel, attrs);
    }

    private static Bitmap CropAndRotate270(Bitmap src, Rectangle rect)
    {
        Rectangle clamped = Rectangle.Intersect(rect, new Rectangle(0, 0, src.Width, src.Height));
        var bmp = new Bitmap(Math.Max(1, clamped.Width), Math.Max(1, clamped.Height), PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.DrawImage(src, new Rectangle(0, 0, bmp.Width, bmp.Height), clamped, GraphicsUnit.Pixel);
        }
        bmp.RotateFlip(RotateFlipType.Rotate270FlipNone);
        return bmp;
    }

    private static Rectangle FindTightBounds(Bitmap bmp)
    {
        int minX = bmp.Width, minY = bmp.Height, maxX = -1, maxY = -1;
        for (int y = 0; y < bmp.Height; y++)
        {
            for (int x = 0; x < bmp.Width; x++)
            {
                if (bmp.GetPixel(x, y).A > 12)
                {
                    if (x < minX) minX = x;
                    if (y < minY) minY = y;
                    if (x > maxX) maxX = x;
                    if (y > maxY) maxY = y;
                }
            }
        }
        if (maxX < minX || maxY < minY) { return new Rectangle(0, 0, bmp.Width, bmp.Height); }
        return new Rectangle(minX, minY, maxX - minX + 1, maxY - minY + 1);
    }
}
