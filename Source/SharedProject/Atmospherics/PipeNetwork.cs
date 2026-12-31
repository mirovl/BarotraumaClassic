using System;
using System.Collections.Generic;
using System.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;

namespace BarotraumaLegacyRestoration.Atmospherics;

// Native Wire owns the route nodes, item identity, editor, save and network events.
internal static class PipeNetwork
{
    internal static bool IsPipe(Wire w) => w.Item.Prefab.Identifier=="classicairpipe";
    internal static bool IsPort(Connection? c) => c?.Name is "pipe_in" or "pipe_out" or "pipe_branch" &&
        c.Item.GetComponent<ClassicAirDevice>()!=null;
    private readonly record struct Edge(Wire Pipe, ClassicAirDevice A,string PortA,ClassicAirDevice B,string PortB);
    private static readonly List<Edge> Edges=new();
    private static bool dirty=true;
    internal static void Invalidate() {dirty=true;Edges.Clear();}
    internal static void Clear()=>Invalidate();

    private static void Build()
    {
        Edges.Clear();
        var seen=new HashSet<Wire>();
        foreach(var a in Atmosphere.Devices){
            if(a.Item.Connections==null) continue;
            foreach(var c in a.Item.Connections){
                if(!IsPort(c)) continue;
                foreach(var w in c.Wires){
                    if(!IsPipe(w) || !seen.Add(w)) continue;
                    var other=w.OtherConnection(c);
                    if(!IsPort(other) || other!.Item==a.Item) continue;
                    Edges.Add(new Edge(w,a,c.Name,other.Item.GetComponent<ClassicAirDevice>(),other.Name));
                }
            }
        }
        // Identical edge order across a save/load when item IDs remain the same.
        Edges.Sort((a,b)=>a.Pipe.Item.ID.CompareTo(b.Pipe.Item.ID));
        dirty=false;
    }

    internal static void Tick(float dt)
    {
        if(dirty) Build();
        foreach(var e in Edges){
            var a=e.A;var b=e.B;
            if(e.Pipe.Item.Removed || !a.Mounted || !b.Mounted || a.Item.Submarine!=b.Item.Submarine ||
                !Atmosphere.Managed(a.Item.CurrentHull) || !Atmosphere.Managed(b.Item.CurrentHull)) continue;
            double capacity=1800*dt*Math.Min(a.Conductance,b.Conductance);
            double integrity=e.Pipe.Item.ConditionPercentage*.01;
            if(capacity<=0) continue;
            if(integrity<.70 && Atmosphere.Get(a.Item.CurrentHull) is {} room)
            {
                var mixture=a.Chamber;
                double contamination=mixture.Percent(mixture.Smoke);
                double temperature=mixture.Celsius;
                double beforeLeak=room.Smoke;
                double escaped=mixture.MoveTo(room,Math.Min(mixture.Total*.08,capacity*(.70-integrity)));
                if(escaped>1 && Atmosphere.Aerosols){
                    byte visible=contamination>=.15 ? (byte)1 :
                        temperature>=90 && Atmosphere.Thermal && Atmosphere.WetContact(a.Item) ? (byte)2 : (byte)0;
#if CLIENT
                    if(SpatialAir.Enabled)
                    {
                        var jet=Microsoft.Xna.Framework.Vector2.UnitX*(a.Item.FlippedX?-1:1)*(float)Math.Min(90,escaped);
                        SpatialAir.Port(a.Item.CurrentHull,a.Item.Position,room.Smoke-beforeLeak,jet);
                        if(visible==2)SpatialAir.Steam(a.Item.CurrentHull,a.Item.Position);
                    }
#endif
                    if(visible!=0) a.NoteLeak(visible);
                }
            }
            capacity*=integrity;
            if(capacity<=0) continue;
            if(a.IsPump || b.IsPump){
                bool forward=(!a.IsPump || e.PortA=="pipe_out") && (!b.IsPump || e.PortB=="pipe_in");
                bool reverse=(!b.IsPump || e.PortB=="pipe_out") && (!a.IsPump || e.PortA=="pipe_in");
                if(!forward && !reverse) continue;
                var src=forward?a:b;var dst=forward?b:a;
                // The pump stalls against a two-atmosphere back pressure.
                double amount=src.Chamber.MoveTo(dst.Chamber,capacity*Math.Clamp(1-(dst.Chamber.Pressure-src.Chamber.Pressure)/205,0,1));
                src.Flow+=amount/dt;dst.Flow+=amount/dt;
            }else{
                double before=a.Chamber.Total;
                GasMixture.Exchange(a.Chamber,b.Chamber,capacity);
                double net=Math.Abs(before-a.Chamber.Total)/dt;
                a.Flow+=net;b.Flow+=net;
            }
        }
    }
}

[HarmonyPatch(typeof(Wire),nameof(Wire.Connect))]
internal static class GasPortConnection
{
    private static bool Prefix(Wire __instance,Connection newConnection)
    {
        if(newConnection==null) return true;
        return PipeNetwork.IsPipe(__instance)==PipeNetwork.IsPort(newConnection);
    }
}

[HarmonyPatch(typeof(Connection),nameof(Connection.SetRecipientsDirty))]
internal static class PipeTopologyChanged
{
    private static void Postfix(Connection __instance)
    {
        if(__instance.Name is "pipe_in" or "pipe_out" or "pipe_branch") PipeNetwork.Invalidate();
    }
}

[HarmonyPatch(typeof(Wire),nameof(Wire.SetConnectedDirty))]
internal static class PipeRouteChanged
{
    private static void Postfix(Wire __instance)
    {
        if(PipeNetwork.IsPipe(__instance)) PipeNetwork.Invalidate();
    }
}
