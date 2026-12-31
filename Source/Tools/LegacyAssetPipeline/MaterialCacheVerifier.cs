using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Pixels=LegacyAssetPipeline.LegacyWallMaterials.Pixels;

namespace LegacyAssetPipeline;

internal static class MaterialCacheVerifier
{
    internal static int Run(string[] args)
    {
        if(args.Length!=5)throw new ArgumentException("--verify-art LegacyContent ModernContent ClassicRoot ProfileFolder");
        string legacy=args[1],modern=args[2],classic=args[3],folder=args[4];
        var catalog=XElement.Load(Path.Combine(classic,"Source/Tools/LegacyAssetPipeline/MaterialCatalog.xml")).Descendants("Cell").ToArray();
        var index=XElement.Load(Path.Combine(folder,"index.xml"));
        string A(XElement x,string k)=>(string)x.Attribute(k)!;
        bool hybrid=A(index,"profile")=="Hybrid";
        var walls=LegacyWallMaterials.Plan(legacy,modern).Select(w=>(w.Slot.Atlas,w.Slot.Rect)).Distinct().ToLookup(w=>w.Atlas,StringComparer.OrdinalIgnoreCase);
        if(walls.Sum(g=>g.Count())!=427)throw new InvalidDataException("Wall baseline mismatch");
        var world=catalog.Where(c=>A(c,"tag")!="inventoryicon").ToLookup(c=>A(c,"group"));
        foreach(var c in catalog.Where(c=>c.Attribute("entities")!=null))
        {
            var ids=A(c,"entities").Split('|');
            if(ids.All(id=>world[id].Any())){
                var families=ids.SelectMany(id=>world[id]).Select(x=>A(x,"category")).Distinct().ToArray();
                string expected=families.Length==1?families[0]:"unknown";
                if(A(c,"category")!=expected)throw new InvalidDataException("Conflicting world and icon families: "+string.Join(", ",ids));
            }
        }
        var groups=catalog.ToLookup(c=>A(c,"target"),StringComparer.Ordinal);
        var seen=new HashSet<string>();
        long pixels=0,changed=0;int changedCells=0;
        var hashes=new Dictionary<string,string>();
        string Hash(string p)=>hashes.TryGetValue(p,out var h)?h:hashes[p]=ArtPilotBuilder.Hash(p);
        foreach(var atlas in index.Elements("Atlas")){
            string target=A(atlas,"target");
            if(A(atlas,"owner")!="Vanilla"||!seen.Add(target)||!groups.Contains(target))throw new InvalidDataException(target);
            string baseFile=ArtPilotBuilder.Under(classic,target), file=ArtPilotBuilder.Under(folder,A(atlas,"file"));
            if(Hash(baseFile)!=A(atlas,"baseSha")||Hash(file)!=A(atlas,"sha"))throw new InvalidDataException("Digest "+target);
            foreach(var input in atlas.Elements("Input"))
                if(Hash(ArtPilotBuilder.Under(modern,A(input,"path")))!=A(input,"sha"))throw new InvalidDataException("Changed input "+target);
            var baseline=Pixels.Read(baseFile);var output=Pixels.Read(file);
            if(baseline.Width!=output.Width||baseline.Height!=output.Height)throw new InvalidDataException("Size "+target);
            var regions=new int[baseline.Width*baseline.Height];var used=new HashSet<int>();int number=0;
            foreach(var c in groups[target]){
                var src=ArtPilotBuilder.Rect(A(c,"rect"));
                var dest=ArtPilotBuilder.Rect((string?)c.Attribute("packed")??A(c,"rect"));
                if(src.Size!=dest.Size||!QualityFilter.Bounds(output).Contains(dest)||walls[A(c,"sheet")].Any(w=>w.Rect.IntersectsWith(src)))throw new InvalidDataException("Geometry "+target);
                var keep=c.Elements("Keep").Select(e=>ArtPilotBuilder.Rect(A(e,"rect"))).ToArray();
                bool tile=(bool)c.Attribute("tile")!;
                bool uncertain=A(c,"category")=="unknown";
                number++;
                for(int y=0;y<dest.Height;y++)for(int x=0;x<dest.Width;x++){
                    if(hybrid && (uncertain||LegacyTextureStylizer.Protected(keep,x,y)||
                        tile&&(x==0||y==0||x==dest.Width-1||y==dest.Height-1)))continue;
                    regions[(dest.Y+y)*output.Width+dest.X+x]=number;
                }
            }
            for(int q=0;q<regions.Length;q++){
                int i=q*4;
                if(baseline.Data[i+3]!=output.Data[i+3])throw new InvalidDataException("Alpha "+target+" at "+q);
                if(baseline.Data.AsSpan(i,3).SequenceEqual(output.Data.AsSpan(i,3)))continue;
                if(regions[q]==0 || baseline.Data[i+3]<224)throw new InvalidDataException("Protected colour "+target+" at "+q);
                changed++;used.Add(regions[q]);
            }
            pixels+=regions.Length;changedCells+=used.Count;
        }
        if(seen.Count!=groups.Count||changed==0)throw new InvalidDataException("Incomplete profile");
        Console.WriteLine($"{A(index,"profile")}: {pixels} pixels, {changed} changed in {changedCells} regions, {seen.Count} atlases. Alpha, exclusions, donors' reserved wall regions and icon families passed.");
        return 0;
    }
}
