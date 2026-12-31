using System;
using BarotraumaLegacyRestoration.PhysicsFoundation;
using Microsoft.Xna.Framework;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;
using BarotraumaLegacyRestoration.Configuration;

namespace BarotraumaLegacyRestoration.Atmospherics;

internal static class Atmosphere
{
    internal const float Step = .25f;
    private static double clock;
    private static readonly GasMixture Offline = new();
    internal static readonly HashSet<ClassicAirDevice> Devices = new();
    private static readonly HashSet<Submarine> Ships = new();
    private static readonly Dictionary<Hull, Cabin> Rooms = new();
    private static readonly HashSet<Hull> Active = new();
    internal static bool Authority => GameMain.NetworkMember?.IsClient != true;
    internal static bool Gas => LegacyConfig.AtmosphereSetting?.Value ?? true;
    internal static bool Thermal => LegacyConfig.TemperatureSetting?.Value ?? true;
    internal static bool Aerosols => LegacyConfig.SmokeSetting?.Value ?? true;
    internal static bool Pipes => LegacyConfig.PipeSetting?.Value ?? true;

    private sealed class Cabin
    {
        internal readonly GasMixture Air;
        internal float Native;
#if SERVER
        internal byte ReportedSmoke;
        internal byte SmokeSample => (byte)Math.Clamp(Math.Round(Air.Percent(Air.Smoke)*50),0,255);
#endif
        internal Cabin(Hull h)
        {
            Air=GasMixture.Cabin(Space(h),h.OxygenPercentage);
            Native=h.Oxygen;
        }
    }

    private static double Space(Hull h) => Math.Max(Math.Max(1,h.Volume*.01),h.Volume-h.WaterVolume);
    internal static bool WetContact(Item equipment)
    {
        var h=equipment.CurrentHull;
        if(h==null || h.WaterVolume<=1 || h.WaterVolume>=h.Volume) return false;
#if CLIENT
        if(CabinWater.Get(h) is {} tank)
        {
            var up=tank.Surface.Up;
            float radius=.5f*(Math.Abs(up.X)*equipment.Rect.Width+Math.Abs(up.Y)*equipment.Rect.Height);
            return Math.Abs(tank.Depth(equipment.Position))<=radius;
        }
#endif
        if(h.WorldRect.Y-h.WorldSurface<12)return false;
        var r=equipment.WorldRect;
        return h.WorldSurface>=r.Y-r.Height && h.WorldSurface<=r.Y+16;
    }
    internal static bool Controls(Hull h) => Managed(h) && Ships.Contains(h.Submarine);
    internal static bool Managed(Hull? h) => h!=null && Active.Contains(h);
    internal static GasMixture? Get(Hull? h) => h!=null && Managed(h) ? Rooms[h].Air : null;
    internal static void Clear()
    {
        Rooms.Clear();Active.Clear();Ships.Clear();Devices.Clear();PipeNetwork.Clear();clock=0;
#if SERVER
        nextSmoke=0;smokePage=0;
#endif
#if CLIENT
        AirVisuals.Clear(); CabinWater.Clear(); SpatialAir.Clear();
#endif
    }
    internal static void Forget(Hull h)
    {
        Rooms.Remove(h);Active.Remove(h);
#if CLIENT
        AirVisuals.Forget(h); CabinWater.Forget(h); SpatialAir.Forget(h);
#endif
    }
#if CLIENT
    internal static void Trace(Hull h)
    {
        if(Active.Contains(h))return;
        if(!Rooms.ContainsKey(h))Rooms.Add(h,new Cabin(h));
        Active.Add(h);
    }
#endif
    internal static void Load(Hull h,string? data)
    {
        if(string.IsNullOrEmpty(data) || !Authority) return;
        var state=new Cabin(h);
        if(state.Air.Restore(data)) Rooms[h]=state;
    }
    internal static void Save(Hull h,XElement? xml)
    {
        if(xml!=null && Authority && Rooms.TryGetValue(h,out var state))
            xml.SetAttributeValue("classicair1",state.Air.Encode());
    }

    // Consume only the delta already accepted by the native Hull.Oxygen setter.
    internal static void Reconcile(Hull? h, bool breathing=false, bool burning=false)
    {
        if(!Managed(h)) return;
        var state=Rooms[h!];var gas=state.Air;
        double delta=(h!.Oxygen-state.Native)*.21;
        state.Native=h.Oxygen;
        if(delta<0){
            double used=Math.Min(-delta,gas.Oxygen);
            gas.Oxygen-=used;
            if(breathing || burning) {
                double soot=burning && Aerosols ? used*.20 : 0;
                gas.Smoke+=soot;gas.Carbon+=used-soot;
            }
        } else gas.Oxygen+=delta;
    }

    internal static void Warm(Hull? h,double energy)
    {
        var air=Get(h);
        if(air!=null && Thermal && double.IsFinite(energy))
            air.Celsius=Math.Clamp(air.Celsius+energy/Math.Max(100,air.Total),-60,450);
    }

    internal static void Tick(float dt)
    {
        if(!Authority || !float.IsFinite(dt) || dt<=0) return;
#if CLIENT
        CabinWater.Tick(dt);
#endif
        clock+=Math.Min(dt,1);
        if(clock+1e-8<Step) return;
        clock-=Step;
        if(clock>Step) clock=Step;
        Ships.Clear();
        foreach(var device in Devices)
            if(device.Mounted && device.Item.CurrentHull?.Submarine is {} s) Ships.Add(s);
        bool activeShips=Ships.Count!=0;
#if CLIENT
        if(!SpatialAir.Enabled) SpatialAir.Clear();
        activeShips |= SpatialAir.HasPassive;
#endif
        if(!activeShips || !(Gas || Thermal || Aerosols || Pipes)) {
            Active.Clear();
            foreach(var device in Devices) device.Publish(Offline);
            return;
        }
        foreach(var h in Hull.HullList){
            bool onboard=h.Submarine!=null && Ships.Contains(h.Submarine);
#if CLIENT
            onboard |= SpatialAir.Tracing(h.Submarine);
#endif
            if(!onboard){Active.Remove(h);continue;}
            if(!Rooms.TryGetValue(h,out var state)) Rooms[h]=state=new Cabin(h);
            Active.Add(h);
            Reconcile(h);
            var air=state.Air;air.Volume=Space(h);
            if(Thermal){
                double wet=Math.Clamp(h.WaterPercentage*.01,0,1);
                // Compartment structure and ocean are explicit heat reservoirs.
                air.Celsius+=(20-air.Celsius)*.001*Step+(-2-air.Celsius)*wet*.035*Step;
            }
        }
        foreach(var gap in Gap.GapList){
            if(gap.Open<=0 || gap.linkedTo.Count!=2 || gap.linkedTo[0] is not Hull h ||
                gap.linkedTo[1] is not Hull other || !Managed(h) || !Managed(other)) continue;
            var a=Rooms[h].Air;var b=Rooms[other].Air;
            float top=gap.WorldRect.Y;

            double open=gap.Open*Math.Clamp((top-Math.Max(h.WorldSurface,other.WorldSurface))/Math.Max(1,gap.Rect.Height),0,1);
#if CLIENT
            if(CabinWater.Enabled && h.Submarine==other.Submarine && h.Submarine==gap.Submarine)
                open=gap.Open*SpatialAir.OpenFraction(gap,h,other);
            double before=a.Smoke;
#endif
            if(open<=0)continue;
            GasMixture.Exchange(a,b,open*Math.Min(30000,Math.Min(a.Volume,b.Volume)*.8)*Step);
#if CLIENT
            SpatialAir.Opening(gap,h,other,(float)open);
            if(SpatialAir.Enabled && a.Smoke+b.Smoke>0 && h.Submarine==other.Submarine)
            {
                float flux=(float)(a.Smoke-before);
                var axis=h.Position-other.Position;
                if(axis.LengthSquared()>0)axis=Vector2.Normalize(axis)*Math.Clamp(flux*3,-70,70);
                SpatialAir.Port(h,gap.Position,flux,axis);
                SpatialAir.Port(other,gap.Position,-flux,axis);
            }
#endif
        }
        foreach(var device in Devices) if(device.Mounted && Managed(device.Item.CurrentHull)) device.Operate(Rooms[device.Item.CurrentHull].Air,Step);
        if(Pipes) PipeNetwork.Tick(Step);
        foreach(var h in Active){
            var state=Rooms[h];var air=state.Air;
#if CLIENT
            SpatialAir.Step(h,air);
#endif
            if(Gas && Controls(h)) h.OxygenPercentage=(float)Math.Clamp(air.Percent(air.Oxygen)/.21*Math.Min(1,air.Pressure/101.325),0,100);
            state.Native=h.Oxygen;
        }
#if SERVER
        PrepareSmoke();
#endif
        foreach(var device in Devices) device.Publish(Get(device.Item.CurrentHull) ?? Offline);
    }
#if SERVER
    private static double nextSmoke;
    private static int smokePage;
    private static void PrepareSmoke()
    {
        if(GameMain.Server==null || Timing.TotalTimeUnpaused<nextSmoke)return;
        nextSmoke=Timing.TotalTimeUnpaused+1;
        foreach(var sub in Ships){
            var relay=Devices.FirstOrDefault(d=>d.Item.Submarine==sub && d.Mounted);
            if(relay==null) continue;
            bool had=relay.smokePacket.Count>0;
            relay.smokePacket.Clear();
            if(Aerosols){
                // Send a final zero for cleared rooms; quiet ships need no atmosphere heartbeat.
                var samples=Active.Where(h=>h.Submarine==sub && (Rooms[h].SmokeSample!=0 || Rooms[h].ReportedSmoke!=0)).ToArray();
                for(int i=0;i<Math.Min(64,samples.Length);i++){
                    var h=samples[(i+(int)((long)smokePage*64%samples.Length))%samples.Length];var state=Rooms[h];
                    state.ReportedSmoke=state.SmokeSample;
                    relay.smokePacket.Add((h.ID,state.ReportedSmoke));
                }
            }
            relay.hasSmokeUpdate=had || relay.smokePacket.Count>0;
        }
        smokePage=(smokePage+1)%100000;
    }
#endif
}

[HarmonyPatch(typeof(MapEntity),nameof(MapEntity.UpdateAll))]
internal static class AirUpdatePatch
{
    private static void Postfix(float deltaTime) => Atmosphere.Tick(deltaTime);
}
[HarmonyPatch(typeof(Gap),"UpdateOxygen")]
internal static class AirGapPatch
{
    private static bool Prefix(Hull hull1,Hull hull2) =>
        !Atmosphere.Gas || !Atmosphere.Controls(hull1) || !Atmosphere.Controls(hull2);
}
[HarmonyPatch(typeof(Character),"UpdateOxygen")]
internal static class AirBreathPatch
{
    private static void Prefix(Character __instance,out (Hull? Cabin,float Before) __state)
    {
        var cabin=__instance.AnimController?.CurrentHull;
        Atmosphere.Reconcile(cabin);
        __state=(cabin,cabin?.Oxygen??0);
    }
    private static void Postfix(Character __instance,(Hull? Cabin,float Before) __state)
    {
#if CLIENT
        // Only scale real native breaths, before the single composition reconciliation.
        if(__state.Cabin is {} room && room.Oxygen<__state.Before){
            float extra=PhysicsFoundation.Exertion.OxygenFactor(__instance)-1;
            if(extra>0)room.Oxygen=Math.Max(0,room.Oxygen-(__state.Before-room.Oxygen)*extra);
        }
#endif
        Atmosphere.Reconcile(__state.Cabin,breathing:true);
    }
}
[HarmonyPatch(typeof(FireSource),"ReduceOxygen")]
internal static class AirFirePatch
{
    private static void Prefix(FireSource __instance)
    {
#if CLIENT
        SpatialAir.Ignite(__instance.Hull);
#endif
        Atmosphere.Reconcile(__instance.Hull);
    }
    private static void Postfix(FireSource __instance,float deltaTime)
    {
#if CLIENT
        double before=Atmosphere.Get(__instance.Hull)?.Smoke??0;
#endif
        Atmosphere.Reconcile(__instance.Hull,burning:true);
#if CLIENT
        SpatialAir.Burn(__instance,(Atmosphere.Get(__instance.Hull)?.Smoke??0)-before);
#endif
        Atmosphere.Warm(__instance.Hull,Math.Max(0,__instance.Size.X)*deltaTime*135);
    }
}
[HarmonyPatch(typeof(Reactor),nameof(Reactor.Update))]
internal static class ReactorWasteHeat
{
    private static void Postfix(Reactor __instance,float deltaTime) =>
        Atmosphere.Warm(__instance.Item.CurrentHull,Math.Clamp(__instance.FissionRate,0,100)*deltaTime*18);
}
[HarmonyPatch(typeof(Hull),nameof(Hull.Save))]
internal static class AirHullSave
{
    private static void Postfix(Hull __instance,XElement? __result)=>Atmosphere.Save(__instance,__result);
}
[HarmonyPatch(typeof(Hull),nameof(Hull.Load))]
internal static class AirHullLoad
{
    private static void Postfix(Hull __result,ContentXElement element)
    {
        if(__result!=null) Atmosphere.Load(__result,element.GetAttributeString("classicair1",""));
    }
}
[HarmonyPatch]
internal static class AirHullRemove
{
    private static IEnumerable<System.Reflection.MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(Hull),nameof(Hull.Remove));
        yield return AccessTools.Method(typeof(Hull),nameof(Hull.ShallowRemove));
    }
    private static void Prefix(Hull __instance)=>Atmosphere.Forget(__instance);
}
[HarmonyPatch(typeof(HumanAIController),"CalculateHullSafety",typeof(Hull),typeof(IEnumerable<Hull>),typeof(Character),typeof(bool),typeof(bool),typeof(bool),typeof(bool),typeof(bool))]
internal static class AirSafety
{
    private static void Postfix(Hull hull,Character character,ref float __result)
    {
        if(character==null || !character.NeedsAir || Atmosphere.Get(hull) is not {} air) return;
        if((Atmosphere.Aerosols && air.Percent(air.Smoke)>2) || (Atmosphere.Gas && air.Percent(air.Carbon)>7)) __result=Math.Min(__result,25);
    }
}
