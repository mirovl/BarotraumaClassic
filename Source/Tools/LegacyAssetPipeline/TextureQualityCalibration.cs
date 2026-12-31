using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;
using Pixels=LegacyAssetPipeline.LegacyWallMaterials.Pixels;
using Cell=LegacyAssetPipeline.TextureQualityCatalog.Cell;

namespace LegacyAssetPipeline;

internal static class TextureQualityCalibration
{
    internal record Fit(QualityFilter.Method Method, QualityFilter.Stats Reference);
    private record Pair(string Family,string Name,string Old,string OldId,string Modern,string Id);
    private static readonly Pair[] Pairs={
        new("machine","Reactor","Items/Reactor/reactor.png","nuclearreactor","Items/Reactor/reactor.png","reactor1"),
        new("machine","Engine","Items/Engine/engine.png","engine","Items/Engine/Engines.png","engine"),
        new("console","Terminal","Items/machines.png","navigationterminal","Items/Command/CommandDevices.png","navterminal"),
        new("container","Cabinet","Items/Containers/locker.png","steelcabinet","Items/Containers/containers.png","mediumsteelcabinet"),
        new("weapon","SMG","Items/Weapons/weapons.png","revolver","Items/Weapons/weapons_new.png","smg"),
        new("furniture","Hospital bed","Map/structures2.png","bunk","Map/Outposts/Art/MedBayAssets.png","opdecohospitalbed"),
        new("tool","Cutter","Items/Tools/tools.png","plasmacutter","Items/Tools/tools.png","plasmacutter"),
        new("suit","Suit","Items/Diving/DivingSuit.png","divingsuit","Items/Diving/Combat_DivingSuit_Items.png","combatdivingsuit"),
        new("outpost","Outpost","Items/Containers/crates.png","metalcrate","Map/Outposts/Art/GenericAssets2.png","metalbox1"),
        new("structure","Wall","Map/testroom.png","cleanbgwall","Map/backgroundwalls1.png","ffwallc1"),
        new("wreck","Wreck hull","Map/testroom.png","topwallheavy","Items/Shipwrecks/ExteriorWallsAWrecked.png","shella0degwrecked"),
        new("ruin","Ruin","Map/ruins.png","ruinwallhorizontal","Map/AlienWallSet1.png","ruinwallhorizontal"),
        new("biome","Ice wall","Map/iceWall.png","","Map/Biomes/ColdCaverns/LevelWall.png",""),
        new("creature","Mudraptor","Characters/Crawler/crawler.png","crawler0","Characters/Mudraptor/Mudraptor.png","mudraptordefaultragdoll0"),
        new("creature","Pet","Characters/Crawler/crawler.png","crawler1","Characters/Pets/pets.png","orangeboydefaultragdoll0"),
        new("machine","Power distributor","Items/Electricity/junctionbox.png","junctionbox","Items/Electricity/PowerDistributor.png","powerdistributor"),
        new("machine","Valve","Items/Pump/smallpump.png","smallpump","Items/Pump/Pumps2.png","valve"),
        new("console","Surveillance","Items/machines.png","sonarmonitor","Items/Command/CommandDevices.png","surveillancecenter"),
        new("container","Suit locker","Items/Containers/cabinets.png","medicinecabinet","Items/Containers/DivingSuitLocker.png","divingsuitlocker2"),
        new("container","Load device","Items/Containers/crates.png","chemicalcrate","Items/Containers/UnitLoadDevice.png","unitloaddevice"),
        new("weapon","Hand cannon","Items/Weapons/weapons.png","revolver","Items/Jobgear/TalentGear.png","handcannon"),
        new("weapon","Coilgun","Items/Weapons/railgunbase.png","railgun","Items/Weapons/Turrets.png","coilgun"),
        new("weapon","Rifle","Items/Weapons/weapons.png","harpoongun","Items/Weapons/weapons_new.png","rifle"),
        new("tool","Welder","Items/Tools/tools.png","weldingtool","Items/Tools/tools.png","weldingtool"),
        new("tool","Wrench","Items/Tools/tools.png","wrench","Items/Tools/tools.png","wrench"),
        new("suit","Harness","Items/Jobgear/securitygear.png","bodyarmor","Items/Jobgear/Mechanic/safetyharness.png","bodyarmor"),
        new("suit","PUCS","Items/Diving/DivingSuit.png","divingsuit","Items/Jobgear/Engineer/PUCS_Items.png","pucs"),
        new("outpost","Freezer","Items/Containers/cabinets.png","toxiccabinet","Map/Outposts/Art/AdminResidentAssets.png","opfreezer"),
        new("outpost","Crane","Items/machines.png","deconstructor","Map/Outposts/Art/TunnelWalls.png","opdecocrane"),
        new("furniture","Workbench","Map/structures2.png","bunk","Map/Outposts/Art/EngineerColonyModule2.png","workbench"),
        new("furniture","Prison bed","Map/structures2.png","bunk","Map/Outposts/Art/Storage.png","opdecoprisonbed"),
        new("structure","Concrete panel","Map/testroom.png","roughbgwall","Map/backgroundwalls3.png","concretewall1"),
        new("structure","External fin","Map/testroom.png","largeverticalback","Map/FinsA.png","finabodyedge01"),
        new("wreck","Wreck vent","Map/structures2.png","pipesbackground","Items/Shipwrecks/DecorativeVentilationWrecked.png","ventpipea1wrecked"),
        new("ruin","Ruin background","Map/ruins.png","ruinbackcarvings","Map/AlienBackground1.png","ruinback1"),
        new("ruin","Ruin pillar","Map/ruins.png","ruinwallvertical","Map/AlienWallSet2.png","endruinwallheavyvertical"),
        new("biome","Ridge rock","Map/iceWall.png","","Map/Biomes/EuropanRidge/LevelWall.png",""),
        new("creature","Spine","Characters/Tigerthresher/tigerthresher.png","tigerthresher0","Characters/Spineling/Spineling.png","spinelingdefaultragdoll1"),
        new("creature","Broodmother","Characters/Crawler/crawler.png","crawler2","Characters/Crawlerbroodmother/crawlerbroodmother.png","crawlerbroodmotherdefaultragdoll5")
    };
    private static Cell Pick(TextureQualityCatalog cat,string file,string id,Pixels bitmap)
    {
        if(id=="")
        {
            float scale=1;
            if(cat.BySheet.TryGetValue(file,out var surfaces))
            {
                var walls=surfaces.Where(c=>c.Tag=="wall" && !c.Protected).ToArray();
                if(walls.Length>0) { scale=walls.Min(c=>c.Scale); }
            }
            return new Cell("surface sample",file,new Rectangle(0,0,Math.Min(256,bitmap.Width),Math.Min(256,bitmap.Height)),scale,false,true,"surface");
        }
        if(cat.BySheet.TryGetValue(file,out var cells))
        {
            var hit=cells.FirstOrDefault(c=>c.Id==id && !c.Protected && c.Tag!="brokensprite");
            if(hit!=null){return hit;}
        }
        throw new InvalidDataException($"Missing calibration crop {file} {id}");
    }
    private static Pixels Resize(Pixels p,int longEdge)
    {
        using var img=QualityFilter.Image(p);
        double scale=(double)longEdge/Math.Max(p.Width,p.Height);
        using var b=new Bitmap(Math.Max(3,(int)Math.Round(p.Width*scale)),Math.Max(3,(int)Math.Round(p.Height*scale)),PixelFormat.Format32bppArgb);
        using(var g=Graphics.FromImage(b))
        using(var attr=new ImageAttributes())
        {
            attr.SetWrapMode(WrapMode.TileFlipXY);
            g.CompositingMode=CompositingMode.SourceCopy;
            g.InterpolationMode=InterpolationMode.Bilinear;
            g.PixelOffsetMode=PixelOffsetMode.Half;
            g.DrawImage(img,new Rectangle(0,0,b.Width,b.Height),0,0,p.Width,p.Height,GraphicsUnit.Pixel,attr);
        }
        return new Pixels(b);
    }
    internal static QualityFilter.Stats DisplayMeasure(Pixels pixels,float scale) =>
        QualityFilter.Measure(Resize(pixels,Math.Max(1,(int)Math.Round(Math.Max(pixels.Width,pixels.Height)*scale))));

    internal static Dictionary<string,Fit> Run(string legacy,string modern,TextureQualityCatalog modernCatalog,string? evidence,string? previous,string? shipped=null)
    {
        var oldCatalog=new TextureQualityCatalog(legacy,true);
        var stats=new List<object>();
        var sums=new Dictionary<string,double[]>();
        var halfDensityErasesDetail=new Dictionary<string,bool>();
        var refs=new Dictionary<string,List<QualityFilter.Stats>>();
        var pictures=new List<(Pair Pair,Pixels[] Columns,int Common,Rectangle Crop)>();
        var redirects=previous==null ? null : XDocument.Load(Path.Combine(previous,"Content/Legacy/sprite_manifest.xml"))
            .Descendants("Redirect").ToDictionary(e=>(string)e.Attribute("modernPath")!,e=>(string)e.Attribute("legacyPath")!,StringComparer.OrdinalIgnoreCase);
        foreach(var pair in Pairs)
        {
            var a=Pixels.Read(Path.Combine(legacy,pair.Old));var b=Pixels.Read(Path.Combine(modern,pair.Modern));
            var l=Pick(oldCatalog,pair.Old,pair.OldId,a);var m=Pick(modernCatalog,pair.Modern,pair.Id,b);
            var original=QualityFilter.Crop(a,l.Rect);var stock=QualityFilter.Crop(b,m.Rect);
            int common=Math.Max(8,(int)Math.Round(Math.Max(stock.Width,stock.Height)*m.Scale));
            var reference=QualityFilter.Measure(Resize(original,common));
            var near=QualityFilter.Measure(Resize(original,Math.Max(12,common/2)));
            if(!sums.TryGetValue(pair.Family,out var scores)){sums[pair.Family]=scores=new double[QualityFilter.Candidates.Length];refs[pair.Family]=new();}
            refs[pair.Family].Add(reference);
            halfDensityErasesDetail.TryAdd(pair.Family,true);
            var candidates=new Pixels[scores.Length];
            for(int i=0;i<scores.Length;i++)
            {
                var method=QualityFilter.Candidates[i];
                var trial=QualityFilter.Apply(stock,QualityFilter.ForScale(method,m.Scale),m.Tile);candidates[i]=trial;
                var atOne=QualityFilter.Measure(Resize(trial,common));
                var atHalf=QualityFilter.Measure(Resize(trial,Math.Max(12,common/2)));
                // Extend the search towards finer material only where every analogue loses at least
                // half its measured interior detail at half density. This avoids one sharp engraving
                // overriding softer surfaces in a family such as cabinets.
                if (method.Name=="screen-half" && (reference.InteriorBand<=0 || atOne.InteriorBand*2>=reference.InteriorBand))
                { halfDensityErasesDetail[pair.Family]=false; }
                double score=QualityFilter.Distance(atOne,reference)+0.55*QualityFilter.Distance(atHalf,near);
                double blocks=method.Name=="jpeg85"?QualityFilter.BlockError(trial,stock):0;
                bool transparent=method.Name=="jpeg85" && Enumerable.Range(0,stock.Width*stock.Height).Any(k=>stock.Data[4*k+3]!=255);
                bool allowed=!transparent && (method.Name!="jpeg85" || blocks<0.25 && !m.Tile);
                // Favor the less destructive method for practically tied world-space scores.
                scores[i]+=allowed ? score+0.04*(1-method.Ratio) : 10000;

                if(evidence!=null){stats.Add(new{pair.Name,pair.Family,legacy=l,modern=m,legacyDensity=1/l.Scale,modernDensity=1/m.Scale,
                    nominalWorldWidth=m.Rect.Width*m.Scale,common,method,legacyNative=QualityFilter.Measure(original),modernNative=QualityFilter.Measure(stock),
                    reference,atOne,atHalf,score,blocks,allowed});}
            }
            if(evidence!=null)
            {
                var old=stock;
                if(redirects!=null && redirects.TryGetValue(pair.Modern,out var path))
                {old=QualityFilter.Crop(Pixels.Read(Path.Combine(previous!,"Content/Legacy",path)),m.Rect);}
                pictures.Add((pair,new[]{original,stock,old}.Concat(candidates).ToArray(),common,m.Rect));
            }
        }
        var result=new Dictionary<string,Fit>();
        foreach(var (family,scores) in sums)
        {
            // Select in calibrated screen space, extending the grid for consistently sharper references.
            // Compare all older methods above as controls. The release brief specifically targets the softer materials.
            int best=Enumerable.Range(0,scores.Length).Where(i=>QualityFilter.Candidates[i].Name.StartsWith("screen-") &&
                (QualityFilter.Candidates[i].Ratio<=0.5 ||
                 (QualityFilter.Candidates[i].Ratio<1 && halfDensityErasesDetail[family])))
                .MinBy(i=>scores[i]);
            var samples=refs[family];
            result[family]=new(QualityFilter.Candidates[best],new(samples.Average(v=>v.HighFrequency),samples.Average(v=>v.Gradient),
                samples.Average(v=>v.FineEdges),samples.Average(v=>v.ToneSteps),samples.Average(v=>v.Edge90),samples.Average(v=>v.InteriorBand),samples.Average(v=>v.InteriorFraction)));
        }
        if(evidence!=null)
        {
            Directory.CreateDirectory(evidence);
            var options=new JsonSerializerOptions{WriteIndented=true};
            File.WriteAllText(Path.Combine(evidence,"measurements.json"),JsonSerializer.Serialize(stats,options));
            File.WriteAllText(Path.Combine(evidence,"profiles.json"),JsonSerializer.Serialize(result,options));
            foreach(bool native in new[]{false,true})
            for(int start=0;start<pictures.Count;start+=5)
            {
                int count=Math.Min(5,pictures.Count-start);
                int columns=shipped==null?7:8;
                using var sheet=new Bitmap(columns*151,30+count*120);
                using var g=Graphics.FromImage(sheet);g.Clear(Color.FromArgb(31,35,38));
                using var font=new Font("Segoe UI",9);
                string[] titles={"Legacy","Vanilla","Prior Classic","Weak","Medium","Strong","Family trial","Shipped"};
                for(int c=0;c<columns;c++){g.DrawString(titles[c],font,Brushes.White,c*151+3,4);}
                for(int j=0;j<count;j++)
                {
                    var row=pictures[start+j];int best=Array.IndexOf(QualityFilter.Candidates,result[row.Pair.Family].Method);
                    var indices=new[]{0,1,2,4,5,6,3+best};
                    int y=26+j*120;g.DrawString(row.Pair.Name+"  /  "+result[row.Pair.Family].Method.Name,font,Brushes.White,3,y);
                    for(int c=0;c<columns;c++)
                    {
                        Pixels v;
                        if(c==7)
                        {
                            var route=XDocument.Load(Path.Combine(shipped!,"sprite_manifest.xml")).Descendants("Redirect")
                                .FirstOrDefault(e=>string.Equals((string?)e.Attribute("modernPath"),row.Pair.Modern,StringComparison.OrdinalIgnoreCase));
                            string src=route==null?Path.Combine(modern,row.Pair.Modern):Path.Combine(shipped!,(string)route.Attribute("legacyPath")!);
                            v=QualityFilter.Crop(Pixels.Read(src),row.Crop);
                        }
                        else {v=row.Columns[indices[c]];}
                        using var tile=QualityFilter.Image(native?v:Resize(v,row.Common));
                        int w=Math.Min(tile.Width,147),h=Math.Min(tile.Height,96);
                        var crop=new Rectangle((tile.Width-w)/2,(tile.Height-h)/2,w,h);
                        g.DrawImage(tile,new Rectangle(151*c+(151-w)/2,y+20+(96-h)/2,w,h),crop,GraphicsUnit.Pixel);
                    }
                }
                sheet.Save(Path.Combine(evidence,$"{(native?"native":"world")}-{start/5+1}.png"),ImageFormat.Png);
            }
        }
        return result;
    }
}
