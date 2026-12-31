using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace LegacyAssetPipeline;

internal sealed class TextureQualityCatalog
{
    internal record Cell(string Id, string Atlas, Rectangle Rect, float Scale, bool Protected, bool Tile, string Tag);
    internal readonly Dictionary<string,List<Cell>> BySheet=new(StringComparer.OrdinalIgnoreCase);
    internal static string Attr(XElement e,string key) =>
        e.Attributes().FirstOrDefault(a=>a.Name.LocalName.Equals(key,StringComparison.OrdinalIgnoreCase))?.Value.Trim() ?? "";
    private static float Scalar(string text,float fallback) =>
        float.TryParse(text.Split(',')[0],NumberStyles.Float,CultureInfo.InvariantCulture,out float v) && v>0 ? v : fallback;
    internal static string Key(string value)=>new string(value.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
    internal static bool IsControl(string value)
    {
        string p=value.ToLowerInvariant();
        return new[]{"normalmap","_normal","_n.png","specular","distortion","mask","damageoverlay","walldamage","bump","light","glow","emiss","stencil","alpha","gradient","shader","shadow","icon","label","_ui","/ui/","navui","signalgraph","hud","schematic","meter","gauge","particle","decalmap","sonar","ping","radar","indicator","mapatlas","waterfall","wire.png","wire2.png","event_pic","portrait","headgear","human/","explosionatlas","machineinterface","wearabledamage","spritesheetindex","letter","maphud","signassets","branchtexture"}.Any(p.Contains)
            || p.StartsWith("ui/") || p.StartsWith("lights/");
    }
    private static readonly HashSet<string> Tags=new(StringComparer.OrdinalIgnoreCase)
    {"sprite","deformablesprite","backgroundsprite","decorativesprite","brokensprite","containedsprite","barrelsprite","railsprite","wall","background","backgroundwall","basesprite"};
    internal TextureQualityCatalog(string root,bool original)
    {
        var files=new List<(string Path,string Type)>();
        if (original)
        {
            foreach (string folder in new[]{"Items","Characters","Map"})
            foreach (string file in Directory.GetFiles(Path.Combine(root,folder),"*.xml",SearchOption.AllDirectories))
            { files.Add((file,folder)); }
        }
        else
        {
            var vanilla=XDocument.Load(Path.Combine(root,"ContentPackages","Vanilla.xml")).Root!;
            foreach (var e in vanilla.Elements())
            {
                string type=e.Name.LocalName;
                if (!(type is "Item" or "Structure" or "LevelObjectPrefabs" or "LevelGenerationParameters" or "Character")) { continue; }
                string rel=Attr(e,"file");
                if (!rel.StartsWith("Content/",StringComparison.OrdinalIgnoreCase)) { continue; }
                string file=Path.Combine(root,rel.Substring(8));
                if (!File.Exists(file)) { continue; }
                files.Add((file,type));
                string dir=Path.Combine(Path.GetDirectoryName(file)!,"Ragdolls");
                if (type=="Character" && Directory.Exists(dir))
                { files.AddRange(Directory.GetFiles(dir,"*.xml").Select(p=>(p,"Ragdoll"))); }
            }
        }
        var humanRects=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        string human=Path.Combine(root,"Characters/Human/Ragdolls/HumanDefaultRagdoll.xml");
        if(!original && File.Exists(human))
        {
            foreach(var limb in XDocument.Load(human).Root!.Elements().Where(e=>e.Name.LocalName.Equals("limb",StringComparison.OrdinalIgnoreCase)))
            {
                var image=limb.Elements().FirstOrDefault(n=>n.Name.LocalName.Equals("sprite",StringComparison.OrdinalIgnoreCase));
                if(image!=null){humanRects[Attr(limb,"type")]=Attr(image,"sourcerect");}
            }
        }
        // A variant may change the texture attribute and inherit the parent's source rectangle.
        // Resolve only the unambiguous single world sprite on the same atlas. Other usages stay protected.
        var itemBases = files.Where(f => f.Type == "Item")
            .SelectMany(f => XDocument.Load(f.Path).Root!.Elements())
            .GroupBy(e => Attr(e,"identifier"), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Key.Length > 0 && g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.Single(), StringComparer.OrdinalIgnoreCase);
        var dims=new Dictionary<string,Size>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files.Distinct().OrderBy(f=>f.Path,StringComparer.OrdinalIgnoreCase))
        {
            var doc=XDocument.Load(file.Path).Root!;
            bool rag=doc.Name.LocalName.Equals("ragdoll",StringComparison.OrdinalIgnoreCase);
            foreach (var n in doc.Descendants())
            {
                string tag=n.Name.LocalName.ToLowerInvariant();
                string path=Attr(n,"texture");
                if (rag && path.Length==0 && (tag=="deformablesprite" || tag=="sprite")) { path=Attr(doc,"texture"); }
                if (!path.EndsWith(".png",StringComparison.OrdinalIgnoreCase) || path.Contains('%') || path.Contains('[')) { continue; }
                string full=Path.GetFullPath(path.StartsWith("Content/",StringComparison.OrdinalIgnoreCase)
                    ? Path.Combine(root,path.Substring(8)) : Path.Combine(Path.GetDirectoryName(file.Path)!,path));
                string sheet=Path.GetRelativePath(root,full).Replace('\\','/');
                if (sheet.StartsWith("..") || !File.Exists(full)) { continue; }
                if (!dims.TryGetValue(sheet,out var size))
                {
                    using var stream=File.OpenRead(full);
                    var header=new byte[24]; stream.ReadExactly(header);
                    size=new Size(System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(16)),
                        System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(20)));
                    dims[sheet]=size;
                }
                var entity=n.Ancestors().FirstOrDefault(a=>a.Parent==doc) ?? doc;
                string id=Attr(entity,"identifier");
                if (id.Length==0) { id=Attr(entity,"name"); }
                if (id.Length==0) { id=entity.Name.LocalName; }
                float scale=Scalar(Attr(entity,"scale"),1f);
                if (file.Type=="LevelGenerationParameters" && tag=="wall")
                {
                    // CaveGenerator maps one repeat to WallTextureSize world units.
                    scale=Scalar(Attr(entity,"walltexturesize"),2048f)/size.Width;
                }
                if (file.Type=="Structure" || (original && file.Type=="Map"))
                { scale*=Scalar(Attr(entity,"texturescale"),1); }
                var limb=n.Ancestors().FirstOrDefault(e=>e.Name.LocalName.Equals("limb",StringComparison.OrdinalIgnoreCase));
                if (limb!=null)
                {
                    id=Path.GetFileNameWithoutExtension(file.Path)+"-"+Attr(limb,"id");
                    var model=limb.Parent!;
                    scale=Scalar(Attr(model,"limbscale"),1)*Scalar(Attr(model,"texturescale"),1)*Scalar(Attr(limb,"scale"),1);
                }
                bool safe=Tags.Contains(tag) && !n.AncestorsAndSelf().Any(a=>!a.Name.LocalName.EndsWith("Parameters",StringComparison.OrdinalIgnoreCase) && IsControl(a.Name.LocalName) ||
                    a.Name.LocalName.Contains("StatusEffect",StringComparison.OrdinalIgnoreCase));
                string raw=Attr(n,"sourcerect");
                if (raw.Length == 0 && file.Type == "Item" && tag == "sprite" && n.Parent == entity &&
                    entity.Elements().Count(e => e.Name.LocalName.Equals("sprite",StringComparison.OrdinalIgnoreCase)) == 1 &&
                    itemBases.TryGetValue(Attr(entity,"variantof"), out var parent))
                {
                    var candidates = parent.Elements().Where(e => e.Name.LocalName.Equals("sprite",StringComparison.OrdinalIgnoreCase)).ToArray();
                    if (candidates.Length == 1 && path.StartsWith("Content/",StringComparison.OrdinalIgnoreCase) &&
                        path.Equals(Attr(candidates[0],"texture"),StringComparison.OrdinalIgnoreCase))
                    {
                        raw = Attr(candidates[0],"sourcerect");
                        if (Attr(entity,"scale").Length==0) { scale=Scalar(Attr(parent,"scale"),1); }
                    }
                }
                if (tag=="backgroundsprite" && raw.Length==0)
                { var main=entity.Elements().FirstOrDefault(e=>e.Name.LocalName.Equals("sprite",StringComparison.OrdinalIgnoreCase)); if(main!=null){raw=Attr(main,"sourcerect");} }
                if(raw.Length==0 && Attr(n,"inheritsourcerect").Equals("true",StringComparison.OrdinalIgnoreCase)
                    && humanRects.TryGetValue(Attr(n,"limb"),out string? inherited)){raw=inherited;}
                // A missing crop can denote an implicit character limb or a UI sprite sheet.
                // Only a dedicated terrain tile has an audited whole-image wrap contract.
                if(raw.Length==0 && tag!="wall"){safe=false;}
                var rect=new Rectangle(Point.Empty,size);
                if (raw.Length>0)
                {
                    var v=raw.Split(',');
                    if (v.Length!=4 || !int.TryParse(v[0],out int x)||!int.TryParse(v[1],out int y)||!int.TryParse(v[2],out int w)||!int.TryParse(v[3],out int h)) { continue; }
                    rect=new Rectangle(x,y,w,h);
                }
                if (Attr(n,"sheetindex").Length>0 || Attr(n,"sheetSize").Length>0) { safe=false; }
                // Root-level texture attributes supply child crops, not an independent sprite.
                if (raw.Length==0 && !Tags.Contains(tag) && n.HasElements && !IsControl(tag)) { continue; }
                bool tiled=tag=="wall" || Attr(entity,"resizehorizontal")=="true" || Attr(entity,"resizevertical")=="true";
                if (!BySheet.TryGetValue(sheet,out var list)) { list=new(); BySheet[sheet]=list; }
                list.Add(new Cell(Key(id),sheet,rect,scale,!safe,tiled,tag));
            }
        }
    }

    internal static string Family(string sheet,string id)
    {
        string s=sheet.ToLowerInvariant();
        if(new[]{"chair","sofa","bunk","hospitalbed","prisonbed","diningtable","workbench"}.Any(id.Contains) || s.Contains("/furniture/")) {return "furniture";}
        if (s.StartsWith("characters/")) { return "creature"; }
        if (s.Contains("biomes/")) { return "biome"; }
        if (s.Contains("ruin") || s.Contains("/alien")) { return "ruin"; }
        if (s.Contains("wreck")) { return "wreck"; }
        if (s.Contains("outpost") || s.Contains("opbg")) { return "outpost"; }
        if (s.StartsWith("map/")) { return "structure"; }
        if (s.Contains("diving") || s.Contains("jobgear")) { return "suit"; }
        if (s.Contains("weapon") || s.Contains("turret")) { return "weapon"; }
        if (s.Contains("tool")) { return "tool"; }
        if (s.Contains("container") || s.Contains("locker") || s.Contains("furniture")) { return "container"; }
        if (s.Contains("/command/")) { return "console"; }
        return "machine";
    }
}
