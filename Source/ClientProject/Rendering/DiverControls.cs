using System;
using System.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using BarotraumaLegacyRestoration.Atmospherics;
using FarseerPhysics;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Microsoft.Xna.Framework.Graphics;

namespace BarotraumaLegacyRestoration.PhysicsFoundation.Ropes;

public sealed partial class ClassicDivingGear
{
    internal static string Label(string key)=>TextManager.Get("classicdive."+key).Value;
    partial void Notice(string key)
    {
        if(Character.Controlled is {} c && (Carrier==c || First==c || Second==c || Item.ParentInventory==c.Inventory))
            GUI.AddMessage(Label(key),key is "on" or "off" ? Color.LightSteelBlue : Color.Orange,2,false);
    }
    private Entity? Pointed(Character user, Vector2 actor)
    {
        // Use the physical camera point. CursorWorldPosition may already be unrolled for the interior.
        var cursor=ConvertUnits.ToSimUnits(GameMain.GameScreen.Cam.ScreenToWorld(PlayerInput.MousePosition));
        if(!Cable.Valid(cursor))return null;
        Entity? best=null;
        float score=1;
        void Consider(Entity candidate,Vector2 point,float radius)
        {
            float d=Vector2.DistanceSquared(point,cursor)/(radius*radius);
            if(d>=score || Vector2.DistanceSquared(point,actor)>2.35f*2.35f)return;
            best=candidate;score=d;
        }
        foreach(var x in Barotrauma.Item.ItemList)
        {
            if(x==Item || x.ParentInventory!=null || x.Removed || x.Condition<=0)continue;
            if(IsBag && Mounted(x))continue;
            if(Kind==Tow && (Link==null ? !TowFitting(x) : Mounted(x) && x.Prefab.Identifier!=Eye))continue;
            if(Air && x.Prefab.Identifier!=Station && x.GetComponent<ClassicWinch>()==null)continue;
            if(Mounted(x))Consider(x,Metres(x),Math.Clamp(Math.Max(x.Rect.Width,x.Rect.Height)*.006f,.32f,.58f));
            else if(!Air && x.body?.Enabled==true && x.GetComponent<Holdable>()?.Attached!=true &&
                CableEnd.On(x).Sample(out var cargo))Consider(x,cargo.End.Point,.29f);
        }
        if(!IsBag && Kind!=Tow && (!Air || Winder!=null))
            foreach(var c in Character.CharacterList)
                if(c!=user && c.IsHuman && c.TeamID==user.TeamID && !c.IsDead &&
                    CableEnd.On(c).Sample(out var diver))Consider(c,diver.End.Point,.65f);
        return best;
    }
    private void Clip(Character c,bool quick=false)
    {
        var diver=CableEnd.On(c);
        if(!diver.Sample(out var self))return;
        var target=Pointed(c,self.End.Point);
        if(IsBag){ClipBag(c,target as Item,self.End.Point);return;}
        if(Kind==Tow && target!=null && !TowEligible(First??target,First==null?c:target)){Notice("towinvalid");return;}
        if(Link!=null)
        {
            if(Kind==Safety && Winder==null && Second==c && First is Item old && old.Prefab.Identifier==Anchor &&
               target is Item next && next!=old && Mounted(next) && next.Prefab.Identifier==Anchor &&
               next.Submarine==c.Submarine && (quick || c.IsKeyDown(InputType.Run))){
                var pin=TerminalFor(next,self.End.Point);
                if(!pin.Sample(out var finish)){Notice("blocked");return;}
                float working=Math.Clamp(Vector2.Distance(finish.End.Point,self.End.Point)+.15f,Cable.Min,Limit);
                var swap=RopeWorld.Join(pin,diver,working,Spec,replacing:Link);
                if(swap==null){Notice("blocked");return;}
                First=next;Link=swap;swap.Gear=this;WorkingMetres=working;Notice("on");return;
            }
            if((Winder!=null || (Kind==Safety && First is Item seat && seat.Prefab.Identifier==Anchor && target is Character {IsBot:true} && (quick || c.IsKeyDown(InputType.Run)))) && Second==c && target is Character patient)
            {
                if(Attached(patient)!=null){Notice("busy");return;}
                var worn=patient.Inventory?.GetItemInLimbSlot(InvSlotType.OuterClothes);
                if(Air && (worn==null || !worn.HasTag("deepdiving".ToIdentifier()) || worn.Condition<=0)){Notice("needsuit");return;}
                var end=CableEnd.On(patient);
                if(!end.Sample(out var near) || Link.Water.Trace(self.End.Point,near.End.Point,out _,out _))
                {Notice("blocked");return;}
                var replacement=RopeWorld.Join(Link.A,end,Link.Shape.Length,Winder==null?Spec:Spec with {ReelSpeed=Winder.Drive.Speed*1.35f});
                if(replacement==null){Notice("blocked");return;}
                RopeWorld.Detach(Link);Link=replacement;Link.Gear=this;
                Second=patient;Suit=Air?worn:null;Supplied=false;
                Winder?.Bind(this);
                Notice("on");return;
            }
            if(!Air && target!=null && target!=First && Second==c && First is Item start &&
                Mounted(start) && target is Item b && (Kind==Tow && b.Prefab.Identifier==Eye || Mounted(b) && b.Prefab.Identifier==Anchor &&
                start.Prefab.Identifier==Anchor && b.Submarine==start.Submarine || !Mounted(b)))
            {
                var end=TerminalFor(b,self.End.Point);
                if(!end.Sample(out var near) || Link.Water.Trace(self.End.Point,near.End.Point,out _,out _) ||
                    !Link.A.Sample(out var source) || Link.Water.Trace(source.End.Point,near.End.Point,out _,out _))
                {Notice("blocked");return;}
                bool lash=Kind==Safety && Winder==null && start.Prefab.Identifier==Anchor && !Mounted(b) &&
                    start.Submarine==c.Submarine && b.Submarine==c.Submarine;
                float reach=lash?Math.Clamp(Vector2.Distance(source.End.Point,near.End.Point)+.035f,.3f,Limit):Link.Shape.Length;
                var updated=RopeWorld.Join(Link.A,end,reach,Winder==null?Spec with {Lashing=lash}:Spec with {ReelSpeed=Winder.Drive.Speed*1.35f});
                if(updated==null){Notice("blocked");return;}
                if(lash && start.OwnInventory?.TryPutItem(Item,c)!=true)
                {RopeWorld.Detach(updated);Notice("busy");return;}
                if(Mounted(b) && b.OwnInventory?.TryPutItem(Item,c)!=true)
                {RopeWorld.Detach(updated);Notice("blocked");return;}
                RopeWorld.Detach(Link);Link=updated;Link.Gear=this;Second=b;Winder?.Bind(this);
                if(lash){
                    Carrier=null;WorkingMetres=reach;FixedPeer="";RememberLash(start,b);
                    GUI.AddMessage(Label("lashed"),Color.LightSteelBlue,2,false);return;
                }
                if(Mounted(b))
                {
                    FixedPeer=Kind==Tow?"":Key(start);WorkingMetres=updated.Shape.Length;
                    Carrier=null;restoreTries=0;
                }
                GUI.AddMessage(Label("on"),Color.LightSteelBlue,2,false);return;
            }
            if(quick){Notice("target");return;}
            Notice("off");Release();return;
        }
        if(target==null){Notice(Kind==Tow?"towfirst":Air?"needstation":"target");return;}
        if(Attached(c)!=null){Notice("busy");return;}
        var drum=(target as Item)?.GetComponent<ClassicWinch>();
        if(drum?.Line!=null){Notice("busy");return;}
        Item? suit=null;
        if(Air)
        {
            suit=c.Inventory.GetItemInLimbSlot(InvSlotType.OuterClothes);
            if(suit==null || !suit.HasTag("deepdiving".ToIdentifier()) || suit.Condition<=0)
            { Notice("needsuit");return; }
            var supply=drum!=null ? drum.SupplyStation : (target as Item)?.GetComponent<ClassicAirDevice>();
            if(supply==null){Notice("jumper");return;}
            if(supply.DiverCount>=2){Notice("busy");return;}
        }
        var a=TerminalFor(target,self.End.Point);
        var length=Math.Min(Limit,drum?.Drive.Capacity??Limit);
        var spec=drum==null?Spec:Spec with {ReelSpeed=drum.Drive.Speed*1.35f};
        if(Kind==Safety && target is Item socket && socket.Prefab.Identifier==Anchor &&
           socket.Submarine==c.Submarine && (quick || c.IsKeyDown(InputType.Run)) && a.Sample(out var pinA))
            length=Math.Clamp(Vector2.Distance(pinA.End.Point,self.End.Point)+.18f,Cable.Min,length);
        var link=RopeWorld.Join(a,diver,length,spec);
        if(link==null){Notice("blocked");return;}
        Carrier=c;First=target;Second=c;Suit=suit;Link=link;link.Gear=this;
        ClearLash();WorkingMetres=length;FixedPeer="";Winder=drum;drum?.Bind(this);
        Notice("on");
    }
    public override bool Use(float deltaTime,Character? character=null)
    {
        if(character==null || character!=Character.Controlled || Kind is Anchor or Eye ||
           Item.ParentInventory!=character.Inventory || !character.HeldItems.Contains(Item) ||
           !character.IsKeyDown(InputType.Aim))return false;
        if(Kind==Reel)
        {
            if(!RopeWorld.Active || Attached(character) is not {Link:{} connection} tether)return false;
            if(tether.Winder!=null)return false;
            return TurnReel(tether,connection,character.IsKeyDown(InputType.Run),deltaTime);
        }
        if(Link!=null && character.HeldItems.Any(x=>x.Prefab.Identifier==Reel))return false;
        double now=Timing.TotalTimeUnpaused;
        bool pressed=character.IsKeyHit(InputType.Use) || now-lastUse>.18 || now<lastUse;
        lastUse=now;
        if(!pressed)return false;
        if(!RopeWorld.Active){Notice("inactive");return false;}
        Clip(character);
        return true;
    }
    private static bool TurnReel(ClassicDivingGear tether,ActiveCable connection,bool payout,float deltaTime)
    {
            tether.ReelOwns();
            var rope=connection.Shape;
            if(payout && tether.Second is Character c && c.Submarine is {} sub && !c.AnimController.InWater &&
               Math.Abs(MathF.Sin(sub.PhysicsBody.Rotation))>.72f)
                deltaTime*=MathHelper.Lerp(1,.32f,Traction.Ramp(.72f,.94f,Math.Abs(MathF.Sin(sub.PhysicsBody.Rotation))));
            // Lower in smaller steps as the deck approaches vertical.
            float floor=Math.Max(Cable.Min,rope.Route-.09f);
            float capacity=1;
            if(!payout && tether.Second is Character worker){
                capacity=Exertion.Ability(worker).Haul;
                deltaTime*=capacity*(1-.32f*Exertion.Strain(worker));
            }
            float next=payout ? rope.Length+deltaTime*1.65f :
                Math.Min(rope.Length,Math.Max(floor,rope.Length-deltaTime*1.15f));
            if(!payout && rope.Tension>650*capacity)next=rope.Length;
            return rope.Set(Math.Clamp(next,Cable.Min,tether.Limit));
    }
}

[HarmonyPatch(typeof(CharacterHUD),nameof(CharacterHUD.Update))]
internal static class DiverRelease
{
    private static void Postfix(float __0,Character __1)
    {
        if(__1!=null && __1==Character.Controlled && GUI.KeyboardDispatcher.Subscriber==null && RopeWorld.Active){ClassicDivingGear.BagKeys(__1);ClassicDivingGear.HandInput(__1,__0);}
        if(__1!=null && __1==Character.Controlled && GUI.KeyboardDispatcher.Subscriber==null)CrewSafety.Input(__1);
        if(RopeWorld.Lines.Count==0 || __1==null || __1!=Character.Controlled ||
           GUI.KeyboardDispatcher.Subscriber!=null || !PlayerInput.KeyHit(Keys.J))return;
        if(ClassicDivingGear.Attached(__1) is {} g)
        {
            g.Release();
            GUI.AddMessage(ClassicDivingGear.Label("off"),Color.LightSteelBlue,2,false);
        }
    }
}

[HarmonyPatch(typeof(CharacterHUD),nameof(CharacterHUD.Draw))]
internal static class DiverReadout
{
    private static void Postfix(SpriteBatch __0,Character __1)
    {
        if(__1==null || __1!=Character.Controlled)return;
        CrewSafety.Hint(__1,__0);
        if(!RopeWorld.Active)return;
        var gear=ClassicDivingGear.LocalLine(__1);
        // Match Character.HeldItems ordering and dual-slot suppression without its iterator.
        var right=__1.Inventory?.GetItemInLimbSlot(InvSlotType.RightHand);
        var left=__1.Inventory?.GetItemInLimbSlot(InvSlotType.LeftHand);
        if(left==right)left=null;
        var held=right?.GetComponent<ClassicDivingGear>() ?? left?.GetComponent<ClassicDivingGear>();
        gear??=held??ClassicDivingGear.NearbyBag(__1);
        if(gear==null)return;
        var link=gear.Link;
        if(link==null && held==null && !gear.IsBag)return;
        bool reel=held?.Kind==ClassicDivingGear.Reel;
        string text=ClassicDivingGear.Label(reel?"wind":"aim");
        if(held?.IsBag==true || gear.IsBag)text=(held?.IsBag==true?held:gear).BagReadout();
        else if(gear.Kind==ClassicDivingGear.Tow)text=ClassicDivingGear.Label("towfirst");
        else if(gear.Kind is ClassicDivingGear.Eye or ClassicDivingGear.Anchor)text=ClassicDivingGear.Label("place");
        else if(gear.Air)text=ClassicDivingGear.Label("connect");
        else if(gear.Kind==ClassicDivingGear.Safety)text=ClassicDivingGear.Label("first");
        Color tint=new Color(196,215,200);
        if(link!=null && held?.IsBag!=true)
        {
            string L(string key)=>ClassicDivingGear.Label(key);
            string endpoint=gear.First is Item it?it.Name.ToString():(gear.First as Character)?.Name??"";
            if(gear.Second!=__1 && gear.Second is {} peer)endpoint+=" → "+(peer is Character person?person.Name:(peer as Item)?.Name.ToString());
            text=$"{endpoint}   {link.Shape.Length:0.00} / {Math.Min(gear.Limit,gear.Winder?.Drive.Capacity??gear.Limit):0.#} m   {link.Applied:0} N";
            if(gear.Air){
                var source=gear.Source;
                string status=gear.Supplied?"O₂ +":source==null?L("jumper"):source.SupplyIssue(gear.Suit);
                text+="\n"+status;
                if(gear.Kind==ClassicDivingGear.Utility){
                    text+="   "+L("consumption")+" "+(source?.Running==true?gear.Kilowatts:0).ToString("0.#")+" kW";
                    if(source?.Running==true && gear.Kilowatts==0 && (
                        (right!=null && right.GetComponent<ClassicDivingGear>()==null) ||
                        (left!=null && left.GetComponent<ClassicDivingGear>()==null)))
                        text+=" · "+L("consumer");
                }
            }
            if(gear.Item.ConditionPercentage<50)text+="  "+L("damaged");
            if(gear.First==__1 || gear.Second==__1)text+="    J · "+L("drop");
            if(held!=null)text+="\n"+L(gear.Kind==ClassicDivingGear.Tow?"towsecond":gear.Winder!=null?(gear.Second==__1?"drum":"returnline"):reel?"wind":gear.Air?"reservehint":"second");
            if(gear.Winder==null && !reel && (held!=null || gear.Carrier==null || PlayerInput.KeyDown(Keys.L) || gear.LoadedByHand))
                text+="\n"+L(gear.LoadedByHand?"manualblocked":"manual");
            if(link.Shape.Tension>700 || gear.Air && !gear.Supplied)tint=Color.Orange;
        }
        else if(gear.Item.Condition<=0)text=ClassicDivingGear.Label("damaged");
        else if(held?.Kind is ClassicDivingGear.Safety or ClassicDivingGear.Hose or ClassicDivingGear.Utility or ClassicDivingGear.Tow)
            text+="\n"+ClassicDivingGear.Label("quick");
        // Keep the full oxygen and attachment readout above the health strip, including at 720p.
        float bottom=Math.Min(GameMain.GraphicsHeight*.68f,GameMain.GraphicsHeight-236);
        float y=bottom-GUIStyle.Font.MeasureString(text).Y;
        GUI.DrawString(__0,new Vector2(26,y),text,tint,new Color(11,20,21,205),5);
    }
}
