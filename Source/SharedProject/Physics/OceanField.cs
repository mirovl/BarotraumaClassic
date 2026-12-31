using System;
using System.Collections.Generic;
using Barotrauma;
using Microsoft.Xna.Framework;
using BarotraumaLegacyRestoration.Configuration;

namespace BarotraumaLegacyRestoration.PhysicsFoundation;

// Pure space/time sampler. No call to game Rand, render delta or the campaign generator.
internal sealed class OceanField
{
    internal readonly Level Level;
    internal readonly uint Seed;
    private readonly float strength;
    // Owned by this field (one immutable seed). Cache only invariant coefficients.
    // Index wrapping evicts a cell, full signed coordinates distinguish collisions.
    private readonly record struct Pattern(bool Ready,int X,int Y,Vector2 Center,
        float Phase,float Heading,float Power,float Spin);
    private readonly Pattern[] patterns=new Pattern[64];
    private Pattern At(int x,int y)
    {
        ref var entry=ref patterns[(x&7)|((y&7)<<3)];
        if(entry.Ready && entry.X==x && entry.Y==y)return entry;
        var center=new Vector2(x+.22f+.56f*Random(x,y,0),y+.22f+.56f*Random(x,y,1));
        entry=new(true,x,y,center,Random(x,y,3)*MathHelper.TwoPi,Random(x,y,2)*MathHelper.TwoPi,
            .88f+3.1f*Random(x,y,4),Random(x,y,5)<.14f?(Random(x,y,6)>.5f?1:-1):0);
        return entry;
    }
    private const float Tile=9000f, ShoreCell=420f;
    private readonly record struct Coast(float Exposure,Vector2 ToRock);
    private readonly Dictionary<Point,Coast> shore = new();
#if CLIENT
    private int edits;
#endif
    internal int CacheSize=>shore.Count;
    internal OceanField(Level level,uint seed)
    {
        Level=level;Seed=seed;
        strength=level.LevelData.Biome?.Identifier.Value.ToLowerInvariant() switch
        {
            "coldcaverns"=>.80f, "europanridge"=>1f, "aphoticplateau"=>1.14f,
            "thegreatsea" or "greatsea"=>1.30f, "hydrothermalwastes"=>1.48f, _=>1f
        };
    }

    private float Random(int x,int y,int channel)
    {
        uint h=unchecked(Seed^(uint)x*0x9E3779B1u^(uint)y*0x85EBCA77u^(uint)channel*0xC2B2AE3Du);
        h^=h>>16; h=unchecked(h*0x7feb352du); h^=h>>15; h=unchecked(h*0x846ca68bu);
        return ((h^(h>>16))>>8)*(1f/16777216);
    }
    private static Vector2 Dir(float a)=>new(MathF.Cos(a),MathF.Sin(a));
    private static float Smooth(float x){x=Math.Clamp(x,0,1);return x*x*(3-2*x);}
    private bool Solid(Vector2 p)
    {
#if CLIENT
        if(Industry.TerrainExcavation.Count>0 && Industry.TerrainExcavation.Excavated(Industry.RockBox.At(p,Vector2.Zero)))return false;
#endif
        return Level.IsPositionInsideWall(p);
    }
    private Coast Node(int x,int y)
    {
        var key=new Point(x,y);
        if(shore.TryGetValue(key,out var node))return node;
        var p=new Vector2(x*ShoreCell,y*ShoreCell);
        float blocked=0;var normal=Vector2.Zero;
        for(int i=0;i<8;i++){
            var dir=Dir(i*MathF.PI/4);
            float weight=Solid(p+dir*480)?1:Solid(p+dir*1120) ? .42f:0;
            blocked+=weight;normal+=dir*weight;
        }
        node=new(Solid(p)?0:Math.Max(.12f,1-blocked*.112f),normal);
        if(shore.Count>=8192)shore.Clear();
        shore[key]=node;return node;
    }
    private static Coast Mix(Coast a,Coast b,float t)=>new(MathHelper.Lerp(a.Exposure,b.Exposure,t),Vector2.Lerp(a.ToRock,b.ToRock,t));
    private static float PortExposure(Submarine? port,Vector2 p)
    {
        if(port==null)return 1;
        var r=port.Borders;r.Location+=port.WorldPosition.ToPoint();
        var d=new Vector2(Math.Max(0,Math.Max(r.Left-p.X,p.X-r.Right)),Math.Max(0,Math.Max(r.Y-r.Height-p.Y,p.Y-r.Y)));
        return .12f+.88f*Smooth(d.Length()/1800);
    }
    internal Vector2 Sample(Vector2 p,double seconds)=>Read(p,seconds,out _);
    // Turbulence is the local perturbation magnitude in m/s before the speed limiter.
    internal Vector2 Read(Vector2 p,double seconds,out float turbulence)
    {
        turbulence=0;
        if(!float.IsFinite(p.X+p.Y)||!double.IsFinite(seconds)||Solid(p))return Vector2.Zero;
#if CLIENT
        if(edits!=Industry.TerrainExcavation.Count){shore.Clear();edits=Industry.TerrainExcavation.Count;}
#endif
        var grid=p/ShoreCell;
        int ix=(int)MathF.Floor(grid.X),iy=(int)MathF.Floor(grid.Y);
        float u=Smooth(grid.X-ix),v=Smooth(grid.Y-iy);
        var coast=Mix(Mix(Node(ix,iy),Node(ix+1,iy),u),Mix(Node(ix,iy+1),Node(ix+1,iy+1),u),v);
        float t=(float)(seconds*.045*LegacyConfig.OceanRate);
        float phase=Random(0,0,17)*MathHelper.TwoPi;
        float depth=1-Smooth(p.Y/Math.Max(1,Level.Size.Y));
        var cell=p/Tile;
        float tide=MathF.Sin(t*.31f+cell.X*.63f+phase)*MathF.Cos(t*.19f-cell.Y*.51f);
        var flow=Dir(phase+.58f*MathF.Sin(t*.16f+cell.Y*.8f))*(.49f+.30f*tide);
        int cx=(int)MathF.Floor(cell.X),cy=(int)MathF.Floor(cell.Y);
        Vector2 noise=Vector2.Zero;
        for(int y=cy-1;y<=cy+1;y++)for(int x=cx-1;x<=cx+1;x++)
        {
            var pattern=At(x,y);
            var d=cell-pattern.Center;
            if(d.LengthSquared()>.72f)continue;
            float a=pattern.Phase;
            d-=Dir(t*.27f+a)*.073f;
            var axis=Dir(pattern.Heading+.28f*MathF.Sin(t*.21f+a));
            var cross=new Vector2(-axis.Y,axis.X);
            float along=Vector2.Dot(d,axis),side=Vector2.Dot(d,cross);
            float support=Smooth(1-along*along*2.7f-side*side*15);
            float gust=Smooth(.5f+.5f*MathF.Sin(t*.81f+a+along*6));
            float jet=support*pattern.Power*(.74f+.43f*gust);
            flow+=jet*axis;
            noise+=cross*(jet*(.19f*MathF.Sin(14*along+t+a)+.10f*MathF.Sin(19*side-t*.67f)));
            if(pattern.Spin!=0){
                var tangent=new Vector2(-d.Y,d.X);
                flow+=tangent*(8*Smooth(1-d.LengthSquared()*7)*pattern.Spin);
            }
        }
        float wave=phase+t*.73f+cell.Y*8;
        noise+=new Vector2(MathF.Sin(wave+cell.X*12),MathF.Cos(wave*.77f-cell.X*6))*(.07f+.05f*tide);
        float gain=strength*(.94f+.2f*depth)*LegacyConfig.OceanGain*coast.Exposure*
            Math.Min(PortExposure(Level.StartOutpost,p),PortExposure(Level.EndOutpost,p))*(.14f+.86f*Smooth((tide+1)*1.25f));
        float mix=LegacyConfig.OceanNoise;
        turbulence=noise.Length()*mix*gain;
        flow=(flow+noise*mix)*gain;
        Vector2 n=coast.ToRock;
        // Suppress normal flow on both faces. Keep the tangent in a channel.
        if(LegacyConfig.OceanVertical)flow-=n*(Vector2.Dot(n,flow)/(.12f+n.LengthSquared()));
        else {flow.Y=0;flow.X*=.12f/(.12f+n.X*n.X);}
        float speed=flow.Length();
        return speed>3 ? flow*((3+1.6f*MathF.Tanh((speed-3)/1.6f))/speed) : flow;
    }
}
