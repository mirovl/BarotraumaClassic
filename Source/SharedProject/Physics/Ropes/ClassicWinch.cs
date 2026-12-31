using System;
using System.Globalization;
using System.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;
using BarotraumaLegacyRestoration.Atmospherics;

namespace BarotraumaLegacyRestoration.PhysicsFoundation.Ropes;

public sealed partial class ClassicWinch : Powered
{
    internal const string Small="classicrescuewinch", Large="classicindustrialwinch";
    internal const string Tow="classictowwinch";
    internal bool Towing=>Item.Prefab.Identifier==Tow;
    internal bool Heavy=>Towing || Item.Prefab.Identifier==Large;
    internal readonly DrumDrive Drive;
    internal ClassicDivingGear? Line;
    internal bool Online=>RopeWorld.Active && ClassicDivingGear.Mounted(Item) && HasPower;
    private double broadcast;
    private bool emergency;
    private int held;
    private double signalUntil;
    public ClassicWinch(Item item,ContentXElement element):base(item,element)
    {
        Drive=new DrumDrive(Heavy,Towing);
        IsActive=true;
    }
    // Backing fields may be populated by the component serializer before the constructor body.
    private float target=3,force=32;
    [Serialize(3f,IsPropertySaveable.Yes)]
    public float TargetMetres {get=>target;set{if(float.IsFinite(value))target=Math.Clamp(value,1,40);}}
    [Serialize(32f,IsPropertySaveable.Yes)]
    public float TargetNewtons {get=>force;set{if(float.IsFinite(value))force=Math.Clamp(value,1,52000);}}
    internal float Available=>Math.Min(Line?.Limit??Drive.Capacity,Drive.Capacity);
    internal float PullForce=>Line?.Link?.Applied??0;
    internal float Length=>Line?.Link?.Shape.Length??0;
    internal float DrawKW=>Online?Drive.WattsInKilowatts:0;
    internal bool Alarm=>Drive.Cause is BrakeCause.Blocked or BrakeCause.Broken or BrakeCause.Pinch or BrakeCause.Overload || (Line!=null && !Online);
    internal ClassicAirDevice? SupplyStation
    {
        get
        {
            if(Item.Connections==null)return null;
            foreach(var input in Item.Connections)
                if(input.Name=="service_in")
                    foreach(var wire in input.Wires)
                        if(wire.OtherConnection(input) is {Name:"service_out"} peer &&
                           peer.Item.Submarine==Item.Submarine && peer.Item.GetComponent<ClassicAirDevice>() is {IsSupport:true,Mounted:true} src)
                            return src;
            return null;
        }
    }
    internal void Bind(ClassicDivingGear line)
    {
        Line=line;Drive.Reset(BrakeCause.Held);held=0;
        TargetMetres=Math.Min(TargetMetres,Available);
        TargetNewtons=Math.Min(TargetNewtons,Drive.Rated);
    }
    internal void Unbind(LineStop why)
    {
        Line=null;held=0;
        Drive.Reset(why switch {
            LineStop.Obstruction=>BrakeCause.Pinch,LineStop.Overload=>BrakeCause.Overload,
            LineStop.LostEnd=>BrakeCause.Broken,_=>BrakeCause.Released
        });
    }
    internal void Move(DriveMode mode)
    {
        if(Line==null || !RopeWorld.Active || (emergency && mode!=DriveMode.Stop))return;
        Drive.Set(mode);
    }
    internal void CutLoose()
    {
        held=0;Line?.Release();Drive.Reset(BrakeCause.Released);
    }
    public override float GetCurrentPowerConsumption(Connection? connection=null)
        =>Drive!=null && connection==powerIn && IsActive && RopeWorld.Active &&
          ClassicDivingGear.Mounted(Item)?Drive.WattsInKilowatts:0;

    // Called exactly once by the existing World.Step hook, before the cable constraint pass.
    internal void Before(ActiveCable cable,Binding a,Binding b,float dt,float bodyCap)
    {
        if(Line==null || Line.Link!=cable)return;
        var rope=cable.Shape;
        var spec=Line.Spec;
        Drive.Requested=TargetMetres;Drive.SetForce=TargetNewtons;
        bool blocked=cable.Water.Trace(a.End.Point,b.End.Point,out _,out _) ||
                     cable.Water.Trace(b.End.Point,a.End.Point,out _,out _);
        float path=Math.Max(Vector2.Distance(a.End.Point,b.End.Point),rope.Route);
        rope.Set(Drive.Step(dt,rope.Length,path,rope.Tension,spec.Strength,spec.Stiffness,bodyCap,
            Available,Online,blocked,Line.Second is Character));
    }
    private void StopAll()
    {
        Line?.Release();Drive?.Reset(BrakeCause.Broken);
#if CLIENT
        StopSounds(ActionType.OnUse);
#endif
    }
    protected override void RemoveComponentSpecific(){StopAll();base.RemoveComponentSpecific();}
    protected override void ShallowRemoveComponentSpecific(){StopAll();base.ShallowRemoveComponentSpecific();}
    public override void UpdateBroken(float deltaTime,Camera cam)
    {
        StopAll();
        base.UpdateBroken(deltaTime,cam);
    }
    public override void Update(float deltaTime,Camera cam)
    {
        if(!RopeWorld.Active || !ClassicDivingGear.Mounted(Item))
        {
            if(Line!=null)StopAll();
            return;
        }
        // Saved 1.6.4 mounts can carry the prefab's former depth explicitly.
        // Leave customised editor depths and other equipment alone.
        if(Towing && Item.SpriteDepth==.68f)Item.SpriteDepth=.007f;
        double now=Timing.TotalTimeUnpaused;
        if(held!=0 && now>signalUntil){held=0;Move(DriveMode.Stop);}
#if CLIENT
        AudioTick();
#endif
        if(now<broadcast)return;
        broadcast=now+.2;
        void Send(string key,float n)=>Item.SendSignal(n.ToString("0.##",CultureInfo.InvariantCulture),key);
        Send("mode_out",(int)Drive.Mode);Send("length_out",Length);
        Send("tension_out",PullForce);Send("speed_out",-Drive.SpeedNow);
        Send("brake_out",Drive.Braked?1:0);Send("alarm_out",Alarm?1:0);
        Send("load_out",DrawKW);Send("connected_out",Line==null?0:1);
    }
    public override void ReceiveSignal(Signal signal,Connection connection)
    {
        base.ReceiveSignal(signal,connection);
        if(!RopeWorld.Active || !ClassicDivingGear.Mounted(Item))return;
        string value=signal.value;
        if(connection.Name=="stop_in")
        {
            if(value=="1"){emergency=true;held=0;Move(DriveMode.Stop);}
            else if(value=="0")emergency=false;
            return;
        }
        if(connection.Name=="release_in"){if(value=="1")CutLoose();return;}
        if(emergency || !float.TryParse(value,NumberStyles.Float,CultureInfo.InvariantCulture,out var number) || !float.IsFinite(number))return;
        switch(connection.Name)
        {
            case "set_mode" when number>=0 && number<=6 && number==(int)number:
                held=0;Move((DriveMode)(int)number);break;
            case "set_length":TargetMetres=Math.Clamp(number,1,Available);break;
            case "set_tension":TargetNewtons=Math.Clamp(number,1,Drive.Rated);break;
            case "retract_in":case "extend_in":
                int dir=connection.Name=="retract_in"?1:2;
                if(number==1){held=dir;signalUntil=Timing.TotalTimeUnpaused+.45;Move((DriveMode)dir);}
                else if(number==0 && held==dir){held=0;Move(DriveMode.Stop);}
                break;
        }
    }
}
