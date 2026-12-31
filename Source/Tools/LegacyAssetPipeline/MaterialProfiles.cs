using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Xml.Linq;
using Pixels = LegacyAssetPipeline.LegacyWallMaterials.Pixels;

namespace LegacyAssetPipeline;

// Scores describe evidence for a coating, not the physical composition of an item.
internal sealed class MaterialProfiles
{
    internal sealed record Surface(string Donor, bool Rough, double Strength);
    private sealed record Swatch(Surface Surface, MaterialTransfer.Donor Donor, int[] Quilt);
    private const int Period=96;
    private readonly Dictionary<string, Swatch> library = new();
    internal MaterialProfiles(Dictionary<string,MaterialTransfer.Donor> donors, XElement spec)
    {
        foreach (var node in spec.Elements("Donor"))
        {
            string id=(string)node.Attribute("id")!;
            var donor=donors[id];
            var surface=new Surface(id,(string?)node.Attribute("method")=="C",(double)node.Attribute("strength")!);
            var mask=Enumerable.Repeat((byte)255,Period*Period).ToArray();
            var guide=Enumerable.Repeat((float)donor.Mean,mask.Length).ToArray();
            var quilt=MaterialQuilting.Build(donor,new Rectangle(0,0,Period,Period),mask,guide,Period,donor.UnitSize,0,97);
            library.Add(id,new(surface,donor,quilt));
        }
    }
    internal Surface Profile(string id)=>library[id].Surface;

    // Reject the transparent border, strong embedded linework and high-contrast markings in a donor.
    // Micro-patches never copy a full equipment feature, glyph or fastener group.
    internal static Pixels Interior(Pixels source,int size)
    {
        size=Math.Min(size,Math.Min(source.Width,source.Height));
        double best=double.MaxValue; Rectangle chosen=Rectangle.Empty;
        for(int y=0;y<=source.Height-size;y+=Math.Max(1,size/4))
        for(int x=0;x<=source.Width-size;x+=Math.Max(1,size/4))
        {
            double sum=0,squared=0,edge=0;bool opaque=true;
            for(int j=0;j<size && opaque;j++)for(int i=0;i<size;i++)
            {
                int k=source.At(x+i,y+j);
                if(source.Data[k+3]<240){opaque=false;break;}
                double v=MaterialTransfer.Light(source.Data,k);
                sum+=v;squared+=v*v;
                if(i>0)edge+=Math.Max(0,Math.Abs(v-MaterialTransfer.Light(source.Data,k-4))-20);
                if(j>0)edge+=Math.Max(0,Math.Abs(v-MaterialTransfer.Light(source.Data,k-source.Width*4))-20);
            }
            if(!opaque)continue;
            double n=size*size,mean=sum/n;
            if(mean<15||mean>239)continue;
            double score=edge/n*3+Math.Abs(Math.Sqrt(Math.Max(0,squared/n-mean*mean))-11);
            if(score<best){best=score;chosen=new(x,y,size,size);}
        }
        if(chosen.IsEmpty)throw new System.IO.InvalidDataException("No opaque donor interior");
        return QualityFilter.Crop(source,chosen);
    }
    private static double Clamp(double x)=>Math.Clamp(x,0,1);
    private static byte Byte(double x)=>(byte)Math.Clamp((int)Math.Round(x),0,255);

    private static string? Select(string family,string purpose,double l,double saturation,double red,double blue,double grain)
    {
        if(family=="unknown")return null;
        if(family is "rubber" or "polymer" or "glass" or "shell")return family;
        if(family=="metal")return grain>9?"steel":"clean";
        if(family=="organic")return purpose.Contains("shell")||purpose.Contains("carapace")?"shell":grain>9?"hide":"flesh";
        if(family=="rock")return purpose.Contains("ice")?"ice":"stone";
        if(family=="ruin")return "ruin";
        if(family=="mineral")return "stone";
        if(family=="cloth")return "cloth";
        if(family=="suit")return l<70?"rubber":"cloth";
        if(family=="medical")return saturation<32&&l>145?"glass":"polymer";
        if(grain>5 && red>blue+19 && l<155 && saturation>25)return "patina";
        if(grain>10 && (purpose.Contains("wreck")||purpose.Contains("broken")||purpose.Contains("rust")))return "industrial";
        if(l<47 && grain<9)return "rubber";
        if(saturation>28)return "paint";
        if(family=="terminal" && l>135 && grain<4)return "glass";
        if(family=="electrical" && grain<4)return "polymer";
        return grain>9?"steel":"clean";
    }
    internal Pixels Apply(XElement cell,Pixels baseline,Pixels stock,string family,Rectangle[] keep,bool tile,double intensity)
    {
        var result=QualityFilter.Crop(baseline,QualityFilter.Bounds(baseline));
        if(intensity<=0||family=="unknown")return result;
        string purpose=((string?)cell.Attribute("group")??"").ToLowerInvariant();
        int w=stock.Width,h=stock.Height;
        double scale=(double)cell.Attribute("scale")!;
        bool icon=(string?)cell.Attribute("tag")=="inventoryicon";
        var form=MaterialTransfer.Illumination(stock,Math.Clamp((int)Math.Round(6/Math.Max(.3,scale)),3,19),tile);
        var local=MaterialTransfer.Illumination(stock,2,tile);
        var coverage=new byte[w*h];
        var selected=new byte[w*h];
        var used=new Dictionary<string,byte>();
        var swatches=new List<Swatch>();
        for(int y=0;y<h;y++)for(int x=0;x<w;x++)
        {
            int q=y*w+x,i=q*4;
            if(baseline.Data[i+3]<240||stock.Data[i+3]<240||LegacyTextureStylizer.Protected(keep,x,y))continue;
            double l=MaterialTransfer.Light(stock.Data,i);
            byte b=stock.Data[i],g=stock.Data[i+1],r=stock.Data[i+2];
            int sat=Math.Max(r,Math.Max(g,b))-Math.Min(r,Math.Min(g,b));
            double grain=Math.Abs(local[q]-form[q]),edge=Math.Abs(local[q]-l);
            double confidence=Clamp((33-edge)/23)*Clamp((l-8)/28)*Clamp((245-l)/32);
            if(sat>76)confidence*=Clamp((145-sat)/69d);
            if(tile)confidence*=Clamp(Math.Min(Math.Min(x,w-1-x),Math.Min(y,h-1-y))/10d);
            if(confidence<.15)continue;
            string? id=Select(family,purpose,local[q],sat,r,b,grain);
            if(id==null)continue;
            if(!used.TryGetValue(id,out byte slot)){slot=(byte)swatches.Count;swatches.Add(library[id]);used.Add(id,slot);}
            selected[q]=slot;coverage[q]=Byte(255*confidence);
        }
        for(int slot=0;slot<swatches.Count;slot++)
        {
            var sw=swatches[slot];var donor=sw.Donor;
            var layer=QualityFilter.Crop(baseline,QualityFilter.Bounds(baseline));
            for(int y=0;y<h;y++)for(int x=0;x<w;x++)
            {
                int q=y*w+x,i=q*4;
                byte a=selected[q]==slot?coverage[q]:(byte)0;
                layer.Data[i+3]=a;if(a==0)continue;
                // Mirrored quilt sampling avoids a jump at the edge of a synthesized swatch.
                int Fold(int v){v%=Period*2;return v<Period?v:Period*2-1-v;}
                int patch=sw.Quilt[Fold(y)*Period+Fold(x)];
                int flat=donor.At((int)(x/donor.UnitSize),(int)(y/donor.UnitSize));
                double quilt=sw.Surface.Rough?1:.69;
                double ld=MaterialTransfer.Light(donor.Image.Data,patch)*quilt+MaterialTransfer.Light(donor.Image.Data,flat)*(1-quilt);
                double l=MaterialTransfer.Light(stock.Data,i);
                double texture=36*Math.Tanh((ld-donor.Mean)/Math.Max(12,donor.Contrast)/2.2);
                for(int ch=0;ch<3;ch++)
                {
                    double tint=quilt*donor.Image.Data[patch+ch]+(1-quilt)*donor.Image.Data[flat+ch]-ld;
                    layer.Data[i+ch]=Byte(.86*form[q]+.14*donor.Mean+.77*(local[q]-form[q])+.48*(l-local[q])+texture+.42*tint+.85*(stock.Data[i+ch]-l));
                }
            }
            if(!sw.Surface.Rough)
            {
                double ratio=icon?.34:Math.Clamp(.46*scale+.19,.30,.78);
                layer=QualityFilter.Apply(layer,new("material-D",ratio,0,0),tile,tile);
            }
            for(int q=0;q<coverage.Length;q++)
            {
                if(selected[q]!=slot||coverage[q]==0)continue;
                double blend=intensity*sw.Surface.Strength*coverage[q]/255d*(icon?.77:1);
                for(int ch=0;ch<3;ch++){int i=q*4+ch;result.Data[i]=Byte(baseline.Data[i]+blend*(layer.Data[i]-baseline.Data[i]));}
            }
        }
        return result;
    }
}
