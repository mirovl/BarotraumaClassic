using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace LegacyAssetPipeline;

internal static partial class Program
{
    // Reproduce the two offline atlas transforms (photo -> cell; wearable -> slot).
    // Only geometry goes into this file. Runtime keeps the original texture and UVs.
    private static void WriteWearableAlignment(string legacy, string output)
    {
        var root = new XElement("WornHeadgear");
        foreach (var (sex, prefix) in new[] { ("male", ""), ("female", "f") })
        {
            for (int i = 0; i < 8; i++)
            {
                string file = Path.Combine(legacy, "Characters", "Human", $"{prefix}head{i+1}.png");
                if (!File.Exists(file)) { file = file.Replace(".png", "[black].png"); }
                using var raw = new Bitmap(file);
                using var face = PrepareCleanDecontaminatedHeadSource(raw);
                var tight = FindTightAlphaBoundsInRegion(face, new Rectangle(0,0,face.Width,face.Height), 14);
                float zoom = Math.Min(90f / tight.Width, 102f / tight.Height);
                // Legacy human.xml places the pivot halfway into the 1,1,37,38 source rect.
                float x = 63f - tight.Width * zoom / 2 + (19.5f-tight.X)*zoom;
                float y = 114f - tight.Height * zoom + (20f-tight.Y)*zoom;
                root.Add(new XElement("Head", new XAttribute("sex",sex), new XAttribute("index",i),
                    new XAttribute("scale",zoom), new XAttribute("x",x-64), new XAttribute("y",y-64)));
            }
        }

        void Add(string itemFile, string name, bool trim, params Rectangle[] slots)
        {
            string path=Path.Combine(legacy,"Items",itemFile);
            XElement item=XDocument.Load(path).Root!.Elements().Single(x=>(string?)x.Attribute("name")==name);
            var sprite=item.Elements().Single(x=>x.Name.LocalName=="Wearable").Elements()
                .Single(x=>x.Name.LocalName=="sprite" && (string?)x.Attribute("limb")=="Head");
            using var image=new Bitmap(Path.Combine(Path.GetDirectoryName(path)!, (string)sprite.Attribute("texture")!));
            Rectangle imageRect=new(0,0,image.Width,image.Height);
            var crop=imageRect;
            if ((string?)sprite.Attribute("sourcerect") is string rect)
            {
                int[] r=rect.Split(',').Select(int.Parse).ToArray();
                crop=new(r[0],r[1],r[2],r[3]);
            }
            Rectangle packed=trim ? FindTightAlphaBoundsInRegion(image,imageRect,12) : name=="Diving Mask" ? imageRect : crop;
            float[] origin=((string?)sprite.Attribute("origin") ?? "0.5,0.5").Split(',')
                .Select(x=>float.Parse(x,System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            foreach (var slot in slots)
            {
                float fit=Math.Min((float)slot.Width/packed.Width,(float)slot.Height/packed.Height);
                int w=(int)Math.Round(fit*packed.Width), h=(int)Math.Round(fit*packed.Height);
                float x=(slot.Width-w)/2+(crop.X+crop.Width*origin[0]-packed.X)*w/packed.Width;
                float y=(slot.Height-h)/2+(crop.Y+crop.Height*origin[1]-packed.Y)*h/packed.Height;
                root.Add(new XElement("Gear",new XAttribute("legacy",name),new XAttribute("rect",$"{slot.X},{slot.Y},{slot.Width},{slot.Height}"),
                    new XAttribute("x",x),new XAttribute("y",y),new XAttribute("scale",fit)));
            }
        }
        Add("Jobgear/securitygear.xml","Ballistic Helmet",false,new Rectangle(7,215,85,68),new Rectangle(112,213,82,94));
        Add("Jobgear/captaingear.xml","Captain's Cap",true,new Rectangle(12,130,89,50),new Rectangle(114,129,83,48),new Rectangle(212,119,90,53));
        Add("Jobgear/doctorgear.xml","Health Scanner HUD",false,new Rectangle(115,349,75,26));
        Add("Jobgear/misc.xml","Clown Mask",true,new Rectangle(414,318,89,71));
        Add("Jobgear/misc.xml","Headset",true,new Rectangle(26,317,51,64));
        Add("Diving/divinggear.xml","Diving Mask",false,new Rectangle(226,326,69,68));
        new XDocument(root).Save(Path.Combine(output,"worn_headgear.xml"));
    }
}
