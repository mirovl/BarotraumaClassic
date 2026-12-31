using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Barotrauma;
using FarseerPhysics;
using FarseerPhysics.Common;
using FarseerPhysics.Collision.Shapes;
using FarseerPhysics.Dynamics;
using Microsoft.Xna.Framework;
using Voronoi2;

namespace BarotraumaLegacyRestoration.Industry;

// One immutable baseline per touched native cell. Unaffected fixtures stay in the native broad phase.
internal sealed class RockCell
{
    private static readonly ConditionalWeakTable<Fixture,object> retired=new();
    private static readonly object marker=new();
    internal static bool Retired(Fixture? fixture) =>
        fixture!=null && fixture.Body==null && retired.TryGetValue(fixture,out _);
    private void Detach(Fixture fixture)
    {
        Cell.Body.Remove(fixture);
        retired.GetValue(fixture,static _=>marker);
    }
    internal readonly VoronoiCell Cell;
    internal readonly List<Fixture> Original;
    internal List<Fixture> Live;
    private readonly List<GraphEdge> edges;
    private readonly List<Vector2> vertices;
    private readonly CellType type;
    internal Dictionary<GraphEdge, Vector2> Normals = new();

    internal RockCell(VoronoiCell cell)
    {
        Cell = cell;
        Original = cell.Body.FixtureList.Where(f => f.UserData == cell).ToList();
        Live = Original;
        edges = cell.Edges;
        vertices = cell.BodyVertices;
        type = cell.CellType;
    }

    internal void Restore()
    {
        foreach (var f in Live.Except(Original)) if (f.Body == Cell.Body) Detach(f);
        foreach (var f in Original) if (f.Body == null) Cell.Body.Add(f, false);
        Cell.Edges = edges;
        Cell.BodyVertices = vertices;
        Cell.CellType = type;
    }

    internal bool Contains(Vector2 point)
    {
        point = ConvertUnits.ToSimUnits(point);
        Cell.Body.GetTransform(out var transform);
        foreach (var f in Live)
            if (f.Shape.TestPoint(ref transform, ref point)) return true;
        return false;
    }

    internal sealed class Change
    {
        internal readonly RockCell Owner;
        internal double RemovedArea;
        internal readonly List<Fixture> Removed = new(), Added = new(), Remaining = new();
        internal readonly List<GraphEdge> Edges = new();
        internal readonly Dictionary<GraphEdge, Vector2> Normals = new();
        internal readonly List<Vector2> Vertices = new();
        internal Change(RockCell owner) => Owner = owner;
        internal void Swap()
        {
            foreach (var f in Removed) Owner.Detach(f);
            foreach (var f in Added) Owner.Cell.Body.Add(f, false);
        }
        internal void Undo()
        {
            foreach (var f in Added) if (f.Body == Owner.Cell.Body) Owner.Detach(f);
            foreach (var f in Removed) if (f.Body == null) Owner.Cell.Body.Add(f, false);
        }
        internal void Publish()
        {
            Owner.Cell.Edges = Edges;
            Owner.Cell.BodyVertices = Vertices;
            Owner.Cell.CellType = Remaining.Count == 0 ? CellType.Empty : Owner.type;
            Owner.Normals = Normals;
            Owner.Live = Remaining;
        }
    }

    private Vector2 World(Vector2 sim) => ConvertUnits.ToDisplayUnits(Cell.Body.GetWorldPoint(sim));
    internal Change? Prepare(RockBox box)
    {
        var change = new Change(this);
        var intervals = Enumerable.Range(0, 4).Select(_ => new List<(float a,float b)>()).ToArray();
        foreach (var f in Live)
        {
            if (f.Shape is not PolygonShape shape) throw new InvalidOperationException("Unsupported terrain fixture");
            var polygon = shape.Vertices.Select(World).ToList();
            var parts = box.Subtract(polygon, p => p, Vector2.Lerp);
            if (parts == null) { change.Remaining.Add(f); CollectSides(polygon); continue; }
            change.Removed.Add(f);
            change.RemovedArea += RockBox.Area(box.Inside(polygon,p=>p,Vector2.Lerp),p=>p);
            foreach (var part in parts)
            {
                // A zero-area or sub-slop shard cannot form a stable Farseer contact.
                for (int j = part.Count - 1; j >= 0 && part.Count > 2; j--)
                    if (Vector2.DistanceSquared(part[j],part[(j+1)%part.Count]) < .02f) part.RemoveAt(j);
                if (RockBox.Area(part,p=>p) < 2) continue;
                if (part.Count <= FarseerPhysics.Settings.MaxPolygonVertices) AddPart(part);
                else for (int i=1;i+1<part.Count;i++) AddPart(new(){part[0],part[i],part[i+1]});
                void AddPart(List<Vector2> points)
                {
                    if (RockBox.Area(points,p=>p)<2) return;
                    var verts = new Vertices(points.Select(p => Cell.Body.GetLocalPoint(ConvertUnits.ToSimUnits(p))));
                    verts.ForceCounterClockWise();
                    var piece = new Fixture(new PolygonShape(verts,shape.Density), f.CollisionCategories,f.CollidesWith)
                    { UserData=Cell, Friction=f.Friction, Restitution=f.Restitution };
                    change.Added.Add(piece); change.Remaining.Add(piece);
                    CollectSides(points);
                }
            }
        }
        if (change.Removed.Count == 0) return null;
        if (change.Remaining.Count > 384) throw new TerrainLimitException("cell fixture budget");
        if (change.Remaining.Count == 0) return change;

        foreach (var edge in Cell.Edges)
        {
            if (!box.Segment(edge.Point1,edge.Point2,out float from,out float to))
            {
                change.Edges.Add(edge);
                if (Normals.TryGetValue(edge,out var n)) change.Normals.Add(edge,n);
                continue;
            }
            Copy(0,from); Copy(to,1);
            void Copy(float a,float b)
            {
                var p = Vector2.Lerp(edge.Point1,edge.Point2,a);
                var q = Vector2.Lerp(edge.Point1,edge.Point2,b);
                if (Vector2.DistanceSquared(p,q)<.02f) return;
                var copy = new GraphEdge(p,q){Cell1=edge.Cell1, Cell2=edge.Cell2,Site1=edge.Site1,Site2=edge.Site2,
                    IsSolid=edge.IsSolid, OutsideLevel=edge.OutsideLevel,NextToMainPath=edge.NextToMainPath,
                    NextToSidePath=edge.NextToSidePath, NextToCave=edge.NextToCave};
                change.Edges.Add(copy);
                if (Normals.TryGetValue(edge,out var n)) change.Normals.Add(copy,n);
            }
        }
        for (int side=0;side<4;side++)
        {
            var ranges = intervals[side];
            ranges.Sort();
            for(int i=0;i<ranges.Count;i++)
            {
                var (a,b) = ranges[i];
                while (i+1<ranges.Count && ranges[i+1].a<=b+.02f) b=Math.Max(b,ranges[++i].b);
                var edge=new GraphEdge(box.AtSide(a,side),box.AtSide(b,side)){ Cell1=Cell,Site1=Cell.Site,IsSolid=true };
                change.Edges.Add(edge); change.Normals.Add(edge, RockBox.IntoCut(side));
            }
        }
        change.Vertices.AddRange(change.Edges.SelectMany(e=>new[]{e.Point1,e.Point2}).Distinct());
        return change;

        void CollectSides(List<Vector2> points)
        {
            for(int j=0;j<points.Count;j++)
            {
                var p=points[j];var q=points[(j+1)%points.Count];
                for(int s=0;s<4;s++)
                {
                    if(Math.Abs(box.Margin(p,s))>.03f || Math.Abs(box.Margin(q,s))>.03f) continue;
                    float a=box.Along(p,s), b=box.Along(q,s);
                    float lo=Math.Max(Math.Min(a,b),s<2?box.Bottom:box.Left);
                    float hi=Math.Min(Math.Max(a,b),s<2?box.Top:box.Right);
                    if(hi-lo>.1f) intervals[s].Add((lo,hi));
                }
            }
        }
    }
}

internal sealed class TerrainLimitException : Exception
{
    internal TerrainLimitException(string reason) : base(reason) { }
}
