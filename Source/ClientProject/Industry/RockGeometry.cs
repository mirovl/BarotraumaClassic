using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace BarotraumaLegacyRestoration.Industry;

// Convex half-plane clipping from the 1.5.0 trial. World-space bounds use Y increasing upwards.
internal readonly record struct RockBox(float Left,float Bottom,float Right,float Top)
{
    internal const int Bite = 96;
    internal static RockBox At(Vector2 hit,Vector2 axis)
    {
        return At(hit,axis,Bite);
    }
    internal static RockBox At(Vector2 hit,Vector2 axis,int size)
    {
        var p=hit+axis*.05f;
        float x=MathF.Floor(p.X/size)*size, y=MathF.Floor(p.Y/size)*size;
        return new(x,y,x+size,y+size);
    }
    internal Vector2 Centre=>new((Left+Right)*.5f,(Bottom+Top)*.5f);
    internal float Margin(Vector2 v,int side)=>side switch{0=>v.X-Left,1=>Right-v.X,2=>v.Y-Bottom,_=>Top-v.Y};
    internal static Vector2 IntoCut(int side)=>side switch{0=>Vector2.UnitX,1=>-Vector2.UnitX,2=>Vector2.UnitY,_=>-Vector2.UnitY};
    internal float Along(Vector2 v,int side)=>side<2?v.Y:v.X;
    internal Vector2 AtSide(float t,int side)=>side switch{0=>new(Left,t),1=>new(Right,t),2=>new(t,Bottom),_=>new(t,Top)};
    internal bool Overlaps(RockBox b)=>Left<b.Right && Right>b.Left && Bottom<b.Top && Top>b.Bottom;
    internal RockBox Expand(float n)=>new(Left-n,Bottom-n,Right+n,Top+n);
    internal static RockBox Bounds<T>(IReadOnlyList<T> p,Func<T,Vector2> xy)
    {
        var min=xy(p[0]);var max=min;
        for(int i=1;i<p.Count;i++){var v=xy(p[i]);min=Vector2.Min(min,v);max=Vector2.Max(max,v);}
        return new(min.X,min.Y,max.X,max.Y);
    }
    internal List<T> Half<T>(List<T> src,int side,bool inside,Func<T,Vector2> xy,Func<T,T,float,T> lerp)
    {
        var dst=new List<T>(src.Count+1);if(src.Count==0)return dst;
        var a=src[^1];float da=Margin(xy(a),side)*(inside?1:-1);
        foreach(var b in src){
            float db=Margin(xy(b),side)*(inside?1:-1);
            if(da*db<0)dst.Add(lerp(a,b,da/(da-db)));
            if(db>=0)dst.Add(b);
            a=b;da=db;
        }
        return dst;
    }
    internal List<T> Inside<T>(List<T> p,Func<T,Vector2> xy,Func<T,T,float,T> lerp)
    {
        for(int i=0;i<4 && p.Count!=0;i++)p=Half(p,i,true,xy,lerp);
        return p;
    }
    internal List<List<T>>? Subtract<T>(List<T> p,Func<T,Vector2> xy,Func<T,T,float,T> lerp)
    {
        if(!Overlaps(Bounds(p,xy)))return null;
        var kept=new List<List<T>>(4);
        for(int i=0;i<4;i++){
            var exterior=Half(p,i,false,xy,lerp);
            if(exterior.Count>=3 && Area(exterior,xy)>.01f)kept.Add(exterior);
            p=Half(p,i,true,xy,lerp);
            if(p.Count<3)return null;
        }
        return Area(p,xy)>.01f?kept:null;
    }
    internal static float Area<T>(List<T> p,Func<T,Vector2> xy)
    {
        float a=0;var o=xy(p[0]);
        for(int i=2;i<p.Count;i++){var u=xy(p[i-1])-o;var v=xy(p[i])-o;a+=u.X*v.Y-u.Y*v.X;}
        return Math.Abs(a)*.5f;
    }
    internal bool Segment(Vector2 a,Vector2 b,out float enter,out float exit)
    {
        enter=0;exit=1;
        for(int i=0;i<4;i++){
            float p=Margin(a,i),q=Margin(b,i);
            if(p<0 && q<0)return false;
            if(p<0)enter=Math.Max(enter,p/(p-q));
            if(q<0)exit=Math.Min(exit,p/(p-q));
        }
        return exit>enter;
    }
}
