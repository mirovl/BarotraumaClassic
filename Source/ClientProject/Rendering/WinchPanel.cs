using System;
using System.Collections.Generic;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace BarotraumaLegacyRestoration.PhysicsFoundation.Ropes;

public sealed partial class ClassicWinch
{
    private GUIComponent? owner;
    private GUITextBlock? readout,state;
    private readonly Dictionary<string,GUIButton> buttons=new();
    private double refresh, soundDelay;
    private bool moving,lastAlarm;
    private static string Word(string key)=>TextManager.Get("classicwinch."+key).Value;
    private void AudioTick()
    {
        bool runs=Online && Math.Abs(Drive.SpeedNow)>.012f && Drive.Mode!=DriveMode.Free;
        if(runs)PlaySound(ActionType.OnUse);
        else if(moving){StopSounds(ActionType.OnUse);PlaySound(ActionType.OnSecondaryUse);}
        if(Alarm && !lastAlarm && Timing.TotalTimeUnpaused>soundDelay)
        {
            StopSounds(ActionType.OnUse);
            PlaySound(ActionType.OnFailure);soundDelay=Timing.TotalTimeUnpaused+2;
        }
        moving=runs;lastAlarm=Alarm;
    }
    private void BuildPanel()
    {
        owner=GuiFrame;buttons.Clear();refresh=0;
        var panel=new GUILayoutGroup(new RectTransform(new Vector2(.92f,.9f),GuiFrame.RectTransform,Anchor.Center)){RelativeSpacing=.013f};
        GUITextBlock Row(float size,Color ink)=>new(new RectTransform(new Vector2(1,size),panel.RectTransform),
            "",ink,textAlignment:Alignment.Center,wrap:true){CanBeFocused=false};
        Row(.078f,new Color(228,193,129)).Text=Item.Name;
        readout=Row(.232f,new Color(176,216,195));
        state=Row(.126f,Color.LightGray);
        void Controls(params string[] labels)
        {
            var row=new GUILayoutGroup(new RectTransform(new Vector2(1,.119f),panel.RectTransform),isHorizontal:true){RelativeSpacing=.008f};
            foreach(var key in labels)
            {
                string label=key switch{"minus"=> "− 0.5 m","plus"=>"+ 0.5 m","less"=>"− 10 N","more"=>"+ 10 N",_=>Word(key)};
                var button=new GUIButton(new RectTransform(new Vector2(.97f/labels.Length,1),row.RectTransform),label){UserData=key};
                buttons.Add(key,button);
                button.OnClicked=(_,_)=>{
                    if(!RopeWorld.Active)return false;
                    switch(key){
                        case "minus":TargetMetres-=.5f;break;
                        case "plus":TargetMetres=Math.Min(Available,TargetMetres+.5f);break;
                        case "less":TargetNewtons-=Towing?1000:10;break;
                        case "more":TargetNewtons=Math.Min(Drive.Rated,TargetNewtons+(Towing?1000:10));break;
                        case "release":CutLoose();break;
                        default:
                            held=0;
                            if(Enum.TryParse<DriveMode>(key,true,out var mode))Move(mode);
                            break;
                    }
                    refresh=0;return true;
                };
            }
        }
        Controls("in","out","free");
        Controls("minus","length","plus");
        Controls("less","tension","more");
        Controls("rescue","stop","release");
    }
    public override void UpdateHUDComponentSpecific(Character character,float deltaTime,Camera cam)
    {
        base.UpdateHUDComponentSpecific(character,deltaTime,cam);
        if(GuiFrame==null)return;
        if(owner!=GuiFrame)BuildPanel();
        if(Timing.TotalTimeUnpaused<refresh)return;
        refresh=Timing.TotalTimeUnpaused+.1;
        string mode=Drive.Mode.ToString().ToLowerInvariant();
        float safe=Line!=null?Drive.MaxPull:Drive.Rated;
        readout!.Text=$"{Word("line")}  {Length:0.0} / {Available:0.#} m     {Word("goal")}  {TargetMetres:0.0} m\n"+
            $"{Word("force")}  {PullForce:0} / {safe:0} N      {Word("goal")}  {Math.Min(TargetNewtons,safe*.85f):0} N\n"+
            $"{Word("speed")}  {-Drive.SpeedNow:+0.00;-0.00;0.00} m/s      {ClassicDivingGear.Label("consumption")}  {DrawKW:0.#} kW";
        var cause=!RopeWorld.Active?"off":emergency?"estop":!Online?"unpowered":Drive.Cause.ToString().ToLowerInvariant();
        string status=Line?.Second is Character c?c.Name:Line?.Second is Item b?b.Name.ToString():Word("empty");
        if(Line is {Air:true} line)status+=" · "+(line.Supplied?"O₂ +":line.Source?.SupplyIssue(line.Suit)??ClassicDivingGear.Label("jumper"));
        state!.Text=$"{Word(mode)} · {Word(Drive.Braked?"braked":"running")} · {Word(cause)}\n{status}";
        state.TextColor=Alarm||emergency?Color.Orange:new Color(220,192,132);
        foreach(var pair in buttons)pair.Value.Selected=pair.Key==mode;
    }

    // Existing world SpriteBatch, including the independent CCTV pass. The drum
    // centre is the physical fairlead. Angular travel is paid-out metres / radius.
    internal void DrawDrum(SpriteBatch batch,Vector2 centre,Color jacket)
    {
        float angle=-(Item.Submarine?.PhysicsBody?.Rotation??0);
        float radius=Towing?27:Heavy?22:14;
        Vector2 At(float x,float y,float a)=>centre+new Vector2(x*MathF.Cos(a)-y*MathF.Sin(a),x*MathF.Sin(a)+y*MathF.Cos(a));
        float full=1-Math.Clamp(Length/Available,0,1);
        for(int i=0;i<3;i++)
        {
            float a=angle+Drive.Phase+i*2.0943951f;
            GUI.DrawLine(batch,At(3,0,a),At(radius*.88f,0,a),new Color(144,144,122),Towing?.004f:.049f,Heavy?4:3);
        }
        for(int i=0;i<18;i++)
        {
            float a=i*MathF.PI/9;
            GUI.DrawLine(batch,At(radius,0,a),At(radius,0,a+MathF.PI/9+.025f),jacket,Towing?.0035f:.048f,1+full*4);
        }
        var lamp=Alarm?Color.IndianRed:Online?new Color(139,177,130):Color.DarkGray;
        GUI.DrawLine(batch,At(-2,0,angle),At(2,0,angle),lamp,Towing?.003f:.047f,4);
    }
}
