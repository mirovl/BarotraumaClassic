using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.Networking;
using BarotraumaLegacyRestoration.Configuration;

namespace BarotraumaLegacyRestoration.Engineering;

public sealed partial class ClassicEngineeringUnit : Powered, IClientSerializable, IServerSerializable
{
    internal string Kind => Item.Prefab.Identifier.Value;
    internal bool Processor => Kind is "classicshipcomputer" or "classiccontroller";
    private bool Bus => Kind is "classicbustx" or "classicbusrx";
    internal bool EnabledMode => Processor ? LegacyConfig.EngineeringPrograms : Bus ? LegacyConfig.EngineeringBus : LegacyConfig.EngineeringVideo;
    public bool Online => EnabledMode && Item.Condition>0 && Item.GetComponent<ClassicMount>()?.Attached==true && HasPower;
    public override float GetCurrentPowerConsumption(Connection? connection=null) =>
        EnabledMode && Item.Condition>0 && Item.GetComponent<ClassicMount>()?.Attached==true ? base.GetCurrentPowerConsumption(connection) : 0;
    private static bool Authority {
        get {
#if CLIENT
            return GameMain.Client==null;
#else
            return true;
#endif
        }
    }
    private PanelProgram? compiled;
    internal string Source {get; private set;}="";
    internal string DisplayName {get; private set;}="";
    internal string State {get; private set;}="ready";
    internal bool Running {get; private set;}
    internal bool AutoStart {get; private set;}
    internal float Direction {get; private set;}
    internal bool Centered {get; private set;} = true;
    internal int Revision {get; private set;}
    private bool poweredBefore, faulted;
    private float tick;
    private double clock;
    private readonly Dictionary<string,string> aliases=new(), pins=new(), busIn=new(), written=new();
    private Dictionary<string,string> memory=new();
    internal IReadOnlyDictionary<string,string> Pins=>pins;
    internal IReadOnlyDictionary<string,string> Aliases=>aliases;
    private readonly Dictionary<ushort,double> cameras=new();
    internal ushort CameraId {get;private set;}
    internal string Telemetry {get; private set;}="";
    private double lastTelemetry;
    public ClassicEngineeringUnit(Item item,ContentXElement element):base(item,element){IsActive=true;
#if CLIENT
        if(Kind!="classicvideomonitor")Drawable=false;
#endif
    }
#if CLIENT
    public override void OnItemLoaded(){base.OnItemLoaded();if(Kind=="classicvideomonitor")Item.EnableDrawableComponent(this);}
#endif
    private static bool ValidText(string value){
        try{System.Xml.XmlConvert.VerifyXmlChars(value);return true;}catch(System.Xml.XmlException){return false;}
    }
    private readonly Dictionary<string,double> receivedAt=new(), busReceivedAt=new(), lastEmit=new();
    private double lastBeacon;
    internal static bool Channel(string s)=>s.Length is >0 and <=24 && (char.IsAsciiLetter(s[0])||s[0]=='_') && s.All(c=>char.IsAsciiLetterOrDigit(c)||c=='_');
    private string Alias(string pin)=>aliases.GetValueOrDefault(pin,pin);
    private int PinCount=>Kind=="classicshipcomputer"?6:4;
    private bool NamedPin(string pin)=>Enumerable.Range(1,PinCount).Any(i=>pin=="in"+i||pin=="out"+i);
    private void SetSource(string code){
        if(!ValidText(code))throw new PanelProgram.Fault("invalid text");
        var next=new PanelProgram(code);compiled=next;Source=code;Running=false;faulted=false;State="saved";written.Clear();
    }
    internal void Act(string op,string value){
        try{
            if(!Online && op!="inspect"){State="offline";return;}
            switch(op){
                case "save" when Processor:SetSource(value);break;
                case "run" or "restart" when Processor:
                    compiled??=new PanelProgram(Source);
                    if(string.IsNullOrWhiteSpace(Source))throw new PanelProgram.Fault("empty program");
                    if(op=="restart")clock=0;faulted=false;Running=true;State="running";written.Clear();break;
                case "stop" when Processor:Running=false;State="stopped";break;
                case "auto" when Processor:AutoStart=value=="on";State=AutoStart?"auto on":"auto off";break;
                case "name":
                    if(value.Length>32||value.Any(char.IsControl)||!ValidText(value))throw new PanelProgram.Fault("name limit");
                    DisplayName=value;break;
                case "alias":
                    var pair=value.Split(' ',StringSplitOptions.RemoveEmptyEntries);
                    if(pair.Length!=2||!NamedPin(pair[0])||!Channel(pair[1]) || (pair[0].StartsWith("in")&&Kind=="classicbusrx") ||
                       (pair[0].StartsWith("out")&&Kind=="classicbustx"))throw new PanelProgram.Fault("alias <pin> <channel>");
                    if(aliases.Any(q=>q.Key!=pair[0]&&q.Value==pair[1]))throw new PanelProgram.Fault("duplicate channel");
                    aliases[pair[0]]=pair[1];written.Clear();break;
                case "direction" when Kind=="classiccamera":
                    if(!SetCameraDirection(value))throw new PanelProgram.Fault("angle in degrees");
                    break;
                case "selectcam" when Kind=="classicvideomonitor":
                    if(!ushort.TryParse(value, out var selected) || !LiveCamera(selected,out _))return;
                    CameraId=selected;
                    break;
                case "pan" when Kind=="classicvideomonitor":
                    // The ID binds the button click to the pictured camera even if a cable changes meanwhile.
                    int split=value.IndexOf(' ');
                    if(split<1 || !ushort.TryParse(value.AsSpan(0,split),out var id) || id!=CameraId ||
                       !LiveCamera(id,out var target) || !target!.SetCameraDirection(value.Substring(split+1)))return;
                    target.Revision=unchecked(target.Revision+1);
                    target.SyncTick();
                    break;
                case "next" when Kind=="classicvideomonitor":NextCamera();break;
                case "inspect":return;
                default:throw new PanelProgram.Fault("unknown command");
            }
            Revision=unchecked(Revision+1);
        }catch(PanelProgram.Fault e){State=e.Message;}
    }
    public override void ReceiveSignal(Signal signal,Connection connection)
    {
        base.ReceiveSignal(signal,connection);
        if(!Online||!Authority||signal.value==null||signal.value.Length>1024||!ValidText(signal.value))return;
        string key=connection.Name;
        if(key=="video_in"&&Kind=="classicvideomonitor"&&signal.source?.GetComponent<ClassicEngineeringUnit>() is {Kind:"classiccamera"} camera &&
           signal.value==camera.Item.ID.ToString(CultureInfo.InvariantCulture) && (cameras.Count<8||cameras.ContainsKey(camera.Item.ID))){
            cameras[camera.Item.ID]=Timing.TotalTimeUnpaused;if(CameraId==0)CameraId=camera.Item.ID;return;
        }
        if(key=="select_in"&&Kind=="classicvideomonitor"){
            if(signal.value!="0"&&pins.GetValueOrDefault(key,"0")=="0")NextCamera();
            pins[key]=signal.value=="0"?"0":"1";return;
        }
        if(key=="bus_in"&&LegacyConfig.EngineeringBus&&(Processor||Kind=="classicbusrx")){
            if(EngineeringBus.Decode(signal.value,out var frame))foreach(var (ch,v) in frame)
                if(busIn.ContainsKey(ch)||busIn.Count<16){busIn[ch]=v;busReceivedAt[ch]=clock;}return;
        }
        if(key.StartsWith("in",StringComparison.Ordinal) && NamedPin(key) && signal.value.Length<=PanelProgram.StringLimit){pins[key]=signal.value;receivedAt[key]=clock;}
    }
    private bool LiveCamera(ushort id,out ClassicEngineeringUnit? camera)
    {
        camera=null;
        if(!cameras.TryGetValue(id,out var last) || Timing.TotalTimeUnpaused-last>1.2)return false;
        camera=(Entity.FindEntityByID(id) as Item)?.GetComponent<ClassicEngineeringUnit>();
        return camera is {Kind:"classiccamera",Online:true};
    }
    private bool SetCameraDirection(string value)
    {
        if(value=="center"){Centered=true;return true;}
        float angle;
        switch(value){
            case "left": angle=180;break;
            case "right": angle=0;break;
            case "up": angle=90;break;
            case "down": angle=-90;break;
            default:
                if(!float.TryParse(value,NumberStyles.Float,CultureInfo.InvariantCulture,out angle)||!float.IsFinite(angle))return false;
                Direction=Math.Clamp(angle,-180,180);Centered=false;return true;
        }
        // Old numeric commands are relative to the installed housing. Cardinal controls use world axes.
        Direction=MathF.IEEERemainder(angle-Item.RotationRad*180f/MathF.PI,360f);
        Centered=false;return true;
    }
    private void NextCamera(){
        var available=cameras.Keys.OrderBy(id=>id).ToArray();
        CameraId=available.Length==0?(ushort)0:available[(Array.IndexOf(available,CameraId)+1)%available.Length];
    }
    private void Inactive(){
        Running=false;poweredBefore=false;clock=0;tick=0;cameras.Clear();CameraId=0;pins.Clear();busIn.Clear();written.Clear();receivedAt.Clear();busReceivedAt.Clear();lastEmit.Clear();lastBeacon=-2;SyncTick();
    }
    public override void UpdateBroken(float deltaTime,Camera cam){base.UpdateBroken(deltaTime,cam);if(poweredBefore)Inactive();}
    public override void Update(float deltaTime,Camera cam){
        base.Update(deltaTime,cam);
        if(!Authority)return;
        if(!Online){if(poweredBefore)Inactive();return;}
        if(!poweredBefore){
            poweredBefore=true;State=faulted?State:"ready";
            if(Processor&&AutoStart&&!faulted&&Source.Length>0){try{compiled??=new PanelProgram(Source);Running=true;State="running";}catch(PanelProgram.Fault e){State=e.Message;faulted=true;}}
        }
        clock+=deltaTime;tick+=deltaTime;if(tick<.2f)return;tick=0;
        Expire(receivedAt,pins);
        if(!LegacyConfig.EngineeringBus){busIn.Clear();busReceivedAt.Clear();}else Expire(busReceivedAt,busIn);
        if(Processor&&Running&&compiled!=null){
            try{
                var inputs=new Dictionary<string,string>(busIn);
                foreach(var (pin,val) in pins)inputs[Alias(pin)]=val;
                var result=compiled.Execute(inputs,memory,clock);
                var bus=new Dictionary<string,string>();var physical=new Dictionary<string,string>();
                foreach(var (channel,val) in result.Outputs){
                    string? pin=null;for(int i=1;i<=PinCount;i++)if(channel==Alias("out"+i)){pin="out"+i;break;}
                    if(pin!=null)physical[pin]=val;
                    else if(channel.StartsWith("bus_",StringComparison.Ordinal)&&Channel(channel.Substring(4)))bus[channel.Substring(4)]=val;
                    else throw new PanelProgram.Fault("unknown output "+channel);
                }
                string? frame=bus.Count>0?EngineeringBus.Encode(bus):null;
                memory=result.Memory;
                foreach(var (pin,val) in physical)Emit(pin,val);
                if(frame!=null && LegacyConfig.EngineeringBus)Emit("bus_out",frame);
            }catch(PanelProgram.Fault e){Running=false;faulted=true;State=e.Message;}
        }else if(Kind=="classicbustx"){
            var values=new Dictionary<string,string>();foreach(var (p,v) in pins)values[Alias(p)]=v;
            if(values.Count>0)Emit("bus_out",EngineeringBus.Encode(values),true);
        }else if(Kind=="classicbusrx"){
            for(int i=1;i<=4;i++){string pin="out"+i;if(busIn.TryGetValue(Alias(pin),out var value))Emit(pin,value,true);}
        }else if(Kind=="classiccamera" && (lastBeacon==0 || clock-lastBeacon>=.5)){lastBeacon=clock;Item.SendSignal(Item.ID.ToString(CultureInfo.InvariantCulture),"video_out");}
        else if(Kind=="classicvideomonitor"){
            foreach(var key in cameras.Where(p=>Timing.TotalTimeUnpaused-p.Value>1.2).Select(p=>p.Key).ToArray())cameras.Remove(key);
            if(!cameras.ContainsKey(CameraId))NextCamera();
        }
        if(clock-lastTelemetry>=1 || clock<lastTelemetry){lastTelemetry=clock;
            Telemetry=string.Join("  ",pins.Concat(busIn).Concat(written.Where(p=>p.Key!="bus_out")).Take(20).Select(p=>Alias(p.Key)+"="+p.Value));
            if(Telemetry.Length>500)Telemetry=Telemetry.Substring(0,500);}
        SyncTick();
    }
    private void Expire(Dictionary<string,double> times,Dictionary<string,string> values){
        if(!times.Any(p=>clock-p.Value>3))return;
        foreach(var p in times.Where(p=>clock-p.Value>3).Select(p=>p.Key).ToArray()){values.Remove(p);times.Remove(p);}
    }
    private void Emit(string pin,string value,bool coalesce=false){
        if(coalesce && written.TryGetValue(pin,out var prior)&&prior==value&&lastEmit.TryGetValue(pin,out var sent)&&clock-sent<1)return;
        written[pin]=value;lastEmit[pin]=clock;Item.SendSignal(value,pin);
    }
    partial void SyncTick();
    public override XElement Save(XElement parent){
        XElement el=base.Save(parent);
        el.Add(new XElement("EngineeringState",new XAttribute("name",DisplayName),new XAttribute("autostart",AutoStart),new XAttribute("angle",Direction),new XAttribute("centered",Centered),
            new XElement("Program",Source),aliases.Select(p=>new XElement("Alias",new XAttribute("pin",p.Key),new XAttribute("value",p.Value))),
            memory.Select(p=>new XElement("Memory",new XAttribute("key",p.Key),new XAttribute("value",p.Value)))));
        return el;
    }
    public override void Load(ContentXElement element,bool usePrefabValues,IdRemap idRemap,bool isItemSwap){
        base.Load(element,usePrefabValues,idRemap,isItemSwap);
        var el=element.Element.Element("EngineeringState");if(el==null)return;
        var name=el.GetAttributeString("name","");DisplayName=name.Length<=32?name:"";AutoStart=el.GetAttributeBool("autostart",false);
        var angle=el.GetAttributeFloat("angle",0);Direction=float.IsFinite(angle)?Math.Clamp(angle,-180,180):0;
        Centered=el.GetAttributeBool("centered",el.Attribute("angle")==null);
        var code=el.Element("Program")?.Value??"";Source=code.Length<=PanelProgram.SourceLimit?code:"";compiled=null;Running=false;faulted=false;
        aliases.Clear();memory.Clear();
        foreach(var n in el.Elements("Alias").Take(12)){string k=n.GetAttributeString("pin",""),v=n.GetAttributeString("value","");if(NamedPin(k)&&Channel(v)&&!aliases.ContainsValue(v))aliases[k]=v;}
        foreach(var n in el.Elements("Memory").Take(PanelProgram.MemoryLimit)){string k=n.GetAttributeString("key",""),v=n.GetAttributeString("value","");if(Channel(k)&&v.Length<=PanelProgram.StringLimit)memory[k]=v;}
    }
}
