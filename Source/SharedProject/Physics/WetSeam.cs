#if CLIENT
using System;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace BarotraumaLegacyRestoration.PhysicsFoundation;

// The two traces at a shared face must agree inside an open, wet aperture.
// Each side has a short linear shoulder. Heights [d,-d/2,0] integrate to zero.
// Reject a shoulder that would clip a wall: a dry sill is not a communicating vessel.
internal readonly struct WetSeam
{
    internal readonly bool AcrossX;
    private readonly float span, radius, minus, plus;
    private readonly FreeSurface plane;
    internal int Segments => (minus!=0?2:0)+1+(plus!=0?2:0);
    internal float Axis(Vector2 p)=>AcrossX?p.X:p.Y;
    internal Vector2 Point(float t,float v)=>AcrossX?new(t,v):new(v,t);
    internal WetSeam(Hull h,FreeSurface plane)
    {
        this.plane=plane;
        AcrossX=Math.Abs(plane.Up.Y)>=Math.Abs(plane.Up.X);
        radius=Axis(h.Size)*.5f;
        span=Math.Min(56,radius*.7f);
        minus=plus=0;
        if(h.WaterVolume<=0 || h.WaterVolume>=h.Volume || span<2)return;
        foreach(var g in h.ConnectedGaps)
        {
            if(g.Removed || g.Open<.01f || !g.IsRoomToRoom || g.IsHorizontal!=AcrossX ||
               g.linkedTo.Count!=2 || (g.linkedTo[0]==h?g.linkedTo[1]:g.linkedTo[0]) is not Hull other ||
               other==h || other.Submarine!=h.Submarine || other.WaterVolume>=other.Volume ||
               CabinWater.Get(other) is not {} next)continue;
            var delta=other.Position-h.Position;
            int sign=Math.Sign(Axis(delta));
            if(sign==0 || Math.Abs(Math.Abs(Axis(delta))-radius-Axis(other.Size)*.5f)>.05f)continue;
            float b=AcrossX?plane.Up.Y:plane.Up.X;
            float d=AcrossX?next.Surface.Up.Y:next.Surface.Up.X;
            if(Math.Abs(d)<Math.Abs(Axis(next.Surface.Up)) || b*d<=0)continue;
            var face=Point(sign*radius,0);
            float here=plane.Depth(face)/b;
            float there=next.Surface.Depth(face-delta)/d;
            float sill=AcrossX?g.Rect.Y-g.Rect.Height-h.Position.Y:g.Rect.X-h.Position.X;
            float top=sill+(AcrossX?g.Rect.Height:g.Rect.Width);
            if(Math.Min(here,there)<sill || Math.Max(here,there)>top)continue;
            float shift=(there-here)*.5f;
            if(Math.Abs(shift)<.001f)continue;
            if(!Fits(h,plane,sign,shift,AcrossX) || !Fits(other,next.Surface,-sign,-shift,AcrossX))continue;
            if(sign<0)minus=b*shift;else plus=b*shift;
        }
    }
    private static bool Fits(Hull h,FreeSurface f,int sign,float shift,bool horizontal)
    {
        float extent=(horizontal?h.Size.X:h.Size.Y)*.5f;
        float limit=(horizontal?h.Size.Y:h.Size.X)*.5f;
        float b=horizontal?f.Up.Y:f.Up.X;
        float slope=horizontal?f.Up.X:f.Up.Y;
        float step=Math.Min(56,extent*.7f);
        float start=(f.Height-sign*extent*slope)/b, change=sign*step*slope/b;
        return Math.Abs(start+shift)<=limit && Math.Abs(start+(change-shift)*.5f)<=limit &&
               Math.Abs(start+change)<=limit;
    }
    internal float Cut(int i)
    {
        if(i==0)return -radius;
        if(i==Segments)return radius;
        if(minus!=0 && i<=2)return -radius+i*span*.5f;
        return radius-(Segments-i)*span*.5f;
    }
    internal float Depth(Vector2 p)
    {
        float x=Axis(p), d=plane.Depth(p);
        if(Segments==1 || Math.Abs(x)<=radius-span)return d;
        float t=Math.Clamp((radius-Math.Abs(x))/span,0,1);
        return d+(x<0?minus:plus)*(t<.5f?1-3*t:t-1);
    }
    internal int Clip(Vector2 size,int index,Span<Vector2> points,bool wet)
    {
        if(Segments==1)return plane.Polygon(size,points,wet);
        float a=Cut(index),b=Cut(index+1),q=(AcrossX?size.Y:size.X)*.5f;
        Span<Vector2> corners=stackalloc Vector2[4]{Point(a,-q),Point(b,-q),Point(b,q),Point(a,q)};
        int n=0;
        for(int i=0;i<4;i++)
        {
            var p=corners[i];var r=corners[(i+1)%4];
            float dp=Depth(p),dr=Depth(r);
            if((dp>=0)==wet)points[n++]=p;
            if((dp>=0)!=(dr>=0))points[n++]=Vector2.Lerp(p,r,dp/(dp-dr));
        }
        return n;
    }
}
#endif
