using System;
using System.Linq;
using Barotrauma;
using FarseerPhysics;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace BarotraumaLegacyRestoration.PhysicsFoundation.Ropes;

public sealed partial class ClassicDivingGear
{
    private double soundAt,emptyAt;
    internal static ClassicDivingGear? NearbyBag(Character user)
    {
        if(bags.Count==0)return null;
        var cursor=ConvertUnits.ToSimUnits(GameMain.GameScreen.Cam.ScreenToWorld(PlayerInput.MousePosition));
        ClassicDivingGear? result=null;
        float best=1;
        foreach(var g in bags)
        {
            if(g.Item.Removed || g.Cargo==null || g.Cargo.Removed)continue;
            float d=Vector2.DistanceSquared(cursor,Metres(g.Item));
            if(d<best && Near(user,g.Item,2.1f)){result=g;best=d;}
        }
        return result;
    }
    internal static void BagKeys(Character user)
    {
        if(user.IsDead || user.IsUnconscious || user.IsRagdolled || !user.CanInteract)return;
        var g=user.HeldItems.Select(x=>x.GetComponent<ClassicDivingGear>()).FirstOrDefault(x=>x?.IsBag==true)??NearbyBag(user);
        if(g==null)return;
        if(PlayerInput.KeyHit(Keys.K) && g.Cargo!=null){g.UnclipBag();return;}
        bool add=PlayerInput.KeyDown(Keys.Up);
        if(add==PlayerInput.KeyDown(Keys.Down) || g.Item.Condition<=0)return;
        float dt=(float)Timing.Step;
        var now=Timing.TotalTimeUnpaused;
        float change=add?g.Intake(user,dt):-Math.Min(g.GasUnits,g.Capacity*.34f*dt);
        if(add && change<=0 && g.Fill<.999f)g.emptyAt=now+1;
        g.GasUnits+=change;
        if(change!=0 && now>=g.soundAt){
            g.PlaySound(add?ActionType.OnSecondaryUse:ActionType.OnFailure);
            g.soundAt=now+.37;
        }
    }
    internal string BagReadout()
    {
        string state=Item.ConditionPercentage<40?Label("puncture"):Item.ConditionPercentage<75?Label("damaged"):emptyAt>Timing.TotalTimeUnpaused?Label("liftgas"):Label("liftvalve");
        string target=Cargo==null?Label("liftselect"):Cargo.Name+"   K · "+Label("drop");
        return $"{target}\n{Fill:P0}   {Lift:0.#} N   {state}";
    }
    internal static void DrawBags(SpriteBatch batch)
    {
        foreach(var g in bags)
        {
            if(g.Cargo==null || !CableEnd.On(g.Cargo).Sample(out var b) || !CableEnd.On(g.Item).Sample(out var a))continue;
            Vector2 Point(Vector2 p)=>ConvertUnits.ToDisplayUnits(new Vector2(p.X,-p.Y));
            var p=Point(a.End.Point);
            GUI.DrawLine(batch,p,Point(b.End.Point),new Color(47,44,31),.055f,5);
            GUI.DrawLine(batch,p,Point(b.End.Point),new Color(164,145,98),.053f,2);
            if(g.Fill<.002f || g.Item.Sprite?.Texture is not {} texture)continue;
            var section=new Rectangle(g.HeavyBag?192:0,800,184,184);
            float scale=(g.HeavyBag?.74f:.45f)*MathF.Sqrt(g.Fill);
            batch.Draw(texture,p,section,g.Item.ConditionPercentage<75?new Color(176,143,127):Color.White,
                0,new Vector2(92,166),scale,SpriteEffects.None,.049f);
        }
    }
}
