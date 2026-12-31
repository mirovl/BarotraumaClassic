using System;
using System.Linq;
using System.Globalization;
using Barotrauma;
using Barotrauma.Items.Components;
using BarotraumaLegacyRestoration.Atmospherics;
using BarotraumaLegacyRestoration.Engineering;
using FarseerPhysics;
using Microsoft.Xna.Framework;

namespace BarotraumaLegacyRestoration.PhysicsFoundation.Ropes;

// The physical handheld item owns exactly one line. No item copies on attach or recovery.
public sealed partial class ClassicDivingGear : ItemComponent
{
    internal const string Station="classicdivestation", Anchor="classicdiveanchor",
        Safety="classicsafetytether", Hose="classicoxygenhose", Utility="classicutilityline", Reel="classicdivereel";
    internal const string Tow="classictowline", Eye="classictoweye", Bag="classicliftbag", IndustrialBag="classicheavyliftbag";
    internal bool IsBag=>Kind is Bag or IndustrialBag;
    internal string Kind => Item.Prefab.Identifier.Value;
    internal bool Air => Kind is Hose or Utility;
    internal float Limit => Kind switch { Tow=>40,Hose=>18, Utility=>24, _=>16 };
    internal LineSpec Spec => Kind switch {
        Tow => new(72000,80000,22000,2),
        Hose => new(1050,2900,100,1.4f),
        Utility => new(2600,5300,185,1.25f),
        _ => new(1750,4200,155,1.75f)
    };
    internal ActiveCable? Link;
    internal ClassicWinch? Winder;
    internal Character? Wearer=>Second as Character;
    internal bool ToolActive=>Timing.TotalTimeUnpaused<until && consumer!=null;
    internal Entity? First, Second;
    internal Character? Carrier;
    internal Item? Suit;
    internal bool Supplied;
#if CLIENT
    private double lastUse=-5;
#endif
    private double nextRestore;
    private int restoreTries;
    private float toolDemand;
    private double until;
    internal float Kilowatts => Kind==Utility && Link!=null && Wearer!=null ?
        (Wearer.HeldItems.Contains(Item)?12:0)+(ToolActive?toolDemand:0) : 0;
    internal ClassicAirDevice? Source => Air ? (Winder!=null ? Winder.SupplyStation : (First as Item)?.GetComponent<ClassicAirDevice>()) : null;

    // Persistent links live in the receiving anchor. Never resolve a previous crew ID after loading.
    [Serialize("",IsPropertySaveable.Yes)] public string SocketKey {get;set;}="";
    [Serialize("",IsPropertySaveable.Yes)] public string FixedPeer {get;set;}="";
    [Serialize(0f,IsPropertySaveable.Yes)] public float WorkingMetres {get;set;}
    public ClassicDivingGear(Item item,ContentXElement element):base(item,element)
    {
        IsActive=Kind is not (Anchor or Eye);
    }
    internal static bool Mounted(Item it) => !it.Removed && it.Condition>0 && it.ParentInventory==null &&
        it.Submarine!=null && it.GetComponent<ClassicMount>()?.Attached==true;
    internal static ClassicDivingGear? Attached(Character c)
    {
        var lines=RopeWorld.Lines;
        for(int i=0;i<lines.Count;i++)
            if(lines[i].Gear is {} g && (g.First==c || g.Second==c)) return g;
        return null;
    }
    private static bool Valid(Entity? e) => e switch {
        Character c=> !c.Removed && !c.IsDead,
        Item i=> !i.Removed && i.Condition>0 && i.ParentInventory==null &&
            (Mounted(i) || (i.body?.Enabled==true && i.GetComponent<Holdable>()?.Attached!=true)),
        _=>false
    };
    internal bool ValidLink(ActiveCable cable)
    {
        if(Link!=cable || Item.Removed || Item.Condition<=0 || !Valid(First) || !Valid(Second))return false;
        if(cable.A.Kind==Attachment.Vessel && (First is not Item a || !Mounted(a) || a.Submarine!=cable.A.Owner))return false;
        if(cable.B.Kind==Attachment.Vessel && (Second is not Item b || !Mounted(b) || b.Submarine!=cable.B.Owner))return false;
        if(Kind==Tow && !TowEligible(First,Second))return false;
        if(Carrier!=null)
        {
            if(Item.ParentInventory!=Carrier.Inventory || Carrier.Removed || Carrier.IsDead)return false;
            if(Air && (Suit==null || Suit.Removed || Wearer?.HasEquippedItem(Suit,InvSlotType.OuterClothes)!=true)) return false;
        }
        else if(Kind==Safety && First is Item {Submarine:{} parent} fixedEnd && Second is Item payload && !Mounted(payload)){
            if(payload.Submarine!=parent || Item.ParentInventory!=fixedEnd.OwnInventory)return false;
        }
        else if(Second is not Item socket || Item.ParentInventory!=socket.OwnInventory)return false;
        return true;
    }

    internal static Vector2 Metres(Item it) => ConvertUnits.ToSimUnits(it.Submarine is {} s ?
        CableEnd.Frame(s).WorldPoint(it.Position):it.WorldPosition);

    private static CableEnd TerminalFor(Entity e,Vector2 from)
    {
        if(e is Character c)return CableEnd.On(c);
        var it=(Item)e;
        if(!Mounted(it))return CableEnd.On(it);
        var pos=Metres(it);
        // An external fitting may be centred inside the shell fixture. Clip at the exposed face.
        if(it.CurrentHull==null || it.Prefab.Identifier==Eye || it.Prefab.Identifier==ClassicWinch.Tow)
        {
            var water=new CableWater();
            water.SetFrame(it.Submarine);
            if(water.Trace(from,pos,out var face,out var normal) && Vector2.DistanceSquared(face,pos)<(it.Prefab.Identifier==ClassicWinch.Tow?1.1f:.42f))
                pos=face+normal*.065f;
        }
        return CableEnd.On(it.Submarine,pos);
    }

    internal void ForgetCable(LineStop reason=LineStop.Released)
    {
        if(Winder?.Line==this)Winder.Unbind(reason);
        Winder=null;
        if(!Item.Removed && Item.GetComponent<LightComponent>() is {} lamp)lamp.IsOn=false;
        manualUntil=0;
        Link=null; Carrier=null; First=Second=Suit=null; Supplied=false; consumer=null; until=0; toolDemand=0;
    }
    internal void Stopped(LineStop reason)
    {
        bool snap=reason==LineStop.Overload;
        if(!Item.Removed && (snap || reason==LineStop.Obstruction))
            Item.Condition=Math.Max(0,Item.Condition-Item.MaxCondition*(snap?.55f:.12f));
        Notice(snap?"snap":reason==LineStop.Obstruction?"pinch":"off");
        FixedPeer="";ClearLash();
        ForgetCable(reason);
    }
    internal void Release()
    {
        if(Link!=null)RopeWorld.Detach(Link);
        FixedPeer="";ClearLash();
        ForgetCable();
    }
    private void RemoveLine()
    {
        UnclipBag();
        if(Link!=null)RopeWorld.Detach(Link);
        ForgetCable();
    }
    protected override void RemoveComponentSpecific(){RemoveLine();base.RemoveComponentSpecific();}
    protected override void ShallowRemoveComponentSpecific(){RemoveLine();base.ShallowRemoveComponentSpecific();}
    public override void UpdateBroken(float deltaTime,Camera cam)
    {
        if(IsBag){GasUnits=0;UnclipBag();}
        if(Link!=null)Release();
    }
    private static string Key(Item socket)
    {
        var g=socket.GetComponent<ClassicDivingGear>();
        if(!Guid.TryParseExact(g.SocketKey,"N",out _)) g.SocketKey=Guid.NewGuid().ToString("N");
        return g.SocketKey;
    }
    private void RestoreFixed()
    {
        if(Kind!=Safety || FixedPeer.Length==0 || !RopeWorld.Active ||
            !GameMain.GameSession.IsRunning || Timing.TotalTimeUnpaused<nextRestore)return;
        nextRestore=Timing.TotalTimeUnpaused+.75;
        if(Item.ParentInventory?.Owner is not Item b || b.Prefab.Identifier!=Anchor || !Mounted(b))
        {if(++restoreTries>5) FixedPeer="";return;}
        Item? a=null;
        foreach(var x in Item.ItemList)
            if(x!=b && x.Submarine==b.Submarine && x.Prefab.Identifier==Anchor && Mounted(x) &&
                x.GetComponent<ClassicDivingGear>().SocketKey==FixedPeer)
            {
                if(a!=null){FixedPeer="";return;}
                a=x;
            }
        if(a!=null && WorkingMetres>=Cable.Min && WorkingMetres<=Limit)
        {
            Link=RopeWorld.Join(TerminalFor(a,Metres(b)),TerminalFor(b,Metres(a)),WorkingMetres,Spec);
            if(Link!=null){First=a;Second=b;Link.Gear=this;restoreTries=0;return;}
        }
        if(++restoreTries>5)FixedPeer="";
    }
    public override void Update(float deltaTime,Camera cam)
    {
        if(IsBag){UpdateBag(deltaTime);return;}
        if(Link==null){if(pendingCargo!=0)RestoreLash();else if(FixedPeer.Length>0)RestoreFixed();return;}
        if(!RopeWorld.Active || !ValidLink(Link)){Release();return;}
        WorkingMetres=Link.Shape.Length;
        if(Kind==Utility && Item.GetComponent<LightComponent>() is {} lamp)
            lamp.IsOn=Source?.Running==true && Wearer!=null && Wearer.HeldItems.Contains(Item);
        if(Link.Shape.Tension>Spec.Strength*.7f)
            Item.Condition=Math.Max(0,Item.Condition-.35f*deltaTime);
    }

    // One compatible held consumer reserves a bounded, short-lived load on the actual grid.
    private Item? consumer;
    public static bool RequestPower(Character user,Item device,float kilowatts)
    {
        if(!RopeWorld.Active || !(kilowatts>0 && kilowatts<=48) || user==null || device==null ||
            device.Removed || device.Condition<=0 || !user.HeldItems.Contains(device) ||
            Attached(user) is not {Kind:Utility, Source.Running:true} g || g.Wearer!=user ||
            g.Link==null || !g.ValidLink(g.Link))return false;
        double now=Timing.TotalTimeUnpaused;
        if(g.until>now && g.consumer!=device)return false;
        g.consumer=device;g.toolDemand=kilowatts;g.until=now+.2;
        return true;
    }

    partial void Notice(string key);
}
