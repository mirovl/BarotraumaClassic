using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace LegacyAssetPipeline;

/// <summary>
/// Automated Barotrauma Legacy (0.8.x) -> Modern (1.15.38.1) submarine migration pipeline.
/// Converts all 5 original Barotrauma Legacy submarines (Aegir Mark III, Nehalennia, Vellamo,
/// The Blind Carp, The Nibbler) while preserving exact hull dimensions, room layouts, interiors,
/// wiring links, lighting colors, open airlock diving suit placement, waypoints, spawnpoints,
/// and docking ports.
/// </summary>
internal static class LegacySubmarineMigrator
{
    private readonly record struct SubCatalogSpec(
        string FileName,
        string DisplayName,
        string SubClass,
        int Tier,
        int Price,
        int CargoCapacity,
        int CrewMin,
        int CrewMax,
        string CrewExp,
        string Tags);

    private static readonly SubCatalogSpec[] LegacySubmarines =
    {
        new(
            "Vellamo.sub",
            "Vellamo (Legacy)",
            "Scout", Tier: 2, Price: 14500, CargoCapacity: 8, CrewMin: 3, CrewMax: 5, CrewExp: "CrewExperienceLow", Tags: "0"),
        new(
            "Aegir Mark III.sub",
            "Aegir Mark III (Legacy)",
            "Attack", Tier: 2, Price: 16500, CargoCapacity: 8, CrewMin: 4, CrewMax: 6, CrewExp: "CrewExperienceMid", Tags: "0"),
        new(
            "Nehalennia.sub",
            "Nehalennia (Legacy)",
            "Transport", Tier: 2, Price: 15000, CargoCapacity: 16, CrewMin: 3, CrewMax: 6, CrewExp: "CrewExperienceMid", Tags: "0"),
        new(
            "The Blind Carp.sub",
            "The Blind Carp (Legacy)",
            "Scout", Tier: 1, Price: 3000, CargoCapacity: 4, CrewMin: 1, CrewMax: 2, CrewExp: "CrewExperienceLow", Tags: "Shuttle"),
        new(
            "The Nibbler.sub",
            "The Nibbler (Legacy)",
            "Attack", Tier: 1, Price: 3500, CargoCapacity: 2, CrewMin: 1, CrewMax: 2, CrewExp: "CrewExperienceLow", Tags: "Shuttle"),
    };

    private readonly record struct TopDockCollarSpec(
        string FileName,
        int DockX,
        int HullTopY,
        int HullFloorY,
        int DockTopY,
        int HatchTopY,
        int GapTopY,
        int NavTerminalId,
        int JunctionBoxId,
        int ExistingLadderId,
        int CorridorWpLeftId,
        int CorridorWpRightId,
        int ExteriorWpLeftId,
        int ExteriorWpRightId,
        int[] CeilingStructureIdsToSplit);

    // Verified unobstructed upper-deck docking collar coordinates for the 3 full-sized Legacy submarines.
    // Matches official Dugong/Humpback/DockingHatchSimple geometry:
    // - DockTopY - HatchTopY == 30 px exactly
    // - Gap.rect == Hatch.rect (height 49 px, straddling HullTopY by 9-17 px)
    // - Platform 128x27 at (DockX, HatchTopY - 1) and collar backing at (DockX, HatchTopY - 11)
    // - Ladder extends to DockTopY + 4 px, overlapping Outpost descending ladder by +30 px!
    // - Outpost shaft bottom (DockCenterY + 64) clears all roof walls/windows by 46-70 px;
    //   Outpost main hull bottom (DockCenterY + 432) clears top railguns by 182-230 px!
    private static readonly Dictionary<string, TopDockCollarSpec> FullSubTopDockSpecs = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Vellamo.sub"] = new(
            FileName: "Vellamo.sub",
            DockX: 480,
            HullTopY: 480,
            HullFloorY: 240,
            DockTopY: 542,
            HatchTopY: 512,
            GapTopY: 512,
            NavTerminalId: 78,
            JunctionBoxId: 240,
            ExistingLadderId: 0,
            CorridorWpLeftId: 571,
            CorridorWpRightId: 572,
            ExteriorWpLeftId: 633,
            ExteriorWpRightId: 634,
            CeilingStructureIdsToSplit: new[] { 276, 421 }),
        ["Aegir Mark III.sub"] = new(
            FileName: "Aegir Mark III.sub",
            DockX: 624,
            HullTopY: 736,
            HullFloorY: 496,
            DockTopY: 798,
            HatchTopY: 768,
            GapTopY: 768,
            NavTerminalId: 979,
            JunctionBoxId: 378,
            ExistingLadderId: 0,
            CorridorWpLeftId: 623,
            CorridorWpRightId: 624,
            ExteriorWpLeftId: 639,
            ExteriorWpRightId: 640,
            CeilingStructureIdsToSplit: new[] { 435, 1043 }),
        ["Nehalennia.sub"] = new(
            FileName: "Nehalennia.sub",
            DockX: -496,
            HullTopY: 688,
            HullFloorY: 304,
            DockTopY: 758,
            HatchTopY: 728,
            GapTopY: 728,
            NavTerminalId: 59,
            JunctionBoxId: 711,
            ExistingLadderId: 69,
            CorridorWpLeftId: 840,
            CorridorWpRightId: 188,
            ExteriorWpLeftId: 241,
            ExteriorWpRightId: 242,
            CeilingStructureIdsToSplit: new[] { 68 }),
    };

    // Exact Legacy Item Name -> Modern v1.15.38.1 Item Identifier table (verified against Content/Items/**/*.xml)
    private static readonly Dictionary<string, string> LegacyItemToModernId = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Alarm Buzzer"] = "alarmbuzzer",
        ["Aluminium"] = "aluminium",
        ["And Component"] = "andcomponent",
        ["Auxiliorizine"] = "legacy_auxiliorizine",
        ["Ballistic Helmet"] = "ballistichelmet1",
        ["Bandage"] = "antibleeding1",
        ["Battery"] = "battery",
        ["Battery Cell"] = "batterycell",
        ["Bike Horn"] = "bikehorn",
        ["Blue Wire"] = "bluewire",
        ["Button"] = "button",
        ["C-4 Block"] = "c4block",
        ["Calyxanide"] = "calyxanide",
        ["Camera"] = "camera",
        ["Chloral Hydrate"] = "chloralhydrate",
        ["Chlorine"] = "chlorine",
        ["Clown Costume"] = "clowncostume",
        ["Clown Mask"] = "clownmask",
        ["Corrigodone"] = "legacy_corrigodone",
        ["Deconstructor"] = "deconstructor",
        ["Delay Component"] = "delaycomponent",
        ["Depth Charge Loader"] = "depthchargeloader",
        ["Depth Charge Shell"] = "depthchargeshell",
        ["Depth Charge Tube"] = "depthchargetube",
        ["Detonator"] = "detonator",
        ["Diving Mask"] = "divingmask",
        ["Diving Suit"] = "divingsuit",
        ["Docking Hatch"] = "dockinghatch",
        ["Door"] = "door",
        ["Emergency Light"] = "emergencylight",
        ["Emergency Siren"] = "emergencysiren",
        ["Engine"] = "engine",
        ["Erythrozine"] = "legacy_erythrozine",
        ["Ethanol"] = "ethanol",
        ["Fabricator"] = "fabricator",
        ["Fibrinozine"] = "legacy_fibrinozine",
        ["Fire Extinguisher"] = "extinguisher",
        ["Flare"] = "flare",
        ["Flash Powder"] = "flashpowder",
        ["Flashlight"] = "flashlight",
        ["Fuel Rod"] = "fuelrod",
        ["Handcuffs"] = "handcuffs",
        ["Handheld Sonar"] = "handheldsonar",
        ["Harpoon Gun"] = "harpoongun",
        ["Hatch"] = "hatch",
        ["Headset"] = "headset",
        ["Hyperzine"] = "hyperzine",
        ["ID Card"] = "idcard",
        ["Iron Powder"] = "iron",
        ["Junction Box"] = "junctionbox",
        ["Label"] = "textdisplay",
        ["Ladder"] = "ladder",
        ["Lamp"] = "lamp",
        ["Light Component"] = "lightcomponent",
        ["Medical Fabricator"] = "medicalfabricator",
        ["Medical Syringe"] = "legacy_medicalsyringe",
        ["Medicine Cabinet"] = "medcabinet",
        ["Metal Crate"] = "metalcrate",
        ["Navigation Terminal"] = "navterminal",
        ["Not Component"] = "notcomponent",
        ["Nuclear Reactor"] = "reactor1",
        ["Or Component"] = "orcomponent",
        ["Orange Wire"] = "orangewire",
        ["Oscillator"] = "oscillator",
        ["Oxygen Detector"] = "oxygendetector",
        ["Oxygen Generator"] = "oxygenerator",
        ["Oxygen Tank"] = "oxygentank",
        ["Oxygenite Shard"] = "oxygeniteshard",
        ["Phosphorus"] = "phosphorus",
        ["Plasma Cutter"] = "plasmacutter",
        ["Potassium"] = "potassium",
        ["Pump"] = "pump",
        ["Railgun"] = "railgun",
        ["Railgun Controller"] = "periscope",
        ["Railgun Loader"] = "legacy_railgunloader",
        ["Railgun Shell"] = "railgunshell",
        ["Red Wire"] = "redwire",
        ["RegEx Find Component"] = "regexcomponent",
        ["Relay Component"] = "relaycomponent",
        ["Screwdriver"] = "screwdriver",
        ["Shuttle Engine"] = "shuttleengine",
        ["Signal Check Component"] = "signalcheckcomponent",
        ["Small Pump"] = "smallpump",
        ["Sonar Monitor"] = "sonarmonitor",
        ["Spear"] = "spear",
        ["Stabilozine"] = "stabilozine",
        ["Status Monitor"] = "statusmonitor",
        ["Steel Bar"] = "steel",
        ["Steel Cabinet"] = "steelcabinet",
        ["Stun Grenade"] = "stungrenade",
        ["Sulphuric Acid"] = "sulphuricacid",
        ["Sulphurite Shard"] = "sulphuriteshard",
        ["Supercapacitor"] = "supercapacitor",
        ["Toxic Cabinet"] = "toxcabinet",
        ["Underwater Scooter"] = "underwaterscooter",
        ["Velonaceps Calyx Eggs"] = "huskeggs",
        ["Vent"] = "vent",
        ["Water Detector"] = "waterdetector",
        ["Welding Fuel Tank"] = "weldingfueltank",
        ["Welding Tool"] = "weldingtool",
        ["Wifi Component"] = "wificomponent",
        ["Windowed Door"] = "windoweddoor",
        ["Wire"] = "redwire",
        ["Wrench"] = "wrench",
    };

    private static readonly Dictionary<string, string> LegacyJobToModernJob = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Captain"] = "captain",
        ["Engineer"] = "engineer",
        ["Mechanic"] = "mechanic",
        ["Security Officer"] = "securityofficer",
        ["Medical Doctor"] = "medicaldoctor",
        ["Doctor"] = "medicaldoctor",
        ["Assistant"] = "assistant",
    };

    private static readonly HashSet<string> HistoricalSigns = new(StringComparer.OrdinalIgnoreCase)
    {
        "Diving",
        "Dock",
        "Electronics",
        "Floodlight",
        "Hatch",
        "Reactor Overheat",
        "Reactor Shutdown",
        "Reset Alarm",
        "Tools",
        "Undock",
        "Airlock Pump",
        "Ballast",
        "Bilge Pump",
        "Reactor critical",
        "Ready to dock",
        "Keel cam",
        "Sail cam",
        "Ballast Doors",
        "Diving gear",
        "Diving masks"
    };

    public static int MigrateAll(string legacyContentDir, string modernContentDir, string modRootDir)
    {
        string legacySubDir = Path.GetFullPath(Path.Combine(legacyContentDir, "..", "Submarines"));
        string outSubDir = Path.Combine(modRootDir, "Content", "Submarines", "Legacy");
        Directory.CreateDirectory(outSubDir);

        // Build lookup of modern item default display sizes (width, height) from Content/Items/**/*.xml
        var modernItemSizes = LoadModernItemDefaultSizes(modernContentDir);
        var furniture = LoadHistoricalFurniture(legacyContentDir);

        var terminal = XDocument.Load(Path.Combine(modernContentDir, "Items", "Command", "command.xml"))
            .Root!.Elements().Single(item => (string?)item.Attribute("identifier") == "navterminal");
        var terminalPins = terminal.Elements().Single(e => e.Name.LocalName.Equals("ConnectionPanel", StringComparison.OrdinalIgnoreCase))
            .Elements().Where(IsConnectionPin).ToArray();
        if (terminalPins.Length == 0) { throw new InvalidDataException("Empty navterminal pin layout."); }

        int migrated = 0;
        foreach (SubCatalogSpec spec in LegacySubmarines)
        {
            string srcPath = Path.Combine(legacySubDir, spec.FileName);
            if (!File.Exists(srcPath))
            {
                Console.WriteLine($"[SubMigrator] Missing Legacy sub: {srcPath}");
                continue;
            }

            XDocument doc = ReadGzipXml(srcPath);
            if (doc.Root == null) { continue; }

            MigrateSubmarineDocument(doc.Root, spec, modernItemSizes, furniture);
            foreach (var item in doc.Root.Descendants("Item").Where(i => (string?)i.Attribute("identifier") == "navterminal"))
            {
                AlignTerminalPanel(item.Element("ConnectionPanel")!, terminalPins);
            }

            // ItemLabel resolves a text tag on each client and keeps the serialized value language-neutral.
            foreach (var label in doc.Root.Descendants("ItemLabel"))
            {
                if (label.Attribute("text") is not { } text) { continue; }
                string caption = string.Join(" ", text.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                if (HistoricalSigns.Contains(caption))
                {
                    text.Value = "legacyrestoration.sign." + caption.Replace(" ", "").ToLowerInvariant();
                }
            }

            string outFileName = spec.FileName.Replace(" ", "");
            string dstPath = Path.Combine(outSubDir, outFileName);
            WriteGzipXml(dstPath, doc);
            migrated++;
            Console.WriteLine($"[SubMigrator] Migrated '{spec.DisplayName}' -> Content/Submarines/Legacy/{outFileName}");
        }

        return migrated;
    }

    private static bool IsConnectionPin(XElement e) => e.Name.LocalName is "input" or "output";

    // ConnectionPanel.Load transfers LoadedWires by index, even when the saved pin has a name.
    // Keep source wire IDs and endpoint indices, including the shuttle's separate local ID space.
    private static void AlignTerminalPanel(XElement panel, XElement[] prefabPins)
    {
        var old = panel.Elements().Where(IsConnectionPin).ToDictionary(
            p => (p.Name, (string)p.Attribute("name")!));
        var aligned = new List<XElement>(prefabPins.Length);
        foreach (var pin in prefabPins)
        {
            string name = (string)pin.Attribute("name")!;
            aligned.Add(old.Remove((pin.Name, name), out var saved) ? new XElement(saved) :
                new XElement(pin.Name, new XAttribute("name", name)));
        }
        if (old.Values.Any(pin => pin.Elements("link").Any()))
        {
            throw new InvalidDataException("A connected navterminal pin has no modern counterpart.");
        }
        panel.Elements().Where(IsConnectionPin).Remove();
        panel.Add(aligned);
    }

    private static void MigrateSubmarineDocument(
        XElement root,
        SubCatalogSpec spec,
        Dictionary<string, (int W, int H)> modernItemSizes,
        Dictionary<string, (int W, int H)> furniture)
    {
        // Each embedded boat has its own entity ID space and local layout. Migrate
        // its saved elements in place so the parent's docking attachment stays intact.
        foreach (XElement linked in root.Elements("LinkedSubmarine"))
        {
            if (!linked.Elements("Hull").Any()) { continue; }
            string? sourceName = (string?)linked.Attribute("name");
            var child = LegacySubmarines.Single(s =>
                Path.GetFileNameWithoutExtension(s.FileName).Equals(sourceName, StringComparison.OrdinalIgnoreCase));
            MigrateSubmarineDocument(linked, child, modernItemSizes, furniture);
        }

        // 1. Modern v1.15.38.1 Submarine root metadata (preserving exact original dimensions & previewimage!)
        root.SetAttributeValue("name", spec.DisplayName);
        // The source root already carries the original English description, including embedded shuttles.
        root.SetAttributeValue("type", "Player");
        root.SetAttributeValue("class", spec.SubClass);
        root.SetAttributeValue("tier", spec.Tier.ToString(CultureInfo.InvariantCulture));
        root.SetAttributeValue("price", spec.Price.ToString(CultureInfo.InvariantCulture));
        root.SetAttributeValue("cargocapacity", spec.CargoCapacity.ToString(CultureInfo.InvariantCulture));
        root.SetAttributeValue("recommendedcrewsizemin", spec.CrewMin.ToString(CultureInfo.InvariantCulture));
        root.SetAttributeValue("recommendedcrewsizemax", spec.CrewMax.ToString(CultureInfo.InvariantCulture));
        root.SetAttributeValue("recommendedcrewexperience", spec.CrewExp);
        root.SetAttributeValue("tags", spec.Tags);
        root.SetAttributeValue("gameversion", "1.15.38.1");
        root.SetAttributeValue("compatiblecontentpackages", null);
        root.SetAttributeValue("requiredcontentpackages", "Vanilla");
        root.SetAttributeValue("initialsuppliesspawned", "false");
        root.SetAttributeValue("noitems", "false");
        root.SetAttributeValue("lowfuel", "false");
        root.SetAttributeValue("ismanuallyoutfitted", "false");
        root.SetAttributeValue("md5hash", null); // let Barotrauma compute fresh MD5 on load

        var convertedItemsFromStructures = new List<XElement>();
        var structuresToRemove = new List<XElement>();

        // 2. Migrate <Structure> elements (37/38 exist natively in modern StructurePrefabs.xml; bunk -> Item!)
        foreach (XElement st in root.Elements("Structure"))
        {
            string name = st.Attribute("name")?.Value ?? string.Empty;
            if (name.Equals("bunk", StringComparison.OrdinalIgnoreCase))
            {
                // Bunk became an Item in modern Barotrauma!
                var bunkItem = new XElement("Item",
                    new XAttribute("name", ""),
                    new XAttribute("identifier", "bunk"),
                    new XAttribute("ID", st.Attribute("ID")?.Value ?? "0"),
                    new XAttribute("rect", st.Attribute("rect")?.Value ?? "0,0,173,129"),
                    new XAttribute("Scale", "1"),
                    new XAttribute("SpriteColor", ConvertLegacyColorString(st.Attribute("spritecolor")?.Value ?? "1,1,1,1")));
                convertedItemsFromStructures.Add(bunkItem);
                structuresToRemove.Add(st);
                continue;
            }

            st.SetAttributeValue("identifier", name);
            ConvertColorAttr(st, "spritecolor", "SpriteColor");
            st.SetAttributeValue("Scale", st.Attribute("Scale")?.Value ?? "1");
        }

        foreach (XElement rem in structuresToRemove) { rem.Remove(); }
        foreach (XElement added in convertedItemsFromStructures) { root.Add(added); }

        // 3. Migrate <Item> elements (exact modern identifier, 4-value rect, byte SpriteColor & LightColor!)
        foreach (XElement item in root.Elements("Item"))
        {
            string legName = item.Attribute("name")?.Value ?? string.Empty;
            string existingId = item.Attribute("identifier")?.Value ?? string.Empty;
            string modernId = !string.IsNullOrEmpty(existingId)
                ? existingId
                : (LegacyItemToModernId.TryGetValue(legName, out string? mapped)
                    ? mapped
                    : legName.Replace(" ", "").Replace("-", "").ToLowerInvariant());

            item.SetAttributeValue("identifier", modernId);
            item.SetAttributeValue("name", "");

            // Expand 2-value Legacy rect="x,y" to 4-value Modern rect="x,y,w,h"
            string? rectStr = item.Attribute("rect")?.Value;
            if (!string.IsNullOrEmpty(rectStr))
            {
                string[] parts = rectStr.Split(',');
                if (parts.Length == 2 &&
                    int.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int rx) &&
                    int.TryParse(parts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int ry))
                {
                    var (w, h) = modernItemSizes.TryGetValue(modernId == "legacy_railgunloader" ? "railgunloader" : modernId, out var sz) ? sz : (32, 32);
                    if (furniture.TryGetValue(legName, out var historical))
                    {
                        (w, h) = historical;
                        XAttribute? tags = item.Attributes().FirstOrDefault(a => a.Name.LocalName.Equals("tags", StringComparison.OrdinalIgnoreCase));
                        string previous = tags?.Value ?? string.Empty;
                        item.SetAttributeValue(tags?.Name ?? "Tags", string.IsNullOrEmpty(previous)
                            ? "classic_furniture" : previous + ",classic_furniture");
                    }
                    item.SetAttributeValue("rect", $"{rx},{ry},{w},{h}");
                }
            }

            ConvertColorAttr(item, "spritecolor", "SpriteColor");

            // Normalize LightComponent & Door & Powered sub-element colors and legacy attributes
            foreach (XElement child in item.Elements().ToList())
            {
                // Legacy called Sonar "<Radar>" across navterminal, sonarmonitor, and handheldsonar.
                if (child.Name.LocalName.Equals("Radar", StringComparison.OrdinalIgnoreCase))
                {
                    child.Name = "Sonar";
                }

                ConvertColorAttr(child, "lightcolor", "LightColor");
                ConvertColorAttr(child, "color", "Color");
                ConvertColorAttr(child, "hudtint", "HudTint");

                // Legacy RequiredItem used name="Screwdriver" -> modern uses identifier="screwdriver".
                // Also sanitize Legacy pseudo-item "locked" -> ConnectionPanel Locked="True" + screwdriver.
                foreach (XElement req in child.Elements("requireditem"))
                {
                    string? rName = req.Attribute("name")?.Value;
                    if (!string.IsNullOrEmpty(rName) && req.Attribute("identifier") == null)
                    {
                        string rId = LegacyItemToModernId.TryGetValue(rName, out string? rm)
                            ? rm
                            : rName.Replace(" ", "").ToLowerInvariant();
                        req.SetAttributeValue("identifier", rId);
                        req.SetAttributeValue("name", null);
                    }

                    string? rIdent = req.Attribute("identifier")?.Value;
                    if (string.Equals(rIdent, "locked", StringComparison.OrdinalIgnoreCase))
                    {
                        req.SetAttributeValue("identifier", "screwdriver");
                        if (child.Name.LocalName.Equals("ConnectionPanel", StringComparison.OrdinalIgnoreCase))
                        {
                            child.SetAttributeValue("Locked", "True");
                        }
                    }
                }
            }
        }

        // 4. Migrate <Hull> elements (ensure modern Oxygen & ambient attributes exist cleanly)
        int hullIndex = 1;
        foreach (XElement hull in root.Elements("Hull"))
        {
            string? rectStr = hull.Attribute("rect")?.Value;
            float vol = 50000f;
            if (!string.IsNullOrEmpty(rectStr))
            {
                string[] p = rectStr.Split(',');
                if (p.Length >= 4 &&
                    float.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float hw) &&
                    float.TryParse(p[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float hh))
                {
                    vol = Math.Max(10000f, hw * hh);
                }
            }
            if (hull.Attribute("Oxygen") == null)
            {
                hull.SetAttributeValue("Oxygen", ((int)vol).ToString(CultureInfo.InvariantCulture));
            }
            if (hull.Attribute("AmbientLight") == null)
            {
                hull.SetAttributeValue("AmbientLight", "0,0,0,0");
            }
            if (hull.Attribute("RoomName") == null)
            {
                hull.SetAttributeValue("RoomName", $"Compartment {hullIndex}");
            }
            hullIndex++;
        }

        // 5. Migrate <WayPoint> job names (Captain -> captain, Security Officer -> securityofficer, etc.)
        foreach (XElement wp in root.Elements("WayPoint"))
        {
            string? job = wp.Attribute("job")?.Value;
            if (!string.IsNullOrEmpty(job) && LegacyJobToModernJob.TryGetValue(job, out string? modernJob))
            {
                wp.SetAttributeValue("job", modernJob);
            }
            if (wp.Attribute("spawn")?.Value == null)
            {
                wp.SetAttributeValue("spawn", "Path");
            }
        }

        // 6. Upgrade existing Legacy docking hatches (power pin fix + directional flags)
        //    and install functional Legacy-styled top outpost docking collars on full-sized subs.
        UpgradeDockingPortsAndOutpostCollar(root, spec);

        // 7. v0.9.12 Engineering Remaster Pass:
        //    - Fix all Legacy -> Modern ConnectionPanel pin direction incompatibilities (battery,
        //      supercapacitor, fabricator, deconstructor, medicalfabricator, obsolete periscope power_in).
        //    - Fix confirmed historical Legacy signal/power wiring bugs (Aegir reactor shutdown/meltdown swap,
        //      Nehalennia dock state_out wifi + unwired battery#103, Vellamo bridge door toggle wifi).
        //    - Calibrate Legacy -> Modern physics/power scales (Engine MaxForce/Power, Reactor MaxPowerOutput,
        //      Supercapacitor recharge/charge, Battery initial charge, OxygenGenerator output, Lamp power,
        //      bottom Railgun BaseRotation, StatusMonitor hull integrity flags).
        //    - Trace ballast pumps through JB buses, assign descriptive RoomNames (including "Ballast"),
        //      and compute exact NeutralBallastLevel = (TotalHullVolume * 0.07) / BallastVolume.
        ApplyEngineeringRemasterPass(root, spec);
        if (root.Descendants("Item").Any(item =>
            ((string?)item.Attribute("identifier"))?.StartsWith("legacy_", StringComparison.OrdinalIgnoreCase) == true))
        {
            root.SetAttributeValue("requiredcontentpackages", "Vanilla, Barotrauma Classic");
        }
    }

    private static void UpgradeDockingPortsAndOutpostCollar(XElement root, SubCatalogSpec spec)
    {
        int nextId = GetMaxEntityId(root) + 1;
        int AllocId() => nextId++;

        bool isShuttle = spec.Tags.Contains("Shuttle", StringComparison.OrdinalIgnoreCase);

        // Compute vertical hull midpoint to distinguish bottom shuttle ports from top outpost ports
        var hullTops = root.Elements("Hull")
            .Select(h => TryParseRect(h.Attribute("rect")?.Value, out int x, out int y, out int w, out int hh) ? (y, y - hh) : (0, 0))
            .ToList();
        float subMidY = hullTops.Count > 0
            ? (hullTops.Max(t => t.Item1) + hullTops.Min(t => t.Item2)) * 0.5f
            : 0f;

        // 6a. Fix all existing dockinghatches across all 5 submarines:
        //     - Legacy wrote <input name="power">, modern Barotrauma requires <output name="power">!
        //     - ForceDockingDirection="None" (as on vanilla Dugong & Humpback). Note (v0.9.12.2, audit DOC-1):
        //       Barotrauma 1.15.38.1 DockingPort.GetForcedDockingDir() is NOT inverted — Left=-1, Right=+1, Top=+1,
        //       Bottom=-1. "None" lets DockingPort.GetDir() derive the direction from the door/hull layout, which gives
        //       the same result as Top/Bottom for correctly placed ports; it is kept only for parity with vanilla subs.
        //     - Ensure Scale="0.5", SpriteDepth="0.85", MinVoltage="0" on PowerTransfer, and modern Door attributes
        //       on every companion hatch.
        XElement? existingTopDock = null;
        foreach (XElement dock in root.Elements("Item").Where(e =>
            string.Equals(e.Attribute("identifier")?.Value, "dockinghatch", StringComparison.OrdinalIgnoreCase)))
        {
            EnsureDockingHatchModernAttributes(dock, isTopPort: false);
            dock.SetAttributeValue("Scale", "0.5");
            dock.SetAttributeValue("SpriteDepth", "0.85");

            XElement? pt = dock.Element("PowerTransfer");
            if (pt != null)
            {
                SetAttrCI(pt, "CanBeOverloaded", "False");
                SetAttrCI(pt, "FireProbability", "0");
                SetAttrCI(pt, "IsActive", "True");
                SetAttrCI(pt, "MinVoltage", "0");
                SetAttrCI(pt, "PowerConsumption", "0");
                SetAttrCI(pt, "Voltage", "1");
            }

            if (TryParseRect(dock.Attribute("rect")?.Value, out int dx, out int dy, out _, out int dh))
            {
                float centerY = dy - dh * 0.5f;
                bool isTop = centerY >= subMidY;
                XElement? dp = dock.Element("DockingPort");
                if (dp == null)
                {
                    dp = new XElement("DockingPort");
                    dock.AddFirst(dp);
                }
                dp.SetAttributeValue("ApplyEffectsOnDocking", "True");
                dp.SetAttributeValue("ForceDockingDirection", "None");

                if (isTop)
                {
                    dp.SetAttributeValue("MainDockingPort", "True");
                    existingTopDock = dock;
                }
                else
                {
                    // Bottom shuttle dock on Vellamo / Aegir / Nehalennia: keep working for shuttles,
                    // never hijack main outpost docking!
                    dp.SetAttributeValue("MainDockingPort", "False");
                }

                // Upgrade companion hatch beneath/above this existing docking port to full modern Door attributes
                XElement? companionHatch = root.Elements("Item").FirstOrDefault(e =>
                    string.Equals(e.Attribute("identifier")?.Value, "hatch", StringComparison.OrdinalIgnoreCase) &&
                    TryParseRect(e.Attribute("rect")?.Value, out int hx, out int hy, out _, out _) &&
                    Math.Abs(hx - dx) <= 32 && Math.Abs(hy - dy) <= 80);
                if (companionHatch != null)
                {
                    UpgradeCompanionHatchAttributes(companionHatch);
                }
            }
        }

        // 6b. For Legacy shuttles (The Blind Carp, The Nibbler), preserve Shuttle tag & existing top dock,
        //     wire NavTerminal.toggle_docking -> existing top dockinghatch.toggle, add missing platform
        //     at the hatch, clamp excessive exterior ladder overhang, and verify hatch->gap link.
        if (isShuttle)
        {
            if (existingTopDock != null)
            {
                XElement? nav = root.Elements("Item").FirstOrDefault(e =>
                    string.Equals(e.Attribute("identifier")?.Value, "navterminal", StringComparison.OrdinalIgnoreCase));
                // In the embedded Nibbler the proximity lamp's color input is wired to
                // the docked state. Its separate on/off gate already uses that state.
                if (spec.FileName == "The Nibbler.sub" &&
                    existingTopDock.Element("ConnectionPanel") is XElement dockPanel &&
                    FindById(root, "Item", 90)?.Element("ConnectionPanel")?.Elements("input")
                        .Any(pin => (string?)pin.Attribute("name") == "signal_in" &&
                            pin.Elements("link").Any(link => (string?)link.Attribute("w") == "91")) == true)
                {
                    MoveWireLinkBetweenPins(dockPanel, "91", "output", "state_out", "output", "proximity_sensor");
                }
                if (nav != null)
                {
                    CreateAndLinkWire(root, AllocId(), "bluewire", nav, "output", "toggle_docking", existingTopDock, "input", "toggle");
                }

                if (TryParseRect(existingTopDock.Attribute("rect")?.Value, out int dx, out int dy, out int dw, out int dh))
                {
                    XElement? companionHatch = root.Elements("Item").FirstOrDefault(e =>
                        string.Equals(e.Attribute("identifier")?.Value, "hatch", StringComparison.OrdinalIgnoreCase) &&
                        TryParseRect(e.Attribute("rect")?.Value, out int hx, out int hy, out _, out _) &&
                        Math.Abs(hx - dx) <= 32 && Math.Abs(hy - dy) <= 80);
                    XElement? companionGap = root.Elements("Gap").FirstOrDefault(g =>
                        TryParseRect(g.Attribute("rect")?.Value, out int gx, out int gy, out _, out _) &&
                        Math.Abs(gx - dx) <= 32 && Math.Abs(gy - dy) <= 80);
                    if (companionHatch != null && companionGap != null && string.IsNullOrEmpty(companionHatch.Attribute("linked")?.Value))
                    {
                        companionHatch.SetAttributeValue("linked", companionGap.Attribute("ID")?.Value);
                    }

                    // Ensure walkable platform exists at the shuttle's docking hatch (matching Dugong/Humpback)
                    if (companionHatch != null && TryParseRect(companionHatch.Attribute("rect")?.Value, out int chx, out int chy, out int chw, out _))
                    {
                        bool hasPlatform = root.Elements("Structure").Any(s =>
                            string.Equals(s.Attribute("identifier")?.Value, "platform", StringComparison.OrdinalIgnoreCase) &&
                            TryParseRect(s.Attribute("rect")?.Value, out int px, out int py, out _, out _) &&
                            Math.Abs(px - chx) <= 32 && Math.Abs(py - chy) <= 48);
                        if (!hasPlatform)
                        {
                            root.Add(new XElement("Structure",
                                new XAttribute("name", "platform"),
                                new XAttribute("identifier", "platform"),
                                new XAttribute("ID", AllocId().ToString(CultureInfo.InvariantCulture)),
                                new XAttribute("rect", $"{chx},{chy - 1},{chw},27"),
                                new XAttribute("Scale", "1"),
                                new XAttribute("SpriteColor", "255,255,255,255")));
                        }
                    }

                    // Clamp Legacy shuttle ladder overhang (originally stuck +113px above roof into open sea)
                    // to DockTopY + 8 px so it bridges cleanly into the mother sub's bottom dock ladder!
                    int dockCx = dx + dw / 2;
                    int maxLadderTop = dy + 8;
                    foreach (XElement lad in root.Elements("Item").Where(e =>
                        string.Equals(e.Attribute("identifier")?.Value, "ladder", StringComparison.OrdinalIgnoreCase)))
                    {
                        if (TryParseRect(lad.Attribute("rect")?.Value, out int lx, out int ly, out int lw, out int lh) &&
                            Math.Abs((lx + lw / 2) - dockCx) <= 48 && ly > maxLadderTop)
                        {
                            int ladBot = ly - lh;
                            int clampedH = Math.Max(32, maxLadderTop - ladBot);
                            lad.SetAttributeValue("rect", $"{lx},{maxLadderTop},{lw},{clampedH}");
                        }
                    }
                }
            }
            return;
        }

        // 6c. For full-sized Legacy submarines (Vellamo, Aegir Mark III, Nehalennia),
        //     build a clean Legacy-styled top outpost docking collar on the upper central deck!
        if (!FullSubTopDockSpecs.TryGetValue(spec.FileName, out TopDockCollarSpec col))
        {
            return;
        }

        int dockLeft = col.DockX;
        int dockRight = col.DockX + 128;
        int dockCenterX = col.DockX + 64;

        // 1. Split any intersecting ceiling structures cleanly around [dockLeft..dockRight]
        foreach (int structId in col.CeilingStructureIdsToSplit)
        {
            XElement? st = FindById(root, "Structure", structId);
            if (st == null || !TryParseRect(st.Attribute("rect")?.Value, out int sx, out int sy, out int sw, out int sh))
            {
                continue;
            }
            int sRight = sx + sw;
            if (sRight <= dockLeft || sx >= dockRight) { continue; }

            int leftW = dockLeft - sx;
            int rightX = dockRight;
            int rightW = sRight - dockRight;

            if (leftW >= 16 && rightW >= 16)
            {
                // Shrink original structure to left side and clone right side with a fresh ID
                st.SetAttributeValue("rect", $"{sx},{sy},{leftW},{sh}");
                var rightClone = new XElement(st);
                rightClone.SetAttributeValue("ID", AllocId().ToString(CultureInfo.InvariantCulture));
                rightClone.SetAttributeValue("rect", $"{rightX},{sy},{rightW},{sh}");
                root.Add(rightClone);
            }
            else if (leftW >= 16)
            {
                st.SetAttributeValue("rect", $"{sx},{sy},{leftW},{sh}");
            }
            else if (rightW >= 16)
            {
                st.SetAttributeValue("rect", $"{rightX},{sy},{rightW},{sh}");
            }
        }

        // 2. Add Legacy-styled collar trim, backing, and walkable platform at the 128px top docking shaft
        int trimTopY = col.HullTopY + 32;
        root.Add(new XElement("Structure",
            new XAttribute("name", "smallverticalback"),
            new XAttribute("identifier", "smallverticalback"),
            new XAttribute("ID", AllocId().ToString(CultureInfo.InvariantCulture)),
            new XAttribute("rect", $"{dockLeft - 32},{trimTopY},32,64"),
            new XAttribute("Scale", "1"),
            new XAttribute("SpriteColor", "195,205,215,255")));
        root.Add(new XElement("Structure",
            new XAttribute("name", "smallverticalback"),
            new XAttribute("identifier", "smallverticalback"),
            new XAttribute("ID", AllocId().ToString(CultureInfo.InvariantCulture)),
            new XAttribute("rect", $"{dockRight},{trimTopY},32,64"),
            new XAttribute("Scale", "1"),
            new XAttribute("SpriteColor", "195,205,215,255")));
        root.Add(new XElement("Structure",
            new XAttribute("name", "smallhorizontalback"),
            new XAttribute("identifier", "smallhorizontalback"),
            new XAttribute("ID", AllocId().ToString(CultureInfo.InvariantCulture)),
            new XAttribute("rect", $"{dockLeft},{col.HatchTopY - 11},128,32"),
            new XAttribute("Scale", "1"),
            new XAttribute("SpriteColor", "195,205,215,255")));
        root.Add(new XElement("Structure",
            new XAttribute("name", "platform"),
            new XAttribute("identifier", "platform"),
            new XAttribute("ID", AllocId().ToString(CultureInfo.InvariantCulture)),
            new XAttribute("rect", $"{dockLeft},{col.HatchTopY - 1},128,27"),
            new XAttribute("Scale", "1"),
            new XAttribute("SpriteColor", "255,255,255,255")));

        // 3. Create vertical Gap matching Hatch rect EXACTLY (height 49 px, straddling HullTopY)
        int gapId = AllocId();
        var gapEl = new XElement("Gap",
            new XAttribute("ID", gapId.ToString(CultureInfo.InvariantCulture)),
            new XAttribute("horizontal", "false"),
            new XAttribute("rect", $"{dockLeft},{col.GapTopY},128,49"));
        root.Add(gapEl);

        // 4. Create companion Hatch directly beneath the Docking Hatch (exact Dugong/Humpback spec!)
        int hatchId = AllocId();
        var hatchEl = new XElement("Item",
            new XAttribute("name", ""),
            new XAttribute("identifier", "hatch"),
            new XAttribute("ID", hatchId.ToString(CultureInfo.InvariantCulture)),
            new XAttribute("rect", $"{dockLeft},{col.HatchTopY},128,49"),
            new XAttribute("linked", gapId.ToString(CultureInfo.InvariantCulture)),
            new XAttribute("Scale", "0.5"),
            new XAttribute("SpriteColor", "255,255,255,255"),
            new XAttribute("Tags", "door,weldable"),
            new XAttribute("SpriteDepth", "0.7"),
            new XAttribute("conditionpercentage", "100"),
            new XElement("Door",
                new XAttribute("OpeningSpeed", "3"),
                new XAttribute("ClosingSpeed", "3"),
                new XAttribute("ToggleCoolDown", "1"),
                new XAttribute("IsOpen", "False"),
                new XAttribute("IsStuck", "False"),
                new XAttribute("ToggleWhenClicked", "True"),
                new XAttribute("UseBetweenOutpostModules", "True"),
                new XAttribute("BotsShouldKeepOpen", "False"),
                new XAttribute("PickingTime", "7.5"),
                new XAttribute("CanBePicked", "True"),
                new XAttribute("Msg", "ItemMsgForceOpenCrowbar"),
                new XElement("requireditem",
                    new XAttribute("items", "crowbar"),
                    new XAttribute("type", "Equipped"))),
            new XElement("Repairable",
                new XAttribute("FixDurationLowSkill", "25"),
                new XAttribute("FixDurationHighSkill", "10"),
                new XAttribute("Msg", "ItemMsgRepairWrench"),
                new XElement("requireditem",
                    new XAttribute("items", "wrench"),
                    new XAttribute("type", "Equipped"))),
            new XElement("ConnectionPanel",
                new XAttribute("Locked", "False"),
                new XAttribute("Msg", "ItemMsgRewireScrewdriver"),
                new XElement("requireditem",
                    new XAttribute("items", "screwdriver"),
                    new XAttribute("type", "Equipped")),
                new XElement("input", new XAttribute("name", "toggle")),
                new XElement("input", new XAttribute("name", "set_state")),
                new XElement("output", new XAttribute("name", "state_out")),
                new XElement("output", new XAttribute("name", "condition_out")),
                new XElement("output", new XAttribute("name", "activate_out"))));
        root.Add(hatchEl);

        // 5. Create Main Top Outpost Docking Hatch (MainDockingPort=True, ForceDockingDirection=None!)
        int dockId = AllocId();
        var dockEl = new XElement("Item",
            new XAttribute("name", ""),
            new XAttribute("identifier", "dockinghatch"),
            new XAttribute("ID", dockId.ToString(CultureInfo.InvariantCulture)),
            new XAttribute("rect", $"{dockLeft},{col.DockTopY},128,112"),
            new XAttribute("Scale", "0.5"),
            new XAttribute("SpriteColor", "255,255,255,255"),
            new XAttribute("Tags", "dock,light"),
            new XAttribute("SpriteDepth", "0.85"),
            new XAttribute("conditionpercentage", "100"),
            new XElement("DockingPort",
                new XAttribute("MainDockingPort", "True"),
                new XAttribute("ApplyEffectsOnDocking", "True"),
                new XAttribute("ForceDockingDirection", "None")),
            new XElement("PowerTransfer",
                new XAttribute("CanBeOverloaded", "False"),
                new XAttribute("OverloadVoltage", "2"),
                new XAttribute("FireProbability", "0"),
                new XAttribute("IsActive", "True"),
                new XAttribute("MinVoltage", "0"),
                new XAttribute("PowerConsumption", "0"),
                new XAttribute("Voltage", "1"),
                new XAttribute("VulnerableToEMP", "True")),
            new XElement("Wire",
                new XAttribute("Width", "0.3"),
                new XAttribute("NoAutoLock", "False"),
                new XAttribute("UseSpriteDepth", "False")),
            new XElement("LightComponent",
                new XAttribute("Range", "10"),
                new XAttribute("CastShadows", "False"),
                new XAttribute("IsOn", "False"),
                new XAttribute("LightColor", "255,0,0,0"),
                new XAttribute("PowerConsumption", "0"),
                new XAttribute("VulnerableToEMP", "False")),
            new XElement("LightComponent",
                new XAttribute("Range", "10"),
                new XAttribute("CastShadows", "False"),
                new XAttribute("IsOn", "False"),
                new XAttribute("LightColor", "0,255,0,0"),
                new XAttribute("PowerConsumption", "0"),
                new XAttribute("VulnerableToEMP", "False")),
            new XElement("ConnectionPanel",
                new XAttribute("Locked", "False"),
                new XAttribute("Msg", "ItemMsgRewireScrewdriver"),
                new XElement("requireditem",
                    new XAttribute("items", "screwdriver"),
                    new XAttribute("type", "Equipped")),
                new XElement("input", new XAttribute("name", "toggle")),
                new XElement("input", new XAttribute("name", "set_state")),
                new XElement("output", new XAttribute("name", "power")),
                new XElement("output", new XAttribute("name", "state_out")),
                new XElement("output", new XAttribute("name", "proximity_sensor")),
                new XElement("output", new XAttribute("name", "on_dock")),
                new XElement("output", new XAttribute("name", "on_undock"))));
        root.Add(dockEl);

        // 6. Ladder running straight from upper-deck floor through the hatch to DockTopY + 4 px,
        //    overlapping the Outpost's descending ladder by +30 px (matching Dugong/Humpback!).
        int ladderId;
        int ladderTopY = col.DockTopY + 4;
        if (col.ExistingLadderId > 0)
        {
            ladderId = col.ExistingLadderId;
            XElement? existingLadder = FindById(root, "Item", ladderId);
            if (existingLadder != null && TryParseRect(existingLadder.Attribute("rect")?.Value, out int lx, out int ly, out int lw, out int lh))
            {
                int ladderBotY = ly - lh;
                int newHeight = Math.Max(lh, ladderTopY - ladderBotY);
                existingLadder.SetAttributeValue("rect", $"{lx},{ladderTopY},{lw},{newHeight}");
            }
        }
        else
        {
            ladderId = AllocId();
            int ladderH = ladderTopY - col.HullFloorY;
            root.Add(new XElement("Item",
                new XAttribute("name", ""),
                new XAttribute("identifier", "ladder"),
                new XAttribute("ID", ladderId.ToString(CultureInfo.InvariantCulture)),
                new XAttribute("rect", $"{dockCenterX - 6},{ladderTopY},11,{ladderH}"),
                new XAttribute("Scale", "0.5"),
                new XAttribute("SpriteColor", "255,255,255,255"),
                new XAttribute("Tags", "ladder")));
        }

        // 7. (v0.9.12.2, audit DOC-3) No extra button is created at the collar. Up to v0.9.12.1 a button beside the
        //    ladder was wired to dockinghatch.toggle: pressing it next to the hatch undocked the submarine from the
        //    outpost without the campaign confirmation (DockingPort.ReceiveSignal sets Docked directly in single-player),
        //    while the hatch itself is driven only by dockinghatch.state_out. Vanilla Dugong/Humpback have no such button.
        //    The former button ID is still reserved so every other entity keeps the ID it had in v0.9.12.1.
        _ = AllocId();

        // 8. Wire electrical shore power & non-conflicting docking/hatch control signals (exact Dugong/Humpback spec!):
        //    - NavTerminal.toggle_docking -> DockingHatch.toggle
        //    - JunctionBox.power          -> DockingHatch.power  (shore power transfer)
        //    - DockingHatch.state_out     -> Hatch.set_state     (auto-open when docked, airtight seal when undocked)
        XElement? navEl = FindById(root, "Item", col.NavTerminalId);
        if (navEl != null)
        {
            CreateAndLinkWire(root, AllocId(), "bluewire", navEl, "output", "toggle_docking", dockEl, "input", "toggle");
        }
        XElement? jbEl = FindById(root, "Item", col.JunctionBoxId);
        if (jbEl != null)
        {
            CreateAndLinkWire(root, AllocId(), "redwire", jbEl, "output", "power", dockEl, "output", "power");
        }
        CreateAndLinkWire(root, AllocId(), "bluewire", dockEl, "output", "state_out", hatchEl, "input", "set_state");
        _ = AllocId(); // reserved: former button -> dock.toggle wire (removed in v0.9.12.2, keeps later IDs stable)

        // 9. Connected AI Navigation WayPoint chain (exact Dugong/Humpback Y offsets so DockingPort.Lock
        //    automatically bridges wpGap <-> Outpost docking hatch WayPoint on dock!):
        //    Corridor WPs <-> Floor Ladder WP <-> Mid-Ladder WP <-> Gap WP <-> Top Collar WP <-> Exterior Roof WPs
        int wpFloorId = AllocId();
        int wpMidId = AllocId();
        int wpGapId = AllocId();
        int wpTopId = AllocId();

        int floorWpY = col.HullFloorY + 113;
        int midWpY = (floorWpY + col.HullTopY) / 2;
        int gapWpY = col.HatchTopY - 21;
        int topWpY = col.DockTopY - 11;

        XElement wpFloor;
        if (col.ExistingLadderId > 0)
        {
            // Nehalennia already has WP#840 right on Ladder#69 at y=513; bridge cleanly from WP#840 upward!
            wpFloor = FindById(root, "WayPoint", col.CorridorWpLeftId) ?? CreatePathWayPoint(root, wpFloorId, dockCenterX, floorWpY, ladderId, null);
            wpFloorId = int.Parse(wpFloor.Attribute("ID")!.Value, CultureInfo.InvariantCulture);
            midWpY = (int.Parse(wpFloor.Attribute("y")!.Value, CultureInfo.InvariantCulture) + gapWpY) / 2;
        }
        else
        {
            wpFloor = CreatePathWayPoint(root, wpFloorId, dockCenterX, floorWpY, ladderId, null);
            LinkWayPointsBidirectional(root, wpFloor, FindById(root, "WayPoint", col.CorridorWpLeftId));
            LinkWayPointsBidirectional(root, wpFloor, FindById(root, "WayPoint", col.CorridorWpRightId));
        }

        XElement wpMid = CreatePathWayPoint(root, wpMidId, dockCenterX, midWpY, ladderId, null);
        XElement wpGap = CreatePathWayPoint(root, wpGapId, dockCenterX, gapWpY, ladderId, gapId);
        XElement wpTop = CreatePathWayPoint(root, wpTopId, dockCenterX, topWpY, ladderId, null);

        LinkWayPointsBidirectional(root, wpFloor, wpMid);
        LinkWayPointsBidirectional(root, wpMid, wpGap);
        LinkWayPointsBidirectional(root, wpGap, wpTop);
        LinkWayPointsBidirectional(root, wpTop, FindById(root, "WayPoint", col.ExteriorWpLeftId));
        LinkWayPointsBidirectional(root, wpTop, FindById(root, "WayPoint", col.ExteriorWpRightId));
    }

    private static void ApplyEngineeringRemasterPass(XElement root, SubCatalogSpec spec)
    {
        bool isShuttle = spec.Tags.Contains("Shuttle", StringComparison.OrdinalIgnoreCase);
        int nextId = GetMaxEntityId(root) + 1;
        int AllocId() => nextId++;

        // 7a. Universal Legacy -> Modern ConnectionPanel pin direction normalization
        var wiresToDelete = new HashSet<string>(StringComparer.Ordinal);
        foreach (XElement item in root.Elements("Item").ToList())
        {
            string ident = item.Attribute("identifier")?.Value ?? string.Empty;
            XElement? cp = item.Element("ConnectionPanel");
            if (cp == null) { continue; }

            if (ident.Equals("battery", StringComparison.OrdinalIgnoreCase) ||
                ident.Equals("shuttlebattery", StringComparison.OrdinalIgnoreCase) ||
                ident.Equals("supercapacitor", StringComparison.OrdinalIgnoreCase))
            {
                NormalizePinDirection(cp, "input", "output", "power_out");
            }
            else if (ident.Equals("fabricator", StringComparison.OrdinalIgnoreCase) ||
                     ident.Equals("deconstructor", StringComparison.OrdinalIgnoreCase) ||
                     ident.Equals("medicalfabricator", StringComparison.OrdinalIgnoreCase))
            {
                NormalizePinDirection(cp, "output", "input", "power_in");
            }
            else if (ident.Equals("periscope", StringComparison.OrdinalIgnoreCase))
            {
                // Modern periscope has no power_in pin (only position_out & trigger_out).
                foreach (XElement deadPin in cp.Elements("input")
                    .Where(p => string.Equals(p.Attribute("name")?.Value, "power_in", StringComparison.OrdinalIgnoreCase))
                    .ToList())
                {
                    foreach (XElement lnk in deadPin.Elements("link"))
                    {
                        string? wid = lnk.Attribute("w")?.Value;
                        if (!string.IsNullOrEmpty(wid)) { wiresToDelete.Add(wid); }
                    }
                    deadPin.Remove();
                }
            }
        }

        // Remove any wire items and opposite-end links whose obsolete pin was removed (e.g. Aegir W#395)
        if (wiresToDelete.Count > 0)
        {
            foreach (XElement it in root.Elements("Item").ToList())
            {
                string? iid = it.Attribute("ID")?.Value;
                if (!string.IsNullOrEmpty(iid) && wiresToDelete.Contains(iid))
                {
                    it.Remove();
                    continue;
                }
                XElement? cp = it.Element("ConnectionPanel");
                if (cp != null)
                {
                    foreach (XElement lnk in cp.Descendants("link")
                        .Where(l => wiresToDelete.Contains(l.Attribute("w")?.Value ?? string.Empty))
                        .ToList())
                    {
                        lnk.Remove();
                    }
                }
            }
        }

        // 7b. Confirmed historical Legacy submarine wiring bug fixes (preserving original intent!)
        if (spec.FileName.Equals("Aegir Mark III.sub", StringComparison.OrdinalIgnoreCase))
        {
            // Historical swap on reactor1#998:
            // W#195 comes from wificomponent#554.signal_out (Bridge Emergency Shutdown button ch 67) -> shutdown!
            // W#751 goes to andcomponent#746.signal_in1 (blinking meltdown warning lamp) -> meltdown_warning!
            XElement? reactor = FindById(root, "Item", 998);
            XElement? rcp = reactor?.Element("ConnectionPanel");
            if (rcp != null)
            {
                MoveWireLinkBetweenPins(rcp, "195", "output", "meltdown_warning", "input", "shutdown");
                MoveWireLinkBetweenPins(rcp, "751", "input", "shutdown", "output", "meltdown_warning");
            }
        }
        else if (spec.FileName.Equals("Nehalennia.sub", StringComparison.OrdinalIgnoreCase))
        {
            // Historical bug W#837: wificomponent#832.signal_in (ch 123 -> Bridge dock status indicator)
            // was wired to dockinghatch#1.input:set_state instead of output:state_out!
            XElement? bottomDock = FindById(root, "Item", 1);
            XElement? dcp = bottomDock?.Element("ConnectionPanel");
            if (dcp != null)
            {
                MoveWireLinkBetweenPins(dcp, "837", "input", "set_state", "output", "state_out");
            }

            // Historical omission: battery#103 stood beside battery#101/#102 with 0 wires.
            // Wire power_in -> JB#93 (4->5 wires) and power_out -> JB#680 (4->5 wires) without exceeding 5-wire JB cap!
            XElement? bat103 = FindById(root, "Item", 103);
            XElement? jb93 = FindById(root, "Item", 93);
            XElement? jb680 = FindById(root, "Item", 680);
            if (bat103 != null && jb93 != null && jb680 != null &&
                !bat103.Descendants("link").Any())
            {
                CreateAndLinkWire(root, AllocId(), "redwire", jb93, "output", "power", bat103, "input", "power_in");
                CreateAndLinkWire(root, AllocId(), "redwire", bat103, "output", "power_out", jb680, "output", "power");
            }
        }
        else if (spec.FileName.Equals("Vellamo.sub", StringComparison.OrdinalIgnoreCase))
        {
            // Historical bug W#706: Bridge remote door button (ch 12) drives wificomponent#704.
            // Door#11 was wired to signal_out, while Door#37 was miswired to signal_in!
            XElement? wifi704 = FindById(root, "Item", 704);
            XElement? wcp = wifi704?.Element("ConnectionPanel");
            if (wcp != null)
            {
                MoveWireLinkBetweenPins(wcp, "706", "input", "signal_in", "output", "signal_out");
            }
        }

        // 7c. Modern v1.15.38.1 machine physics, power, and component calibration (zero hull/layout alterations)
        (int reactorMaxPower, int engineMaxForce, int enginePower) = spec.FileName.ToLowerInvariant() switch
        {
            "vellamo.sub" => (4400, 560, 1800),
            "aegir mark iii.sub" => (4800, 550, 1800),
            "nehalennia.sub" => (5200, 480, 1800),
            "the blind carp.sub" => (0, 75, 400),
            "the nibbler.sub" => (0, 65, 400),
            _ => (4500, 450, 1500)
        };

        foreach (XElement item in root.Elements("Item"))
        {
            string ident = item.Attribute("identifier")?.Value ?? string.Empty;

            if (ident.Equals("reactor1", StringComparison.OrdinalIgnoreCase))
            {
                XElement? rc = item.Element("Reactor");
                if (rc != null)
                {
                    SetAttrCI(rc, "meltdowntemp", null);
                    SetAttrCI(rc, "firetemp", null);
                    SetAttrCI(rc, "powerpertemp", null);
                    SetAttrCI(rc, "MeltdownDelay", "30");
                    SetAttrCI(rc, "FireDelay", "10");
                    SetAttrCI(rc, "FuelConsumptionRate", "0.2");
                    SetAttrCI(rc, "MinVoltage", "0");
                    if (reactorMaxPower > 0)
                    {
                        SetAttrCI(rc, "MaxPowerOutput", reactorMaxPower.ToString(CultureInfo.InvariantCulture));
                    }
                }
            }
            else if (ident.Equals("engine", StringComparison.OrdinalIgnoreCase) ||
                     ident.Equals("shuttleengine", StringComparison.OrdinalIgnoreCase))
            {
                XElement? eng = item.Element("Engine");
                if (eng != null)
                {
                    SetAttrCI(eng, "MaxForce", engineMaxForce.ToString(CultureInfo.InvariantCulture));
                    SetAttrCI(eng, "PowerConsumption", enginePower.ToString(CultureInfo.InvariantCulture));
                    SetAttrCI(eng, "MinVoltage", "0.5");
                    SetAttrCI(eng, "IsActive", "True");
                }
            }
            else if (ident.Equals("supercapacitor", StringComparison.OrdinalIgnoreCase))
            {
                XElement? pc = item.Element("PowerContainer");
                if (pc != null)
                {
                    // Legacy had maxrechargespeed=20, rechargespeed=0, charge=0, maxoutput=2M -> broken with modern Efficiency=0.1!
                    SetAttrCI(pc, "MaxOutPut", "20000000");
                    SetAttrCI(pc, "Capacity", "20");
                    SetAttrCI(pc, "Charge", "20");
                    SetAttrCI(pc, "MaxRechargeSpeed", "1000");
                    SetAttrCI(pc, "RechargeSpeed", "400");
                    SetAttrCI(pc, "MinVoltage", "0");
                    SetAttrCI(pc, "IsActive", "True");
                }
            }
            else if (ident.Equals("battery", StringComparison.OrdinalIgnoreCase) ||
                     ident.Equals("shuttlebattery", StringComparison.OrdinalIgnoreCase))
            {
                XElement? pc = item.Element("PowerContainer");
                if (pc != null)
                {
                    string cap = GetAttrCI(pc, "Capacity") ?? "2000";
                    SetAttrCI(pc, "Charge", cap);
                    SetAttrCI(pc, "MinVoltage", "0");
                    SetAttrCI(pc, "RechargeSpeed", isShuttle ? "250" : "150");
                    SetAttrCI(pc, "IsActive", "True");
                }
            }
            else if (ident.Equals("oxygenerator", StringComparison.OrdinalIgnoreCase))
            {
                XElement? og = item.Element("OxygenGenerator");
                if (og != null)
                {
                    SetAttrCI(og, "GeneratedAmount", isShuttle ? "150" : "400");
                    SetAttrCI(og, "PowerConsumption", isShuttle ? "100" : "1000");
                    SetAttrCI(og, "currpowerconsumption", null);
                    SetAttrCI(og, "MinVoltage", "0.5");
                    SetAttrCI(og, "IsActive", "True");
                }
            }
            else if (ident.Equals("lamp", StringComparison.OrdinalIgnoreCase))
            {
                XElement? lc = item.Element("LightComponent");
                if (lc != null)
                {
                    // Modern lamp uses 5W instead of Legacy's 50W; preserves exact Legacy LightColor & Range!
                    SetAttrCI(lc, "PowerConsumption", "5");
                    SetAttrCI(lc, "MinVoltage", "0.5");
                }
            }
            else if (ident.Equals("railgun", StringComparison.OrdinalIgnoreCase))
            {
                XElement? tur = item.Element("Turret");
                if (tur != null)
                {
                    SetAttrCI(tur, "currpowerconsumption", null);
                    string? rotLim = GetAttrCI(tur, "RotationLimits");
                    if (!string.IsNullOrEmpty(rotLim))
                    {
                        string[] rp = rotLim.Split(',');
                        if (rp.Length >= 2 &&
                            float.TryParse(rp[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float rMin) &&
                            float.TryParse(rp[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float rMax))
                        {
                            float mid = (rMin + rMax) * 0.5f;
                            // Bottom-mounted railguns aim downward (mid in [0..180]) -> flip base dome 180 deg!
                            if (mid >= 0f && mid <= 180f)
                            {
                                SetAttrCI(tur, "BaseRotation", "180");
                            }
                        }
                    }
                }
            }
            else if (ident.Equals("statusmonitor", StringComparison.OrdinalIgnoreCase))
            {
                XElement? mm = item.Element("MiniMap");
                if (mm != null)
                {
                    SetAttrCI(mm, "ShowHullIntegrity", "True");
                    SetAttrCI(mm, "EnableHullStatus", "True");
                    SetAttrCI(mm, "EnableElectricalView", "True");
                    SetAttrCI(mm, "EnableItemFinder", "True");
                    SetAttrCI(mm, "currpowerconsumption", null);
                }
            }
        }

        // 7d. Trace NavTerminal velocity_y_out through JB signal buses -> identify ballast pumps & hulls,
        //     assign descriptive RoomNames (including "Ballast" for Bot AI & Status Monitor),
        //     and compute exact modern NeutralBallastLevel = (TotalHullVolume * 0.07) / BallastVolume!
        CalibrateBallastAndRoomNames(root);

        // 7e. v0.9.12.1 Submarine Lighting & Shadow-Casting Budget Pass:
        //     - Fixes contained tools left IsOn="True" from Legacy (plasmacutter/weldingtool/flashlight/divingsuit).
        //     - Aligns emergencylight to modern CastShadows="False" + bounded crimson glow (eliminates 11-18
        //       redundant per-frame shadow raycasts on Vellamo/Aegir/Nehalennia while preserving red blackout light).
        //     - Calibrates Legacy raw Alpha=255 / Range=1000..2048 lamps to non-bleaching local room pools
        //       (Alpha 68..124, Range 380..680) and enforces spatial shadow-casting spacing so every room keeps
        //       crisp directional wall shadows without 43-71 overlapping shadow volumes!
        CalibrateLegacyLightingAndShadowBudget(root);
    }

    private static void UpgradeCompanionHatchAttributes(XElement hatch)
    {
        hatch.SetAttributeValue("Scale", "0.5");
        hatch.SetAttributeValue("SpriteDepth", "0.7");
        string existingTags = hatch.Attribute("Tags")?.Value ?? hatch.Attribute("tags")?.Value ?? string.Empty;
        hatch.SetAttributeValue("tags", null);
        var tagSet = new HashSet<string>(
            existingTags.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            StringComparer.OrdinalIgnoreCase);
        tagSet.Add("door");
        tagSet.Add("weldable");
        hatch.SetAttributeValue("Tags", string.Join(",", tagSet));

        XElement? door = hatch.Element("Door");
        if (door != null)
        {
            SetAttrCI(door, "OpeningSpeed", "3");
            SetAttrCI(door, "ClosingSpeed", "3");
            SetAttrCI(door, "ToggleCoolDown", "1");
            SetAttrCI(door, "ToggleWhenClicked", "True");
            SetAttrCI(door, "UseBetweenOutpostModules", "True");
            SetAttrCI(door, "BotsShouldKeepOpen", "False");
            SetAttrCI(door, "CanBePicked", "True");
            SetAttrCI(door, "Msg", "ItemMsgForceOpenCrowbar");
        }
    }

    private static void CalibrateLegacyLightingAndShadowBudget(XElement root)
    {
        // Build quick hull bounds list for per-compartment shadow spacing
        var hulls = new List<(string Id, int X1, int X2, int YBot, int YTop)>();
        foreach (XElement hull in root.Elements("Hull"))
        {
            if (TryParseRect(hull.Attribute("rect")?.Value, out int hx, out int hy, out int hw, out int hh))
            {
                hulls.Add((hull.Attribute("ID")?.Value ?? string.Empty, hx, hx + hw, hy - hh, hy));
            }
        }

        string FindHullId(double cx, double cy)
        {
            foreach (var h in hulls)
            {
                if (cx >= h.X1 && cx <= h.X2 && cy >= h.YBot && cy <= h.YTop)
                {
                    return h.Id;
                }
            }
            return string.Empty;
        }

        static bool TryParseRgba(string? raw, out int r, out int g, out int b, out int a)
        {
            r = g = b = a = 255;
            if (string.IsNullOrWhiteSpace(raw)) { return false; }
            string[] parts = raw.Split(',');
            if (parts.Length < 4) { return false; }
            return int.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out r) &&
                   int.TryParse(parts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out g) &&
                   int.TryParse(parts[2].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out b) &&
                   int.TryParse(parts[3].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out a);
        }

        var shadowLampsByHull = new Dictionary<string, List<(double X, double Y)>>(StringComparer.Ordinal);

        // Deterministic ID order so shadow assignment is 100% reproducible across builds
        var orderedItems = root.Elements("Item")
            .OrderBy(i => int.TryParse(i.Attribute("ID")?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int id) ? id : int.MaxValue)
            .ToList();

        foreach (XElement item in orderedItems)
        {
            string ident = item.Attribute("identifier")?.Value ?? string.Empty;
            XElement? lc = item.Element("LightComponent");
            if (lc == null) { continue; }

            // 1. Contained/idle handheld & wearable equipment must start OFF (like vanilla Dugong/Humpback),
            //    eliminating 10-14 phantom shadow-casting lights inside cabinets and airlocks!
            if (ident.Equals("plasmacutter", StringComparison.OrdinalIgnoreCase) ||
                ident.Equals("weldingtool", StringComparison.OrdinalIgnoreCase) ||
                ident.Equals("flashlight", StringComparison.OrdinalIgnoreCase) ||
                ident.Equals("divingsuit", StringComparison.OrdinalIgnoreCase) ||
                ident.Equals("underwaterscooter", StringComparison.OrdinalIgnoreCase))
            {
                SetAttrCI(lc, "IsOn", "False");
                continue;
            }

            // 2. Emergency lights: match modern lights.xml CastShadows="False" + compact crimson emergency glow
            if (ident.Equals("emergencylight", StringComparison.OrdinalIgnoreCase))
            {
                SetAttrCI(lc, "CastShadows", "False");

                float origRange = 400f;
                if (float.TryParse(GetAttrCI(lc, "Range"), NumberStyles.Float, CultureInfo.InvariantCulture, out float parsedR))
                {
                    origRange = parsedR;
                }
                int clampedRange = Math.Clamp((int)Math.Round(origRange * 0.72f), 280, 440);
                SetAttrCI(lc, "Range", clampedRange.ToString(CultureInfo.InvariantCulture));

                if (TryParseRgba(GetAttrCI(lc, "LightColor"), out int er, out int eg, out int eb, out int ea))
                {
                    if (er > 180 && eg < 70 && eb < 70)
                    {
                        // Classic Legacy deep red emergency blackout light (subtle when powered, dramatic in blackouts)
                        int newEa = Math.Clamp(ea, 48, 78);
                        SetAttrCI(lc, "LightColor", $"255,22,18,{newEa}");
                    }
                    else if (er > 180 && eg >= 70 && eb < 80)
                    {
                        // Warm amber warning emergency light (e.g. Aegir lower deck)
                        int newEa = Math.Clamp(ea, 55, 84);
                        SetAttrCI(lc, "LightColor", $"255,112,34,{newEa}");
                    }
                }
                continue;
            }

            // 3. Primary room lamps: eliminate Legacy Alpha=255 / Range=1000..2048 overexposure & shadow overload
            if (ident.Equals("lamp", StringComparison.OrdinalIgnoreCase))
            {
                float origRange = 600f;
                if (float.TryParse(GetAttrCI(lc, "Range"), NumberStyles.Float, CultureInfo.InvariantCulture, out float parsedR))
                {
                    origRange = parsedR;
                }
                int newRange = Math.Clamp((int)Math.Round(origRange * 0.70f), 380, 680);
                SetAttrCI(lc, "Range", newRange.ToString(CultureInfo.InvariantCulture));

                int newA = 112;
                if (TryParseRgba(GetAttrCI(lc, "LightColor"), out int lr, out int lg, out int lb, out int la))
                {
                    if (la == 0)
                    {
                        newA = 0;
                    }
                    else
                    {
                        // Legacy 1.0 (255) -> 115 (matching vanilla Dugong 90..120 dynamic range without clipping walls white!)
                        newA = Math.Clamp((int)Math.Round(la * 0.45f), 68, 124);
                        if (lr >= 235 && lg >= 235 && lb >= 235)
                        {
                            // Cold steel-white Legacy industrial tone
                            SetAttrCI(lc, "LightColor", $"226,236,246,{newA}");
                        }
                        else
                        {
                            SetAttrCI(lc, "LightColor", $"{lr},{lg},{lb},{newA}");
                        }
                    }
                }

                bool isOn = !string.Equals(GetAttrCI(lc, "IsOn"), "False", StringComparison.OrdinalIgnoreCase);
                if (!isOn || newA == 0)
                {
                    SetAttrCI(lc, "CastShadows", "False");
                    continue;
                }

                // Spatial shadow-casting budget: keep CastShadows=True on primary room lamps spaced >= 380 px apart
                // in the same compartment; set CastShadows=False on crowded redundant secondary lamps so every room
                // keeps crisp shadows at vanilla Dugong/Humpback GPU cost!
                if (TryParseRect(item.Attribute("rect")?.Value, out int ix, out int iy, out int iw, out int ih))
                {
                    double cx = ix + iw * 0.5;
                    double cy = iy - ih * 0.5;
                    string hullId = FindHullId(cx, cy);
                    if (!shadowLampsByHull.TryGetValue(hullId, out var placed))
                    {
                        placed = new List<(double X, double Y)>();
                        shadowLampsByHull[hullId] = placed;
                    }

                    bool tooClose = placed.Any(p =>
                        Math.Abs(p.X - cx) < 400.0 && Math.Abs(p.Y - cy) < 180.0);
                    if (tooClose)
                    {
                        SetAttrCI(lc, "CastShadows", "False");
                    }
                    else
                    {
                        SetAttrCI(lc, "CastShadows", "True");
                        placed.Add((cx, cy));
                    }
                }
            }
        }
    }

    private static void CalibrateBallastAndRoomNames(XElement root)
    {
        var itemsById = new Dictionary<string, XElement>(StringComparer.Ordinal);
        var wireEndpoints = new Dictionary<string, List<(XElement Item, string Dir, string Pin)>>(StringComparer.Ordinal);

        foreach (XElement item in root.Elements("Item"))
        {
            string? id = item.Attribute("ID")?.Value;
            if (!string.IsNullOrEmpty(id)) { itemsById[id] = item; }
            XElement? cp = item.Element("ConnectionPanel");
            if (cp == null) { continue; }
            foreach (XElement pin in cp.Elements())
            {
                if (pin.Name.LocalName != "input" && pin.Name.LocalName != "output") { continue; }
                string pinName = pin.Attribute("name")?.Value ?? string.Empty;
                foreach (XElement lnk in pin.Elements("link"))
                {
                    string? wid = lnk.Attribute("w")?.Value;
                    if (string.IsNullOrEmpty(wid)) { continue; }
                    if (!wireEndpoints.TryGetValue(wid, out var list))
                    {
                        list = new List<(XElement, string, string)>();
                        wireEndpoints[wid] = list;
                    }
                    list.Add((item, pin.Name.LocalName, pinName));
                }
            }
        }

        // BFS from every navterminal velocity_y_out through direct wires & JB signal_* buses
        var ballastPumpIds = new HashSet<string>(StringComparer.Ordinal);
        var navTerminals = root.Elements("Item")
            .Where(i => string.Equals(i.Attribute("identifier")?.Value, "navterminal", StringComparison.OrdinalIgnoreCase))
            .ToList();

        foreach (XElement nav in navTerminals)
        {
            XElement? vyPin = nav.Element("ConnectionPanel")?.Elements()
                .FirstOrDefault(p => string.Equals(p.Attribute("name")?.Value, "velocity_y_out", StringComparison.OrdinalIgnoreCase));
            if (vyPin == null) { continue; }

            var visitedWires = new HashSet<string>(StringComparer.Ordinal);
            var queue = new Queue<string>();
            foreach (XElement lnk in vyPin.Elements("link"))
            {
                string? w = lnk.Attribute("w")?.Value;
                if (!string.IsNullOrEmpty(w)) { queue.Enqueue(w); }
            }

            while (queue.Count > 0)
            {
                string wid = queue.Dequeue();
                if (!visitedWires.Add(wid) || !wireEndpoints.TryGetValue(wid, out var eps)) { continue; }
                foreach (var (epItem, _, epPin) in eps)
                {
                    string ident = epItem.Attribute("identifier")?.Value ?? string.Empty;
                    if (ident.Contains("pump", StringComparison.OrdinalIgnoreCase))
                    {
                        string? pid = epItem.Attribute("ID")?.Value;
                        if (!string.IsNullOrEmpty(pid))
                        {
                            ballastPumpIds.Add(pid);
                            XElement? pumpComp = epItem.Element("Pump");
                            if (pumpComp != null)
                            {
                                SetAttrCI(pumpComp, "IsOn", "True");
                                SetAttrCI(pumpComp, "IsActive", "True");
                            }
                        }
                    }
                    else if (ident.Equals("junctionbox", StringComparison.OrdinalIgnoreCase) &&
                             epPin.StartsWith("signal_", StringComparison.OrdinalIgnoreCase))
                    {
                        XElement? jbPin = epItem.Element("ConnectionPanel")?.Elements()
                            .FirstOrDefault(p => string.Equals(p.Attribute("name")?.Value, epPin, StringComparison.OrdinalIgnoreCase));
                        if (jbPin != null)
                        {
                            foreach (XElement lnk2 in jbPin.Elements("link"))
                            {
                                string? w2 = lnk2.Attribute("w")?.Value;
                                if (!string.IsNullOrEmpty(w2) && !visitedWires.Contains(w2)) { queue.Enqueue(w2); }
                            }
                        }
                    }
                }
            }
        }

        // Classify each hull & sum total volume vs ballast volume
        double totalHullVol = 0.0;
        double ballastHullVol = 0.0;
        int ballastCounter = 0;
        int crewCounter = 0;
        int gunneryCounter = 0;
        int corridorCounter = 0;

        foreach (XElement hull in root.Elements("Hull"))
        {
            if (!TryParseRect(hull.Attribute("rect")?.Value, out int hx, out int hy, out int hw, out int hh))
            {
                continue;
            }
            double vol = (double)hw * hh;
            totalHullVol += vol;

            int x1 = hx, x2 = hx + hw;
            int yTop = hy, yBot = hy - hh;

            bool hasBallastPump = false;
            bool hasNav = false, hasReactor = false, hasEngine = false, hasMed = false;
            bool hasGunnery = false, hasFab = false, hasO2 = false, hasDivingSuit = false;
            bool hasDock = false, hasBunk = false, hasPump = false, hasSonar = false;

            foreach (XElement item in root.Elements("Item"))
            {
                if (!TryParseRect(item.Attribute("rect")?.Value, out int ix, out int iy, out int iw, out int ih))
                {
                    continue;
                }
                double cx = ix + iw * 0.5;
                double cy = iy - ih * 0.5;
                if (cx < x1 || cx > x2 || cy < yBot || cy > yTop) { continue; }

                string id = item.Attribute("ID")?.Value ?? string.Empty;
                string ident = item.Attribute("identifier")?.Value ?? string.Empty;
                if (ballastPumpIds.Contains(id)) { hasBallastPump = true; }
                else if (ident.Equals("navterminal", StringComparison.OrdinalIgnoreCase)) { hasNav = true; }
                else if (ident.Equals("reactor1", StringComparison.OrdinalIgnoreCase)) { hasReactor = true; }
                else if (ident.Contains("engine", StringComparison.OrdinalIgnoreCase)) { hasEngine = true; }
                else if (ident.Equals("medicalfabricator", StringComparison.OrdinalIgnoreCase) || ident.Equals("medcabinet", StringComparison.OrdinalIgnoreCase)) { hasMed = true; }
                else if (ident.Equals("legacy_railgunloader", StringComparison.OrdinalIgnoreCase) || ident.Equals("railgunloader", StringComparison.OrdinalIgnoreCase) || ident.Equals("periscope", StringComparison.OrdinalIgnoreCase) || ident.Equals("supercapacitor", StringComparison.OrdinalIgnoreCase)) { hasGunnery = true; }
                else if (ident.Equals("fabricator", StringComparison.OrdinalIgnoreCase) || ident.Equals("deconstructor", StringComparison.OrdinalIgnoreCase)) { hasFab = true; }
                else if (ident.Equals("oxygenerator", StringComparison.OrdinalIgnoreCase)) { hasO2 = true; }
                else if (ident.Equals("divingsuit", StringComparison.OrdinalIgnoreCase)) { hasDivingSuit = true; }
                else if (ident.Equals("dockinghatch", StringComparison.OrdinalIgnoreCase)) { hasDock = true; }
                else if (ident.Equals("bunk", StringComparison.OrdinalIgnoreCase)) { hasBunk = true; }
                else if (ident.Contains("pump", StringComparison.OrdinalIgnoreCase)) { hasPump = true; }
                else if (ident.Equals("sonarmonitor", StringComparison.OrdinalIgnoreCase)) { hasSonar = true; }
            }

            string roomName;
            if (hasBallastPump)
            {
                ballastHullVol += vol;
                ballastCounter++;
                roomName = ballastCounter == 1 ? "Ballast" : $"Ballast {ballastCounter}";
            }
            else if (hasNav) { roomName = "Bridge"; }
            else if (hasReactor && hasEngine) { roomName = "Reactor & Engine Room"; }
            else if (hasReactor) { roomName = "Reactor Room"; }
            else if (hasEngine) { roomName = "Engine Room"; }
            else if (hasMed && !hasBunk) { roomName = "Medbay"; }
            else if (hasGunnery)
            {
                gunneryCounter++;
                roomName = gunneryCounter == 1 ? "Gunnery" : $"Gunnery {gunneryCounter}";
            }
            else if (hasFab) { roomName = "Fabrication"; }
            else if (hasO2) { roomName = "Life Support"; }
            else if (hasDock) { roomName = "Docking Bay"; }
            else if (hasDivingSuit) { roomName = "Airlock"; }
            else if (hasSonar) { roomName = "Command Deck"; }
            else if (hasBunk)
            {
                crewCounter++;
                roomName = crewCounter == 1 ? "Crew Quarters" : $"Crew Quarters {crewCounter}";
            }
            else if (hasPump) { roomName = "Bilge & Pumps"; }
            else
            {
                corridorCounter++;
                roomName = corridorCounter == 1 ? "Main Corridor" : $"Deck Corridor {corridorCounter}";
            }

            hull.SetAttributeValue("RoomName", roomName);
        }

        if (ballastHullVol > 0.0 && totalHullVol > 0.0)
        {
            double neutralLevel = Math.Clamp((totalHullVol * 0.07) / ballastHullVol, 0.10, 0.90);
            string formatted = Math.Round(neutralLevel, 4).ToString("0.####", CultureInfo.InvariantCulture);
            foreach (XElement nav in navTerminals)
            {
                XElement? steering = nav.Element("Steering");
                if (steering != null)
                {
                    SetAttrCI(steering, "NeutralBallastLevel", formatted);
                }
            }
        }
    }

    private static void NormalizePinDirection(XElement cp, string fromDir, string toDir, string pinName)
    {
        XElement? legacyPin = cp.Elements(fromDir).FirstOrDefault(e =>
            string.Equals(e.Attribute("name")?.Value, pinName, StringComparison.OrdinalIgnoreCase));
        if (legacyPin == null) { return; }

        XElement? modernPin = cp.Elements(toDir).FirstOrDefault(e =>
            string.Equals(e.Attribute("name")?.Value, pinName, StringComparison.OrdinalIgnoreCase));
        if (modernPin == null)
        {
            legacyPin.Name = toDir;
        }
        else
        {
            foreach (XElement lnk in legacyPin.Elements("link").ToList())
            {
                lnk.Remove();
                modernPin.Add(lnk);
            }
            legacyPin.Remove();
        }
    }

    private static void MoveWireLinkBetweenPins(
        XElement cp, string wireId,
        string fromDir, string fromPin,
        string toDir, string toPin)
    {
        XElement? srcPin = cp.Elements(fromDir).FirstOrDefault(e =>
            string.Equals(e.Attribute("name")?.Value, fromPin, StringComparison.OrdinalIgnoreCase));
        XElement? lnk = srcPin?.Elements("link").FirstOrDefault(l =>
            string.Equals(l.Attribute("w")?.Value, wireId, StringComparison.Ordinal));
        if (lnk == null) { return; }

        lnk.Remove();
        XElement dstPin = EnsurePin(cp, toDir, toPin);
        dstPin.Add(lnk);
    }

    private static string? GetAttrCI(XElement el, string name)
    {
        return el.Attributes().FirstOrDefault(a =>
            a.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value;
    }

    private static void SetAttrCI(XElement el, string canonicalName, string? value)
    {
        foreach (XAttribute existing in el.Attributes()
            .Where(a => a.Name.LocalName.Equals(canonicalName, StringComparison.OrdinalIgnoreCase))
            .ToList())
        {
            existing.Remove();
        }
        if (value != null)
        {
            el.SetAttributeValue(canonicalName, value);
        }
    }

    private static void EnsureDockingHatchModernAttributes(XElement dock, bool isTopPort)
    {
        string existingTags = dock.Attribute("Tags")?.Value ?? dock.Attribute("tags")?.Value ?? string.Empty;
        dock.SetAttributeValue("tags", null);
        var tagSet = new HashSet<string>(
            existingTags.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            StringComparer.OrdinalIgnoreCase);
        tagSet.Add("dock");
        tagSet.Add("light");
        dock.SetAttributeValue("Tags", string.Join(",", tagSet));

        XElement? cp = dock.Element("ConnectionPanel");
        if (cp != null)
        {
            // Critical Legacy -> Modern fix: Legacy used <input name="power">, Modern uses <output name="power">!
            XElement? legacyPowerIn = cp.Elements("input").FirstOrDefault(e =>
                string.Equals(e.Attribute("name")?.Value, "power", StringComparison.OrdinalIgnoreCase));
            XElement? modernPowerOut = cp.Elements("output").FirstOrDefault(e =>
                string.Equals(e.Attribute("name")?.Value, "power", StringComparison.OrdinalIgnoreCase));
            if (legacyPowerIn != null)
            {
                if (modernPowerOut == null)
                {
                    legacyPowerIn.Name = "output";
                }
                else
                {
                    foreach (XElement lnk in legacyPowerIn.Elements("link").ToList())
                    {
                        lnk.Remove();
                        modernPowerOut.Add(lnk);
                    }
                    legacyPowerIn.Remove();
                }
            }
            EnsurePin(cp, "input", "toggle");
            EnsurePin(cp, "input", "set_state");
            EnsurePin(cp, "output", "power");
            EnsurePin(cp, "output", "state_out");
            EnsurePin(cp, "output", "proximity_sensor");
            EnsurePin(cp, "output", "on_dock");
            EnsurePin(cp, "output", "on_undock");
        }
        _ = isTopPort;
    }

    private static void CreateAndLinkWire(
        XElement root,
        int wireId,
        string wireIdentifier,
        XElement itemA, string pinDirA, string pinNameA,
        XElement itemB, string pinDirB, string pinNameB)
    {
        TryParseRect(itemA.Attribute("rect")?.Value, out int ax, out int ay, out int aw, out int ah);
        TryParseRect(itemB.Attribute("rect")?.Value, out int bx, out int by, out int bw, out int bh);
        int x1 = ax + aw / 2;
        int y1 = ay - ah / 2;
        int x2 = bx + bw / 2;
        int y2 = by - bh / 2;
        int midX = (x1 + x2) / 2;
        int midY = (y1 + y2) / 2;

        string spriteColor = wireIdentifier switch
        {
            "redwire" => "254,23,17,255",
            "bluewire" => "51,121,173,255",
            "orangewire" => "230,130,30,255",
            _ => "200,200,200,255"
        };

        var wireEl = new XElement("Item",
            new XAttribute("name", ""),
            new XAttribute("identifier", wireIdentifier),
            new XAttribute("ID", wireId.ToString(CultureInfo.InvariantCulture)),
            new XAttribute("rect", $"{midX},{midY},42,16"),
            new XAttribute("Scale", "0.5"),
            new XAttribute("SpriteColor", spriteColor),
            new XAttribute("InventoryIconColor", spriteColor),
            new XAttribute("Tags", "wire,electricalwire,smallitem"),
            new XAttribute("SpriteDepth", "0.55"),
            new XAttribute("conditionpercentage", "100"),
            new XElement("Holdable",
                new XAttribute("CanBePicked", "True"),
                new XAttribute("Msg", "ItemMsgPickUpSelect")),
            new XElement("Wire",
                new XAttribute("Width", "0.3"),
                new XAttribute("NoAutoLock", "False"),
                new XAttribute("UseSpriteDepth", "False"),
                new XAttribute("nodes", $"{x1};{y1};{x1};{y2};{x2};{y2}")));
        root.Add(wireEl);

        XElement? cpA = itemA.Element("ConnectionPanel");
        XElement? cpB = itemB.Element("ConnectionPanel");
        if (cpA != null)
        {
            XElement pinA = EnsurePin(cpA, pinDirA, pinNameA);
            pinA.Add(new XElement("link",
                new XAttribute("w", wireId.ToString(CultureInfo.InvariantCulture)),
                new XAttribute("i", "0")));
        }
        if (cpB != null)
        {
            XElement pinB = EnsurePin(cpB, pinDirB, pinNameB);
            pinB.Add(new XElement("link",
                new XAttribute("w", wireId.ToString(CultureInfo.InvariantCulture)),
                new XAttribute("i", "1")));
        }
    }

    private static XElement EnsurePin(XElement cp, string dirTag, string pinName)
    {
        XElement? existing = cp.Elements(dirTag).FirstOrDefault(e =>
            string.Equals(e.Attribute("name")?.Value, pinName, StringComparison.OrdinalIgnoreCase));
        if (existing != null) { return existing; }
        var created = new XElement(dirTag, new XAttribute("name", pinName));
        cp.Add(created);
        return created;
    }

    private static XElement CreatePathWayPoint(XElement root, int id, int x, int y, int? ladderId, int? gapId)
    {
        var wp = new XElement("WayPoint",
            new XAttribute("ID", id.ToString(CultureInfo.InvariantCulture)),
            new XAttribute("x", x.ToString(CultureInfo.InvariantCulture)),
            new XAttribute("y", y.ToString(CultureInfo.InvariantCulture)),
            new XAttribute("spawn", "Path"),
            new XAttribute("IsDisabled", "false"),
            new XAttribute("Layer", ""));
        if (gapId.HasValue)
        {
            wp.SetAttributeValue("gap", gapId.Value.ToString(CultureInfo.InvariantCulture));
        }
        if (ladderId.HasValue)
        {
            wp.SetAttributeValue("ladders", ladderId.Value.ToString(CultureInfo.InvariantCulture));
        }
        root.Add(wp);
        return wp;
    }

    private static void LinkWayPointsBidirectional(XElement root, XElement? a, XElement? b)
    {
        _ = root;
        if (a == null || b == null) { return; }
        string? idA = a.Attribute("ID")?.Value;
        string? idB = b.Attribute("ID")?.Value;
        if (string.IsNullOrEmpty(idA) || string.IsNullOrEmpty(idB) || idA == idB) { return; }
        AddWayPointLink(a, idB);
        AddWayPointLink(b, idA);
    }

    private static void AddWayPointLink(XElement wp, string targetId)
    {
        var existingLinks = wp.Attributes()
            .Where(a => a.Name.LocalName.StartsWith("linkedto", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (existingLinks.Any(a => a.Value == targetId)) { return; }

        int nextIdx = 0;
        while (wp.Attribute($"linkedto{nextIdx}") != null)
        {
            nextIdx++;
        }
        wp.SetAttributeValue($"linkedto{nextIdx}", targetId);
    }

    private static XElement? FindById(XElement root, string elementName, int id)
    {
        string idStr = id.ToString(CultureInfo.InvariantCulture);
        return root.Elements(elementName).FirstOrDefault(e => e.Attribute("ID")?.Value == idStr);
    }

    private static int GetMaxEntityId(XElement root)
    {
        int max = 0;
        foreach (XElement el in root.Elements())
        {
            if (int.TryParse(el.Attribute("ID")?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int id) && id > max)
            {
                max = id;
            }
        }
        return max;
    }

    private static bool TryParseRect(string? rectStr, out int x, out int y, out int w, out int h)
    {
        x = y = w = h = 0;
        if (string.IsNullOrWhiteSpace(rectStr)) { return false; }
        string[] p = rectStr.Split(',');
        if (p.Length < 4) { return false; }
        return int.TryParse(p[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out x) &&
               int.TryParse(p[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out y) &&
               int.TryParse(p[2].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out w) &&
               int.TryParse(p[3].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out h);
    }

    private static void ConvertColorAttr(XElement el, string legacyAttrName, string modernAttrName)
    {
        XAttribute? attr = el.Attribute(legacyAttrName) ?? el.Attribute(modernAttrName);
        if (attr == null) { return; }
        string converted = ConvertLegacyColorString(attr.Value);
        if (!legacyAttrName.Equals(modernAttrName, StringComparison.Ordinal))
        {
            el.SetAttributeValue(legacyAttrName, null);
        }
        el.SetAttributeValue(modernAttrName, converted);
    }

    private static string ConvertLegacyColorString(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) { return "255,255,255,255"; }
        string[] parts = raw.Split(',');
        if (parts.Length < 3) { return "255,255,255,255"; }

        float[] vals = new float[4] { 1f, 1f, 1f, 1f };
        bool parsedAll = true;
        for (int i = 0; i < Math.Min(4, parts.Length); i++)
        {
            if (!float.TryParse(parts[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out vals[i]))
            {
                parsedAll = false;
                break;
            }
        }
        if (!parsedAll) { return "255,255,255,255"; }

        // Legacy stored normalized float colors in [0..1] (e.g. "1,1,1,1" or "0.8,0.9,1,0.5").
        // Modern Barotrauma stores integer byte RGBA in [0..255].
        bool isFloatRange = vals[0] <= 1.0f && vals[1] <= 1.0f && vals[2] <= 1.0f && vals[3] <= 1.0f;
        if (isFloatRange)
        {
            int r = Math.Clamp((int)Math.Round(vals[0] * 255f), 0, 255);
            int g = Math.Clamp((int)Math.Round(vals[1] * 255f), 0, 255);
            int b = Math.Clamp((int)Math.Round(vals[2] * 255f), 0, 255);
            int a = Math.Clamp((int)Math.Round(vals[3] * 255f), 0, 255);
            return $"{r},{g},{b},{a}";
        }

        return $"{(int)Math.Clamp(vals[0], 0, 255)},{(int)Math.Clamp(vals[1], 0, 255)},{(int)Math.Clamp(vals[2], 0, 255)},{(int)Math.Clamp(vals[3], 0, 255)}";
    }

    // Fixed furniture with no PhysicsBody in either edition. Preserve its historical interaction
    // rectangle; the client fits the stock item's visual and emissive layers to the same bounds.
    private static Dictionary<string, (int W, int H)> LoadHistoricalFurniture(string content)
    {
        var result = new Dictionary<string, (int W, int H)>(StringComparer.OrdinalIgnoreCase);
        foreach (string file in new[] { "Containers/containers.xml", "Fabricators/fabricators.xml", "Engine/engine.xml", "OxygenGenerator/oxygengenerator.xml" })
        {
            foreach (XElement item in XDocument.Load(Path.Combine(content, "Items", file)).Root!.Elements())
            {
                string name = (string?)item.Attribute("name") ?? "";
                if (name is not ("Steel Cabinet" or "Medicine Cabinet" or "Toxic Cabinet" or
                    "Fabricator" or "Medical Fabricator" or "Deconstructor" or
                    "Navigation Terminal" or "Sonar Monitor" or "Oxygen Generator")) { continue; }
                string? rect = (string?)item.Element("Sprite")?.Attribute("sourcerect");
                if (!TryParseRect(rect, out _, out _, out int width, out int height) || width <= 0 || height <= 0)
                { throw new InvalidDataException($"Missing Legacy sprite bounds for {name}."); }
                result.Add(name, (width, height));
            }
        }
        if (result.Count != 9) { throw new InvalidDataException("Incomplete Legacy furniture source."); }
        return result;
    }

    private static Dictionary<string, (int W, int H)> LoadModernItemDefaultSizes(string modernContentDir)
    {
        var map = new Dictionary<string, (int W, int H)>(StringComparer.OrdinalIgnoreCase);
        string itemsDir = Path.Combine(modernContentDir, "Items");
        if (!Directory.Exists(itemsDir)) { return map; }

        foreach (string xmlFile in Directory.EnumerateFiles(itemsDir, "*.xml", SearchOption.AllDirectories))
        {
            try
            {
                XDocument doc = XDocument.Load(xmlFile);
                foreach (XElement el in doc.Descendants())
                {
                    string? id = el.Attribute("identifier")?.Value;
                    if (string.IsNullOrWhiteSpace(id) || map.ContainsKey(id)) { continue; }
                    XElement? sprite = el.Elements().FirstOrDefault(c => c.Name.LocalName.Equals("Sprite", StringComparison.OrdinalIgnoreCase));
                    string? sr = sprite?.Attribute("sourcerect")?.Value;
                    if (string.IsNullOrEmpty(sr)) { continue; }
                    string[] parts = sr.Split(',');
                    if (parts.Length >= 4 &&
                        float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float sw) &&
                        float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float sh))
                    {
                        float scale = 0.5f;
                        if (float.TryParse(el.Attribute("scale")?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsedScale))
                        {
                            scale = parsedScale;
                        }
                        map[id] = (Math.Max(8, (int)Math.Round(sw * scale)), Math.Max(8, (int)Math.Round(sh * scale)));
                    }
                }
            }
            catch { }
        }
        return map;
    }

    private static XDocument ReadGzipXml(string path)
    {
        using var fs = File.OpenRead(path);
        using var gz = new GZipStream(fs, CompressionMode.Decompress);
        using var sr = new StreamReader(gz, Encoding.UTF8);
        return XDocument.Load(sr);
    }

    private static void WriteGzipXml(string path, XDocument doc)
    {
        using var fs = File.Create(path);
        using var gz = new GZipStream(fs, CompressionLevel.Optimal);
        using var sw = new StreamWriter(gz, new UTF8Encoding(false));
        doc.Save(sw);
    }
}
