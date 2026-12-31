using System.Globalization;
using Barotrauma;
using Barotrauma.Items.Components;
using BarotraumaLegacyRestoration.Engineering;
using Microsoft.Xna.Framework;

namespace BarotraumaLegacyRestoration.PhysicsFoundation;

public sealed class ClassicInclinometer : Powered
{
    private float elapsed,angle,spin;
    private Vector2 acceleration;
    private bool ready, sampled;
    private Submarine? lastShip;
    private Vector2 lastVelocity;
    private bool Mounted => Item.GetComponent<ClassicMount>()?.Attached == true;
    public ClassicInclinometer(Item item,ContentXElement element):base(item,element) { IsActive=true; }
    public override float GetCurrentPowerConsumption(Connection? connection) =>
        Mounted && Item.Condition>0 ? base.GetCurrentPowerConsumption(connection) : 0;

    public override void Update(float deltaTime,Camera cam)
    {
        var sub = Item.Submarine;
        ready = Mounted && Item.Condition>0 && HasPower && sub?.PhysicsBody != null;
        if (!ready) { elapsed=0; sampled=false; lastShip=null; return; }
        var body = sub!.PhysicsBody.FarseerBody;
        var velocity = body.GetLinearVelocityFromWorldPoint(body.Position);
        acceleration = HullRoll.Owns(sub) && HullRoll.Model(sub) is { } dynamics ? dynamics.Acceleration :
            sampled && lastShip==sub && deltaTime>0 ? body.GetLocalVector((velocity-lastVelocity)/deltaTime).ClampLength(25f) : Vector2.Zero;
        lastVelocity=velocity; lastShip=sub; sampled=true;
        elapsed += deltaTime;
        if (elapsed < .25f) return;
        elapsed %= .25f;
        angle = MathHelper.ToDegrees(MathHelper.WrapAngle(sub!.PhysicsBody.Rotation));
        spin = MathHelper.ToDegrees(sub.PhysicsBody.FarseerBody.AngularVelocity);
        if (GameMain.NetworkMember?.IsClient == true) return;
        Send("angle_out",angle); Send("angular_velocity",spin);
        Send("acceleration_x",acceleration.X); Send("acceleration_y",acceleration.Y);
    }

    private void Send(string output,float value) =>
        Item.SendSignal(value.ToString("0.###",CultureInfo.InvariantCulture),output);
#if CLIENT
    private GUITextBlock? readout;
    public override void UpdateHUDComponentSpecific(Character character,float deltaTime,Camera cam)
    {
        base.UpdateHUDComponentSpecific(character,deltaTime,cam);
        if (GuiFrame == null) return;
        if (readout?.Parent != GuiFrame)
            readout=new GUITextBlock(new RectTransform(new Vector2(.92f,.85f),GuiFrame.RectTransform,Anchor.Center),
                "",Color.LightGray,textAlignment:Alignment.Center,wrap:true){CanBeFocused=false};
        readout!.Text = ready ? $"{angle:0.0}°   {spin:0.0}°/s\nX {acceleration.X:0.00}   Y {acceleration.Y:0.00} m/s²" : TextManager.Get("classicair.standby");
    }
#endif
}
