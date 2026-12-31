using System;
using System.Collections.Generic;
using Barotrauma;
using Barotrauma.Items.Components;
using BarotraumaLegacyRestoration.Configuration;
using BarotraumaLegacyRestoration.Core;
using BarotraumaLegacyRestoration.PhysicsFoundation;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace BarotraumaLegacyRestoration.Atmospherics;

internal sealed class SpatialAir
{
    internal static bool Enabled => GameMain.NetworkMember==null && Atmosphere.Aerosols &&
        LegacyConfig.SpatialGasSetting?.Value==true;
    private static readonly Dictionary<Hull,SpatialAir> Fields=new();
    private static readonly HashSet<Submarine> Passive=new();
    private readonly Hull hull;
    internal readonly AerosolGrid Grid;
    private Texture2D? texture;
    private readonly Color[] pixels, samples;
    // A one-texel guard band on a 2x presentation grid. Its outside texels
    // are transparent even with LinearClamp. No change to physical cell volume.
    private int TextureWidth => 2 * Grid.Width + 2;
    private int TextureHeight => 2 * Grid.Height + 2;
    private int revision,uploaded=-1;
    private float idle;
    private Vector2 Origin => hull.Position-hull.Size*.5f;

    private SpatialAir(Hull h)
    {
        hull=h;
        Grid=new(h.Size);
        pixels=new Color[TextureWidth*TextureHeight];
        samples=new Color[Grid.Soot.Length];
    }
    private static SpatialAir Field(Hull h)
    {
        if(!Fields.TryGetValue(h,out var f))Fields.Add(h,f=new SpatialAir(h));
        return f;
    }
    internal static void Ignite(Hull h)
    {
        if(!Enabled || h.Submarine is not {} s || s.Info.Type!=SubmarineType.Player)return;
        Passive.Add(s);
        Atmosphere.Trace(h);
    }
    internal static bool Tracing(Submarine? sub)=>Enabled && sub!=null && Passive.Contains(sub);
    internal static bool HasPassive=>Enabled && Passive.Count!=0;
    internal static void Forget(Hull h)
    {
        if(Fields.Remove(h,out var f))f.Dispose();
        Passive.RemoveWhere(s=>s.Removed || s==h.Submarine && !Hull.HullList.Exists(x=>x!=h && x.Submarine==s && !x.Removed));
    }
    internal static void Clear()
    {
        foreach(var f in Fields.Values)f.Dispose();
        Fields.Clear();Passive.Clear();
    }
    private void Dispose()
    {
        if(texture is {} old){texture=null;MainThreadDispatcher.RunAndWait(old.Dispose);}
    }
    internal static void Burn(FireSource fire,double added)
    {
        if(!Enabled || added<=0)return;
        BurnAt(fire.Hull,fire.Position+new Vector2(fire.Size.X*.5f,-fire.Size.Y*.5f),added);
    }
    internal static void BurnAt(Hull h,Vector2 source,double added)
    {
        var f=Field(h);
        source=Vector2.Clamp(source,f.Origin+Vector2.One,f.Origin+h.Size-Vector2.One);
        f.Grid.Add(source-f.Origin,(float)added,Atmosphere.Thermal?(float)added*1.6f:0,0);
    }
    internal static void Port(Hull h,Vector2 point,double delta,Vector2 direction)
    {
        if(!Enabled || (delta<.001 && !Fields.ContainsKey(h)))return;
        var f=Field(h);
        if(delta>0)f.Grid.Add(point-f.Origin,(float)delta,0,0);
        f.Grid.Wind(point-f.Origin,direction);
    }
    // The atmosphere ledger moves mixture once. Carry only the local thermal anomaly
    // and condensed tracer through the dry part of a port, never a second gas packet.
    internal static void Opening(Gap gap,Hull a,Hull b,float open)
    {
        if(!Enabled || open<=0 || a.Submarine!=b.Submarine || gap.Submarine!=a.Submarine ||
            (!Fields.ContainsKey(a) && !Fields.ContainsKey(b)))return;
        var extent=gap.IsHorizontal?new Vector2(0,gap.Rect.Height):new Vector2(gap.Rect.Width,0);
        var wa=CabinWater.Get(a);var wb=CabinWater.Get(b);
        for(int i=0;i<6;i++)
        {
            var p=gap.Position+extent*((i+.5f)/6-.5f);
            if((wa?.Depth(p)??(a.Surface-p.Y))>=0 || (wb?.Depth(p)??(b.Surface-p.Y))>=0)continue;
            bool hotA=Fields.TryGetValue(a,out var ta) && ta.Grid.Mobile(p-ta.Origin);
            bool hotB=Fields.TryGetValue(b,out var tb) && tb.Grid.Mobile(p-tb.Origin);
            if(!hotA && !hotB)continue;
            var fa=Field(a);var fb=Field(b);
            fa.Grid.Connect(p-fa.Origin,fb.Grid,p-fb.Origin,open*.09f);
        }
    }

    internal static void Steam(Hull h,Vector2 p)
    {
        if(!Enabled)return;
        var f=Field(h);
        f.Grid.Add(p-f.Origin,0,28,125);
    }
    internal static void Step(Hull h,GasMixture air)
    {
        if(!Enabled)return;
        if(!Fields.TryGetValue(h,out var f))
        {
            if(air.Smoke<.001)return;
            f=Field(h);
        }
        var tank=CabinWater.Get(h);
        Vector2 up=CabinWater.GravityUp(h);
        var normal=tank?.Surface.Up??Vector2.UnitY;
        float offset=tank?.Surface.Height??(h.WaterVolume/h.Rect.Width-h.Rect.Height*.5f);
        f.Grid.Water(normal,offset+Vector2.Dot(normal,h.Size*.5f));
        f.Grid.Reconcile((float)air.Smoke,h.Size*.5f);
        f.Grid.Step(up);
        f.revision++;
        f.idle=air.Smoke<.001 && Array.TrueForAll(f.Grid.Vapor,v=>v<.01f)?f.idle+Atmosphere.Step:0;
        if(f.idle>6){Fields.Remove(h);f.Dispose();}
    }

    internal static float OpenFraction(Gap gap,Hull a,Hull b)
    {
        var wa=CabinWater.Get(a);var wb=CabinWater.Get(b);
        int dry=0;
        var extent=gap.IsHorizontal?new Vector2(0,gap.Rect.Height):new Vector2(gap.Rect.Width,0);
        for(int i=0;i<8;i++)
        {
            var point=gap.Position+extent*((i+.5f)/8-.5f);
            if((wa==null?point.Y>a.Surface:wa.Depth(point)<0) &&
               (wb==null?point.Y>b.Surface:wb.Depth(point)<0))dry++;
        }
        return dry/8f;
    }

    internal static void Draw(SpriteBatch batch,Camera cam)
    {
        foreach(var f in Fields.Values)
        {
            var h=f.hull;
            if(h.Removed || h.Submarine==null || !Atmosphere.Managed(h))continue;
            bool rotated=HullRoll.TryFrame(h.Submarine,out var frame,true);
            var centre=rotated?frame.WorldPoint(h.Position):h.Position+h.Submarine.DrawPosition;
            var view=cam.WorldView;
            float radius=h.Size.Length()*.5f;
            if(centre.X+radius<view.X || centre.X-radius>view.Right ||
               centre.Y-radius>view.Y || centre.Y+radius<view.Y-view.Height)continue;
            f.DrawRoom(batch,centre,rotated?-frame.Angle:0);
        }
    }
    private void DrawRoom(SpriteBatch batch,Vector2 centre,float rotation)
    {
        var device=batch.GraphicsDevice;
        if(texture==null || texture.IsDisposed || texture.GraphicsDevice!=device)
        {
            texture?.Dispose();
            texture=new Texture2D(device,TextureWidth,TextureHeight);
            uploaded=-1;
        }
        if(uploaded!=revision)
        {
            float cellVolume=Grid.Cell.X*Grid.Cell.Y;
            int stride = TextureWidth;
            // Keep simulation cell centres registered to the cabin, including
            // under rotation. Filter only at the rim, never through a wall.
            for(int i=0;i<Grid.Soot.Length;i++)
            {
                float soot = Grid.Soot[i] / cellVolume;
                float steam = Grid.Vapor[i] / cellVolume;
                float opacity = Grid.IsDry(i) ? 1 - MathF.Exp(-92 * soot - 9 * steam) : 0;
                float mist = steam / (steam + soot * 10 + .0001f);
                var color = Color.Lerp(new Color(78,75,73), new Color(203,219,222), mist);
                color.A = (byte)(242 * opacity);
                samples[i] = color;
            }

            // Each texel centre sits a quarter cell from the simulation sample.
            // Interpolate the optical layer instead of repeating 2x2 flat blocks.
            // Clamp at bulkheads and never paint a submerged cell.
            for (int y = 0; y < Grid.Height; y++)
            for (int x = 0; x < Grid.Width; x++)
            {
                int i = y * Grid.Width + x;
                int first = (2 * (Grid.Height - y) - 1) * stride + 2 * x + 1;
                for (int dy = 0; dy < 2; dy++)
                {
                    bool end = dy == 0 ? y == Grid.Height - 1 : y == 0;
                    int j = end ? i : i + (dy == 0 ? Grid.Width : -Grid.Width);
                    var centreColor = Color.Lerp(samples[i], samples[j], .25f);
                    for (int dx = 0; dx < 2; dx++)
                    {
                        bool side = dx == 0 ? x == 0 : x == Grid.Width - 1;
                        int off = dx == 0 ? -1 : 1;
                        var color = side ? centreColor : Color.Lerp(centreColor,
                            Color.Lerp(samples[i + off], samples[j + off], .25f), .25f);
                        color.A = Grid.IsDry(i) ? (byte)(color.A * (side ? .32f : 1f) * (end ? .32f : 1f)) : (byte)0;
                        pixels[first + dx + dy * stride] = color;
                    }
                }
            }
            texture.SetData(pixels);uploaded=revision;
        }
        var source = new Rectangle(1, 1, 2 * Grid.Width, 2 * Grid.Height);
        batch.Draw(texture,new Vector2(centre.X,-centre.Y),source,Color.White,rotation,
            new Vector2(Grid.Width,Grid.Height),Grid.Cell*.5f,SpriteEffects.None,0);
    }
}

[HarmonyPatch(typeof(Vent),nameof(Vent.Update))]
internal static class AirVentFlow
{
    private static void Postfix(Vent __instance,float deltaTime)
    {
        if(!SpatialAir.Enabled || __instance.Item.InWater || !__instance.ShouldOxygenFlowToHull || __instance.Item.CurrentHull is not {} h ||
           Atmosphere.Get(h) is not {} gas || gas.Smoke<=0 || __instance.Item.Condition<=0)return;
        float supply=Math.Clamp(__instance.TotalOxygenFlow,0,2000);
        if(supply<=0 || deltaTime<=0)return;
        // A supply vent displaces a finite sample of dirty air. The native vent owns oxygen.
        double removed=Math.Min(gas.Smoke,supply*deltaTime*gas.Smoke/Math.Max(1,gas.Total));
        gas.Smoke-=removed;
        SpatialAir.Port(h,__instance.Item.Position,-removed,-CabinWater.GravityUp(h)*(supply*deltaTime*.12f));
    }
}
