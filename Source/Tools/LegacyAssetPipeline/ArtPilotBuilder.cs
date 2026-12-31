using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Pixels = LegacyAssetPipeline.LegacyWallMaterials.Pixels;

namespace LegacyAssetPipeline;

internal static class ArtPilotBuilder
{
    internal const string Algorithm="hybrid-2";
    internal static string Hash(string path)
    { using var file=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant(); }
    private static string Key(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    internal static Rectangle Rect(string value)
    { var n=value.Split(',').Select(int.Parse).ToArray();if(n.Length!=4||n[2]<=0||n[3]<=0)throw new InvalidDataException(value);return new(n[0],n[1],n[2],n[3]); }
    internal static string Under(string root,string relative)
    {
        if(Path.IsPathRooted(relative)||relative.Split('/','\\').Any(s=>s==".."||s=="."||s.Length==0||s.IndexOfAny(Path.GetInvalidFileNameChars())>=0))throw new InvalidDataException(relative);
        string full=Path.GetFullPath(Path.Combine(root,relative));
        RejectLinks(full);
        return full;
    }
    internal static void RejectLinks(string path)
    {
        for(FileSystemInfo? item=new FileInfo(path);item!=null;item=item is DirectoryInfo dir?dir.Parent:((FileInfo)item).Directory)
            if(item.Exists || Directory.Exists(item.FullName) || item.LinkTarget!=null)
                if((File.GetAttributes(item.FullName)&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked art path: "+item.FullName);
    }
    private static bool Nested(string child,string parent)
    {
        var rel=Path.GetRelativePath(Path.GetFullPath(parent),Path.GetFullPath(child));
        return !Path.IsPathRooted(rel) && rel!=".." && !rel.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal);
    }
    internal static string OwnerIdentity(string manifest,XElement root)
    {
        if(ulong.TryParse((string?)root.Attribute("steamworkshopid"),out var workshop) && workshop>0)return workshop.ToString(CultureInfo.InvariantCulture);
        if(ulong.TryParse((string?)root.Attribute("steamappid"),out var dlc) && dlc>0)return "dlc-"+dlc;
        return "local-"+Hash(manifest)[..24];
    }
    private static void Token(string id)
    {
        if(id.Length is 0 or >100 || !id.All(c=>char.IsAsciiLetterOrDigit(c)||c=='-'||c=='_'))throw new InvalidDataException("Invalid identifier: "+id);
    }
    private static void AtomicText(string p,string s)
    {File.WriteAllText(p+".tmp",s);File.Move(p+".tmp",p,true);}
    private static string Output(string raw,string marker)
    {
        string p=Path.GetFullPath(raw);
        if(Directory.Exists(p) && Directory.EnumerateFileSystemEntries(p).Any() && !File.Exists(Path.Combine(p,marker)))throw new IOException("Choose a new output directory: "+p);
        RejectLinks(p);
        Directory.CreateDirectory(p);
        for(DirectoryInfo? d=new(p);d!=null;d=d.Parent)if(d.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new IOException("Linked output directory.");
        File.WriteAllText(Path.Combine(p,marker),Algorithm);return p;
    }
    internal static string StudyDirectory(string path,params string[] roots)
    {
        if(roots.Any(root=>Nested(path,root)||Nested(root,path)))throw new IOException("Choose a separate study output.");
        return Output(path,".classic-material-study");
    }
    private static void Save(Pixels p,string path)
    {using var bmp=QualityFilter.Image(p);bmp.Save(path+".tmp",ImageFormat.Png);File.Move(path+".tmp",path,true);}
    private static void Blit(Pixels target,Rectangle r,Pixels data)
    {
        for(int y=0;y<r.Height;y++)Buffer.BlockCopy(data.Data,y*r.Width*4,target.Data,target.At(r.X,r.Y+y),r.Width*4);
    }

    internal static int Run(string[] args)
    {
        if(args.Length<7)throw new ArgumentException("--art-profile Hybrid|Authentic|Vanilla LegacyContent ModernContent ClassicRoot CacheDir EvidenceDir [--intensity=0.8] [--owner=filelist.xml] [--skip=owner[/group]] [--material=owner/group:category] [--cache-only] [--transfer=B|C|D]");
        var profile=args[1];if(profile is not ("Hybrid" or "Vanilla" or "Authentic"))throw new ArgumentException(profile);
        string legacy=Path.GetFullPath(args[2]), modern=Path.GetFullPath(args[3]), classic=Path.GetFullPath(args[4]);
        string? experiment=args.Skip(7).SingleOrDefault(a=>a.StartsWith("--transfer=",StringComparison.Ordinal));
        if(experiment!=null && profile!="Hybrid")throw new ArgumentException("Transfer requires the experimental Hybrid profile.");
        bool release=experiment==null;
        string toolDir=Path.Combine(classic,"Source","Tools","LegacyAssetPipeline");
        var transfer=profile!="Hybrid"?null:new MaterialTransfer(experiment?.Substring(11)??"MaterialAware",Path.Combine(toolDir,release?"SurfaceLibrary.xml":"MaterialTransfer.xml"),legacy);
        var trustedFile=Path.Combine(toolDir,release?"MaterialCatalog.xml":"ArtPilot.xml");
        var rules=args.Skip(7).SingleOrDefault(a=>a.StartsWith("--rules=",StringComparison.Ordinal));
        var spec=XElement.Load(rules==null?trustedFile:Path.GetFullPath(rules.Substring(8)));
        string Attr(XElement x,string name)=>(string?)x.Attribute(name)??throw new InvalidDataException(name);
        string[] inputRoots=new[]{legacy,modern,classic}.Concat(args.Skip(7).Where(a=>a.StartsWith("--owner=")).Select(a=>Path.GetDirectoryName(Path.GetFullPath(a.Substring(8)))!)).ToArray();
        if(inputRoots.Any(root=>Nested(args[5],root)||Nested(args[6],root)||Nested(root,args[5])||Nested(root,args[6])) ||
            Nested(args[5],args[6])||Nested(args[6],args[5]))throw new IOException("Outputs must be separate from each other and from input trees.");
        if(rules!=null)
        {
            var trusted=XElement.Load(trustedFile);
            string Geometry(XElement c)=>string.Join("|",new[]{"owner","group","sheet","target","rect","packed","tag","scale","tile","sourceSha","baseSha"}.Select(k=>(string?)c.Attribute(k)??""))
                +"|"+string.Join("|",c.Elements("Keep").Select(e=>(string?)e.Attribute("rect")));
            var vanilla=new HashSet<string>(trusted.Descendants("Cell").Where(c=>Attr(c,"owner")=="Vanilla").Select(Geometry),StringComparer.Ordinal);
            if(spec.Descendants("Cell").Any(c=>Attr(c,"owner")=="Vanilla"&&!vanilla.Contains(Geometry(c))))throw new InvalidDataException("Unreviewed vanilla cell or altered protection.");
        }
        foreach(var cell in spec.Descendants("Cell"))
        {
            Token(Attr(cell,"group"));Token(Attr(cell,"category"));
            var sheet=Attr(cell,"sheet");var tag=Attr(cell,"tag");
            if(!sheet.EndsWith(".png",StringComparison.OrdinalIgnoreCase) || tag is not ("sprite" or "inventoryicon" or "deformablesprite" or "containedsprite" or "brokensprite" or "decorativesprite" or "railsprite" or "backgroundsprite" or "barrelsprite" or "wall"))
                throw new InvalidDataException("Only reviewed colour cells are eligible: "+sheet);
            string leaf=Path.GetFileName(sheet);
            bool iconAtlas=leaf is "InventoryIconAtlas.png" or "InventoryIconAtlas2.png" or "InGameItemIconAtlas.png";
            if(TextureQualityCatalog.IsControl(sheet) && !iconAtlas)throw new InvalidDataException("Technical graphic excluded: "+sheet);
        }
        foreach(var mat in spec.Descendants("Material"))Token(Attr(mat,"id"));
        string cache=Output(args[5],".classic-art-cache"),evidence=Output(args[6],".classic-art-preview");
        using var guard=new FileStream(Path.Combine(cache,"builder.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        var clock=Stopwatch.StartNew();
        var owners=new Dictionary<string,(string Dir,string Version)>();
        var skipped=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var overrides=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        double intensity=release?1:.82;bool cacheOnly=false;
        foreach(string arg in args.Skip(7))
        {
            if(arg.StartsWith("--owner="))
            {
                string p=Path.GetFullPath(arg.Substring(8));var xml=XElement.Load(p);
                owners.Add(OwnerIdentity(p,xml),(Path.GetDirectoryName(p)!,((string?)xml.Attribute("modversion"))??""));
            }
            else if(arg.StartsWith("--skip="))skipped.Add(arg.Substring(7));
            else if(arg.StartsWith("--intensity="))intensity=double.Parse(arg.Substring(12),CultureInfo.InvariantCulture);
            else if(arg.StartsWith("--material=")){var split=arg.Substring(11).Split(':');if(split.Length!=2)throw new ArgumentException(arg);overrides.Add(split[0],split[1]);}
            else if(arg.StartsWith("--rules=")||arg.StartsWith("--transfer="))continue;
            else if(arg=="--cache-only")cacheOnly=true;
            else throw new ArgumentException(arg);
        }
        if(!double.IsFinite(intensity)||intensity<0||intensity>1)throw new ArgumentOutOfRangeException(nameof(intensity));
        var materials=new Dictionary<string,LegacyTextureStylizer.Material>();
        var refHashes=new Dictionary<string,string>();
        foreach(var m in spec.Element("Materials")!.Elements("Material"))
        {
            string id=Attr(m,"id"), path=Under(legacy,Attr(m,"atlas"));var image=Pixels.Read(path);
            var rect=Rect(Attr(m,"rect"));var sample=QualityFilter.Crop(image,rect);
            var stats=LegacyTextureStylizer.Measure(sample);materials[id]=new(id,sample,stats,(double)m.Attribute("tone")!,(double)m.Attribute("grain")!,(double)m.Attribute("chroma")!);
            refHashes[id]=Hash(path)+m.ToString(SaveOptions.DisableFormatting);
            if(!cacheOnly)Save(sample,Path.Combine(evidence,"reference-"+id+".png"));
        }
        materials["unknown"]=materials["icon"] with { Id="unknown" };refHashes["unknown"]="fallback";
        var groups=spec.Element("Cells")!.Elements("Cell").Where(c=>transfer==null||transfer.Selected(c)).GroupBy(c=>(Owner:Attr(c,"owner"),Target:Attr(c,"target"))).ToArray();
        if(groups.Length>384)throw new InvalidDataException("Pilot atlas budget exceeded.");
        var walls=LegacyWallMaterials.Plan(legacy,modern).Select(w=>w.Slot).ToLookup(s=>s.Atlas,StringComparer.OrdinalIgnoreCase);
        var index=new XElement("ArtCache",new XAttribute("algorithm",release?BarotraumaLegacyRestoration.ArtCacheFormat.Algorithm:Algorithm),new XAttribute("profile",profile),new XAttribute("intensity",intensity.ToString("R",CultureInfo.InvariantCulture)));
        if(transfer!=null)index.Add(new XAttribute("transfer",transfer.Variant),new XAttribute("transferVersion",MaterialTransfer.Version));
        string idx=Path.Combine(cache,"index.xml");var prior=File.Exists(idx)?XElement.Load(idx):new XElement("ArtCache");
        // A failed generation must not leave a new set of atlas files behind on each retry.
        // Persist only the names we own. Keep the last published index usable until commit.
        string journalPath=Path.Combine(cache,"builder-pending.txt");
        var published=prior.Elements("Atlas").Select(e=>(string?)e.Attribute("file")??"").ToHashSet(StringComparer.Ordinal);
        void Retire(string name)
        {
            if(name.Length!=68||!name.EndsWith(".png",StringComparison.Ordinal)||!name[..64].All(Uri.IsHexDigit))return;
            string artifact=Under(cache,name);File.Delete(artifact);File.Delete(artifact+".tmp");
        }
        if(File.Exists(journalPath))
        {
            foreach(string item in File.ReadLines(journalPath))if(!published.Contains(item))Retire(item);
        }
        var pending=new HashSet<string>(published,StringComparer.Ordinal);
        AtomicText(journalPath,string.Join(Environment.NewLine,pending));
        var metrics=new List<object>();var used=new HashSet<string>();long bytes=0;int hits=0;
        var sourceHashes=new Dictionary<string,string>();
        string Digest(string path)=>sourceHashes.TryGetValue(path,out var saved)?saved:sourceHashes[path]=Hash(path);
        foreach(var group in groups)
        {
            var (owner,target)=group.Key;bool stock=owner=="Vanilla";
            if(skipped.Contains(owner)||!stock && !owners.ContainsKey(owner))continue;
            string root=stock?modern:owners[owner].Dir,baseFile=Under(stock?classic:root,target);
            var cells=group.Where(c=>!skipped.Contains(owner+"/"+Attr(c,"group"))).ToArray();
            if(cells.Length==0)continue;
            if(!stock && (!cells.All(c=>Attr(c,"version")==owners[owner].Version) || !File.Exists(baseFile)))continue;
            var inputs=cells.GroupBy(c=>Attr(c,"sheet")).ToArray();
            if(!File.Exists(baseFile)||Digest(baseFile)!=Attr(cells[0],"baseSha") ||
                inputs.Any(items=>!File.Exists(Under(root,items.Key))||Digest(Under(root,items.Key))!=Attr(items.First(),"sourceSha")))
            {Console.WriteLine("Authentic/native fallback (changed input): "+target);continue;}
            string Category(XElement c)=>overrides.GetValueOrDefault(owner+"/"+Attr(c,"group"),Attr(c,"category"));
            var signature=new StringBuilder(release?BarotraumaLegacyRestoration.ArtCacheFormat.Algorithm:Algorithm).Append('|').Append(profile).Append('|').Append(intensity.ToString("R",CultureInfo.InvariantCulture));
            if(transfer!=null)signature.Append(transfer.CacheSignature);
            foreach(var c in cells)signature.Append('|').Append(c.ToString(SaveOptions.DisableFormatting)).Append('|').Append(refHashes[Category(c)]);
            string key=Key(signature.ToString());string name=key+".png";string file=Path.Combine(cache,name);
            var entry=new XElement("Atlas",new XAttribute("owner",owner),new XAttribute("target",target),new XAttribute("baseSha",Digest(baseFile)),new XAttribute("key",key),new XAttribute("file",name));
            if(!stock)entry.Add(new XAttribute("version",owners[owner].Version));
            foreach(var input in inputs)entry.Add(new XElement("Input",new XAttribute("path",input.Key),new XAttribute("sha",Digest(Under(root,input.Key)))));
            var old=prior.Elements("Atlas").FirstOrDefault(n=>(string?)n.Attribute("key")==key);
            if(cacheOnly && old!=null && File.Exists(file) && Hash(file)==(string?)old.Attribute("sha"))hits++;
            else
            {
                var canvas=Pixels.Read(baseFile);
                var occupied=new List<Rectangle>();
                foreach(var input in inputs)
                {
                    var sheet=Pixels.Read(Under(root,input.Key));
                    foreach(var c in input)
                    {
                        var rect=Rect(Attr(c,"rect"));var packed=Rect((string?)c.Attribute("packed")??Attr(c,"rect"));
                        if(!QualityFilter.Bounds(sheet).Contains(rect)||!QualityFilter.Bounds(canvas).Contains(packed)||rect.Size!=packed.Size || occupied.Any(p=>p.IntersectsWith(packed)))throw new InvalidDataException("Overlapping/out of bounds "+target);
                        occupied.Add(packed);
                        if(stock && walls[input.Key].Any(w=>w.Rect.IntersectsWith(rect)))throw new InvalidDataException("Reserved Legacy wall "+input.Key);
                        var vanilla=QualityFilter.Crop(sheet,rect);var baseline=QualityFilter.Crop(canvas,packed);double scale=(double)c.Attribute("scale")!;
                        bool tile=(bool)c.Attribute("tile")!;
                        // External Authentic has no Classic redirect. Use an isolated Degrader pass only for Hybrid.
                        var m=materials[Category(c)];
                        var keep=c.Elements("Keep").Select(e=>Rect(Attr(e,"rect"))).ToArray();
                        var seed=baseline;
                        if(!stock && transfer==null && profile=="Hybrid" && intensity>0)
                        {
                            double ratio=m.Id switch { "organic"=>.78, "electrical"=>.62, "machine"=>.55, _=>.7 };
                            var filtered=QualityFilter.Apply(vanilla,new("pilot-external",ratio,0,0),tile);
                            for(int i=0;i<filtered.Data.Length;i+=4)
                                for(int ch=0;ch<3;ch++)filtered.Data[i+ch]=(byte)Math.Round(vanilla.Data[i+ch]+intensity*(filtered.Data[i+ch]-vanilla.Data[i+ch]));
                            seed=filtered;
                        }
                        string groupName=Attr(c,"group");string stem=groupName+"-"+rect.X+"-"+rect.Y;
                        var effective=new XElement(c);effective.SetAttributeValue("category",Category(c));
                        var result=transfer!=null?transfer.Apply(effective,baseline,vanilla,keep,tile,cacheOnly?null:evidence,stem,intensity):
                            profile=="Hybrid"?LegacyTextureStylizer.Adapt(seed,vanilla,m,intensity,scale,tile,keep):QualityFilter.Crop(baseline,QualityFilter.Bounds(baseline));
                        for(int i=0;i<result.Data.Length;i+=4)
                        {
                            if(profile=="Vanilla" && baseline.Data[i+3]!=0 && vanilla.Data[i+3]!=0)Buffer.BlockCopy(vanilla.Data,i,result.Data,i,3);
                            result.Data[i+3]=baseline.Data[i+3];
                            int x=(i/4)%rect.Width,y=(i/4)/rect.Width;
                            if((c.Attribute("packed")!=null && (x<2||y<2||x>=rect.Width-2||y>=rect.Height-2)) || baseline.Data[i+3]<224 || LegacyTextureStylizer.Protected(keep,x,y) && profile=="Hybrid")
                                Buffer.BlockCopy(baseline.Data,i,result.Data,i,3);
                        }
                        Blit(canvas,packed,result);
                        if(!cacheOnly)
                        {
                            Save(vanilla,Path.Combine(evidence,stem+"-stock.png"));Save(result,Path.Combine(evidence,stem+"-result.png"));
                            metrics.Add(new {group=groupName,stem,owner,input=input.Key,target,rect=Attr(c,"rect"),packed=packed.ToString(),category=m.Id,scale,tile,
                                reference=m.Style,vanilla=LegacyTextureStylizer.Measure(vanilla),output=LegacyTextureStylizer.Measure(result)});
                        }
                    }
                }
                if(pending.Add(name))AtomicText(journalPath,string.Join(Environment.NewLine,pending));
                Save(canvas,file);
            }
            bytes+=new FileInfo(file).Length;if(bytes>1536L*1024*1024)throw new InvalidDataException("Pilot exceeds disk budget.");
            entry.Add(new XAttribute("sha",Hash(file)));index.Add(entry);used.Add(name);
        }
        AtomicText(idx,index.ToString());
        foreach(string name in pending)if(!used.Contains(name))Retire(name);
        File.Delete(journalPath);
        var report=new {profile,intensity,elapsedMs=clock.ElapsedMilliseconds,peakWorkingSet=Process.GetCurrentProcess().PeakWorkingSet64,bytes,hits,atlases=used.Count,metrics};
        AtomicText(Path.Combine(evidence,cacheOnly?"cache-run.json":"measurements.json"),JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine($"{profile}: {used.Count} atlases, {metrics.Count} measured cells, {hits} cache hits, {bytes} bytes.");return 0;
    }
}
