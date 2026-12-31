using System;
using System.Globalization;
using Barotrauma;
using Barotrauma.Items.Components;
using BarotraumaLegacyRestoration.Engineering;
using Microsoft.Xna.Framework;

namespace BarotraumaLegacyRestoration.PhysicsFoundation;

public sealed class ClassicCurrentMeter : Powered
{
    private float elapsed;
    private Vector2 current;
    private bool ready;
    private bool Mounted => Item.GetComponent<ClassicMount>()?.Attached==true;
    public ClassicCurrentMeter(Item item,ContentXElement element):base(item,element){IsActive=true;}
    public override float GetCurrentPowerConsumption(Connection? connection=null) =>
        Mounted && Item.Condition>0 && DynamicOcean.Active ? base.GetCurrentPowerConsumption(connection):0;
    public override void Update(float deltaTime,Camera cam)
    {
        ready=DynamicOcean.Active && Mounted && Item.Condition>0 && HasPower;
        if(!ready){current=Vector2.Zero;elapsed=0;return;}
        elapsed+=deltaTime;
        if(elapsed<.25f)return;
        elapsed%=.25f;
        current=DynamicOcean.Flow(Item.WorldPosition);
        Send("velocity_x",current.X);Send("velocity_y",current.Y);
        Send("speed_out",current.Length());Send("direction_out",Heading());
    }
    private float Heading()=>current.LengthSquared()<1e-8f?0:(MathHelper.ToDegrees(MathF.Atan2(current.Y,current.X))+360)%360;
    private void Send(string pin,float value)=>Item.SendSignal(value.ToString("0.###",CultureInfo.InvariantCulture),pin);
#if CLIENT
    private GUITextBlock? readout;
    public override void UpdateHUDComponentSpecific(Character character,float deltaTime,Camera cam)
    {
        base.UpdateHUDComponentSpecific(character,deltaTime,cam);
        if(GuiFrame==null)return;
        if(readout?.Parent!=GuiFrame)
            readout=new GUITextBlock(new RectTransform(new Vector2(.92f,.85f),GuiFrame.RectTransform,Anchor.Center),
                "",Color.LightGray,textAlignment:Alignment.Center,wrap:true){CanBeFocused=false};
        readout!.Text=ready?$"{current.Length():0.00} m/s   {Heading():0}°\nX {current.X:+0.00;-0.00;0}   Y {current.Y:+0.00;-0.00;0}":TextManager.Get("classicair.standby");
    }
#endif
}
