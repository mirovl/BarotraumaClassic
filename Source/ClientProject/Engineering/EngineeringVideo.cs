using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.Lights;
using FarseerPhysics;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace BarotraumaLegacyRestoration.Engineering;

public sealed partial class ClassicEngineeringUnit : IDrawableComponent
{
    public Vector2 DrawSize => Kind=="classicvideomonitor"?Item.Rect.Size.ToVector2():Vector2.Zero;
    public void Draw(SpriteBatch batch,bool editing,float itemDepth=-1,Color? overrideColor=null){
        if(editing||Kind!="classicvideomonitor"||EngineeringVideo.Capturing||!Online)return;
        var feed=EngineeringVideo.Request(this);
        if(feed==null){
            Vector2 led=Item.DrawPosition;led.Y=-led.Y;
            led+=Vector2.Transform(new Vector2(30,20)*Item.Scale,Matrix.CreateRotationZ(Item.RotationRad));
            batch.Draw(GUI.WhiteTexture,led,null,Color.DarkOrange,Item.RotationRad,Vector2.Zero,new Vector2(4,2)*Item.Scale,
                SpriteEffects.None,Math.Clamp((itemDepth<0?Item.SpriteDepth:itemDepth)-.0002f,0,1));return;
        }
        Vector2 pos=Item.DrawPosition;pos.Y=-pos.Y;
        var offset=new Vector2(12-115f/2,19-81f/2)*Item.Scale;
        float rot=Item.RotationRad;offset=Vector2.Transform(offset,Matrix.CreateRotationZ(rot));
        batch.Draw(feed,pos+offset,null,Color.White,rot,Vector2.Zero,new Vector2(73f/256,73f/256)*Item.Scale,
            SpriteEffects.None,Math.Clamp((itemDepth<0?Item.SpriteDepth:itemDepth)-.0002f,0,1));
        Perception.Mind.Monitor(Item,batch,pos+offset,rot,73f/256*Item.Scale,Math.Clamp((itemDepth<0?Item.SpriteDepth:itemDepth)-.0003f,0,1),false);
    }
    partial void DrawDisplay(SpriteBatch batch,Rectangle destination){
        var feed=Online?EngineeringVideo.Request(this):null;
        if(feed==null){GUI.DrawRectangle(batch,destination,new Color(22,31,29),true);GUI.DrawString(batch,new Vector2(destination.X+8,destination.Center.Y),Label("nosignal").Value,Color.DarkSeaGreen);return;}
        int w=Math.Min(destination.Width,destination.Height*16/9),h=w*9/16;
        var area=new Rectangle(destination.Center.X-w/2,destination.Center.Y-h/2,w,h);
        batch.Draw(feed,area,Color.White);
        Perception.Mind.Monitor(Item,batch,area.Location.ToVector2(),0,w/256f,0,true);
    }
    protected override void RemoveComponentSpecific(){if(Core.MainThreadDispatcher.IsMainThread)EngineeringVideo.Forget(Item.ID);base.RemoveComponentSpecific();}
}

internal static class EngineeringVideo
{
    private sealed class Feed:IDisposable {
        internal readonly RenderTarget2D Target;
        internal readonly Texture2D Mask;
        internal readonly Color[] Colors=new Color[16*9];
        internal readonly Camera View;
        internal double Last,Seen,Retry;
        public Feed(GraphicsDevice d){
            Target=new RenderTarget2D(d,256,144,false,SurfaceFormat.Color,DepthFormat.None,0,RenderTargetUsage.PreserveContents);
            var audio=GameMain.SoundManager;var listener=audio.ListenerPosition;
            try{Mask=new Texture2D(d,16,9);View=new Camera{AutoUpdateToScreenResolution=false};View.SetResolution(new Point(256,144));}
            catch{Mask?.Dispose();Target.Dispose();throw;}
            finally{audio.ListenerPosition=listener;}
        }
        public void Dispose(){Mask.Dispose();Target.Dispose();}
    }
    private static readonly Dictionary<ushort,Feed> feeds=new();
    private static readonly HashSet<ushort> wanted=new();
    private static SpriteBatch? batch;
    private static BlendState? multiply;
    internal static bool Capturing {get;private set;}
    private static double Now=>Stopwatch.GetTimestamp()/(double)Stopwatch.Frequency;
    internal static Texture2D? Request(ClassicEngineeringUnit monitor){
        ushort id=monitor.CameraId;
        if(Capturing||id==0||!monitor.Online||Entity.FindEntityByID(id) is not Item camera||
           camera.GetComponent<ClassicEngineeringUnit>() is not {Online:true,Kind:"classiccamera"})return null;
        if(wanted.Count<12)wanted.Add(id);
        if(!feeds.TryGetValue(id,out var feed)||feed.Last<=0)return null;
        feed.Seen=Now;return feed.Target;
    }
    internal static bool Observes(Rectangle world)
    {
        double now=Now;
        foreach(var feed in feeds.Values){
            var v=feed.View.WorldView;
            if(now-feed.Seen<1 && world.X<v.Right && world.Right>v.X &&
                world.Y>v.Y-v.Height && world.Y-world.Height<v.Y)return true;
        }
        return false;
    }
    internal static void Forget(ushort id){wanted.Remove(id);if(feeds.Remove(id,out var feed))feed.Dispose();}
    internal static void Clear(){wanted.Clear();foreach(var feed in feeds.Values)feed.Dispose();feeds.Clear();batch?.Dispose();batch=null;multiply?.Dispose();multiply=null;}
    internal static void Update(GraphicsDevice device){
        if(Capturing||(feeds.Count==0&&wanted.Count==0))return;
        double now=Now;
        foreach(var id in feeds.Where(p=>now-p.Value.Seen>1.5||p.Value.Target.IsDisposed||p.Value.Target.GraphicsDevice!=device).Select(p=>p.Key).ToArray())Forget(id);
        if(wanted.Count==0)return;
        var targets=device.GetRenderTargets();
        if(targets.Length!=0)return; // A caller may own a discard-on-bind target. Leave its contents intact.
        var viewport=device.Viewport;var scissor=device.ScissorRectangle;
        var blend=device.BlendState;var depth=device.DepthStencilState;var raster=device.RasterizerState;var sampler=device.SamplerStates[0];
        var texture=device.Textures[0];
        try{
            Capturing=true;batch??=new SpriteBatch(device);
            multiply??=new BlendState{ColorSourceBlend=Blend.DestinationColor,ColorDestinationBlend=Blend.Zero,AlphaSourceBlend=Blend.Zero,AlphaDestinationBlend=Blend.One};
            int updates=0;
            foreach(var id in wanted.OrderBy(id=>feeds.TryGetValue(id,out var f)?f.Last:0).ToArray()){
                if(Entity.FindEntityByID(id) is not Item camera||camera.GetComponent<ClassicEngineeringUnit>() is not {Online:true} unit)continue;
                if(!feeds.TryGetValue(id,out var f)){if(feeds.Count>=4)continue;feeds[id]=f=new(device);}
                f.Seen=now;if(now-f.Last<1.0/12||now<f.Retry||updates>=2)continue;
                try{Render(device,f,camera,unit);f.Last=now;}
                catch(Exception ex){if(f.Retry==0)Core.LegacyLogger.Warning("CCTV capture: "+ex.Message);f.Last=0;f.Retry=now+5;}
                updates++;
            }
        }finally{
            Capturing=false;wanted.Clear();device.SetRenderTargets(targets);device.Viewport=viewport;device.ScissorRectangle=scissor;
            device.BlendState=blend;device.DepthStencilState=depth;device.RasterizerState=raster;device.SamplerStates[0]=sampler;device.Textures[0]=texture;
        }
    }
    private static void Render(GraphicsDevice device,Feed f,Item camera,ClassicEngineeringUnit unit)
    {
        float a=MathHelper.ToRadians(unit.Direction)+camera.RotationRad;
        Vector2 offset=unit.Centered?Vector2.Zero:new Vector2(MathF.Cos(a),MathF.Sin(a))*105;
        if (PhysicsFoundation.HullRoll.TryFrame(camera.Submarine,out var frame)) offset=frame.WorldVector(offset);
        f.View.Position=camera.WorldPosition+offset;
        f.View.Zoom=.9f;
        f.View.UpdateTransform(false,false);
        var bounds=f.View.WorldView;
        device.SetRenderTarget(f.Target);
        var level=Level.Loaded;
        device.Clear(level?.BackgroundColor??new Color(40,54,60));
        var b=batch!;
        if(level!=null){
            // Draw only the biome background at the feed's coordinates. The native tiler borrows
            // these sprite rectangles as scratch space; restore both before the main world pass.
            var parameters=level.GenerationParams;
            var top=parameters.BackgroundTopSprite;var deep=parameters.BackgroundSprite;
            var topRect=top?.SourceRect;var deepRect=deep?.SourceRect;
            b.Begin(SpriteSortMode.Deferred,BlendState.NonPremultiplied,SamplerState.LinearWrap);
            try{parameters.DrawBackgrounds(b,f.View);}
            finally{try{b.End();}finally{if(topRect.HasValue)top!.SourceRect=topRect.Value;if(deepRect.HasValue)deep!.SourceRect=deepRect.Value;}}
        }
        b.Begin(SpriteSortMode.BackToFront,BlendState.NonPremultiplied,SamplerState.LinearClamp,null,null,null,f.View.Transform);
        try{
            // WallList contains only structures with bodies and omits the room's background panels.
            foreach(var entity in MapEntity.MapEntityList){
                if(entity is Structure structure && structure.IsVisible(bounds)){
                    structure.Draw(b,false,true);structure.Draw(b,false,false);
                }else if(entity is Item it && !it.Removed && it.ParentInventory==null && it.IsVisible(bounds)){
                    it.Draw(b,false,true);it.Draw(b,false,false);
                }
            }
            var actors=new Rectangle(bounds.X-96,bounds.Y+96,bounds.Width+192,bounds.Height+192);
            foreach(var ch in Character.CharacterList){
                if(ch.Enabled && ch.InvisibleTimer<=0 && Submarine.RectContains(actors,ch.WorldPosition))ch.Draw(b,f.View);
            }
        }finally{b.End();}
        b.Begin(SpriteSortMode.Deferred,BlendState.NonPremultiplied,SamplerState.LinearClamp,null,null,null,f.View.Transform);
        try{PhysicsFoundation.Ropes.CableRenderer.Draw(b);Atmospherics.AirVisuals.DrawFeed(b,f.View);}finally{b.End();}
        var manager=GameMain.LightManager;
        if(!manager.LightingEnabled)return;
        var center=f.View.WorldViewCenter;
        var ambient=(Hull.FindHull(center)?.AmbientLight??manager.AmbientLight).ToVector3();
        // Keep exposure readable through a CRT. Nearby lights still supply colour and falloff.
        var baseLight=new Vector3(.60f)+ambient*.40f;
        float radius=bounds.Size.ToVector2().Length()*.5f;
        var lights=manager.Lights.Where(l=>l.Enabled && l.Range>0 && l.Color.A>0 &&
            Vector2.DistanceSquared(l.WorldPosition,center)<(l.Range+radius)*(l.Range+radius))
            .OrderBy(l=>Vector2.DistanceSquared(l.WorldPosition,center)).Take(12).ToArray();
        for(int y=0;y<9;y++)for(int x=0;x<16;x++){
            var point=new Vector2(bounds.X+(x+.5f)*bounds.Width/16,bounds.Y-(y+.5f)*bounds.Height/9);
            Vector3 color=baseLight;
            foreach(var l in lights){
                float fall=1-Vector2.Distance(point,l.WorldPosition)/l.Range;
                if(fall>0)color+=l.Color.ToVector3()*fall*fall*(l.Color.A/255f)*Math.Clamp(l.CurrentBrightness,0,1);
            }
            f.Colors[x+y*16]=new Color(Vector3.Clamp(color,Vector3.Zero,Vector3.One));
        }
        f.Mask.SetData(f.Colors);
        b.Begin(SpriteSortMode.Deferred,multiply,SamplerState.LinearClamp);try{b.Draw(f.Mask,new Rectangle(0,0,256,144),Color.White);}finally{b.End();}
    }
}

[HarmonyPatch(typeof(GameScreen),nameof(GameScreen.Draw))]
internal static class EngineeringCameraPass {private static void Prefix(GraphicsDevice graphics)=>EngineeringVideo.Update(graphics);}
[HarmonyPatch(typeof(Submarine),nameof(Submarine.Unload))]
internal static class EngineeringVideoUnload {private static void Prefix(){if(Core.MainThreadDispatcher.IsMainThread)EngineeringVideo.Clear();}}
