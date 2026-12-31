using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;

namespace LegacyAssetPipeline;

// Read-only discovery; stdout is a review queue. Never promote a discovered cell to a recipe.
internal static class ArtOwnerInventory
{
    private static readonly HashSet<string> FileTypes=new(StringComparer.OrdinalIgnoreCase)
        {"Item","Structure","LevelObjectPrefabs","Character","LevelGenerationParameters"};
    private static string? WithinOwner(string root,string relativeTo,string raw)
    {
        string path=raw.Replace('\\','/');
        if(path.StartsWith("%ModDir%/",StringComparison.OrdinalIgnoreCase))path=path[9..];
        else
        {
            if(path.StartsWith("Content/",StringComparison.OrdinalIgnoreCase) || path.Contains('%'))return null;
            path=Path.GetRelativePath(root,Path.Combine(relativeTo,path));
        }
        try{return ArtPilotBuilder.Under(root,path);}
        catch(Exception ex) when(ex is IOException or ArgumentException or InvalidDataException){return null;}
    }
    internal static int Run(string[] args)
    {
        if(args.Length!=2)throw new ArgumentException("--art-inventory path/to/filelist.xml");
        string manifest=Path.GetFullPath(args[1]),root=Path.GetDirectoryName(manifest)!;
        var pack=XElement.Load(manifest);
        var rows=new List<object>();var issues=new List<string>();
        foreach(var file in pack.Descendants().Where(n=>FileTypes.Contains(n.Name.LocalName)))
        {
            string? xml=WithinOwner(root,root,(string?)file.Attribute("file")??"");
            if(xml==null||!File.Exists(xml)){issues.Add((string?)file.Attribute("file")??"(missing file)");continue;}
            if(new FileInfo(xml).Length>16*1024*1024){issues.Add(Path.GetRelativePath(root,xml));continue;}
            foreach(var n in XElement.Load(xml).DescendantsAndSelf())
            {
                string? texture=(string?)n.Attribute("texture");if(texture==null)continue;
                string tag=n.Name.LocalName.ToLowerInvariant();
                string? path=WithinOwner(root,Path.GetDirectoryName(xml)!,texture);
                string? rect=(string?)n.Attribute("sourcerect");
                string? group=n.AncestorsAndSelf().Select(x=>(string?)x.Attribute("identifier")).FirstOrDefault(s=>s!=null);
                var reason=path==null?"other owner or unresolved":!File.Exists(path)?"missing":
                    tag is not ("sprite" or "inventoryicon" or "decorativesprite" or "containedsprite" or "deformablesprite" or "brokensprite")?"protected or unsupported layer":
                    !path.EndsWith(".png",StringComparison.OrdinalIgnoreCase)?"not a PNG colour source":
                    TextureQualityCatalog.IsControl(Path.GetFileName(path))?"control or mixed atlas; inspect manually":
                    rect==null?"unknown cell geometry":"requires material and ownership review";
                rows.Add(new{group,tag,rect,source=Path.GetRelativePath(root,xml),texture=path==null?texture:Path.GetRelativePath(root,path),
                    conditional=file.Ancestors().Any(x=>x!=pack),status=reason});
            }
        }
        Console.WriteLine(JsonSerializer.Serialize(new{owner=(string?)pack.Attribute("steamworkshopid"),version=(string?)pack.Attribute("modversion"),rows,unresolved=issues}));
        return 0;
    }
}
