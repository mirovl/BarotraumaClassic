using System;
using System.Linq;
using System.Globalization;
using Barotrauma;
using Barotrauma.Items.Components;
using BarotraumaLegacyRestoration.PhysicsFoundation.Ropes;
using HarmonyLib;

namespace BarotraumaLegacyRestoration.Atmospherics;

public sealed partial class ClassicAirDevice
{
    internal bool IsSupport => Kind==ClassicDivingGear.Station;
    private double nextTelemetry;
    private (int count,int breathing,float load,float tension) Output()
    {
        int count=0,breathing=0;
        float kw=0,tension=0;
        foreach(var link in RopeWorld.Lines)
            if(link.Gear is {} g && g.Source==this)
            {
                count++;
                if(g.Supplied)breathing++;
                kw+=g.Kilowatts;
                tension=Math.Max(tension,link.Applied);
            }
        return(count,breathing,kw,tension);
    }
    internal int DiverCount=>Output().count;
    private Item? Bottle => Item.OwnInventory?.AllItems.FirstOrDefault(x=>!x.Removed && !x.IsInRemoveQueue &&
        x.Prefab.Identifier=="oxygentank" && x.Condition>0);
    private bool CleanPipe => Atmosphere.Pipes && Atmosphere.Managed(Item.CurrentHull) &&
        Chamber.Percent(Chamber.Oxygen)>=16 && Chamber.Percent(Chamber.Carbon)<3 &&
        Chamber.Percent(Chamber.Smoke)<.5 && Chamber.Pressure>=40;
    internal float TransferToBag(float units)
    {
        if(!Running || !IsSupport || !RopeWorld.Active || !(units>0 && units<=5))return 0;
        double amount=Hull.OxygenConsumptionSpeed*.21*units/.3;
        if(CleanPipe && amount>0 && Chamber.Oxygen>=amount){Chamber.Oxygen-=amount;return units;}
        if(Bottle is not {} tank || tank.Condition<units)return 0;
        float before=tank.Condition;tank.Condition-=units;
        return Math.Clamp(before-tank.Condition,0,units);
    }
    internal bool Supply(float dt,float demand=1)
    {
        if(!IsSupport || !Running || !RopeWorld.Active || !(dt>0 && dt<=.25f))return false;
        // Pure oxygen drawn from the pipe as standard volume. Never withdraw both supplies.
        double dose=Hull.OxygenConsumptionSpeed*.21*dt*demand;
        if(CleanPipe && Chamber.Oxygen>=dose){Chamber.Oxygen-=dose;return true;}
        float cost=.3f*dt*demand;
        if(Bottle is not {} bottle || bottle.Condition<cost)return false;
        float before=bottle.Condition;
        bottle.Condition-=cost;
        return bottle.Condition<before;
    }
    private void PublishDiver()
    {
        double now=Timing.TotalTimeUnpaused;
        if(now<nextTelemetry || !Mounted || !RopeWorld.Active)return;
        nextTelemetry=now+.25;
        var s=Output();
        void Send(string key,float n)=>Item.SendSignal(n.ToString("0.#",CultureInfo.InvariantCulture),key);
        Send("divers_out",s.count);
        Send("supply_out",Running?s.breathing:0);
        Send("oxygen_out",Running && (CleanPipe || Bottle!=null)?1:0);
        Send("load_out",Running?PowerConsumption+s.load:0);
        Send("tension_out",s.tension);
        Send("alarm_out",s.count>0 && (!Running || s.breathing<s.count)?1:0);
    }
#if CLIENT
    internal string SupplyIssue(Item? suit)
    {
        string L(string k)=>ClassicDivingGear.Label(k);
        if(Item.Condition<=0 || suit?.Condition<=0)return L("damaged");
        if(!Drive)return L("switchoff");
        if(!HasPower)return L("nopower");
        if(suit?.OwnInventory?.AllItems.Any(x=>x.Prefab.Identifier!="oxygentank")==true)return L("wrongbottle");
        if(!CleanPipe && Bottle==null)return L(Chamber.Pressure>=40?"dirty":"empty");
        return L("reserve");
    }
    private string DiverPanel()
    {
        var s=Output();
        var bottle=Bottle;
        string tank=bottle==null?"—":$"{bottle.ConditionPercentage:0}%";
        string feed=CleanPipe?ClassicDivingGear.Label("pipe"):tank;
        string status=Running?$"{PowerConsumption+s.load:0} kW":ClassicDivingGear.Label("nopower");
        string text=$"{status}    O₂ {feed}    {s.count}/2";
        foreach(var link in RopeWorld.Lines)
            if(link.Gear is {} g && g.Source==this)
                text+=$"\n{g.Wearer?.Name}   {(Running && g.Supplied?"O₂ +":"O₂ −")}   {link.Applied:0} N";
        return text;
    }
#endif
}

#if CLIENT
// One debit per actual update of the equipped suit. Vanilla still owns all other
// wearable effects and the main Character.UpdateOxygen path.
[HarmonyPatch(typeof(Item),nameof(Item.Update),typeof(float),typeof(Camera))]
internal static class SuitSupply
{
    private static void Prefix(Item __instance,float __0)
    {
        if(RopeWorld.Lines.Count==0 || __instance.ParentInventory?.Owner is not Character c ||
           ClassicDivingGear.Attached(c) is not {} g || g.Suit!=__instance)return;
        g.Supplied=false;
        if(!__instance.IsActive || __instance.IsDisabled || __instance.IsInRemoveQueue ||
            __instance.Condition<=0 || !c.NeedsAir || !RopeWorld.Active || g.Link==null ||
            !g.ValidLink(g.Link) || __instance.GetComponent<Wearable>()?.IsActive!=true)return;
        // Don't suppress nonstandard consumables or their adverse effects.
        if(__instance.OwnInventory?.AllItems.Any(x=>x.Prefab.Identifier!="oxygentank")==true)return;
        if(g.Source?.Supply(__0,PhysicsFoundation.Exertion.OxygenFactor(c))!=true)return;
        g.Supplied=true;
        c.OxygenAvailable+=1000*__0;
        c.UseHullOxygen=false;
    }
}

// Bypass only the normal oxygen bottle in this suit during a paid breath.
// Unrelated containers and other status effects remain native.
[HarmonyPatch(typeof(ItemContainer),"ShouldApplyEffects")]
internal static class ReserveBottle
{
    private static bool Prefix(ItemContainer __instance,ref bool __result)
    {
        if(RopeWorld.Lines.Count==0 || __instance.Item.ParentInventory?.Owner is not Character c ||
            ClassicDivingGear.Attached(c) is not {Supplied:true} g || g.Suit!=__instance.Item)return true;
        __result=false;
        return false;
    }
}
#endif
