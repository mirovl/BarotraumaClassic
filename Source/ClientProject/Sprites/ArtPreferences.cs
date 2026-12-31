using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Barotrauma;
using BarotraumaLegacyRestoration.Core;

namespace BarotraumaLegacyRestoration.Sprites;

internal static class ArtPreferences
{
    internal static string Home => Path.GetFullPath(Environment.GetEnvironmentVariable("BAROTRAUMA_CLASSIC_ART_HOME") ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"BarotraumaClassic","Art"));
    internal static string Profile { get; private set; }="Authentic";
    internal static bool Gentle { get; private set; }
    internal static bool Owners { get; private set; }
    internal static string Variant => Profile=="Hybrid" && Gentle?"Hybrid-Gentle":Profile;
    internal static string LocalCache=>Path.Combine(Home,Gentle?"Owners-Gentle":"Owners");
    private static string FileName=>Path.Combine(Home,"settings.xml");
    private static void Writable(string path)
    {
        for(DirectoryInfo? dir=new(Path.GetDirectoryName(path)!);dir!=null;dir=dir.Parent)
            if(dir.LinkTarget!=null)throw new IOException("Linked preferences directory.");
        if(new FileInfo(path).LinkTarget!=null)throw new IOException("Linked preferences file.");
    }
    private static void Write(string path,XElement xml)
    {
        Writable(path);Directory.CreateDirectory(Home);
        string temporary=Path.Combine(Home,Guid.NewGuid().ToString("N")+".tmp");
        try{using(var f=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None))xml.Save(f);File.Move(temporary,path,true);}
        finally{if(File.Exists(temporary))File.Delete(temporary);}
    }
    internal static void Load()
    {
        Profile="Authentic";Gentle=false;Owners=false;
        if(!File.Exists(FileName))return;
        try{
            Writable(FileName);
            if(new FileInfo(FileName).Length>4096)throw new IOException("Oversized preference file.");
            var doc=XElement.Load(FileName);
            string? p=(string?)doc.Attribute("profile");
            if(p is "Hybrid" or "Vanilla" or "Authentic")Profile=p;
            Gentle=(bool?)doc.Attribute("gentle")==true;Owners=(bool?)doc.Attribute("owners")==true;
        }catch(Exception e){LegacyLogger.Warning("Art preferences: "+e.Message);}
    }
    internal static void ExportActive()
    {
        var root=new XElement("ActiveArtPackages");
        foreach(var pack in ContentPackageManager.EnabledPackages.All.Where(p=>p!=ContentPackageManager.VanillaCorePackage))
        {
            if(string.IsNullOrEmpty(pack.Dir))continue;
            string directory=Path.GetFullPath(pack.Dir);
            if(string.Equals(directory,LegacyPaths.ModDir,StringComparison.OrdinalIgnoreCase))continue;
            string manifest=Path.Combine(directory,"filelist.xml");
            if(File.Exists(manifest))root.Add(new XElement("Package",new XAttribute("manifest",manifest)));
        }
        Write(Path.Combine(Home,"active.xml"),root);
    }
    internal static string Configure(string[] args)
    {
        if(args.Length==0)return ExperimentalArtCache.Status+" | "+Variant+" | external="+Owners+
            " | legacy_art_profile Authentic|Vanilla|Hybrid [normal|gentle] [mods-on|mods-off] | export";
        if(args.Length==1 && args[0].Equals("export",StringComparison.OrdinalIgnoreCase)){
            ExportActive();return Path.Combine(Home,"active.xml");
        }
        string? profile=new[]{"Authentic","Vanilla","Hybrid"}.FirstOrDefault(p=>p.Equals(args[0],StringComparison.OrdinalIgnoreCase));
        if(profile==null||args.Length>3)throw new ArgumentException("Expected Authentic, Vanilla or Hybrid.");
        bool gentle=Gentle,owners=Owners;
        foreach(string value in args.Skip(1))
            switch(value.ToLowerInvariant()){
                case "gentle":gentle=true;break;case "normal":gentle=false;break;
                case "mods-on":owners=true;break;case "mods-off":owners=false;break;
                default:throw new ArgumentException("Expected normal, gentle, mods-on or mods-off.");
            }
        var doc=new XElement("Art",new XAttribute("profile",profile),new XAttribute("gentle",gentle),new XAttribute("owners",owners));
        Write(FileName,doc);ActiveArtPackagesPatch.RequestProfile();
        return profile+" · "+(gentle?"gentle":"normal")+" · external="+owners;
    }
}
