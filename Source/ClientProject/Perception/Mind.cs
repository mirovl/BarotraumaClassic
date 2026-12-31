using System;
using System.Linq;
using System.Reflection;
using Barotrauma;
using Barotrauma.Items.Components;
using BarotraumaLegacyRestoration.Atmospherics;
using BarotraumaLegacyRestoration.Engineering;
using BarotraumaLegacyRestoration.PhysicsFoundation;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Config=BarotraumaLegacyRestoration.Configuration.LegacyConfig;

namespace BarotraumaLegacyRestoration.Perception;

// No Entity creation, writes to simulation data, affliction collection or save hooks.
internal static partial class Mind
{
    private sealed class Sight
    {
        internal readonly Episode Event;
        internal readonly Hull? Room;
        internal readonly Item? Device;
        internal readonly Structure? Wall;
        internal readonly Vector2 Anchor=viewer!.WorldPosition;
        internal float Age;
        internal Vision Kind=>Event.Kind;
        internal float Gain=>Event.Envelope(Age);
        internal float Phase=>Math.Clamp(Age/Event.Duration,0,1);
        internal Sight(Episode e,Hull? room,Item? device,Structure? wall)
            =>(Event,Room,Device,Wall)=(e,room,device,wall);
    }
    private static readonly Schedule Clock=new();
    private static readonly Func<Vision,bool> CanStart=Possible;
    private static readonly Sight?[] slots=new Sight?[4];
    private static readonly Identifier psych="psychosis".ToIdentifier();
    private static readonly PropertyInfo? nativeFlood=typeof(Affliction).Assembly
        .GetType("Barotrauma.AfflictionPsychosis")?.GetProperty("CurrentFloodType");
    private static Character? viewer;
    private static Affliction? source;
    private static string? fault;
    private static bool Gentle=>Config.PsychGentle?.Value==true;
    private static bool Readings=>Config.PsychInstruments?.Value==true;
    private static bool Enabled=>fault==null && Config.PsychosisSetting?.Value==true &&
        GameMain.NetworkMember==null && Screen.Selected==GameMain.GameScreen &&
        GameMain.GameSession?.IsRunning==true && Level.Loaded!=null;
    private static bool Showing=>viewer!=null && Character.Controlled==viewer && Enabled &&
        !viewer.Removed && !viewer.IsDead && !viewer.IsUnconscious && source is {Strength:>0};
    internal static string Status=>"Extended psychosis: "+(fault??(Enabled?"local, active":"standby / vanilla"));
    internal static void Reset()
    {
        Array.Clear(slots);viewer=null;source=null;
        ResetAudio();
    }
    internal static void ClearInstruments()=>slots[(int)Track.Display]=null;
    private static void Fail(Exception ex)
    {
        fault="vanilla fallback / "+ex.GetBaseException().Message;
        Reset();
        Core.LegacyLogger.Warning(Status);
    }
    private static bool Dry(Hull? h)=>h is {Removed:false,Submarine:not null} && h.WaterPercentage<2;
    private static bool NativeFlood()=>nativeFlood==null || source==null || !nativeFlood.DeclaringType!.IsInstanceOfType(source)
        || Convert.ToInt32(nativeFlood.GetValue(source))!=0;
    private static bool Quiet(Hull h)=>h.FireSources.Count==0 && h.FakeFireSources.Count==0;
    private static bool Close(Item i)=>!i.Removed && i.CurrentHull==viewer?.CurrentHull && i.Condition>0;
    private static bool Lamp(Item i)=>Close(i) && i.GetComponent<LightComponent>() is {IsOn:true,Range:>0};
    private static bool Electric(Item i)=>Close(i) && i.ParentInventory==null && i.GetComponent<Powered>() is {Voltage:>.12f};
    private static bool Nearby(Structure wall)
    {
        if(wall.Removed || wall.Submarine!=viewer?.Submarine || viewer?.CurrentHull is not {} h || !wall.HasBody)return false;
        Vector2 d=wall.Position-h.Position;
        return Math.Abs(d.X)<h.Rect.Width*.5f+45 && Math.Abs(d.Y)<h.Rect.Height*.5f+45;
    }
    private static Hull? EmptyRoom()
    {
        if(viewer?.CurrentHull is not {} from)return null;
        return Hull.HullList.FirstOrDefault(h=>h.Submarine==from.Submarine && h!=from && Dry(h) &&
            Vector2.DistanceSquared(h.Position,from.Position)<520*520 &&
            !Character.CharacterList.Any(c=>c.CurrentHull==h && !c.IsDead));
    }
    private static bool Instrument(Item? i,Vision k)
    {
        if(!Readings || i==null || i.Removed || i.Condition<=0 || viewer?.SelectedItem!=i)return false;
        return k switch{
            Vision.Echo or Vision.Approach => i.Components.Any(c=>c.GetType().Name=="Sonar"),
            Vision.Damage or Vision.FloodAlarm=>i.GetComponent<MiniMap>()!=null || i.GetComponent<Steering>()!=null,
            Vision.Heat=>i.GetComponent<Reactor>()!=null,
            Vision.Air=>i.GetComponent<ClassicAirDevice>() is {Indicator:true},
            Vision.ScreenSmoke or Vision.ScreenShadow or Vision.Noise=>i.GetComponent<ClassicEngineeringUnit>() is {Kind:"classicvideomonitor",Online:true,CameraId:>0},
            _=>false
        };
    }
    private static bool Possible(Vision k)
    {
        var c=viewer!;
        if(Schedule.Lane(k)==Track.Display)return Instrument(c.SelectedItem,k) && (k!=Vision.Noise || !Gentle);
        var h=c.CurrentHull;
        return k switch {
            Vision.Flood=>Dry(h) && Quiet(h!) && !NativeFlood(),
            Vision.Flame or Vision.Smoke=>Dry(h) && Quiet(h!) && !NativeFlood(),
            Vision.Sparks=>Dry(h) && Item.ItemList.Any(Electric),
            Vision.Lamp=>Dry(h) && Item.ItemList.Any(Lamp),
            Vision.Crack=>Dry(h) && Structure.WallList.Any(Nearby),
            Vision.Shadow=>Dry(h) && h!.Rect.Width>=320,
            Vision.Outside=>h==null || c.Submarine!=null,
            Vision.Steps=>EmptyRoom()!=null,
            Vision.Knock or Vision.Creak or Vision.Beep=>h!=null && Quiet(h),
            Vision.Breath=>c.OxygenAvailable>55,
            _=>true
        };
    }
    private static void Begin(Episode e)
    {
        var c=viewer!;
        var room=e.Kind==Vision.Steps?EmptyRoom():c.CurrentHull;
        Item? device=e.Lane==Track.Display?c.SelectedItem:e.Kind switch{
            Vision.Lamp=>Item.ItemList.FirstOrDefault(Lamp),
            Vision.Sparks=>Item.ItemList.FirstOrDefault(Electric),_=>null};
        var wall=e.Kind==Vision.Crack?Structure.WallList.FirstOrDefault(Nearby):null;
        var s=new Sight(e,room,device,wall);
        slots[(int)e.Lane]=s;
        if(e.Lane==Track.Audio || e.Lane==Track.Body)Cue(s);
    }
    private static bool Keep(Sight s)
    {
        if(s.Age>=s.Event.Duration || s.Room?.Removed==true || s.Device?.Removed==true || s.Wall?.Removed==true)return false;
        if(s.Event.Lane==Track.Display)return Instrument(s.Device,s.Kind) && (s.Kind!=Vision.Noise || !Gentle);
        if(s.Event.Lane!=Track.Room)return true;
        if(s.Room!=viewer!.CurrentHull)return false;
        if(s.Kind==Vision.Outside)return Vector2.DistanceSquared(viewer.WorldPosition,OutsidePosition(s))>115*115;
        if(!Dry(s.Room))return false;
        if(s.Kind==Vision.Shadow && Vector2.DistanceSquared(viewer.Position,Shade(s))<68*68)return false;
        if(s.Kind is Vision.Lamp or Vision.Sparks)return s.Device!=null && (s.Kind==Vision.Lamp?Lamp(s.Device):Electric(s.Device));
        return s.Kind==Vision.Crack || (Quiet(s.Room!) && !NativeFlood());
    }
    private static void Tick(float dt)
    {
        var c=Character.Controlled;
        if(c==null || !Enabled || !c.IsHuman || c.IsDead || c.IsUnconscious || c.Removed ||
           c.CharacterHealth.GetAffliction(psych,false) is not {Strength:>0} a){
            if(viewer!=null)Reset();
            return;
        }
        float fatigue=Config.PsychFatigue.Value && Exertion.LongTerm?Exertion.Inspect(c)?.Budget.Fatigue??0:0;
        float level=Schedule.Severity(a.Strength,fatigue);
        float scale=Config.PsychIntensity.Value;
        if(!float.IsFinite(scale) || level<=0){Reset();return;}
        scale=Math.Clamp(scale,.4f,1.5f);
        if(c!=viewer || source!=a){
            Reset();viewer=c;source=a;
            Clock.Start(level,scale);
        }
        int count=0;
        for(int i=0;i<slots.Length;i++){
            if(slots[i] is not {} s)continue;
            s.Age+=dt;
            if(Keep(s))count++;else slots[i]=null;
        }
        UpdateSound(dt);
        if(Clock.Advance(dt,level,scale,count,CanStart,out var e))Begin(e);
    }

    [HarmonyPatch(typeof(GameScreen),nameof(GameScreen.Update),typeof(double))]
    private static class Watch
    {
        private static void Postfix(double __0)
        {
            try{Tick((float)__0);}catch(Exception e){Fail(e);}
        }
    }
    [HarmonyPatch(typeof(Character),nameof(Character.Controlled),MethodType.Setter)]
    private static class Switch
    {
        private static void Postfix(){if(viewer!=null && viewer!=Character.Controlled)Reset();}
    }
    [HarmonyPatch(typeof(Submarine),nameof(Submarine.Unload))]
    private static class Unload
    {
        private static void Prefix(){if(viewer!=null)Reset();}
    }
}
