using System;
using System.Collections.Generic;
using System.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using BarotraumaLegacyRestoration.Configuration;

namespace BarotraumaLegacyRestoration.Atmospherics;

public sealed partial class ClassicAirDevice
{
    private GUIComponent? owner;
    private GUITextBlock? readout;
    private Reading? previous;
    public override void UpdateHUDComponentSpecific(Character character,float deltaTime,Camera cam)
    {
        base.UpdateHUDComponentSpecific(character,deltaTime,cam);
        if(GuiFrame==null) return;
        if(owner!=GuiFrame){
            owner=GuiFrame;
            readout=new GUITextBlock(new RectTransform(new Vector2(.92f,.9f),owner.RectTransform,Anchor.Center),
                "",Color.LightGray,textAlignment:Alignment.Center,wrap:true){CanBeFocused=false};
            previous=null;
        }
        if(IsSupport){readout!.Text=DiverPanel();return;}
        if(previous==display) return;
        previous=display;
        if(!display.On){readout!.Text=TextManager.Get("classicair.standby");return;}
        string Label(string key)=>TextManager.Get("classicair."+key).Value;
        readout!.Text=Kind switch{
            "classicairmanualvalve" or "classicairelectricvalve"=>Label("valve_out")+"  "+display.Valve+" %",
            "classicairfilter"=>Label("filter_out")+"  "+display.Filter+" %",
            "classicairpump" or "classicairvent"=>Label("flow_out")+"  "+display.Flow,
            "classicairheater" or "classicairthermometer"=>$"{display.T/10.0:0.0} °C",
            "classicairbarometer"=>$"{display.P/10.0:0.0} kPa",
            "classicairsuppressor"=>Label("armed"),
            _=>$"O2  {display.O/10.0:0.0}%     CO2  {display.C/10.0:0.0}%\n"+Label("smoke_out")+
                $"  {display.S/10.0:0.0}%\n{display.T/10.0:0.0} °C     {display.P/10.0:0.0} kPa"
        };
    }
}

[HarmonyPatch(typeof(MapEntity),nameof(MapEntity.UpdateAll))]
internal static class RoomSmokeUpdate
{
    private static void Postfix(float deltaTime,Camera cam)=>AirVisuals.Tick(deltaTime,cam);
}
[HarmonyPatch(typeof(Wire),nameof(Wire.Draw),typeof(SpriteBatch),typeof(bool),typeof(Vector2),typeof(float),typeof(Color?))]
internal static class PipeVisibility
{
    private static bool Prefix(Wire __instance,bool editing)=>
        editing || !PipeNetwork.IsPipe(__instance) || (LegacyConfig.ShowPipesSetting?.Value??true);
}
