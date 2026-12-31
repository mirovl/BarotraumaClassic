using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace BarotraumaLegacyRestoration.Campaign;

internal enum WorldSize { Vanilla, Classic, Large, Custom }

internal readonly record struct WorldProfile(WorldSize Size, int Width, int Height, int Density, int Outposts, int Routes)
{
    internal const int Format = 1;
    internal static WorldProfile Create(WorldSize size, int width=8000, int height=2400,
        int density=100, int outposts=120, int routes=100) => size switch
    {
        WorldSize.Classic => new(size,8000,2400,100,120,100),
        WorldSize.Large => new(size,9600,3000,100,120,110),
        WorldSize.Custom => new(size,Math.Clamp(width,7200,10400),Math.Clamp(height,1600,3400),
            Math.Clamp(density,75,130),Math.Clamp(outposts,100,150),Math.Clamp(routes,75,130)),
        _ => default
    };
}

/// <summary>Pure planner. Zone numbers here are zero-based. The game's final zone is a scripted sequence.</summary>
internal sealed class WorldGraph
{
    internal readonly record struct Link(int A, int B, bool Gate);
    private readonly record struct Candidate(int A, int B, float DistanceSquared);
    internal readonly List<Vector2> Points = new();
    internal readonly List<Link> Links = new();
    internal readonly List<int> Regions = new();
    private readonly Random random;
    private readonly List<int> degree = new();
    private readonly List<int> parent = new();
    private const int Border = 96, Interior = 166, Samples = 36;
    internal const int Clearance = 108;
    private const int AreaPerLocation = 48000;

    private WorldGraph(string seed)
    {
        int value = 17;
        foreach (char c in seed) { value = unchecked(value * 31 + c); }
        random = new Random(value);
    }

    internal static WorldGraph Plan(string seed, WorldProfile profile, IReadOnlyList<int> gates, int finalCount)
    {
        int zones = gates.Count;
        if (profile.Size == WorldSize.Vanilla || zones < 2 || zones > 9 || profile.Width/zones < 950 ||
            finalCount < 1 || finalCount > 6 || gates.Any(g=>g < 0 || g > 5))
            throw new ArgumentException("Unsupported campaign zone contract");
        var graph = new WorldGraph(seed);
        graph.Build(profile,gates,finalCount);
        return graph;
    }

    private int Add(int zone, float x, float y)
    {
        int index = Points.Count;
        Points.Add(new Vector2(x,y));
        Regions.Add(zone);
        degree.Add(0);
        parent.Add(index);
        return index;
    }

    private int Root(int n)
    {
        while (parent[n] != n) { parent[n] = parent[parent[n]]; n = parent[n]; }
        return n;
    }

    private void Join(int a,int b,bool gate=false)
    {
        parent[Root(a)] = Root(b);
        degree[a]++;
        degree[b]++;
        Links.Add(new Link(a,b,gate));
    }

    private void Build(WorldProfile p,IReadOnlyList<int> gates,int finalCount)
    {
        // Match native integer division in Map.GetZoneIndex, including any remainder.
        int span=p.Width/gates.Count;
        var exits=new List<int>();
        for (int zone=0; zone<gates.Count-1; zone++)
        {
            int left=zone*span, right=left+span, first=Points.Count;
            var incoming=new List<(int Previous,int Next)>();
            if (zone==0) Add(zone,Border,p.Height*(.4f+.2f*random.NextSingle()));
            foreach (int previous in exits)
                incoming.Add((previous,Add(zone,left+Border,Points[previous].Y)));
            exits.Clear();
            bool penultimate=zone==gates.Count-2;
            int count=penultimate ? 1 : Math.Max(1,gates[zone+1]);
            for(int i=0;i<count;i++)
            {
                float y=penultimate ? p.Height*.5f : p.Height*(i+.33f+.34f*random.NextSingle())/count;
                exits.Add(Add(zone,right-Border,y));
            }

            // Best-candidate sampling avoids rows and keeps space for labels. Bounded even at maximum density.
            int target=Math.Clamp((int)Math.Round((double)span*p.Height*p.Density/(100*AreaPerLocation)),24,96);
            while (Points.Count-first<target)
            {
                float best=0;
                Vector2 chosen=default;
                for(int trial=0; trial<Samples; trial++)
                {
                    Vector2 sample=new(left+random.Next(Interior,span-Interior),random.Next(Border,p.Height-Border));
                    float nearest=float.MaxValue;
                    for(int i=first;i<Points.Count;i++)
                    {
                        nearest=Math.Min(nearest,Vector2.DistanceSquared(sample,Points[i]));
                        if(nearest<=best) break;
                    }
                    if(nearest>best){ best=nearest; chosen=sample; }
                }
                if(best<Clearance*Clearance) break;
                Add(zone,chosen.X,chosen.Y);
            }
            ConnectRegion(first,p.Routes);
            // The only inter-region links. Native code assigns their factions and locks.
            foreach(var pair in incoming) Join(pair.Previous,pair.Next,gates[zone]>0);
        }
        // Supply a chain to CreateEndLocation. The game rebuilds the entrance and owns subsequent stages.
        // FindConnectedEndLocations walks the first same-biome *connection* it sees. The inbound
        // connection also carries the end biome. Put it last, or the previous region's exit can
        // become the game's second scripted location. Leave margin for the native edge filter.
        int firstEnd=Points.Count;
        if (span*.7f < (finalCount-1)*Clearance+Border)
            throw new ArgumentException("Insufficient space for end sequence");
        for(int i=0;i<finalCount;i++)
        {
            int node=Add(gates.Count-1,p.Width-span*.7f+i*Clearance,p.Height*.5f);
            if(i>0) Join(node-1,node);
        }
        Join(exits.Single(),firstEnd);
    }

    private void ConnectRegion(int first,int routes)
    {
        int n=Points.Count-first, edgeStart=Links.Count;
        var candidates=new List<Candidate>(n*(n-1)/2);
        for(int a=first;a<Points.Count;a++)
            for(int b=a+1;b<Points.Count;b++)
                candidates.Add(new(a,b,Vector2.DistanceSquared(Points[a],Points[b])));
        candidates.Sort((a,b)=>a.DistanceSquared!=b.DistanceSquared ? a.DistanceSquared.CompareTo(b.DistanceSquared)
            : a.A!=b.A ? a.A.CompareTo(b.A) : a.B.CompareTo(b.B));
        // A Euclidean minimum spanning tree is planar and connects the region independently of its gates.
        foreach(var c in candidates)
        {
            if(Root(c.A)!=Root(c.B)) Join(c.A,c.B);
            if(Links.Count-edgeStart==n-1) break;
        }
        // Remove dead ends first, then add non-crossing local loops. Do not join remote stations across the map.
        int target=Math.Max(n+1,n*routes/60);
        for(int pass=0;pass<2;pass++)
        {
            foreach(var c in candidates)
            {
                if(pass==1 && Links.Count-edgeStart>=target) break;
                if(pass==0 && degree[c.A]>1 && degree[c.B]>1) continue;
                if(degree[c.A]>=5 || degree[c.B]>=5 || c.DistanceSquared>700*700) continue;
                if(Available(c,edgeStart,first)) Join(c.A,c.B);
            }
        }
        if(degree[first]<2) throw new InvalidOperationException("No alternate departure");
    }

    private bool Available(Candidate c,int edgeStart,int first)
    {
        Vector2 a=Points[c.A], b=Points[c.B];
        for(int i=edgeStart;i<Links.Count;i++)
        {
            var e=Links[i];
            if(e.A==c.A && e.B==c.B) return false;
            if(e.A==c.A || e.A==c.B || e.B==c.A || e.B==c.B) continue;
            var u=Points[e.A]; var v=Points[e.B];
            if(Side(a,b,u)*Side(a,b,v)<=0 && Side(u,v,a)*Side(u,v,b)<=0) return false;
        }
        for(int i=first;i<Points.Count;i++)
        {
            if(i==c.A || i==c.B) continue;
            float t=Vector2.Dot(Points[i]-a,b-a)/c.DistanceSquared;
            if(t>0 && t<1 && Vector2.DistanceSquared(Points[i],Vector2.Lerp(a,b,t))<48*48) return false;
        }
        return true;
    }

    private static float Side(Vector2 a,Vector2 b,Vector2 c) =>
        (b.X-a.X)*(c.Y-a.Y)-(b.Y-a.Y)*(c.X-a.X);
}
