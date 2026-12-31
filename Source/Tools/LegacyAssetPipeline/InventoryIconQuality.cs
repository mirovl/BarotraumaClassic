using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;
using Pixels=LegacyAssetPipeline.LegacyWallMaterials.Pixels;

namespace LegacyAssetPipeline;

// A dedicated material for the item picture in a slot. No world texture or ItemPrefab is rewritten.
internal sealed class InventoryIconQuality
{
    internal const int PageSize=1024, Guard=4;
    private readonly string modern, legacy, output;
    private sealed record Usage(string Id,string Source,Rectangle Rect,bool Fallback,string Family);
    private readonly Dictionary<string,List<Usage>> uses=new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<(string,Rectangle)> protectedCells=new(), worldModern=new();
    private readonly HashSet<string> inspectedInlays=new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string,Size> dimensions=new(StringComparer.OrdinalIgnoreCase);
    private static string Attr(XElement e,string k)=>TextureQualityCatalog.Attr(e,k);
    private static string Root(string legacyOut)=>Path.Combine(Path.GetDirectoryName(legacyOut)!,"IconQuality");
    internal InventoryIconQuality(string modern,string legacy,string output)
    {
        this.modern=modern;this.legacy=legacy;this.output=output;
        var manifest=XDocument.Load(Path.Combine(modern,"ContentPackages/Vanilla.xml"));
        var items=new List<(string Path,XElement Item)>();
        foreach(var entry in manifest.Root!.Elements("Item"))
        {
            string path=Path.Combine(Path.GetDirectoryName(modern)!,Attr(entry,"file"));
            items.AddRange(XDocument.Load(path).Root!.Elements().Where(n=>Attr(n,"identifier").Length>0).Select(n=>(path,n)));
        }
        var parents=items.ToDictionary(i=>Attr(i.Item,"identifier"),i=>i.Item,StringComparer.OrdinalIgnoreCase);
        foreach(var (path,item) in items)
        {
            string id=Attr(item,"identifier");
            var icon=item.Elements().FirstOrDefault(n=>n.Name.LocalName.Equals("inventoryicon",StringComparison.OrdinalIgnoreCase));
            bool variant=parents.TryGetValue(Attr(item,"variantof"),out var parent);
            // CreateVariantXML removes a matching empty child. The three stock TalentGear
            // variants with an empty InventoryIcon actually select their own world sprite in slots.
            bool clearedIcon=variant && icon!=null && !icon.HasAttributes && !icon.HasElements;
            if(clearedIcon)icon=null;
            else if(icon==null && parent!=null && HasComponent(parent,"inventoryicon",parents))continue;
            bool portable=PortableComponents.Any(name=>HasComponent(item,name,parents));
            bool fallback=icon==null;
            if(fallback && !portable && !clearedIcon)continue;
            var sprite=icon ?? item.Elements().FirstOrDefault(n=>n.Name.LocalName.Equals("sprite",StringComparison.OrdinalIgnoreCase));
            if(sprite==null)continue;
            string file=Attr(sprite,"texture");
            if(file.Length==0 || !file.EndsWith(".png",StringComparison.OrdinalIgnoreCase) || file.Contains('%') ||
                file.Contains('['))continue;
            string full=Path.GetFullPath(file.StartsWith("Content/",StringComparison.OrdinalIgnoreCase)?
                Path.Combine(modern,file.Substring(8)):Path.Combine(Path.GetDirectoryName(path)!,file));
            string rel=Path.GetRelativePath(modern,full).Replace('\\','/');
            if(rel.StartsWith("..") || !File.Exists(full))continue;
            if(!dimensions.TryGetValue(rel,out var size))
            {
                using var png=new Bitmap(full);dimensions[rel]=size=png.Size;
            }
            var rect=ReadRect(sprite,size);
            if(rect.Width<3 || rect.Height<3 || !new Rectangle(Point.Empty,size).Contains(rect) ||
                rect.Width+2*Guard>PageSize || rect.Height+2*Guard>PageSize)continue;
            string family=Family(id,rel,Attr(item,"tags"),Attr(item,"category"));
            if(!uses.TryGetValue(rel,out var list))uses[rel]=list=new();
            list.Add(new Usage(id,rel,rect,fallback,family));
        }
    }

    private static readonly string[] PortableComponents={"pickable","holdable","wearable","meleeweapon","rangedweapon"};
    private static bool HasComponent(XElement item,string name,Dictionary<string,XElement> parents)
    {
        // Only inspect component presence. The runtime binds the actual inherited sprite and native rectangle.
        for(int depth=0;depth<=parents.Count;depth++)
        {
            var node=item.Elements().FirstOrDefault(n=>n.Name.LocalName.Equals(name,StringComparison.OrdinalIgnoreCase));
            if(node!=null)return node.HasAttributes || node.HasElements || Attr(item,"variantof").Length==0;
            if(item.Elements().Any(n=>n.Name.LocalName.Equals("clear",StringComparison.OrdinalIgnoreCase) ||
                n.Name.LocalName.Equals("clearall",StringComparison.OrdinalIgnoreCase) &&
                n.Elements().Any(c=>c.Name.LocalName.Equals(name,StringComparison.OrdinalIgnoreCase))))return false;
            if(!parents.TryGetValue(Attr(item,"variantof"),out var parent))return false;
            item=parent;
        }
        return false;
    }

    private static int[] Parts(string text) => text.Split(',').Select(v=>int.TryParse(v,NumberStyles.Integer,
        CultureInfo.InvariantCulture,out int i)?i:int.MinValue).ToArray();
    private static Rectangle ReadRect(XElement e,Size size)
    {
        if(Attr(e,"sheetindex").Length>0)
        {
            var idx=Parts(Attr(e,"sheetindex"));var unit=Parts(Attr(e,"sheetelementsize"));
            if(idx.Length!=2 || unit.Length!=2 || idx.Any(i=>i<0) || unit.Any(i=>i<=0))return Rectangle.Empty;
            return new Rectangle(idx[0]*unit[0],idx[1]*unit[1],unit[0],unit[1]);
        }
        string raw=Attr(e,"sourcerect");if(raw.Length==0)return new Rectangle(Point.Empty,size);
        var r=Parts(raw);return r.Length==4?new Rectangle(r[0],r[1],r[2],r[3]):Rectangle.Empty;
    }

    private static string Family(string id,string path,string tags,string category)
    {
        string s=(id+" "+path+" "+tags+" "+category).ToLowerInvariant();
        if(new[]{"book","scribble","document","manual","card"}.Any(s.Contains))return "markings";
        if(new[]{"clothes","uniform","clothing","suit","wearable","armor","helmet"}.Any(s.Contains))return "clothing";
        if(new[]{"medical","syringe","medicine","chemical","genetic","drug"}.Any(s.Contains))return "medical";
        if(new[]{"material","mineral","metal","ammo","round","shell"}.Any(s.Contains))return "materials";
        if(new[]{"clothing","gear","suit","wearable","armor","helmet"}.Any(s.Contains))return "clothing";
        return "equipment";
    }

    internal void AllowModernWorldCell(string sheet,Rectangle r)=>worldModern.Add((sheet.ToLowerInvariant(),r));
    internal void ProtectInlays(string sheet,Pixels before,Bitmap image)
    {
        if(!uses.TryGetValue(sheet,out var list))return;
        inspectedInlays.Add(sheet);
        var after=new Pixels(image);
        foreach(var r in list.Select(u=>u.Rect).Distinct())
        {
            for(int y=r.Top;y<r.Bottom;y++)
            {
                int i=before.At(r.Left,y);
                if(before.Data.AsSpan(i,r.Width*4).SequenceEqual(after.Data.AsSpan(i,r.Width*4)))continue;
                protectedCells.Add((sheet.ToLowerInvariant(),r));break;
            }
        }
    }

    // Reconstruct material inside the existing silhouette. Retain the source chroma of small
    // saturated identifiers (vial caps, shell bands, coloured wires) at the reconstructed luminance.
    internal static Pixels Filter(Pixels source,double samplesAcross)
    {
        double ratio=Math.Min(1,samplesAcross/Math.Max(source.Width,source.Height));
        var result=QualityFilter.Apply(source,new QualityFilter.Method("inventory",ratio,0,0),false);
        for(int i=0;i<source.Data.Length;i+=4)
        {
            if(source.Data[i+3]<16)continue;
            double b=source.Data[i],g=source.Data[i+1],r=source.Data[i+2];
            double strength=Math.Clamp((Math.Max(b,Math.Max(g,r))-Math.Min(b,Math.Min(g,r))-20)/55,0,1);
            if(strength==0)continue;
            double oldY=.114*b+.587*g+.299*r, newY=.114*result.Data[i]+.587*result.Data[i+1]+.299*result.Data[i+2];
            for(int c=0;c<3;c++)
                result.Data[i+c]=(byte)Math.Clamp(Math.Round(result.Data[i+c]*(1-strength)+(newY+source.Data[i+c]-oldY)*strength),0,255);
        }
        return result;
    }

    private static void RetainIdentificationInk(Pixels source,Pixels result,bool material)
    {
        int startY=1;
        if(material)
        {
            // Ore identifiers (U, Cu) are printed on the lower face of the packet.
            // Steel has a centrally stamped Fe label and takes the ordinary ink path.
            // Limit the ink pass to that band so highlights on raw ore do not bring back its texture.
            int top=source.Height,bottom=-1;
            for(int y=0;y<source.Height;y++)
            for(int x=0;x<source.Width;x++)
                if(source.Data[source.At(x,y)+3]>=192){top=Math.Min(top,y);bottom=Math.Max(bottom,y);}
            if(bottom<top)return;
            startY=Math.Max(1,top+(bottom-top)*2/3);
        }
        for(int y=startY;y<source.Height-1;y++)
        for(int x=1;x<source.Width-1;x++)
        {
            int i=source.At(x,y);
            if(source.Data[i+3]<192)continue;
            double Luma(int j)=>.114*source.Data[j]+.587*source.Data[j+1]+.299*source.Data[j+2];
            double center=Luma(i);
            double Difference(int j)=>source.Data[j+3]>=192 ? Math.Abs(center-Luma(j)) : 0;
            double contrast=Math.Max(Math.Max(Difference(i-4),Difference(i+4)),
                Math.Max(Difference(i-source.Width*4),Difference(i+source.Width*4)));
            double ink=Math.Clamp((contrast-32)/72,0,1)*.84;
            for(int c=0;c<3;c++)
                result.Data[i+c]=(byte)Math.Round(result.Data[i+c]+(source.Data[i+c]-result.Data[i+c])*ink);
        }
    }

    // A Classic slot is 40 pixels at the reference UI scale, with 32 pixels available for art.
    private static double Samples(string family)=>family switch
    {
        "markings"=>24, "medical"=>22, "materials"=>8, "clothing"=>20, _=>18
    };
    internal static void Clear(string output)
    {
        string dir=Root(output);if(!Directory.Exists(dir))return;
        foreach(string file in Directory.EnumerateFiles(dir,"page-*.png"))
            if(int.TryParse(Path.GetFileNameWithoutExtension(file).Substring(5),out _)) File.Delete(file);
        string manifest=Path.Combine(dir,"icons.xml");if(File.Exists(manifest))File.Delete(manifest);
    }
    internal void Write(string? evidence)
    {
        var doc=XDocument.Load(Path.Combine(output,"sprite_manifest.xml"));
        var redirects=doc.Descendants("Redirect").ToDictionary(e=>Attr(e,"modernPath"),e=>Attr(e,"legacyPath"),StringComparer.OrdinalIgnoreCase);
        var modernRoutes=doc.Descendants("Redirect").Where(e=>Attr(e,"sourceType")=="ProcedurallyAdaptedModern")
            .Select(e=>Attr(e,"modernPath")).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var index=new XElement("InventoryIcons",new XAttribute("profile","Authentic"));
        var audit=new List<object>();string dir=Root(output);Directory.CreateDirectory(dir);
        int page=0,x=0,y=0,lineHeight=0;
        Pixels NewPage(){using var b=new Bitmap(PageSize,PageSize);return new Pixels(b);}
        var canvas=NewPage();
        void SavePage(){using var bmp=QualityFilter.Image(canvas);bmp.Save(Path.Combine(dir,$"page-{page}.png"),ImageFormat.Png);}
        foreach(var (sheet,list) in uses.OrderBy(k=>k.Key,StringComparer.OrdinalIgnoreCase))
        {
            string key=sheet.ToLowerInvariant();
            string stock=Path.Combine(modern,sheet);
            bool routed=redirects.TryGetValue(sheet,out string? target);
            bool headgear=key=="items/jobgear/headgears.png" && routed &&
                target!.Equals("Items/Jobgear/ModernAtlases/headgears.png",StringComparison.OrdinalIgnoreCase);
            if(routed && !headgear && !(target!.StartsWith("WorldAdapted/",StringComparison.OrdinalIgnoreCase) ||
                target.StartsWith("QualityModern/",StringComparison.OrdinalIgnoreCase)))continue;
            // Keep historical clothing when a same-filename sprite manager rule supplies the atlas.
            if((!headgear && File.Exists(Path.Combine(output,"Items/Jobgear/ModernAtlases",Path.GetFileName(sheet)))) ||
                key.Contains("scribble") || key.Contains("/human/") || key.Contains("mask.png") || key.StartsWith("ui/"))continue;
            if(!routed && File.Exists(Path.Combine(legacy,sheet)))continue;
            var raw=Pixels.Read(stock);
            var prior=routed?Pixels.Read(Path.Combine(output,target!)):raw;
            if(prior.Width!=raw.Width || prior.Height!=raw.Height)continue;
            Pixels? modernHeadgear=null;
            if(headgear)
            {
                using var png=new Bitmap(stock);
                using var baseLayer=LegacyWorldAndUIGenerator.GradeModernUIAtlasToLegacy(png,false);
                modernHeadgear=new Pixels(baseLayer);
            }
            foreach(var group in list.GroupBy(v=>v.Rect).OrderBy(g=>g.Key.Top).ThenBy(g=>g.Key.Left))
            {
                var rect=group.Key;bool accepted=worldModern.Contains((key,rect));
                bool modernSource=headgear || !File.Exists(Path.Combine(legacy,sheet)) &&
                    (!routed || modernRoutes.Contains(sheet) || inspectedInlays.Contains(sheet));
                var selected=group.Where(v=>!v.Fallback || accepted || modernSource).ToArray();
                string[] ids=group.Select(v=>v.Id).Distinct().OrderBy(v=>v,StringComparer.Ordinal).ToArray();
                bool legacyHeadgear=modernHeadgear!=null && Enumerable.Range(rect.Top,rect.Height).Any(row=>
                    !modernHeadgear.Data.AsSpan(modernHeadgear.At(rect.Left,row),rect.Width*4)
                        .SequenceEqual(prior.Data.AsSpan(prior.At(rect.Left,row),rect.Width*4)));
                if(legacyHeadgear || protectedCells.Contains((key,rect)) || selected.Length==0)
                {audit.Add(new{sheet,rect,ids,reason=selected.Length==0?"unverified world source":"Legacy inlay"});continue;}
                // Use clean modern RGB for cells which already underwent world processing. For icon-only
                // cells the fresh native/Authentic composition supplies the established tint and coverage.
                var src=QualityFilter.Crop(accepted?raw:prior,rect);
                var cover=QualityFilter.Crop(prior,rect);
                for(int i=3;i<src.Data.Length;i+=4)src.Data[i]=cover.Data[i];
                double samples=selected.Max(v=>Samples(v.Family));
                var art=Filter(src,samples);
                // Some modern inventory labels are the only identifier on otherwise identical material
                // bags and ampoules. Preserve high-contrast ink locally, inside the existing alpha.
                if(selected.Any(v=>v.Family is "materials" or "medical" or "markings"))
                    RetainIdentificationInk(src,art,selected.All(v=>v.Family=="materials" && v.Id!="steel"));
                int width=(rect.Width+2*Guard+3)&~3,height=(rect.Height+2*Guard+3)&~3;
                if(x+width>PageSize){x=0;y+=lineHeight;lineHeight=0;}
                if(y+height>PageSize){SavePage();page++;canvas=NewPage();x=0;y=0;lineHeight=0;}
                for(int yy=0;yy<height;yy++)
                for(int xx=0;xx<width;xx++)
                {
                    int from=art.At(Math.Clamp(xx-Guard,0,rect.Width-1),Math.Clamp(yy-Guard,0,rect.Height-1));
                    art.Data.AsSpan(from,4).CopyTo(canvas.Data.AsSpan(canvas.At(x+xx,y+yy),4));
                }
                index.Add(new XElement("Cell",new XAttribute("source",sheet),new XAttribute("rect",$"{rect.X},{rect.Y},{rect.Width},{rect.Height}"),
                    new XAttribute("page",page),new XAttribute("x",x+Guard),new XAttribute("y",y+Guard),
                    new XAttribute("explicit",selected.Any(v=>!v.Fallback)),new XAttribute("fallback",selected.Any(v=>v.Fallback))));
                audit.Add(new{sheet,rect,ids,samples,page,x=x+Guard,y=y+Guard,accepted,reason="packed"});
                x+=width;lineHeight=Math.Max(lineHeight,height);
            }
        }
        if(index.HasElements)SavePage();
        foreach(string file in Directory.EnumerateFiles(dir,"page-*.png"))
            if(int.TryParse(Path.GetFileNameWithoutExtension(file).Substring(5),out int id) && id>page)File.Delete(file);
        new XDocument(index).Save(Path.Combine(dir,"icons.xml"));
        if(evidence!=null)File.WriteAllText(Path.Combine(evidence,"icon-cells.json"),JsonSerializer.Serialize(audit));
    }
}
