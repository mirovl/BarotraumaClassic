using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace LegacyAssetPipeline;

internal static partial class Program
{
    private record SpriteRef(string TexturePath, string SourceRect, string Origin);
    private record LegacyItemEntry(
        string LegacyId,
        string LegacyName,
        string SourceXml,
        SpriteRef? MainSprite,
        SpriteRef? InventoryIcon,
        SpriteRef? BarrelSprite,
        SpriteRef? CrosshairSprite,
        SpriteRef? DisabledCrosshairSprite,
        List<string> SoundFiles);

    private record LegacyStructureEntry(
        string LegacyId,
        string LegacyName,
        string TexturePath,
        string SourceRect);

    private record TextureRedirectEntry(
        string ModernPath,
        string LegacyPath,
        string Category,
        string SourceType,
        bool MatchByFileName);

    private static readonly Dictionary<string, string[]> CuratedItemAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["reactor"] = new[] { "reactor1", "reactor2", "shuttle_reactor" },
        ["nuclearreactor"] = new[] { "reactor1", "reactor2", "shuttle_reactor" },
        ["engine"] = new[] { "engine", "shuttleengine", "largeengine" },
        ["pump"] = new[] { "pump" },
        ["smallpump"] = new[] { "smallpump" },
        ["oxygengenerator"] = new[] { "oxygenerator", "oxygengenerator", "shuttleoxygengenerator" },
        ["navterminal"] = new[] { "navterminal", "shuttlenavterminal" },
        ["navigationterminal"] = new[] { "navterminal", "shuttlenavterminal" },
        ["sonarmonitor"] = new[] { "sonarmonitor", "minimap" },
        ["minimap"] = new[] { "sonarmonitor", "statusmonitor" },
        ["statusmonitor"] = new[] { "statusmonitor" },
        ["junctionbox"] = new[] { "junctionbox" },
        ["battery"] = new[] { "battery", "shuttlebattery" },
        ["supercapacitor"] = new[] { "supercapacitor" },
        ["fabricator"] = new[] { "fabricator" },
        ["deconstructor"] = new[] { "deconstructor" },
        ["medicalfabricator"] = new[] { "medicalfabricator" },
        ["railgun"] = new[] { "railgun" },
        ["railguncontroller"] = new[] { "periscope" },
        ["periscope"] = new[] { "periscope" },
        ["railgunloader"] = new[] { "railgunloader" },
        ["railgunshell"] = new[] { "railgunshell" },
        ["nuclearshell"] = new[] { "nuclearshell" },
        ["coilgun"] = new[] { "coilgun" },
        ["coilgunloader"] = new[] { "coilgunloader" },
        ["coilgunammobox"] = new[] { "coilgunammobox" },
        ["depthchargetube"] = new[] { "depthchargetube" },
        ["depthchargeloader"] = new[] { "depthchargeloader" },
        ["depthchargeshell"] = new[] { "depthchargeshell" },
        ["decoy"] = new[] { "decoy", "depthchargedecoyshell" },
        ["nucleardepthcharge"] = new[] { "nucleardepthcharge", "nucleardepthchargeshell" },
        ["searchlight"] = new[] { "searchlight" },
        ["divingsuit"] = new[] { "divingsuit", "abyssdivingsuit", "combatdivingsuit" },
        ["divingmask"] = new[] { "divingmask" },
        ["oxygentank"] = new[] { "oxygentank" },
        ["oxygenitetank"] = new[] { "oxygenitetank" },
        ["weldingfueltank"] = new[] { "weldingfueltank" },
        ["incendiumfueltank"] = new[] { "incendiumfueltank" },
        ["plasmacutter"] = new[] { "plasmacutter" },
        ["weldingtool"] = new[] { "weldingtool" },
        ["wrench"] = new[] { "wrench" },
        ["screwdriver"] = new[] { "screwdriver" },
        ["crowbar"] = new[] { "crowbar" },
        ["flashlight"] = new[] { "flashlight" },
        ["flare"] = new[] { "flare" },
        ["glowstick"] = new[] { "glowstick" },
        ["extinguisher"] = new[] { "extinguisher", "fireextinguisher" },
        ["fireextinguisher"] = new[] { "extinguisher" },
        ["handheldsonar"] = new[] { "handheldsonar" },
        ["sonarbeacon"] = new[] { "sonarbeacon" },
        ["underwaterscooter"] = new[] { "underwaterscooter" },
        ["headset"] = new[] { "headset" },
        ["idcard"] = new[] { "idcard" },
        ["revolver"] = new[] { "revolver" },
        ["revolverround"] = new[] { "revolverround" },
        ["harpoongun"] = new[] { "harpoongun" },
        ["spear"] = new[] { "spear" },
        ["divingknife"] = new[] { "divingknife" },
        ["stunbaton"] = new[] { "stunbaton" },
        ["stungun"] = new[] { "stungun" },
        ["stungundart"] = new[] { "stungundart" },
        ["handcuffs"] = new[] { "handcuffs" },
        ["fraggrenade"] = new[] { "fraggrenade" },
        ["stungrenade"] = new[] { "stungrenade" },
        ["empgrenade"] = new[] { "empgrenade" },
        ["detonator"] = new[] { "detonator" },
        ["c4block"] = new[] { "c4block" },
        ["compoundn"] = new[] { "compoundn" },
        ["ic4block"] = new[] { "ic4block" },
        ["uex"] = new[] { "uex" },
        ["bandage"] = new[] { "bandage" },
        ["bloodpack"] = new[] { "antibloodloss2", "bloodpack" },
        ["saline"] = new[] { "antibloodloss1", "saline" },
        ["morphine"] = new[] { "opium", "antidama1", "morphine" },
        ["fentanyl"] = new[] { "antidama2", "fentanyl" },
        ["meth"] = new[] { "meth" },
        ["hyperzine"] = new[] { "hyperzine" },
        ["calyxanide"] = new[] { "calyxanide" },
        ["calyxextract"] = new[] { "calyxextract" },
        ["morbusine"] = new[] { "morbusine" },
        ["morbusineantidote"] = new[] { "morbusineantidote" },
        ["sufforin"] = new[] { "sufforin" },
        ["sufforinantidote"] = new[] { "sufforinantidote" },
        ["cyanide"] = new[] { "cyanide" },
        ["cyanideantidote"] = new[] { "cyanideantidote" },
        ["chloralhydrate"] = new[] { "chloralhydrate" },
        ["liquidoxygenite"] = new[] { "liquidoxygenite" },
        ["ethanol"] = new[] { "ethanol" },
        ["tonics"] = new[] { "tonicliquid" },
        ["healthscanner"] = new[] { "healthscanner" },
        ["fuelrod"] = new[] { "fuelrod" },
        ["thoriumfuelrod"] = new[] { "thoriumfuelrod" },
        ["fulguriumfuelrod"] = new[] { "fulguriumfuelrod" },
        ["batterycell"] = new[] { "batterycell" },
        ["fulguriumbatterycell"] = new[] { "fulguriumbatterycell" },
        ["steelcabinet"] = new[] { "steelcabinet", "mediumsteelcabinet", "mediumwindowedsteelcabinet", "securesteelcabinet" },
        ["medcabinet"] = new[] { "medcabinet" },
        ["medicinecabinet"] = new[] { "medcabinet" },
        ["supplycabinet"] = new[] { "suppliescabinet" },
        ["suppliescabinet"] = new[] { "suppliescabinet" },
        ["divingsuitlocker"] = new[] { "divingsuitlocker" },
        ["oxygentankshelf"] = new[] { "oxygentankshelf" },
        ["railgunshellrack"] = new[] { "railgunshellrack" },
        ["metalcrate"] = new[] { "metalcrate" },
        ["toolbelt"] = new[] { "toolbelt" },
        ["door"] = new[] { "door", "doorwbuttons" },
        ["windoweddoor"] = new[] { "windoweddoor", "windoweddoorwbuttons" },
        ["hatch"] = new[] { "hatch", "hatchwbuttons" },
        ["blastdoor"] = new[] { "blastdoor" },
        ["dockinghatch"] = new[] { "dockinghatch" },
        ["dockingport"] = new[] { "dockingport" },
        ["ladder"] = new[] { "ladder" },
        ["button"] = new[] { "button" },
        ["lever"] = new[] { "lever" },
        ["switch"] = new[] { "switch" },
        ["lamp"] = new[] { "lightcomponent", "lamp", "emergencylight" },
        ["emergencylight"] = new[] { "emergencylight" },
        ["smalllight"] = new[] { "smalllight" },
        ["redwire"] = new[] { "redwire" },
        ["bluewire"] = new[] { "bluewire" },
        ["greenwire"] = new[] { "greenwire" },
        ["orangewire"] = new[] { "orangewire" },
        ["blackwire"] = new[] { "blackwire" },
        ["wificomponent"] = new[] { "wificomponent" },
        ["andcomponent"] = new[] { "andcomponent" },
        ["orcomponent"] = new[] { "orcomponent" },
        ["notcomponent"] = new[] { "notcomponent" },
        ["xorcomponent"] = new[] { "xorcomponent" },
        ["signalcheckcomponent"] = new[] { "signalcheckcomponent" },
        ["regexfindcomponent"] = new[] { "regexfindcomponent" },
        ["oscillator"] = new[] { "oscillator" },
        ["delaycomponent"] = new[] { "delaycomponent" },
        ["memorycomponent"] = new[] { "memorycomponent" },
        ["relaycomponent"] = new[] { "relaycomponent" },
        ["waterdetector"] = new[] { "waterdetector" },
        ["smokedetector"] = new[] { "smokedetector" },
        ["motiondetector"] = new[] { "motiondetector" },
        ["oxygen"] = new[] { "oxygendetector" },
        ["textdisplay"] = new[] { "textdisplay" },
        ["alarmbuzzer"] = new[] { "alarmbuzzer" },
        ["siren"] = new[] { "siren" },
        ["captainscap"] = new[] { "captainscap1", "captainscap2", "captainscap3" },
        ["captainsuniform"] = new[] { "captainsuniform1", "captainsuniform2", "captainsuniform3" },
        ["doctorsuniform"] = new[] { "doctorsuniform1", "doctorsuniform2" },
        ["securityuniform"] = new[] { "securityuniform1", "securityuniform2", "securityuniform3" },
        ["bodyarmor"] = new[] { "bodyarmor" },
        ["ballistichelmet"] = new[] { "ballistichelmet1", "ballistichelmet2", "ballistichelmet3" },
        ["engineerjumpsuit"] = new[] { "engineerjumpsuit", "mechanicjumpsuit", "commonerclothes1" },
        ["clowncostume"] = new[] { "clowncostume" },
        ["clownmask"] = new[] { "clownmask" },
        ["bikehorn"] = new[] { "bikehorn" },
        ["skyholderartifact"] = new[] { "skyholderartifact" },
        ["thermalartifact"] = new[] { "thermalartifact" },
        ["faradayartifact"] = new[] { "faradayartifact" },
        ["nasonovartifact"] = new[] { "nasonovartifact" },
        ["psychosisartifact"] = new[] { "psychosisartifact" },
        ["aliengenerator"] = new[] { "aliengenerator" },
        ["alienvent"] = new[] { "alienvent" },
        ["aliendoor"] = new[] { "aliendoor" },
        ["alienhatch"] = new[] { "alienhatch" },
        ["alienmotiondetector"] = new[] { "alienmotiondetector" },
        ["alienpump"] = new[] { "alienpump" },
        ["alienpowercell"] = new[] { "alienpowercell" },
    };

    private static readonly Dictionary<string, string[]> CuratedStructureAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["topwall"] = new[] { "topwall", "frontwall", "wallhorizontal", "hullhorizontal", "shella" },
        ["leftwall"] = new[] { "leftwall", "rightwall", "wallvertical", "hullvertical", "shellb" },
        ["topwallheavy"] = new[] { "topwallheavy", "frontwallheavy", "heavywallhorizontal" },
        ["leftwallheavy"] = new[] { "leftwallheavy", "rightwallheavy", "heavywallvertical" },
        ["cleanbgwall"] = new[] { "cleanbgwall", "backgroundwall", "backgroundwall01", "interiorwall" },
        ["roughbgwall"] = new[] { "roughbgwall", "backgroundwall02", "rustedwall" },
        ["bgpanels"] = new[] { "bgpanels", "bgpanelswindow", "backgroundpanels" },
        ["bgorangepanels"] = new[] { "bgorangepanels", "bgorangepanelwindow" },
        ["pipesbackground"] = new[] { "pipesbackground", "pipebg" },
        ["platform"] = new[] { "platform", "largeplatform", "platformbasic" },
        ["stairsright"] = new[] { "stairsright", "stairsleft", "stairs", "stairsbasic" },
        ["bunk"] = new[] { "bunk", "bunkbed" },
        ["topwindow"] = new[] { "topwindow", "horizontalresizablewindow", "windowhorizontal" },
        ["verticalwindow"] = new[] { "verticalwindow", "verticalresizablewindow", "windowvertical" },
        ["ruinwallhorizontal"] = new[] { "ruinwallhorizontal", "ruinwallhorizontalsmall" },
        ["ruinwallvertical"] = new[] { "ruinwallvertical", "ruinwallverticalsmall" },
        ["ruinwallheavyhorizontal"] = new[] { "ruinwallheavyhorizontal" },
        ["ruinwallheavyvertical"] = new[] { "ruinwallheavyvertical" },
        ["ruinback"] = new[] { "ruinback", "ruinbackground" },
        ["ruinbackcarvings"] = new[] { "ruinbackcarvings" },
        ["ruinbackfractal"] = new[] { "ruinbackfractal" },
        ["ruinblock"] = new[] { "ruinblock" },
        ["ruinfractalball"] = new[] { "ruinfractalball" },
        ["ruinclaw"] = new[] { "ruinclaw" },
    };

    public static int Main(string[] args)
    {
        if (args.FirstOrDefault() == "--material-study") { return MaterialTransfer.Study(args); }
        if (args.FirstOrDefault() == "--verify-art") { return MaterialCacheVerifier.Run(args); }
        if (args.FirstOrDefault() == "--art-inventory") { return ArtOwnerInventory.Run(args); }
        if (args.FirstOrDefault() == "--art-profile") { return ArtPilotBuilder.Run(args); }
        LegacyTextureDegrader.Hd = args.Contains("--hd",StringComparer.OrdinalIgnoreCase);
        bool subsOnly = args.Any(a => a.Equals("--subs-only", StringComparison.OrdinalIgnoreCase));
        bool humansOnly = args.Any(a => a.Equals("--humans-only", StringComparison.OrdinalIgnoreCase));
        bool headsOnly = args.Any(a => a.Equals("--heads-only", StringComparison.OrdinalIgnoreCase));
        bool manifestsOnly = args.Any(a => a.Equals("--manifests-only", StringComparison.OrdinalIgnoreCase));
        bool worldAndManifest = args.Any(a => a.Equals("--world-and-manifest", StringComparison.OrdinalIgnoreCase));
        string[] posArgs = args.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToArray();

        if(posArgs.Length<3)throw new ArgumentException("Supply Legacy Content, current Content and an empty staging directory.");
        string legacyContentDir=posArgs[0], modernContentDir=posArgs[1], modRootDir=posArgs[2];
        string legacyOutDir = Path.Combine(modRootDir, "Content", "Legacy");
        string docOutDir = Path.Combine(modRootDir, "Documentation");
        Directory.CreateDirectory(legacyOutDir);
        Directory.CreateDirectory(docOutDir);

        if (args.Contains("--suit-art-only"))
        {
            LegacyWorldAndUIGenerator.GenerateLegacyWorldAndEquipmentAtlases(legacyContentDir, modernContentDir, legacyOutDir, suitOnly: true);
            return 0;
        }
        if (args.Contains("--inventory-atlas-only"))
        {
            LegacyWorldAndUIGenerator.GenerateLegacyWorldAndEquipmentAtlases(legacyContentDir, modernContentDir, legacyOutDir, inventoryOnly: true);
            return 0;
        }
        bool alignmentOnly = args.Contains("--worn-alignment-only");
        if (alignmentOnly || !subsOnly && !manifestsOnly)
        {
            WriteWearableAlignment(legacyContentDir, legacyOutDir);
            LegacyAtlasInlays.WriteHistoricalConsoleAtlas(legacyContentDir, legacyOutDir);
            if (alignmentOnly) { return 0; }
        }

        if (args.Contains("--quality") || !args.Any(a=>a.StartsWith("--")) || args.Contains("--hd") && !args.Contains("--full"))
        {
            if (posArgs.Length<3 || !File.Exists(Path.Combine(legacyOutDir,"sprite_manifest.xml")))
            {throw new ArgumentException("Pass Legacy Content, vanilla Content and a separate complete mod source/output package.");}
            LegacyTextureDegrader.Evidence=posArgs.Length>4 ? posArgs[4] : null;
            // Direct resources have identical layout and are copied losslessly from the original release.
            foreach (string file in Directory.EnumerateFiles(legacyContentDir,"*.png",SearchOption.AllDirectories))
            {
                string dest=Path.Combine(legacyOutDir,Path.GetRelativePath(legacyContentDir,file));
                if (File.Exists(dest)) { File.Copy(file,dest,true); }
            }
            ComposeLegacyHumanAtlases(Path.Combine(legacyContentDir,"Characters","Human"),Path.Combine(modernContentDir,"Characters","Human"),Path.Combine(legacyOutDir,"Characters","Human"));
            var inventoryPictures = LegacyWorldAndUIGenerator.GenerateWorldAndEquipmentAtlasesOnly(legacyContentDir,modernContentDir,legacyOutDir);
            string manifest = Path.Combine(legacyOutDir, "sprite_manifest.xml");
            var doc = XDocument.Load(manifest, LoadOptions.PreserveWhitespace);
            if (LegacyTextureDegrader.Hd) { LegacyTextureDegrader.PruneExtras(doc, legacyOutDir, Array.Empty<string>()); }
            WriteLayerBindings(doc.Root!);
            doc.Save(manifest, SaveOptions.DisableFormatting);
            inventoryPictures?.Write(LegacyTextureDegrader.Evidence);
            return 0;
        }
        if (args.Contains("--survey") || args.Contains("--verify-quality"))
        {
            TextureQualityProof.Verify(legacyContentDir,modernContentDir,legacyOutDir,posArgs[3],posArgs[4],args.Contains("--survey"));
            return 0;
        }
        if (args.Contains("--calibrate") || args.Contains("--gallery"))
        {
            TextureQualityCalibration.Run(legacyContentDir, modernContentDir, new TextureQualityCatalog(modernContentDir,false),posArgs[4],posArgs[3],args.Contains("--gallery")?legacyOutDir:null);
            return 0;
        }
        if (args.Contains("--wall-proof"))
        {
            WallProof.Run(legacyContentDir, modernContentDir, legacyOutDir, posArgs[3], posArgs[4]);
            return 0;
        }
        if (args.Contains("--walls-only"))
        {
            LegacyWallMaterials.Generate(legacyContentDir, modernContentDir, legacyOutDir);
            string path = Path.Combine(legacyOutDir, "sprite_manifest.xml");
            var manifest = XDocument.Load(path, LoadOptions.PreserveWhitespace);
            var redirects = manifest.Root!.Element("TextureRedirects")!;
            foreach (string sheet in LegacyWallMaterials.Sheets)
            {
                var row = redirects.Elements("Redirect").SingleOrDefault(e =>
                    string.Equals((string?)e.Attribute("modernPath"), sheet, StringComparison.OrdinalIgnoreCase));
                if (row == null)
                {
                    if (sheet != LegacyWallMaterials.HistoricSheet) { throw new InvalidDataException(sheet); }
                    row = new XElement("Redirect", new XAttribute("modernPath", sheet), new XAttribute("category", "Environment"));
                    redirects.Add(row);
                }
                row.SetAttributeValue("legacyPath", LegacyWallMaterials.Target(sheet));
                row.SetAttributeValue("sourceType", "AdaptedLegacy");
            }
            foreach (var row in manifest.Descendants("Structure"))
            {
                if (LegacyWallMaterials.UsesAtlasLayers((string)row.Attribute("texture")!, (string)row.Attribute("id")!))
                { row.SetAttributeValue("atlasLayers", true); }
            }
            manifest.Save(path, SaveOptions.DisableFormatting);
            return 0;
        }
        if (subsOnly)
        {
            int migratedOnly = LegacySubmarineMigrator.MigrateAll(legacyContentDir, modernContentDir, modRootDir);
            Console.WriteLine($"[--subs-only] Migrated {migratedOnly} original Legacy submarines into Content/Submarines/Legacy.");
            return 0;
        }
        if (headsOnly)
        {
            string legHuman = Path.Combine(legacyContentDir, "Characters", "Human");
            string modHuman = Path.Combine(modernContentDir, "Characters", "Human");
            string outHuman = Path.Combine(legacyOutDir, "Characters", "Human");
            Directory.CreateDirectory(outHuman);
            ComposeHeadAtlas(
                legHuman,
                Path.Combine(modHuman, "Human_male_heads.png"),
                Path.Combine(modHuman, "Human_male_heads_mask.png"),
                Path.Combine(modHuman, "Human_male_hair.png"),
                "",
                Path.Combine(outHuman, "Human_male_heads.png"),
                Path.Combine(outHuman, "Human_male_heads_mask.png"));
            ComposeHeadAtlas(
                legHuman,
                Path.Combine(modHuman, "Human_female_heads.png"),
                Path.Combine(modHuman, "Human_female_heads_mask.png"),
                Path.Combine(modHuman, "Human_female_hair.png"),
                "f",
                Path.Combine(outHuman, "Human_female_heads.png"),
                Path.Combine(outHuman, "Human_female_heads_mask.png"));
            Console.WriteLine("[--heads-only] Regenerated de-matted Legacy male/female head atlases & solid-black tint masks (body/uniform atlases untouched).");
            return 0;
        }
        if (humansOnly)
        {
            ComposeLegacyHumanAtlases(
                Path.Combine(legacyContentDir, "Characters", "Human"),
                Path.Combine(modernContentDir, "Characters", "Human"),
                Path.Combine(legacyOutDir, "Characters", "Human"));
            LegacyWorldAndUIGenerator.ComposeLegacyJobgearAndDivingAtlasesOnly(legacyContentDir, modernContentDir, legacyOutDir);
            Console.WriteLine("[--humans-only] Composed joint-spanned Legacy head, body, jobgear & diving suit atlases.");
            return 0;
        }
        if (manifestsOnly || worldAndManifest)
        {
            InventoryIconQuality? inventoryPictures = null;
            if (worldAndManifest)
            {
                inventoryPictures = LegacyWorldAndUIGenerator.GenerateWorldAndEquipmentAtlasesOnly(legacyContentDir, modernContentDir, legacyOutDir);
            }
            var li = ParseLegacyItems(legacyContentDir);
            var mi = ParseModernItemIds(modernContentDir);
            var ls = ParseLegacyStructures(legacyContentDir);
            var ms = ParseModernStructureIds(modernContentDir);
            var mItems = BuildItemMappings(li, mi);
            var mStructs = BuildStructureMappings(ls, ms);
            var tr = BuildTextureRedirects(legacyOutDir);
            WriteSpriteManifest(Path.Combine(legacyOutDir, "sprite_manifest.xml"), mItems, mStructs, tr, legacyOutDir);
            inventoryPictures?.Write(null);
            WriteSoundManifest(Path.Combine(legacyOutDir, "sound_manifest.xml"), legacyContentDir, legacyOutDir);
            WriteCorrespondenceReport(
                Path.Combine(docOutDir, "ASSET_CORRESPONDENCE.md"),
                li, mi, mItems, ls, ms, mStructs,
                tr, Path.Combine(legacyOutDir, "sound_manifest.xml"),
                legacyContentDir, modernContentDir, legacyOutDir);
            Console.WriteLine($"[{(worldAndManifest ? "--world-and-manifest" : "--manifests-only")}] Wrote sprite_manifest.xml ({mItems.Count} items, {mStructs.Count} structures, {tr.Count} redirects), sound_manifest.xml, and ASSET_CORRESPONDENCE.md.");
            return 0;
        }

        Console.WriteLine($"Legacy Content : {legacyContentDir}");
        Console.WriteLine($"Modern Content : {modernContentDir}");
        Console.WriteLine($"Mod Legacy Out : {legacyOutDir}");

        int copiedCount = 0;
        var ui=Path.Combine(legacyOutDir,"UI");
        Directory.CreateDirectory(ui);
        string icon=Path.GetFullPath(Path.Combine(legacyContentDir,"..","Icon.ico"));
        if(File.Exists(icon)){
            File.Copy(icon,Path.Combine(ui,"WindowIcon.ico"),true);
            using var original=new Icon(icon,new Size(64,64));
            using var surface=original.ToBitmap();
            surface.Save(Path.Combine(ui,"WindowIcon.bmp"),ImageFormat.Bmp);
        }
        // Classic sonar backing, constructed for the modern 1024px binding.
        using(var radar=new Bitmap(1024,1024,PixelFormat.Format32bppArgb)){
            using var g=Graphics.FromImage(radar);
            g.SmoothingMode=SmoothingMode.AntiAlias;
            using var path=new GraphicsPath();
            path.AddEllipse(82,82,860,860);
            using var brush=new PathGradientBrush(path){
                CenterColor=Color.FromArgb(236,4,10,18), SurroundColors=new[]{Color.FromArgb(228,6,16,27)} };
            g.FillPath(brush,path);
            using var line=new Pen(Color.FromArgb(90,26,54,67),2);
            foreach(int r in new[]{215,429})g.DrawEllipse(line,512-r,512-r,2*r,2*r);
            var sonar=Path.Combine(legacyOutDir,"Items","Engine");Directory.CreateDirectory(sonar);
            radar.Save(Path.Combine(sonar,"radarBackground.png"),ImageFormat.Png);
        }


        // 1. Copy UI, Fonts, Waterbump, Map, Lights, Particles, BackgroundSprites, Sounds, Music
        copiedCount += CopyDirectory(Path.Combine(legacyContentDir, "UI"), Path.Combine(legacyOutDir, "UI"), new[] { ".png", ".jpg", ".xml" });
        copiedCount += CopySingleFile(Path.Combine(legacyContentDir, "waterbump.png"), Path.Combine(legacyOutDir, "UI", "waterbump.png"));
        copiedCount += CopySingleFile(Path.Combine(legacyContentDir, "Exo2-Medium.otf"), Path.Combine(legacyOutDir, "Fonts", "Exo2-Medium.otf"));
        copiedCount += CopySingleFile(Path.Combine(legacyContentDir, "Exo2-Light.otf"), Path.Combine(legacyOutDir, "Fonts", "Exo2-Light.otf"));
        copiedCount += CopySingleFile(Path.Combine(legacyContentDir, "Code Pro Bold.otf"), Path.Combine(legacyOutDir, "Fonts", "Code Pro Bold.otf"));
        copiedCount += CopyDirectory(Path.Combine(legacyContentDir, "Map"), Path.Combine(legacyOutDir, "Map"), new[] { ".png", ".jpg" });
        copiedCount += CopyDirectory(Path.Combine(legacyContentDir, "Lights"), Path.Combine(legacyOutDir, "Lights"), new[] { ".png" });
        copiedCount += CopyDirectory(Path.Combine(legacyContentDir, "Particles"), Path.Combine(legacyOutDir, "Particles"), new[] { ".png" });
        copiedCount += CopyDirectory(Path.Combine(legacyContentDir, "BackgroundSprites"), Path.Combine(legacyOutDir, "BackgroundSprites"), new[] { ".png" });
        copiedCount += CopyDirectory(Path.Combine(legacyContentDir, "Sounds"), Path.Combine(legacyOutDir, "Sounds"), new[] { ".ogg" });
        copiedCount += CopyDirectory(Path.Combine(legacyContentDir, "Characters"), Path.Combine(legacyOutDir, "Characters"), new[] { ".png", ".ogg" });
        copiedCount += CopyDirectory(Path.Combine(legacyContentDir, "Items"), Path.Combine(legacyOutDir, "Items"), new[] { ".png", ".ogg" });

        // 2. Compose Modern-atlas-compatible Human body, head, hair/beard/accessory, damage, and mask atlases from Legacy Human sprites
        ComposeLegacyHumanAtlases(
            Path.Combine(legacyContentDir, "Characters", "Human"),
            Path.Combine(modernContentDir, "Characters", "Human"),
            Path.Combine(legacyOutDir, "Characters", "Human"));

        // 2b. Generate unified 7-state Legacy cursor atlas (Default, Hand, Move, IBeam, Dragging, Waiting, WaitingBackground)
        GenerateLegacyCursorsAtlas(
            Path.Combine(legacyContentDir, "UI", "cursor.png"),
            Path.Combine(legacyOutDir, "UI", "LegacyCursors.png"));

        // 2c. Generate Legacy-graded modern UI atlases, 512x256 Jobgear/Diving wearables, headgears.png,
        //     Legacy airlock diving suit wall brackets + standing diving suit sprites, and 75+ WorldAdapted atlases
        var fullInventoryPictures = LegacyWorldAndUIGenerator.GenerateAll(legacyContentDir, modernContentDir, legacyOutDir);

        // 2d. Migrate all 5 original Barotrauma Legacy submarines to valid v1.15.38.1 .sub files
        int migratedSubs = LegacySubmarineMigrator.MigrateAll(legacyContentDir, modernContentDir, modRootDir);
        Console.WriteLine($"Migrated {migratedSubs} original Legacy submarines into Content/Submarines/Legacy.");

        // 3. Parse Legacy & Modern items/structures and generate sprite_manifest.xml + sound_manifest.xml + ASSET_CORRESPONDENCE.md
        var legacyItems = ParseLegacyItems(legacyContentDir);
        var modernItemIds = ParseModernItemIds(modernContentDir);
        var legacyStructures = ParseLegacyStructures(legacyContentDir);
        var modernStructureIds = ParseModernStructureIds(modernContentDir);

        var matchedItems = BuildItemMappings(legacyItems, modernItemIds);
        var matchedStructures = BuildStructureMappings(legacyStructures, modernStructureIds);

        var textureRedirects = BuildTextureRedirects(legacyOutDir);
        WriteSpriteManifest(Path.Combine(legacyOutDir, "sprite_manifest.xml"), matchedItems, matchedStructures, textureRedirects, legacyOutDir);
        fullInventoryPictures?.Write(null);
        WriteSoundManifest(Path.Combine(legacyOutDir, "sound_manifest.xml"), legacyContentDir, legacyOutDir);
        Console.WriteLine($"Done! Copied {copiedCount} files, composed Human atlases, mapped {matchedItems.Count} modern items and {matchedStructures.Count} modern structures.");
        return 0;
    }

    private static int CopyDirectory(string src, string dst, string[] extensions)
    {
        if (!Directory.Exists(src)) { return 0; }
        int count = 0;
        foreach (string file in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
        {
            string ext = Path.GetExtension(file);
            if (!extensions.Any(e => e.Equals(ext, StringComparison.OrdinalIgnoreCase))) { continue; }
            string rel = Path.GetRelativePath(src, file);
            string target = Path.Combine(dst, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
            count++;
        }
        return count;
    }

    private static int CopySingleFile(string src, string dst)
    {
        if (!File.Exists(src)) { return 0; }
        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
        File.Copy(src, dst, overwrite: true);
        return 1;
    }

    private static void ComposeLegacyHumanAtlases(string legacyHumanDir, string modernHumanDir, string outHumanDir)
    {
        Directory.CreateDirectory(outHumanDir);

        // Compose Human_male.png (512x256) from torso.png + legs.png with exact HumanDefaultRagdoll.xml joint alignment
        ComposeBodyAtlas(
            Path.Combine(legacyHumanDir, "torso.png"),
            Path.Combine(legacyHumanDir, "legs.png"),
            Path.Combine(outHumanDir, "Human_male.png"),
            normalizeSkinPixels: true);

        // Compose Human_female.png (512x256) from ftorso.png + flegs.png
        ComposeBodyAtlas(
            Path.Combine(legacyHumanDir, "ftorso.png"),
            Path.Combine(legacyHumanDir, "flegs.png"),
            Path.Combine(outHumanDir, "Human_female.png"),
            normalizeSkinPixels: true);

        // Compose Human_damageoverlay.png (512x256) from damagedtorso.png + damagedlegs.png
        ComposeBodyAtlas(
            Path.Combine(legacyHumanDir, "damagedtorso.png"),
            Path.Combine(legacyHumanDir, "damagedlegs.png"),
            Path.Combine(outHumanDir, "Human_damageoverlay.png"),
            normalizeSkinPixels: false);

        // Compose skin mask atlases (opaque white on exposed neck/arms/hands, opaque black on white shirt/pants/boots)
        ComposeSkinMaskAtlas(Path.Combine(outHumanDir, "Human_male.png"), Path.Combine(outHumanDir, "Human_male_mask.png"));
        ComposeSkinMaskAtlas(Path.Combine(outHumanDir, "Human_female.png"), Path.Combine(outHumanDir, "Human_female_mask.png"));

        // Compose clean bald/clean-shaven Legacy photographic head atlases (16 distinct faces, aligned 1:1 to vanilla skull silhouette)
        // so Hair, Beard, Moustache, FaceAttachment, HairColor, FacialHairColor, and SkinColor ALL work natively!
        ComposeHeadAtlas(
            legacyHumanDir,
            Path.Combine(modernHumanDir, "Human_male_heads.png"),
            Path.Combine(modernHumanDir, "Human_male_heads_mask.png"),
            Path.Combine(modernHumanDir, "Human_male_hair.png"),
            "",
            Path.Combine(outHumanDir, "Human_male_heads.png"),
            Path.Combine(outHumanDir, "Human_male_heads_mask.png"));
        ComposeHeadAtlas(
            legacyHumanDir,
            Path.Combine(modernHumanDir, "Human_female_heads.png"),
            Path.Combine(modernHumanDir, "Human_female_heads_mask.png"),
            Path.Combine(modernHumanDir, "Human_female_hair.png"),
            "f",
            Path.Combine(outHumanDir, "Human_female_heads.png"),
            Path.Combine(outHumanDir, "Human_female_heads_mask.png"));

        // Generate Legacy-photographic-graded Hair, Beard, and Face Accessories atlases
        GenerateLegacyHairBeardAccessoryAtlases(modernHumanDir, outHumanDir);
    }

    private static void ComposeBodyAtlas(string torsoPath, string legsPath, string outPath, bool normalizeSkinPixels)
    {
        if (!File.Exists(torsoPath) || !File.Exists(legsPath)) { return; }

        using var torso = new Bitmap(torsoPath);
        using var legs = new Bitmap(legsPath);
        using var atlas = new Bitmap(512, 256, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(atlas);
        g.Clear(Color.Transparent);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.SmoothingMode = SmoothingMode.HighQuality;

        // v0.9.11 Final Head-Calibrated Legacy Body Proportions (anchored to original 22.5x24.25 world px Legacy head — head NEVER rescaled!):
        //   Torso (160,0,112,192, origin=216,96): Calibrated Neck=(206,42), Shoulder=(206,61), Waist=(215,139)
        //     -> y=34..143 (48x109 atlas px = 24x54.5 world px): skin neck occupies y=34..52, shirt collar starts cleanly below chin (y=52),
        //        slim chest (24 world px vs 22.5 head) matches original Legacy silhouette with zero waist overhang!
        //   Waist (160,192,112,64): Waist=(216,224), Calibrated Hip=(214,234.5)
        //     -> y=204..249 (54x45 atlas px = 27x22.5 world px — wider than 48px torso, tailored pelvis with zero overhang!)
        //   Thigh (0,0,80,128): Calibrated Hip=(38,31), Calibrated Knee=(38,98.5)
        //     -> y=17..112 (46x95 atlas px = 23x47.5 world px — proportional to 24px chest & 22.5px head!)
        //   Leg/Shin (0,128,80,128): Knee=(39,151), Ankle=(41,233)
        //     -> y=139..244 (38x105 atlas px = 19x52.5 world px — full Knee->Ankle coverage, zero gaps!)
        //   Arm (272,0,64,96): Shoulder=(305,19), Elbow=(305,76) -> y=11..85 (30x74 = 15x37 world px)
        //   Forearm (272,96,64,64): Elbow=(306,107), Wrist=(303,157) -> y=98..159 (24x61 = 12x30.5 world px)
        //   Hand (272,160,64,48): Wrist=(299,171) -> y=164..196 (24x32 = 12x16 world px)
        //   Foot (272,208,64,48): Ankle=(303,234) -> x=282..328, y=220..250 (46x30 = 23x15 world px)
        DrawJointSpanned(g, torso, new Rectangle(0, 0, 29, 58), new Rectangle(192, 34, 48, 112), 1.0f, spanVertical: true);
        DrawJointSpanned(g, legs, new Rectangle(0, 0, 32, 29), new Rectangle(193, 206, 46, 42), 1.0f, spanVertical: false);

        DrawJointSpanned(g, legs, new Rectangle(0, 32, 26, 48), new Rectangle(17, 17, 46, 95), 1.0f, spanVertical: true);
        DrawJointSpanned(g, legs, new Rectangle(0, 32, 26, 48), new Rectangle(97, 17, 46, 95), 0.78f, spanVertical: true);

        // Trim Legacy shin cleanly to leg+boot-cuff (32,0,22,48) and span FULL Knee(151)->Ankle(233) overlap at head-calibrated 19px width
        DrawJointSpanned(g, legs, new Rectangle(32, 0, 22, 48), new Rectangle(21, 139, 38, 105), 1.0f, spanVertical: true);
        DrawJointSpanned(g, legs, new Rectangle(32, 0, 22, 48), new Rectangle(101, 139, 38, 105), 0.78f, spanVertical: true);

        DrawJointSpanned(g, torso, new Rectangle(30, 2, 17, 39), new Rectangle(290, 11, 30, 74), 1.0f, spanVertical: true);
        DrawJointSpanned(g, torso, new Rectangle(30, 2, 17, 39), new Rectangle(354, 11, 30, 74), 0.78f, spanVertical: true);

        DrawJointSpanned(g, torso, new Rectangle(49, 2, 13, 30), new Rectangle(293, 98, 24, 61), 1.0f, spanVertical: true);
        DrawJointSpanned(g, torso, new Rectangle(49, 2, 13, 30), new Rectangle(357, 98, 24, 61), 0.78f, spanVertical: true);

        DrawJointSpanned(g, torso, new Rectangle(49, 31, 13, 18), new Rectangle(292, 164, 24, 32), 1.0f, spanVertical: true);
        DrawJointSpanned(g, torso, new Rectangle(49, 31, 13, 18), new Rectangle(356, 164, 24, 32), 0.78f, spanVertical: true);

        // Rotate boot 90 deg CCW so sole sits flat at bottom and toe points right
        using (var bootCrop = CropBitmap(legs, new Rectangle(35, 53, 16, 25)))
        {
            bootCrop.RotateFlip(RotateFlipType.Rotate270FlipNone);
            DrawJointSpanned(g, bootCrop, new Rectangle(0, 0, bootCrop.Width, bootCrop.Height), new Rectangle(282, 220, 46, 30), 1.0f, spanVertical: false);
            DrawJointSpanned(g, bootCrop, new Rectangle(0, 0, bootCrop.Width, bootCrop.Height), new Rectangle(346, 220, 46, 30), 0.78f, spanVertical: false);
        }

        // Normalize exposed skin pixels (neck, lower upper-arm, forearms, hands) to neutral light tone so SkinColor
        // tints exposed body skin identically to the face while leaving the Legacy white shirt & grey trousers untouched!
        if (normalizeSkinPixels)
        {
            NormalizeExposedBodySkin(atlas);
        }

        atlas.Save(outPath, ImageFormat.Png);
    }

    private static bool IsWarmLegacySkinPixel(Color c)
    {
        if (c.A < 20) { return false; }
        // Legacy peach skin in torso.png/ftorso.png has R > G > B with noticeable warmth (R - B >= 18)
        return c.R >= 120 && (c.R - c.B) >= 18 && (c.R - c.G) >= 8 && c.G >= c.B + 4;
    }

    private static void NormalizeExposedBodySkin(Bitmap atlas)
    {
        for (int y = 0; y < atlas.Height; y++)
        {
            for (int x = 0; x < atlas.Width; x++)
            {
                bool inSkinZone = (x >= 184 && x <= 246 && y <= 52) || (x >= 272 && x < 400 && y < 208);
                if (!inSkinZone) { continue; }
                Color c = atlas.GetPixel(x, y);
                if (!IsWarmLegacySkinPixel(c)) { continue; }
                // Convert warm peach to neutral high-value skin base (~215, 206, 204) preserving shading depth
                float lum = (0.35f * c.R + 0.50f * c.G + 0.15f * c.B) / 255f;
                float boosted = Math.Clamp(lum * 1.18f + 0.04f, 0f, 1f);
                int nr = Math.Clamp((int)Math.Round(boosted * 238f), 0, 255);
                int ng = Math.Clamp((int)Math.Round(boosted * 226f), 0, 255);
                int nb = Math.Clamp((int)Math.Round(boosted * 222f), 0, 255);
                atlas.SetPixel(x, y, Color.FromArgb(c.A, nr, ng, nb));
            }
        }
    }

    private static void ComposeSkinMaskAtlas(string bodyAtlasPath, string outPath)
    {
        // Vanilla ThresholdTintEffect uses WHITE (255,255,255,255) = tint with SkinColor, BLACK (0,0,0,255) = keep untinted.
        // Mark ONLY exposed skin regions (neck, lower arms, forearms, hands) as white; keep shirt, pants, boots black!
        using var body = File.Exists(bodyAtlasPath) ? new Bitmap(bodyAtlasPath) : null;
        using var mask = new Bitmap(512, 256, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(mask);
        g.Clear(Color.Black);

        if (body != null)
        {
            for (int y = 0; y < 256; y++)
            {
                for (int x = 0; x < 512; x++)
                {
                    Color p = body.GetPixel(x, y);
                    if (p.A < 16) { continue; }

                    bool isNeck = x >= 184 && x <= 246 && y < 50;
                    bool isLowerUpperArm = x >= 272 && x < 400 && y >= 50 && y < 96;
                    bool isForearmOrHand = x >= 272 && x < 400 && y >= 96 && y < 208;
                    if (isNeck || isLowerUpperArm || isForearmOrHand)
                    {
                        mask.SetPixel(x, y, Color.White);
                    }
                }
            }
        }
        else
        {
            using var brush = new SolidBrush(Color.White);
            g.FillRectangle(brush, new Rectangle(272, 96, 128, 112));
        }

        mask.Save(outPath, ImageFormat.Png);
    }

    private static void ComposeHeadAtlas(
        string legacyHumanDir,
        string modernHeadsPath,
        string modernMaskPath,
        string modernHairPath,
        string prefix,
        string outPath,
        string maskOutPath)
    {
        // v0.9.8: Restore 100% REAL original photorealistic Barotrauma Legacy heads (head1..8.png, fhead1..8.png)!
        // Zero synthetic/cartoon faces — every 128x128 cell holds an authentic Legacy photograph scaled cleanly
        // into the exact HumanDefaultRagdoll.xml head bounds (x=20..106, y=15..111) so caps, helmets, headsets,
        // diving masks, and Crew List portraits align 1:1 with original Legacy.
        // Mask atlas is pure black (0,0,0,255) on opaque head pixels so ThresholdTintEffect NEVER washes out
        // the real photographs with flat cartoon skin tinting.
        var headFiles = new List<string>();
        for (int i = 1; i <= 8; i++)
        {
            string regular = Path.Combine(legacyHumanDir, $"{prefix}head{i}.png");
            string tagged = Path.Combine(legacyHumanDir, $"{prefix}head{i}[black].png");
            if (File.Exists(regular)) { headFiles.Add(regular); }
            else if (File.Exists(tagged)) { headFiles.Add(tagged); }
        }
        if (headFiles.Count == 0) { return; }

        using var atlas = new Bitmap(512, 512, PixelFormat.Format32bppArgb);
        using var maskAtlas = new Bitmap(512, 512, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(atlas);
        g.Clear(Color.Transparent);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.CompositingQuality = CompositingQuality.HighQuality;
        g.SmoothingMode = SmoothingMode.HighQuality;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        // Target box inside each 128x128 cell calibrated to exact Legacy Head/Torso ratio (~22.5x25.5 world px vs Legacy 19-22x25!)
        // Kept IDENTICAL to v0.9.11 (head is NEVER rescaled!).
        const float targetCenterX = 63f;
        const float targetBottomY = 114f;
        const float targetMaxW = 90f;
        const float targetMaxH = 102f;

        for (int idx = 0; idx < 16; idx++)
        {
            string headPath = headFiles[idx % headFiles.Count];
            using var rawSrc = new Bitmap(headPath);
            // v0.9.11.1: Decontaminate white studio-background matte & bleed interior foreground RGB into A=0
            // pixels BEFORE HighQualityBicubic upscaling so zero bright white silhouette halo bleeds around heads!
            using var src = PrepareCleanDecontaminatedHeadSource(rawSrc);

            Rectangle tight = FindTightAlphaBoundsInRegion(src, new Rectangle(0, 0, src.Width, src.Height), alphaThreshold: 14);
            if (tight.Width <= 0 || tight.Height <= 0)
            {
                tight = new Rectangle(0, 0, src.Width, src.Height);
            }

            // Preserve authentic Legacy photographic proportions (fit cleanly inside Modern head slot without squashing!)
            float scale = Math.Min(targetMaxW / tight.Width, targetMaxH / tight.Height);
            float drawW = tight.Width * scale;
            float drawH = tight.Height * scale;

            int col = idx % 4;
            int row = idx / 4;
            float cellX = col * 128f;
            float cellY = row * 128f;

            // Anchor bottom of chin/neck cleanly to targetBottomY and center horizontally inside the 128x128 cell
            float dx = cellX + targetCenterX - drawW * 0.5f;
            float dy = cellY + targetBottomY - drawH;

            using var ia = new ImageAttributes();
            ia.SetWrapMode(WrapMode.TileFlipXY);
            g.DrawImage(
                src,
                new PointF[]
                {
                    new PointF(dx, dy),
                    new PointF(dx + drawW, dy),
                    new PointF(dx, dy + drawH)
                },
                new RectangleF(tight.X, tight.Y, tight.Width, tight.Height),
                GraphicsUnit.Pixel,
                ia);
        }

        // Interior-only photographic sharpen (never crosses alpha boundary -> zero white/color ringing halo!)
        if (LegacyTextureDegrader.Hd) { ApplyInteriorOnlySharpen(atlas, amount: 0.24f); }
        // Clean residual semi-transparent edge glow & dilate interior RGB into A=0 pixels for DXT5 + bilinear safety!
        CleanAtlasAlphaEdgesAndDilateRgb(atlas);

        // v0.9.11.1: EVERY pixel in Human_*_heads_mask.png MUST be solid opaque black (0,0,0,255)!
        // Previously Color.Transparent wrote (R=255,G=255,B=255,A=0) outside the head, causing DXT5 compression
        // and GPU bilinear filtering to sample non-zero RGB around the entire head silhouette in ThresholdTintEffect,
        // creating an extraneous bright light rim around characters' heads!
        using (var mg = Graphics.FromImage(maskAtlas))
        {
            mg.Clear(Color.FromArgb(255, 0, 0, 0));
        }

        atlas.Save(outPath, ImageFormat.Png);
        maskAtlas.Save(maskOutPath, ImageFormat.Png);
    }

    private static Bitmap PrepareCleanDecontaminatedHeadSource(Bitmap raw)
    {
        int w = raw.Width;
        int h = raw.Height;
        var clean = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        var orig = new Color[w, h];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                orig[x, y] = raw.GetPixel(x, y);
            }
        }

        // Step 1: Un-matte semi-transparent edge pixels blended against white studio backgrounds
        // and softly tighten faint studio-backdrop fringe (alpha < 18 -> 0).
        var pass1 = new Color[w, h];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                Color c = orig[x, y];
                if (c.A < 18)
                {
                    pass1[x, y] = Color.FromArgb(0, 0, 0, 0);
                    continue;
                }

                if (c.A >= 235)
                {
                    // Trim isolated single-pixel blown-out white studio-matte specks on the outer contour
                    bool onEdge = false;
                    for (int dy = -1; dy <= 1 && !onEdge; dy++)
                    {
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int nx = x + dx, ny = y + dy;
                            if (nx < 0 || ny < 0 || nx >= w || ny >= h || orig[nx, ny].A < 100)
                            {
                                onEdge = true;
                                break;
                            }
                        }
                    }

                    if (onEdge && c.R > 228 && c.G > 228 && c.B > 228)
                    {
                        Color near = FindNearestSolidInteriorColor(orig, w, h, x, y, maxRadius: 3, avoidWhite: true, fallback: c);
                        int nr = (int)Math.Round(c.R * 0.35f + near.R * 0.65f);
                        int ng = (int)Math.Round(c.G * 0.35f + near.G * 0.65f);
                        int nb = (int)Math.Round(c.B * 0.35f + near.B * 0.65f);
                        pass1[x, y] = Color.FromArgb(c.A, Math.Clamp(nr, 0, 215), Math.Clamp(ng, 0, 215), Math.Clamp(nb, 0, 215));
                    }
                    else
                    {
                        pass1[x, y] = c;
                    }
                    continue;
                }

                // Semi-transparent edge pixel (18 <= A < 235): recover un-matted color using nearby solid interior pixel
                Color interior = FindNearestSolidInteriorColor(orig, w, h, x, y, maxRadius: 3, avoidWhite: true, fallback: c);
                float a = c.A / 255f;
                // Un-matte white backdrop: C_orig = a * C_fg + (1 - a) * 255
                float ur = Math.Clamp((c.R - (1f - a) * 255f) / Math.Max(0.15f, a), 0f, 255f);
                float ug = Math.Clamp((c.G - (1f - a) * 255f) / Math.Max(0.15f, a), 0f, 255f);
                float ub = Math.Clamp((c.B - (1f - a) * 255f) / Math.Max(0.15f, a), 0f, 255f);

                // Blend conservatively toward the verified solid interior neighbor so outer pixels NEVER stay white-matted
                float interiorWeight = Math.Clamp(1.0f - a * 0.75f, 0.35f, 0.90f);
                int fr = Math.Clamp((int)Math.Round(ur * (1f - interiorWeight) + interior.R * interiorWeight), 0, 220);
                int fg = Math.Clamp((int)Math.Round(ug * (1f - interiorWeight) + interior.G * interiorWeight), 0, 220);
                int fb = Math.Clamp((int)Math.Round(ub * (1f - interiorWeight) + interior.B * interiorWeight), 0, 220);
                // Slightly crisp the outermost feather so no faint milky halo remains
                int newA = Math.Clamp((int)Math.Round((c.A - 16) * (255.0 / 239.0)), 0, 255);
                pass1[x, y] = Color.FromArgb(newA, fr, fg, fb);
            }
        }

        // Step 2: Dilate foreground RGB outward into all A=0 pixels (6 rings) so HighQualityBicubic NEVER samples white!
        DilateRgbIntoTransparent(pass1, w, h, iterations: 6);

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                clean.SetPixel(x, y, pass1[x, y]);
            }
        }
        return clean;
    }

    private static Color FindNearestSolidInteriorColor(Color[,] grid, int w, int h, int cx, int cy, int maxRadius, bool avoidWhite, Color fallback)
    {
        for (int rad = 1; rad <= maxRadius; rad++)
        {
            long sumR = 0, sumG = 0, sumB = 0;
            int count = 0;
            for (int dy = -rad; dy <= rad; dy++)
            {
                for (int dx = -rad; dx <= rad; dx++)
                {
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != rad) { continue; }
                    int nx = cx + dx, ny = cy + dy;
                    if (nx < 0 || ny < 0 || nx >= w || ny >= h) { continue; }
                    Color p = grid[nx, ny];
                    if (p.A < 230) { continue; }
                    if (avoidWhite && p.R > 225 && p.G > 225 && p.B > 225) { continue; }
                    sumR += p.R; sumG += p.G; sumB += p.B;
                    count++;
                }
            }
            if (count > 0)
            {
                return Color.FromArgb(255, (int)(sumR / count), (int)(sumG / count), (int)(sumB / count));
            }
        }
        return fallback;
    }

    private static void DilateRgbIntoTransparent(Color[,] grid, int w, int h, int iterations)
    {
        var hasColor = new bool[w, h];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                hasColor[x, y] = grid[x, y].A > 0;
            }
        }

        for (int iter = 0; iter < iterations; iter++)
        {
            var nextHas = (bool[,])hasColor.Clone();
            var nextGrid = (Color[,])grid.Clone();
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    if (hasColor[x, y]) { continue; }
                    long sr = 0, sg = 0, sb = 0;
                    int cnt = 0;
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            if (dx == 0 && dy == 0) { continue; }
                            int nx = x + dx, ny = y + dy;
                            if (nx < 0 || ny < 0 || nx >= w || ny >= h) { continue; }
                            if (!hasColor[nx, ny]) { continue; }
                            Color np = grid[nx, ny];
                            sr += np.R; sg += np.G; sb += np.B;
                            cnt++;
                        }
                    }
                    if (cnt > 0)
                    {
                        nextGrid[x, y] = Color.FromArgb(0, (int)(sr / cnt), (int)(sg / cnt), (int)(sb / cnt));
                        nextHas[x, y] = true;
                    }
                }
            }
            Array.Copy(nextGrid, grid, grid.Length);
            hasColor = nextHas;
        }
    }

    private static void ApplyInteriorOnlySharpen(Bitmap bmp, float amount)
    {
        int w = bmp.Width;
        int h = bmp.Height;
        var src = new Color[w, h];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                src[x, y] = bmp.GetPixel(x, y);
            }
        }

        for (int y = 1; y < h - 1; y++)
        {
            for (int x = 1; x < w - 1; x++)
            {
                Color c = src[x, y];
                if (c.A < 248) { continue; }
                // Only sharpen when all 4 cardinal neighbors are solid interior pixels (zero edge ringing!)
                Color up = src[x, y - 1];
                Color dn = src[x, y + 1];
                Color lt = src[x - 1, y];
                Color rt = src[x + 1, y];
                if (up.A < 248 || dn.A < 248 || lt.A < 248 || rt.A < 248) { continue; }

                float avgR = (up.R + dn.R + lt.R + rt.R) * 0.25f;
                float avgG = (up.G + dn.G + lt.G + rt.G) * 0.25f;
                float avgB = (up.B + dn.B + lt.B + rt.B) * 0.25f;
                int r = Math.Clamp((int)Math.Round(c.R + (c.R - avgR) * amount), 0, 255);
                int g = Math.Clamp((int)Math.Round(c.G + (c.G - avgG) * amount), 0, 255);
                int b = Math.Clamp((int)Math.Round(c.B + (c.B - avgB) * amount), 0, 255);
                bmp.SetPixel(x, y, Color.FromArgb(c.A, r, g, b));
            }
        }
    }

    private static void CleanAtlasAlphaEdgesAndDilateRgb(Bitmap atlas)
    {
        int w = atlas.Width;
        int h = atlas.Height;
        var grid = new Color[w, h];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                Color c = atlas.GetPixel(x, y);
                // Hard-clear faint bicubic fringe alpha (A < 24) so no translucent veil extends beyond the head
                if (c.A < 24)
                {
                    grid[x, y] = Color.FromArgb(0, 0, 0, 0);
                }
                else
                {
                    grid[x, y] = c;
                }
            }
        }

        // Dilate RGB 4px outward into transparent pixels per 128x128 cell so DXT5 blocks & bilinear filtering stay halo-free!
        for (int cellY = 0; cellY < 4; cellY++)
        {
            for (int cellX = 0; cellX < 4; cellX++)
            {
                var cell = new Color[128, 128];
                int ox = cellX * 128;
                int oy = cellY * 128;
                for (int y = 0; y < 128; y++)
                {
                    for (int x = 0; x < 128; x++)
                    {
                        cell[x, y] = grid[ox + x, oy + y];
                    }
                }
                DilateRgbIntoTransparent(cell, 128, 128, iterations: 4);
                for (int y = 0; y < 128; y++)
                {
                    for (int x = 0; x < 128; x++)
                    {
                        atlas.SetPixel(ox + x, oy + y, cell[x, y]);
                    }
                }
            }
        }
    }

    private static void GenerateLegacyHairBeardAccessoryAtlases(string modernHumanDir, string outHumanDir)
    {
        string[] tintableAtlases =
        {
            "Human_male_hair.png",
            "Human_female_hair.png",
            "Human_beards.png"
        };

        foreach (string file in tintableAtlases)
        {
            string src = Path.Combine(modernHumanDir, file);
            if (!File.Exists(src)) { continue; }
            using var bmp = new Bitmap(src);
            // Increase photographic micro-contrast & crisp edge grit so hair/beards blend naturally with Legacy photo faces
            for (int y = 0; y < bmp.Height; y++)
            {
                for (int x = 0; x < bmp.Width; x++)
                {
                    Color c = bmp.GetPixel(x, y);
                    if (c.A < 10) { continue; }
                    float lum = (0.299f * c.R + 0.587f * c.G + 0.114f * c.B);
                    float grain = (((x * 29 + y * 53) & 15) - 7.5f) * 1.1f;
                    int v = Math.Clamp((int)Math.Round((lum - 115f) * 1.18f + 112f + grain), 0, 255);
                    bmp.SetPixel(x, y, Color.FromArgb(c.A, v, v, v));
                }
            }
            if (LegacyTextureDegrader.Hd) { ApplyMildSharpen(bmp, amount: 0.35f); }
            bmp.Save(Path.Combine(outHumanDir, file), ImageFormat.Png);
        }

        string accSrc = Path.Combine(modernHumanDir, "Human_head_accessories.png");
        if (File.Exists(accSrc))
        {
            using var bmp = new Bitmap(accSrc);
            // Slightly cooler, higher-contrast Legacy photographic tone for scars, tattoos, glasses, and eyepatch
            for (int y = 0; y < bmp.Height; y++)
            {
                for (int x = 0; x < bmp.Width; x++)
                {
                    Color c = bmp.GetPixel(x, y);
                    if (c.A < 10) { continue; }
                    int r = Math.Clamp((int)Math.Round((c.R - 128f) * 1.12f + 124f) * 96 / 100, 0, 255);
                    int g = Math.Clamp((int)Math.Round((c.G - 128f) * 1.12f + 124f) * 98 / 100, 0, 255);
                    int b = Math.Clamp((int)Math.Round((c.B - 128f) * 1.12f + 126f), 0, 255);
                    bmp.SetPixel(x, y, Color.FromArgb(c.A, r, g, b));
                }
            }
            if (LegacyTextureDegrader.Hd) { ApplyMildSharpen(bmp, amount: 0.28f); }
            bmp.Save(Path.Combine(outHumanDir, "Human_head_accessories.png"), ImageFormat.Png);
        }
    }

    private static Rectangle FindTightAlphaBoundsInRegion(Bitmap bmp, Rectangle region, byte alphaThreshold)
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

    private static float Median(List<int> values)
    {
        values.Sort();
        int n = values.Count;
        return n % 2 == 1 ? values[n / 2] : (values[n / 2 - 1] + values[n / 2]) * 0.5f;
    }

    private static Rectangle FindTightAlphaBounds(Bitmap bmp, byte alphaThreshold)
    {
        int minX = bmp.Width, minY = bmp.Height, maxX = -1, maxY = -1;
        for (int y = 0; y < bmp.Height; y++)
        {
            for (int x = 0; x < bmp.Width; x++)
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
        if (maxX < minX || maxY < minY)
        {
            return new Rectangle(0, 0, bmp.Width, bmp.Height);
        }
        return new Rectangle(minX, minY, maxX - minX + 1, maxY - minY + 1);
    }

    private static void ApplyMildSharpen(Bitmap bmp, float amount)
    {
        using var copy = (Bitmap)bmp.Clone();
        int w = bmp.Width;
        int h = bmp.Height;
        for (int y = 1; y < h - 1; y++)
        {
            for (int x = 1; x < w - 1; x++)
            {
                Color c = copy.GetPixel(x, y);
                if (c.A < 16) { continue; }
                Color l = copy.GetPixel(x - 1, y);
                Color r = copy.GetPixel(x + 1, y);
                Color u = copy.GetPixel(x, y - 1);
                Color d = copy.GetPixel(x, y + 1);
                float avgR = (l.R + r.R + u.R + d.R) * 0.25f;
                float avgG = (l.G + r.G + u.G + d.G) * 0.25f;
                float avgB = (l.B + r.B + u.B + d.B) * 0.25f;
                int nr = Math.Clamp((int)Math.Round(c.R + (c.R - avgR) * amount), 0, 255);
                int ng = Math.Clamp((int)Math.Round(c.G + (c.G - avgG) * amount), 0, 255);
                int nb = Math.Clamp((int)Math.Round(c.B + (c.B - avgB) * amount), 0, 255);
                bmp.SetPixel(x, y, Color.FromArgb(c.A, nr, ng, nb));
            }
        }
    }

    /// <summary>
    /// Builds a unified 224x32 (7 x 32x32 cells) Legacy cursor atlas matching Barotrauma's CursorState order:
    /// 0: Default (exact Legacy cursor.png), 1: Hand, 2: Move, 3: IBeam, 4: Dragging, 5: Waiting, 6: WaitingBackground.
    /// Crisp black outline + cold white/steel-blue fill matching Legacy's industrial pointer aesthetic.
    /// </summary>
    private static void GenerateLegacyCursorsAtlas(string legacyCursorPath, string outPath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
        using var atlas = new Bitmap(224, 32, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(atlas);
        g.Clear(Color.Transparent);
        g.SmoothingMode = SmoothingMode.None;
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;

        Color fill = Color.FromArgb(255, 224, 236, 246);
        Color accent = Color.FromArgb(255, 138, 178, 210);
        Color border = Color.FromArgb(255, 10, 14, 20);
        using var fillBrush = new SolidBrush(fill);
        using var accentBrush = new SolidBrush(accent);
        using var borderPen = new Pen(border, 2f);
        using var thinBorderPen = new Pen(border, 1.5f);
        using var fillPen = new Pen(fill, 2f);

        // Cell 0: Default — exact original Legacy cursor.png placed at (0,0) with crisp scaling
        if (File.Exists(legacyCursorPath))
        {
            using var orig = new Bitmap(legacyCursorPath);
            g.DrawImage(orig, new Rectangle(0, 0, Math.Min(24, orig.Width), Math.Min(28, orig.Height)));
        }

        // Cell 1 (x=32): Hand — crisp Legacy technical pointer finger (hotspot top-center-left at 12,2)
        {
            int ox = 32;
            Point[] handPoly =
            {
                new(ox + 11, 2), new(ox + 14, 2), new(ox + 14, 11),
                new(ox + 17, 10), new(ox + 19, 11), new(ox + 21, 11),
                new(ox + 23, 13), new(ox + 23, 21), new(ox + 20, 26),
                new(ox + 11, 26), new(ox + 7, 20), new(ox + 7, 14),
                new(ox + 9, 13), new(ox + 11, 15)
            };
            g.FillPolygon(fillBrush, handPoly);
            g.DrawPolygon(borderPen, handPoly);
            g.DrawLine(thinBorderPen, ox + 14, 12, ox + 14, 17);
            g.DrawLine(thinBorderPen, ox + 17, 12, ox + 17, 17);
            g.DrawLine(thinBorderPen, ox + 20, 13, ox + 20, 17);
        }

        // Cell 2 (x=64): Move — 4-way crisp steel-blue industrial arrows (hotspot 16,16)
        {
            int ox = 64 + 16;
            int oy = 16;
            Point[] cross =
            {
                new(ox, oy - 12), new(ox + 4, oy - 7), new(ox + 2, oy - 7), new(ox + 2, oy - 2),
                new(ox + 7, oy - 2), new(ox + 7, oy - 4), new(ox + 12, oy), new(ox + 7, oy + 4),
                new(ox + 7, oy + 2), new(ox + 2, oy + 2), new(ox + 2, oy + 7), new(ox + 4, oy + 7),
                new(ox, oy + 12), new(ox - 4, oy + 7), new(ox - 2, oy + 7), new(ox - 2, oy + 2),
                new(ox - 7, oy + 2), new(ox - 7, oy + 4), new(ox - 12, oy), new(ox - 7, oy - 4),
                new(ox - 7, oy - 2), new(ox - 2, oy - 2), new(ox - 2, oy - 7), new(ox - 4, oy - 7)
            };
            g.FillPolygon(fillBrush, cross);
            g.DrawPolygon(thinBorderPen, cross);
        }

        // Cell 3 (x=96): IBeam — crisp technical text caret (hotspot 16,16)
        {
            int ox = 96 + 16;
            g.FillRectangle(Brushes.Black, ox - 5, 4, 10, 4);
            g.FillRectangle(Brushes.Black, ox - 5, 24, 10, 4);
            g.FillRectangle(Brushes.Black, ox - 2, 6, 4, 20);
            g.FillRectangle(fillBrush, ox - 4, 5, 8, 2);
            g.FillRectangle(fillBrush, ox - 4, 25, 8, 2);
            g.FillRectangle(fillBrush, ox - 1, 6, 2, 20);
        }

        // Cell 4 (x=128): Dragging — closed grabbing hand (hotspot 16,16)
        {
            int ox = 128;
            Point[] grab =
            {
                new(ox + 9, 10), new(ox + 22, 10), new(ox + 24, 13),
                new(ox + 24, 21), new(ox + 20, 25), new(ox + 11, 25),
                new(ox + 8, 20), new(ox + 8, 13)
            };
            g.FillPolygon(accentBrush, grab);
            g.DrawPolygon(borderPen, grab);
            g.DrawLine(thinBorderPen, ox + 12, 11, ox + 12, 16);
            g.DrawLine(thinBorderPen, ox + 16, 11, ox + 16, 16);
            g.DrawLine(thinBorderPen, ox + 20, 11, ox + 20, 16);
        }

        // Cell 5 (x=160): Waiting — industrial hourglass (hotspot 16,16)
        {
            int ox = 160;
            g.FillRectangle(Brushes.Black, ox + 8, 4, 16, 4);
            g.FillRectangle(Brushes.Black, ox + 8, 24, 16, 4);
            Point[] topTri = { new(ox + 10, 7), new(ox + 22, 7), new(ox + 16, 16) };
            Point[] botTri = { new(ox + 16, 16), new(ox + 22, 25), new(ox + 10, 25) };
            g.FillPolygon(fillBrush, topTri);
            g.FillPolygon(accentBrush, botTri);
            g.DrawPolygon(thinBorderPen, topTri);
            g.DrawPolygon(thinBorderPen, botTri);
            g.FillRectangle(fillBrush, ox + 9, 5, 14, 2);
            g.FillRectangle(fillBrush, ox + 9, 25, 14, 2);
        }

        // Cell 6 (x=192): WaitingBackground — original Legacy arrow + small steel-blue hourglass
        {
            int ox = 192;
            if (File.Exists(legacyCursorPath))
            {
                using var orig = new Bitmap(legacyCursorPath);
                g.DrawImage(orig, new Rectangle(ox, 0, Math.Min(18, orig.Width), Math.Min(22, orig.Height)));
            }
            Point[] miniTop = { new(ox + 18, 15), new(ox + 28, 15), new(ox + 23, 22) };
            Point[] miniBot = { new(ox + 23, 22), new(ox + 28, 29), new(ox + 18, 29) };
            g.FillPolygon(fillBrush, miniTop);
            g.FillPolygon(accentBrush, miniBot);
            g.DrawPolygon(thinBorderPen, miniTop);
            g.DrawPolygon(thinBorderPen, miniBot);
        }

        atlas.Save(outPath, ImageFormat.Png);
    }

    private static Bitmap CropBitmap(Bitmap src, Rectangle rect)
    {
        Rectangle clamped = Rectangle.Intersect(rect, new Rectangle(0, 0, src.Width, src.Height));
        var bmp = new Bitmap(Math.Max(1, clamped.Width), Math.Max(1, clamped.Height), PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.DrawImage(src, new Rectangle(0, 0, bmp.Width, bmp.Height), clamped, GraphicsUnit.Pixel);
        return bmp;
    }

    private static void DrawJointSpanned(Graphics g, Bitmap src, Rectangle srcRect, Rectangle dstBounds, float brightness, bool spanVertical)
    {
        srcRect = Rectangle.Intersect(srcRect, new Rectangle(0, 0, src.Width, src.Height));
        if (srcRect.Width <= 0 || srcRect.Height <= 0) { return; }

        // Trim transparent padding inside srcRect so invisible margins NEVER create empty gaps at joints!
        Rectangle tight = FindTightAlphaBoundsInRegion(src, srcRect, alphaThreshold: 14);
        if (tight.Width > 0 && tight.Height > 0)
        {
            srcRect = tight;
        }

        int w, h, x, y;
        if (spanVertical)
        {
            // Vertical limbs (Torso, Thigh, Shin, Arm, Forearm, Hand) MUST span 100% of joint-to-joint dstBounds.Height!
            h = dstBounds.Height;
            float propW = srcRect.Width * ((float)h / srcRect.Height);
            w = Math.Clamp((int)Math.Round(propW), Math.Max(8, (int)Math.Round(dstBounds.Width * 0.78f)), dstBounds.Width);
            x = dstBounds.X + (dstBounds.Width - w) / 2;
            y = dstBounds.Y;
        }
        else
        {
            // Horizontal limbs (Boots/Feet) MUST span 100% of dstBounds.Width and sit flush at sole bottom!
            w = dstBounds.Width;
            float propH = srcRect.Height * ((float)w / srcRect.Width);
            h = Math.Clamp((int)Math.Round(propH), Math.Max(8, (int)Math.Round(dstBounds.Height * 0.80f)), dstBounds.Height);
            x = dstBounds.X;
            y = dstBounds.Bottom - h;
        }

        using var attrs = new ImageAttributes();
        attrs.SetWrapMode(WrapMode.TileFlipXY);
        if (Math.Abs(brightness - 1.0f) > 0.001f)
        {
            var cm = new ColorMatrix(new[]
            {
                new[] { brightness, 0f, 0f, 0f, 0f },
                new[] { 0f, brightness, 0f, 0f, 0f },
                new[] { 0f, 0f, brightness, 0f, 0f },
                new[] { 0f, 0f, 0f, 1f, 0f },
                new[] { 0f, 0f, 0f, 0f, 1f }
            });
            attrs.SetColorMatrix(cm);
        }

        g.DrawImage(src, new Rectangle(x, y, w, h), srcRect.X, srcRect.Y, srcRect.Width, srcRect.Height, GraphicsUnit.Pixel, attrs);
    }

    private static void DrawFitCentered(Graphics g, Image src, Rectangle srcRect, Rectangle dstBounds, float brightness)
    {
        srcRect = Rectangle.Intersect(srcRect, new Rectangle(0, 0, src.Width, src.Height));
        if (srcRect.Width <= 0 || srcRect.Height <= 0) { return; }

        float scale = Math.Min((float)dstBounds.Width / srcRect.Width, (float)dstBounds.Height / srcRect.Height);
        int w = Math.Max(1, (int)Math.Round(srcRect.Width * scale));
        int h = Math.Max(1, (int)Math.Round(srcRect.Height * scale));
        int x = dstBounds.X + (dstBounds.Width - w) / 2;
        int y = dstBounds.Y + (dstBounds.Height - h) / 2;

        using var attrs = new ImageAttributes();
        if (Math.Abs(brightness - 1.0f) > 0.001f)
        {
            var cm = new ColorMatrix(new[]
            {
                new[] { brightness, 0f, 0f, 0f, 0f },
                new[] { 0f, brightness, 0f, 0f, 0f },
                new[] { 0f, 0f, brightness, 0f, 0f },
                new[] { 0f, 0f, 0f, 1f, 0f },
                new[] { 0f, 0f, 0f, 0f, 1f }
            });
            attrs.SetColorMatrix(cm);
        }

        g.DrawImage(src, new Rectangle(x, y, w, h), srcRect.X, srcRect.Y, srcRect.Width, srcRect.Height, GraphicsUnit.Pixel, attrs);
    }

    private static List<LegacyItemEntry> ParseLegacyItems(string legacyContentDir)
    {
        var list = new List<LegacyItemEntry>();
        string itemsDir = Path.Combine(legacyContentDir, "Items");
        if (!Directory.Exists(itemsDir)) { return list; }

        foreach (string xmlPath in Directory.EnumerateFiles(itemsDir, "*.xml", SearchOption.AllDirectories))
        {
            XDocument doc;
            try { doc = XDocument.Load(xmlPath); }
            catch { continue; }

            string xmlRelDir = Path.GetRelativePath(legacyContentDir, Path.GetDirectoryName(xmlPath)!).Replace('\\', '/');

            foreach (XElement itemEl in doc.Descendants().Where(e => e.Name.LocalName.Equals("Item", StringComparison.OrdinalIgnoreCase)))
            {
                string name = GetAttr(itemEl, "name");
                string id = GetAttr(itemEl, "identifier");
                if (string.IsNullOrWhiteSpace(id))
                {
                    id = NormalizeId(name);
                }
                if (string.IsNullOrWhiteSpace(id)) { continue; }

                SpriteRef? mainSprite = ParseSpriteElement(itemEl.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("Sprite", StringComparison.OrdinalIgnoreCase)), xmlRelDir);
                SpriteRef? invSprite = ParseSpriteElement(itemEl.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("InventoryIcon", StringComparison.OrdinalIgnoreCase)), xmlRelDir);

                SpriteRef? barrelSprite = null;
                SpriteRef? crosshairSprite = null;
                SpriteRef? disabledCrosshairSprite = null;

                var turretEl = itemEl.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("Turret", StringComparison.OrdinalIgnoreCase));
                if (turretEl != null)
                {
                    string barrelPath = GetAttr(turretEl, "barrelsprite");
                    if (!string.IsNullOrWhiteSpace(barrelPath))
                    {
                        string resolved = ResolveLegacyRelative(barrelPath, xmlRelDir);
                        barrelSprite = new SpriteRef(resolved, "", GetAttr(turretEl, "origin"));
                    }
                    crosshairSprite = ParseSpriteElement(turretEl.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("Crosshair", StringComparison.OrdinalIgnoreCase)), xmlRelDir);
                    disabledCrosshairSprite = ParseSpriteElement(turretEl.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("DisabledCrosshair", StringComparison.OrdinalIgnoreCase)), xmlRelDir);
                }

                var soundFiles = itemEl.Descendants()
                    .Where(e => e.Name.LocalName.Equals("sound", StringComparison.OrdinalIgnoreCase))
                    .Select(e => GetAttr(e, "file"))
                    .Where(f => !string.IsNullOrWhiteSpace(f))
                    .Select(f => ResolveLegacyRelative(f, xmlRelDir))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                if (mainSprite != null || invSprite != null || barrelSprite != null)
                {
                    list.Add(new LegacyItemEntry(
                        id.ToLowerInvariant(),
                        name,
                        Path.GetRelativePath(legacyContentDir, xmlPath).Replace('\\', '/'),
                        mainSprite,
                        invSprite,
                        barrelSprite,
                        crosshairSprite,
                        disabledCrosshairSprite,
                        soundFiles));
                }
            }
        }
        return list;
    }

    private static SpriteRef? ParseSpriteElement(XElement? el, string xmlRelDir)
    {
        if (el == null) { return null; }
        string tex = GetAttr(el, "texture");
        if (string.IsNullOrWhiteSpace(tex)) { return null; }
        string resolved = ResolveLegacyRelative(tex, xmlRelDir);
        return new SpriteRef(resolved, GetAttr(el, "sourcerect"), GetAttr(el, "origin"));
    }

    private static string ResolveLegacyRelative(string rawPath, string xmlRelDir)
    {
        string normalized = rawPath.Replace('\\', '/').Trim();
        if (normalized.StartsWith("Content/", StringComparison.OrdinalIgnoreCase))
        {
            return normalized.Substring("Content/".Length);
        }
        if (normalized.Contains('/'))
        {
            return normalized;
        }
        return $"{xmlRelDir}/{normalized}";
    }

    private static HashSet<string> ParseModernItemIds(string modernContentDir)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string itemsDir = Path.Combine(modernContentDir, "Items");
        if (!Directory.Exists(itemsDir)) { return ids; }

        foreach (string xmlPath in Directory.EnumerateFiles(itemsDir, "*.xml", SearchOption.AllDirectories))
        {
            XDocument doc;
            try { doc = XDocument.Load(xmlPath); }
            catch { continue; }

            foreach (XElement itemEl in doc.Descendants().Where(e => e.Name.LocalName.Equals("Item", StringComparison.OrdinalIgnoreCase)))
            {
                string id = GetAttr(itemEl, "identifier");
                if (!string.IsNullOrWhiteSpace(id))
                {
                    ids.Add(id.ToLowerInvariant());
                }
            }
        }
        return ids;
    }

    private static List<LegacyStructureEntry> ParseLegacyStructures(string legacyContentDir)
    {
        var list = new List<LegacyStructureEntry>();
        string path = Path.Combine(legacyContentDir, "Map", "StructurePrefabs.xml");
        if (!File.Exists(path)) { return list; }

        XDocument doc = XDocument.Load(path);
        if (doc.Root == null) { return list; }
        foreach (XElement sEl in doc.Root.Elements())
        {
            string tag = sEl.Name.LocalName;
            string name = GetAttr(sEl, "name");
            if (string.IsNullOrWhiteSpace(name)) { name = tag; }
            string id = GetAttr(sEl, "identifier");
            if (string.IsNullOrWhiteSpace(id)) { id = tag; }
            var spriteEl = sEl.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("sprite", StringComparison.OrdinalIgnoreCase));
            if (spriteEl == null) { continue; }
            string tex = ResolveLegacyRelative(GetAttr(spriteEl, "texture"), "Map");
            string rect = GetAttr(spriteEl, "sourcerect");
            if (!string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(tex))
            {
                list.Add(new LegacyStructureEntry(id.ToLowerInvariant(), name, tex, rect));
            }
        }
        return list;
    }

    private static HashSet<string> ParseModernStructureIds(string modernContentDir)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string mapDir = Path.Combine(modernContentDir, "Map");
        if (!Directory.Exists(mapDir)) { return ids; }

        foreach (string xmlPath in Directory.EnumerateFiles(mapDir, "*Structure*.xml", SearchOption.AllDirectories))
        {
            XDocument doc;
            try { doc = XDocument.Load(xmlPath); }
            catch { continue; }
            if (doc.Root == null) { continue; }
            foreach (XElement sEl in doc.Root.Elements())
            {
                if (sEl.Name.LocalName.Equals("Override", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (XElement inner in sEl.Elements())
                    {
                        string id2 = GetAttr(inner, "identifier");
                        if (string.IsNullOrWhiteSpace(id2)) { id2 = inner.Name.LocalName; }
                        if (!string.IsNullOrWhiteSpace(id2)) { ids.Add(id2.ToLowerInvariant()); }
                    }
                    continue;
                }
                string id = GetAttr(sEl, "identifier");
                if (string.IsNullOrWhiteSpace(id)) { id = sEl.Name.LocalName; }
                if (!string.IsNullOrWhiteSpace(id)) { ids.Add(id.ToLowerInvariant()); }
            }
        }
        return ids;
    }

    // v0.9.11.2: Exclude Legacy raw item entries whose original sprite was either an unreadable 8x3px bullet dot
    // (revolverround -> blurry smudge across 6 revolver chambers) or an identical generic 8x16px grey med.png vial
    // shared across 13 completely different chemicals/metals (aluminium, morbusine, ethanol, calyxanide, etc.).
    // Keeping their crisp, Legacy-graded modern 64x64 InventoryIconAtlas slots prevents visual corruption & confusion.
    private static readonly HashSet<string> ExcludedUnreadableLegacyItemIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "revolverround",
        "aluminium",
        "calyxanide",
        "chloralhydrate",
        "chlorine",
        "ethanol",
        "flashpowder",
        "liquidoxygenite",
        "morbusine",
        "nitroglycerin",
        "phosphorus",
        "potassium",
        "stabilozine",
        "sulphuricacid",
    };

    private static Dictionary<string, LegacyItemEntry> BuildItemMappings(List<LegacyItemEntry> legacyItems, HashSet<string> modernIds)
    {
        var result = new Dictionary<string, LegacyItemEntry>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in legacyItems)
        {
            if (modernIds.Contains(entry.LegacyId) && !ExcludedUnreadableLegacyItemIds.Contains(entry.LegacyId) && !result.ContainsKey(entry.LegacyId))
            {
                result[entry.LegacyId] = entry;
            }
            string nameNorm = NormalizeId(entry.LegacyName);
            if (!string.IsNullOrEmpty(nameNorm) && modernIds.Contains(nameNorm) && !ExcludedUnreadableLegacyItemIds.Contains(nameNorm) && !result.ContainsKey(nameNorm))
            {
                result[nameNorm] = entry;
            }
            if (CuratedItemAliases.TryGetValue(entry.LegacyId, out string[]? targets) ||
                (!string.IsNullOrEmpty(nameNorm) && CuratedItemAliases.TryGetValue(nameNorm, out targets)))
            {
                foreach (string target in targets)
                {
                    if (modernIds.Contains(target) && !ExcludedUnreadableLegacyItemIds.Contains(target) && !result.ContainsKey(target))
                    {
                        result[target] = entry;
                    }
                }
            }
        }
        return result;
    }

    private static Dictionary<string, LegacyStructureEntry> BuildStructureMappings(List<LegacyStructureEntry> legacyStructures, HashSet<string> modernIds)
    {
        var result = new Dictionary<string, LegacyStructureEntry>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in legacyStructures)
        {
            if (modernIds.Contains(entry.LegacyId) && !result.ContainsKey(entry.LegacyId))
            {
                result[entry.LegacyId] = entry;
            }
            string nameNorm = NormalizeId(entry.LegacyName);
            if (!string.IsNullOrEmpty(nameNorm) && modernIds.Contains(nameNorm) && !result.ContainsKey(nameNorm))
            {
                result[nameNorm] = entry;
            }
            if (CuratedStructureAliases.TryGetValue(entry.LegacyId, out string[]? targets) ||
                (!string.IsNullOrEmpty(nameNorm) && CuratedStructureAliases.TryGetValue(nameNorm, out targets)))
            {
                foreach (string target in targets)
                {
                    if (modernIds.Contains(target) && !result.ContainsKey(target))
                    {
                        result[target] = entry;
                    }
                }
            }
        }
        return result;
    }

    private static List<TextureRedirectEntry> BuildTextureRedirects(string legacyOutDir)
    {
        var list = new List<TextureRedirectEntry>();
        var seenModern = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string modernPath, string legacyPath, string category, string sourceType, bool matchByFileName = false)
        {
            string full = Path.Combine(legacyOutDir, legacyPath.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(full)) { return; }
            string norm = modernPath.Replace('\\', '/').TrimStart('/');
            if (seenModern.Add(norm))
            {
                list.Add(new TextureRedirectEntry(norm, legacyPath.Replace('\\', '/'), category, sourceType, matchByFileName));
            }
        }

        // 1. ORIGINAL LEGACY DIRECT ASSETS (Highest Priority — unmodified original 2017-2018 Legacy PNGs!)
        Add("Items/Electricity/lamp.png", "Items/Electricity/lamp.png", "Environment", "OriginalLegacy");
        Add("Items/Electricity/lightsprite.png", "Items/Electricity/lightsprite.png", "Environment", "OriginalLegacy");
        Add("Items/connector.png", "Items/connector.png", "ItemOrCharacter", "OriginalLegacy", matchByFileName: true);
        Add("Items/connectionpanel.png", "Items/connectionpanel.png", "ItemOrCharacter", "OriginalLegacy", matchByFileName: true);
        Add("Items/wireCorner.png", "Items/wireCorner.png", "ItemOrCharacter", "OriginalLegacy", matchByFileName: true);
        Add("Items/wireHorizontal.png", "Items/wireHorizontal.png", "ItemOrCharacter", "OriginalLegacy", matchByFileName: true);
        Add("Items/wireVertical.png", "Items/wireVertical.png", "ItemOrCharacter", "OriginalLegacy", matchByFileName: true);
        Add("Items/Command/pingCircle.png", "Items/Engine/pingCircle.png", "ItemOrCharacter", "OriginalLegacy", matchByFileName: true);
        Add("Items/Command/sonarBlip.png", "Items/Engine/radarBlip.png", "ItemOrCharacter", "OriginalLegacy", matchByFileName: true);
        Add("Items/Command/sonarOverlay.png", "Items/Engine/radarOverlay.png", "ItemOrCharacter", "OriginalLegacy", matchByFileName: true);
        Add("Particles/Smoke.png", "Particles/Smoke.png", "Environment", "OriginalLegacy", matchByFileName: true);
        Add("Particles/SmokeParticleSheet.png", "Particles/SmokeParticleSheet.png", "Environment", "OriginalLegacy", matchByFileName: true);
        Add("Particles/FlameRoundParticleSheet.png", "Particles/FlameRoundParticleSheet.png", "Environment", "OriginalLegacy", matchByFileName: true);
        Add("Particles/burnt.png", "Particles/burnt.png", "Environment", "OriginalLegacy", matchByFileName: true);
        Add("Particles/explosiondecal.png", "Particles/explosiondecal.png", "Environment", "OriginalLegacy", matchByFileName: true);
        Add("Particles/Spatter1.png", "Particles/Spatter1.png", "Environment", "OriginalLegacy", matchByFileName: true);
        Add("Particles/Spatter2.png", "Particles/Spatter2.png", "Environment", "OriginalLegacy", matchByFileName: true);
        Add("Particles/Spatter3.png", "Particles/Spatter3.png", "Environment", "OriginalLegacy", matchByFileName: true);
        Add("Lights/alphaOne.png", "Lights/alphaOne.png", "Environment", "OriginalLegacy", matchByFileName: true);
        Add("Lights/visioncircle.png", "Lights/visioncircle.png", "Environment", "OriginalLegacy", matchByFileName: true);
        Add("Map/walldamage.png", "Map/walldamage.png", "Environment", "OriginalLegacy", matchByFileName: true);
        Add("Map/dustparticles.png", "Map/dustparticles.png", "Environment", "OriginalLegacy", matchByFileName: true);
        Add("Map/iceWall.png", "Map/iceWall.png", "Environment", "OriginalLegacy", matchByFileName: true);
        Add("UI/waterbump.png", "UI/waterbump.png", "Environment", "OriginalLegacy", matchByFileName: true);
        Add("UI/noise.png", "UI/noise.png", "UI", "OriginalLegacy", matchByFileName: true);
        Add("UI/caret.png", "UI/caret.png", "UI", "OriginalLegacy", matchByFileName: true);

        // 1b. EXACT-DIMENSION UPSCALED ORIGINAL LEGACY ASSETS (0 dimension mismatches across all redirects!)
        foreach (var (modernRel, _, cat) in LegacyAtlasInlays.ExactSizeLegacyRedirects)
        {
            Add(modernRel, $"WorldAdapted/{modernRel}", cat, "AdaptedLegacy", matchByFileName: true);
        }

        // 1c. v0.9.12.1 Global Legacy Radial Falloff Lighting (1024x1024 exact match to modern pointlight_bounce/bright!)
        Add("Lights/pointlight_bounce.png", "Adapted/Lights/pointlight_legacy.png", "Lighting", "AdaptedLegacy", matchByFileName: true);
        Add("Lights/pointlight_bright.png", "Adapted/Lights/pointlight_legacy.png", "Lighting", "AdaptedLegacy", matchByFileName: true);

        // Note: Map/testroom.png (1024x1024 native Legacy wall atlas) was visually & quantitatively tested and
        // reverted to untouched original Content/Legacy/Map/testroom.png because 1:1 re-filtering softened rivets (-5.7% edge energy).

        // 2. ADAPTED LEGACY ATLASES (Original Legacy art recomposed/inlaid into modern atlas coordinates)
        string[] humanAtlases =
        {
            "Human_male.png", "Human_female.png",
            "Human_male_heads.png", "Human_female_heads.png",
            "Human_male_heads_mask.png", "Human_female_heads_mask.png",
            "Human_male_hair.png", "Human_female_hair.png",
            "Human_beards.png", "Human_head_accessories.png",
            "Human_damageoverlay.png", "Human_male_mask.png", "Human_female_mask.png"
        };
        foreach (string h in humanAtlases)
        {
            Add($"Characters/Human/{h}", $"Characters/Human/{h}", "ItemOrCharacter", "AdaptedLegacy", matchByFileName: true);
        }

        string jobOutDir = Path.Combine(legacyOutDir, "Items", "Jobgear", "ModernAtlases");
        if (Directory.Exists(jobOutDir))
        {
            foreach (string png in Directory.EnumerateFiles(jobOutDir, "*.png").OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                string fn = Path.GetFileName(png);
                Add($"Items/Jobgear/{fn}", $"Items/Jobgear/ModernAtlases/{fn}", "ItemOrCharacter", "AdaptedLegacy", matchByFileName: true);
            }
        }

        string divOutDir = Path.Combine(legacyOutDir, "Items", "Diving", "ModernAtlases");
        if (Directory.Exists(divOutDir))
        {
            foreach (string png in Directory.EnumerateFiles(divOutDir, "*.png").OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                string fn = Path.GetFileName(png);
                Add($"Items/Diving/{fn}", $"Items/Diving/ModernAtlases/{fn}", "ItemOrCharacter", "AdaptedLegacy", matchByFileName: true);
            }
        }

        // Direct Legacy-inlaid modern world atlases (Door, Hatch, Button, Ladder)
        Add("Items/Door/door.png", "WorldAdapted/Items/Door/door.png", "Environment", "AdaptedLegacy");
        Add("Items/Door/hatch.png", "WorldAdapted/Items/Door/hatch.png", "Environment", "AdaptedLegacy");
        Add("Items/Button/button.png", "WorldAdapted/Items/Button/button.png", "Environment", "AdaptedLegacy");
        Add("Items/Ladder/ladder.png", "WorldAdapted/Items/Ladder/ladder.png", "Environment", "AdaptedLegacy");

        // 3. PROCEDURALLY ADAPTED MODERN ATLASES (UI + World/Outposts/Biomes/Shipwrecks/Equipment)
        foreach (string uiName in LegacyWorldAndUIGenerator.AdaptedUIAtlasNames)
        {
            Add($"UI/{uiName}", $"UI/ModernAdapted/{uiName}", "UI", "ProcedurallyAdaptedModern", matchByFileName: true);
        }

        var inlaidSet = new HashSet<string>(LegacyAtlasInlays.InlaidAdaptedAtlasPaths, StringComparer.OrdinalIgnoreCase);

        // Preserve the original bindings when regenerating only manifests for a pre-wall asset set.
        if (File.Exists(Path.Combine(legacyOutDir, LegacyWallMaterials.Target(LegacyWallMaterials.HistoricSheet))))
        {
            inlaidSet.UnionWith(LegacyWallMaterials.Sheets);
            Add(LegacyWallMaterials.HistoricSheet, LegacyWallMaterials.Target(LegacyWallMaterials.HistoricSheet), "Environment", "AdaptedLegacy");
        }
        foreach (var (modernRel, cat) in LegacyWorldAndUIGenerator.AdaptedWorldAndEquipmentAtlases)
        {
            string mappedCat = cat switch
            {
                "Environment" => "Environment",
                "UI" => "UI",
                _ => "ItemOrCharacter"
            };
            string srcType = inlaidSet.Contains(modernRel) ? "AdaptedLegacy" : "ProcedurallyAdaptedModern";
            Add(modernRel, $"WorldAdapted/{modernRel}", mappedCat, srcType);
        }

        string extraRoot=Path.Combine(legacyOutDir,"QualityModern");
        if (!LegacyTextureDegrader.Hd && Directory.Exists(extraRoot))
        {
            foreach (string file in Directory.EnumerateFiles(extraRoot,"*.png",SearchOption.AllDirectories).OrderBy(p=>p,StringComparer.OrdinalIgnoreCase))
            {
                string rel=Path.GetRelativePath(extraRoot,file).Replace('\\','/');
                Add(rel,"QualityModern/"+rel,rel.StartsWith("Map/",StringComparison.OrdinalIgnoreCase)?"Environment":"ItemOrCharacter","ProcedurallyAdaptedModern");
            }
        }
        return list;
    }

    private static readonly Dictionary<string, (int W, int H)> ImageSizeCache = new(StringComparer.OrdinalIgnoreCase);

    private static string ClampSourceRectToImageBounds(string rawRect, string fullImagePath)
    {
        if (string.IsNullOrWhiteSpace(rawRect) || !File.Exists(fullImagePath)) { return rawRect; }
        string[] parts = rawRect.Split(',');
        if (parts.Length != 4 ||
            !int.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int x) ||
            !int.TryParse(parts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int y) ||
            !int.TryParse(parts[2].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int w) ||
            !int.TryParse(parts[3].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int h))
        {
            return rawRect;
        }

        if (!ImageSizeCache.TryGetValue(fullImagePath, out var dims))
        {
            using var img = Image.FromFile(fullImagePath);
            dims = (img.Width, img.Height);
            ImageSizeCache[fullImagePath] = dims;
        }

        int cx = Math.Clamp(x, 0, Math.Max(0, dims.W - 1));
        int cy = Math.Clamp(y, 0, Math.Max(0, dims.H - 1));
        int cw = Math.Clamp(w, 1, Math.Max(1, dims.W - cx));
        int ch = Math.Clamp(h, 1, Math.Max(1, dims.H - cy));
        return $"{cx},{cy},{cw},{ch}";
    }

    private static void WriteLayerBindings(XElement root)
    {
        root.SetAttributeValue("qualityProfile", LegacyTextureDegrader.Hd ? "HD" : "Authentic");
        foreach (var e in root.Descendants("Item"))
        {
            // The authored inventory glyph lives on a different sheet from this world sprite.
            if ((string?)e.Attribute("id") is "bikehorn" or "handcuffs" or "idcard")
            { e.SetAttributeValue("worldBinding", "sprite"); }
        }
    }

    private static void WriteSpriteManifest(
        string outPath,
        Dictionary<string, LegacyItemEntry> matchedItems,
        Dictionary<string, LegacyStructureEntry> matchedStructures,
        List<TextureRedirectEntry> textureRedirects,
        string legacyOutDir)
    {
        var root = new XElement("LegacySpriteManifest");
        var itemsEl = new XElement("Items");

        foreach (var kvp in matchedItems.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            var e = kvp.Value;
            var el = new XElement("Item", new XAttribute("id", kvp.Key), new XAttribute("legacyName", e.LegacyName));
            if (e.MainSprite != null)
            {
                string fullMain = Path.Combine(legacyOutDir, e.MainSprite.TexturePath.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(fullMain))
                {
                    el.SetAttributeValue("texture", e.MainSprite.TexturePath);
                    if (!string.IsNullOrWhiteSpace(e.MainSprite.SourceRect))
                    {
                        el.SetAttributeValue("sourcerect", ClampSourceRectToImageBounds(e.MainSprite.SourceRect, fullMain));
                    }
                    if (!string.IsNullOrWhiteSpace(e.MainSprite.Origin)) { el.SetAttributeValue("origin", e.MainSprite.Origin); }
                }
            }
            if (e.InventoryIcon != null)
            {
                string fullInv = Path.Combine(legacyOutDir, e.InventoryIcon.TexturePath.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(fullInv))
                {
                    el.SetAttributeValue("invtexture", e.InventoryIcon.TexturePath);
                    if (!string.IsNullOrWhiteSpace(e.InventoryIcon.SourceRect))
                    {
                        el.SetAttributeValue("invsourcerect", ClampSourceRectToImageBounds(e.InventoryIcon.SourceRect, fullInv));
                    }
                }
            }
            if (e.BarrelSprite != null && File.Exists(Path.Combine(legacyOutDir, e.BarrelSprite.TexturePath.Replace('/', Path.DirectorySeparatorChar))))
            {
                el.SetAttributeValue("barreltexture", e.BarrelSprite.TexturePath);
                if (!string.IsNullOrWhiteSpace(e.BarrelSprite.Origin)) { el.SetAttributeValue("barrelorigin", e.BarrelSprite.Origin); }
            }
            if (e.CrosshairSprite != null)
            {
                string fullCh = Path.Combine(legacyOutDir, e.CrosshairSprite.TexturePath.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(fullCh))
                {
                    el.SetAttributeValue("crosshairtexture", e.CrosshairSprite.TexturePath);
                    if (!string.IsNullOrWhiteSpace(e.CrosshairSprite.SourceRect))
                    {
                        el.SetAttributeValue("crosshairsourcerect", ClampSourceRectToImageBounds(e.CrosshairSprite.SourceRect, fullCh));
                    }
                }
            }
            if (e.DisabledCrosshairSprite != null)
            {
                string fullDch = Path.Combine(legacyOutDir, e.DisabledCrosshairSprite.TexturePath.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(fullDch))
                {
                    el.SetAttributeValue("disabledcrosshairtexture", e.DisabledCrosshairSprite.TexturePath);
                    if (!string.IsNullOrWhiteSpace(e.DisabledCrosshairSprite.SourceRect))
                    {
                        el.SetAttributeValue("disabledcrosshairsourcerect", ClampSourceRectToImageBounds(e.DisabledCrosshairSprite.SourceRect, fullDch));
                    }
                }
            }
            if (el.Attributes().Count() > 2)
            {
                itemsEl.Add(el);
            }
        }
        root.Add(itemsEl);

        var structsEl = new XElement("Structures");
        foreach (var kvp in matchedStructures.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            var s = kvp.Value;
            string fullStruct = Path.Combine(legacyOutDir, s.TexturePath.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(fullStruct)) { continue; }
            var el = new XElement("Structure",
                new XAttribute("id", kvp.Key),
                new XAttribute("legacyName", s.LegacyName),
                new XAttribute("texture", s.TexturePath));
            if (!string.IsNullOrWhiteSpace(s.SourceRect))
            {
                el.SetAttributeValue("sourcerect", ClampSourceRectToImageBounds(s.SourceRect, fullStruct));
            }
            if (textureRedirects.Any(r => r.ModernPath == LegacyWallMaterials.HistoricSheet) &&
                LegacyWallMaterials.UsesAtlasLayers(s.TexturePath, kvp.Key))
            { el.SetAttributeValue("atlasLayers", true); }
            structsEl.Add(el);
        }
        root.Add(structsEl);

        var redirectsEl = new XElement("TextureRedirects");
        foreach (var r in textureRedirects)
        {
            var el = new XElement("Redirect",
                new XAttribute("modernPath", r.ModernPath),
                new XAttribute("legacyPath", r.LegacyPath),
                new XAttribute("category", r.Category),
                new XAttribute("sourceType", r.SourceType));
            if (r.MatchByFileName)
            {
                el.SetAttributeValue("matchByFileName", "true");
            }
            redirectsEl.Add(el);
        }
        root.Add(redirectsEl);

        WriteLayerBindings(root);
        new XDocument(new XDeclaration("1.0", "utf-8", "yes"), root).Save(outPath);
    }

    private static void WriteSoundManifest(string outPath, string legacyContentDir, string legacyOutDir)
    {
        var root = new XElement("LegacySoundManifest");
        var soundsEl = new XElement("SoundOverrides");

        var addedModernPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var addedFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddPathMapping(string modernRel, string legacyRel, bool alsoBindFileName = false)
        {
            string fullLegacy = Path.Combine(legacyOutDir, legacyRel.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(fullLegacy)) { return; }

            string normModern = modernRel.Replace('\\', '/').TrimStart('/');
            if (addedModernPaths.Add(normModern))
            {
                var el = new XElement("Sound",
                    new XAttribute("modernPath", normModern),
                    new XAttribute("legacyPath", legacyRel.Replace('\\', '/')));
                string fn = Path.GetFileName(normModern);
                if (alsoBindFileName && !string.IsNullOrEmpty(fn) && addedFileNames.Add(fn))
                {
                    el.Add(new XAttribute("fileName", fn));
                }
                soundsEl.Add(el);
            }
        }

        // =========================================================================
        // 1. FOOTSTEPS (Metal, Armor, Heavy Armor, Clown, Water)
        // =========================================================================
        for (int i = 1; i <= 16; i++)
        {
            AddPathMapping($"Sounds/Footsteps/Metal/FootstepMetal{i}.ogg", $"Sounds/Footsteps/Metal/metal-0{((i - 1) % 7) + 1}.ogg", alsoBindFileName: true);
        }
        for (int i = 1; i <= 5; i++)
        {
            AddPathMapping($"Sounds/Footsteps/Armor/FootstepArmor{i}.ogg", $"Sounds/Footsteps/Armor/armor-0{((i - 1) % 3) + 1}.ogg", alsoBindFileName: true);
        }
        for (int i = 1; i <= 4; i++)
        {
            AddPathMapping($"Sounds/Footsteps/Armor/FootstepArmorHeavy{i}.ogg", $"Sounds/Footsteps/Armor/armor-0{((i - 1) % 3) + 1}.ogg", alsoBindFileName: true);
        }
        for (int i = 1; i <= 4; i++)
        {
            AddPathMapping($"Sounds/Footsteps/Clown/FootstepClown{i}.ogg", $"Sounds/Footsteps/Clown/clown-0{((i - 1) % 2) + 1}.ogg", alsoBindFileName: true);
        }
        for (int i = 1; i <= 5; i++)
        {
            AddPathMapping($"Sounds/Footsteps/Water/FootstepWater{i}.ogg", $"Sounds/Water/Splash{i - 1}.ogg", alsoBindFileName: true);
        }

        // =========================================================================
        // 2. DOORS, HATCHES, DUCTS & DOCKING PORTS
        // =========================================================================
        for (int i = 1; i <= 4; i++)
        {
            AddPathMapping($"Items/Door/Door{i}.ogg", "Items/Door/door.ogg", alsoBindFileName: true);
        }
        AddPathMapping("Items/Door/DoorBreak1.ogg", "Items/Door/doorBreak1.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Door/DoorBreak2.ogg", "Items/Door/doorBreak2.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Door/Duct1.ogg", "Items/Door/duct.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Door/Duct2.ogg", "Items/Door/duct.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Door/DuctBreak.ogg", "Items/Door/ductBreak.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Door/DockingPort1.ogg", "Items/Door/dockingport1.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Door/DockingPort2.ogg", "Items/Door/dockingport2.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Alien/AlienDoorOpen1.ogg", "Items/Artifacts/aliendoor.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Alien/AlienDoorClose1.ogg", "Items/Artifacts/aliendoor.ogg", alsoBindFileName: true);

        // =========================================================================
        // 3. BUTTONS, SWITCHES & VALVES
        // =========================================================================
        AddPathMapping("Items/Button/Button.ogg", "Items/Button/beep.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Button/Switch1.ogg", "Items/Button/switch.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Button/Switch2.ogg", "Items/Button/switch.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Alien/AlienButton.ogg", "Items/Button/beep.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Pump/ValveOpen1.ogg", "Items/Button/switch.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Pump/ValveOpen2.ogg", "Items/Button/switch.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Pump/ValveClose1.ogg", "Items/Button/switch.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Pump/ValveClose2.ogg", "Items/Button/switch.ogg", alsoBindFileName: true);

        // =========================================================================
        // 4. ELECTRICAL EQUIPMENT, ALARMS, SONAR, OXYGEN & FABRICATORS
        // =========================================================================
        AddPathMapping("Items/PowerOnHeavy1.ogg", "Items/Electricity/powerOn.ogg", alsoBindFileName: true);
        AddPathMapping("Items/PowerOnHeavy2.ogg", "Items/Electricity/powerOn.ogg", alsoBindFileName: true);
        AddPathMapping("Items/PowerOnLight1.ogg", "Items/Electricity/powerOn.ogg", alsoBindFileName: true);
        AddPathMapping("Items/PowerOnLight2.ogg", "Items/Electricity/powerOn.ogg", alsoBindFileName: true);
        AddPathMapping("Items/PowerOnLight3.ogg", "Items/Electricity/powerOn.ogg", alsoBindFileName: true);
        for (int i = 1; i <= 5; i++)
        {
            AddPathMapping($"Items/Electricity/Zap{i}.ogg", $"Items/Electricity/zap{((i - 1) % 4) + 1}.ogg", alsoBindFileName: true);
            AddPathMapping($"Items/Electricity/MACHINERY_zap_EMP_{i}.ogg", $"Items/Electricity/zap{((i - 1) % 4) + 1}.ogg", alsoBindFileName: true);
        }
        for (int i = 1; i <= 13; i++)
        {
            AddPathMapping($"Items/Electricity/MACHINERY_zap{i}.ogg", $"Items/Electricity/zap{((i - 1) % 4) + 1}.ogg", alsoBindFileName: true);
        }
        AddPathMapping("Sounds/Damage/Electrocution1.ogg", "Items/Electricity/zap1.ogg", alsoBindFileName: true);
        AddPathMapping("Items/WarningBeep.ogg", "Items/warningBeep.ogg", alsoBindFileName: true);
        AddPathMapping("Items/WarningBeepSlow.ogg", "Items/warningBeep.ogg", alsoBindFileName: true);
        AddPathMapping("Items/AlarmBuzzerLoop.ogg", "Items/warningBeep.ogg", alsoBindFileName: true);
        AddPathMapping("Items/AlarmDivingLoop.ogg", "Items/warningBeep.ogg", alsoBindFileName: true);
        AddPathMapping("Items/WarningSiren.ogg", "Items/warningSiren.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Command/SonarPing.ogg", "Items/Engine/radarPing.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Command/SonarPing2.ogg", "Items/Engine/radarPing.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Command/SonarPingFar.ogg", "Items/Engine/radarPing.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Command/SonarPingFar2.ogg", "Items/Engine/radarPing.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Weapons/SonarDecoy.ogg", "Items/Engine/radarPing.ogg", alsoBindFileName: true);
        AddPathMapping("Items/OxygenGenerator/OxygenGenerator.ogg", "Items/OxygenGenerator/oxygengenerator.ogg", alsoBindFileName: true);
        AddPathMapping("Items/OxygenGenerator/Ventilation.ogg", "Items/OxygenGenerator/ventilation.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Fabricators/Fabricator.ogg", "Items/Fabricators/fabricator.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Fabricators/Deconstructor.ogg", "Items/Fabricators/deconstructor.ogg", alsoBindFileName: true);

        // =========================================================================
        // 5. REACTOR, ENGINES & PUMPS
        // =========================================================================
        AddPathMapping("Items/Reactor/Reactor.ogg", "Items/Reactor/reactor.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Reactor/ReactorOverheatAlarm.ogg", "Items/warningSiren.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Engine/Engine.ogg", "Items/Engine/engine.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Pump/Pump.ogg", "Items/Pump/pump.ogg", alsoBindFileName: true);

        // =========================================================================
        // 6. WEAPONS, SHIP TURRETS & EXPLOSIONS
        // =========================================================================
        for (int i = 1; i <= 3; i++)
        {
            AddPathMapping($"Items/Weapons/Revolver{i}.ogg", "Items/Weapons/revolver.ogg", alsoBindFileName: true);
            AddPathMapping($"Items/Weapons/Railgun{i}.ogg", "Items/Weapons/railgun.ogg", alsoBindFileName: true);
            AddPathMapping($"Items/Weapons/HarpoonGun{i}.ogg", $"Items/Weapons/harpoon{((i - 1) % 2) + 1}.ogg", alsoBindFileName: true);
            AddPathMapping($"Items/Weapons/ExplosionSmall{i}.ogg", "Items/Reactor/explosion.ogg", alsoBindFileName: true);
            AddPathMapping($"Items/Weapons/ExplosionMedium{i}.ogg", "Items/Reactor/explosion.ogg", alsoBindFileName: true);
        }
        for (int i = 1; i <= 4; i++)
        {
            AddPathMapping($"Items/Weapons/StunBaton{i}.ogg", "Items/Weapons/stunbaton.ogg", alsoBindFileName: true);
        }
        AddPathMapping("Items/Weapons/SyringeGun1.ogg", "Items/Weapons/syringegun.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Weapons/SyringeGun2.ogg", "Items/Weapons/syringegun.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Weapons/StunGrenade.ogg", "Items/Weapons/stungrenade.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Weapons/TrueStunGrenade.ogg", "Items/Weapons/stungrenade.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Weapons/Smack1.ogg", "Items/Weapons/smack.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Weapons/Smack2.ogg", "Items/Weapons/smack.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Weapons/honk.ogg", "Items/Weapons/honk.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Jobgear/Clown/ClownExosuitHorn.ogg", "Items/Weapons/honk.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Weapons/ExplosionLarge1.ogg", "Items/Weapons/bigexplosion.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Weapons/ExplosionLarge2.ogg", "Items/Weapons/bigexplosion.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Weapons/ElectricalDischarger.ogg", "Items/Electricity/zap1.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Weapons/WEAPONS_electricalDischarge1.ogg", "Items/Electricity/zap2.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Weapons/WEAPONS_electricalDischarge2.ogg", "Items/Electricity/zap3.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Weapons/Emp.ogg", "Items/Electricity/zap4.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Alien/alienweapon.ogg", "Items/Artifacts/alienweapon.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Alien/AlienTurret1.ogg", "Items/Artifacts/alienweapon.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Alien/AlienTurret2.ogg", "Items/Artifacts/alienweapon.ogg", alsoBindFileName: true);

        // =========================================================================
        // 7. TOOLS, DIVING & MEDICAL
        // =========================================================================
        AddPathMapping("Items/Tools/WeldingLoop.ogg", "Items/Tools/weldingTool.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Tools/PlasmaCutterLoop.ogg", "Items/Tools/plasmaCutter.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Tools/Crowbar.ogg", "Items/Tools/crowbar.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Tools/Extinguisher.ogg", "Items/Tools/extinguisher.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Tools/FlareLoop.ogg", "Items/Tools/flare.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Tools/FlareIgnite.ogg", "Items/Tools/flare.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Diving/DivingSuitLoop1.ogg", "Items/Diving/divingSuit.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Diving/DivingSuitLoop2.ogg", "Items/Diving/divingSuit.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Diving/ScooterLoop.ogg", "Items/Diving/scooter.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Medical/Bandage1.ogg", "Items/Medical/bandage.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Medical/Bandage2.ogg", "Items/Medical/bandage.ogg", alsoBindFileName: true);
        AddPathMapping("Items/Medical/Syringe.ogg", "Items/Medical/syringe.ogg", alsoBindFileName: true);

        // =========================================================================
        // 8. DAMAGE, IMPACTS & HULL CREAKS
        // =========================================================================
        for (int i = 1; i <= 7; i++)
        {
            AddPathMapping($"Sounds/Damage/StructureBlunt{i}.ogg", $"Sounds/Damage/StructureBlunt{i}.ogg", alsoBindFileName: true);
        }
        for (int i = 1; i <= 5; i++)
        {
            AddPathMapping($"Sounds/Damage/StructureCrunch{i}.ogg", $"Sounds/Damage/StructureCrunch{i}.ogg", alsoBindFileName: true);
            AddPathMapping($"Sounds/Damage/Creak{i}.ogg", $"Sounds/Damage/creak{i}.ogg", alsoBindFileName: true);
            AddPathMapping($"Sounds/Impact/MetalImpactLight{i}.ogg", $"Sounds/Damage/StructureBlunt{((i - 1) % 4) + 1}.ogg", alsoBindFileName: true);
        }
        for (int i = 1; i <= 6; i++)
        {
            AddPathMapping($"Sounds/Hull/Hull{i}.ogg", $"Sounds/Damage/creak{((i - 1) % 5) + 1}.ogg", alsoBindFileName: true);
            AddPathMapping($"Sounds/Damage/HitMetal{i}.ogg", $"Sounds/Damage/StructureBlunt{((i - 1) % 10) + 1}.ogg", alsoBindFileName: true);
            AddPathMapping($"Sounds/Damage/LimbSlash{i}.ogg", $"Sounds/Damage/LimbSlash{((i - 1) % 3) + 1}.ogg", alsoBindFileName: true);
        }
        AddPathMapping("Sounds/Hull/HullLong1.ogg", "Sounds/Damage/creak4.ogg", alsoBindFileName: true);
        AddPathMapping("Sounds/Hull/HullLong2.ogg", "Sounds/Damage/creak5.ogg", alsoBindFileName: true);
        for (int i = 1; i <= 4; i++)
        {
            AddPathMapping($"Sounds/Damage/GlassImpact{i}.ogg", $"Sounds/Damage/GlassImpact{((i - 1) % 3) + 1}.ogg", alsoBindFileName: true);
            AddPathMapping($"Sounds/Damage/GlassBreak{i}.ogg", $"Sounds/Damage/GlassBreak{((i - 1) % 3) + 1}.ogg", alsoBindFileName: true);
            AddPathMapping($"Sounds/Damage/LimbBlunt{i}.ogg", $"Sounds/Damage/LimbBlunt{i}.ogg", alsoBindFileName: true);
            AddPathMapping($"Sounds/Damage/HitArmor{i}.ogg", $"Sounds/Damage/HitArmor{((i - 1) % 3) + 1}.ogg", alsoBindFileName: true);
            AddPathMapping($"Sounds/Impact/MetalImpactHeavy{i}.ogg", $"Sounds/Damage/StructureBlunt{i + 4}.ogg", alsoBindFileName: true);
        }
        AddPathMapping("Sounds/Damage/HitClown1.ogg", "Sounds/Damage/HitClown1.ogg", alsoBindFileName: true);
        AddPathMapping("Sounds/Damage/HitClown2.ogg", "Sounds/Damage/HitClown2.ogg", alsoBindFileName: true);
        AddPathMapping("Sounds/Damage/Implode.ogg", "Sounds/Damage/implode.ogg", alsoBindFileName: true);
        for (int i = 1; i <= 3; i++)
        {
            AddPathMapping($"Sounds/Impact/SoftImpact{i}.ogg", "Items/Tools/bump.ogg", alsoBindFileName: true);
        }

        // =========================================================================
        // 9. FLOODING, WATER, FIRE, DROWNING & UNDERWATER AMBIENCE
        // =========================================================================
        AddPathMapping("Sounds/Water/FlowSmall.ogg", "Sounds/Water/FlowSmall.ogg", alsoBindFileName: true);
        AddPathMapping("Sounds/Water/FlowMedium.ogg", "Sounds/Water/FlowMedium.ogg", alsoBindFileName: true);
        AddPathMapping("Sounds/Water/FlowLarge.ogg", "Sounds/Water/FlowLarge.ogg", alsoBindFileName: true);
        AddPathMapping("Sounds/Water/SplashLoop.ogg", "Sounds/Water/splashLoop.ogg", alsoBindFileName: true);
        AddPathMapping("Sounds/Water/BlackSmoker.ogg", "Sounds/Water/BlackSmoker.ogg", alsoBindFileName: true);
        AddPathMapping("Sounds/Water/WaterAmbienceIn.ogg", "Sounds/Water/WaterAmbience1.ogg", alsoBindFileName: true);
        AddPathMapping("Sounds/Water/WaterAmbienceOut.ogg", "Sounds/Water/WaterAmbience1.ogg", alsoBindFileName: true);
        AddPathMapping("Sounds/Water/WaterAmbienceMoving.ogg", "Sounds/Water/WaterAmbience2.ogg", alsoBindFileName: true);
        for (int i = 0; i <= 9; i++)
        {
            AddPathMapping($"Sounds/Water/Splash{i}.ogg", $"Sounds/Water/Splash{i}.ogg", alsoBindFileName: true);
        }
        for (int i = 1; i <= 5; i++)
        {
            AddPathMapping($"Sounds/Water/DrownMale{i}.ogg", $"Sounds/Water/Drown{((i - 1) % 4) + 1}.ogg", alsoBindFileName: true);
        }
        for (int i = 1; i <= 3; i++)
        {
            AddPathMapping($"Sounds/Water/DrownFemale{i}.ogg", $"Sounds/Water/Drown{((i - 1) % 4) + 1}.ogg", alsoBindFileName: true);
        }
        AddPathMapping("Sounds/FireSmall.ogg", "Sounds/fire.ogg", alsoBindFileName: true);
        AddPathMapping("Sounds/FireMedium.ogg", "Sounds/fire.ogg", alsoBindFileName: true);
        AddPathMapping("Sounds/FireLarge.ogg", "Sounds/firelarge.ogg", alsoBindFileName: true);
        for (int i = 1; i <= 11; i++)
        {
            AddPathMapping($"Sounds/Ambient/Ambient{i}.ogg", $"Sounds/Ambient/Ambient{i}.ogg", alsoBindFileName: true);
        }
        for (int i = 1; i <= 3; i++)
        {
            AddPathMapping($"Sounds/Ambient/DistantPod{i}.ogg", $"Sounds/Ambient/DistantPod{i}.ogg", alsoBindFileName: true);
        }
        AddPathMapping("Sounds/Ambient/GlacialMovement.ogg", "Sounds/Ambient/GlacialMovement.ogg", alsoBindFileName: true);

        // =========================================================================
        // 10. UI & ITEM INTERACTIONS
        // =========================================================================
        AddPathMapping("Sounds/PickItem.ogg", "Sounds/pickItem.ogg", alsoBindFileName: true);
        AddPathMapping("Sounds/PickItemFail.ogg", "Sounds/pickItemFail.ogg", alsoBindFileName: true);
        AddPathMapping("Sounds/DropItem.ogg", "Sounds/dropItem.ogg", alsoBindFileName: true);
        AddPathMapping("Sounds/UI/UImsg.ogg", "Sounds/UI/UImsg.ogg", alsoBindFileName: true);
        AddPathMapping("Sounds/UI/ChatMsg.ogg", "Sounds/UI/UImsg.ogg", alsoBindFileName: true);
        AddPathMapping("Sounds/UI/RadioMsg.ogg", "Sounds/UI/radiomsg.ogg", alsoBindFileName: true);
        AddPathMapping("Sounds/UI/DeadMsg.ogg", "Sounds/UI/deadmsg.ogg", alsoBindFileName: true);
        AddPathMapping("Sounds/UI/UI_labelSelect.ogg", "Sounds/UI/beep-shinymetal.ogg", alsoBindFileName: true);
        AddPathMapping("Sounds/UI/PopupMenu.ogg", "Sounds/UI/beep-shinymetal.ogg", alsoBindFileName: true);
        AddPathMapping("Sounds/UI/UI_labelCheckBox.ogg", "Sounds/UI/beep-shinymetal.ogg", alsoBindFileName: true);
        AddPathMapping("Sounds/UI/UI_labelMarkka.ogg", "Sounds/UI/beep-shinymetal.ogg", alsoBindFileName: true);
        AddPathMapping("Sounds/UI/UI_labelCart.ogg", "Sounds/UI/beep-shinymetal.ogg", alsoBindFileName: true);
        AddPathMapping("Sounds/UI/UIswitch1.ogg", "Sounds/UI/tap-zipper.ogg", alsoBindFileName: true);
        AddPathMapping("Sounds/UI/UIswitch2.ogg", "Sounds/UI/tap-zipper.ogg", alsoBindFileName: true);
        AddPathMapping("Sounds/UI/UIswitch3.ogg", "Sounds/UI/tap-zipper.ogg", alsoBindFileName: true);
        AddPathMapping("Sounds/UI/UI_labelCountPlus.ogg", "Sounds/UI/tap-zipper.ogg", alsoBindFileName: true);
        AddPathMapping("Sounds/UI/UI_labelCountMinus.ogg", "Sounds/UI/tap-zipper.ogg", alsoBindFileName: true);
        AddPathMapping("Sounds/UI/QuantityIncrease.ogg", "Sounds/UI/tap-zipper.ogg", alsoBindFileName: true);
        AddPathMapping("Sounds/UI/QuantityDecrease.ogg", "Sounds/UI/tap-zipper.ogg", alsoBindFileName: true);

        // =========================================================================
        // 11. CREATURES (STRICT PATH-SCOPED — ZERO attack1/idle1 COLLISIONS!)
        // =========================================================================
        // Crawler + Legacycrawler
        for (int i = 1; i <= 4; i++) { AddPathMapping($"Characters/Crawler/CRAWLER_attack{i}.ogg", $"Characters/Crawler/attack{((i - 1) % 2) + 1}.ogg", alsoBindFileName: true); }
        for (int i = 1; i <= 3; i++) { AddPathMapping($"Characters/Crawler/CRAWLER_idle{i}.ogg", $"Characters/Crawler/idle{((i - 1) % 2) + 1}.ogg", alsoBindFileName: true); }
        AddPathMapping("Characters/Legacycrawler/attack1.ogg", "Characters/Crawler/attack1.ogg");
        AddPathMapping("Characters/Legacycrawler/attack2.ogg", "Characters/Crawler/attack2.ogg");
        AddPathMapping("Characters/Legacycrawler/idle1.ogg", "Characters/Crawler/idle1.ogg");
        AddPathMapping("Characters/Legacycrawler/idle2.ogg", "Characters/Crawler/idle2.ogg");

        // Mantis & Mudraptor + Legacymantis
        for (int i = 1; i <= 3; i++)
        {
            AddPathMapping($"Characters/Mudraptor/MUDRAPTOR_attack{i}.ogg", $"Characters/Mantis/attack{((i - 1) % 2) + 1}.ogg", alsoBindFileName: true);
            AddPathMapping($"Characters/Mantis/MANTIS_attack{i}.ogg", $"Characters/Mantis/attack{((i - 1) % 2) + 1}.ogg", alsoBindFileName: true);
        }
        for (int i = 1; i <= 4; i++) { AddPathMapping($"Characters/Mudraptor/MUDRAPTOR_idle{i}.ogg", $"Characters/Mantis/idle{((i - 1) % 3) + 1}.ogg", alsoBindFileName: true); }
        AddPathMapping("Characters/Legacymantis/attack1.ogg", "Characters/Mantis/attack1.ogg");
        AddPathMapping("Characters/Legacymantis/attack2.ogg", "Characters/Mantis/attack2.ogg");
        AddPathMapping("Characters/Legacymantis/idle1.ogg", "Characters/Mantis/idle1.ogg");
        AddPathMapping("Characters/Legacymantis/idle2.ogg", "Characters/Mantis/idle2.ogg");
        AddPathMapping("Characters/Legacymantis/idle3.ogg", "Characters/Mantis/idle3.ogg");

        // Moloch + Legacymoloch
        for (int i = 1; i <= 6; i++) { AddPathMapping($"Characters/Moloch/MOLOCH_attack{i}.ogg", $"Characters/Moloch/attack{((i - 1) % 2) + 1}.ogg", alsoBindFileName: true); }
        for (int i = 1; i <= 5; i++) { AddPathMapping($"Characters/Moloch/MOLOCH_idle{i}.ogg", $"Characters/Moloch/idle{((i - 1) % 2) + 1}.ogg", alsoBindFileName: true); }
        AddPathMapping("Characters/Legacymoloch/attack1.ogg", "Characters/Moloch/attack1.ogg");
        AddPathMapping("Characters/Legacymoloch/attack2.ogg", "Characters/Moloch/attack2.ogg");
        AddPathMapping("Characters/Legacymoloch/idle1.ogg", "Characters/Moloch/idle1.ogg");
        AddPathMapping("Characters/Legacymoloch/idle2.ogg", "Characters/Moloch/idle2.ogg");

        // Husk + Legacyhusk
        for (int i = 1; i <= 4; i++)
        {
            AddPathMapping($"Characters/Husk/HUSK_attack{i}.ogg", $"Characters/Husk/Husk{((i - 1) % 3) + 1}.ogg", alsoBindFileName: true);
            AddPathMapping($"Characters/Husk/HUSK_idle{i}.ogg", $"Characters/Husk/Husk{((i - 1) % 3) + 1}.ogg", alsoBindFileName: true);
        }
        AddPathMapping("Characters/Legacyhusk/Husk1.ogg", "Characters/Husk/Husk1.ogg", alsoBindFileName: true);
        AddPathMapping("Characters/Legacyhusk/Husk2.ogg", "Characters/Husk/Husk2.ogg", alsoBindFileName: true);
        AddPathMapping("Characters/Legacyhusk/Husk3.ogg", "Characters/Husk/Husk3.ogg", alsoBindFileName: true);

        // Tigerthresher & Bonethresher + Legacytigerthresher
        AddPathMapping("Characters/Tigerthresher/TIGERTRESHER_attack1.ogg", "Characters/Tigerthresher/thresherattack1.ogg", alsoBindFileName: true);
        AddPathMapping("Characters/Tigerthresher/TIGERTRESHER_attack2.ogg", "Characters/Tigerthresher/thresherattack1.ogg", alsoBindFileName: true);
        AddPathMapping("Characters/Tigerthresher/TIGERTRESHER_idle1.ogg", "Characters/Tigerthresher/thresheridle1.ogg", alsoBindFileName: true);
        AddPathMapping("Characters/Tigerthresher/TIGERTRESHER_idle2.ogg", "Characters/Tigerthresher/thresheridle2.ogg", alsoBindFileName: true);
        AddPathMapping("Characters/Bonethresher/TIGERTRESHERb_attack1.ogg", "Characters/Tigerthresher/thresherattack1.ogg", alsoBindFileName: true);
        AddPathMapping("Characters/Bonethresher/TIGERTRESHERb_attack2.ogg", "Characters/Tigerthresher/thresherattack1.ogg", alsoBindFileName: true);
        AddPathMapping("Characters/Bonethresher/TIGERTRESHERb_idle1.ogg", "Characters/Tigerthresher/thresheridle1.ogg", alsoBindFileName: true);
        AddPathMapping("Characters/Bonethresher/TIGERTRESHERb_idle2.ogg", "Characters/Tigerthresher/thresheridle2.ogg", alsoBindFileName: true);
        AddPathMapping("Characters/Legacytigerthresher/thresherattack1.ogg", "Characters/Tigerthresher/thresherattack1.ogg", alsoBindFileName: true);
        AddPathMapping("Characters/Legacytigerthresher/thresheridle1.ogg", "Characters/Tigerthresher/thresheridle1.ogg", alsoBindFileName: true);
        AddPathMapping("Characters/Legacytigerthresher/thresheridle2.ogg", "Characters/Tigerthresher/thresheridle2.ogg", alsoBindFileName: true);

        // Watcher + Legacywatcher
        for (int i = 1; i <= 8; i++) { AddPathMapping($"Characters/Watcher/WATCHER_burst{i}.ogg", $"Characters/Watcher/attack{((i - 1) % 3) + 1}.ogg", alsoBindFileName: true); }
        for (int i = 1; i <= 4; i++) { AddPathMapping($"Characters/Watcher/WATCHER_takeDamage{i}.ogg", $"Characters/Watcher/watch{((i - 1) % 6) + 1}.ogg", alsoBindFileName: true); }
        AddPathMapping("Characters/Watcher/WATCHER_idleLoop.ogg", "Characters/Watcher/watch1.ogg", alsoBindFileName: true);
        for (int i = 1; i <= 3; i++) { AddPathMapping($"Characters/Legacywatcher/attack{i}.ogg", $"Characters/Watcher/attack{i}.ogg"); }
        for (int i = 1; i <= 6; i++) { AddPathMapping($"Characters/Legacywatcher/watch{i}.ogg", $"Characters/Watcher/watch{i}.ogg", alsoBindFileName: true); }

        // Charybdis + Legacycharybdis
        for (int i = 1; i <= 3; i++)
        {
            AddPathMapping($"Characters/Charybdis/CHARYBDIS_attack{i}.ogg", "Characters/Charybdis/charybdisattack.ogg", alsoBindFileName: true);
            AddPathMapping($"Characters/Charybdisold/CHARYBDIS_attack{i}.ogg", "Characters/Charybdis/charybdisattack.ogg");
        }
        AddPathMapping("Characters/Legacycharybdis/charybdisattack.ogg", "Characters/Charybdis/charybdisattack.ogg", alsoBindFileName: true);

        // Endworm + Legacyendworm
        for (int i = 1; i <= 3; i++)
        {
            AddPathMapping($"Characters/Endworm/ENDWORM_attack{i}.ogg", $"Characters/Endworm/endwormattack{((i - 1) % 2) + 1}.ogg", alsoBindFileName: true);
            AddPathMapping($"Characters/Endworm/ENDWORM_idle{i}.ogg", "Characters/Endworm/endwormidle.ogg", alsoBindFileName: true);
            AddPathMapping($"Characters/Legacyendworm/ENDWORM_attack{i}.ogg", $"Characters/Endworm/endwormattack{((i - 1) % 2) + 1}.ogg");
            AddPathMapping($"Characters/Legacyendworm/ENDWORM_idle{i}.ogg", "Characters/Endworm/endwormidle.ogg");
        }

        // Fractal Guardian + Legacyfractalguardian
        for (int i = 1; i <= 5; i++)
        {
            AddPathMapping($"Characters/Fractalguardian/FRACTALGUARDIAN1_attack{i}.ogg", $"Characters/Fractalguardian/guardian{((i - 1) % 2) + 1}.ogg", alsoBindFileName: true);
            AddPathMapping($"Characters/Legacyfractalguardian/FRACTALGUARDIAN1_attack{i}.ogg", $"Characters/Fractalguardian/guardian{((i - 1) % 2) + 1}.ogg");
            AddPathMapping($"Characters/Legacyfractalguardian2/FRACTALGUARDIAN2_attack{i}.ogg", $"Characters/Fractalguardian/guardian{((i - 1) % 2) + 1}.ogg");
        }
        for (int i = 1; i <= 4; i++)
        {
            AddPathMapping($"Characters/Fractalguardian/FRACTALGUARDIAN1_death{i}.ogg", $"Characters/Fractalguardian/Die{((i - 1) % 2) + 1}.ogg", alsoBindFileName: true);
            AddPathMapping($"Characters/Fractalguardian/FRACTALGUARDIAN2_idle{i}.ogg", $"Characters/Fractalguardian/guardian{((i - 1) % 2) + 1}.ogg", alsoBindFileName: true);
        }
        AddPathMapping("Characters/Fractalguardian/FRACTALGUARDIAN1_idle1.ogg", "Characters/Fractalguardian/guardian1.ogg", alsoBindFileName: true);
        AddPathMapping("Characters/Fractalguardian/FRACTALGUARDIAN1_idle2.ogg", "Characters/Fractalguardian/guardian2.ogg", alsoBindFileName: true);
        AddPathMapping("Characters/Fractalguardian/FRACTALGUARDIAN2_attack1.ogg", "Characters/Fractalguardian/guardian1.ogg", alsoBindFileName: true);
        for (int i = 1; i <= 3; i++)
        {
            AddPathMapping($"Characters/Fractalguardian/FRACTALGUARDIAN2_death{i}.ogg", $"Characters/Fractalguardian/Die{((i - 1) % 2) + 1}.ogg", alsoBindFileName: true);
        }

        // Carrier / Thalamus
        AddPathMapping("Characters/Carrier/CARRIER_alarmLoop.ogg", "Characters/Carrier/alarm1.ogg", alsoBindFileName: true);
        AddPathMapping("Map/Thalamus/Sounds/CARRIER_alarmLoop.ogg", "Characters/Carrier/alarm1.ogg");
        for (int i = 1; i <= 3; i++) { AddPathMapping($"Characters/Carrier/CARRIER_attack{i}.ogg", $"Characters/Carrier/carrier{i}.ogg", alsoBindFileName: true); }
        for (int i = 1; i <= 2; i++) { AddPathMapping($"Characters/Carrier/CARRIER_idle{i}.ogg", $"Characters/Carrier/carrier{i}.ogg", alsoBindFileName: true); }
        for (int i = 1; i <= 4; i++) { AddPathMapping($"Map/Thalamus/Sounds/CARRIER_idle{i}.ogg", $"Characters/Carrier/carrier{((i - 1) % 3) + 1}.ogg"); }

        // Coelanth (exact path-scoped — never collides with Crawler/Mantis/Moloch!)
        AddPathMapping("Characters/Coelanth/attack1.ogg", "Characters/Coelanth/attack1.ogg");
        AddPathMapping("Characters/Coelanth/idle1.ogg", "Characters/Coelanth/idle1.ogg");
        AddPathMapping("Characters/Coelanth/idle2.ogg", "Characters/Coelanth/idle2.ogg");

        // Exact path fallback for any remaining non-music Legacy OGGs (excluding generic attack/idle names)
        foreach (string ogg in Directory.EnumerateFiles(legacyOutDir, "*.ogg", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(legacyOutDir, ogg).Replace('\\', '/');
            if (rel.StartsWith("Sounds/Music/", StringComparison.OrdinalIgnoreCase)) { continue; }
            string fileName = Path.GetFileName(ogg);
            bool isGenericCreatureName =
                fileName.StartsWith("attack", StringComparison.OrdinalIgnoreCase) ||
                fileName.StartsWith("idle", StringComparison.OrdinalIgnoreCase);
            AddPathMapping(rel, rel, alsoBindFileName: !isGenericCreatureName);
        }

        root.Add(soundsEl);
        new XDocument(new XDeclaration("1.0", "utf-8", "yes"), root).Save(outPath);
    }

    private static void WriteCorrespondenceReport(
        string outPath,
        List<LegacyItemEntry> legacyItems,
        HashSet<string> modernItemIds,
        Dictionary<string, LegacyItemEntry> matchedItems,
        List<LegacyStructureEntry> legacyStructures,
        HashSet<string> modernStructureIds,
        Dictionary<string, LegacyStructureEntry> matchedStructures,
        List<TextureRedirectEntry> textureRedirects,
        string soundManifestPath,
        string legacyContentDir,
        string modernContentDir,
        string legacyOutDir)
    {
        // Build exact runtime status maps for ALL modern PNGs, original Legacy PNGs, modern OGGs, and Legacy OGGs
        var redirectByModern = new Dictionary<string, TextureRedirectEntry>(StringComparer.OrdinalIgnoreCase);
        var redirectByFileName = new Dictionary<string, TextureRedirectEntry>(StringComparer.OrdinalIgnoreCase);
        var activeLegacyPngs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in textureRedirects)
        {
            redirectByModern[r.ModernPath] = r;
            if (r.MatchByFileName)
            {
                redirectByFileName[Path.GetFileName(r.ModernPath)] = r;
            }
            activeLegacyPngs.Add(r.LegacyPath);
        }
        foreach (var kvp in matchedItems)
        {
            if (kvp.Value.MainSprite != null) { activeLegacyPngs.Add(kvp.Value.MainSprite.TexturePath); }
            if (kvp.Value.InventoryIcon != null) { activeLegacyPngs.Add(kvp.Value.InventoryIcon.TexturePath); }
            if (kvp.Value.BarrelSprite != null) { activeLegacyPngs.Add(kvp.Value.BarrelSprite.TexturePath); }
            if (kvp.Value.CrosshairSprite != null) { activeLegacyPngs.Add(kvp.Value.CrosshairSprite.TexturePath); }
            if (kvp.Value.DisabledCrosshairSprite != null) { activeLegacyPngs.Add(kvp.Value.DisabledCrosshairSprite.TexturePath); }
        }
        foreach (var kvp in matchedStructures)
        {
            activeLegacyPngs.Add(kvp.Value.TexturePath);
        }

        // Also mark original Legacy PNGs directly consumed by C# UI/Menu/Map/HUD/LoadingScreen & UniqueLegacy Creature XMLs
        string[] codeUsedLegacyPngs =
        {
            "UI/UI_Atlas.png", "UI/barotraumaLogo.png", "UI/titleBackground.png", "UI/titleText.png", "UI/titleMonster.png",
            "UI/cursor.png", "UI/inventoryIcons.png", "UI/statusIcons.png", "UI/mainMenuVignette.png", "UI/damageOverlay.png",
            "UI/waterbump.png", "waterbump.png", "UI/noise.png", "UI/caret.png", "UI/mapBackground.png", "UI/locationIcons.png",
            "Map/walldamage.png", "Map/dustparticles.png", "Map/iceWall.png", "Map/iceCrack.png", "Map/iceSurface.png",
            "Map/beaconSymbol.png", "Map/citySymbol.png", "Map/militarySymbol.png", "Map/researchSymbol.png",
            "Map/background.png", "Map/background2.png",
            "Map/structures.png", "Map/structures2.png", "Map/ruins.png", "Map/ruins2.png",
            "Lights/light.png", "Lights/lightcone.png", "Lights/alphaOne.png", "Lights/penumbra.png", "Lights/visioncircle.png",
            "Items/connectionpanel.png", "Items/Diving/DivingSuitLight.png", "Items/Diving/DivingSuit.png",
            "Items/Door/door.png", "Items/Door/hatch.png", "Items/Button/button.png", "Items/Ladder/ladder.png",
            "Items/Medical/med.png",
            "Characters/Carrier/carrier.png", "Characters/Coelanth/coelanth.png", "Characters/Mantis/mantis.png"
        };
        foreach (string p in codeUsedLegacyPngs) { activeLegacyPngs.Add(p); }

        // Original Legacy source PNGs baked/inlaid 1:1 into composed ModernAtlases & WorldAdapted atlases
        string[] inlaidSourceLegacyPngs =
        {
            "Items/machines.png", "Items/Reactor/reactor.png", "Items/Reactor/fuelrod.png",
            "Items/OxygenGenerator/oxygengenerator.png", "Items/OxygenGenerator/vent.png",
            "Items/Engine/engine.png", "Items/Pump/pump.png", "Items/Pump/smallpump.png",
            "Items/Electricity/junctionbox.png", "Items/Electricity/battery.png",
            "Items/Electricity/supercapacitor.png", "Items/Electricity/signalcomp.png",
            "Items/Containers/locker.png", "Items/Containers/cabinets.png", "Items/Containers/crates.png",
            "Items/Weapons/railgunbase.png", "Items/Weapons/railgunbarrel.png",
            "Items/Weapons/railgunetc.png", "Items/Weapons/weapons.png",
            "Items/Tools/tools.png", "Items/Tools/extinguisher.png",
            "Items/Diving/DivingSuit.png", "Items/Diving/DivingMask.png", "Items/Diving/DivingSuitLight.png",
            "Items/Jobgear/headset.png", "Items/Jobgear/securitygear.png", "Items/Jobgear/clownshirt.png",
            "Items/idcard.png", "Items/Button/button.png", "Items/Door/door.png", "Items/Door/hatch.png", "Items/Ladder/ladder.png",
            "Lights/light.png", "Lights/lightcone.png", "Lights/penumbra.png",
            "BackgroundSprites/bgFish1.png", "Map/background.png", "Map/background2.png",
            "Particles/bubbles.png", "Particles/explosion.png", "Particles/shrapnel.png", "Particles/spatter.png",
            "BackgroundSprites/ice.png", "BackgroundSprites/seafloor.png",
            "BackgroundSprites/vegetation.png", "BackgroundSprites/vegetation2.png", "BackgroundSprites/vegetation3.png",
            "BackgroundSprites/vegetation4.png", "BackgroundSprites/vegetation5.png"
        };
        var bakedSourceLegacyPngs = new HashSet<string>(inlaidSourceLegacyPngs, StringComparer.OrdinalIgnoreCase);
        foreach (string f in Directory.EnumerateFiles(legacyContentDir, "*.png", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(legacyContentDir, f).Replace('\\', '/');
            if (rel.StartsWith("Characters/Human/", StringComparison.OrdinalIgnoreCase) ||
                rel.StartsWith("Items/Jobgear/", StringComparison.OrdinalIgnoreCase) ||
                rel.StartsWith("Characters/Crawler/", StringComparison.OrdinalIgnoreCase) ||
                rel.StartsWith("Characters/Charybdis/", StringComparison.OrdinalIgnoreCase) ||
                rel.StartsWith("Characters/Endworm/", StringComparison.OrdinalIgnoreCase) ||
                rel.StartsWith("Characters/Fractalguardian/", StringComparison.OrdinalIgnoreCase) ||
                rel.StartsWith("Characters/Husk/", StringComparison.OrdinalIgnoreCase) ||
                rel.StartsWith("Characters/Moloch/", StringComparison.OrdinalIgnoreCase) ||
                rel.StartsWith("Characters/Tigerthresher/", StringComparison.OrdinalIgnoreCase) ||
                rel.StartsWith("Characters/Watcher/", StringComparison.OrdinalIgnoreCase))
            {
                bakedSourceLegacyPngs.Add(rel);
            }
        }

        // Audit ALL Modern PNGs
        var modernPngs = Directory.EnumerateFiles(modernContentDir, "*.png", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(modernContentDir, p).Replace('\\', '/'))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();

        int mOrigLegacy = 0, mAdaptedLegacy = 0, mProcAdapted = 0, mUnchangedActive = 0, mDeprecatedOld = 0;
        var unchangedModernByFolder = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (string mp in modernPngs)
        {
            string fn = Path.GetFileName(mp);
            TextureRedirectEntry? hit = null;
            if (!redirectByModern.TryGetValue(mp, out hit))
            {
                redirectByFileName.TryGetValue(fn, out hit);
            }

            if (hit != null)
            {
                if (hit.SourceType == "OriginalLegacy") { mOrigLegacy++; }
                else if (hit.SourceType == "AdaptedLegacy") { mAdaptedLegacy++; }
                else { mProcAdapted++; }
            }
            else if (mp.Contains("/Old/", StringComparison.OrdinalIgnoreCase) ||
                     mp.Contains("/Legacy/", StringComparison.OrdinalIgnoreCase) ||
                     mp.StartsWith("Characters/Legacy", StringComparison.OrdinalIgnoreCase))
            {
                mDeprecatedOld++;
            }
            else
            {
                mUnchangedActive++;
                string[] parts = mp.Split('/');
                string group = parts.Length >= 2 ? $"{parts[0]}/{parts[1]}" : parts[0];
                unchangedModernByFolder[group] = unchangedModernByFolder.GetValueOrDefault(group) + 1;
            }
        }

        // Audit ALL Original Legacy PNGs
        var origLegacyPngs = Directory.EnumerateFiles(legacyContentDir, "*.png", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(legacyContentDir, p).Replace('\\', '/'))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var legDirectUsed = new List<string>();
        var legBakedUsed = new List<string>();
        var legUnused = new List<string>();
        foreach (string lp in origLegacyPngs)
        {
            if (activeLegacyPngs.Contains(lp)) { legDirectUsed.Add(lp); }
            else if (bakedSourceLegacyPngs.Contains(lp)) { legBakedUsed.Add(lp); }
            else { legUnused.Add(lp); }
        }

        // Audit ALL Sounds (Legacy & Modern OGGs against sound_manifest.xml + LegacyAudioManager)
        var soundModernPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var soundFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var soundUsedLegacy = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (File.Exists(soundManifestPath))
        {
            XDocument sdoc = XDocument.Load(soundManifestPath);
            foreach (XElement el in sdoc.Descendants("Sound"))
            {
                string? mp = el.Attribute("modernPath")?.Value;
                string? fn = el.Attribute("fileName")?.Value;
                string? lp = el.Attribute("legacyPath")?.Value;
                if (!string.IsNullOrWhiteSpace(mp)) { soundModernPaths.Add(mp); }
                if (!string.IsNullOrWhiteSpace(fn)) { soundFileNames.Add(fn); }
                if (!string.IsNullOrWhiteSpace(lp)) { soundUsedLegacy.Add(lp); }
            }
        }
        // Music tracks + startup drone are loaded directly by LegacyAudioManager
        foreach (string m in Directory.EnumerateFiles(Path.Combine(legacyContentDir, "Sounds", "Music"), "*.ogg"))
        {
            soundUsedLegacy.Add("Sounds/Music/" + Path.GetFileName(m));
        }

        var modernOggs = Directory.EnumerateFiles(modernContentDir, "*.ogg", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(modernContentDir, p).Replace('\\', '/'))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var legacyOggs = Directory.EnumerateFiles(legacyContentDir, "*.ogg", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(legacyContentDir, p).Replace('\\', '/'))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();

        int sReplaced = 0, sMusicReplacedByEngine = 0, sNoLegacyAnalog = 0;
        var sReplacedByCategory = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var sUnreplacedByCategory = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (string mo in modernOggs)
        {
            if (mo.StartsWith("Sounds/Music/", StringComparison.OrdinalIgnoreCase))
            {
                sMusicReplacedByEngine++;
                continue;
            }
            string[] parts = mo.Split('/');
            string cat = parts.Length >= 2 ? $"{parts[0]}/{parts[1]}" : parts[0];
            if (soundModernPaths.Contains(mo) || soundFileNames.Contains(Path.GetFileName(mo)))
            {
                sReplaced++;
                sReplacedByCategory[cat] = sReplacedByCategory.GetValueOrDefault(cat) + 1;
            }
            else
            {
                sNoLegacyAnalog++;
                sUnreplacedByCategory[cat] = sUnreplacedByCategory.GetValueOrDefault(cat) + 1;
            }
        }
        int legOggUsed = legacyOggs.Count(lo => soundUsedLegacy.Contains(lo));
        var legOggUnused = legacyOggs.Where(lo => !soundUsedLegacy.Contains(lo)).ToList();

        var sb = new StringBuilder();
        sb.AppendLine("# Barotrauma Classic (v0.9.12) — Аудит соответствия и фактического использования ресурсов");
        sb.AppendLine();
        sb.AppendLine("Сформировано автоматически `LegacyAssetPipeline` по факту установленной Barotrauma `v1.15.40.0` и эталона `BarotraumaLegacy` (`v0.8.2.3+`, коммит `38f1ddb6`).");
        sb.AppendLine();
        sb.AppendLine("## 1. Сводная классификация визуальных ресурсов (7 статусов аудита)");
        sb.AppendLine();
        sb.AppendLine("| Статус ресурса | Количество | Фактическое применение и примечания |");
        sb.AppendLine("|---|---:|---|");
        sb.AppendLine($"| **1. Оригинальный ресурс Legacy используется корректно** | **{legDirectUsed.Count}** / {origLegacyPngs.Count} Legacy PNG ({mOrigLegacy} прямых редиректов + {matchedItems.Count} предметов + {matchedStructures.Count} структур + UniqueLegacy существа/HUD) | Неизменённые оригинальные PNG 2017–2018 гг. (UI, HUD, `damageOverlay.png`, `Carrier/carrier.png`, `Coelanth/coelanth.png`, `Mantis/mantis.png`, логотип, меню, раптор, курсор, частицы дыма/огня/крови, проводка, сонарные блипы, карты, стены/руины) с 0 несовпадений размеров и 0 OOB |");
        sb.AppendLine($"| **2. Оригинальный ресурс используется с визуальными дефектами** | **0** известных критических (14 нечитаемых/дублирующих сняты с `SpriteOverrides` осознанно) | Устранены размытие `revolverround` (`8×3`), одинаковые серые колбы `med.png`, 1 px выход за границы `railgunetc.png`, перепутанный `toxcabinet`, 7 несовпадений размеров и вертикальный срез `divingsuit` |");
        sb.AppendLine($"| **3. Оригинальный ресурс импортирован, но не используется** | **{legUnused.Count}** Legacy PNG | Поименно разобраны в разделе 3 ниже с указанием роли в Legacy и причины исключения (большинство — неиспользуемые рудименты внутри самого репозитория Legacy) |");
        sb.AppendLine($"| **4. Используется адаптированный ресурс Legacy** | **{legBakedUsed.Count}** исходных Legacy PNG -> **{mAdaptedLegacy}** современных атласов | 1:1 инкрустация оригинальной графики Legacy в точные слоты современных атласов: `InventoryIconAtlas` (48 иконок), `InventoryIconAtlas2`, `CommandDevices`, `navigatorLights`, `reactor`, `oxygengenerator`, `Engines`, `Pumps`, `FabricatorsAndDeconstructors`, `signalcomp`, `containers`, `Turrets`, `TurretsAndDepthCharges`, `tools`, `weapons_new`, `door`, `hatch`, `button`, `ladder`, **`ParticleAtlas` + `RisingBubbleSheet`** (`bubbles`/`shrapnel`/`explosion`/`spatter`), **`ColdCaverns/Background*` + `AphoticPlateau/LevelObjects`** (`ice`/`seafloor`/`vegetation1..5`), 7 exact-size Legacy светов/фонов, 13 атласов людей, 52 атласа униформ/скафандров/головных уборов, `Legacy*` существа |");
        sb.AppendLine($"| **5. Используется процедурно изменённый современный ресурс** | **{mProcAdapted}** современных атласов | Современный контент без прямого аналога Legacy (35 аванпостов, 9 обломков, современные биомы, современная мебель/декорации, современные UI-элементы), стилизованные с зерном `structures2.png` и палитрой Legacy |");
        sb.AppendLine($"| **6. Используется неизменённый современный ресурс** | **{mUnchangedActive}** современных PNG | Современные портреты локаций, иконки талантов, медицинских состояний, скины питомцев/новых существ, экраны обучения (осознанно не искажаются; тонируются при `LegacyStyledModernContent`) |");
        sb.AppendLine($"| **7. Оригинальный аналог отсутствует** | **{mDeprecatedOld}** устаревших ванильных PNG + **{modernItemIds.Count - matchedItems.Count}** современных ID предметов + **{sNoLegacyAnalog}** современных SFX | Контент, добавленный после 2018 г., либо устаревшие ванильные файлы `*/Old/*`, `Items/Legacy/*`, `Characters/Legacy*` |");
        sb.AppendLine();
        sb.AppendLine("### Осознанно сохранённые рабочие/стилизованные иконки вместо дефектных Legacy-спрайтов (v0.9.11.2+)");
        sb.AppendLine();
        sb.AppendLine("- `revolverround`: оригинальный Legacy-спрайт (`weapons.png`, `8×3 px`) растягивался в нечитаемое пятно в 6 каморах револьвера -> сохранена чёткая 64×64 иконка патрона в `WorldAdapted/Items/InventoryIconAtlas.png` и мировой спрайт в `WorldAdapted/Items/Weapons/weapons_new.png`.");
        sb.AppendLine("- `aluminium` и 12 химических реагентов (`calyxanide`, `chloralhydrate`, `chlorine`, `ethanol`, `flashpowder`, `liquidoxygenite`, `morbusine`, `nitroglycerin`, `phosphorus`, `potassium`, `stabilozine`, `sulphuricacid`): в Legacy все 13 делили идентичную серую колбу `med.png (8×16 px)` -> сохранены различимые Legacy-стилизованные иконки `InventoryIconAtlas.png`.");
        sb.AppendLine();
        sb.AppendLine("### Выявленные и устранённые обходы системы replacement (v0.9.11.2–v0.9.12)");
        sb.AppendLine();
        sb.AppendLine("1. **`GUIImage.Draw` не вызывает `Sprite.Draw`**: 48 иконок Legacy инкрустированы напрямую в `WorldAdapted/Items/InventoryIconAtlas.png` & `InventoryIconAtlas2.png` + добавлен `LegacyGuiImageSpriteOverridePatch` на `GUIImage.Draw`.");
        sb.AppendLine("2. **Перезапись `ItemPrefab.InventoryIcon` сырым мировым спрайтом**: `InventoryIcon` больше не заменяется `entry.MainTexture`, если уже находится в адаптированном атласе иконок.");
        sb.AppendLine("3. **Несовпадение алиасов ключевого оборудования**: `nuclearreactor -> reactor1`, `oxygengenerator -> oxygenerator`, `navigationterminal -> navterminal/shuttlenavterminal`, `toxcabinet` отвязан от зелёного креста `medcabinet` и получил жёлтый череп `cabinets.png (0,64,48,64)`.");
        sb.AppendLine("4. **Обход `BrokenSprites` и `ContainedSprites`**: все 3 состояния (целое / `<80%` / `0%`) инкрустированы 1:1 в атласы + убрана ошибочная проверка для остальных `SpriteOverrides`.");
        sb.AppendLine("5. **Наложение современных `LightSprite` и `DecorativeSprite`**: переработаны светящиеся слои в `navigatorLights.png`, `reactor.png`, `Engines.png`, `signalcomp.png` + `LegacyItemDecorativeSpritePatch` подавляет смещённые подвижные детали на 6 инкрустированных машинах.");
        sb.AppendLine("6. **7 редиректов `OriginalLegacy` с несовпадением размеров**: приведены к точным размерам ванильных текстур в `WorldAdapted/` (`0` несовпадений размеров во всём манифесте).");
        sb.AppendLine("7. **Ошибочный учёт `Carrier`, `Coelanth`, `damageOverlay` и восстановление Legacy-частиц/биомов (`v0.9.12`)**: исправлена классификация реально используемых `carrier.png`, `coelanth.png`, `damageOverlay.png`, а 11 оригинальных Legacy-листов (`bubbles`, `explosion`, `shrapnel`, `spatter`, `ice`, `seafloor`, `vegetation1..5`) инкрустированы в `ParticleAtlas.png`, `RisingBubbleSheet.png`, `ColdCaverns/Background*` и `AphoticPlateau/LevelObjects.png`.");
        sb.AppendLine();
        sb.AppendLine("### Аудит сопутствующих подсистем (XML, Анимации, Частицы, Шейдеры, UI)");
        sb.AppendLine();
        sb.AppendLine($"- **XML-привязки**: {matchedItems.Count} предметов + {matchedStructures.Count} структур в `sprite_manifest.xml`, {textureRedirects.Count} редиректов текстур (`OriginalLegacy`: {textureRedirects.Count(r => r.SourceType == "OriginalLegacy")}, `AdaptedLegacy`: {textureRedirects.Count(r => r.SourceType == "AdaptedLegacy")}, `ProcedurallyAdaptedModern`: {textureRedirects.Count(r => r.SourceType == "ProcedurallyAdaptedModern")}), XML-модули уникального контента (`LegacyCoelanth`, `LegacyCarrier`, `LegacyMantisClassic`, 9 SP-подмен рэгдоллов `Legacy*`, 5 ремастированных подлодок Legacy, артефакты/медикаменты/миссии/события, 6-каморный револьвер `revolver`).");
        sb.AppendLine("- **Анимационные текстуры и контроллер**: портированный `LegacyHumanoidAnimEngine` (заморожен в `v0.9.11`), калиброванные атласы тела и 52 формы, оригинальные фотореалистичные головы с деконтаминированным контуром и сплошными чёрными масками (`v0.9.11.1`), оригинальные рэгдоллы Legacy-существ.");
        sb.AppendLine("- **Частицы и декали**: оригинальные Legacy `Smoke.png`, `SmokeParticleSheet.png`, `FlameRoundParticleSheet.png`, `burnt.png`, `explosiondecal.png`, `Spatter1..3.png`, `dustparticles.png`, `walldamage.png` используются напрямую.");
        sb.AppendLine("- **Шейдеры и освещение**: постобработка `LegacyPostProcess`, `waterbump.png` + 4 exact-size текстуры света (`light`, `lightcone`, `penumbra`, `divinghelmetlight`) + `alphaOne`, `visioncircle`.");
        sb.AppendLine("- **Интерфейсы и состояния оборудования**: оригинальный `UI_Atlas.png`, 7-состояний `LegacyCursors.png`, меню/загрузка/пауза/HUD/инвентарь/экипаж/навигация/разделённый монитор состояния/реактор/аванпосты/карта кампании.");
        sb.AppendLine();
        sb.AppendLine("## 2. Аудит звуковых ресурсов (`sound_manifest.xml` и `LegacyAudioManager`)");
        sb.AppendLine();
        sb.AppendLine("| Статус аудиоресурса | Количество | Подробности |");
        sb.AppendLine("|---|---:|---|");
        sb.AppendLine($"| **Оригинальный OGG Legacy используется корректно** | **{legOggUsed}** / {legacyOggs.Count} Legacy OGG | Привязано через `RoundSound` (предметы/существа/циклы), `SoundPrefab` (`GUISound`, `DamageSound`, `FlowSounds`, `Footsteps`, `Fire`, `Zap`, `Impacts`, `Hull`), `SoundPlayer.GetSound`, `TryUpdateLegacyWaterAmbience` и `UpdateLegacyMusic` |");
        sb.AppendLine($"| **Оригинальный OGG Legacy импортирован, но не используется** | **{legOggUnused.Count}** | {(legOggUnused.Count == 0 ? "Нет (100% задействованы)" : string.Join(", ", legOggUnused.Select(x => $"`{x}`")))} |");
        sb.AppendLine($"| **Современные SFX, заменённые оригинальными OGG Legacy** | **{sReplaced}** / {modernOggs.Count - sMusicReplacedByEngine} современных SFX | Привязка по полному `modernPath` + безопасный fallback по имени файла по 15 категориям (без коллизий между существами) |");
        sb.AppendLine($"| **Современная музыка, заменённая движком музыки Legacy** | **{sMusicReplacedByEngine}** современных треков -> **11** треков Legacy | Переключается напрямую в `SoundPlayer.UpdateMusic` Prefix с логикой Legacy |");
        sb.AppendLine($"| **Оригинальный аналог отсутствует (неизменённые современные SFX)** | **{sNoLegacyAnalog}** современных SFX | Современное оружие (койлган, чайлган, флак, винтовки), новые существа (Latcher, Spineling, Hammerhead, Jove, питомцы), музыкальные инструменты, реплики боли |");
        sb.AppendLine();
        sb.AppendLine("### Распределение замены звуков по папкам");
        sb.AppendLine();
        sb.AppendLine("| Папка аудио | Заменено Legacy OGG | Без аналога Legacy (современные) |");
        sb.AppendLine("|---|---:|---:|");
        foreach (string cat in sReplacedByCategory.Keys.Union(sUnreplacedByCategory.Keys).OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
        {
            sb.AppendLine($"| `{cat}` | {sReplacedByCategory.GetValueOrDefault(cat)} | {sUnreplacedByCategory.GetValueOrDefault(cat)} |");
        }
        sb.AppendLine();

        sb.AppendLine("## 3. Оригинальные PNG Legacy, импортированные но не используемые (обоснование)");
        sb.AppendLine();
        if (legUnused.Count == 0)
        {
            sb.AppendLine("Все оригинальные PNG Legacy используются напрямую либо инкрустированы в адаптированные атласы.");
        }
        else
        {
            var unusedReasons = new Dictionary<string, (string LegacyRole, string Reason)>(StringComparer.OrdinalIgnoreCase)
            {
                ["Items/circuitboard.png"] = ("Не использовался в XML/CS Legacy (заменён на `signalcomp.png` FPGA)", "Мёртвый рудимент репозитория Legacy; в игре используется `signalcomp.png (32,16,16,16)`."),
                ["Items/Fabricators/materials.png"] = ("Единый generic-брусок `24×12` для всех руд/порошков Legacy", "Осознанно не подменяет различимые иконки `CraftingElements1/2.png`, чтобы материалы оставались читаемыми."),
                ["Items/Weapons/rope.png"] = ("Не использовался в XML/CS Legacy (`0` ссылок)", "Мёртвый рудимент репозитория Legacy; трос гарпуна рисуется процедурно."),
                ["Items/Weapons/stungrenade.png"] = ("Не использовался в XML/CS Legacy (граната бралась из `weapons.png`)", "Мёртвый рудимент; актуальный спрайт гранаты Legacy инкрустирован из `weapons.png (98,0,11,24)`."),
                ["Map/iceCraters.png"] = ("Неотрисовываемое поле `iceCraters` в `Map.cs` Legacy", "Не выводился на карту и в оригинальной Legacy (`iceSurface.png` + `iceCrack.png` активны)."),
                ["Map/shaft.png"] = ("Не использовался в XML/CS Legacy (`0` ссылок)", "Мёртвый рудимент репозитория Legacy."),
                ["Map/waypointIcons.png"] = ("Иконки вейпоинтов редактора подлодок (`WayPoint.cs`)", "Осознанно оставлены современные иконки SubEditor для чёткости интерфейса редактора."),
                ["Particles/fire.png"] = ("Не использовался в XML/CS Legacy (`0` ссылок)", "Мёртвый рудимент; огонь использует оригинальный `FlameRoundParticleSheet.png`."),
                ["Particles/flames.png"] = ("Альтернативная полоса огня `128×128` в `ParticlePrefabs.xml`", "Перекрывается основным оригинальным атласом огня Legacy `FlameRoundParticleSheet.png` (`2048×2048`)."),
                ["UI/textboxTexture.png"] = ("Ранний пре-`UI_Atlas` файл (`0` ссылок в Legacy)", "Мёртвый рудимент до перехода Legacy на `UI_Atlas.png`."),
                ["UI/uiBackground.png"] = ("Ранний пре-`UI_Atlas` файл (`0` ссылок в Legacy)", "Мёртвый рудимент до перехода Legacy на `UI_Atlas.png`."),
                ["UI/uiButton.png"] = ("Ранний пре-`UI_Atlas` файл (`0` ссылок в Legacy)", "Мёртвый рудимент до перехода Legacy на `UI_Atlas.png`."),
                ["UI/uiIcons.png"] = ("Служебные мини-иконки `GUI.cs` (речь/стрелки/предупреждения)", "Перекрывается `UI_Atlas.png`, `statusIcons.png` и `UI/ModernAdapted/UIAtlasGeneral.png`."),
            };
            sb.AppendLine("| Файл Legacy | Назначение в Legacy | Причина сохранения неиспользуемым |");
            sb.AppendLine("|---|---|---|");
            foreach (string u in legUnused)
            {
                if (unusedReasons.TryGetValue(u, out var info))
                {
                    sb.AppendLine($"| `{u}` | {info.LegacyRole} | {info.Reason} |");
                }
                else
                {
                    sb.AppendLine($"| `{u}` | Вспомогательный/устаревший спрайт Legacy | Не требуется для активных объектов современной Barotrauma |");
                }
            }
        }
        sb.AppendLine();

        sb.AppendLine("## 4. Оставшиеся неизменённые активные современные PNG по папкам");
        sb.AppendLine();
        sb.AppendLine("| Современная папка | Неизменённых PNG | Примечание |");
        sb.AppendLine("|---|---:|---|");
        foreach (var kvp in unchangedModernByFolder.OrderByDescending(k => k.Value))
        {
            sb.AppendLine($"| `{kvp.Key}` | {kvp.Value} | Современный контент без аналога в Legacy (тонируется при активной опции `LegacyStyledModernContent`) |");
        }
        sb.AppendLine();

        sb.AppendLine("## 5. Перенаправления текстур (`sprite_manifest.xml` -> `<TextureRedirects>`)");
        sb.AppendLine();
        sb.AppendLine("| Современный путь | Путь Legacy / Adapted | Категория | Тип источника |");
        sb.AppendLine("|---|---|---|---|");
        foreach (var r in textureRedirects)
        {
            sb.AppendLine($"| `{r.ModernPath}` | `{r.LegacyPath}` | {r.Category} | {r.SourceType} |");
        }
        sb.AppendLine();

        sb.AppendLine("## 6. Привязки предметов (`sprite_manifest.xml`)");
        sb.AppendLine();
        sb.AppendLine("| Modern Item ID | Legacy Name | Legacy Texture | SourceRect | Barrel/Turret |");
        sb.AppendLine("|---|---|---|---|---|");
        foreach (var kvp in matchedItems.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            var e = kvp.Value;
            sb.AppendLine($"| `{kvp.Key}` | {e.LegacyName} | `{e.MainSprite?.TexturePath ?? "-"}` | `{e.MainSprite?.SourceRect ?? "-"}` | `{e.BarrelSprite?.TexturePath ?? "-"}` |");
        }
        sb.AppendLine();

        sb.AppendLine("## 7. Привязки структур (`sprite_manifest.xml`)");
        sb.AppendLine();
        sb.AppendLine("| Modern Structure ID | Legacy Name | Legacy Texture | SourceRect |");
        sb.AppendLine("|---|---|---|---|");
        foreach (var kvp in matchedStructures.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            var s = kvp.Value;
            if (textureRedirects.Any(r => r.ModernPath == LegacyWallMaterials.HistoricSheet) &&
                LegacyWallMaterials.UsesAtlasLayers(s.TexturePath, kvp.Key))
            {
                sb.AppendLine($"| `{kvp.Key}` | Слои префаба из адаптированного атласа | См. TextureRedirects | SourceRect каждого слоя из ванильного XML |");
            }
            else { sb.AppendLine($"| `{kvp.Key}` | {s.LegacyName} | `{s.TexturePath}` | `{s.SourceRect}` |"); }
        }

        File.WriteAllText(outPath, sb.ToString(), Encoding.UTF8);
    }

    private static string GetAttr(XElement el, string name)
    {
        var attr = el.Attributes().FirstOrDefault(a => a.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase));
        return attr?.Value ?? string.Empty;
    }

    private static string NormalizeId(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) { return string.Empty; }
        var sb = new StringBuilder(raw.Length);
        foreach (char c in raw)
        {
            if (char.IsLetterOrDigit(c)) { sb.Append(char.ToLowerInvariant(c)); }
        }
        return sb.ToString();
    }
}
