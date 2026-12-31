using System;
using System.Linq;
using Barotrauma;
using Barotrauma.Particles;
using BarotraumaLegacyRestoration.PhysicsFoundation;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace BarotraumaLegacyRestoration.Perception;

internal static partial class Mind
{
    private static Vector2 ScreenPoint(Vector2 p)=>new(p.X,-p.Y);
    private static Vector2 World(Hull h,Vector2 p)=>HullRoll.TryFrame(h.Submarine,out var frame,true)?
        frame.WorldPoint(p):p+(h.Submarine?.DrawPosition??Vector2.Zero);

    // All coordinates in a canvas are pixels, y down. No render-target, viewport
    // or batch changes. In particular no proxy is written into a CCTV texture.
    private readonly struct Canvas
    {
        private readonly SpriteBatch batch;
        private readonly Vector2 origin;
        private readonly float rotation,scale,depth,gain;
        private readonly bool ui;
        internal Canvas(SpriteBatch b,Vector2 p,float turn,float size,float alpha,bool hud=false,float z=0)
            =>(batch,origin,rotation,scale,gain,ui,depth)=(b,p,turn,size,alpha,hud,z);
        internal Vector2 Transform(float x,float y)=>origin+new Vector2(
            x*MathF.Cos(rotation)-y*MathF.Sin(rotation),x*MathF.Sin(rotation)+y*MathF.Cos(rotation))*scale;
        internal void Box(float x,float y,float w,float h,Color color,float opacity,float angle=0)
        {
            if(w<=0 || h<=0)return;
            var a=Math.Clamp(opacity*gain,0,1);
            if(a<.003f)return;
            Color tint=ui?color*a:new Color(color.R,color.G,color.B,(byte)(a*255));
            batch.Draw(GUI.WhiteTexture,Transform(x,y),null,tint,rotation+angle,
                Vector2.Zero,new Vector2(w,h)*scale,SpriteEffects.None,depth);
        }
        // Reuse the game's animated sheet, without instantiating a Particle or FireSource.
        internal void Flame(SpriteSheet sheet,float time,float x,float size)
        {
            Vector2 frame=sheet.FrameSize.ToVector2();
            float t=time%1;
            var here=Transform(x+3*MathF.Sin(time*8),-17-t*16);
            float a=gain*MathF.Sin(t*MathF.PI)*.91f;
            sheet.Draw(batch,(int)(t*sheet.FrameCount),here,new Color(255,215,146,(int)(a*255)),
                frame*.5f,rotation,new Vector2(size/frame.X,size*1.52f/frame.Y)*scale,SpriteEffects.None,depth);
        }
        internal void Fog(float x,float y,float w,float h,float opacity)
        {
            var sprite=ParticleManager.FindPrefab("classicairlayer")?.Sprites.FirstOrDefault();
            if(sprite?.Texture==null || sprite.Texture.IsDisposed || w<=0 || h<=0)return;
            var rect=sprite.SourceRect;
            float a=Math.Clamp(opacity*gain,0,1);
            var col=ui?new Color(121,132,142)*a:new Color(121,132,142,(int)(255*a));
            batch.Draw(sprite.Texture,Transform(x,y),rect,col,rotation,Vector2.Zero,
                new Vector2(w/rect.Width,h/rect.Height)*scale,SpriteEffects.None,depth);
        }
    }

    private static Vector2 Shade(Sight s)
    {
        var h=s.Room!;
        float side=s.Event.Seed>.5f?1:-1;
        return h.Position+new Vector2(side*(s.Phase-.5f)*(h.Rect.Width-170),
            h.Rect.Height*.1f*MathF.Sin(s.Phase*4));
    }
    private static Vector2 OutsidePosition(Sight s)
    {
        float dx=(s.Phase-.5f)*610*(s.Event.Seed>.5f?1:-1);
        if(s.Room?.Submarine is {} sub){
            var bounds=sub.Borders;
            var top=new Vector2(s.Room.Position.X+dx,sub.HiddenSubPosition.Y+bounds.Y+95);
            return World(s.Room,top);
        }
        return s.Anchor+new Vector2(dx,166);
    }

    // A cutout made of a curved, tapering spine, swept fins and a forked tail.
    private static void Silhouette(Canvas p,float age)
    {
        var dark=new Color(5,12,17);
        for(int i=0;i<56;i++){
            float u=i/55f,x=(i-28)*2;
            float wave=MathF.Sin(age*3.4f+u*6)*u*u*10;
            float thick=1.5f+19*MathF.Sqrt(u)*(1-u)*(1-u)*2.5f;
            float fin=Math.Max(0,1-Math.Abs((u-.4f)*6))*10+Math.Max(0,u-.84f)*69;
            p.Box(x,wave-thick-fin,2.2f,thick*2+fin*1.6f,dark,.91f);
        }
        p.Box(-47,-3,2,1.3f,new Color(144,178,147),.8f);
    }

    // Intersect a world-horizontal free surface with the hull rectangle. Walk
    // the better-conditioned local axis, including at 90 and 180 degrees.
    private static void Sheet(Canvas p,Vector2 size,float roll,Sight s)
    {
        float nx=MathF.Sin(roll),ny=-MathF.Cos(roll);
        bool acrossX=Math.Abs(ny)>=Math.Abs(nx);
        float m=acrossX?ny:nx,k=acrossX?nx:ny;
        float w=acrossX?size.X:size.Y,h=acrossX?size.Y:size.X;
        float limit=(Math.Abs(nx)*size.X+Math.Abs(ny)*size.Y)*.5f;
        float water=-limit*(.88f-.64f*MathF.Sin(s.Phase*2.35f));
        int count=Math.Clamp((int)(w/2),16,220);
        float step=w/count;
        for(int i=0;i<count;i++){
            float x=i*step-w*.5f;
            float cut=(water-k*(x+step*.5f))/m;
            float lo=-h*.5f,hi=-lo;
            if(m>0)hi=Math.Min(hi,cut);else lo=Math.Max(lo,cut);
            if(hi<=lo)continue;
            if(acrossX)p.Box(x,lo,step+.1f,hi-lo,new Color(33,100,137),.57f);
            else p.Box(lo,x,hi-lo,step+.1f,new Color(33,100,137),.57f);
            if(Math.Abs(cut)>=h*.5f-2)continue;
            float sparkle=.66f+.18f*MathF.Sin(i*.21f+s.Age*2.3f);
            if(acrossX)p.Box(x,cut-1,step+.15f,2,new Color(166,217,225),sparkle);
            else p.Box(cut-1,x,2,step+.15f,new Color(166,217,225),sparkle);
        }
    }

    private static void Fire(Canvas p,float age)
    {
        if(ParticleManager.FindPrefab("flame")?.Sprites.FirstOrDefault() is SpriteSheet
            { FrameCount:>0, FrameSize.X:>0, FrameSize.Y:>0, Texture.IsDisposed:false } sheet){
            for(int j=0;j<8;j++){
                float x=(j-3.5f)*6.7f;
                p.Flame(sheet,age*.87f+j*.347f,x,51-.85f*Math.Abs(x));
            }
            return;
        }
        for(int i=0;i<26;i++){
            float t=(i*.397f+age*1.03f)%1;
            float x=MathF.Sin(i*45.17f)*26*(1-.48f*t)+MathF.Sin(age*4+i)*4;
            float y=-t*(53+14*MathF.Sin(i*31.7f));
            float r=(1-t)*6+1;
            p.Box(x-r,y-r*2,2*r,3*r,new Color(216,85,32),.58f*(1-t),.2f*MathF.Sin(i+age*3));
            p.Box(x-r*.5f,y-r,r,2*r,new Color(255,201,96),.67f*(1-t));
        }
    }

    internal static void DrawRoom(SpriteBatch b,bool additive=false)
    {
        if(!Showing || slots[(int)Track.Room] is not {} s || (s.Kind==Vision.Flame)!=additive || s.Gain<=.001f)return;
        try{
            if(s.Kind==Vision.Outside){
                Silhouette(new Canvas(b,ScreenPoint(OutsidePosition(s)),0,2,s.Gain),s.Age);return;
            }
            if(s.Room is not {Removed:false} h || viewer!.CurrentHull!=h)return;
            float a=HullRoll.TryFrame(h.Submarine,out var frame,true)?frame.Angle:0;
            var p=new Canvas(b,ScreenPoint(World(h,h.Position)),-a,1,s.Gain);
            float w=h.Rect.Width,hgt=h.Rect.Height;
            switch(s.Kind){
                case Vision.Flood:Sheet(p,h.Size,a,s);break;
                case Vision.Smoke:
                    p.Fog(-w*.5f,-hgt*.5f,w,hgt*(.7f+.07f*MathF.Sin(s.Age)),.93f);
                    p.Fog(-w*.43f,-hgt*.5f,w*.72f,hgt*.95f,.64f);break;
                case Vision.Flame:
                    Fire(new Canvas(b,p.Transform((s.Event.Seed-.5f)*w*.46f,hgt*.5f-4),-a,
                        Math.Min(1,Math.Min(w/125,hgt/88)),s.Gain),s.Age);break;
                case Vision.Shadow:
                    Silhouette(new Canvas(b,ScreenPoint(World(h,Shade(s))),-a,Math.Min(1.34f,hgt/95),s.Gain),s.Age);break;
                case Vision.Crack:
                    if(s.Wall is not {Removed:false} wall)break;
                    var crack=new Canvas(b,ScreenPoint(World(h,wall.Position)),-a+(wall.Rect.Width>wall.Rect.Height?0:1.571f),1,s.Gain);
                    for(int i=0;i<8;i++){
                        float y=i%2==0?0:4;
                        crack.Box(i*6-24,y,8,2,Color.Black,.94f,y==0?.58f:-.58f);
                        crack.Box(i*6-24,y+2,7,1,Color.SlateGray,.78f,y==0?.58f:-.58f);
                    }
                    break;
                case Vision.Lamp:
                case Vision.Sparks:
                    if(s.Device is not {Removed:false} item)break;
                    var point=ScreenPoint(World(h,item.Position));
                    var target=new Canvas(b,point,0,1,s.Gain);
                    if(s.Kind==Vision.Lamp){
                        float pulse=Gentle?.25f:.29f+.19f*MathF.Sin(s.Age*5.7f);
                        for(int i=1;i<=12;i++)target.Box(-6*i,-4*i,12*i,8*i,new Color(3,14,23),pulse*.19f);
                    }else{
                        for(int i=1;i<=8;i++){
                            float t=(s.Age*(Gentle?.65f:1.3f)+i*.371f)%1;
                            target.Box(MathF.Sin(i*3.7f)*t*28,t*(t*53-17),1.5f,5,new Color(246,192,87),
                                (1-t)*(Gentle?.31f:.96f),MathF.Cos(i)*.67f);
                        }
                    }
                    break;
            }
        }catch(Exception e){Fail(e);}
    }
}