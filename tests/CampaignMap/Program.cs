using BarotraumaLegacyRestoration.Campaign;
using System.Diagnostics;
using System.Numerics;
using System.Text.Json;

int[] gates={2,2,2,2,2,1};
var profiles=new[]{
    WorldProfile.Create(WorldSize.Classic), WorldProfile.Create(WorldSize.Large),
    WorldProfile.Create(WorldSize.Custom,1,1,1,1,1), WorldProfile.Create(WorldSize.Custom,20000,9000,200,200,200)
};
string Serialize(WorldGraph graph)=>JsonSerializer.Serialize(new{points=graph.Points.Select(v=>new[]{v.X,v.Y}),links=graph.Links,regions=graph.Regions});
// Optional one-seed-per-line input lets an owner replay a failed graphical trial.
var supplied = args.Length==0 ? null : File.ReadAllLines(args[0]).Where(s=>!string.IsNullOrWhiteSpace(s)).Distinct().ToArray();
if (supplied?.Length==0) throw new ArgumentException("Expected at least one seed");
foreach(var profile in profiles)
{
    var times=new List<double>();
    var locations=new List<int>();
    var links=new List<int>();
    var lengths=new List<int>();
    var signatures=new HashSet<string>();
    int iterations=supplied?.Length ?? 100;
    for(int k=0;k<iterations;k++)
    {
        string seed=supplied?[k] ?? (k==0?"Europa190":"Shelf"+k);
        void Require(bool value,string err){if(!value)throw new Exception($"{profile}, {seed}: {err}");}
        var clock=Stopwatch.StartNew();
        var graph=WorldGraph.Plan(seed,profile,gates,2);
        times.Add(clock.Elapsed.TotalMilliseconds);
        int n=graph.Points.Count;
        var signature=Serialize(graph);
        Require(signatures.Add(signature),"repeated world");
        Require(Serialize(WorldGraph.Plan(seed,profile,gates,2))==signature,"unstable generation");
        // Exercise the data model independently of the game's XML reader.
        var doc=JsonSerializer.Deserialize<Record>(signature)!;
        Require(doc.links.SequenceEqual(graph.Links) && doc.points.Length==n && doc.points.Select((v,i)=>new Vector2(v[0],v[1])==graph.Points[i]).All(x=>x) && doc.regions.SequenceEqual(graph.Regions),"plan round trip");
        var pairs=new HashSet<(int,int)>();
        var adj=Enumerable.Range(0,n).Select(_=>new List<(int To,bool Gate)>()).ToArray();
        foreach(var link in doc.links)
        {
            int a=link.A,b=link.B;
            Require(a!=b && a>=0 && b>=0 && a<n && b<n && pairs.Add((Math.Min(a,b),Math.Max(a,b))),"invalid edge");
            int x=doc.regions[a],y=doc.regions[b];
            Require(Math.Abs(x-y)<=1 && link.Gate==(x!=y && Math.Max(x,y)<5),"crossing");
            adj[a].Add((b,link.Gate));adj[b].Add((a,link.Gate));
        }
        Require(adj[n-2][0].To==n-1 && adj[n-2].Count==2 && adj[n-1].Count==1,
            "native end sequence would include an ordinary location");
        Require(adj[0].Count>=2 && adj[0].All(x=>!x.Gate),"start");
        for(int i=0;i<n;i++)
        {
            var p=graph.Points[i];
            Require(p.X>0 && p.Y>0 && p.X<profile.Width && p.Y<profile.Height && p.X==doc.points[i][0] && p.Y==doc.points[i][1],"coordinates");
            for(int j=0;j<i;j++)
                Require(Vector2.DistanceSquared(p,graph.Points[j])>=WorldGraph.Clearance*WorldGraph.Clearance,"overlap");
        }
        for(int open=0;open<=4;open++)
        {
            var q=new Queue<int>();q.Enqueue(0);
            var dist=Enumerable.Repeat(-1,n).ToArray();dist[0]=0;
            while(q.TryDequeue(out var a))
                foreach(var (b,gate) in adj[a])
                {
                    if(dist[b]>=0 || (gate && Math.Max(doc.regions[a],doc.regions[b])>open))continue;
                    q.Enqueue(b);dist[b]=dist[a]+1;
                }
            for(int i=0;i<n;i++) Require((dist[i]>=0)==(doc.regions[i]<=open || open==4),"inaccessible or bypass");
            if(open<4)Require(doc.links.Count(c=>c.Gate && doc.regions[c.A]==open && dist[c.A]>=0)==gates[open+1],"gate count");
            else lengths.Add(dist[n-2]);
        }
        locations.Add(n);links.Add(doc.links.Length);
    }
    Console.WriteLine(FormattableString.Invariant($"{profile} seeds={iterations} locations={locations.Min()}..{locations.Max()} connections={links.Min()}..{links.Max()} firstFinal={lengths.Min()}..{lengths.Max()} meanMs={times.Average():F3}"));
}
record Record(float[][] points,WorldGraph.Link[] links,int[] regions);
