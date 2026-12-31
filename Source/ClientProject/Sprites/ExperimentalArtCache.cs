using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Xml.Linq;
using Barotrauma;
using HarmonyLib;
using BarotraumaLegacyRestoration.Compatibility;
using BarotraumaLegacyRestoration.Core;

namespace BarotraumaLegacyRestoration.Sprites;

// Opt-in, local, read-only snapshot. No texture ownership and no per-frame file lookups.
internal static class ExperimentalArtCache
{
    private static readonly StringComparer Paths=OperatingSystem.IsWindows()?StringComparer.OrdinalIgnoreCase:StringComparer.Ordinal;
    private static volatile Dictionary<string,string> classic=new(Paths), external=new(Paths);
    private static XElement? manifest;
    private static string directory="";
    private static bool diagnostic;
    private static string summary="Authentic";
    internal static string Status=>external.Count==0?summary:summary+$" + {external.Count} external atlases";
    // Called only for an explicit trace query. The bound surface may differ from the resident Sprite.Texture.
    internal static string? BoundProfile(string path) =>
        classic.Values.Contains(path,Paths) || external.Values.Contains(path,Paths) ? (string?)manifest?.Attribute("profile") : null;
    internal static bool Enabled=>manifest!=null;

    private static string Resolve(string root,string relative)
    {
        if(Path.IsPathRooted(relative)||relative.Split('/','\\').Any(s=>s==".."||s=="."||s.Length==0||s.IndexOfAny(Path.GetInvalidFileNameChars())>=0))throw new InvalidDataException(relative);
        var full=Path.GetFullPath(Path.Combine(root,relative));
        for(FileSystemInfo? f=new FileInfo(full); f!=null; f=f is DirectoryInfo d?d.Parent:((FileInfo)f).Directory)
            if(f.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new IOException("Linked art input.");
        return full;
    }
    private static string Hash(string path)
    {
        using var s=File.OpenRead(path);if (s.Length>64L*1024*1024)throw new IOException("Oversized art input.");
        return Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant();
    }
    private static (int Width,int Height) AtlasSize(string path)
    {
        Span<byte> header=stackalloc byte[24];
        using var input=File.OpenRead(path);input.ReadExactly(header);
        if(!header[..8].SequenceEqual(new byte[]{137,80,78,71,13,10,26,10})||!header[12..16].SequenceEqual("IHDR"u8))
            throw new InvalidDataException("Art atlas is not a PNG.");
        int w=System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header[16..]);
        int h=System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header[20..]);
        if(w<=0||h<=0||w>16384||h>16384||(long)w*h>32L*1024*1024)throw new IOException("Art atlas size exceeds pilot limit.");
        return (w,h);
    }
    internal static bool OwnsExternalOutput(string path)=>external.Count!=0 && external.ContainsValue(path);
    internal static void Clear(){manifest=null;directory="";classic=new(Paths);external=new(Paths);summary="Authentic";}
    internal static void Activate()
    {
        Clear();
        ArtPreferences.Load();
        string? input=Environment.GetEnvironmentVariable("BAROTRAUMA_CLASSIC_ART_CACHE");
        diagnostic=!string.IsNullOrEmpty(input);
        if(!diagnostic){
            if(ArtPreferences.Profile=="Authentic")return;
            input=Path.Combine(LegacyPaths.ContentDir,"ArtProfiles",ArtPreferences.Variant);
        }
        try
        {
            directory=Path.GetFullPath(input!);
            var path=Resolve(directory,"index.xml");if(new FileInfo(path).Length>256*1024)throw new InvalidDataException("Index too large.");
            var doc=XElement.Load(path);
            if(doc.Name!="ArtCache" || doc.Elements().Count()>384)throw new InvalidDataException("Unknown art index.");
            if(diagnostic)
            {
                if((string?)doc.Attribute("algorithm") is not (ArtCacheFormat.Algorithm or "hybrid-2"))
                    throw new InvalidDataException("Unknown diagnostic art algorithm.");
            }
            else if(!MatchesRelease(doc,ArtPreferences.Profile))
                throw new InvalidDataException("Profile or material-transfer revision mismatch.");
            manifest=doc;
            classic=Read(true,doc,directory);RefreshOwners();
            summary=$"{(string?)doc.Attribute("profile")} ({classic.Count} Classic atlas bindings)";
        }
        catch(Exception ex){Clear();LegacyLogger.Warning("Art cache inactive: "+ex.Message);}
    }
    private static bool MatchesRelease(XElement doc,string requested)
    {
        if(doc.Name!="ArtCache" || (string?)doc.Attribute("algorithm")!=ArtCacheFormat.Algorithm ||
           (string?)doc.Attribute("profile")!=requested)return false;
        if(requested=="Vanilla")return (double?)doc.Attribute("intensity")==1 && doc.Attribute("transfer")==null;
        return requested=="Hybrid" && (string?)doc.Attribute("transfer")==ArtCacheFormat.Transfer &&
            (string?)doc.Attribute("transferVersion")==ArtCacheFormat.TransferVersion &&
            (double?)doc.Attribute("intensity")==(ArtPreferences.Gentle?.55:1);
    }
    internal static void RefreshOwners()
    {
        if(manifest==null)return;
        try {
            if(diagnostic){external=Read(false,manifest,directory);return;}
            external=new(Paths);
            if(!ArtPreferences.Owners || ArtPreferences.Profile!="Hybrid")return;
            ArtPreferences.ExportActive();
            string folder=ArtPreferences.LocalCache;
            if(!File.Exists(Path.Combine(folder,"index.xml")))return;
            string index=Resolve(folder,"index.xml");
            if(new FileInfo(index).Length>256*1024)throw new InvalidDataException("Local cache index too large");
            var doc=XElement.Load(index);
            if(!MatchesRelease(doc,"Hybrid") || doc.Elements().Count()>48)return;
            external=Read(false,doc,folder);
        }
        catch(Exception ex){external=new(Paths);LegacyLogger.Warning("External art inactive: "+ex.Message);}
    }
    private static Dictionary<string,string> Read(bool vanilla,XElement index,string folder)
    {
        var next=new Dictionary<string,string>(Paths);
        var hashes=new Dictionary<string,string>(Paths);
        string Digest(string f)=>hashes.TryGetValue(f,out var h)?h:hashes[f]=Hash(f);
        var active=new Dictionary<string,System.Collections.Generic.List<ContentPackage>>(StringComparer.Ordinal);
        if(!vanilla && index.Elements("Atlas").Any(e=>(string?)e.Attribute("owner")!="Vanilla"))
        {
            foreach(var p in ContentPackageManager.EnabledPackages.All){
                if(p==ContentPackageManager.VanillaCorePackage || string.IsNullOrEmpty(p.Dir))continue;
                try
                {
                    string manifestPath=Resolve(p.Dir,"filelist.xml");
                    if(new FileInfo(manifestPath).Length>4*1024*1024)continue;
                    string id;
                    if(p.UgcId.TryUnwrap(out var ugc))id=ugc.StringRepresentation;
                    else{
                        var header=XElement.Load(manifestPath);
                        id=ulong.TryParse((string?)header.Attribute("steamappid"),out var dlc) && dlc>0?"dlc-"+dlc:"local-"+Digest(manifestPath)[..24];
                    }
                    if(!active.TryGetValue(id,out var entries))active.Add(id,entries=new());
                    entries.Add(p);
                }
                catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Xml.XmlException or ArgumentException)
                { LegacyLogger.Warning("Skipped art owner "+p.Name+": "+e.Message); }
            }
        }
        foreach(var entry in index.Elements("Atlas"))
        {
            string owner=(string?)entry.Attribute("owner")??"";
            if((owner=="Vanilla")!=vanilla)continue;
            try
            {
                string root=LegacyPaths.ModDir, sourceRoot=Path.Combine(Environment.CurrentDirectory,"Content");
                if(!vanilla)
                {
                    if(!active.TryGetValue(owner,out var matches) || matches.Count!=1 || matches[0].ModVersion!=(string?)entry.Attribute("version"))continue;
                    var pack=matches[0];
                    root=sourceRoot=pack.Dir;
                }
                string target=(string)entry.Attribute("target")!;
                if(!target.EndsWith(".png",StringComparison.OrdinalIgnoreCase))continue;
                if(vanilla && !(target.StartsWith("Content/Legacy/",StringComparison.Ordinal) || target.StartsWith("Content/IconQuality/",StringComparison.Ordinal)))continue;
                string original=Resolve(root,target);
                var inputs=entry.Elements("Input").ToArray();
                if(inputs.Length is 0 or >64 || Digest(original)!=(string?)entry.Attribute("baseSha") ||
                   inputs.Any(n=>Digest(Resolve(sourceRoot,(string)n.Attribute("path")!))!=(string?)n.Attribute("sha")))continue;
                string key=(string)entry.Attribute("key")!;
                if(key.Length!=64||!key.All(Uri.IsHexDigit)||(string?)entry.Attribute("file")!=key+".png")continue;
                string picture=Resolve(folder,key+".png");
                if(Digest(picture)!=(string?)entry.Attribute("sha") || AtlasSize(picture)!=AtlasSize(original))continue;
                next.Add(original,picture);
            }
            catch(Exception ex){LegacyLogger.Warning("Skipped art atlas: "+ex.Message);}
        }
        return next;
    }
    internal static string ForClassic(string path)=>classic.Count!=0 && classic.TryGetValue(Path.GetFullPath(path),out var hit)?hit:path;
    internal static bool TryExternal(string path,out string replacement)
    {
        replacement=string.Empty;
        if(external.Count==0)return false;
        try {if(external.TryGetValue(Path.GetFullPath(path),out var hit)){replacement=hit;return true;}}
        catch(ArgumentException){} catch(NotSupportedException){}
        return false;
    }
}

[HarmonyPatch(typeof(CompatibilityManager), nameof(CompatibilityManager.AfterContentSort))]
internal static class ActiveArtPackagesPatch
{
    internal static volatile bool Pending;
    private static int profile;
    internal static void RequestProfile()=>System.Threading.Interlocked.Exchange(ref profile,1);
    internal static bool ConsumeProfile()=>System.Threading.Interlocked.Exchange(ref profile,0)!=0;
    private static void Postfix()
    {
        if(ExperimentalArtCache.Enabled)Pending=true;
    }
}

// Native queue is drained on the game thread between frames, including during loading.
// A content-sort callback can run on a worker while the game thread waits for that worker.
[HarmonyPatch(typeof(CrossThread), nameof(CrossThread.ProcessTasks))]
internal static class FlushArtPackagesPatch
{
    private static void Postfix()
    {
        if(!MainThreadDispatcher.IsMainThread)return;
        if(ActiveArtPackagesPatch.ConsumeProfile()){
            ActiveArtPackagesPatch.Pending=false;
            LegacySpriteManager.ChangeArtProfile();
            return;
        }
        if(!ActiveArtPackagesPatch.Pending)return;
        ActiveArtPackagesPatch.Pending=false;
        if(!ExperimentalArtCache.Enabled)return;
        LegacySpriteManager.RefreshArtOwners();
    }
}
