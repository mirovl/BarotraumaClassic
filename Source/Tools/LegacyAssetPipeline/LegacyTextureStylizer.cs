using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using Pixels = LegacyAssetPipeline.LegacyWallMaterials.Pixels;

namespace LegacyAssetPipeline;

// Operates on straight-alpha, isolated cells. Statistics are taken only from the opaque material.
internal static class LegacyTextureStylizer
{
    internal sealed record Distribution(double[] Levels, double[][] Chroma, double MeanSaturation,
        double Edge, double Wear, double Highlights, double Shadows, double HorizontalEdge, double VerticalEdge);
    internal sealed record Material(string Id, Pixels Sample, Distribution Style, double Tone, double Grain, double Color);

    private static double Luma(byte[] data,int i) => .0722*data[i]+.7152*data[i+1]+.2126*data[i+2];
    private static double Sat(byte[] data,int i) => Math.Max(data[i],Math.Max(data[i+1],data[i+2]))-Math.Min(data[i],Math.Min(data[i+1],data[i+2]));
    private static double Clamp(double x) => Math.Clamp(x,0,1);
    private static double Mix(double a,double b,double w) => a+(b-a)*w;
    private static byte Byte(double x) => (byte)Math.Clamp((int)Math.Round(x),0,255);

    internal static Distribution Measure(Pixels p)
    {
        var histogram=new int[256]; int n=0, edges=0, rust=0, bright=0, dark=0;
        double sat=0,dx=0,dy=0;
        for(int y=0;y<p.Height;y++) for(int x=0;x<p.Width;x++)
        {
            int i=p.At(x,y); if(p.Data[i+3]<192) continue;
            double v=Luma(p.Data,i);histogram[Byte(v)]++;n++;sat+=Sat(p.Data,i);
            if(v<45)dark++; if(v>180)bright++;
            if(p.Data[i+2]-p.Data[i]>18 && p.Data[i+2]>p.Data[i+1] && v<175)rust++;
            if(x>0 && y>0 && p.Data[i-1]>=192 && p.Data[i-p.Width*4+3]>=192)
            { dx+=Math.Abs(v-Luma(p.Data,i-4));dy+=Math.Abs(v-Luma(p.Data,i-4*p.Width));edges++; }
        }
        if(n==0) throw new InvalidOperationException("No opaque material in sample.");
        double[] percentiles={.05,.25,.5,.75,.95};
        var levels=percentiles.Select(q=>{int total=0; for(int j=0;j<255;j++){total+=histogram[j];if(total>=q*n)return (double)j;}return 255d;}).ToArray();
        // Five luma bands retain separate colours for pits, midtones and highlights.
        var chroma=Enumerable.Range(0,5).Select(_=>new double[3]).ToArray();
        var counts=new int[5];
        for(int i=0;i<p.Data.Length;i+=4)
        {
            if(p.Data[i+3]<192)continue;
            double v=Luma(p.Data,i);int b=Nearest(levels,v);
            for(int k=0;k<3;k++)chroma[b][k]+=p.Data[i+k]-v;
            counts[b]++;
        }
        for(int b=0;b<5;b++)for(int k=0;k<3;k++)chroma[b][k]/=Math.Max(1,counts[b]);
        return new(levels,chroma,sat/n,(dx+dy)/Math.Max(1,edges*2),(double)rust/n,(double)bright/n,(double)dark/n,dx/Math.Max(1,edges),dy/Math.Max(1,edges));
    }

    private static int Nearest(double[] stops,double x)
    {
        int b=0;
        while(b<stops.Length-1 && x>(stops[b]+stops[b+1])*.5)b++;
        return b;
    }

    // A band-pass of the actual reference carries material texture, without stamping its silhouette or pictorial shading.
    private static double Relief(Pixels p,int x,int y)
    {
        int center=p.At(x,y);if(p.Data[center+3]<224)return 0;
        double sum=0;int n=0;
        foreach(var (dx,dy) in Neighbours)
        {
            int j=p.At(Math.Clamp(x+dx,0,p.Width-1),Math.Clamp(y+dy,0,p.Height-1));
            if(p.Data[j+3]<224)return 0;
            sum+=Luma(p.Data,j);n++;
        }
        return Math.Clamp(Luma(p.Data,center)-sum/n,-18,18);
    }
    private static readonly (int,int)[] Neighbours={(-2,0),(2,0),(0,-2),(0,2)};
    private static int Fold(int x,int length)
    {
        x%=2*length;return x<length?x:2*length-1-x;
    }

    internal static bool Protected(IReadOnlyList<Rectangle> boxes,int x,int y)
    {
        for(int i=0;i<boxes.Count;i++)if(boxes[i].Contains(x,y))return true;
        return false;
    }

    internal static Pixels Adapt(Pixels authentic,Pixels stock,Material m,double intensity,double scale,bool tiled,IReadOnlyList<Rectangle> protectedRegions)
    {
        // The Degrader already supplied the calibrated spatial bandwidth. Interpolate from its exact approved result.
        using var img=QualityFilter.Image(authentic);
        var dest=new Pixels(img);
        if(intensity==0)return dest;
        var source=Measure(authentic); var r=m.Sample;double repeatScale=Math.Clamp(scale,.18,2);
        for(int y=0;y<dest.Height;y++)for(int x=0;x<dest.Width;x++)
        {
            int i=dest.At(x,y);var a=authentic.Data;var s=stock.Data;
            if(a[i+3]<224 || s[i+3]<224 || Protected(protectedRegions,x,y))continue;
            // Keep the entire outer row of a tiled patch for exact repeat continuity.
            int border=Math.Min(Math.Min(x,dest.Width-1-x),Math.Min(y,dest.Height-1-y));
            double edgeWeight=tiled?Clamp(border/5d):1;
            double val=Luma(a,i), chrom=Sat(s,i), raw=Luma(s,i);
            // High-chroma IDs, emissive pixels and high contrast markings retain their approved colours.
            double protect=Clamp((chrom-32)/72d);
            // Fade into conserved ink, highlights and identification colours. A hard threshold
            // creates visible speckles in continuous gradients near black on weathered metal.
            double margin=Clamp((raw-6)/24d)*Clamp((225-raw)/30d)*Clamp((110-chrom)/25d);
            double weight=intensity*edgeWeight*margin*(1-.83*protect)*Clamp((a[i+3]-224)/31d);
            if(weight<=0)continue;
            int lo=0;while(lo<3 && val>source.Levels[lo+1])lo++;
            int hi=lo+1;
            double fraction=Clamp((val-source.Levels[lo])/Math.Max(1,source.Levels[hi]-source.Levels[lo]));
            double target=Mix(m.Style.Levels[lo],m.Style.Levels[hi],fraction);
            double shade=val+weight*m.Tone*Math.Clamp(target-val,-55,55);
            int rx=Fold((int)(x*repeatScale),r.Width),ry=Fold((int)(y*repeatScale),r.Height);
            double relief=Relief(r,rx,ry)*m.Grain*weight;
            for(int k=0;k<3;k++)
            {
                double oldChroma=a[i+k]-val;
                double refChroma=Mix(m.Style.Chroma[lo][k],m.Style.Chroma[hi][k],fraction);
                dest.Data[i+k]=Byte(shade+relief+oldChroma+weight*m.Color*Math.Clamp(refChroma-oldChroma,-38,38));
            }
        }
        return dest;
    }
}
