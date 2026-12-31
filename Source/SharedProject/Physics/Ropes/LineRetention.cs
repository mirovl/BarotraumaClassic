using System;
using System.Xml.Linq;
using Barotrauma;
using FarseerPhysics;
using Microsoft.Xna.Framework;

namespace BarotraumaLegacyRestoration.PhysicsFoundation.Ropes;

public sealed partial class ClassicDivingGear
{
    // Remap only while loading the containing sub. Never look up a raw ID from
    // another round, persist a Body, or create a missing cargo item.
    private ushort pendingCargo;
    private string cargoType="", cargoSocket="";
    private void ClearLash()
    {
        pendingCargo=0; cargoType=cargoSocket="";
        restoreTries=0; nextRestore=0;
    }
    private void RememberLash(Item socket, Item cargo)
    {
        ClearLash();
        cargoType=cargo.Prefab.Identifier.Value;
        cargoSocket=Key(socket);
    }
    public override XElement Save(XElement parentElement)
    {
        if(Link!=null)WorkingMetres=Link.Shape.Length;
        var e=base.Save(parentElement);
        if(Kind!=Safety || Item.ParentInventory?.Owner is not Item a || !Mounted(a) ||
           a.Prefab.Identifier!=Anchor || a.GetComponent<ClassicDivingGear>()?.SocketKey!=cargoSocket ||
           !Guid.TryParseExact(cargoSocket,"N",out _))return e;
        var cargo=Link is {Shape.IsRestraint:true} && First==a ? Second as Item :
            pendingCargo!=0 ? Entity.FindEntityByID(pendingCargo) as Item : null;
        if(cargo==null || cargo.Submarine!=a.Submarine || cargo.Removed || cargo.ParentInventory!=null ||
           cargo.Prefab.Identifier.Value!=cargoType || cargo.Condition<=0 || Mounted(cargo))return e;
        e.SetAttributeValue("lashid",cargo.ID);
        e.SetAttributeValue("lashitem",cargoType);
        e.SetAttributeValue("lashsocket",cargoSocket);
        return e;
    }
    public override void Load(ContentXElement element,bool usePrefabValues,IdRemap idRemap,bool isItemSwap)
    {
        base.Load(element,usePrefabValues,idRemap,isItemSwap);
        ClearLash();
        if(Kind!=Safety || isItemSwap || FixedPeer.Length!=0 || !(WorkingMetres>=.3f && WorkingMetres<=Limit))return;
        int raw=element.GetAttributeInt("lashid",0);
        string socket=element.GetAttributeString("lashsocket","");
        string prefab=element.GetAttributeString("lashitem","");
        if(raw<=0 || raw>=ushort.MaxValue || prefab.Length==0 || !Guid.TryParseExact(socket,"N",out _))return;
        pendingCargo=idRemap.GetOffsetId(raw);
        cargoType=prefab;cargoSocket=socket;
    }
    private void RestoreLash()
    {
        if(!RopeWorld.Active || Timing.TotalTimeUnpaused<nextRestore)return;
        if(++restoreTries>10){ClearLash();return;}
        nextRestore=Timing.TotalTimeUnpaused+.25;
        if(Item.ParentInventory?.Owner is not Item a || !Mounted(a) || a.Prefab.Identifier!=Anchor ||
            a.GetComponent<ClassicDivingGear>()?.SocketKey!=cargoSocket)return;
        if(Entity.FindEntityByID(pendingCargo) is not Item b || b.Submarine!=a.Submarine ||
            b.Prefab.Identifier.Value!=cargoType || !Valid(b) || Mounted(b))return;
        var end=CableEnd.On(b);
        var pin=TerminalFor(a,Metres(b));
        if(!pin.Sample(out var x) || !end.Sample(out var y))return;
        float gap=Vector2.Distance(x.End.Point,y.End.Point);
        // Do not yank an object back after a move during a transition.
        if(!float.IsFinite(gap) || gap>WorkingMetres+.15f || gap>Limit){ClearLash();return;}
        var restored=RopeWorld.Join(pin,end,Math.Max(gap,WorkingMetres),Spec with {Lashing=true});
        if(restored==null)return;
        Link=restored;restored.Gear=this;First=a;Second=b;
        WorkingMetres=restored.Shape.Length;
        pendingCargo=0;restoreTries=0;
    }

    private float manualSign;
    private double manualUntil, motorUntil, warningUntil;
    internal bool LoadedByHand=>Timing.TotalTimeUnpaused<warningUntil;
    internal void ReelOwns()
    {
        manualUntil=0;
        motorUntil=Timing.TotalTimeUnpaused+.12;
    }
    internal void ByHand(bool payOut,float seconds)
    {
        double now=Timing.TotalTimeUnpaused;
        if(Winder!=null || Link==null || now<motorUntil || !float.IsFinite(seconds))return;
        int sign=payOut?1:-1;
        double until=manualSign==sign ? Math.Max(now,manualUntil) : now;
        manualUntil=Math.Min(now+.55,until+seconds);
        manualSign=sign;
    }
    internal void AdvanceHand(ActiveCable cable,float dt)
    {
        double now=Timing.TotalTimeUnpaused;
        if(cable!=Link || Winder!=null || now>=manualUntil || now<motorUntil)return;
        if(!cable.Shape.TrimSlack(manualSign,Limit,dt)){
            manualUntil=0;
            if(manualSign<0)warningUntil=now+1;
        }
    }
}
