using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Barotrauma;
using Barotrauma.Networking;

namespace BarotraumaLegacyRestoration.Engineering;

public sealed partial class ClassicEngineeringUnit
{
    // One native entity event carries one bounded piece. Revision prevents two editors overwriting each other.
    private enum Code:byte { Inspect, Act, Upload, Status, Download, Ack, Route }
    private readonly record struct Piece(Code Type,int Rev,ushort Offset,ushort Total,string Text):IEventData;
    private static readonly UTF8Encoding Utf8=new(false,true);
    private const int Chunk=192, MaxEncoded=PanelProgram.SourceLimit*6;
    private string? receiving;
    private int receiveRevision;
    private static void Put(IWriteMessage m,Piece p){
        m.WriteByte((byte)p.Type);m.WriteInt32(p.Rev);m.WriteUInt16(p.Offset);m.WriteUInt16(p.Total);
        byte[] data=Utf8.GetBytes(p.Text);m.WriteUInt16((ushort)data.Length);m.WriteBytes(data,0,data.Length);
    }
    private static bool Get(IReadMessage m,out Piece p){
        p=default;if(m.LengthBits-m.BitPosition<88)return false;
        byte op=m.ReadByte();int rev=m.ReadInt32();ushort pos=m.ReadUInt16(),total=m.ReadUInt16(),len=m.ReadUInt16();
        if(op>(byte)Code.Route||len>800||m.LengthBits-m.BitPosition<len*8)return false;
        try{p=new((Code)op,rev,pos,total,Utf8.GetString(m.ReadBytes(len)));return true;}catch(DecoderFallbackException){return false;}
    }
    private static string Encode(string s)=>Convert.ToBase64String(Utf8.GetBytes(s));
    private static bool Unpack(string s,out string code){
        code="";try{code=Utf8.GetString(Convert.FromBase64String(s));return code.Length<=PanelProgram.SourceLimit;}
        catch(FormatException){return false;}catch(DecoderFallbackException){return false;}
    }
    private bool Collect(Piece p){
        if(p.Total>MaxEncoded||p.Offset>p.Total||p.Text.Length>Chunk||p.Offset+p.Text.Length>p.Total||p.Text.Any(c=>c>127))return false;
        if(p.Offset==0){receiving="";receiveRevision=p.Rev;}
        if(receiving==null||p.Rev!=receiveRevision||receiving.Length!=p.Offset)return false;
        receiving+=p.Text;return true;
    }
#if SERVER
    private Client? editor;
    private double uploadDeadline,nextCommand,observedUntil,nextUpdate;
    private readonly Dictionary<byte,double> inspectors=new();
    private ushort sentCamera;
    private float sentDirection;
    private bool sentCentered;
    private readonly HashSet<ushort> sentRoster = new();
    private string sentCameraName="";
    private Piece Route()=>new(Code.Route,Revision,CameraId,(ushort)(Centered?1:0),Direction.ToString("R",CultureInfo.InvariantCulture)+"\n"+(Kind=="classiccamera"?DisplayName:Kind=="classicvideomonitor"?string.Join(",",cameras.Keys.OrderBy(id=>id)):""));
    private double routeHeartbeat;
    private readonly record struct Reply(Piece Payload,Client? Recipient):IEventData;
    private void ReplyTo(Piece piece,Client? who=null){if(GameMain.Server!=null)Item.CreateServerEvent(this,new Reply(piece,who));}
    private Piece StatusPiece(){
        string values=string.Join(" ",aliases.Select(k=>k.Key+"="+k.Value));
        string limited=Telemetry.Replace('\n',' ').Replace('\r',' ');
        var preview=new StringBuilder();foreach(var rune in limited.EnumerateRunes()){if(preview.Length+rune.Utf16SequenceLength>80)break;preview.Append(rune.ToString());}limited=preview.ToString();
        return new(Code.Status,Revision,CameraId,(ushort)((Running?1:0)|(AutoStart?2:0)),DisplayName+"\n"+State+"\n"+values+"\n"+limited);
    }
    public void ServerEventRead(IReadMessage msg,Client c){
        if(!Get(msg,out var p)||c.Character==null||!Item.CanClientAccess(c)||
            (c.Character.SelectedItem!=Item&&c.Character.SelectedSecondaryItem!=Item))return;
        double now=Timing.TotalTimeUnpaused;
        if(p.Type==Code.Inspect){
            if(inspectors.TryGetValue(c.SessionId,out var last)&&now-last<.4)return;
            inspectors[c.SessionId]=now;observedUntil=now+4;
            ReplyTo(StatusPiece(),c);
            if(p.Text=="load"){
                string src=Encode(Source);
                for(int pos=0;;pos+=Chunk){
                    var part=src.Substring(pos,Math.Min(Chunk,src.Length-pos));
                    ReplyTo(new(Code.Download,Revision,(ushort)pos,(ushort)src.Length,part),c);
                    if(pos+part.Length==src.Length)break;
                }
            }return;
        }
        if(!Online)return;
        if(p.Rev!=Revision){if(now>=nextCommand){nextCommand=now+.25;ReplyTo(StatusPiece(),c);}return;}
        if(p.Type==Code.Act && now>=nextCommand){
            nextCommand=now+.12;int split=p.Text.IndexOf(' ');string op=split<0?p.Text:p.Text.Substring(0,split);
            if(op=="save"||p.Text.Length>100)return;
            Act(op,split<0?"":p.Text.Substring(split+1));ReplyTo(StatusPiece(),c);
        }else if(p.Type==Code.Upload && Processor){
            if(p.Offset==0){
                if(now<nextCommand || (editor!=null&&editor!=c&&now<uploadDeadline))return;
                editor=c;nextCommand=now+.25;uploadDeadline=now+15;
            }
            if(editor!=c||now>uploadDeadline||!Collect(p))return;
            if(receiving!.Length<p.Total){ReplyTo(new(Code.Ack,Revision,(ushort)receiving.Length,p.Total,""),c);return;}
            if(Unpack(receiving,out var src))Act("save",src);
            receiving=null;editor=null;ReplyTo(StatusPiece(),c);
        }
    }
    public void ServerEventWrite(IWriteMessage msg,Client c,NetEntityEvent.IData? extraData=null){
        if(TryExtractEventData<Reply>(extraData,out var reply) && (reply.Recipient==null||reply.Recipient==c))Put(msg,reply.Payload);
        else Put(msg,Route());
    }
    partial void SyncTick(){
        double now=Timing.TotalTimeUnpaused;
        if(editor!=null&&now>uploadDeadline){editor=null;receiving=null;}
        if((Kind=="classiccamera" && sentCentered!=Centered) || (Kind=="classicvideomonitor" && !sentRoster.SetEquals(cameras.Keys)) || sentCamera!=CameraId||sentDirection!=Direction || (Kind=="classiccamera" && sentCameraName!=DisplayName) || ((Kind=="classicvideomonitor"||Kind=="classiccamera") && (CameraId+Math.Abs(Direction)>0 || (Kind=="classiccamera" && (!Centered||DisplayName.Length>0))) && now>=routeHeartbeat)){
            routeHeartbeat=now+3;
            sentCentered=Centered;
            if(Kind=="classicvideomonitor"){sentRoster.Clear();sentRoster.UnionWith(cameras.Keys);}
            sentCamera=CameraId;sentDirection=Direction;sentCameraName=DisplayName;ReplyTo(Route());
        }
        if(observedUntil>now&&now>=nextUpdate){nextUpdate=now+1;
            if(GameMain.Server!=null)foreach(var viewer in GameMain.Server.ConnectedClients)
                if(viewer.Character!=null && (viewer.Character.SelectedItem==Item||viewer.Character.SelectedSecondaryItem==Item) && Item.CanClientAccess(viewer))ReplyTo(StatusPiece(),viewer);}
    }
#else
    private string? sending;
    private int sendingRevision;
    private int loadedRevision=-1;
    private void Send(Piece p)=>Item.CreateClientEvent(this,p);
    internal void Request(string op,string value=""){
        if(GameMain.Client==null){if(op=="load"){AcceptEditorSource(Source);return;}Act(op,value);return;}
        if(op=="load"||op=="inspect"){Send(new(Code.Inspect,Revision,0,0,op));return;}
        if(op=="save"){
            if(value.Length>PanelProgram.SourceLimit||!ValidText(value))return;
            if(loadedRevision!=Revision){State="stale";return;}
            sending=Encode(value);sendingRevision=Revision;SendChunk(0);return;
        }
        Send(new(Code.Act,Revision,0,0,op+(value.Length==0?"":" "+value)));
    }
    private void SendChunk(int pos){
        if(sending==null||pos>sending.Length)return;
        Send(new(Code.Upload,sendingRevision,(ushort)pos,(ushort)sending.Length,sending.Substring(pos,Math.Min(Chunk,sending.Length-pos))));
    }
    public void ClientEventWrite(IWriteMessage msg,NetEntityEvent.IData? extraData=null)=>Put(msg,ExtractEventData<Piece>(extraData));
    public void ClientEventRead(IReadMessage msg,float sendingTime){
        if(!Get(msg,out var p))return;
        switch(p.Type){
            case Code.Status:
                var parts=p.Text.Split('\n');if(parts.Length!=4)return;
                Revision=p.Rev;DisplayName=parts[0];State=parts[1];Telemetry=parts[3];CameraId=p.Offset;Running=(p.Total&1)!=0;AutoStart=(p.Total&2)!=0;
                if(sending!=null && p.Rev==sendingRevision+1 && State=="saved"){loadedRevision=Revision;sending=null;}
                aliases.Clear();foreach(var pair in parts[2].Split(' ')){int i=pair.IndexOf('=');if(i>0)aliases[pair.Substring(0,i)]=pair.Substring(i+1);}break;
            case Code.Route:CameraId=p.Offset;Centered=(p.Total&1)!=0;var route=p.Text.Split('\n',2);if(Kind=="classiccamera" && route.Length==2 && route[1].Length<=32)DisplayName=route[1];if(Kind=="classicvideomonitor" && route.Length==2){
                    cameras.Clear();
                    foreach(var raw in route[1].Split(',').Take(8))
                        if(ushort.TryParse(raw,out var id) && id!=0)cameras[id]=0;
                }
                if(float.TryParse(route[0],NumberStyles.Float,CultureInfo.InvariantCulture,out float d)&&float.IsFinite(d))Direction=d;break;
            case Code.Download:
                if(Collect(p)&&receiving!.Length==p.Total&&Unpack(receiving,out var src)){Source=src;Revision=p.Rev;receiving=null;if(!editing)loadedRevision=p.Rev;AcceptEditorSource(src);}break;
            case Code.Ack:if(p.Rev==sendingRevision && sending?.Length==p.Total)SendChunk(p.Offset);break;
        }
    }
    partial void AcceptEditorSource(string source);
#endif
}
