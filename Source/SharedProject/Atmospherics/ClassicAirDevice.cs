using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.Networking;
using BarotraumaLegacyRestoration.Engineering;
using Microsoft.Xna.Framework;

namespace BarotraumaLegacyRestoration.Atmospherics;

public sealed partial class ClassicAirDevice : Powered, IServerSerializable
{
    internal readonly GasMixture Chamber=new() { Volume=2400 };
    internal double Flow;
    private double leakUntil;
    private byte leakKind;
    internal byte VisibleLeak => Timing.TotalTimeUnpaused<leakUntil ? leakKind : (byte)0;
    internal void NoteLeak(byte kind)
    {
        leakKind=kind;
        leakUntil=Timing.TotalTimeUnpaused+.75;
    }
    internal bool Mounted => !Item.Removed && Item.Submarine!=null && Item.GetComponent<ClassicMount>()?.Attached==true;
    internal string Kind => Item.Prefab.Identifier.Value;
    internal bool IsPump => Kind=="classicairpump";
    private bool Passive => Kind is "classicairmanualvalve" or "classicairtee";
    internal bool Running => Mounted && Item.Condition>0 && Drive && (Passive || HasPower);
    internal double Conductance => Running ? (Kind is "classicairmanualvalve" or "classicairelectricvalve" ? Opening/100.0 : 1) : 0;
    [Serialize(true,IsPropertySaveable.Yes)] public bool Drive {get;set;}=true;
    private int opening=100, setpoint=20;
    [Serialize(100,IsPropertySaveable.Yes)] public int Opening {get=>opening;set=>opening=Math.Clamp(value,0,100);}
    [Serialize(20,IsPropertySaveable.Yes)] public int TargetTemperature {get=>setpoint;set=>setpoint=Math.Clamp(value,0,40);}
    [Serialize("",IsPropertySaveable.Yes)] public string StoredGas {get=>Chamber.Encode();set=>Chamber.Restore(value);}
    public bool Indicator => display.On && (Kind is not ("classicairmanualvalve" or "classicairelectricvalve") || display.Valve>0);
    internal readonly record struct Reading(bool On,int O,int C,int S,int P,int T,int Flow,int Valve,int Filter,bool Alarm)
    {
        internal string Packet => FormattableString.Invariant($"{O},{C},{S},{P},{T},{Flow},{Valve},{Filter},{(Alarm?1:0)}");
        internal static bool Parse(string text,out Reading r)
        {
            r=default;if(text.Length>80) return false;
            var parts=text.Split(',');if(parts.Length!=9) return false;
            Span<int> v=stackalloc int[9];
            for(int i=0;i<9;i++) if(!int.TryParse(parts[i],NumberStyles.Integer,CultureInfo.InvariantCulture,out v[i]))return false;
            if(v[0]<0 || v[0]>1000 || v[1]<0 || v[1]>1000 || v[2]<0 || v[2]>1000 || v[3]<0 || v[3]>30000 ||
                v[4]<-1000 || v[4]>6000 || v[5]<0 || v[5]>32767 || v[6]<0 || v[6]>100 || v[7]<0 || v[7]>100 || v[8]<0 || v[8]>1) return false;
            r=new(true,v[0],v[1],v[2],v[3],v[4],v[5],v[6],v[7],v[8]==1);return true;
        }
    }
    private Reading display,remote;
    private double remoteTime=-100, nextPublish;
    private Item? Filter => Item.OwnInventory?.AllItems.FirstOrDefault(x=>x.Prefab.Identifier=="carbon" && x.Condition>0 && !x.IsInRemoveQueue);
    public ClassicAirDevice(Item item,ContentXElement element):base(item,element)
    {
        Atmosphere.Devices.Add(this);PipeNetwork.Invalidate();IsActive=true;
    }
    private void Unregister(){Atmosphere.Devices.Remove(this);PipeNetwork.Invalidate();}
    protected override void RemoveComponentSpecific(){Unregister();base.RemoveComponentSpecific();}
    protected override void ShallowRemoveComponentSpecific(){Unregister();base.ShallowRemoveComponentSpecific();}

    public override float GetCurrentPowerConsumption(Connection? connection=null) =>
        Mounted && Drive && Item.Condition>0 && EnabledForRole ?
            base.GetCurrentPowerConsumption(connection)+(IsSupport && connection==powerIn && IsActive ? Output().load:0) : 0;
    public override void Update(float deltaTime,Camera cam)
    {
        base.Update(deltaTime,cam);
        if(IsSupport)PublishDiver();
    }
    private bool EnabledForRole => Kind switch {
        "classicdivestation"=>PhysicsFoundation.Ropes.RopeWorld.Active,
        "classicairheater" or "classicairthermometer"=>Atmosphere.Thermal,
        "classicairsuppressor"=>Atmosphere.Aerosols,
        "classicairpump" or "classicairvent" or "classicairfilter" or "classicairelectricvalve"=>Atmosphere.Pipes,
        _=>Atmosphere.Gas || Atmosphere.Thermal || Atmosphere.Aerosols || Atmosphere.Pipes
    };

    public override void ReceiveSignal(Signal signal,Connection connection)
    {
        base.ReceiveSignal(signal,connection);
        if(!Atmosphere.Authority || !Mounted || signal.value==null) return;
        switch(connection.Name){
            case "set_state" when !Passive && signal.value is "1" or "0": Drive=signal.value=="1";break;
            case "set_valve" when Kind=="classicairelectricvalve" && int.TryParse(signal.value,out int pct):Opening=pct;break;
            case "set_temperature" when Kind=="classicairheater" && int.TryParse(signal.value,out int t):TargetTemperature=t;break;
            case "sample_in" when Kind=="classicairmonitor" && Reading.Parse(signal.value,out var value):
                remote=value;remoteTime=Timing.TotalTimeUnpaused;break;
        }
    }

    internal void Operate(GasMixture air,float dt)
    {
        Flow=0;
        if(!Running || !EnabledForRole) return;
        switch(Kind){
            case "classicairvent" when Atmosphere.Pipes:
                double original=Chamber.Total;
                double soot=air.Smoke;
                GasMixture.Exchange(air,Chamber,2100*dt);
#if CLIENT
                if(air.Smoke+soot>0)
                {
                    float wind=(float)Math.Clamp((original-Chamber.Total)/dt*.05,-80,80);
                    SpatialAir.Port(Item.CurrentHull,Item.Position,air.Smoke-soot,new Vector2(wind,0));
                }
#endif
                Flow=Math.Abs(original-Chamber.Total)/dt;break;
            case "classicairfilter" when Atmosphere.Pipes && Filter is {} carbon:
                double dirt=Chamber.Carbon+Chamber.Smoke;
                if(dirt<=0) break;
                double amount=Math.Min(Math.Min(dirt,220*dt),carbon.Condition*140);
                Chamber.Carbon-=amount*Chamber.Carbon/dirt;
                Chamber.Smoke-=amount*Chamber.Smoke/dirt;
                carbon.Condition=(float)Math.Max(0,carbon.Condition-amount/140);
                break;
            case "classicairheater" when Atmosphere.Thermal && air.Celsius<TargetTemperature:
                Atmosphere.Warm(Item.CurrentHull,Math.Min(air.Total*(TargetTemperature-air.Celsius),18000*dt));break;
            case "classicairsuppressor" when Atmosphere.Aerosols:
                var room=Item.CurrentHull;
                if(room.FireSources.Count==0) break;
                var bottle=Item.OwnInventory?.AllItems.FirstOrDefault(i=>i.Prefab.Identifier=="extinguisher" && i.Condition>0);
                if(bottle==null) break;
                float dose=Math.Min(bottle.Condition,dt*3);
                bottle.Condition-=dose;
                air.Inert+=dose*400;
                for(int i=room.FireSources.Count-1;i>=0;i--) room.FireSources[i].Extinguish(dt,dose*8/dt);
                break;
        }
    }

    internal void Publish(GasMixture air)
    {
        double now=Timing.TotalTimeUnpaused;
        if(now<nextPublish) return;
        nextPublish=now+.5;
        int Quant(double value,int max=32767) => (int)Math.Clamp(Math.Round(value),-1000,max);
        var was=display;
        if(!Running || !EnabledForRole || !Atmosphere.Managed(Item.CurrentHull)) display=default;
        else if(Kind=="classicairmonitor")
            display=Running && now-remoteTime<=3 ? remote : default;
        else{
            var carbon=Kind=="classicairfilter"?Filter:null;
            display=new(Running && EnabledForRole,Quant(air.Percent(air.Oxygen)*10),Quant(air.Percent(air.Carbon)*10),
                Quant(air.Percent(air.Smoke)*10),Quant(air.Pressure*10,30000),Quant(air.Celsius*10),Quant(Flow),
                Opening,carbon==null?0:Quant(carbon.ConditionPercentage),air.Percent(air.Oxygen)<15 ||
                (Atmosphere.Gas && air.Percent(air.Carbon)>5) || (Atmosphere.Aerosols && air.Percent(air.Smoke)>1.5) || air.Pressure>180 || (Atmosphere.Thermal && (air.Celsius<4 || air.Celsius>48)));
        }
        if(display.On || was.On){
            var v=display.On?display:default;
            void Send(string key, double n)=>Item.SendSignal(n.ToString("0.#",CultureInfo.InvariantCulture),key);
            switch(Kind){
                case "classicairgassensor":
                    Send("oxygen_out",v.O/10.0);Send("co2_out",v.C/10.0);Send("smoke_out",v.S/10.0);
                    Send("alarm_out",v.Alarm?1:0);
                    if(display.On) Item.SendSignal(v.Packet,"sample_out");break;
                case "classicairbarometer":Send("pressure_out",v.P/10.0);break;
                case "classicairthermometer":Send("temperature_out",v.T/10.0);break;
                case "classicairmanualvalve":case "classicairelectricvalve":Send("valve_out",v.Valve);break;
                case "classicairfilter":Send("filter_out",v.Filter);break;
                case "classicairpump":case "classicairvent":Send("flow_out",v.Flow);break;
            }
        }
#if SERVER
        if(GameMain.Server!=null && (display!=was || hasSmokeUpdate || VisibleLeak!=0 || sentLeak!=VisibleLeak)) { sentLeak=VisibleLeak; Item.CreateServerEvent(this); hasSmokeUpdate=false; }
#endif
    }

#if SERVER
    private byte sentLeak;
    internal bool hasSmokeUpdate;
    internal readonly List<(ushort id,byte value)> smokePacket=new();
    public void ServerEventWrite(IWriteMessage msg,Client c,NetEntityEvent.IData? extraData=null)
    {
        msg.WriteBoolean(display.On);msg.WriteString(display.Packet);msg.WriteByte(VisibleLeak);
        msg.WriteByte((byte)smokePacket.Count);
        foreach(var sample in smokePacket){msg.WriteUInt16(sample.id);msg.WriteByte(sample.value);}
    }
#else
    public void ClientEventRead(IReadMessage msg,float sendingTime)
    {
        bool on=msg.ReadBoolean();
        if(!Reading.Parse(msg.ReadString(),out var r)) return;
        display=r with {On=on};
        byte jet=msg.ReadByte();
        if(jet<=2) NoteLeak(jet);
        int count=msg.ReadByte();
        for(int i=0;i<count && msg.LengthBits-msg.BitPosition>=24;i++){
            ushort id=msg.ReadUInt16();byte v=msg.ReadByte();
            if(Entity.FindEntityByID(id) is Hull h && h.Submarine==Item.Submarine) AirVisuals.Receive(h,v);
        }
    }
#endif
}
