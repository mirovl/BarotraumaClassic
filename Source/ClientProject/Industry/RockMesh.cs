using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Surface = Microsoft.Xna.Framework.Graphics.VertexPositionColorTexture;
using Inner = Microsoft.Xna.Framework.Graphics.VertexPositionColor;

namespace BarotraumaLegacyRestoration.Industry;

// The original CPU arrays, GPU buffers and textures always remain owned by LevelRenderer.
// Subdivide crossing triangles at fixed page boundaries so adjacent pages cannot overpaint another layer.
internal sealed class RockMesh : IDisposable
{
    private const int PageSize = 4608;
    private static readonly FieldInfo Buffers = AccessTools.Field(typeof(LevelRenderer),"vertexBuffers");
    private static readonly FieldInfo SurfaceField = AccessTools.Field(typeof(LevelWallVertexBuffer),"wallVertices");
    private static readonly FieldInfo EdgeField = AccessTools.Field(typeof(LevelWallVertexBuffer),"wallEdgeVertices");
    private static readonly FieldInfo InnerField = AccessTools.Field(typeof(LevelWallVertexBuffer),"wallInnerVertices");
    internal static bool Bound => Buffers!=null && SurfaceField!=null && EdgeField!=null && InnerField!=null;
    internal readonly List<LevelWallVertexBuffer> Originals;
    private readonly List<Page> pages = new();
    private readonly float uvScale, edgeOut, edgeReach;
    private readonly Color wallColor;
    private static Vector2 XY(Vector3 p) => new(p.X,p.Y);
    private static Surface Lerp(Surface a,Surface b,float t) => new(Vector3.Lerp(a.Position,b.Position,t),Color.Lerp(a.Color,b.Color,t),Vector2.Lerp(a.TextureCoordinate,b.TextureCoordinate,t));
    private static Inner Lerp(Inner a,Inner b,float t) => new(Vector3.Lerp(a.Position,b.Position,t),Color.Lerp(a.Color,b.Color,t));
    // Wall edge quads extend beyond collision. Carry their physical attachment through each clip.
    private readonly record struct RimVertex(Surface Ink,Vector2 Support);
    private static RimVertex Lerp(RimVertex a,RimVertex b,float t)=>
        new(Lerp(a.Ink,b.Ink,t),Vector2.Lerp(a.Support,b.Support,t));
    private sealed class Page : IDisposable
    {
        internal readonly LevelWallVertexBuffer Source;
        internal RockBox Bounds;
        internal List<Surface> Surface = new();
        internal List<RimVertex> Edge = new();
        internal List<Inner> Inner = new();
        internal int LastVisible;
        internal LevelWallVertexBuffer? GPU;
        internal Page(LevelWallVertexBuffer source) { Source=source; Bounds=new(float.MaxValue,float.MaxValue,float.MinValue,float.MinValue); }
        internal void Upload()
        {
            GPU ??= new LevelWallVertexBuffer(Array(Surface),Edge.Count==0?new Surface[3]:Edge.Select(v=>v.Ink).ToArray(),Array(Inner),Source.WallTexture,Source.EdgeTexture);
            static T[] Array<T>(List<T> p) => p.Count==0 ? new T[3] : p.ToArray();
        }
        public void Dispose()
        {
            GPU?.WallInnerBuffer?.Dispose();
            GPU?.Dispose(); GPU=null;
        }
    }

    private IEnumerator<int>? preparation;
    internal bool Ready=>preparation==null;
    internal void PrepareStep()
    {
        if(preparation==null)return;
        var timer=System.Diagnostics.Stopwatch.StartNew();
        do {
            if(!preparation.MoveNext()){preparation.Dispose();preparation=null;break;}
        }while(timer.Elapsed.TotalMilliseconds<1.5);
    }
    internal RockMesh(Level level)
    {
        Originals=new((List<LevelWallVertexBuffer>)Buffers.GetValue(level.Renderer)!);
        if(Originals.Count==0) throw new InvalidOperationException("No static rock mesh");
        wallColor=level.GenerationParams.WallColor;
        uvScale=level.GenerationParams.WallTextureSize;
        edgeOut=level.GenerationParams.WallEdgeExpandOutwardsAmount;
        edgeReach=Math.Max(edgeOut,level.GenerationParams.WallEdgeExpandInwardsAmount)+2;
        preparation=Partition().GetEnumerator();
    }
    private IEnumerable<int> Partition()
    {
        foreach(var original in Originals)
        {
            var index=new Dictionary<Point,Page>();
            foreach(var batch in Split((Surface[])SurfaceField.GetValue(original)!, p=>p.Surface, v=>XY(v.Position), Lerp))yield return batch;
            var edge=(Surface[])EdgeField.GetValue(original)!;
            var quad=new RimVertex[6];
            for(int i=0;i<edge.Length;i+=6)
            {
                if(i+5>=edge.Length)
                {
                    // A native empty layer can be padded with a single degenerate triangle.
                    if(edge.Length-i==3 && Vector3.Cross(edge[i+1].Position-edge[i].Position,edge[i+2].Position-edge[i].Position).LengthSquared()<.001f)break;
                    throw new InvalidOperationException("Unsupported native terrain edge layout");
                }
                Vector2 Support(int outer,int inner)
                {
                    var a=XY(edge[i+outer].Position);var delta=XY(edge[i+inner].Position)-a;
                    return delta.LengthSquared()<.001f?a:a+Vector2.Normalize(delta)*(edgeOut+.02f);
                }
                var left=Support(0,2);var right=Support(1,5);
                for(int v=0;v<6;v++)quad[v]=new(edge[i+v],v is 0 or 2 or 3?left:right);
                foreach(var batch in Split(quad,p=>p.Edge,v=>XY(v.Ink.Position),Lerp))yield return batch;
            }
            foreach(var batch in Split((Inner[]?)InnerField.GetValue(original) ?? System.Array.Empty<Inner>(), p=>p.Inner, v=>XY(v.Position), Lerp))yield return batch;
            IEnumerable<int> Split<T>(T[] input,Func<Page,List<T>> layer,Func<T,Vector2> xy,Func<T,T,float,T> lerp)
            {
                for(int i=0;i<input.Length;i+=3)
                {
                    if((i/3 & 63)==0)yield return i;
                    var a=xy(input[i]);var b=xy(input[i+1]);var c=xy(input[i+2]);
                    var min=Vector2.Min(a,Vector2.Min(b,c));var max=Vector2.Max(a,Vector2.Max(b,c));
                    int xmin=(int)MathF.Floor(min.X/PageSize), xmax=(int)MathF.Floor(max.X/PageSize);
                    int ymin=(int)MathF.Floor(min.Y/PageSize), ymax=(int)MathF.Floor(max.Y/PageSize);
                    for(int y=ymin;y<=ymax;y++)
                    for(int x=xmin;x<=xmax;x++)
                    {
                        var bounds=new RockBox(x*PageSize,y*PageSize,(x+1)*PageSize,(y+1)*PageSize);
                        List<T>? piece=null;
                        if(xmin!=xmax || ymin!=ymax)
                        {
                            piece=bounds.Inside(new List<T>{ input[i],input[i+1],input[i+2] },xy,lerp);
                            if(piece.Count<3 || RockBox.Area(piece,xy)<.005f)continue;
                        }
                        var key=new Point(x,y);
                        if(!index.TryGetValue(key,out var p)){p=new(original){Bounds=bounds};index.Add(key,p);pages.Add(p);}
                        var dst=layer(p);
                        if(piece==null){dst.Add(input[i]);dst.Add(input[i+1]);dst.Add(input[i+2]);}
                        else for(int j=1;j+1<piece.Count;j++){dst.Add(piece[0]);dst.Add(piece[j]);dst.Add(piece[j+1]);}
                    }
                }
            }
        }
    }

    internal sealed class Change : IDisposable
    {
        private readonly List<(int slot,Page next)> pending=new();
        private readonly RockMesh owner;
        internal Change(RockMesh mesh,RockBox box)
        {
            owner=mesh;
            var band=box.Expand(32);
            bool clipped = false, removedInner = false;
            try
            {
                for(int i=0;i<mesh.pages.Count;i++)
                {
                    var p=mesh.pages[i];
                    if(!p.Bounds.Overlaps(box.Expand(mesh.edgeReach+32))) continue;
                    var next=new Page(p.Source){Bounds=p.Bounds};
                    clipped=false;
                    next.Surface=Clip(p.Surface, v=>XY(v.Position),Lerp);
                    next.Edge=Clip(p.Edge, v=>XY(v.Ink.Position),Lerp);
                    // Trim the projecting part as well when its original wall segment lost support.
                    var edges=new List<RimVertex>(next.Edge.Count);
                    for(int j=0;j<next.Edge.Count;j+=3)
                    {
                        var a=next.Edge[j];var b=next.Edge[j+1];var c=next.Edge[j+2];
                        if(Touches(box,a.Support,b.Support,c.Support))
                        {
                            var tri=new List<RimVertex>{a,b,c};
                            var inside=box.Inside(tri,v=>v.Support,Lerp);
                            if(inside.Count>=3 && RockBox.Area(inside,v=>XY(v.Ink.Position))>.01f)
                            {
                                for(int side=0;side<4 && tri.Count>=3;side++)
                                {
                                    var kept=box.Half(tri,side,false,v=>v.Support,Lerp);
                                    if(kept.Count>=3 && RockBox.Area(kept,v=>XY(v.Ink.Position))>.01f)Fan(kept,edges);
                                    tri=box.Half(tri,side,true,v=>v.Support,Lerp);
                                }
                                clipped=true;continue;
                            }
                        }
                        edges.Add(a);edges.Add(b);edges.Add(c);
                    }
                    next.Edge=edges;
                    bool surfaceChanged=clipped; clipped=false;
                    next.Inner=Clip(p.Inner, v=>XY(v.Position),Lerp);
                    removedInner |= clipped;
                    bool touched=clipped || surfaceChanged;
                    // Expose the local material under the former black wall interior.
                    for(int j=0;j<next.Inner.Count;j+=3)
                    {
                        var a=next.Inner[j];var b=next.Inner[j+1];var c=next.Inner[j+2];
                        if(!Touches(band,XY(a.Position),XY(b.Position),XY(c.Position))) continue;
                        var rim=band.Inside(new List<Inner>{a,b,c},v=>XY(v.Position),Lerp);
                        if(rim.Count<3 || RockBox.Area(rim,v=>XY(v.Position))<.1f) continue;
                        var corners=rim.Select(v=>
                        {
                            var at=XY(v.Position);
                            float depth=Math.Max(0,Math.Max(Math.Max(box.Left-at.X,at.X-box.Right),Math.Max(box.Bottom-at.Y,at.Y-box.Top)));
                            return new Surface(v.Position,Color.Lerp(mesh.wallColor,Color.Black,Math.Clamp(depth/32,0,1)),at/mesh.uvScale);
                        }).ToList();
                        Fan(corners,next.Surface);touched=true;
                    }
                    if(!touched) continue;
                    if(next.Surface.Count+next.Edge.Count+next.Inner.Count>180000)
                        throw new TerrainLimitException("local mesh vertex budget");
                    pending.Add((i,next));
                    next.Upload();
                }
                if(!removedInner || pending.Count==0) throw new InvalidOperationException("Collider has no matching rock mesh");
            }
            catch { Dispose();throw; }

            List<T> Clip<T>(List<T> src,Func<T,Vector2> xy,Func<T,T,float,T> lerp)
            {
                var dst=new List<T>(src.Count);
                for(int j=0;j<src.Count;j+=3)
                {
                    T a=src[j], b=src[j+1], c=src[j+2];
                    if(Touches(box,xy(a),xy(b),xy(c)))
                    {
                        var remaining=box.Subtract(new List<T>{a,b,c},xy,lerp);
                        if(remaining!=null) { clipped=true; foreach(var poly in remaining) Fan(poly,dst); continue; }
                    }
                    dst.Add(a);dst.Add(b);dst.Add(c);
                }
                return dst;
            }
        }
        private static bool Touches(RockBox box,Vector2 a,Vector2 b,Vector2 c)
        {
            var lo=Vector2.Min(a,Vector2.Min(b,c));var hi=Vector2.Max(a,Vector2.Max(b,c));
            return box.Overlaps(new(lo.X,lo.Y,hi.X,hi.Y));
        }
        private static void Fan<T>(List<T> p,List<T> dst)
        {
            for(int j=1;j+1<p.Count;j++){dst.Add(p[0]);dst.Add(p[j]);dst.Add(p[j+1]);}
        }
        internal void Publish()
        {
            foreach(var (i,next) in pending){var old=owner.pages[i];owner.pages[i]=next;old.Dispose();}
            pending.Clear();
        }
        public void Dispose(){foreach(var (_,p) in pending)p.Dispose();pending.Clear();}
    }

    private int drawIndex;
    private readonly List<LevelWallVertexBuffer> visible=new();
    internal void Select(Camera camera,List<LevelWallVertexBuffer> target)
    {
        var r=camera.WorldView;
        var view=new RockBox(r.X,r.Y-r.Height,r.X+r.Width,r.Y).Expand(32);
        visible.Clear(); drawIndex++;
        foreach(var page in pages)
        {
            if(!page.Bounds.Overlaps(view)){if(page.GPU!=null && unchecked(drawIndex-page.LastVisible)>120)page.Dispose();continue;}
            page.LastVisible=drawIndex;
            page.Upload(); visible.Add(page.GPU!);
        }
        // RenderWalls also renders independent native ice. Keep its nonempty-list guard satisfied.
        if(visible.Count==0 && pages.Count>0){pages[0].Upload();visible.Add(pages[0].GPU!);}
        target.Clear();target.AddRange(visible);
    }
    public void Dispose(){preparation?.Dispose();preparation=null;foreach(var page in pages)page.Dispose();pages.Clear();visible.Clear();}
}
