using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;
using Pixels=LegacyAssetPipeline.LegacyWallMaterials.Pixels;
using Cell=LegacyAssetPipeline.TextureQualityCatalog.Cell;

namespace LegacyAssetPipeline;

internal sealed class LegacyTextureDegrader
{
    internal static bool Hd {get;set;}
    internal static string? Evidence {get;set;}
    internal InventoryIconQuality Icons { get; }
    private readonly TextureQualityCatalog catalog;
    internal TextureQualityCatalog Geometry => catalog;
    private readonly Dictionary<string,TextureQualityCalibration.Fit> fits;
    private readonly ILookup<string,Rectangle> walls;
    private readonly List<object> decisions=new();
    private readonly Dictionary<string,string> sheets=new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> added=new();
    private readonly string legacy,modern,output;
    internal LegacyTextureDegrader(string legacy,string modern,string output)
    {
        this.legacy=legacy;this.modern=modern;this.output=output;
        Icons=new InventoryIconQuality(modern,legacy,output);
        catalog=new(modern,false);
        fits=TextureQualityCalibration.Run(legacy,modern,catalog,null,null);
        walls=LegacyWallMaterials.Plan(legacy,modern).ToLookup(m=>m.Slot.Atlas,m=>m.Slot.Rect,StringComparer.OrdinalIgnoreCase);
    }

    internal static Bitmap PlaceOriginal(Bitmap source,Rectangle crop,int w,int h,LegacyTextureEnhancer.EnhanceProfile profile,float r=1,float g=1,float b=1)
    {
        if(Hd){return LegacyTextureEnhancer.UpscaleCropHD(source,crop,w,h,profile,r,g,b);}
        using var cell=source.Clone(crop,PixelFormat.Format32bppArgb);
        var dest=new Bitmap(w,h,PixelFormat.Format32bppArgb);
        using var graphics=Graphics.FromImage(dest);
        graphics.CompositingMode=System.Drawing.Drawing2D.CompositingMode.SourceCopy;
        graphics.InterpolationMode=System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
        graphics.PixelOffsetMode=System.Drawing.Drawing2D.PixelOffsetMode.Half;
        using var attr=new ImageAttributes();
        attr.SetWrapMode(System.Drawing.Drawing2D.WrapMode.TileFlipXY);
        attr.SetColorMatrix(new ColorMatrix(new[]{new[]{r,0,0,0,0},new[]{0,g,0,0,0},new[]{0,0,b,0,0},new[]{0f,0,0,1,0},new[]{0f,0,0,0,1}}));
        graphics.DrawImage(cell,new Rectangle(0,0,w,h),0,0,crop.Width,crop.Height,GraphicsUnit.Pixel,attr);
        return dest;
    }

    private static bool Inlaid(Pixels before,Pixels after,Rectangle r)
    {
        for(int y=r.Top;y<r.Bottom;y++)
        for(int x=r.Left;x<r.Right;x++)
        {
            int i=before.At(x,y);
            if((before.Data[i+3]!=0 || after.Data[i+3]!=0) &&
                !before.Data.AsSpan(i,4).SequenceEqual(after.Data.AsSpan(i,4))){return true;}
        }
        return false;
    }

    internal bool Apply(string sheet,Bitmap stock,Bitmap dest,Pixels? before)
    {
        if(before!=null){Icons.ProtectInlays(sheet,before,dest);}
        if(TextureQualityCatalog.IsControl(sheet)){sheets[sheet]="protected functional sheet";return false;}
        if(before == null && File.Exists(Path.Combine(legacy,sheet)) && !walls.Contains(sheet))
        {sheets[sheet]="original counterpart, reserved for source composition";return false;}
        if(!catalog.BySheet.TryGetValue(sheet,out var cells)){sheets[sheet]="no identified stock colour crop";return false;}
        var src=new Pixels(stock);var target=new Pixels(dest);
        var bounds=QualityFilter.Bounds(src);

        var groups=cells.GroupBy(c=>c.Rect).ToArray();
        int applied=0;
        foreach(var group in groups)
        {
            // Shared UVs have one offline material. Fit the smallest displayed use so that
            // an enlarged use retains the softness of the same low-resolution source.
            var c=group.MinBy(n=>n.Scale)!; Rectangle r=c.Rect;
            string reason="";
            if(!bounds.Contains(r)||r.Width<=0||r.Height<=0){reason="outside native sheet";}
            else if(group.Any(n=>n.Protected)){reason="functional or unknown usage";}
            else if(Math.Min(r.Width,r.Height)<18 || r.Width*r.Height<1200){reason="small functional detail";}
            else if(walls[sheet].Any(rect=>rect.IntersectsWith(r))){reason="v0.9.12.4 wall material";}
            else if(groups.Any(o=>o.Key!=r && o.Key.IntersectsWith(r) &&
                (o.Any(n=>n.Protected) || !o.Key.Contains(r)))){reason="intersecting atlas cells";}
            else if(before!=null && Inlaid(before,target,r)){reason="original inlay or authored equipment state";}
            if(reason.Length>0){Record(sheet,c,reason);continue;}
            var fit=fits[TextureQualityCatalog.Family(sheet,c.Id)];
            var cell=QualityFilter.Crop(src,r);
            bool tile=group.Any(n=>n.Tile);
            // The ratio is specified at world scale. Preserve the same density for high-resolution suits
            // and their dropped/contained representations, even when their atlas sizes differ.
            var method=QualityFilter.ForScale(fit.Method,c.Scale);
            // The terrain shader wraps a complete diffuse sheet across cave geometry. A pinned
            // strip stays sharp across that repeat. Mixed sheets retain their native border.
            bool periodic=tile && group.Any(n=>n.Tag=="wall") && r==bounds &&
                sheet.StartsWith("Map/Biomes/",StringComparison.OrdinalIgnoreCase);
            var result=QualityFilter.Apply(cell,method,tile,periodic);
            double initialScore=0, bestScore=0;
            if(Evidence!=null)
            {
                initialScore=QualityFilter.Distance(TextureQualityCalibration.DisplayMeasure(cell,c.Scale),fit.Reference);
                bestScore=QualityFilter.Distance(TextureQualityCalibration.DisplayMeasure(result,c.Scale),fit.Reference);
            }
            int changed=0;
            for(int y=0;y<r.Height;y++)
            for(int x=0;x<r.Width;x++)
            {
                int i=result.At(x,y),j=target.At(x+r.X,y+r.Y);
                if(target.Data[j+3]==0 || src.Data[j+3]==0){continue;}
                if(!target.Data.AsSpan(j,3).SequenceEqual(result.Data.AsSpan(i,3))){changed++;}
                result.Data.AsSpan(i,3).CopyTo(target.Data.AsSpan(j,3));
            }
            if(changed>0){applied++;Icons.AllowModernWorldCell(sheet,r);}
            Record(sheet,c,method.Name,changed,initialScore,bestScore,method.Ratio);
        }
        sheets[sheet]=applied>0?$"colour cells updated: {applied}":"protected or already at target";
        if(applied>0){target.Transfer(dest,true);}
        return applied>0;
    }
    private void Record(string sheet,Cell c,string action,int changed=0,double? initialScore=null,double? selectedScore=null,double? nativeRatio=null)
    { if(Evidence!=null){decisions.Add(new{sheet,c.Id,c.Tag,c.Scale,rect=new[]{c.Rect.X,c.Rect.Y,c.Rect.Width,c.Rect.Height},action,changed,initialScore,selectedScore,nativeRatio});} }

    internal void ExtraSheets()
    {
        string manifest=Path.Combine(output,"sprite_manifest.xml");
        var known=File.Exists(manifest)?XDocument.Load(manifest).Descendants("Redirect")
            .Where(e=>!((string?)e.Attribute("legacyPath")??"").StartsWith("QualityModern/"))
            .Select(e=>(string)e.Attribute("modernPath")!).ToHashSet(StringComparer.OrdinalIgnoreCase):new(StringComparer.OrdinalIgnoreCase);
        known.UnionWith(LegacyWorldAndUIGenerator.AdaptedWorldAndEquipmentAtlases.Select(a=>a.ModernRelPath));
        var reserved=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(string dir in new[]{"ContentRestoration","UniqueLegacy"})
        {
            string tree=Path.Combine(Path.GetDirectoryName(output)!,dir);
            if(!Directory.Exists(tree)){continue;}
            foreach(string file in Directory.EnumerateFiles(tree,"*.xml",SearchOption.AllDirectories))
            foreach(var attr in XDocument.Load(file).Descendants().Attributes())
            {
                string v=attr.Value.Replace('\\','/');
                if(v.StartsWith("Content/Characters/",StringComparison.OrdinalIgnoreCase) && v.EndsWith(".png",StringComparison.OrdinalIgnoreCase))
                {reserved.Add(v.Substring(8));}
            }
        }
        foreach(string sheet in catalog.BySheet.Keys.OrderBy(p=>p,StringComparer.OrdinalIgnoreCase))
        {
            string p=sheet.ToLowerInvariant();
            if(known.Contains(sheet) || reserved.Contains(sheet) || p.Contains("charybdisold/") || TextureQualityCatalog.IsControl(p) || p.Contains("legacy") ||
                File.Exists(Path.Combine(legacy,sheet))) {continue;}
            // These authored uniform atlases are selected by the client's historical filename
            // fallback. A higher-priority modern path would shadow the original Legacy clothing.
            if(File.Exists(Path.Combine(output,"Items","Jobgear","ModernAtlases",Path.GetFileName(sheet))))
            {sheets[sheet]="reserved original uniform filename binding";continue;}
            bool character=p.StartsWith("characters/") && !Directory.Exists(Path.Combine(legacy,"Characters",sheet.Split('/')[1]));
            bool equipment=new[]{"items/weapons/","items/tools/","items/furniture/","items/diving/","items/jobgear/","map/outposts/art/"}.Any(p.StartsWith);
            if(!character && !equipment){continue;}
            using var image=new Bitmap(Path.Combine(modern,sheet));
            using var dest=image.Clone(new Rectangle(0,0,image.Width,image.Height),PixelFormat.Format32bppArgb);
            if(!Apply(sheet,image,dest,null)){continue;}
            string path=Path.Combine(output,"QualityModern",sheet);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            dest.Save(path,ImageFormat.Png);added.Add(sheet);
        }
    }
    internal static void PruneExtras(XDocument doc,string output,IEnumerable<string> keep)
    {
        var retained=keep.ToHashSet(StringComparer.OrdinalIgnoreCase);
        string managed=Path.GetFullPath(Path.Combine(output,"QualityModern"))+Path.DirectorySeparatorChar;
        foreach(var e in doc.Descendants("Redirect").Where(e=>((string?)e.Attribute("legacyPath")??"").StartsWith("QualityModern/")).ToArray())
        {
            string rel=(string)e.Attribute("modernPath")!,target=(string)e.Attribute("legacyPath")!;
            string path=Path.GetFullPath(Path.Combine(output,target));
            if(target!="QualityModern/"+rel || !path.StartsWith(managed,StringComparison.OrdinalIgnoreCase) || !path.EndsWith(".png",StringComparison.OrdinalIgnoreCase))
            {throw new InvalidDataException("Unexpected generated path "+target);}
            if(!retained.Contains(rel) && File.Exists(path)){File.Delete(path);}
            e.Remove();
        }
    }
    internal void Finish()
    {
        string path=Path.Combine(output,"sprite_manifest.xml");
        if(File.Exists(path))
        {
            var doc=XDocument.Load(path,LoadOptions.PreserveWhitespace);
            var root=doc.Root!.Element("TextureRedirects")!;
            PruneExtras(doc,output,added);
            foreach(string sheet in added)
            {root.Add(new XElement("Redirect",new XAttribute("modernPath",sheet),new XAttribute("legacyPath","QualityModern/"+sheet),
                new XAttribute("category",sheet.StartsWith("Map/",StringComparison.OrdinalIgnoreCase)?"Environment":"ItemOrCharacter"),
                new XAttribute("sourceType","ProcedurallyAdaptedModern")));}
            doc.Save(path,SaveOptions.DisableFormatting);
            foreach(var e in root.Elements().Where(e=>(string?)e.Attribute("sourceType")=="ProcedurallyAdaptedModern"))
            {
                string key=(string)e.Attribute("modernPath")!;
                if(!sheets.ContainsKey(key)){sheets[key]="protected UI, technical or separately generated asset";}
            }
        }
        if(Evidence!=null)
        {
            Directory.CreateDirectory(Evidence);
            File.WriteAllText(Path.Combine(Evidence,"decisions.json"),JsonSerializer.Serialize(decisions));
            File.WriteAllText(Path.Combine(Evidence,"sheets.json"),JsonSerializer.Serialize(sheets,new JsonSerializerOptions{WriteIndented=true}));
        }
    }
}
