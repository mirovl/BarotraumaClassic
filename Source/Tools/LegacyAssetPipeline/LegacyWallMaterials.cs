using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Xml.Linq;

namespace LegacyAssetPipeline;

// Coordinates belong to stock StructurePrefab XML. Never change a prefab to fit a donor.
internal static class LegacyWallMaterials
{
    internal const string HistoricSheet = "Map/testroom.png";
    internal static string Target(string path) => "WorldAdapted/" +
        (path == HistoricSheet ? "Map/LegacyWallSections.png" : path);

    internal static readonly HashSet<string> Sheets = new(StringComparer.OrdinalIgnoreCase)
    {
        HistoricSheet, "Map/backgroundwalls1.png", "Map/backgroundwalls2.png", "Map/backgroundwalls3.png",
        "Map/ExteriorWallsA.png", "Map/ExteriorWallsABack.png", "Map/LargeInsideWalls.png", "Map/ShuttleWalls.png",
        "Map/MiscStructures.png", "Map/MiscStructures2.png", "Map/OutpostWall_A.png", "Map/OutpostExterior01.png",
        "Map/OpbgMaintenanceBay.png", "Map/OpbgShop.png", "Map/Outposts/Art/GenericWalls.png",
        "Map/Outposts/Art/GenericWalls2.png", "Map/Outposts/Art/ResearchBackgroundWalls.png",
        "Map/Outposts/Art/TunnelWalls.png", "Items/Shipwrecks/Wall_C_wrecked.png",
        "Items/Shipwrecks/ExteriorWallsAWrecked.png", "Items/Shipwrecks/ShuttleWallsWrecked.png",
        "Items/Shipwrecks/ShuttleWallsWrecked2.png", "Items/Shipwrecks/BackgroundStructuresWrecked.png"
    };

    internal record Slot(string Id, string Layer, string Atlas, Rectangle Rect, bool TileX, bool TileY);
    internal record Material(Slot Slot, Slot Donor, bool Exact, bool Panel, bool Wreck);
    internal static bool UsesAtlasLayers(string donor, string id) =>
        donor.Equals(HistoricSheet, StringComparison.OrdinalIgnoreCase) || IsOriginalStructure(id.ToLowerInvariant());

    private static bool IsOriginalStructure(string id) =>
        id is "pipesbackground" or "slopeforward" or "slopeback" or "stairsleft" or "stairsright";

    private static string Attr(XElement e, string key) =>
        e.Attributes().FirstOrDefault(a => a.Name.LocalName.Equals(key, StringComparison.OrdinalIgnoreCase))?.Value.Trim() ?? "";

    private static IEnumerable<Slot> Slots(string file)
    {
        foreach (var e in XDocument.Load(file).Root!.Elements())
        {
            string id = Attr(e, "identifier");
            if (id.Length == 0) { id = e.Name.LocalName; }
            var front = e.Elements().FirstOrDefault(n => n.Name.LocalName.Equals("sprite", StringComparison.OrdinalIgnoreCase));
            if (front == null) { continue; }
            foreach (var n in e.Elements())
            {
                string layer = n.Name.LocalName.ToLowerInvariant();
                if (layer != "sprite" && layer != "backgroundsprite") { continue; }
                string atlas = Attr(n, "texture").Replace('\\','/');
                if (!atlas.StartsWith("Content/", StringComparison.OrdinalIgnoreCase)) { continue; }
                string crop = Attr(n, "sourcerect");
                if (layer == "backgroundsprite" && crop.Length == 0) { crop = Attr(front, "sourcerect"); }
                if (crop.Length == 0) { continue; }
                int[] v = crop.Split(',').Select(int.Parse).ToArray();
                yield return new Slot(id.ToLowerInvariant(), layer, atlas.Substring(8), new Rectangle(v[0],v[1],v[2],v[3]),
                    Attr(e,"resizehorizontal").Equals("true",StringComparison.OrdinalIgnoreCase),
                    Attr(e,"resizevertical").Equals("true",StringComparison.OrdinalIgnoreCase));
            }
        }
    }

    private static string PanelDonor(string id)
    {
        if (id.Contains("airlock") || id.Contains("maintenance") || id.Contains("shop") ||
            id.StartsWith("ff_wall_d") || id is "metal_wall_3" or "metal_wall_7" or "opbg_generic4") { return "bgorangepanels"; }
        if (id.Contains("research") || id.Contains("office") || id.Contains("dorm") ||
            id.StartsWith("ff_wall_c") || id is "metal_wall_2" or "metal_wall_5" or "opbg_generic2") { return "cleanbgwall"; }
        if (id.Contains("tunnel") || id.Contains("barracks") || id.StartsWith("ff_wall_g") ||
            id is "metal_wall_1" or "metal_wall_6" or "ff_wall_b" or "opbg_generic3") { return "roughbgwall"; }
        return "bgpanels";
    }

    internal static List<Material> Plan(string legacy, string modern)
    {
        var originals = Slots(Path.Combine(legacy,"Map","StructurePrefabs.xml")).ToLookup(s => (s.Id,s.Layer));
        var package = XDocument.Load(Path.Combine(modern,"ContentPackages","Vanilla.xml"));
        var result = new List<Material>();
        foreach (var file in package.Root!.Elements().Where(e => e.Name.LocalName.Equals("Structure",StringComparison.OrdinalIgnoreCase)))
        foreach (var slot in Slots(Path.Combine(modern, Attr(file,"file").Substring(8))))
        {
            if (!Sheets.Contains(slot.Atlas)) { continue; }
            string id = slot.Id;
            bool wreck = slot.Atlas.StartsWith("Items/Shipwrecks/",StringComparison.OrdinalIgnoreCase);
            string baseId = id.Replace("_wrecked","").Replace("wrecked2","").Replace("wrecked","");
            string atlas = Path.GetFileNameWithoutExtension(slot.Atlas).ToLowerInvariant();
            string layer = "sprite";
            string? donor = null;
            bool exact = false;
            bool panel = false;
            if (slot.Atlas == HistoricSheet)
            {
                donor = id;
                layer = slot.Layer;
                exact = true;
            }
            else if (IsOriginalStructure(baseId))
            {
                donor = baseId;
                exact = !wreck;
            }
            else if (atlas is "miscstructures" or "miscstructures2")
            {
                if (id is "stairsleft2" or "stairsleft3") { donor = "stairsleft"; }
            }
            else if (baseId.StartsWith("ff_wall_") || baseId == "bwbc" || baseId.StartsWith("metal_wall_") ||
                     (id.StartsWith("opbg") && !id.Contains("rock") && !id.Contains("jail")) || id == "medbaywall1")
            {
                donor = PanelDonor(baseId);
                panel = true;
            }
            else if (baseId.StartsWith("shella") || baseId.StartsWith("sshella") ||
                     id.StartsWith("outpostwall") || atlas is "largeinsidewalls" or "wall_c_wrecked")
            {
                // Both stock shuttle layers can point to the very same pixels. Keep their XML tint and depth.
                // Wreck backs sample the intact back sheet with slightly different crops. Compose it only once.
                if (atlas == "exteriorwallsaback" && id.Contains("wrecked")) { continue; }
                if (id.Contains("glass") || id.Contains("lights")) { continue; }
                donor = "topwallheavy";
                if (atlas == "exteriorwallsaback") { layer = "backgroundsprite"; }
            }
            if (donor == null) { continue; }
            var sources = originals[(donor,layer)];
            if (!sources.Any() && slot.Atlas == HistoricSheet) { continue; } // modern-only holders
            var source = sources.OrderByDescending(s => s.Rect == slot.Rect).First();
            result.Add(new Material(slot,source,exact,panel,wreck));
        }
        foreach (var sheet in Sheets)
        {
            if (!result.Any(m => m.Slot.Atlas.Equals(sheet,StringComparison.OrdinalIgnoreCase)))
            { throw new InvalidDataException("No stock structure uses " + sheet); }
        }
        return result;
    }

    // Work in straight-alpha BGRA. Do not premultiply transparent edges on a round trip through Graphics.
    internal sealed class Pixels
    {
        public readonly int Width, Height;
        public readonly byte[] Data;
        public Pixels(Bitmap image)
        {
            Width = image.Width;
            Height = image.Height;
            Data = new byte[checked(Width * Height * 4)];
            Transfer(image, false);
        }
        public void Transfer(Bitmap image, bool write)
        {
            var bits = image.LockBits(new Rectangle(0,0,Width,Height),
                write ? ImageLockMode.WriteOnly : ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int y=0; y<Height; y++)
                {
                    var ptr = IntPtr.Add(bits.Scan0,y*bits.Stride);
                    if (write) { Marshal.Copy(Data,y*Width*4,ptr,Width*4); }
                    else { Marshal.Copy(ptr,Data,y*Width*4,Width*4); }
                }
            }
            finally { image.UnlockBits(bits); }
        }
        public static Pixels Read(string path) { using var image = new Bitmap(path); return new Pixels(image); }
        public int At(int x,int y) => 4*(y*Width+x);
    }

    // Integer texel addressing at native scale. Partial repeats fold at the centre, so a repeating
    // stock slot meets its neighbour at consecutive (or identical) donor texels, even when flipped.
    private static int Tile(int pos,int extent,int size)
    {
        int whole = extent / size * size;
        if (pos < whole) { return pos % size; }
        return Math.Min(pos-whole,extent-1-pos);
    }

    private static void Paint(Material m, Pixels modern, Pixels output, Pixels original, bool[] assigned)
    {
        // Some shipped crops extend one texel past a sheet. The engine retains the logical crop.
        Rectangle r = Rectangle.Intersect(m.Slot.Rect, new Rectangle(0,0,modern.Width,modern.Height));
        Rectangle d = Rectangle.Intersect(m.Donor.Rect, new Rectangle(0,0,original.Width,original.Height));
        if (r.IsEmpty || d.IsEmpty) { throw new InvalidDataException(m.ToString()); }
        bool vertical = r.Height > r.Width;
        bool sameCoordinates = m.Slot.Atlas == HistoricSheet && d.Contains(r);
        bool frame = !m.Panel && !m.Exact && m.Donor.Id == "topwallheavy";
        for (int along=0; along<(vertical ? r.Height : r.Width); along++)
        {
            int length = vertical ? r.Width : r.Height;
            int first = 0, last = length-1;
            int AtCross(int cross) => vertical ? modern.At(r.X+cross,r.Y+along) : modern.At(r.X+along,r.Y+cross);
            if (frame)
            {
                while (first<last && modern.Data[AtCross(first)+3]<128) { first++; }
                while (last>first && modern.Data[AtCross(last)+3]<128) { last--; }
            }
            for (int cross=0; cross<length; cross++)
            {
                int x = vertical ? cross : along, y = vertical ? along : cross;
                int dest = modern.At(r.X+x,r.Y+y);
                if (assigned[dest/4]) { continue; }
                assigned[dest/4] = true;
                int alpha = modern.Data[dest+3];
                // Reset the selected texel from the stock sheet even when the donor is transparent.
                // This makes a scoped regeneration independent of previously generated material.
                Buffer.BlockCopy(modern.Data,dest,output.Data,dest,4);
                if (alpha == 0) { continue; }
                int sx,sy;
                if (sameCoordinates) { sx=r.X+x-d.X; sy=r.Y+y-d.Y; }
                else if (m.Exact)
                {
                    sx=Math.Clamp(x+(d.Width-r.Width)/2,0,d.Width-1);
                    sy=Math.Clamp(y+(d.Height-r.Height)/2,0,d.Height-1);
                }
                else if (frame)
                {
                    sx=Tile(along,vertical?r.Height:r.Width,d.Width);
                    sy=Math.Clamp(cross-first+(d.Height-Math.Max(1,last-first+1))/2,0,d.Height-1);
                }
                else { sx=Tile(x,r.Width,d.Width); sy=Tile(y,r.Height,d.Height); }
                int src=original.At(d.X+sx,d.Y+sy);
                int sourceAlpha=original.Data[src+3];
                // Keep glazing, holes and anti-aliased edges from vanilla. Only composite where steel exists.
                if (sourceAlpha<32 || (!m.Exact && alpha<224)) { continue; }
                float donorWeight = m.Exact ? 1f : m.Panel ? 0.79f : 0.70f;
                int blue=modern.Data[dest], green=modern.Data[dest+1], red=modern.Data[dest+2];
                if (m.Wreck) { donorWeight *= red>blue+16 ? 0.25f : 0.68f; }
                else if (!m.Exact && Math.Max(red,Math.Max(green,blue))-Math.Min(red,Math.Min(green,blue))>48)
                { donorWeight *= 0.52f; } // preserve stripes, service markers and painted outpost detailing
                donorWeight *= sourceAlpha/255f;
                float light = m.Exact ? 1f : Math.Clamp(0.55f+(red*0.30f+green*0.59f+blue*0.11f)/160f,0.55f,1.30f);
                for (int c=0;c<3;c++)
                {
                    float sample = original.Data[src+c]*light;
                    output.Data[dest+c]=(byte)Math.Clamp((int)MathF.Round(modern.Data[dest+c]*(1-donorWeight)+sample*donorWeight),0,255);
                }
            }
        }
    }

    // Join opposite edges only on resizable metal panels. Keep painted transitions, rust and
    // cutouts whenever the stock edges disagree. Do not edit pixels shared with another crop.
    private static void JoinPanelEdges(Material material, Pixels stock, Pixels output, bool[] shared, bool horizontal)
    {
        if (!material.Panel || !(horizontal ? material.Slot.TileX : material.Slot.TileY)) { return; }
        var r=Rectangle.Intersect(material.Slot.Rect,new Rectangle(0,0,stock.Width,stock.Height));
        int length=horizontal?r.Width:r.Height;
        int band=Math.Min(4,length/2);
        for (int line=0;line<(horizontal?r.Height:r.Width);line++)
        for (int delta=0;delta<band;delta++)
        {
            int a=horizontal?stock.At(r.Left+delta,r.Top+line):stock.At(r.Left+line,r.Top+delta);
            int b=horizontal?stock.At(r.Right-1-delta,r.Top+line):stock.At(r.Left+line,r.Bottom-1-delta);
            if (shared[a/4] || shared[b/4] || stock.Data[a+3]!=255 || stock.Data[b+3]!=255) { continue; }
            int stockGap=0;
            for (int c=0;c<3;c++) { stockGap=Math.Max(stockGap,Math.Abs(stock.Data[a+c]-stock.Data[b+c])); }
            if (stockGap>32) { continue; }
            for (int c=0;c<3;c++)
            {
                int left=output.Data[a+c], right=output.Data[b+c], middle=(left+right+1)/2;
                output.Data[a+c]=(byte)((left*delta+middle*(band-delta))/band);
                output.Data[b+c]=(byte)((right*delta+middle*(band-delta))/band);
            }
        }
    }

    internal static List<Material> Generate(string legacy, string modern, string outputRoot)
    {
        var plan=Plan(legacy,modern);
        var donors=plan.Select(m=>m.Donor.Atlas).Distinct().ToDictionary(p=>p,p=>Pixels.Read(Path.Combine(legacy,p)));
        foreach (var group in plan.GroupBy(m=>m.Slot.Atlas).OrderBy(g=>g.Key==HistoricSheet))
        {
            var vanilla=Pixels.Read(Path.Combine(modern,group.Key));
            string target=Path.Combine(outputRoot,Target(group.Key));
            var output=Pixels.Read(group.Key==HistoricSheet ? Path.Combine(modern,group.Key) : target);
            if (output.Width!=vanilla.Width || output.Height!=vanilla.Height) { throw new InvalidDataException(target); }
            var unique=group.DistinctBy(m=>m.Slot.Rect)
                .OrderByDescending(m=>m.Slot.Rect.Width*m.Slot.Rect.Height)
                .ThenBy(m=>m.Slot.Rect.Y).ThenBy(m=>m.Slot.Rect.X).ToArray();
            var assigned=new bool[output.Width*output.Height];
            var sharedPixels=new bool[assigned.Length];
            var bounds=new Rectangle(0,0,output.Width,output.Height);
            // Stock fins are sub-crops of a larger shell. Sample the larger shape once. At the
            // intersection of incompatible donors retain stock texels usable by both consumers.
            for (int i=0;i<unique.Length;i++)
            for (int j=i+1;j<unique.Length;j++)
            {
                var a=unique[i]; var b=unique[j];
                bool sameDonor=a.Donor.Atlas==b.Donor.Atlas && a.Donor.Rect==b.Donor.Rect;
                var overlap=Rectangle.Intersect(bounds,Rectangle.Intersect(a.Slot.Rect,b.Slot.Rect));
                for (int y=overlap.Top;y<overlap.Bottom;y++)
                for (int x=overlap.Left;x<overlap.Right;x++)
                {
                    int offset=vanilla.At(x,y);
                    sharedPixels[offset/4]=true;
                    if (sameDonor) { continue; }
                    Array.Copy(vanilla.Data,offset,output.Data,offset,4);
                    assigned[offset/4]=true;
                }
            }
            foreach (var shared in group.GroupBy(m=>m.Slot.Rect))
            {
                // Mirrored prefabs and tinted backs can legitimately share one physical slot.
                var slot=shared.First();
                if (shared.Any(m=>m.Donor.Atlas!=slot.Donor.Atlas || m.Donor.Rect!=slot.Donor.Rect ||
                    m.Panel!=slot.Panel || m.Exact!=slot.Exact || m.Wreck!=slot.Wreck))
                { throw new InvalidDataException("Conflicting materials for "+slot.Slot); }
            }
            foreach (var material in unique)
            { Paint(material,vanilla,output,donors[material.Donor.Atlas],assigned); }
            foreach (var material in unique)
            {
                JoinPanelEdges(material,vanilla,output,sharedPixels,true);
                JoinPanelEdges(material,vanilla,output,sharedPixels,false);
            }
            using var image=new Bitmap(output.Width,output.Height,PixelFormat.Format32bppArgb);
            output.Transfer(image,true);
            image.Save(target,ImageFormat.Png);
        }
        return plan;
    }
}
