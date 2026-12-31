using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;
using Pixels=LegacyAssetPipeline.LegacyWallMaterials.Pixels;

namespace LegacyAssetPipeline;

internal static class TextureQualityProof
{
    internal static void Verify(string legacy,string modern,string output,string prior,string evidence,bool survey)
    {
        string old=Path.Combine(prior,"Content","Legacy");
        var walls=LegacyWallMaterials.Plan(legacy,modern).DistinctBy(m=>(m.Slot.Atlas,m.Slot.Rect)).ToLookup(m=>LegacyWallMaterials.Target(m.Slot.Atlas),StringComparer.OrdinalIgnoreCase);
        var redirects=XDocument.Load(Path.Combine(output,"sprite_manifest.xml")).Descendants("Redirect").ToArray();
        int inspected=0,originals=0,wallCount=0;long badWalls=0;
        var differences=new Dictionary<string,long>();
        var compared=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int allPng=0;
        var alphaExceptions=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {"WorldAdapted/Items/InventoryIconAtlas.png","WorldAdapted/Items/InventoryIconAtlas2.png",
         "Characters/Human/Human_male_heads.png","Characters/Human/Human_female_heads.png","Characters/Human/Human_head_accessories.png",
         "Characters/Human/Human_male_hair.png","Characters/Human/Human_female_hair.png","Characters/Human/Human_beards.png"};
        var clips=new List<object>();
        var catalog=new TextureQualityCatalog(modern,false);
        foreach(var entry in redirects)
        {
            string rel=(string)entry.Attribute("modernPath")!,target=(string)entry.Attribute("legacyPath")!;
            if(!rel.EndsWith(".png",StringComparison.OrdinalIgnoreCase)) {continue;}
            string stock=Path.Combine(modern,rel), current=Path.Combine(output,target), previous=Path.Combine(old,target);
            if(!File.Exists(current) || (!File.Exists(stock) && !File.Exists(previous))) {throw new InvalidDataException(rel);}
            if(!File.Exists(previous)){previous=stock;}
            if(File.ReadAllBytes(previous).AsSpan().SequenceEqual(File.ReadAllBytes(current)) && !walls.Contains(target))
            {continue;}
            var a=Pixels.Read(previous);var b=Pixels.Read(current);
            if(a.Width!=b.Width || a.Height!=b.Height){throw new InvalidDataException("Dimensions "+target);}
            if(catalog.BySheet.TryGetValue(rel,out var cells))
            {
                foreach(var c in cells.Where(c=>!QualityFilter.Bounds(b).Contains(c.Rect)).DistinctBy(c=>c.Rect))
                {clips.Add(new{rel,c.Id,rect=c.Rect});}
            }
            long alpha=0;
            for(int i=3;i<a.Data.Length;i+=4){if(a.Data[i]!=b.Data[i]){alpha++;}}
            compared.Add(target);
            if(alpha!=0){differences[target]=alpha;}
            foreach(var m in walls[target])
            {
                wallCount++;var r=Rectangle.Intersect(m.Slot.Rect,QualityFilter.Bounds(b));
                for(int y=r.Y;y<r.Bottom;y++)
                for(int x=r.X;x<r.Right;x++)
                {
                    int i=a.At(x,y);if(!a.Data.AsSpan(i,4).SequenceEqual(b.Data.AsSpan(i,4))){badWalls++;}
                }
            }
            inspected++;
        }
        foreach(string file in Directory.EnumerateFiles(output,"*.png",SearchOption.AllDirectories))
        {
            string rel=Path.GetRelativePath(output,file).Replace('\\','/');
            string baseline=Path.Combine(old,rel);
            if(!File.Exists(baseline) && rel.StartsWith("QualityModern/")) {baseline=Path.Combine(modern,rel.Substring("QualityModern/".Length));}
            if(!File.Exists(baseline)){throw new InvalidDataException("Unknown source "+rel);}
            using(var src=File.OpenRead(baseline))
            using(var dst=File.OpenRead(file))
            {
                byte[] h1=new byte[24],h2=new byte[24];src.ReadExactly(h1);dst.ReadExactly(h2);
                if(!h1.AsSpan(16,8).SequenceEqual(h2.AsSpan(16,8))){throw new InvalidDataException("PNG dimensions "+rel);}
            }
            allPng++;
            if(File.ReadAllBytes(baseline).AsSpan().SequenceEqual(File.ReadAllBytes(file))){continue;}
            if(TextureQualityCatalog.IsControl(rel) && !alphaExceptions.Contains(rel))
            {throw new InvalidDataException("Protected technical raster "+rel);}
            if(compared.Contains(rel)){continue;}
            var a=Pixels.Read(baseline);var b=Pixels.Read(file);long changed=0;
            for(int j=3;j<a.Data.Length;j+=4){if(a.Data[j]!=b.Data[j]){changed++;}}
            if(changed!=0){differences[rel]=changed;}
        }
        FilterFixture();
        var seam=survey?(Cells:0,Samples:0L):CheckTileEdges(modern,output,evidence,redirects,catalog);
        foreach(string source in Directory.EnumerateFiles(legacy,"*.png",SearchOption.AllDirectories))
        {
            string copy=Path.Combine(output,Path.GetRelativePath(legacy,source));
            if(!File.Exists(copy)){continue;}
            if(!File.ReadAllBytes(copy).AsSpan().SequenceEqual(File.ReadAllBytes(source))){throw new InvalidDataException("Original "+copy);}
            originals++;
        }
        File.WriteAllText(Path.Combine(evidence,"geometry.json"),JsonSerializer.Serialize(new{tiledColourCells=seam.Cells,protectedBorderSamples=seam.Samples,allPng,inspected,originals,wallCount,badWalls,alphaDifferences=differences,existingOutOfBounds=clips},new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine($"Tile borders: {seam.Cells} crops / {seam.Samples} visible texels; PNG layouts: {allPng}; changed/selected sheets: {inspected}; originals: {originals}; wall crops: {wallCount}; different wall texels: {badWalls}; alpha differences on {differences.Count} sheets.");
        if(!survey && (differences.Count!=0 || badWalls!=0 || wallCount!=427)){throw new InvalidDataException("Coverage contract failed");}
    }
    private static (int Cells,long Samples) CheckTileEdges(string modern,string output,string evidence,
        XElement[] redirects,TextureQualityCatalog catalog)
    {
        using var doc=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(evidence,"decisions.json")));
        var actions=QualityFilter.Candidates.Select(c=>c.Name).ToHashSet();
        var paths=redirects.ToDictionary(e=>(string)e.Attribute("modernPath")!,e=>(string)e.Attribute("legacyPath")!,StringComparer.OrdinalIgnoreCase);
        int cells=0;long samples=0;
        var wrapped=new List<object>();
        foreach(var group in doc.RootElement.EnumerateArray().Where(e=>actions.Contains(e.GetProperty("action").GetString()!))
                    .GroupBy(e=>e.GetProperty("sheet").GetString()!))
        {
            if(!paths.TryGetValue(group.Key,out var target) || !(target=="WorldAdapted/"+group.Key || target=="QualityModern/"+group.Key)){continue;}
            if(!catalog.BySheet.TryGetValue(group.Key,out var definitions)){continue;}
            var tiled=definitions.Where(c=>c.Tile).Select(c=>c.Rect).ToHashSet();
            if(tiled.Count==0){continue;}
            var source=Pixels.Read(Path.Combine(modern,group.Key));
            var art=Pixels.Read(Path.Combine(output,target));
            foreach(var e in group)
            {
                var a=e.GetProperty("rect").EnumerateArray().Select(v=>v.GetInt32()).ToArray();
                var rect=new Rectangle(a[0],a[1],a[2],a[3]);
                if(!tiled.Contains(rect)){continue;}
                cells++;
                if(rect==QualityFilter.Bounds(art) && group.Key.StartsWith("Map/Biomes/",StringComparison.OrdinalIgnoreCase) &&
                    definitions.Any(c=>c.Rect==rect && c.Tag=="wall"))
                {
                    foreach(bool horizontal in new[]{true,false})
                    {
                        double sourceJump=WrapGradient(source,horizontal);
                        double resultJump=WrapGradient(art,horizontal);
                        if(resultJump>sourceJump+0.5){throw new InvalidDataException("Increased terrain seam on "+group.Key);}
                        wrapped.Add(new{sheet=group.Key,axis=horizontal?"X":"Y",sourceJump,resultJump});
                    }
                    continue;
                }
                for(int y=0;y<rect.Height;y++)
                for(int x=0;x<rect.Width;x++)
                {
                    if(x>=2 && y>=2 && x<rect.Width-2 && y<rect.Height-2){continue;}
                    int i=source.At(rect.X+x,rect.Y+y);
                    if(source.Data[i+3]==0 || art.Data[i+3]==0){continue;}
                    if(!source.Data.AsSpan(i,3).SequenceEqual(art.Data.AsSpan(i,3)))
                    {throw new InvalidDataException("Tile boundary "+group.Key+" "+rect);}
                    samples++;
                }
            }
        }
        File.WriteAllText(Path.Combine(evidence,"periodic-edges.json"),JsonSerializer.Serialize(wrapped));
        return(cells,samples);
    }

    private static double WrapGradient(Pixels image,bool horizontal)
    {
        int length=horizontal?image.Height:image.Width;
        long sum=0;
        for(int p=0;p<length;p++)
        {
            int a=horizontal?image.At(0,p):image.At(p,0);
            int b=horizontal?image.At(image.Width-1,p):image.At(p,image.Height-1);
            for(int c=0;c<3;c++){sum+=Math.Abs(image.Data[a+c]-image.Data[b+c]);}
        }
        return sum/(3.0*length);
    }

    private static void FilterFixture()
    {
        using var bitmap=new Bitmap(48,24);
        var p=new Pixels(bitmap);
        for(int y=0;y<24;y++)
        for(int x=0;x<48;x++)
        {
            int j=p.At(x,y);p.Data[j]=(byte)(x<24?10:230);p.Data[j+2]=(byte)(x<24?220:0);
            p.Data[j+3]=(byte)(x>=12 && x<16 ? 0 : 255);
            if(p.Data[j+3]==0){p.Data[j+1]=255;}
        }
        var cell=QualityFilter.Crop(p,new Rectangle(0,0,24,24));
        foreach(var method in QualityFilter.Candidates.Where(m=>m.Name!="jpeg85"))
        {
            var tested=QualityFilter.Apply(cell,method,true);
            for(int j=0;j<cell.Data.Length;j+=4)
            {
                if(tested.Data[j+3]!=cell.Data[j+3] ||
                   (cell.Data[j+3]==0 && !tested.Data.AsSpan(j,4).SequenceEqual(cell.Data.AsSpan(j,4))) ||
                   (cell.Data[j+3]==255 && (tested.Data[j]>15 || tested.Data[j+1]>2)))
                {throw new InvalidDataException("Alpha/halo or neighbour bleed: "+method.Name);}
            }
            for(int y=0;y<cell.Height;y++)
            {
                foreach(int x in new[]{0,cell.Width-1})
                {
                    int j=cell.At(x,y);
                    if(!tested.Data.AsSpan(j,4).SequenceEqual(cell.Data.AsSpan(j,4)))
                    {throw new InvalidDataException("Tile boundary: "+method.Name);}
                }
            }
        }
    }

}
