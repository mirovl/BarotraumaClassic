using System;
using System.Linq;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace BarotraumaLegacyRestoration.Engineering;

public sealed partial class ClassicEngineeringUnit
{
    private GUITextBox? editorBox, commandBox;
    private GUITextBlock? readout,heading;
    private GUIComponent? boundFrame;
    private float inspectDelay;
    private bool opened,editing;
    internal static LocalizedString Label(string key)=>TextManager.Get("classiceng."+key);
    private string? lastError, translatedError;
    private static string TranslateError(string message){
        if(message.StartsWith("line ",StringComparison.Ordinal) && message.IndexOf(": ",StringComparison.Ordinal) is int sep && sep>5 && int.TryParse(message.AsSpan(5,sep-5),out int n))
            return Label("error.line").Value+" "+n+": "+TranslateError(message.Substring(sep+2));
        foreach(string prefix in new[]{"unknown output ","unknown ","function or argument count: "}){
            if(message.StartsWith(prefix,StringComparison.Ordinal))return TranslateError(prefix.TrimEnd(' ',':'))+" "+message.Substring(prefix.Length);
        }
        var label=Label("error."+new string(message.Where(char.IsAsciiLetter).ToArray()));
        return label.Loaded?label.Value:message;
    }
    private string DescribeError(string message){
        if(lastError!=message){lastError=message;translatedError=TranslateError(message);}
        return translatedError??message;
    }
    private GUIListBox? cameraList;
    private readonly System.Collections.Generic.Dictionary<ushort,GUIButton> cameraButtons=new();
    private ushort? rosterSelection;
    private void DirectionButtons(GUILayoutGroup panel)
    {
        var row=new GUILayoutGroup(new RectTransform(new Vector2(1,.095f),panel.RectTransform),isHorizontal:true){RelativeSpacing=.01f};
        foreach(string value in new[]{"left","up","center","down","right"}){
            var button=new GUIButton(new RectTransform(new Vector2(.19f,1),row.RectTransform),Label("pan"+value)){UserData=value};
            button.OnClicked=(_,_)=>{
                if(Kind=="classicvideomonitor")Request("pan",CameraId+" "+value);
                else Request("direction",value);
                return true;
            };
        }
    }
    private void BuildMonitor(GUILayoutGroup panel,Color light)
    {
        var body=new GUILayoutGroup(new RectTransform(new Vector2(1,.70f),panel.RectTransform),isHorizontal:true){RelativeSpacing=.01f};
        new GUICustomComponent(new RectTransform(new Vector2(.77f,1),body.RectTransform),
            (batch,c)=>DrawDisplay(batch,c.Rect)){CanBeFocused=false};
        var sidebar=new GUILayoutGroup(new RectTransform(new Vector2(.22f,1),body.RectTransform));
        new GUITextBlock(new RectTransform(new Vector2(1,.12f),sidebar.RectTransform),Label("cameras"),light);
        cameraList=new GUIListBox(new RectTransform(new Vector2(1,.87f),sidebar.RectTransform));
        cameraButtons.Clear();rosterSelection=null;
        DirectionButtons(panel);
    }
    private void UpdateRoster()
    {
        if(cameraList==null)return;
        if(!Online){
            if(cameraButtons.Count>0){cameraList.Content.ClearChildren();cameraButtons.Clear();}
            rosterSelection=null;return;
        }
        if(cameraButtons.Count!=cameras.Count || cameraButtons.Keys.Any(id=>!cameras.ContainsKey(id))){
            cameraList.Content.ClearChildren();cameraButtons.Clear();rosterSelection=null;
            foreach(ushort id in cameras.Keys.OrderBy(id=>id)){
                var button=new GUIButton(new RectTransform(new Vector2(1,.17f),cameraList.Content.RectTransform){MinSize=new Point(0,24)},""){UserData=id};
                button.TextBlock.OverflowClip=true;
                button.OnClicked=(_,_)=>{Request("selectcam",id.ToString());return true;};
                cameraButtons.Add(id,button);
            }
            cameraList.UpdateDimensions();cameraList.RecalculateChildren();
        }
        foreach(var pair in cameraButtons){
            var camera=Entity.FindEntityByID(pair.Key) as Item;
            string? name=camera?.GetComponent<ClassicEngineeringUnit>()?.DisplayName;
            string label=string.IsNullOrEmpty(name)?"#"+pair.Key:name;
            if(pair.Value.Text!=label)pair.Value.Text=label;
            if(rosterSelection!=CameraId)pair.Value.Selected=pair.Key==CameraId;
        }
        rosterSelection=CameraId;
    }
    private void BuildConsole(){
        if(GuiFrame==null||boundFrame==GuiFrame)return;
        boundFrame=GuiFrame;opened=false;cameraList=null;readout=null;
        var panel=new GUILayoutGroup(new RectTransform((Kind=="classicvideomonitor"?new Vector2(.96f,.96f):new Vector2(.92f,.86f)),GuiFrame.RectTransform,Anchor.Center)){RelativeSpacing=.014f,ChildAnchor=Anchor.TopLeft};
        var light=new Color(153,196,151);
        heading=new GUITextBlock(new RectTransform(new Vector2(1,.09f),panel.RectTransform),Item.Name,light,font:GUIStyle.SubHeadingFont);
        if(Kind=="classicvideomonitor"){BuildMonitor(panel,light);}
        else{
        readout=new GUITextBlock(new RectTransform(new Vector2(1,.20f),panel.RectTransform),"",light,wrap:true){CanBeFocused=false};
        if(Processor){
            var scroll=new GUIListBox(new RectTransform(new Vector2(1,.43f),panel.RectTransform));
            var sheet=new GUIFrame(new RectTransform(Vector2.One,scroll.Content.RectTransform),style:null);
            editorBox=new GUITextBox(new RectTransform(Vector2.One,sheet.RectTransform),Source,light,font:GUIStyle.MonospacedFont,textAlignment:Alignment.TopLeft,wrap:true,createPenIcon:false){
                MaxTextLength=PanelProgram.SourceLimit,OverflowClip=true,
                OnEnterPressed=(box,text)=>{box.ReceiveTextInput("\n");return true;}};
            void FitEditor(){
                int width=Math.Max(1,scroll.Content.Rect.Width-12);
                float height=0;
                foreach(string line in editorBox.Text.Split('\n')){
                    var measured=editorBox.Font.MeasureString(line.Length==0?" ":line);
                    height+=Math.Max(1,(int)Math.Ceiling(measured.X/width))*editorBox.Font.MeasureString("M").Y;
                }
                int pixels=Math.Max(scroll.Rect.Height,(int)Math.Ceiling(height)+14);
                sheet.RectTransform.MinSize=new Point(0,pixels);
                editorBox.RectTransform.MaxSize=new Point(int.MaxValue,int.MaxValue);
                editorBox.RectTransform.MinSize=new Point(0,pixels);
                foreach(var frame in editorBox.Children.OfType<GUIFrame>()){
                    frame.RectTransform.MaxSize=new Point(int.MaxValue,int.MaxValue);
                    frame.RectTransform.MinSize=new Point(0,pixels);
                }
                editorBox.TextBlock.TextAlignment=Alignment.TopLeft;
            }
            scroll.RectTransform.SizeChanged+=FitEditor;
            editorBox.OnTextChanged+=(box,text)=>{editing=true;FitEditor();return true;};
            FitEditor();
        }else{
            new GUITextBlock(new RectTransform(new Vector2(1,Kind=="classiccamera"?.23f:.35f),panel.RectTransform),Label(Kind=="classiccamera"?"camerahelp":"bushelp"),light,wrap:true);
        }
        if(Kind=="classiccamera")DirectionButtons(panel);
        var buttons=new GUILayoutGroup(new RectTransform(new Vector2(1,.11f),panel.RectTransform),isHorizontal:true){RelativeSpacing=.012f};
        string[] actions=Processor?new[]{"load","save","run","stop","restart"}:Kind=="classicvideomonitor"?new[]{"next"}:new[]{"inspect"};
        foreach(string action in actions){
            var b=new GUIButton(new RectTransform(new Vector2(.94f/actions.Length,1),buttons.RectTransform),Label(action)){UserData=action};
            b.OnClicked=(_,_)=>{if(action=="load")editing=false;Request(action,action=="save"?editorBox!.Text:"");return true;};
        }
        }
        commandBox=new GUITextBox(new RectTransform(new Vector2(1,.10f),panel.RectTransform),"",light){MaxTextLength=100,
            OnEnterPressed=(box,line)=>{
                string command=line.Trim();
                if(command=="save" && editorBox!=null)Request("save",editorBox.Text);
                else if(command=="load"){editing=false;Request("load");}
                else if(command.Length>0){
                    int pos=command.IndexOf(' ');
                    Request(pos<0?command:command.Substring(0,pos),pos<0?"":command.Substring(pos+1));
                }
                box.Text="";return true;
            }};
        panel.Recalculate();
        foreach(var group in panel.GetAllChildren().OfType<GUILayoutGroup>())group.Recalculate();
    }
    partial void AcceptEditorSource(string source){if(editorBox!=null&&!editing){editorBox.Text=source;editing=false;}}
    public override bool Select(Character character){
        BuildConsole();if(Item.GetComponent<ClassicMount>()?.Attached!=true)return false;
        opened=false;return true;
    }
    public override void UpdateHUDComponentSpecific(Character character,float deltaTime,Camera cam){
        base.UpdateHUDComponentSpecific(character,deltaTime,cam);BuildConsole();
        if(heading==null)return;
        if(!opened){opened=true;inspectDelay=2;Request(Processor&&!editing?"load":"inspect");}
        else if((inspectDelay-=deltaTime)<=0){inspectDelay=2;Request("inspect");}
        heading.Text=string.IsNullOrEmpty(DisplayName)?Item.Name:DisplayName+" / "+Item.Name;
        if(Kind=="classicvideomonitor"){UpdateRoster();return;}
        if(readout==null)return;
        string key=Online?State.Replace(" ",""): "offline";
        string status=key is "ready" or "running" or "saved" or "stopped" or "offline" or "autoon" or "autooff" or "stale" ? Label(key).Value : DescribeError(State);
        readout.Text=status+"    "+(AutoStart?"AUTO":"")+"\n"+string.Join("  ",Aliases.Select(p=>p.Key+"="+p.Value))+"\n"+Telemetry;
        if(editorBox!=null)editorBox.Readonly=!Online;
    }
    partial void DrawDisplay(Microsoft.Xna.Framework.Graphics.SpriteBatch batch,Rectangle destination);
}
