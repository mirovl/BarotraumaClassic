using Barotrauma;
using Microsoft.Xna.Framework;

namespace BarotraumaLegacyRestoration.Industry;

public sealed partial class ClassicIndustryUnit
{
    private GUITextBlock? readout;
    private GUIComponent? frame;
    private Activity shown;
    private int shownPercent = -1;
    public override void UpdateHUDComponentSpecific(Character character,float deltaTime,Camera cam)
    {
        base.UpdateHUDComponentSpecific(character,deltaTime,cam);
        if (GuiFrame==null) return;
        if (frame!=GuiFrame) {
            frame=GuiFrame;
            readout=new GUITextBlock(new RectTransform(new Vector2(.92f,.85f),frame.RectTransform,Anchor.Center),
                "",Color.LightGray, textAlignment:Alignment.Center,wrap:true){CanBeFocused=false};
            shownPercent=-1;
        }
        if (shownPercent==Progress && shown==activity) return;
        shown=activity; shownPercent=Progress;
        readout!.Text=TextManager.Get("classicindustry.status."+activity.ToString().ToLowerInvariant())+"  "+Progress+"%";
    }
}
