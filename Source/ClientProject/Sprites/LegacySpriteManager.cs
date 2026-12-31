using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Xml.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.Particles;
using BarotraumaLegacyRestoration.Configuration;
using BarotraumaLegacyRestoration.Core;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace BarotraumaLegacyRestoration.Sprites;

internal enum LegacySpriteCategory
{
    ItemOrCharacter,
    Environment,
    UI,
    Lighting
}

internal sealed class LegacySpriteOverride
{
    public readonly string TexturePath;
    public readonly Rectangle? ExplicitSourceRect;
    public readonly bool PreserveAspect;
    public readonly LegacySpriteCategory Category;
    public Texture2D? CachedTexture;
    public Rectangle ResolvedSourceRect;
    public bool LoadAttempted;
    public Vector2? ParticleOrigin;

    public LegacySpriteOverride(
        string texturePath,
        Rectangle? explicitSourceRect,
        bool preserveAspect,
        LegacySpriteCategory category)
    {
        TexturePath = texturePath;
        ExplicitSourceRect = explicitSourceRect;
        PreserveAspect = preserveAspect;
        Category = category;
    }
}

/// <summary>
/// Manages adapted Barotrauma Legacy sprites for Humans, Creatures, Items, Weapons, Tools, Turrets,
/// Submarine Structures, Ruins, Level Backgrounds, Lights, Particles, and cold industrial color-grading
/// for modern-only content. Uses ConditionalWeakTable so unloaded game sprites are GC-collected cleanly.
/// </summary>
internal static partial class LegacySpriteManager
{
    private sealed class ItemSpriteManifestEntry
    {
        public bool SeparateWorld;
        public string? MainTexture;
        public Rectangle? MainRect;
        public string? InvTexture;
        public Rectangle? InvRect;
        public string? BarrelTexture;
        public string? CrosshairTexture;
        public Rectangle? CrosshairRect;
        public string? DisabledCrosshairTexture;
        public Rectangle? DisabledCrosshairRect;
    }

    private sealed class StructureSpriteManifestEntry
    {
        public bool AtlasLayers;
        public string Texture = string.Empty;
        public Rectangle? SourceRect;
    }

    // Exact filename redirects for 1:1 layout-compatible atlases:
    // - Human body/head/mask/damage atlases (512x256 / 512x512)
    // - Legacy Jobgear & Diving Suit wearable atlases (512x256) + Legacy headgears.png (512x768)
    // - Legacy-adapted modern UI atlases (cold steel-blue palette for Store/Crew/Upgrade/Settings/Editor icons)
    // - Legacy environment textures
    private static readonly Dictionary<string, (string RelPath, LegacySpriteCategory Category)> DirectFilenameRedirects =
        new(StringComparer.OrdinalIgnoreCase)
        {
            // Core Human body, head, mask, hair, beard, and accessory atlases
            ["Human_male.png"] = ("Characters/Human/Human_male.png", LegacySpriteCategory.ItemOrCharacter),
            ["Human_female.png"] = ("Characters/Human/Human_female.png", LegacySpriteCategory.ItemOrCharacter),
            ["Human_male_heads.png"] = ("Characters/Human/Human_male_heads.png", LegacySpriteCategory.ItemOrCharacter),
            ["Human_female_heads.png"] = ("Characters/Human/Human_female_heads.png", LegacySpriteCategory.ItemOrCharacter),
            ["Human_male_heads_mask.png"] = ("Characters/Human/Human_male_heads_mask.png", LegacySpriteCategory.ItemOrCharacter),
            ["Human_female_heads_mask.png"] = ("Characters/Human/Human_female_heads_mask.png", LegacySpriteCategory.ItemOrCharacter),
            ["Human_male_hair.png"] = ("Characters/Human/Human_male_hair.png", LegacySpriteCategory.ItemOrCharacter),
            ["Human_female_hair.png"] = ("Characters/Human/Human_female_hair.png", LegacySpriteCategory.ItemOrCharacter),
            ["Human_beards.png"] = ("Characters/Human/Human_beards.png", LegacySpriteCategory.ItemOrCharacter),
            ["Human_head_accessories.png"] = ("Characters/Human/Human_head_accessories.png", LegacySpriteCategory.ItemOrCharacter),
            ["Human_damageoverlay.png"] = ("Characters/Human/Human_damageoverlay.png", LegacySpriteCategory.ItemOrCharacter),
            ["Human_male_mask.png"] = ("Characters/Human/Human_male_mask.png", LegacySpriteCategory.ItemOrCharacter),
            ["Human_female_mask.png"] = ("Characters/Human/Human_female_mask.png", LegacySpriteCategory.ItemOrCharacter),

            // Legacy 512x256 Crew Uniforms & Outpost NPC Outfits (restores full-body Legacy look in-world!)
            ["Assistant.png"] = ("Items/Jobgear/ModernAtlases/Assistant.png", LegacySpriteCategory.ItemOrCharacter),
            ["captain_1.png"] = ("Items/Jobgear/ModernAtlases/captain_1.png", LegacySpriteCategory.ItemOrCharacter),
            ["captain_2.png"] = ("Items/Jobgear/ModernAtlases/captain_2.png", LegacySpriteCategory.ItemOrCharacter),
            ["captain_3.png"] = ("Items/Jobgear/ModernAtlases/captain_3.png", LegacySpriteCategory.ItemOrCharacter),
            ["engineer_1.png"] = ("Items/Jobgear/ModernAtlases/engineer_1.png", LegacySpriteCategory.ItemOrCharacter),
            ["engineer_2.png"] = ("Items/Jobgear/ModernAtlases/engineer_2.png", LegacySpriteCategory.ItemOrCharacter),
            ["mechanic_1.png"] = ("Items/Jobgear/ModernAtlases/mechanic_1.png", LegacySpriteCategory.ItemOrCharacter),
            ["mechanic_2.png"] = ("Items/Jobgear/ModernAtlases/mechanic_2.png", LegacySpriteCategory.ItemOrCharacter),
            ["Medic1.png"] = ("Items/Jobgear/ModernAtlases/Medic1.png", LegacySpriteCategory.ItemOrCharacter),
            ["Medic2.png"] = ("Items/Jobgear/ModernAtlases/Medic2.png", LegacySpriteCategory.ItemOrCharacter),
            ["MedicalOfficer.png"] = ("Items/Jobgear/ModernAtlases/MedicalOfficer.png", LegacySpriteCategory.ItemOrCharacter),
            ["SecurityOfficer1.png"] = ("Items/Jobgear/ModernAtlases/SecurityOfficer1.png", LegacySpriteCategory.ItemOrCharacter),
            ["SecurityOfficer2.png"] = ("Items/Jobgear/ModernAtlases/SecurityOfficer2.png", LegacySpriteCategory.ItemOrCharacter),
            ["SecurityOfficer3.png"] = ("Items/Jobgear/ModernAtlases/SecurityOfficer3.png", LegacySpriteCategory.ItemOrCharacter),
            ["securitypatrol.png"] = ("Items/Jobgear/ModernAtlases/securitypatrol.png", LegacySpriteCategory.ItemOrCharacter),
            ["clown.png"] = ("Items/Jobgear/ModernAtlases/clown.png", LegacySpriteCategory.ItemOrCharacter),
            ["clown_rare.png"] = ("Items/Jobgear/ModernAtlases/clown_rare.png", LegacySpriteCategory.ItemOrCharacter),
            ["Commoner1.png"] = ("Items/Jobgear/ModernAtlases/Commoner1.png", LegacySpriteCategory.ItemOrCharacter),
            ["Commoner2.png"] = ("Items/Jobgear/ModernAtlases/Commoner2.png", LegacySpriteCategory.ItemOrCharacter),
            ["Commoner3.png"] = ("Items/Jobgear/ModernAtlases/Commoner3.png", LegacySpriteCategory.ItemOrCharacter),
            ["Commoner4.png"] = ("Items/Jobgear/ModernAtlases/Commoner4.png", LegacySpriteCategory.ItemOrCharacter),
            ["commoner_5.png"] = ("Items/Jobgear/ModernAtlases/commoner_5.png", LegacySpriteCategory.ItemOrCharacter),
            ["crewchief.png"] = ("Items/Jobgear/ModernAtlases/crewchief.png", LegacySpriteCategory.ItemOrCharacter),
            ["quartermaster.png"] = ("Items/Jobgear/ModernAtlases/quartermaster.png", LegacySpriteCategory.ItemOrCharacter),
            ["researcher.png"] = ("Items/Jobgear/ModernAtlases/researcher.png", LegacySpriteCategory.ItemOrCharacter),
            ["administrator.png"] = ("Items/Jobgear/ModernAtlases/administrator.png", LegacySpriteCategory.ItemOrCharacter),
            ["miner.png"] = ("Items/Jobgear/ModernAtlases/miner.png", LegacySpriteCategory.ItemOrCharacter),
            ["Prisoner.png"] = ("Items/Jobgear/ModernAtlases/Prisoner.png", LegacySpriteCategory.ItemOrCharacter),
            ["watchman.png"] = ("Items/Jobgear/ModernAtlases/watchman.png", LegacySpriteCategory.ItemOrCharacter),
            ["bandit_1.png"] = ("Items/Jobgear/ModernAtlases/bandit_1.png", LegacySpriteCategory.ItemOrCharacter),
            ["bandit_2.png"] = ("Items/Jobgear/ModernAtlases/bandit_2.png", LegacySpriteCategory.ItemOrCharacter),

            // Legacy 512x256 Diving Suits & 512x768 Headgears (bronze-visor diving helmets, diving mask, captain cap, ballistic helmet, health scanner, clown mask, headset)
            ["reg_DivingSuit.png"] = ("Items/Diving/ModernAtlases/reg_DivingSuit.png", LegacySpriteCategory.ItemOrCharacter),
            ["Abyss_DivingSuit.png"] = ("Items/Diving/ModernAtlases/Abyss_DivingSuit.png", LegacySpriteCategory.ItemOrCharacter),
            ["combat_DivingSuit.png"] = ("Items/Diving/ModernAtlases/combat_DivingSuit.png", LegacySpriteCategory.ItemOrCharacter),
            ["RespawnSuit.png"] = ("Items/Diving/ModernAtlases/RespawnSuit.png", LegacySpriteCategory.ItemOrCharacter),
            ["Broken_DivingSuit.png"] = ("Items/Diving/ModernAtlases/Broken_DivingSuit.png", LegacySpriteCategory.ItemOrCharacter),
            ["headgears.png"] = ("Items/Jobgear/ModernAtlases/headgears.png", LegacySpriteCategory.ItemOrCharacter),

            // Legacy-graded modern UI icon/control atlases (eliminates warm khaki/mint buttons on Store, Crew, Upgrades, Repair, Settings, Workshop, Editors)
            ["CampaignUIAtlas2.png"] = ("UI/ModernAdapted/CampaignUIAtlas2.png", LegacySpriteCategory.UI),
            ["CampaignUIAtlas.png"] = ("UI/ModernAdapted/CampaignUIAtlas.png", LegacySpriteCategory.UI),
            ["UIAtlasGeneral.png"] = ("UI/ModernAdapted/UIAtlasGeneral.png", LegacySpriteCategory.UI),
            ["UIAtlasFrames.png"] = ("UI/ModernAdapted/UIAtlasFrames.png", LegacySpriteCategory.UI),
            ["UIAtlasDevices.png"] = ("UI/ModernAdapted/UIAtlasDevices.png", LegacySpriteCategory.UI),
            ["InventoryUIAtlas.png"] = ("UI/ModernAdapted/InventoryUIAtlas.png", LegacySpriteCategory.UI),
            ["SettingsMenuAtlas.png"] = ("UI/ModernAdapted/SettingsMenuAtlas.png", LegacySpriteCategory.UI),

            // Legacy environment textures (exact modern dimensions for background.png/background2.png -> 0 mismatches!)
            ["walldamage.png"] = ("Map/walldamage.png", LegacySpriteCategory.Environment),
            ["visioncircle.png"] = ("Lights/visioncircle.png", LegacySpriteCategory.Environment),
            ["waterbump.png"] = ("UI/waterbump.png", LegacySpriteCategory.Environment),
            ["dustparticles.png"] = ("Map/dustparticles.png", LegacySpriteCategory.Environment),
            ["iceWall.png"] = ("Map/iceWall.png", LegacySpriteCategory.Environment),
            ["background.png"] = ("WorldAdapted/Map/background.png", LegacySpriteCategory.Environment),
            ["background2.png"] = ("WorldAdapted/Map/background2.png", LegacySpriteCategory.Environment),
        };

    // v0.9.11.2: Items whose world Sprite, BrokenSprites, LightSprites, AND InventoryIcon are ALREADY
    // inlaid 1:1 with authentic Legacy art inside WorldAdapted/ atlases. Skipping redundant SpriteOverrides
    // prevents double-overriding, aspect distortion, BrokenSprite mismatches, and Store/Inventory divergence!
    internal static readonly HashSet<string> InlaidWorldSpriteItemIds = new(StringComparer.OrdinalIgnoreCase)
    {
        // Command & Machines (CommandDevices, reactor, oxygengenerator, Engines, Pumps, FabricatorsAndDeconstructors)
        "navterminal", "shuttlenavterminal", "statusmonitor", "sonarmonitor",
        "reactor1", "oxygenerator", "vent",
        "engine", "largeengine", "shuttleengine",
        "pump", "smallpump",
        "fabricator", "deconstructor", "medicalfabricator",
        // Electrical & Logic (signalcomp.png)
        "junctionbox", "battery", "shuttlebattery", "supercapacitor", "chargingdock",
        "batterycell", "fulguriumbatterycell",
        "andcomponent", "addercomponent", "orcomponent", "notcomponent",
        "relaycomponent", "delaycomponent", "signalcheckcomponent", "oscillator", "wificomponent",
        "oxygendetector", "waterdetector", "motiondetector",
        "emergencysiren", "siren", "alarmbuzzer", "fpgacircuit",
        "redwire", "bluewire", "greenwire", "orangewire", "blackwire",
        // Containers & Cabinets (containers.png)
        "steelcabinet", "mediumsteelcabinet", "mediumwindowedsteelcabinet", "securesteelcabinet",
        "medcabinet", "toxcabinet", "suppliescabinet",
        "metalcrate", "explosivecrate", "chemicalcrate",
        // Turrets & Heavy Ordnance (Turrets.png, TurretsAndDepthCharges.png)
        "railgun", "periscope", "depthchargetube", "depthchargeloader", "railgunshell", "nuclearshell",
        // Tools & Handheld Weapons (tools.png, weapons_new.png, InventoryIconAtlas.png)
        "weldingtool", "plasmacutter", "screwdriver", "wrench", "crowbar",
        "handheldsonar", "flashlight", "flare",
        "oxygentank", "weldingfueltank", "oxygenitetank", "extinguisher", "fuelrod", "syringegun",
        "revolver", "harpoongun", "spear", "stunbaton", "stungrenade", "incendiumgrenade",
        "c4block", "compoundn", "volatilecompoundn", "ic4block", "detonator",
        // Doors, Hatches, Buttons, Ladders (door.png, hatch.png, button.png, ladder.png)
        "door", "doorwbuttons", "windoweddoor", "windoweddoorwbuttons",
        "hatch", "hatchwbuttons", "blastdoor", "button", "switch", "ladder",
        // Diving Gear & Headgear (InventoryIconAtlas/2, Diving/ModernAtlases, headgears.png)
        "divingsuit", "abyssdivingsuit", "combatdivingsuit", "respawnsuit", "brokendivingsuit",
        "divingmask", "headset", "idcard", "handcuffs", "bikehorn",
    };

    // Inlaid Legacy machines whose modern animated DecorativeSprites (bellows, laser arms, gears, impellers)
    // sit misaligned on top of the Legacy chassis; suppressing ONLY these preserves sparks, smoke, lights & collisions.
    private static readonly HashSet<string> SuppressDecorativeSpriteItemIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "oxygenerator",
        "fabricator",
        "deconstructor",
        "medicalfabricator",
        "pump",
        "smallpump",
    };

    private static readonly string[] AdaptedIconAtlasFileNames =
    {
        "InventoryIconAtlas.png",
        "InventoryIconAtlas2.png",
        "OutfitIcons.png",
        "headgears.png",
        "Medicines.png",
    };

    internal static bool ShouldSuppressInlaidDecorativeSprites(Item? item)
    {
        if (!LegacyConfig.LegacySprites || item?.Prefab == null || !CanBindItem(item.Prefab)) { return false; }
        return SuppressDecorativeSpriteItemIds.Contains(item.Prefab.Identifier.Value);
    }

    private static bool IsInAdaptedIconAtlas(Sprite? sprite)
    {
        string? fp = sprite?.FilePath?.Value;
        if (string.IsNullOrEmpty(fp)) { return false; }
        string fn = Path.GetFileName(fp.Replace('\\', '/'));
        foreach (string atlas in AdaptedIconAtlasFileNames)
        {
            if (fn.Equals(atlas, StringComparison.OrdinalIgnoreCase)) { return true; }
        }
        return false;
    }

    // Normalized relative-path suffix redirects for Legacy-inlaid & industrial-resynthesized
    // modern World, Door, Button, Lamp, Ladder, Equipment, Outpost, Ruin, and Biome atlases (v0.9.7).
    // Matching by relative path prevents filename collisions (e.g., multiple Biomes/*/LevelWall.png
    // or Legacy's own Content/Items/Door/door.png vs modern Content/Items/Door/door.png).
    private static readonly (string ModernSuffix, string LegacyRelPath, LegacySpriteCategory Category)[] RelativePathRedirects =
    {
        // Direct Legacy-inlaid Doors, Hatches, Buttons, Lamps, Ladders & Electrical (ALL open/closed/welded/broken/pressed states!)
        ("Items/Door/door.png", "WorldAdapted/Items/Door/door.png", LegacySpriteCategory.Environment),
        ("Items/Door/hatch.png", "WorldAdapted/Items/Door/hatch.png", LegacySpriteCategory.Environment),
        ("Items/Door/dockingport.png", "WorldAdapted/Items/Door/dockingport.png", LegacySpriteCategory.Environment),
        ("Items/Door/dockingportlights.png", "WorldAdapted/Items/Door/dockingportlights.png", LegacySpriteCategory.Environment),
        ("Items/Button/button.png", "WorldAdapted/Items/Button/button.png", LegacySpriteCategory.Environment),
        ("Items/Electricity/lamp.png", "WorldAdapted/Items/Electricity/lamp.png", LegacySpriteCategory.Environment),
        ("Items/Electricity/lightsprite.png", "WorldAdapted/Items/Electricity/lightsprite.png", LegacySpriteCategory.Environment),
        ("Items/Electricity/detectors.png", "WorldAdapted/Items/Electricity/detectors.png", LegacySpriteCategory.ItemOrCharacter),
        ("Items/Electricity/signalcomp.png", "WorldAdapted/Items/Electricity/signalcomp.png", LegacySpriteCategory.ItemOrCharacter),
        ("Items/Electricity/PowerDistributor.png", "WorldAdapted/Items/Electricity/PowerDistributor.png", LegacySpriteCategory.ItemOrCharacter),
        ("Items/Electricity/wire.png", "WorldAdapted/Items/Electricity/wire.png", LegacySpriteCategory.ItemOrCharacter),
        ("Items/Electricity/wire2.png", "WorldAdapted/Items/Electricity/wire2.png", LegacySpriteCategory.ItemOrCharacter),
        ("Items/Ladder/ladder.png", "WorldAdapted/Items/Ladder/ladder.png", LegacySpriteCategory.Environment),

        // Industrial-resynthesized Equipment, Containers, Machines, Turrets, Weapons, Tools, Meds & Icons
        ("Items/Containers/containers.png", "WorldAdapted/Items/Containers/containers.png", LegacySpriteCategory.ItemOrCharacter),
        ("Items/Containers/containers2.png", "WorldAdapted/Items/Containers/containers2.png", LegacySpriteCategory.ItemOrCharacter),
        ("Items/Containers/containers2a.png", "WorldAdapted/Items/Containers/containers2a.png", LegacySpriteCategory.ItemOrCharacter),
        ("Items/Containers/Lockers.png", "WorldAdapted/Items/Containers/Lockers.png", LegacySpriteCategory.ItemOrCharacter),
        ("Items/Containers/UnitLoadDevice.png", "WorldAdapted/Items/Containers/UnitLoadDevice.png", LegacySpriteCategory.ItemOrCharacter),
        ("Items/Reactor/reactor.png", "WorldAdapted/Items/Reactor/reactor.png", LegacySpriteCategory.ItemOrCharacter),
        ("Items/Engine/Engines.png", "WorldAdapted/Items/Engine/Engines.png", LegacySpriteCategory.ItemOrCharacter),
        ("Items/Pump/Pumps.png", "WorldAdapted/Items/Pump/Pumps.png", LegacySpriteCategory.ItemOrCharacter),
        ("Items/Pump/Pumps2.png", "WorldAdapted/Items/Pump/Pumps2.png", LegacySpriteCategory.ItemOrCharacter),
        ("Items/OxygenGenerator/oxygengenerator.png", "WorldAdapted/Items/OxygenGenerator/oxygengenerator.png", LegacySpriteCategory.ItemOrCharacter),
        ("Items/Command/CommandDevices.png", "WorldAdapted/Items/Command/CommandDevices.png", LegacySpriteCategory.ItemOrCharacter),
        ("Items/Command/NavUI.png", "WorldAdapted/Items/Command/NavUI.png", LegacySpriteCategory.ItemOrCharacter),
        ("Items/Fabricators/FabricatorsAndDeconstructors.png", "WorldAdapted/Items/Fabricators/FabricatorsAndDeconstructors.png", LegacySpriteCategory.ItemOrCharacter),
        ("Items/Weapons/Turrets.png", "WorldAdapted/Items/Weapons/Turrets.png", LegacySpriteCategory.ItemOrCharacter),
        ("Items/Weapons/TurretsAndDepthCharges.png", "WorldAdapted/Items/Weapons/TurretsAndDepthCharges.png", LegacySpriteCategory.ItemOrCharacter),
        ("Items/Weapons/Loaders.png", "WorldAdapted/Items/Weapons/Loaders.png", LegacySpriteCategory.ItemOrCharacter),
        ("Items/Weapons/weapons_new.png", "WorldAdapted/Items/Weapons/weapons_new.png", LegacySpriteCategory.ItemOrCharacter),
        ("Items/Tools/tools.png", "WorldAdapted/Items/Tools/tools.png", LegacySpriteCategory.ItemOrCharacter),
        ("Items/Medical/Medicines.png", "WorldAdapted/Items/Medical/Medicines.png", LegacySpriteCategory.ItemOrCharacter),
        ("Items/Materials/CraftingElements1.png", "WorldAdapted/Items/Materials/CraftingElements1.png", LegacySpriteCategory.ItemOrCharacter),
        ("Items/Materials/CraftingElements2.png", "WorldAdapted/Items/Materials/CraftingElements2.png", LegacySpriteCategory.ItemOrCharacter),
        ("Items/Materials/Minerals.png", "WorldAdapted/Items/Materials/Minerals.png", LegacySpriteCategory.ItemOrCharacter),
        ("Items/MachineInterface.png", "WorldAdapted/Items/MachineInterface.png", LegacySpriteCategory.ItemOrCharacter),
        ("Items/connectionpanel.png", "WorldAdapted/Items/connectionpanel.png", LegacySpriteCategory.ItemOrCharacter),
        ("Items/InventoryIconAtlas.png", "WorldAdapted/Items/InventoryIconAtlas.png", LegacySpriteCategory.ItemOrCharacter),
        ("Items/InventoryIconAtlas2.png", "WorldAdapted/Items/InventoryIconAtlas2.png", LegacySpriteCategory.ItemOrCharacter),

        // Submarine & Outpost Walls, Floors, Ceilings, Backgrounds, Windows, Deco, Ruins
        ("Map/ExteriorWallsA.png", "WorldAdapted/Map/ExteriorWallsA.png", LegacySpriteCategory.Environment),
        ("Map/ExteriorWallsABack.png", "WorldAdapted/Map/ExteriorWallsABack.png", LegacySpriteCategory.Environment),
        ("Map/LargeInsideWalls.png", "WorldAdapted/Map/LargeInsideWalls.png", LegacySpriteCategory.Environment),
        ("Map/ShuttleWalls.png", "WorldAdapted/Map/ShuttleWalls.png", LegacySpriteCategory.Environment),
        ("Map/FinsA.png", "WorldAdapted/Map/FinsA.png", LegacySpriteCategory.Environment),
        ("Map/SubRearBow3.png", "WorldAdapted/Map/SubRearBow3.png", LegacySpriteCategory.Environment),
        ("Map/SubWindows.png", "WorldAdapted/Map/SubWindows.png", LegacySpriteCategory.Environment),
        ("Map/BackgroundWalls.png", "WorldAdapted/Map/BackgroundWalls.png", LegacySpriteCategory.Environment),
        ("Map/backgroundwalls1.png", "WorldAdapted/Map/backgroundwalls1.png", LegacySpriteCategory.Environment),
        ("Map/backgroundwalls2.png", "WorldAdapted/Map/backgroundwalls2.png", LegacySpriteCategory.Environment),
        ("Map/backgroundwalls3.png", "WorldAdapted/Map/backgroundwalls3.png", LegacySpriteCategory.Environment),
        ("Map/DecorativeVentilation.png", "WorldAdapted/Map/DecorativeVentilation.png", LegacySpriteCategory.Environment),
        ("Map/MiscStructures.png", "WorldAdapted/Map/MiscStructures.png", LegacySpriteCategory.Environment),
        ("Map/MiscStructures2.png", "WorldAdapted/Map/MiscStructures2.png", LegacySpriteCategory.Environment),
        ("Map/SubmarineDeco.png", "WorldAdapted/Map/SubmarineDeco.png", LegacySpriteCategory.Environment),
        ("Map/OutpostExterior01.png", "WorldAdapted/Map/OutpostExterior01.png", LegacySpriteCategory.Environment),
        ("Map/OutpostWall_A.png", "WorldAdapted/Map/OutpostWall_A.png", LegacySpriteCategory.Environment),
        ("Map/OpbgMaintenanceBay.png", "WorldAdapted/Map/OpbgMaintenanceBay.png", LegacySpriteCategory.Environment),
        ("Map/OpbgShop.png", "WorldAdapted/Map/OpbgShop.png", LegacySpriteCategory.Environment),
        ("Map/AlienWallSet1.png", "WorldAdapted/Map/AlienWallSet1.png", LegacySpriteCategory.Environment),
        ("Map/AlienWallSet2.png", "WorldAdapted/Map/AlienWallSet2.png", LegacySpriteCategory.Environment),
        ("Map/AlienRuins_Backgrounds.png", "WorldAdapted/Map/AlienRuins_Backgrounds.png", LegacySpriteCategory.Environment),
        ("Map/AlienRuins_LevelAssets1.png", "WorldAdapted/Map/AlienRuins_LevelAssets1.png", LegacySpriteCategory.Environment),
        ("Map/AlienBackground1.png", "WorldAdapted/Map/AlienBackground1.png", LegacySpriteCategory.Environment),
        ("Map/AlienBackground2.png", "WorldAdapted/Map/AlienBackground2.png", LegacySpriteCategory.Environment),
        ("Map/AlienBackground3.png", "WorldAdapted/Map/AlienBackground3.png", LegacySpriteCategory.Environment),

        // Biome Cave Walls & Edges
        ("Map/Biomes/ColdCaverns/LevelWall.png", "WorldAdapted/Map/Biomes/ColdCaverns/LevelWall.png", LegacySpriteCategory.Environment),
        ("Map/Biomes/ColdCaverns/LevelWallEdge.png", "WorldAdapted/Map/Biomes/ColdCaverns/LevelWallEdge.png", LegacySpriteCategory.Environment),
        ("Map/Biomes/EuropanRidge/LevelWall.png", "WorldAdapted/Map/Biomes/EuropanRidge/LevelWall.png", LegacySpriteCategory.Environment),
        ("Map/Biomes/EuropanRidge/LevelWallEdge.png", "WorldAdapted/Map/Biomes/EuropanRidge/LevelWallEdge.png", LegacySpriteCategory.Environment),
        ("Map/Biomes/AphoticPlateau/LevelWall.png", "WorldAdapted/Map/Biomes/AphoticPlateau/LevelWall.png", LegacySpriteCategory.Environment),
        ("Map/Biomes/AphoticPlateau/LevelWallEdge.png", "WorldAdapted/Map/Biomes/AphoticPlateau/LevelWallEdge.png", LegacySpriteCategory.Environment),
        ("Map/Biomes/BioluminescentCave/LevelWall.png", "WorldAdapted/Map/Biomes/BioluminescentCave/LevelWall.png", LegacySpriteCategory.Environment),
        ("Map/Biomes/BioluminescentCave/LevelWallEdge.png", "WorldAdapted/Map/Biomes/BioluminescentCave/LevelWallEdge.png", LegacySpriteCategory.Environment),
        ("Map/Biomes/CrystalCave/LevelWall.png", "WorldAdapted/Map/Biomes/CrystalCave/LevelWall.png", LegacySpriteCategory.Environment),
        ("Map/Biomes/CrystalCave/LevelWallEdge.png", "WorldAdapted/Map/Biomes/CrystalCave/LevelWallEdge.png", LegacySpriteCategory.Environment),

        // v0.9.12.1 Legacy Lighting radial falloff textures (1024x1024 exact match to modern pointlight_bounce/light):
        // Replaces modern flat bright outer-ring floodlights with authentic Legacy monotonic radial decay globally!
        ("Lights/pointlight_bounce.png", "Adapted/Lights/pointlight_legacy.png", LegacySpriteCategory.Lighting),
        ("Lights/pointlight_bright.png", "Adapted/Lights/pointlight_legacy.png", LegacySpriteCategory.Lighting),
        ("Lights/light.png", "Adapted/Lights/pointlight_legacy.png", LegacySpriteCategory.Lighting),
    };

    // Maps diving suit item identifiers to their upright full-height Legacy standing suit sprites (77x209)
    private static readonly Dictionary<string, string> StandingDivingSuitRelPaths =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["divingsuit"] = "Items/Diving/LegacyStandingSuit_Reg.png",
            ["abyssdivingsuit"] = "Items/Diving/LegacyStandingSuit_Abyss.png",
            ["combatdivingsuit"] = "Items/Diving/LegacyStandingSuit_Combat.png",
            ["respawnsuit"] = "Items/Diving/LegacyStandingSuit_Respawn.png",
            ["brokendivingsuit"] = "Items/Diving/LegacyStandingSuit_Broken.png",
        };



    private static readonly Dictionary<string, ItemSpriteManifestEntry> ItemEntries = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, StructureSpriteManifestEntry> StructureEntries = new(StringComparer.OrdinalIgnoreCase);
    // Dynamic manifest-driven redirects loaded from sprite_manifest.xml <TextureRedirects> (Original Legacy first, then Adapted Legacy, then WorldAdapted)
    // REND-4 (v0.9.12.3): redirect tables are read from content-loading threads (TextureLoader.FromFile prefix) while
    // Init/Dispose run on the main thread. They are therefore published as one immutable snapshot that is replaced
    // atomically (a volatile reference swap) instead of being cleared/refilled in place.
    private sealed class RedirectSnapshot
    {
        public static readonly RedirectSnapshot Empty = new(
            new Dictionary<string, (string, LegacySpriteCategory, bool)>(StringComparer.OrdinalIgnoreCase),
            new Dictionary<string, (string, LegacySpriteCategory, bool)>(StringComparer.OrdinalIgnoreCase),
            vanillaContentRoot: string.Empty, active: false);

        public readonly IReadOnlyDictionary<string, (string RelPath, LegacySpriteCategory Category, bool IsProceduralModern)> PathRedirects;
        public readonly IReadOnlyDictionary<string, (string RelPath, LegacySpriteCategory Category, bool IsProceduralModern)> FileRedirects;
        /// <summary>Absolute "&lt;game&gt;/Content/" prefix (forward slashes) used to scope redirects to the vanilla package.</summary>
        public readonly string VanillaContentRoot;
        public readonly bool Active;
        public readonly ConcurrentDictionary<string, string?> PathCache = new(StringComparer.OrdinalIgnoreCase);

        public RedirectSnapshot WithEmptyCache() => new(this);

        private RedirectSnapshot(RedirectSnapshot source)
        {
            PathRedirects = source.PathRedirects;
            FileRedirects = source.FileRedirects;
            VanillaContentRoot = source.VanillaContentRoot;
            Active = source.Active;
        }

        public RedirectSnapshot(
            Dictionary<string, (string, LegacySpriteCategory, bool)> pathRedirects,
            Dictionary<string, (string, LegacySpriteCategory, bool)> fileRedirects,
            string vanillaContentRoot, bool active)
        {
            PathRedirects = pathRedirects;
            FileRedirects = fileRedirects;
            VanillaContentRoot = vanillaContentRoot;
            Active = active;
        }
    }

    private static volatile bool authenticProfile;
    private static volatile RedirectSnapshot redirects = RedirectSnapshot.Empty;

    /// <summary>
    /// REND-1 (v0.9.12.3): textures owned by the mod. They are only ever drawn by the mod's own draw paths
    /// (sprite overrides, turret crosshairs) and are NEVER assigned to vanilla-owned fields (Sprite.texture,
    /// Sprite.textureRefCounts, LightSource textures). Vanilla-facing textures are created with
    /// <see cref="LoadDetachedTexture"/> and handed over without being tracked here.
    /// </summary>
    private static readonly Dictionary<string, Texture2D> TexturePool = new(StringComparer.OrdinalIgnoreCase);
    private static bool texturePoolActive;
    private static readonly HashSet<string> RuntimeUsedRedirectPaths = new(StringComparer.OrdinalIgnoreCase);
    private static ConditionalWeakTable<Sprite, LegacySpriteOverride> SpriteOverrides = new();

    // v0.9.12.1 Hot-path performance caches: eliminates thousands of per-frame Win32 File.Exists()
    // syscalls and string allocations inside Sprite.Draw -> ApplyLegacyModernContentGrade!
    // PR-3: both caches are written from TextureLoader.FromFile (content loading thread "Load", Task.Run texture
    // generation) and read/written from Sprite.Draw on the main thread → must be thread-safe.
    private static readonly ConcurrentDictionary<string, bool> FileExistsCache = new(StringComparer.OrdinalIgnoreCase);
    // REND-4: the resolved-path cache is a generation object swapped atomically, so a loader thread that resolved a
    // path against an older snapshot/settings can only write into the discarded generation.
    private static ConditionalWeakTable<Sprite, StrongBox<byte>> ModernGradeCache = new();
    private static readonly StrongBox<byte> GradeSkipBox = new(0);
    private static readonly StrongBox<byte> GradeApplyBox = new(1);

    private static bool CachedFileExists(string path)
    {
        if (string.IsNullOrEmpty(path)) { return false; }
        return FileExistsCache.GetOrAdd(path, static p => File.Exists(p));
    }

    internal static void InvalidateHotPathCaches()
    {
        RedirectSnapshot snapshot;
        do
        {
            snapshot = redirects;
        } while (Interlocked.CompareExchange(ref redirects, snapshot.WithEmptyCache(), snapshot) != snapshot);
        ModernGradeCache = new ConditionalWeakTable<Sprite, StrongBox<byte>>();
    }

    private static readonly AccessTools.FieldRef<Sprite, Vector2> OffsetField =
        AccessTools.FieldRefAccess<Sprite, Vector2>("offset");


    public static int MappedItemCount => ItemEntries.Count;
    public static int MappedStructureCount => StructureEntries.Count;
    public static int ManifestTextureRedirectCount => redirects.PathRedirects.Count;
    public static int BoundSpriteCount { get; private set; }
    public static int TexturePoolCount { get { lock (TexturePool) { return TexturePool.Count; } } }
    public static int RuntimeUsedRedirectCount { get { lock (RuntimeUsedRedirectPaths) { return RuntimeUsedRedirectPaths.Count; } } }

    public static void Init()
    {
        ItemEntries.Clear();
        StructureEntries.Clear();
        redirects = RedirectSnapshot.Empty;
        lock (RuntimeUsedRedirectPaths) { RuntimeUsedRedirectPaths.Clear(); }
        FileExistsCache.Clear();
        InvalidateHotPathCaches();
        BoundSpriteCount = 0;
        if (LegacyPaths.HasCollection) LoadSpriteManifest();
        ExperimentalArtCache.Activate();
        LoadInventoryIconIndex();
    }

    public static void OnContentLoaded()
    {
        ExperimentalArtCache.RefreshOwners();
        texturePoolActive = true;
        BindAllPrefabSprites();
        OnRedirectSettingsChanged();
        LegacyHumanHeadDepthPatch.RefreshAllHumanHeadDepths();
    }

    internal static void ChangeArtProfile()
    {
        bool loaded=texturePoolActive;
        Dispose();Init();
        if(loaded)OnContentLoaded();
    }
    internal static void RefreshArtOwners()
    {
        // Owner membership/import can change without altering the packaged Classic art.
        // Release borrowed resident textures only between frames, before rebuilding the table.
        ClearDrawBindings();
        ExperimentalArtCache.RefreshOwners();
        OnRedirectSettingsChanged();
    }

    public static void OnSettingChanged()
    {
        OnRedirectSettingsChanged();
        LegacyHumanHeadDepthPatch.RefreshAllHumanHeadDepths();
    }

    private static void LoadSpriteManifest()
    {
        string path = LegacyPaths.SpriteManifestPath;
        if (!File.Exists(path))
        {
            LegacyLogger.Warning($"Legacy sprite_manifest.xml not found at: {path}");
            return;
        }

        var pathRedirects = new Dictionary<string, (string, LegacySpriteCategory, bool)>(StringComparer.OrdinalIgnoreCase);
        var fileRedirects = new Dictionary<string, (string, LegacySpriteCategory, bool)>(StringComparer.OrdinalIgnoreCase);
        try
        {
            XDocument doc = XDocument.Load(path);
            authenticProfile = (string?)doc.Root?.Attribute("qualityProfile") == "Authentic";
            foreach (XElement el in doc.Descendants("Item"))
            {
                string? id = el.Attribute("id")?.Value;
                if (string.IsNullOrWhiteSpace(id)) { continue; }

                var entry = new ItemSpriteManifestEntry
                {
                    SeparateWorld = (string?)el.Attribute("worldBinding") == "sprite",
                    MainTexture = ResolveIfExists(el.Attribute("texture")?.Value),
                    MainRect = ParseRect(el.Attribute("sourcerect")?.Value),
                    InvTexture = ResolveIfExists(el.Attribute("invtexture")?.Value),
                    InvRect = ParseRect(el.Attribute("invsourcerect")?.Value),
                    BarrelTexture = ResolveIfExists(el.Attribute("barreltexture")?.Value),
                    CrosshairTexture = ResolveIfExists(el.Attribute("crosshairtexture")?.Value),
                    CrosshairRect = ParseRect(el.Attribute("crosshairsourcerect")?.Value),
                    DisabledCrosshairTexture = ResolveIfExists(el.Attribute("disabledcrosshairtexture")?.Value),
                    DisabledCrosshairRect = ParseRect(el.Attribute("disabledcrosshairsourcerect")?.Value),
                };
                ItemEntries[id] = entry;
            }

            foreach (XElement el in doc.Descendants("Structure"))
            {
                string? id = el.Attribute("id")?.Value;
                string? tex = ResolveIfExists(el.Attribute("texture")?.Value);
                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(tex)) { continue; }

                StructureEntries[id] = new StructureSpriteManifestEntry
                {
                    Texture = tex,
                    AtlasLayers = (bool?)el.Attribute("atlasLayers") ?? false,
                    SourceRect = ParseRect(el.Attribute("sourcerect")?.Value)
                };
            }

            foreach (XElement el in doc.Descendants("Redirect"))
            {
                string? modernPath = el.Attribute("modernPath")?.Value;
                string? legacyPath = el.Attribute("legacyPath")?.Value;
                string? catStr = el.Attribute("category")?.Value;
                string? sourceType = el.Attribute("sourceType")?.Value;
                bool matchByFile = string.Equals(el.Attribute("matchByFileName")?.Value, "true", StringComparison.OrdinalIgnoreCase);
                if (string.IsNullOrWhiteSpace(modernPath) || string.IsNullOrWhiteSpace(legacyPath)) { continue; }
                if (ResolveIfExists(legacyPath) == null) { continue; }

                LegacySpriteCategory cat = catStr switch
                {
                    "Environment" => LegacySpriteCategory.Environment,
                    "UI" => LegacySpriteCategory.UI,
                    "Lighting" => LegacySpriteCategory.Lighting,
                    _ => LegacySpriteCategory.ItemOrCharacter
                };
                bool isProcedural = string.Equals(sourceType, "ProcedurallyAdaptedModern", StringComparison.OrdinalIgnoreCase);
                string normModern = NormalizeRelativeTexturePath(modernPath);
                if (!string.IsNullOrEmpty(normModern) && !pathRedirects.ContainsKey(normModern))
                {
                    pathRedirects[normModern] = (legacyPath, cat, isProcedural);
                }
                if (matchByFile)
                {
                    string fn = Path.GetFileName(normModern);
                    if (!string.IsNullOrEmpty(fn) && !fileRedirects.ContainsKey(fn))
                    {
                        fileRedirects[fn] = (legacyPath, cat, isProcedural);
                    }
                }
            }

            string vanillaRoot = Path.GetFullPath("Content").Replace('\\', '/').TrimEnd('/') + "/";
            redirects = new RedirectSnapshot(pathRedirects, fileRedirects, vanillaRoot, active: true);
            InvalidateHotPathCaches();
            LegacyLogger.Info($"LegacySpriteManager loaded manifest: {ItemEntries.Count} items, {StructureEntries.Count} structures, {pathRedirects.Count} texture redirects (scoped to the vanilla package).");
        }
        catch (Exception ex)
        {
            LegacyLogger.Error("Failed to parse sprite_manifest.xml", ex);
        }
    }

    private static void BindLocationAndToolSprites()
    {
        foreach (LocationType location in LocationType.Prefabs)
        {
            if (location.ContentPackage != ContentPackageManager.VanillaCorePackage) { continue; }
            string? file = location.Identifier.Value.ToLowerInvariant() switch
            {
                "none" => "beaconbackground.jpg",
                "city" => "citybackground.jpg",
                "military" => "militarybackground.jpg",
                "research" => "researchbackground.jpg",
                _ => null
            };
            if (file == null) { continue; }
            // In 1.15.38.1 GetPortrait indexes the prefab's array modulo its length.
            Sprite first = location.GetPortrait(0);
            if (first == null) { continue; }
            int seed = 0;
            Sprite portrait = first;
            do
            {
                RegisterSpriteOverride(portrait, Path.Combine(LegacyPaths.LegacyMap, file),
                    null, true, LegacySpriteCategory.UI);
                portrait = location.GetPortrait(++seed);
            } while (portrait != first);
        }

        string flames = Path.Combine(LegacyPaths.LegacyParticles, "flames.png");
        foreach (ParticlePrefab particle in ParticlePrefab.Prefabs)
        {
            if (particle.ContentPackage != ContentPackageManager.VanillaCorePackage) { continue; }
            string id = particle.Identifier.Value;
            if (id != "weld" && id != "plasma" && id != "largeplasma") { continue; }
            var crop = new Rectangle(0, id == "weld" ? 0 : 64, 128, 64);
            foreach (Sprite sprite in particle.Sprites)
            {
                SpriteOverrides.Remove(sprite);
                SpriteOverrides.Add(sprite, new LegacySpriteOverride(flames, crop, false, LegacySpriteCategory.Environment)
                {
                    ParticleOrigin = new Vector2(id == "largeplasma" ? 0f : 0.15f * crop.Width, crop.Height / 2f)
                });
            }
        }
    }

    public static void BindAllPrefabSprites()
    {
        SpriteOverrides = new ConditionalWeakTable<Sprite, LegacySpriteOverride>();
        iconBindings = new();
        BindLocationAndToolSprites();
        int bound = 0;

        foreach (ItemPrefab prefab in ItemPrefab.Prefabs)
        {
            if (prefab == null) { continue; }
            string id = prefab.Identifier.Value;
            if (!CanBindItem(prefab)) { continue; }
            BindInventoryPictures(prefab);
            if (id == "legacy_railgunloader") { id = "railgunloader"; }
            if (!ItemEntries.TryGetValue(id, out var entry)) { continue; }

            // v0.9.11.2: Items already inlaid 1:1 into WorldAdapted/ atlases get authentic Legacy art across
            // world Sprite, BrokenSprites, LightSprites, InventoryIcon, Store, Fabricator & SubEditor directly
            // via TextureLoader redirects — skip redundant SpriteOverrides so aspect/damage/icon stay 100% consistent!
            if (InlaidWorldSpriteItemIds.Contains(id))
            {
                if (entry.SeparateWorld && prefab.Sprite != null && entry.MainTexture != null)
                {
                    RegisterSpriteOverride(prefab.Sprite, entry.MainTexture, entry.MainRect, true, LegacySpriteCategory.ItemOrCharacter);
                    bound++;
                }
                continue;
            }

            if (prefab.Sprite != null && !string.IsNullOrEmpty(entry.MainTexture))
            {
                RegisterSpriteOverride(prefab.Sprite, entry.MainTexture, entry.MainRect, preserveAspect: true, LegacySpriteCategory.ItemOrCharacter);
                bound++;
            }

            // Never clobber a 64x64 InventoryIcon in an already-adapted icon atlas with an arbitrary raw world sprite!
            if (prefab.InventoryIcon != null)
            {
                if (!string.IsNullOrEmpty(entry.InvTexture))
                {
                    RegisterSpriteOverride(prefab.InventoryIcon, entry.InvTexture, entry.InvRect, preserveAspect: true, LegacySpriteCategory.ItemOrCharacter);
                    bound++;
                }
                else if (!IsInAdaptedIconAtlas(prefab.InventoryIcon) && !string.IsNullOrEmpty(entry.MainTexture))
                {
                    RegisterSpriteOverride(prefab.InventoryIcon, entry.MainTexture, entry.MainRect, preserveAspect: true, LegacySpriteCategory.ItemOrCharacter);
                    bound++;
                }
            }

            // Bind BrokenSprites on non-inlaid SpriteOverride items unconditionally so damaged states never snap back to vanilla!
            if (prefab.BrokenSprites != null && !string.IsNullOrEmpty(entry.MainTexture))
            {
                foreach (BrokenItemSprite broken in prefab.BrokenSprites)
                {
                    if (broken?.Sprite != null)
                    {
                        RegisterSpriteOverride(broken.Sprite, entry.MainTexture, entry.MainRect, preserveAspect: true, LegacySpriteCategory.ItemOrCharacter);
                        bound++;
                    }
                }
            }

            // Bind ContainedSprites for non-diving-suit SpriteOverride items
            if (prefab.ContainedSprites != null && !string.IsNullOrEmpty(entry.MainTexture) && !StandingDivingSuitRelPaths.ContainsKey(id))
            {
                foreach (ContainedItemSprite contained in prefab.ContainedSprites)
                {
                    if (contained?.Sprite != null)
                    {
                        RegisterSpriteOverride(contained.Sprite, entry.MainTexture, entry.MainRect, preserveAspect: true, LegacySpriteCategory.ItemOrCharacter);
                        bound++;
                    }
                }
            }
        }

        foreach (StructurePrefab prefab in StructurePrefab.Prefabs)
        {
            if (prefab == null) { continue; }
            string id = prefab.Identifier.Value;
            // An atlas redirect already supplies each native crop, including the independent back layer.
            if (prefab.ContentPackage != ContentPackageManager.VanillaCorePackage ||
                !StructureEntries.TryGetValue(id, out var entry) || entry.AtlasLayers) { continue; }

            if (prefab.Sprite != null && !string.IsNullOrEmpty(entry.Texture))
            {
                RegisterSpriteOverride(prefab.Sprite, entry.Texture, entry.SourceRect, preserveAspect: false, LegacySpriteCategory.Environment);
                bound++;
            }
            if (prefab.BackgroundSprite != null && !string.IsNullOrEmpty(entry.Texture))
            {
                RegisterSpriteOverride(prefab.BackgroundSprite, entry.Texture, entry.SourceRect, preserveAspect: false, LegacySpriteCategory.Environment);
                bound++;
            }
        }

        // Also bind Turret.BarrelSprite on any already-instantiated items (hot-load support!)
        try
        {
            foreach (Item item in Item.ItemList)
            {
                if (item == null || item.Removed) { continue; }
                Turret? turret = item.GetComponent<Turret>();
                if (turret != null)
                {
                    BindTurretSprites(turret);
                }
            }
        }
        catch { }

        BindLegacyDivingSuitPlacement(ref bound);

        BoundSpriteCount = bound;
        LegacyLogger.Info($"LegacySpriteManager bound {bound} Item/Structure/Broken/Contained/DivingSuit prefab sprites.");
    }

    /// <summary>
    /// Restores Barotrauma Legacy's upright open-airlock diving suit presentation while keeping modern
    /// divingsuitlocker oxygen refill, wiring, interaction, and bot AI 100% intact:
    /// - Replaces bulky windowed divingsuitlocker / divingsuitlockerwrecked cabinets with minimalist dark
    ///   industrial steel airlock mounting brackets (LegacySuitBracket.png / LegacySuitBracketWrecked.png).
    /// - Binds diving suit world sprites AND vertical/windowed ContainedSprites to upright full-height
    ///   Legacy standing diving suits (77x209 matching Diving Suit Behind Window 1:1).
    /// </summary>
    private static void BindLegacyDivingSuitPlacement(ref int bound)
    {
        string bracketPath = LegacyPaths.ResolveLegacy("Items/Containers/LegacySuitBracket.png");
        string wreckedBracketPath = LegacyPaths.ResolveLegacy("Items/Containers/LegacySuitBracketWrecked.png");

        foreach (ItemPrefab prefab in ItemPrefab.Prefabs)
        {
            if (prefab == null || !CanBindItem(prefab)) { continue; }
            string id = prefab.Identifier.Value;

            if (id.Equals("divingsuitlocker", StringComparison.OrdinalIgnoreCase) && File.Exists(bracketPath) && prefab.Sprite != null)
            {
                RegisterSpriteOverride(prefab.Sprite, bracketPath, null, preserveAspect: false, LegacySpriteCategory.Environment);
                bound++;
                continue;
            }

            if (id.Equals("divingsuitlockerwrecked", StringComparison.OrdinalIgnoreCase) && File.Exists(wreckedBracketPath) && prefab.Sprite != null)
            {
                RegisterSpriteOverride(prefab.Sprite, wreckedBracketPath, null, preserveAspect: false, LegacySpriteCategory.Environment);
                bound++;
                continue;
            }

            if (StandingDivingSuitRelPaths.TryGetValue(id, out string? suitRel))
            {
                string standingFull = LegacyPaths.ResolveLegacy(suitRel);
                if (!File.Exists(standingFull)) { continue; }

                // Regular loose, cargo and horizontal sprites use the original suit laid into its
                // native page. Vertical and windowed racks retain their dedicated standing geometry.
                if (prefab.ContainedSprites != null)
                {
                    foreach (ContainedItemSprite contained in prefab.ContainedSprites)
                    {
                        if (contained?.Sprite == null) { continue; }
                        bool isVerticalOrWindow = contained.AllowedContainerTags.Any(t =>
                            t.Value.Equals("divingsuitcontainerwindow", StringComparison.OrdinalIgnoreCase) ||
                            t.Value.Equals("divingsuitcontainervertical", StringComparison.OrdinalIgnoreCase));
                        if (isVerticalOrWindow)
                        {
                            RegisterSpriteOverride(contained.Sprite, standingFull, null, preserveAspect: true, LegacySpriteCategory.ItemOrCharacter);
                            bound++;
                        }
                    }
                }
            }
        }
    }

    public static void BindTurretSprites(Turret turret)
    {
        if (turret?.Item?.Prefab == null || !CanBindItem(turret.Item.Prefab)) { return; }
        string id = turret.Item.Prefab.Identifier.Value;
        // Skip redundant BarrelSprite override when barrel is already inlaid 1:1 in WorldAdapted/Items/Weapons/Turrets.png
        if (InlaidWorldSpriteItemIds.Contains(id)) { return; }
        if (!ItemEntries.TryGetValue(id, out var entry)) { return; }

        if (turret.BarrelSprite != null && !string.IsNullOrEmpty(entry.BarrelTexture))
        {
            RegisterSpriteOverride(turret.BarrelSprite, entry.BarrelTexture, null, preserveAspect: true, LegacySpriteCategory.ItemOrCharacter);
        }
    }

    public static bool TryGetTurretCrosshair(Item item, bool readyToFire, out Texture2D? tex, out Rectangle rect)
    {
        tex = null;
        rect = Rectangle.Empty;
        if (item?.Prefab == null || !CanBindItem(item.Prefab)) { return false; }

        string id = item.Prefab.Identifier.Value;
        if (!ItemEntries.TryGetValue(id, out var entry))
        {
            // Fallback to railgun's iconic Legacy crosshair for all modern turrets (pulse laser, chaingun, flak, coilgun)
            if (!ItemEntries.TryGetValue("railgun", out entry)) { return false; }
        }

        string? path = readyToFire ? (entry.CrosshairTexture ?? entry.DisabledCrosshairTexture) : (entry.DisabledCrosshairTexture ?? entry.CrosshairTexture);
        Rectangle? src = readyToFire ? entry.CrosshairRect : entry.DisabledCrosshairRect;
        if (string.IsNullOrEmpty(path)) { return false; }

        tex = GetOrLoadTexture(path);
        if (tex == null) { return false; }
        rect = src ?? new Rectangle(0, 0, tex.Width, tex.Height);
        return true;
    }

    private static bool CanBindItem(ItemPrefab prefab) =>
        prefab.ContentPackage == ContentPackageManager.VanillaCorePackage ||
        (prefab.Identifier == "legacy_railgunloader" &&
         string.Equals(Path.GetFullPath(prefab.ContentFile.Path.Value), Path.GetFullPath(Path.Combine(LegacyPaths.ContentDir,
             "UniqueLegacy", "LegacyFleetItems.xml")), StringComparison.OrdinalIgnoreCase));

    private static void RegisterSpriteOverride(
        Sprite sprite,
        string texturePath,
        Rectangle? sourceRect,
        bool preserveAspect,
        LegacySpriteCategory category)
    {
        SpriteOverrides.Remove(sprite);
        SpriteOverrides.Add(sprite, new LegacySpriteOverride(texturePath, sourceRect, preserveAspect, category));
    }

    private static bool IsCategoryEnabled(LegacySpriteCategory category) => category switch
    {
        LegacySpriteCategory.ItemOrCharacter => LegacyConfig.LegacySprites,
        LegacySpriteCategory.Environment => LegacyConfig.LegacyEnvironment,
        LegacySpriteCategory.UI => LegacyConfig.LegacyUI,
        LegacySpriteCategory.Lighting => LegacyConfig.LegacyLighting,
        _ => false
    };

    private static string NormalizeRelativeTexturePath(string rawPath)
    {
        string norm = rawPath.Trim().Replace('\\', '/');
        int contentIdx = norm.LastIndexOf("/Content/", StringComparison.OrdinalIgnoreCase);
        if (contentIdx >= 0)
        {
            norm = norm.Substring(contentIdx + "/Content/".Length);
        }
        else if (norm.StartsWith("Content/", StringComparison.OrdinalIgnoreCase))
        {
            norm = norm.Substring("Content/".Length);
        }
        return norm.TrimStart('/');
    }

    /// <summary>
    /// Section 10 (v0.9.12.3): redirects only apply to files of the vanilla content package
    /// ("Content/..." relative to the game folder, or an absolute path inside &lt;game&gt;/Content/).
    /// Same-named textures of other mods (LocalMods, Workshop) are never replaced implicitly.
    /// </summary>
    internal static bool IsVanillaContentPath(string path, string vanillaContentRoot)
    {
        if (string.IsNullOrWhiteSpace(path)) { return false; }
        string norm = path.Trim().Replace('\\', '/');
        if (norm.StartsWith("./", StringComparison.Ordinal)) { norm = norm.Substring(2); }
        if (string.IsNullOrEmpty(vanillaContentRoot)) { return false; }
        if (!Path.IsPathRooted(norm) && !norm.StartsWith("Content/", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        try
        {
            string gameRoot = Path.GetDirectoryName(vanillaContentRoot.TrimEnd('/'))!;
            string full = Path.GetFullPath(norm, gameRoot).Replace('\\', '/');
            return full.StartsWith(vanillaContentRoot, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    public static bool TryGetTexturePathRedirect(string originalPath, out string legacyFullPath)
    {
        legacyFullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(originalPath)) { return false; }
        // REND-4: read the snapshot once; after Dispose it is the inactive Empty snapshot (no redirects).
        RedirectSnapshot snapshot = redirects;
        if (!snapshot.Active) { return false; }

        if (LegacyConfig.LegacyStyledModernContent && LegacyConfig.LegacySprites &&
            ExperimentalArtCache.TryExternal(originalPath,out legacyFullPath)) { return true; }
        ConcurrentDictionary<string, string?> cache = snapshot.PathCache;
        if (cache.TryGetValue(originalPath, out string? cachedTarget))
        {
            if (string.IsNullOrEmpty(cachedTarget)) { return false; }
            legacyFullPath = cachedTarget;
            return true;
        }

        string? resolved = ResolveTexturePathRedirectUncached(originalPath, snapshot);
        if (LegacyConfig.LegacyStyledModernContent && ExperimentalArtCache.Enabled)
        {
            if (resolved != null) { resolved = ExperimentalArtCache.ForClassic(resolved); }
        }
        if (cache.Count < 8192)
        {
            cache.TryAdd(originalPath, resolved);
        }
        if (string.IsNullOrEmpty(resolved)) { return false; }
        legacyFullPath = resolved;
        return true;
    }

    private static string? ResolveTexturePathRedirectUncached(string originalPath, RedirectSnapshot snapshot)
    {
        if (originalPath.Contains("BarotraumaLegacyRestoration", StringComparison.OrdinalIgnoreCase)) { return null; }
        if (!IsVanillaContentPath(originalPath, snapshot.VanillaContentRoot)) { return null; }

        string normRel = NormalizeRelativeTexturePath(originalPath);
        string fileName = Path.GetFileName(normRel);

        // 0. Check manifest-driven <TextureRedirects> (Original Legacy first, then Adapted Legacy, then WorldAdapted/UI)
        if (!string.IsNullOrEmpty(normRel) && snapshot.PathRedirects.TryGetValue(normRel, out var mEntry))
        {
            if (!IsCategoryEnabled(mEntry.Category)) { return null; }
            if (mEntry.IsProceduralModern && !LegacyConfig.LegacyStyledModernContent && mEntry.Category == LegacySpriteCategory.ItemOrCharacter)
            {
                return null;
            }
            string full = LegacyPaths.ResolveLegacy(mEntry.RelPath);
            if (CachedFileExists(full))
            {

                return full;
            }
        }

        if (!string.IsNullOrEmpty(fileName) && snapshot.FileRedirects.TryGetValue(fileName, out var mfEntry))
        {
            if (!IsCategoryEnabled(mfEntry.Category)) { return null; }
            if (mfEntry.IsProceduralModern && !LegacyConfig.LegacyStyledModernContent && mfEntry.Category == LegacySpriteCategory.ItemOrCharacter)
            {
                return null;
            }
            string full = LegacyPaths.ResolveLegacy(mfEntry.RelPath);
            if (CachedFileExists(full))
            {

                return full;
            }
        }

        // 1. Built-in relative path suffix fallback redirects
        string norm = originalPath.Replace('\\', '/');
        foreach (var entry in RelativePathRedirects)
        {
            if (!norm.EndsWith(entry.ModernSuffix, StringComparison.OrdinalIgnoreCase)) { continue; }
            if (!IsCategoryEnabled(entry.Category)) { return null; }
            if (!LegacyConfig.LegacyStyledModernContent && entry.Category == LegacySpriteCategory.ItemOrCharacter &&
                !entry.ModernSuffix.Contains("Door/", StringComparison.OrdinalIgnoreCase) &&
                !entry.ModernSuffix.Contains("Button/", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            string full = LegacyPaths.ResolveLegacy(entry.LegacyRelPath);
            if (CachedFileExists(full))
            {
                return full;
            }
            return null;
        }

        // 2. Built-in exact filename fallback redirects
        if (DirectFilenameRedirects.TryGetValue(fileName, out var target))
        {
            if (!IsCategoryEnabled(target.Category)) { return null; }

            string full = LegacyPaths.ResolveLegacy(target.RelPath);
            if (CachedFileExists(full))
            {
                return full;
            }
        }
        return null;
    }


    public static bool TryDrawSpriteOverride(
        Sprite sprite,
        ISpriteBatch spriteBatch,
        Vector2 pos,
        Color color,
        Vector2 origin,
        float rotate,
        Vector2 scale,
        SpriteEffects spriteEffect,
        float? depth)
    {
        if (LegacyConfig.LegacySprites && Rendering.HistoricalLightSprite.ConsoleAtlas is { } atlas &&
            Rendering.HistoricalItemDraw.ConsoleCell(sprite) is { } compact && GetOrLoadTexture(atlas) is { } material)
        {
            var ratio = compact.Size.ToVector2() / sprite.SourceRect.Size.ToVector2();
            spriteBatch.Draw(material, pos + OffsetField(sprite), compact, color, sprite.rotation + rotate,
                origin * ratio, scale / ratio, spriteEffect, depth ?? sprite.Depth);
            return true;
        }
        if (!SpriteOverrides.TryGetValue(sprite, out LegacySpriteOverride? ov))
        {
            if (InventoryPictureScope.Active && TryGetInventoryPicture(sprite, null, out var picture, out var source))
            {
                spriteBatch.Draw(picture, pos + OffsetField(sprite), source, color, sprite.rotation + rotate,
                    origin, scale, spriteEffect, depth ?? sprite.Depth);
                return true;
            }
            return false;
        }

        if (!IsCategoryEnabled(ov.Category)) { return false; }

        if (!ov.LoadAttempted || (ov.CachedTexture != null && ov.CachedTexture.IsDisposed))
        {
            ov.CachedTexture = GetOrLoadTexture(ov.TexturePath);
            ov.LoadAttempted = ov.CachedTexture != null;
            if (ov.CachedTexture != null)
            {
                Rectangle texBounds = new Rectangle(0, 0, ov.CachedTexture.Width, ov.CachedTexture.Height);
                ov.ResolvedSourceRect = ov.ExplicitSourceRect.HasValue
                    ? Rectangle.Intersect(ov.ExplicitSourceRect.Value, texBounds)
                    : texBounds;
            }
        }

        if (ov.CachedTexture == null || ov.ResolvedSourceRect.Width <= 0 || ov.ResolvedSourceRect.Height <= 0)
        {
            return false;
        }

        Rectangle origRect = sprite.SourceRect;
        float origW = Math.Max(1f, origRect.Width);
        float origH = Math.Max(1f, origRect.Height);
        float legW = ov.ResolvedSourceRect.Width;
        float legH = ov.ResolvedSourceRect.Height;

        if (ov.ParticleOrigin is Vector2 particleOrigin)
        {
            spriteBatch.Draw(ov.CachedTexture, pos + OffsetField(sprite), ov.ResolvedSourceRect, color,
                sprite.rotation + rotate, particleOrigin, scale, spriteEffect, depth ?? sprite.Depth);
            return true;
        }

        Vector2 compScale;
        if (ov.PreserveAspect)
        {
            float uniform = Math.Min(origW / legW, origH / legH);
            compScale = new Vector2(uniform, uniform);
        }
        else
        {
            compScale = new Vector2(origW / legW, origH / legH);
        }

        Vector2 adaptedOrigin = new Vector2(
            origin.X * (legW / origW),
            origin.Y * (legH / origH));

        spriteBatch.Draw(
            ov.CachedTexture,
            pos + OffsetField(sprite),
            ov.ResolvedSourceRect,
            color,
            sprite.rotation + rotate,
            adaptedOrigin,
            scale * compScale,
            spriteEffect,
            depth ?? sprite.Depth);

        return true;
    }

    public static bool TryGetTiledOverride(Sprite sprite, out Texture2D? tex, out Rectangle srcRect)
    {
        tex = null;
        srcRect = Rectangle.Empty;
        if (!SpriteOverrides.TryGetValue(sprite, out LegacySpriteOverride? ov))
        {
            return false;
        }
        if (!IsCategoryEnabled(ov.Category)) { return false; }

        if (!ov.LoadAttempted || (ov.CachedTexture != null && ov.CachedTexture.IsDisposed))
        {
            ov.CachedTexture = GetOrLoadTexture(ov.TexturePath);
            ov.LoadAttempted = ov.CachedTexture != null;
            if (ov.CachedTexture != null)
            {
                Rectangle texBounds = new Rectangle(0, 0, ov.CachedTexture.Width, ov.CachedTexture.Height);
                ov.ResolvedSourceRect = ov.ExplicitSourceRect.HasValue
                    ? Rectangle.Intersect(ov.ExplicitSourceRect.Value, texBounds)
                    : texBounds;
            }
        }
        if (ov.CachedTexture == null || ov.ResolvedSourceRect.Width <= 0 || ov.ResolvedSourceRect.Height <= 0)
        {
            return false;
        }
        tex = ov.CachedTexture;
        srcRect = ov.ResolvedSourceRect;
        return true;
    }

    /// <summary>
    /// Applies Legacy's cold, desaturated steel-blue industrial palette grading to modern-only world sprites
    /// so modern content blends seamlessly alongside restored Legacy assets.
    /// v0.9.12.1: Zero-allocation, zero-syscall O(1) per-sprite decision cache (cuts Sprite.Draw hot-path
    /// overhead by >1000x on large submarines like Vellamo!).
    /// </summary>
    public static Color ApplyLegacyModernContentGrade(Sprite sprite, Color color)
    {
        if (authenticProfile || !LegacyConfig.LegacyStyledModernContent) { return color; }
        Screen? selected = Screen.Selected;
        if (selected != GameMain.GameScreen && selected != GameMain.SubEditorScreen) { return color; }

        if (!ModernGradeCache.TryGetValue(sprite, out StrongBox<byte>? decision))
        {
            decision = ComputeModernGradeEligibility(sprite) ? GradeApplyBox : GradeSkipBox;
            ModernGradeCache.AddOrUpdate(sprite, decision);
        }
        if (decision.Value == 0) { return color; }

        // Cool desaturated steel-blue tonal shift (reduces modern warm orange/tan tint toward Legacy cold slate)
        float lum = (0.299f * color.R + 0.587f * color.G + 0.114f * color.B);
        float r = MathHelper.Lerp(color.R, lum, 0.24f) * 0.88f;
        float g = MathHelper.Lerp(color.G, lum, 0.20f) * 0.94f;
        float b = MathHelper.Lerp(color.B, lum, 0.16f) * 1.03f;

        return new Color(
            (byte)MathHelper.Clamp(r, 0f, 255f),
            (byte)MathHelper.Clamp(g, 0f, 255f),
            (byte)MathHelper.Clamp(b, 0f, 255f),
            color.A);
    }

    private static bool ComputeModernGradeEligibility(Sprite sprite)
    {
        if (SpriteOverrides.TryGetValue(sprite, out _)) { return false; }

        string? file = sprite.FilePath?.Value;
        if (string.IsNullOrEmpty(file) || !IsVanillaContentPath(file, redirects.VanillaContentRoot)) { return false; }
        // Do not alter UI, HUD, Lights, Particles, or already-Legacy/WorldAdapted textures (prevents double-darkening!)
        if (TryGetTexturePathRedirect(file, out _)) { return false; }
        if (file.Contains("BarotraumaLegacyRestoration", StringComparison.OrdinalIgnoreCase) ||
            file.Contains("/UI/", StringComparison.OrdinalIgnoreCase) ||
            file.Contains("\\UI\\", StringComparison.OrdinalIgnoreCase) ||
            file.Contains("/Lights/", StringComparison.OrdinalIgnoreCase) ||
            file.Contains("\\Lights\\", StringComparison.OrdinalIgnoreCase) ||
            file.Contains("/Particles/", StringComparison.OrdinalIgnoreCase) ||
            file.Contains("\\Particles\\", StringComparison.OrdinalIgnoreCase) ||
            file.Contains("/Characters/Human/", StringComparison.OrdinalIgnoreCase) ||
            file.Contains("\\Characters\\Human\\", StringComparison.OrdinalIgnoreCase) ||
            file.Contains("MedUI", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        return true;
    }

    /// <summary>
    /// Called when a setting that affects texture redirects changes.
    /// REND-1 (v0.9.12.3): v0.9.11.x–v0.9.12.2 additionally tried to swap the textures of already loaded vanilla
    /// sprites and of Sprite.textureRefCounts with textures from <see cref="TexturePool"/>. That code cast the
    /// vanilla field Sprite.list (List&lt;WeakReference&lt;Sprite&gt;&gt; in 1.15.38.1) to IEnumerable&lt;Sprite&gt;,
    /// failed, and returned before swapping anything, so it never ran in a shipped build. It also would have handed
    /// mod-owned textures to vanilla reference counting (vanilla disposes Sprite.texture when the last sprite of a
    /// path is removed). It has been removed instead of being activated, so the visual result of the tested
    /// builds is unchanged: redirects apply to textures loaded after the plugin was initialised (TextureLoader
    /// redirect) and to sprites drawn through mod overrides. Already loaded vanilla textures switch on the next
    /// content reload (documented limitation).
    /// </summary>
    public static void OnRedirectSettingsChanged()
    {
        InvalidateHotPathCaches();
        if (texturePoolActive) { BindResidentAtlases(); }
    }

    /// <summary>
    /// Returns a mod-owned texture from the pool. Only for the mod's own draw calls; never store the result in a
    /// vanilla-owned field (see <see cref="LoadDetachedTexture"/>).
    /// </summary>
    public static Texture2D? GetOrLoadTexture(string fullPath)
    {
        if (LegacyConfig.LegacyStyledModernContent && !string.IsNullOrEmpty(fullPath)) fullPath = ExperimentalArtCache.ForClassic(fullPath);
        if (!MainThreadDispatcher.IsMainThread || !texturePoolActive ||
            string.IsNullOrEmpty(fullPath) || !CachedFileExists(fullPath)) { return null; }
        lock (TexturePool)
        {
            if (TexturePool.TryGetValue(fullPath, out Texture2D? cached) && !cached.IsDisposed)
            {
                return cached;
            }
        }
        Texture2D? tex = LoadDetachedTexture(fullPath);
        if (tex == null) { return null; }
        lock (TexturePool)
        {
            if (TexturePool.TryGetValue(fullPath, out Texture2D? raced) && !raced.IsDisposed)
            {
                tex.Dispose();
                return raced;
            }
            TexturePool[fullPath] = tex;
            RecordLoaded(fullPath, tex);
        }
        return tex;
    }

    /// <summary>
    /// Loads a new texture instance that is NOT tracked by the mod. Use it when the texture is handed over to a
    /// vanilla owner (e.g. LightSource.lightTexture): the receiver owns it; when the mod stops using it, it only
    /// drops its reference and the texture is released by its owner or by the graphics resource finalizer once
    /// nothing references it — never disposed while something may still draw it.
    /// </summary>
    public static Texture2D? LoadDetachedTexture(string fullPath)
    {
        if (string.IsNullOrEmpty(fullPath) || !File.Exists(fullPath)) { return null; }
        GraphicsDevice? gd = GameMain.Instance?.GraphicsDevice;
        if (gd == null) { return null; }
        try
        {
            using var fs = File.OpenRead(fullPath);
            return Texture2D.FromStream(gd, fs);
        }
        catch (Exception ex)
        {
            LegacyLogger.Warning($"Failed to load Legacy texture '{fullPath}': {ex.Message}");
            return null;
        }
    }

    private static string? ResolveIfExists(string? relPath)
    {
        if (string.IsNullOrWhiteSpace(relPath)) { return null; }
        string full = LegacyPaths.ResolveLegacy(relPath);
        return File.Exists(full) ? full : null;
    }

    private static Rectangle? ParseRect(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) { return null; }
        string[] parts = raw.Split(',');
        if (parts.Length < 4) { return null; }
        if (int.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int x) &&
            int.TryParse(parts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int y) &&
            int.TryParse(parts[2].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int w) &&
            int.TryParse(parts[3].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int h) &&
            w > 0 && h > 0)
        {
            return new Rectangle(x, y, w, h);
        }
        return null;
    }

    /// <summary>
    /// Opt-in zero-overhead diagnostic summary for `legacy_asset_status`, explicitly distinguishing
    /// Imported, Mapped, Loaded, Bound, Rendered, and ClientVerified asset lifecycle states.
    /// </summary>
    public static List<string> BuildAssetStatusReport()
    {
        var lines = new List<string>();
        lines.Add("=== Barotrauma Classic Asset Diagnostic Status ===");

        int importedPngs = 0;
        int importedOggs = 0;
        try
        {
            string legRoot = LegacyPaths.LegacyRoot;
            if (Directory.Exists(legRoot))
            {
                importedPngs = Directory.EnumerateFiles(legRoot, "*.png", SearchOption.AllDirectories).Count();
                importedOggs = Directory.EnumerateFiles(legRoot, "*.ogg", SearchOption.AllDirectories).Count();
            }
        }
        catch { }

        int origRedirects = 0, adaptedRedirects = 0, procRedirects = 0;
        foreach (var kvp in redirects.PathRedirects)
        {
            if (kvp.Value.IsProceduralModern) { procRedirects++; }
            else if (kvp.Value.RelPath.StartsWith("WorldAdapted/", StringComparison.OrdinalIgnoreCase) ||
                     kvp.Value.RelPath.Contains("ModernAtlases/", StringComparison.OrdinalIgnoreCase) ||
                     kvp.Value.RelPath.StartsWith("Characters/Human/", StringComparison.OrdinalIgnoreCase))
            {
                adaptedRedirects++;
            }
            else { origRedirects++; }
        }

        lines.Add($"[Imported]       Files on disk in Content/Legacy/: {importedPngs} PNGs (original + adapted atlases), {importedOggs} OGGs.");
        lines.Add($"[Mapped]         sprite_manifest.xml: {ItemEntries.Count} items ({InlaidWorldSpriteItemIds.Count} 1:1 atlas-inlaid), {StructureEntries.Count} structures, {redirects.PathRedirects.Count} redirects (Orig={origRedirects}, Adapted={adaptedRedirects}, ProcModern={procRedirects}).");
        lines.Add($"[Mapped Audio]   sound_manifest.xml: {Audio.LegacyAudioManager.SoundOverrideCount} SFX overrides, {Audio.LegacyAudioManager.MusicTrackCount} Legacy music tracks.");
        lines.Add($"[Bound]          SpriteOverrides={BoundSpriteCount}, TexturePool(mod-owned)={TexturePoolCount}, RoundSounds={Audio.LegacyAudioManager.AppliedRoundSoundCount}, SoundPrefabs={Audio.LegacyAudioManager.AppliedSoundPrefabCount}.");
        lines.Add($"[Bound]          Authentic inventory: {iconSources.Count} source sheets, {iconPages.Count} resident pages. GUIImage: {InventoryPictureGuiPatch.Status}.");
        lines.Add($"[Bound]          DeformableSprite.Draw: {ResidentDeformableDrawPatch.Status}. LevelRenderer.RenderWalls: {ResidentLevelWallDrawPatch.Status}.");
        lines.Add($"[Loaded]         Successfully decoded mod textures (unique paths): {RuntimeUsedRedirectCount} | DecorativeSprite suppressions: {SuppressDecorativeSpriteItemIds.Count} inlaid machine IDs.");
        lines.Add($"[Rendered]       Opt-in SpriteBatch submissions on watched textures: {submittedPaths.Count}. Use legacy_asset_trace watch <id|path>, then legacy_asset_trace <id|path>.");
        lines.Add($"[ClientVerified] Live rendering requires visual confirmation in Barotrauma.exe (use `legacy_asset_trace <id|path>` to inspect any object).");
        return lines;
    }

    /// <summary>
    /// Opt-in per-object diagnostic trace for `legacy_asset_trace <query>`.
    /// Resolves ItemPrefab, StructurePrefab, texture path, or sound path without side effects.
    /// </summary>
    public static List<string> BuildAssetTraceReport(string query)
    {
        var lines = new List<string>();
        if (string.IsNullOrWhiteSpace(query))
        {
            lines.Add("Empty query.");
            return lines;
        }

        string q = query.Trim();
        if (q.Equals("stop", StringComparison.OrdinalIgnoreCase))
        {
            watchPaths = null;
            submittedPaths.Clear();
            return new List<string> { "Draw observation stopped." };
        }
        bool watching = q.StartsWith("watch ", StringComparison.OrdinalIgnoreCase);
        if (watching)
        {
            q = q.Substring(6).Trim();
            watchPaths = new(StringComparer.OrdinalIgnoreCase);
            submittedPaths.Clear();
        }
        lines.Add($"[TRACE] Query: '{q}' (LegacySprites={LegacyConfig.LegacySprites}, LegacyEnvironment={LegacyConfig.LegacyEnvironment}, LegacyUI={LegacyConfig.LegacyUI}, LegacyStyledModern={LegacyConfig.LegacyStyledModernContent})");

        bool foundAny = false;

        // 1. Check ItemPrefab
        ItemPrefab? itemPrefab = ItemPrefab.Prefabs.Find(p => p.Identifier.Value.Equals(q, StringComparison.OrdinalIgnoreCase));
        if (itemPrefab != null)
        {
            foundAny = true;
            bool isInlaid = InlaidWorldSpriteItemIds.Contains(q) && !(ItemEntries.TryGetValue(q, out var itemEntry) && itemEntry.SeparateWorld);
            bool suppressDeco = LegacyConfig.LegacySprites && CanBindItem(itemPrefab) && SuppressDecorativeSpriteItemIds.Contains(q);
            lines.Add($"  ItemPrefab '{q}': Inlaid1to1={isInlaid}, SuppressModernDeco={suppressDeco}, InManifest={ItemEntries.ContainsKey(q)}");
            DescribeSpriteLine(lines, "    World Sprite   ", itemPrefab.Sprite, watching);
            DescribeSpriteLine(lines, "    InventoryIcon  ", itemPrefab.InventoryIcon, watching);
            lines.Add($"    Slot/GUIImage: {DescribeInventoryPicture(itemPrefab)}");
            int layer = 0;
            foreach (var broken in itemPrefab.BrokenSprites) { DescribeSpriteLine(lines, $"    Broken[{layer++}]", broken.Sprite, watching); }
            layer = 0;
            foreach (var contained in itemPrefab.ContainedSprites) { DescribeSpriteLine(lines, $"    Contained[{layer++}]", contained.Sprite, watching); }
            layer = 0;
            foreach (var deco in itemPrefab.DecorativeSprites) { DescribeSpriteLine(lines, $"    Decorative[{layer++}]", deco.Sprite, watching); }
            foreach (var elem in itemPrefab.ConfigElement.Descendants())
            {
                if (elem.GetAttributeString("texture", "") is string path && path.Length > 0 &&
                    elem.Name.LocalName is not ("sprite" or "Sprite" or "InventoryIcon" or "BrokenSprite" or "ContainedSprite" or "DecorativeSprite"))
                { lines.Add($"    [Mapped/XML] {elem.Name.LocalName}: {path}, rect={elem.GetAttributeString("sourcerect","inherited/whole")}."); }
            }
        }

        // 2. Check StructurePrefab
        StructurePrefab? structPrefab = StructurePrefab.Prefabs.Find(p => p.Identifier.Value.Equals(q, StringComparison.OrdinalIgnoreCase));
        if (structPrefab != null)
        {
            foundAny = true;
            lines.Add($"  StructurePrefab '{q}': InManifest={StructureEntries.ContainsKey(q)}");
            DescribeSpriteLine(lines, "    World Sprite   ", structPrefab.Sprite, watching);
            DescribeSpriteLine(lines, "    Bg Sprite      ", structPrefab.BackgroundSprite, watching);
        }

        // 3. Check Texture path redirect directly
        string lookup = !Path.IsPathRooted(q) && redirects.PathRedirects.ContainsKey(q.Replace('\\', '/')) ? "Content/" + q : q;
        if (TryGetTexturePathRedirect(lookup, out string resolvedTex))
        {
            foundAny = true;
            string normRel = Path.GetFullPath(resolvedTex);
            if (watching) { watchPaths!.Add(normRel); }
            bool used; lock (RuntimeUsedRedirectPaths) { used = RuntimeUsedRedirectPaths.Contains(normRel); }
            lines.Add($"  TextureRedirect: '{q}' -> '{resolvedTex}' (Loaded={used}, Rendered/atlas={submittedPaths.Contains(normRel)})");
        }
        else if (redirects.PathRedirects.TryGetValue(NormalizeRelativeTexturePath(q), out var mDisabled))
        {
            foundAny = true;
            lines.Add($"  TextureRedirect (inactive, foreign path, or missing target): '{q}' -> '{mDisabled.RelPath}' [cat={mDisabled.Category}, proc={mDisabled.IsProceduralModern}]");
        }

        // 4. Check Sound override directly
        if (Audio.LegacyAudioManager.TryResolveLegacySoundPath(q, out string? resolvedSnd) && !string.IsNullOrEmpty(resolvedSnd))
        {
            foundAny = true;
            lines.Add($"  SoundOverride  : '{q}' -> '{resolvedSnd}'");
        }

        if (!foundAny)
        {
            lines.Add($"  No ItemPrefab, StructurePrefab, TextureRedirect, or SoundOverride matched '{q}'.");
        }

        return lines;
    }

    private static void DescribeSpriteLine(List<string> lines, string label, Sprite? sprite, bool watching)
    {
        if (sprite == null)
        {
            lines.Add($"{label}: <null>");
            return;
        }
        string origPath = sprite.FilePath?.Value ?? "<none>";
        string rect = $"{sprite.SourceRect.X},{sprite.SourceRect.Y},{sprite.SourceRect.Width},{sprite.SourceRect.Height}";
        bool mapped = TryGetTexturePathRedirect(origPath, out string atlas);
        SpriteOverrides.TryGetValue(sprite, out var ov);
        bool enabled = ov != null && IsCategoryEnabled(ov.Category);
        string selected = enabled ? ov!.TexturePath : mapped ? atlas : origPath;
        var native = residentTexture(sprite);
        string actual = native == null ? "not resident" : native.IsDisposed ? "disposed" :
            origins.TryGetValue(native, out var observed) ? observed.Path : "resident before observer; source unknown";
        var sample = native;
        if (native != null && drawBindings.TryGetValue(native, out var bound)) { sample = bound.Borrowed; }
        if (enabled && ov!.CachedTexture != null) { sample = ov.CachedTexture; }
        string sampled = sample != null && origins.TryGetValue(sample, out var observedSample) ? observedSample.Path : actual;
        string why = enabled ? "prefab draw override" : mapped ? "atlas redirect" : ov != null ? "override setting disabled" :
            !IsVanillaContentPath(origPath, redirects.VanillaContentRoot) ? "external or package-owned path" : "no active stock mapping";
        if (watching && watchPaths != null && (mapped || enabled)) { watchPaths.Add(Path.GetFullPath(selected)); }
        lines.Add($"{label}: source='{origPath}' rect={rect} selected='{selected}' via {why}; " +
            $"Loaded='{actual}', Bound/sample='{sampled}', overrideRect={ov?.ResolvedSourceRect}, profile={(sample == null ? "unknown" : ExperimentalArtCache.BoundProfile(sampled) ?? (enabled ? "original/adapted" : mapped ? (authenticProfile ? "Authentic" : "alternative") : "native"))}, " +
            $"Rendered/atlas={submittedPaths.Contains(sampled)}, competingAtlas={(enabled && mapped ? atlas : "-")}.");
    }

    /// <summary>REND-4: publishes the inactive snapshot so loader threads stop redirecting immediately.</summary>
    public static void DeactivateRedirects()
    {
        redirects = RedirectSnapshot.Empty;
        InvalidateHotPathCaches();
    }

    public static void Dispose()
    {
        texturePoolActive = false;
        ExperimentalArtCache.Clear();
        ReleaseInventoryPictures();
        ClearDrawBindings();
        LegacyHumanHeadDepthPatch.RefreshAllHumanHeadDepths(forceVanilla: true);
        DeactivateRedirects();
        // Overrides go before the pool so no mod draw path can reach a pool texture after it is disposed.
        SpriteOverrides = new ConditionalWeakTable<Sprite, LegacySpriteOverride>();
        BoundSpriteCount = 0;

        // Pool textures are referenced only by mod draw paths (never by vanilla objects, see TexturePool), and
        // Dispose runs on the main thread between frames (MainThreadDispatcher), so disposing them here is safe.
        List<Texture2D> owned;
        lock (TexturePool) { owned = TexturePool.Values.ToList(); TexturePool.Clear(); }
        foreach (Texture2D tex in owned)
        {
            try { if (!tex.IsDisposed) { tex.Dispose(); } } catch { }
        }
        lock (RuntimeUsedRedirectPaths) { RuntimeUsedRedirectPaths.Clear(); }
        FileExistsCache.Clear();
        InvalidateHotPathCaches();
        ItemEntries.Clear();
        StructureEntries.Clear();
    }
}
