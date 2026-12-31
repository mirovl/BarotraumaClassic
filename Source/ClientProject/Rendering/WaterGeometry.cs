using System;
using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace BarotraumaLegacyRestoration.PhysicsFoundation;

[HarmonyPatch(typeof(Hull),"UpdateVertices",typeof(Camera),typeof(EntityGrid),typeof(WaterRenderer))]
internal static class WaterGeometry
{
    private static bool Prefix(Hull __instance,Camera cam,EntityGrid entityGrid,WaterRenderer renderer,
        out HullRoll.WaterStart __state)
    {
        HullRoll.BeforeWater(entityGrid,renderer,out __state);
        var h=__instance;
        if(CabinWater.Get(h) is not {} tank)return true;
        Vector2 centre=h.Position+h.Submarine.DrawPosition;
        var view=cam.WorldView;
        Vector2 world=HullRoll.TryFrame(h.Submarine,out var frame,true)?frame.WorldPoint(h.Position):centre;
        float radius=h.Size.Length()*.5f;
        if(world.X+radius<view.Left || world.X-radius>view.Right || world.Y-radius>view.Y ||
           world.Y+radius<view.Y-view.Height)return false;
        Span<Vector2> points=stackalloc Vector2[6];
        var seam=new WetSeam(h,tank.Surface);
        int start=renderer.PositionInBuffer, cursor=__state.Water;
        if(!renderer.IndoorsVertices.TryGetValue(entityGrid,out var vertices))
            renderer.IndoorsVertices[entityGrid]=vertices=new VertexPositionColorTexture[WaterRenderer.DefaultIndoorsBufferSize];
        if(start+seam.Segments*9>renderer.vertices.Length ||
           cam.Zoom>.6f && cursor+seam.Segments*27>vertices.Length)return true;
        Span<Vector2> strip=stackalloc Vector2[8];
        var transform=cam.Transform*Matrix.CreateOrthographic(GameMain.GraphicsWidth,GameMain.GraphicsHeight,-1,1)*.5f;
        for(int segment=0;segment<seam.Segments;segment++)
        {
            int dry=h.WaterVolume>=h.Volume?0:seam.Clip(h.Size,segment,points,false);
            for(int i=2;i<dry;i++)
            {
                for(int j=0;j<3;j++)
                {
                    var point=centre+points[j==0?0:i+j-2];
                    var uv=Vector2.Transform(new Vector2(point.X,-point.Y),transform);
                    renderer.vertices[start++]=new VertexPositionTexture(new Vector3(point,0),uv);
                }
            }
            if(cam.Zoom<=.6f)continue;
            int wet=seam.Clip(h.Size,segment,points,true);
            for(int i=2;i<wet;i++)
            {
                for(int j=0;j<3;j++)
                {
                    Vector2 v=points[j==0?0:i+j-2];
                    vertices[cursor++]=new VertexPositionColorTexture(new Vector3(centre+v,0),renderer.IndoorsWaterColor,Vector2.Zero);
                }
            }
            // Clip the crest to both the tank and a narrow strip below the same free surface.
            if(dry>2 && cursor+18<=vertices.Length)
            {
                int count=0;
                for(int i=0;i<wet;i++)
                {
                    var a=points[i];var b=points[(i+1)%wet];
                    float da=seam.Depth(a),db=seam.Depth(b);
                    if(da<=7)strip[count++]=a;
                    if((da<=7)!=(db<=7))strip[count++]=Vector2.Lerp(a,b,(7-da)/(db-da));
                }
                for(int i=2;i<count;i++)
                {
                    for(int j=0;j<3;j++)
                    {
                        var v=strip[j==0?0:i+j-2];
                        var tint=Color.Lerp(renderer.IndoorsSurfaceTopColor,renderer.IndoorsSurfaceBottomColor,
                            Math.Clamp(seam.Depth(v)/7,0,1));
                        vertices[cursor++]=new VertexPositionColorTexture(new Vector3(centre+v,0),tint,Vector2.Zero);
                    }
                }
            }
        }
        renderer.PositionInBuffer=start;
        renderer.PositionInIndoorsBuffer[entityGrid]=cursor;
        return false;
    }

    // Subtle meniscus at the two intersections of the simulated plane with the walls.
    internal static void DrawEdges(SpriteBatch batch,Camera cam)
    {
        if(!CabinWater.Enabled || cam.Zoom<.45f)return;
        Span<Vector2> vertices=stackalloc Vector2[6];
        var view=cam.WorldView;
        foreach(var h in Hull.HullList)
        {
            if(h.WaterVolume<=1 || h.WaterVolume>=h.Volume-1 || CabinWater.Get(h) is not {} tank)continue;
            bool rolled=HullRoll.TryFrame(h.Submarine,out var frame,true);
            var centre=rolled?frame.WorldPoint(h.Position):h.Position+h.Submarine.DrawPosition;
            float radius=h.Size.Length()*.5f;
            if(centre.X+radius<view.X || centre.X-radius>view.Right ||
               centre.Y-radius>view.Y || centre.Y+radius<view.Y-view.Height)continue;
            var seam=new WetSeam(h,tank.Surface);
            for(int part=0;part<seam.Segments;part++)
            {
                int n=seam.Clip(h.Size,part,vertices,true);
                Vector2? first=null;
                for(int i=0;i<n;i++)
                {
                    if(Math.Abs(seam.Depth(vertices[i]))>.02f)continue;
                    if(first==null){first=vertices[i];continue;}
                    var tangent=vertices[i]-first.Value;
                    float length=tangent.Length();
                    if(length<.01f)continue;
                    var local=h.Position+first.Value;
                    var p=rolled?frame.WorldPoint(local):local+h.Submarine.DrawPosition;
                    float angle=MathF.Atan2(-tangent.Y,tangent.X)-(rolled?frame.Angle:0);
                    batch.Draw(GUI.WhiteTexture,new Vector2(p.X,-p.Y),null,new Color(153,196,203,125),
                        angle,new Vector2(0,.5f),new Vector2(length,1.35f),SpriteEffects.None,0);
                    break;
                }
            }
        }
    }

    internal static void DrawMonitor(SpriteBatch batch,Camera cam)
    {
        if(!CabinWater.Enabled)return;
        foreach(var h in Hull.HullList)
        {
            if(CabinWater.Get(h) is not {} tank)continue;
            bool rolled=HullRoll.TryFrame(h.Submarine,out var frame,true);
            var centre=rolled?frame.WorldPoint(h.Position):h.Position+h.Submarine.DrawPosition;
            var view=cam.WorldView;
            float radius=h.Size.Length()*.5f;
            if(centre.X+radius<view.X || centre.X-radius>view.Right ||
               centre.Y-radius>view.Y || centre.Y+radius<view.Y-view.Height)continue;
            // Small CCTV targets can represent a clipped plane with at most 64 local strips.
            var seam=new WetSeam(h,tank.Surface);
            float across=seam.Axis(h.Size);
            int columns=Math.Clamp((int)(across/5),1,64);
            float width=across/columns;
            float normal=seam.AcrossX?tank.Surface.Up.Y:tank.Surface.Up.X;
            for(int i=0;i<columns;i++)
            {
                float x=(i+.5f)*width-across*.5f;
                float lo=-(seam.AcrossX?h.Size.Y:h.Size.X)*.5f,hi=-lo;
                float line=seam.Depth(seam.Point(x,0))/normal;
                if(normal>0)hi=Math.Min(hi,line);else lo=Math.Max(lo,line);
                if(hi<=lo)continue;
                var origin=h.Position+(seam.AcrossX?new Vector2(x-width*.5f,hi):new Vector2(lo,x+width*.5f));
                var pos=rolled?frame.WorldPoint(origin):origin+h.Submarine.DrawPosition;
                batch.Draw(GUI.WhiteTexture,new Vector2(pos.X,-pos.Y),null,new Color(30,85,117,105),
                    rolled?-frame.Angle:0,Vector2.Zero,seam.Point(width,hi-lo),SpriteEffects.None,0);
            }
        }
    }

    private static void Postfix(Hull __instance,Camera cam,EntityGrid entityGrid,WaterRenderer renderer,
        HullRoll.WaterStart __state) => HullRoll.AfterWater(__instance,cam,entityGrid,renderer,__state);
}
