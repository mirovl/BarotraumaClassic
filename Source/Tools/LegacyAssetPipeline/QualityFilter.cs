using System;
using System.Drawing;
using System.Linq;
using Pixels=LegacyAssetPipeline.LegacyWallMaterials.Pixels;

namespace LegacyAssetPipeline;

internal static class QualityFilter
{
    internal record Method(string Name,double Ratio,int Levels,int Radius);
    internal static readonly Method[] Candidates={
        new("original",1,0,0), new("resample-weak",0.80,0,0), new("resample-medium",0.56,0,0),
        new("resample-strong",0.34,0,0), new("low-pass",1,0,1), new("low-pass-wide",1,0,2),
        new("colour-loss",1,5,0), new("combined",0.66,3,0), new("jpeg85",1,0,0),
        new("screen-half",0.5,0,0), new("screen-third",1.0/3,0,0), new("screen-quarter",0.25,0,0),
        new("screen-sixth",1.0/6,0,0), new("screen-eighth",0.125,0,0), new("screen-twelfth",1.0/12,0,0),
        new("screen-two-thirds",2.0/3,0,0), new("screen-one",1,0,0)
    };

    // Screen methods specify samples per world pixel at 1x camera zoom, not per atlas texel.
    internal static Method ForScale(Method method, float scale) => method.Name.StartsWith("screen-",StringComparison.Ordinal)
        ? method with { Ratio = Math.Min(1, method.Ratio * scale) } : method;

    internal static Rectangle Bounds(Pixels p)=>new(0,0,p.Width,p.Height);
    internal static Pixels Crop(Pixels image,Rectangle rect)
    {
        rect=Rectangle.Intersect(rect,Bounds(image));
        using var buffer=new Bitmap(rect.Width,rect.Height);
        var p=new Pixels(buffer);
        for(int y=0;y<p.Height;y++) { Buffer.BlockCopy(image.Data,image.At(rect.X,rect.Y+y),p.Data,y*p.Width*4,p.Width*4); }
        return p;
    }
    // Alpha-weighted area integration followed by reconstruction. All coordinates are local
    // to the cell. Hidden RGB and the original coverage are retained at their original texels.
    internal static Pixels Apply(Pixels src,Method method,bool tile,bool periodic=false)
    {
        var dst=Crop(src,Bounds(src));
        if(method.Name=="original"){return dst;}
        if(method.Name=="jpeg85")
        {
            using var stream=new System.IO.MemoryStream();
            using var encoder=new System.Drawing.Imaging.EncoderParameters(1);
            encoder.Param[0]=new System.Drawing.Imaging.EncoderParameter(System.Drawing.Imaging.Encoder.Quality,85L);
            using(var bitmap=Image(src))
            {bitmap.Save(stream,System.Drawing.Imaging.ImageCodecInfo.GetImageEncoders().Single(e=>e.MimeType=="image/jpeg"),encoder);}
            stream.Position=0;using var decoded=new Bitmap(stream);var result=new Pixels(decoded);
            for(int j=0;j<src.Data.Length;j+=4)
            {
                if(src.Data[j+3]==255){result.Data.AsSpan(j,3).CopyTo(dst.Data.AsSpan(j,3));}
            }
            return dst;
        }
        int w=src.Width,h=src.Height;
        int gw=Math.Max(1,(int)Math.Round(w*method.Ratio)), gh=Math.Max(1,(int)Math.Round(h*method.Ratio));
        bool grid=gw!=w || gh!=h;
        float[] cells=grid ? new float[gw*gh*4] : Array.Empty<float>();
        if(grid)
        {
            for(int y=0;y<h;y++)
            for(int x=0;x<w;x++)
            {
                int i=src.At(x,y);
                double l=x*(double)gw/w, r=(x+1)*(double)gw/w, t=y*(double)gh/h, b=(y+1)*(double)gh/h;
                for(int yy=(int)t;yy<Math.Min(gh,(int)Math.Ceiling(b));yy++)
                for(int xx=(int)l;xx<Math.Min(gw,(int)Math.Ceiling(r));xx++)
                {
                    float weight=(float)((Math.Min(xx+1,r)-Math.Max(xx,l))*(Math.Min(yy+1,b)-Math.Max(yy,t)))*src.Data[i+3];
                    int j=(yy*gw+xx)*4;
                    cells[j+3]+=weight;
                    for(int c=0;c<3;c++){cells[j+c]+=weight*src.Data[i+c];}
                }
            }
        }
        Span<float> sums=stackalloc float[3];
        for(int y=0;y<h;y++)
        for(int x=0;x<w;x++)
        {
            int i=src.At(x,y);
            if(src.Data[i+3]<16 || (tile && !periodic && (x<2||y<2||x>=w-2||y>=h-2))){continue;}
            sums.Clear();float total=0;
            if(grid)
            {
                double fx=(x+0.5)*gw/w-0.5, fy=(y+0.5)*gh/h-0.5;
                int bx=(int)Math.Floor(fx),by=(int)Math.Floor(fy);
                for(int dy=0;dy<2;dy++)
                for(int dx=0;dx<2;dx++)
                {
                    int cy=periodic ? (by+dy+gh)%gh : Math.Clamp(by+dy,0,gh-1);
                    int cx=periodic ? (bx+dx+gw)%gw : Math.Clamp(bx+dx,0,gw-1);
                    int j=(cy*gw+cx)*4;
                    float wt=(float)((1-Math.Abs(fx-bx-dx))*(1-Math.Abs(fy-by-dy)));
                    total+=wt*cells[j+3];
                    for(int c=0;c<3;c++){sums[c]+=wt*cells[j+c];}
                }
            }
            else if(method.Radius>0)
            {
                for(int dy=-method.Radius;dy<=method.Radius;dy++)
                for(int dx=-method.Radius;dx<=method.Radius;dx++)
                {
                    int j=src.At(Math.Clamp(x+dx,0,w-1),Math.Clamp(y+dy,0,h-1));
                    int Weight(int offset)=>method.Radius==1 ? (offset==0?2:1) : Math.Abs(offset) switch {0=>6,1=>4,_=>1};
                    float wt=Weight(dx)*Weight(dy)*src.Data[j+3];
                    total+=wt;
                    for(int c=0;c<3;c++){sums[c]+=wt*src.Data[j+c];}
                }
            }
            for(int c=0;c<3;c++)
            {
                double value=total>0?sums[c]/total:src.Data[i+c];
                if(method.Levels>0){value=0.4*value+0.6*Math.Round(value/method.Levels)*method.Levels;}
                dst.Data[i+c]=(byte)Math.Clamp((int)Math.Round(value),0,255);
            }
        }
        return dst;
    }
    // Compression gain along 8-pixel boundaries relative to the source. Positive excess
    // measures a periodic contour unrelated to the original drawing.
    internal static double BlockError(Pixels p,Pixels source)
    {
        double boundary=0,interior=0;int nb=0,ni=0;
        for(int y=1;y<p.Height;y++)
        for(int x=1;x<p.Width;x++)
        {
            int i=p.At(x,y);
            for(int axis=0;axis<2;axis++)
            {
                int j=axis==0?i-4:i-p.Width*4;
                if(source.Data[i+3]<255||source.Data[j+3]<255){continue;}
                double delta=0;
                for(int c=0;c<3;c++){delta+=Math.Abs(p.Data[i+c]-p.Data[j+c])-Math.Abs(source.Data[i+c]-source.Data[j+c]);}
                if((axis==0?x:y)%8==0){boundary+=delta/3;nb++;}else{interior+=delta/3;ni++;}
            }
        }
        return boundary/Math.Max(1,nb)-interior/Math.Max(1,ni);
    }

    internal record Stats(double HighFrequency,double Gradient,double FineEdges,double ToneSteps,double Edge90, double InteriorBand=0, double InteriorFraction=0);
    internal static Stats Measure(Pixels p)
    {
        double hf=0,grad=0,edges=0;
        var hist=new int[256];int n=0;
        double L(int i)=>0.2126*p.Data[i+2]+0.7152*p.Data[i+1]+0.0722*p.Data[i];
        for(int y=1;y<p.Height-1;y++)
        for(int x=1;x<p.Width-1;x++)
        {
            int j=p.At(x,y), stride=p.Width*4;
            if(p.Data[j+3]<224||p.Data[j-1]<224||p.Data[j+7]<224||p.Data[j-stride+3]<224||p.Data[j+stride+3]<224){continue;}
            double c=L(j),left=L(j-4),right=L(j+4),up=L(j-stride),down=L(j+stride);
            double high=Math.Abs(c-(left+right+up+down)/4);
            hf+=high;double g=(Math.Abs(c-left)+Math.Abs(c-up))/2;
            grad+=g;if(high>=4){edges++;}
            hist[(int)Math.Min(255,g)]++;n++;
        }
        double d=Math.Max(n,1),entropy=0;int q=0,count=0;
        for(int i=0;i<hist.Length;i++)
        {
            double f=hist[i]/d;if(f>0){entropy-=f*Math.Log2(f);}
            count+=hist[i];if(count<0.90*n){q=i+1;}
        }
        // Measure the texture inside a material separately from dark outlines and hard silhouette transitions.
        // Match short-range RGB variation against a seven-pixel neighbourhood. A low-contrast but sharp
        // engraving has a different ratio from a smooth ramp with the same average gradient.
        double band = 0, span = 0;
        int materials = 0;
        int strideBytes = p.Width * 4;
        for (int y=3; y<p.Height-3; y++)
        for (int x=3; x<p.Width-3; x++)
        {
            int i=p.At(x,y);
            if (p.Data[i+3]<240 || p.Data[i-12+3]<240 || p.Data[i+12+3]<240 ||
                p.Data[i-3*strideBytes+3]<240 || p.Data[i+3*strideBytes+3]<240) { continue; }
            double fine=0, broad=0;
            for (int channel=0; channel<3; channel++)
            {
                int j=i+channel;
                fine += Math.Abs(4*p.Data[j]-p.Data[j-4]-p.Data[j+4]-p.Data[j-strideBytes]-p.Data[j+strideBytes])/4.0;
                broad += (Math.Abs(p.Data[j]-p.Data[j-12])+Math.Abs(p.Data[j]-p.Data[j+12])+
                    Math.Abs(p.Data[j]-p.Data[j-3*strideBytes])+Math.Abs(p.Data[j]-p.Data[j+3*strideBytes]))/4.0;
            }
            broad/=3; fine/=3;
            if (broad<1 || broad>40) { continue; }
            materials++; band+=fine; span+=broad;
        }
        return new(hf/d,grad/d,100*edges/d,Math.Pow(2,entropy),q,band/Math.Max(1,materials),band/Math.Max(1,span));
    }
    internal static double Distance(Stats a,Stats b)
    {
        double Gap(double x,double y)=>Math.Abs(Math.Log((x+1)/(y+1)));
        return 3*Gap(a.InteriorBand,b.InteriorBand)+4*Gap(12*a.InteriorFraction,12*b.InteriorFraction)+Gap(a.HighFrequency,b.HighFrequency)+0.6*Gap(a.Gradient,b.Gradient)
            +0.6*Gap(a.FineEdges,b.FineEdges)+0.4*Gap(a.ToneSteps,b.ToneSteps)+0.4*Gap(a.Edge90,b.Edge90);
    }
    internal static Bitmap Image(Pixels p)
    {
        var b=new Bitmap(p.Width,p.Height,System.Drawing.Imaging.PixelFormat.Format32bppArgb);p.Transfer(b,true);return b;
    }
}
