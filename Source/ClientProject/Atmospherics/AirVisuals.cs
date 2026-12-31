using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.Particles;
using BarotraumaLegacyRestoration.Engineering;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace BarotraumaLegacyRestoration.Atmospherics;

internal static class AirVisuals
{
    private sealed class Timer { internal double Next; }
    private static readonly System.Reflection.FieldInfo? ActiveParticles=
        AccessTools.Field(typeof(ParticleManager),"particlesInCreationOrder");
    private static readonly Dictionary<Hull,(byte Amount,double Until)> Remote=new();
    private static readonly ConditionalWeakTable<Reactor,Timer> SurfaceTimers=new();
    // The game owns particles and textures. Emission slots carry only expiration times.
    private static readonly double[] Expires=new double[96];
    private static int nextSlot;
    private static float elapsed;
    private static double Now=>Timing.TotalTimeUnpaused;
    internal static void Receive(Hull hull,byte amount)
    {
        if(amount==0) Remote.Remove(hull); else Remote[hull]=(amount,Now+8);
    }
    internal static void Forget(Hull hull)
    {
        Remote.Remove(hull);
    }
    internal static void Clear(){Remote.Clear();Array.Clear(Expires);nextSlot=0;SurfaceTimers.Clear();elapsed=0;}

    private static float Concentration(Hull h)
    {
        if(Atmosphere.Authority)
            return Atmosphere.Get(h) is {} a ? (float)a.Percent(a.Smoke) : 0;
        if(!Remote.TryGetValue(h,out var s))return 0;
        if(s.Until>=Now)return s.Amount*.02f;
        Remote.Remove(h);return 0;
    }

    private static bool InView(Rectangle r, Rectangle v)=>
        r.X<v.Right && r.Right>v.X && r.Y>v.Y-v.Height && r.Y-r.Height<v.Y;
    private static bool Watched(Hull h,Camera cam)=>
        InView(h.WorldRect,cam.WorldView) || EngineeringVideo.Observes(h.WorldRect);
    private static bool Enabled=>Atmosphere.Aerosols && (Atmosphere.Devices.Count>0 || SpatialAir.HasPassive);
    private static float Depth(float percent)=>1-MathF.Exp(-.98f*percent);

    // In display coordinates y grows down. Clip both texture coordinates and geometry to the dry Hull.
    internal static void DrawLayer(SpriteBatch batch,Camera cam)
    {
        if(!Enabled || cam==null)return;
        if(SpatialAir.Enabled){SpatialAir.Draw(batch,cam);return;}
        Sprite? sprite=null;
        foreach(var h in Hull.HullList){
            var bounds=h.WorldRect;
            if(!InView(bounds,cam.WorldView))continue;
            float amount=Concentration(h);
            if(amount<.015f)continue;
            sprite??=ParticleManager.FindPrefab("classicairlayer")?.Sprites.FirstOrDefault();
            if(sprite?.Texture==null)return;
            float dry=Math.Clamp(bounds.Y-h.WorldSurface,0,bounds.Height);
            if(dry<1)continue;
            var draw=h.Rect;
            if(h.Submarine!=null)draw.Location+=h.Submarine.DrawPosition.ToPoint();
            float depth=Depth(amount);
            int height=Math.Max(1,(int)MathF.Ceiling(dry*(.10f+1.40f*depth)));
            int visible=Math.Min(height,(int)dry);
            var src=sprite.SourceRect;
            int tile=Math.Clamp((int)(dry*1.65f),128,380);
            int drift=(int)((Now*5+h.ID*41)%tile);
            int left=Math.Max(draw.X,cam.WorldView.X-2),right=Math.Min(draw.Right,cam.WorldView.Right+2);
            var tint=new Color(255,255,255,(int)(255*(1-MathF.Exp(-2.2f*amount))));
            for(int x=left;x<right;){
                int phase=((x-draw.X+drift)%tile+tile)%tile;
                int width=Math.Min(tile-phase,right-x);
                int sx=phase*src.Width/tile;
                var sample=new Rectangle(src.X+sx,src.Y,Math.Max(1,(phase+width)*src.Width/tile-sx),
                    Math.Clamp(visible*src.Height/height,1,src.Height));
                batch.Draw(sprite.Texture,new Rectangle(x,-draw.Y,width,visible),sample,tint);
                x+=width;
            }
        }
    }

    private static void Emit(Hull h,Vector2 point,Vector2 velocity,bool steam,float scale)
    {
        var manager=GameMain.ParticleManager;
        if(manager==null || Expires[nextSlot]>Now || manager.ParticleCount>=manager.MaxParticles-2)return;
        var prefab=ParticleManager.FindPrefab(steam?"classicairvapor":"classicairsoot");
        var p=manager.CreateParticle(prefab,point,velocity,0,h);
        if(p==null)return;
        p.Size*=scale;
        Expires[nextSlot]=Now+(steam?1.2:1.6);
        nextSlot=(nextSlot+1)%Expires.Length;
    }

    internal static void Tick(float dt,Camera cam)
    {
        if(cam==null || !float.IsFinite(dt) || dt<=0)return;
        elapsed+=dt;if(elapsed<.24f)return;elapsed=0;
        if(!Enabled)return;
        foreach(var h in Hull.HullList){
            if(SpatialAir.Enabled || !Watched(h,cam))continue;
            float percent=Concentration(h);
            if(percent<.15f)continue;
            var r=h.WorldRect;
            float bottom=Math.Max(r.Y-r.Height,h.WorldSurface);
            float thickness=(r.Y-bottom)*Depth(percent);
            if(r.Width<64 || thickness<48)continue;
            Emit(h,new Vector2(Rand.Range((float)r.Left+22,r.Right-22),Rand.Range(r.Y-thickness+18,r.Y-24)),
                new Vector2(Rand.Range(-3f,3f),5),false,.85f);
        }
        foreach(var device in Atmosphere.Devices){
            var h=device.Item.CurrentHull; byte kind=device.VisibleLeak;
            if(kind==0 || !device.Mounted || h==null || !Watched(h,cam))continue;
            var pos=device.Item.WorldPosition;
            if(kind==2)pos.Y=Math.Max(pos.Y,h.WorldSurface+3);
            if(pos.Y<=h.WorldSurface || pos.Y>=h.WorldRect.Y)continue;
            float side=device.Item.FlippedX?-1:1;
            Emit(h,pos,new Vector2(side*30,14),kind==2,.8f);
        }
    }

    internal static void HotSurface(Reactor reactor)
    {
        if(!Atmosphere.Thermal || reactor.Temperature<75 || !Atmosphere.WetContact(reactor.Item))return;
        if(reactor.Item.CurrentHull is {} room)SpatialAir.Ignite(room);
        if(!Enabled)return;
        var h=reactor.Item.CurrentHull;
        if(h==null || GameMain.GameScreen?.Cam is not {} cam)return;
        if(Atmosphere.Authority ? !Atmosphere.Managed(h) :
            !Atmosphere.Devices.Any(d=>d.Mounted && d.Item.Submarine==h.Submarine))return;
        var timer=SurfaceTimers.GetOrCreateValue(reactor);
        if(Now<timer.Next)return;
        timer.Next=Now+.25;
        if(SpatialAir.Enabled)
        {
            var p=reactor.Item.Position;
            if(PhysicsFoundation.CabinWater.Get(h) is {} tank)p+=tank.Surface.Up*(tank.Depth(p)+5);
            else p.Y=h.Surface+5;
            SpatialAir.Steam(h,p);
            if(!Watched(h,cam) || PhysicsFoundation.HullRoll.Owns(h.Submarine))return;
        }
        if(!Watched(h,cam))return;
        var rect=reactor.Item.WorldRect;
        float x=Rand.Range(rect.X+rect.Width*.25f,rect.X+rect.Width*.75f);
        Emit(h,new Vector2(x,h.WorldSurface+3),new Vector2(Rand.Range(-5f,5f),24),true,1.1f);
    }

    internal static void DrawFeed(SpriteBatch batch,Camera cam)
    {
        PhysicsFoundation.WaterGeometry.DrawMonitor(batch,cam);
        if(!Enabled)return;
        DrawLayer(batch,cam);
        if(ActiveParticles?.GetValue(GameMain.ParticleManager) is not LinkedList<Particle> active)return;
        foreach(var particle in active){
            if(particle.CurrentHull is not {} room || !InView(room.WorldRect,cam.WorldView))continue;
            var id=particle.Prefab.Identifier;
            if(id=="classicairvapor" || id=="classicairsoot")particle.Draw(batch);
        }
    }
}

[HarmonyPatch(typeof(ParticleManager),nameof(ParticleManager.Draw))]
internal static class AtmosphericAirPass
{
    private static void Postfix(SpriteBatch spriteBatch,bool inWater,bool? inSub,ParticleBlendState blendState,bool? background)
    {
        // The stock flame atlas uses opaque black as additive zero. Keep it
        // in the native dry additive batch and out of the alpha front pass.
        if(!inWater && inSub==null && background==false && blendState==ParticleBlendState.Additive &&
            !EngineeringVideo.Capturing && Screen.Selected==GameMain.GameScreen)
            Perception.Mind.DrawRoom(spriteBatch,additive:true);
        if(!SpatialAir.Enabled && !inWater && inSub==null && background==false && blendState==ParticleBlendState.AlphaBlend &&
            GameMain.GameScreen?.Cam is {} cam) AirVisuals.DrawLayer(spriteBatch,cam);
    }
}

// GameScreen composites additive flames after the air-particle pass. Submit the
// spatial layer in the front pass so extinction affects the flames before the light map.
[HarmonyPatch(typeof(Submarine),nameof(Submarine.DrawFront))]
internal static class InteriorMediumPass
{
    private static void Postfix(SpriteBatch spriteBatch,bool editing,Predicate<MapEntity>? predicate)
    {
        if(editing || predicate!=null || EngineeringVideo.Capturing ||
            Screen.Selected!=GameMain.GameScreen || GameMain.GameScreen?.Cam is not {} camera)return;
        PhysicsFoundation.WaterGeometry.DrawEdges(spriteBatch,camera);
        if(SpatialAir.Enabled)AirVisuals.DrawLayer(spriteBatch,camera);
        Perception.Mind.DrawRoom(spriteBatch);
    }
}

[HarmonyPatch(typeof(Reactor),nameof(Reactor.Update))]
internal static class ReactorSteamPass
{
    private static void Postfix(Reactor __instance)=>AirVisuals.HotSurface(__instance);
}
