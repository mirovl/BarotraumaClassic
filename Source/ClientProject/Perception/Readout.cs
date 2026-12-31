using System;
using Barotrauma;
using Barotrauma.Items.Components;
using BarotraumaLegacyRestoration.Atmospherics;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace BarotraumaLegacyRestoration.Perception;

internal static partial class Mind
{
    private static Color Symptom(Vision k)=>k switch {
        Vision.Burn=>new Color(242,152,74),Vision.Breath=>new Color(137,197,225),_=>new Color(225,91,76)
    };
    private static void Notice(SpriteBatch batch,Sight s,Vector2 centre,Color color,string suffix="")
    {
        string text=TextManager.Get("classicmind."+s.Kind.ToString().ToLowerInvariant()).Value+suffix;
        var font=GUIStyle.SmallFont;
        var dims=font.MeasureString(text);
        int w=(int)MathF.Ceiling(dims.X)+24,h=(int)MathF.Ceiling(dims.Y)+14;
        int x=Math.Clamp((int)(centre.X-w*.5f),4,Math.Max(4,GameMain.GraphicsWidth-w-4));
        int y=Math.Clamp((int)(centre.Y-h*.5f),4,Math.Max(4,GameMain.GraphicsHeight-h-4));
        GUI.DrawRectangle(batch,new Rectangle(x,y,w,h),new Color(13,23,26)*s.Gain,true);
        GUI.DrawRectangle(batch,new Rectangle(x,y,3,h),color*s.Gain,true);
        GUI.DrawString(batch,new Vector2(x+12,y+7),text,color*s.Gain,font:font);
    }

    [HarmonyPatch(typeof(CharacterHealth),"DrawHealthWindow",typeof(SpriteBatch),typeof(Rectangle),typeof(bool))]
    private static class OwnChart
    {
        private static void Postfix(CharacterHealth __instance,SpriteBatch __0,Rectangle __1)
        {
            if(!Showing || __instance!=viewer!.CharacterHealth || CharacterHealth.OpenHealthWindow!=__instance ||
               slots[(int)Track.Body] is not {} s)return;
            try{
                // Draw next to the limb diagram, never add a GUIButton or an affliction.
                var at=__1.Center.ToVector2();
                at+=new Vector2((s.Kind==Vision.Bleed?.105f:s.Kind==Vision.Burn?-.145f:0)*__1.Width,
                    (s.Kind==Vision.Bleed?.22f:s.Kind==Vision.Burn?-.01f:-.19f)*__1.Height);
                var color=Symptom(s.Kind);
                for(int i=1;i<=5;i++)
                    GUI.DrawRectangle(__0,new Rectangle((int)at.X-i*2,(int)at.Y-i*3,i*4,i*6),color*(s.Gain*.17f),true);
                Notice(__0,s,new Vector2(__1.Center.X,__1.Bottom-16),color);
            }catch(Exception e){Fail(e);}
        }
    }

    [HarmonyPatch(typeof(GUI),nameof(GUI.Draw),typeof(Camera),typeof(SpriteBatch))]
    private static class Readout
    {
        private static void Postfix(SpriteBatch __1)
        {
            if(!Showing || GUI.PauseMenuOpen || GUI.DisableHUD || Engineering.EngineeringVideo.Capturing)return;
            try{
                int w=GameMain.GraphicsWidth,h=GameMain.GraphicsHeight;
                if(CharacterHealth.OpenHealthWindow!=null)return;
                if(slots[(int)Track.Body] is {} pain){
                    var color=Symptom(pain.Kind);
                    float pulse=Gentle?.72f:.68f+.15f*MathF.Sin(pain.Age*3.1f);
                    for(int i=0;i<12;i++){
                        var tint=color*(pain.Gain*pulse*.017f*(12-i));
                        GUI.DrawRectangle(__1,new Rectangle(2*i,0,2,h),tint,true);
                        GUI.DrawRectangle(__1,new Rectangle(w-2*i-2,0,2,h),tint,true);
                    }
                    Notice(__1,pain,new Vector2(w*.195f,h*.78f),color);
                }
                if(!Readings || slots[(int)Track.Display] is not {Device:{} device} s || viewer!.SelectedItem!=device)return;
                GUIComponent? panel=s.Kind switch{
                    Vision.Heat=>device.GetComponent<Reactor>()?.GuiFrame,
                    Vision.Air=>device.GetComponent<ClassicAirDevice>()?.GuiFrame,
                    Vision.Damage or Vision.FloodAlarm=>device.GetComponent<Steering>()?.GuiFrame??device.GetComponent<MiniMap>()?.GuiFrame,
                    _=>null
                };
                if(panel is not {Visible:true})return;
                var r=panel.Rect;
                if(r.Width<8 || r.Height<8)return;
                string room="";
                if(s.Kind is Vision.Damage or Vision.FloodAlarm && s.Room!=null){
                    var label=s.Room.DisplayName?.Value;
                    if(!string.IsNullOrWhiteSpace(label) && !label.StartsWith("roomname.",StringComparison.OrdinalIgnoreCase))
                        room="  ·  "+label;
                }
                Notice(__1,s,new Vector2(r.Center.X,r.Top+Math.Clamp(r.Height*.14f,22,82)),
                    s.Kind==Vision.FloodAlarm?Color.LightSkyBlue:new Color(250,148,82),room);
            }catch(Exception e){Fail(e);}
        }
    }

    // Called after the real sonar has drawn its contacts. All offsets are
    // display pixels, no SonarBlip, steering or transducer state is involved.
    internal static void Sonar(Item item,SpriteBatch b,Rectangle bounds)
    {
        if(!Showing || !Readings || slots[(int)Track.Display] is not {} s ||
           s.Kind is not (Vision.Echo or Vision.Approach) || s.Device!=item || viewer!.SelectedItem!=item)return;
        try{
            float radius=Math.Min(bounds.Width,bounds.Height)*.38f;
            float theta=s.Event.Seed*6.28f+s.Phase*.68f;
            var u=new Vector2(MathF.Cos(theta),MathF.Sin(theta));
            var v=new Vector2(-u.Y,u.X);
            var centre=bounds.Center.ToVector2()+radius*u*(s.Kind==Vision.Approach?.93f-.69f*s.Phase:.59f);
            for(int j=0;j<12;j++){
                var spot=centre+radius*.009f*(v*(j-5.5f)+u*(MathF.Sin(j*1.35f+s.Age*2)+j*.34f));
                float a=s.Gain*(.56f+.38f*MathF.Sin(j*.26f));
                int x=(int)spot.X,y=(int)spot.Y;
                GUI.DrawRectangle(b,new Rectangle(x-3,y-3,7,7),Color.Turquoise*(a*.22f),true);
                GUI.DrawRectangle(b,new Rectangle(x-1,y-1,3,3),Color.LightCyan*a,true);
            }
        }catch(Exception e){Fail(e);}
    }

    internal static void Monitor(Item device,SpriteBatch b,Vector2 origin,float rotation,float scale,float z,bool hud)
    {
        if(!Showing || !Readings || Engineering.EngineeringVideo.Capturing ||
           slots[(int)Track.Display] is not {} s || s.Device!=device || viewer!.SelectedItem!=device)return;
        try{
            var p=new Canvas(b,origin,rotation,scale,s.Gain,hud,z);
            switch(s.Kind){
                case Vision.ScreenShadow:
                    Silhouette(new Canvas(b,p.Transform(62+132*s.Phase,78),rotation,scale*.95f,s.Gain,hud,z),s.Age);break;
                case Vision.ScreenSmoke:p.Fog(0,0,256,140,.9f);p.Fog(26,3,177,128,.78f);break;
                case Vision.Noise when !Gentle:
                    for(int i=0;i<9;i++)p.Box(0,(s.Age*33+i*31)%141,256,1+i%3,Color.LightSteelBlue,.24f);
                    break;
            }
        }catch(Exception e){Fail(e);}
    }
}