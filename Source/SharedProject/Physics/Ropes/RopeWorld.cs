using System;
using System.Collections.Generic;
using System.Globalization;
using Barotrauma;
using Barotrauma.Plugins;
using BarotraumaLegacyRestoration.Core;
using BarotraumaLegacyRestoration.Configuration;
using FarseerPhysics;
using FarseerPhysics.Dynamics;
using Microsoft.Xna.Framework;
using HarmonyLib;

namespace BarotraumaLegacyRestoration.PhysicsFoundation.Ropes;

internal sealed class ActiveCable
{
    internal ClassicDivingGear? Gear;
    internal readonly Cable Shape;
    internal readonly CableEnd A;
    internal CableEnd B { get; private set; }
    internal readonly CableWater Water;
    internal float Applied {get; private set;}
    internal ActiveCable(CableEnd a, CableEnd b,Cable line,CableWater field)
    {
        A=a; B=b; Shape=line; Water=field;
    }
    internal bool Secure(Submarine host)
    {
        if (B.Owner is not Character c || c.Submarine!=host || !B.Sample(out var current)) return false;
        B=CableEnd.On(host,current.End.Point);
        return true;
    }
    internal void Drop() => B=CableEnd.Loose(Shape[Shape.Segments]);

    private static readonly Dictionary<Submarine,float> spent=new();
    private Binding left,right;
    private static float Scale(CableEnd end, Binding binding) =>
        end.Owner is Submarine s ? Math.Min(1,binding.Body!.Mass*2.8f/Math.Max(.0001f,spent.GetValueOrDefault(s))) : 1;
    internal void CommitTow(){
        if(Applied<=0 || Gear?.Kind!=ClassicDivingGear.Tow || B.Owner is Character)return;
        // Common derating only after all demands are known. Maintain their ratio
        // and apply the same attenuation at both ends, independent of list order.
        Applied*=Math.Min(Scale(A,left),Scale(B,right));
        float scale=Applied/Shape.Tension;
        left.Pull(Shape.ForceA*scale);right.Pull(Shape.ForceB*scale);
    }
    internal static void ResetLoads()=>spent.Clear();
    private static float TowLimit(CableEnd end,Binding binding)=>end.Owner is Submarine s?
        Math.Max(0,Math.Min(72000,binding.Body!.Mass*2.8f)):binding.Capacity;
    private static void Reserve(CableEnd end,float force){
        if(end.Owner is Submarine s)spent[s]=spent.GetValueOrDefault(s)+force;
    }

    // A bot pushing against a short line may never reach 220 N because its
    // body has a much lower force cap. Detect a persistent opposed walk as well.
    private bool AppliedByMotor(Character actor,Binding end)
    {
        if(end.Interior==null || Shape.Tension<22 || !actor.AnimController.OnGround || actor.AnimController.IsClimbing ||
           Math.Abs(actor.AnimController.Collider.LinearVelocity.X)>.28f)return false;
        var local=CableEnd.Frame(end.Interior).InteriorVector(Shape.ForceB);
        float input=actor.AnimController.TargetMovement.X;
        return Math.Abs(input)>.45f && local.X*input< -10;
    }
    private float botStrain;
    internal bool Step(float dt)
    {
        Applied=0;
        if (Gear!=null && !Gear.ValidLink(this)) Shape.Release(LineStop.LostEnd);
        if (Shape.Stop!=LineStop.None) return false;
        if (!A.Sample(out var a) || !B.Sample(out var b))
        { Shape.Release(LineStop.LostEnd); return false; }
        Water.Frames(A.Owner as Submarine??a.Interior,B.Owner as Submarine??b.Interior);
        bool towing=Gear?.Kind==ClassicDivingGear.Tow && B.Owner is not Character;
        if(towing){
            if(A.Owner is Submarine tug)HullRoll.TakeTow(tug);
            if(B.Owner is Submarine tow)HullRoll.TakeTow(tow);
        }
        float start=Shape.Length;
        var drive=Gear?.Winder;
        bool belay=Gear?.Kind==ClassicDivingGear.Safety && Gear.First is Item {Submarine:{} parent} && b.Interior==parent;
        var subject=drive==null && !belay ? null : Gear?.Second as Character;
        bool limp=subject!=null && (subject.IsUnconscious || subject.IsRagdolled);
        float mass=0;
        if(limp)
            foreach(var limb in subject!.AnimController.Limbs)
                if(limb?.body?.FarseerBody is {Enabled:true,BodyType:BodyType.Dynamic} part && !limb.IsSevered)
                    mass+=part.Mass;
        float cap=mass>0?Math.Min(20000,mass*(belay?16:9)):b.Capacity;
        // An internal lashing can arrest a short swing. Do not apply this
        // acceleration allowance to a person, a winch, or a tow between vessels.
        if(belay && Shape.IsRestraint && B.Owner is Item && b.Body is {} cargoBody)
            cap=Math.Min(20000,LineSpec.RestraintLimit*cargoBody.Mass);
        if(subject is {IsBot:true,IsUnconscious:false} && drive==null && belay && Gear!=null &&
           (Shape.Tension>220 || AppliedByMotor(subject,b))){
            // A conscious bot held against its chosen route can let go. Rescue and air feeds stay intact.
            botStrain+=dt;
            if(botStrain>2.5f && subject.Submarine!=null && subject.AnimController.OnGround && !subject.AnimController.InWater &&
               Math.Abs(MathF.Sin(subject.Submarine!.PhysicsBody.Rotation))<.55f){
                Shape.Release(LineStop.Released);return false;
            }
        }else botStrain=0;
        if(belay && Gear?.First is Item fitting){
            float wear=Math.Min(fitting.ConditionPercentage,Gear.Item.ConditionPercentage);
            float strength=Gear.Spec.Strength*Math.Clamp(wear*.018f,.2f,1f);
            if(wear<55 && Shape.Tension>strength){Shape.Release(LineStop.Overload);return false;}
            cap=Math.Min(strength,cap);
        }
        float capacityA=a.Capacity;
        if(towing){
            capacityA=TowLimit(A,a); cap=TowLimit(B,b);
            float strength=Gear!.FittingLimit;
            cap=Math.Min(cap,strength);
            if(Shape.Tension>strength && strength<Gear.Spec.Strength){Shape.Release(LineStop.Overload);return false;}
        }
        if(drive==null)Gear?.AdvanceHand(this,dt);
        drive?.Before(this,a,b,dt,Math.Min(capacityA,cap));
        Shape.Step(dt,a.End,b.End,Water);
        drive?.Drive.Observe(start,Shape.Length,dt);
#if CLIENT
        if(drive==null && Gear?.Second is Character worker && start>Shape.Length && Shape.Stop==LineStop.None)
            Exertion.Winding(worker,(start-Shape.Length)/dt,Shape.Tension);
#endif
        if (Shape.Stop!=LineStop.None) return false;
        if (Shape.Tension>0)
        {
            Applied=Math.Min(Shape.Tension,Math.Min(capacityA,cap));
            if(drive!=null)
                Applied=Math.Min(Applied,drive.Drive.MaxPull);
            if(towing){left=a;right=b;Reserve(A,Applied);Reserve(B,Applied);return true;}
            float scale=Applied/Shape.Tension;
            a.Pull(Shape.ForceA*scale);
            if(mass<=0)b.Pull(Shape.ForceB*scale);
            else
            {
                // A limp diver is pulled through the articulated body. Distribute by mass so
                // no single light limb receives the entire load. Never also pull the collider.
                var force=Shape.ForceB*scale;
                if(b.Interior!=null)force=CableEnd.Frame(b.Interior).InteriorVector(force);
                foreach(var limb in subject!.AnimController.Limbs)
                    if(limb?.body?.FarseerBody is {Enabled:true,BodyType:BodyType.Dynamic} part && !limb.IsSevered)
                        part.ApplyForce(force*(part.Mass/mass));
            }
        }
        return true;
    }
}

internal static class RopeWorld
{
    private static readonly List<ActiveCable> lines=new(16);
    private static Level? level;
    internal static IReadOnlyList<ActiveCable> Lines => lines;
    internal static LineStop LastStop {get;private set;}
    private static ActiveCable? probe;
    internal static string? Error {get;private set;}
    internal static bool Active =>
#if CLIENT
        Error==null && GameMain.NetworkMember==null && Level.Loaded!=null &&
        GameMain.GameSession?.IsRunning==true && LegacyConfig.RopeSetting?.Value==true;
#else
        false;
#endif

    internal static ActiveCable? Join(CableEnd a, CableEnd b, float length, LineSpec spec,
        LineMemory? saved=null, Vector2 origin=default, float angle=0, ActiveCable? replacing=null)
    {
        if (!Active || !spec.Valid || !(length>=(spec.Lashing?.3f:Cable.Min) && length<=Cable.Max)) return null;
        if (level!=Level.Loaded) Clear();
        if (a.Owner!=null && a.Owner==b.Owner && a.Owner is not Submarine) return null;
        if ((lines.Count>=16 && (replacing==null || !lines.Contains(replacing))) || (a.Kind==Attachment.Loose && b.Kind==Attachment.Loose) ||
            !a.Sample(out var x) || !b.Sample(out var y) || !Cable.Valid(x.End.Point) || !Cable.Valid(y.End.Point)) return null;
        // Limit acceleration even when two consumers request the same diver or cargo.
        foreach (var other in lines)
        {
            if(other==replacing)continue;
            if (a.Owner is Character or Item && (other.A.Owner==a.Owner || other.B.Owner==a.Owner)) return null;
            if (b.Owner is Character or Item && (other.A.Owner==b.Owner || other.B.Owner==b.Owner)) return null;
        }
        if(spec.Lashing){
            if(b.Owner is not Item || y.Body==null || y.Interior==null || a.Owner!=y.Interior)return null;
            spec=spec.ForRestraint(y.Body.Mass);
        }
        var water=new CableWater();
        water.Frames(a.Owner as Submarine??x.Interior,b.Owner as Submarine??y.Interior);
        Cable? shape;
        if (saved is {} memory)
            shape=Cable.Restore(memory,origin,angle,spec,x.End,y.End,water);
        else
        {
            if (Vector2.Distance(x.End.Point,y.End.Point)>length+.25f ||
                water.Trace(x.End.Point,y.End.Point,out _,out _)) return null;
            shape=new Cable(x.End.Point,y.End.Point,length,spec);
        }
        if (shape==null) return null;
        level=Level.Loaded;
        var active=new ActiveCable(a,b,shape,water);
        if(replacing!=null)Detach(replacing);
        lines.Add(active);
        return active;
    }

    internal static void Detach(ActiveCable cable)
    {
        if(cable.Shape.Stop==LineStop.None) cable.Shape.Release();
        lines.Remove(cable);
        cable.Gear=null;
    }

    internal static void Clear()
    {
        foreach (var c in lines) { c.Shape.Release(); c.Gear?.ForgetCable(); }
        ClassicDivingGear.ClearBags(); ActiveCable.ResetLoads(); HullRoll.ClearTows();
        lines.Clear();level=null;probe=null;LastStop=LineStop.None;
    }
    internal static void TrackLevel(){if(level!=Level.Loaded){Clear();level=Level.Loaded;}}
    internal static void Dispose(){Clear();Error=null;}

    [HarmonyPatch(typeof(World),nameof(World.Step),typeof(float))]
    private static class StepPatch
    {
        [HarmonyPriority(Priority.Last)]
        private static void Prefix(World __instance,float __0)
        {
            if (__instance!=GameMain.World || level==null) return;
            if (!Active || Level.Loaded!=level){ Clear(); return; }
            if (__0==0) return;
            try
            {
                ClassicDivingGear.CheckBagFrames();
                ActiveCable.ResetLoads();
                for (int i=lines.Count-1;i>=0;i--)
                {
                    var c=lines[i];
                    if (c.Step(__0)) continue;
                    LastStop=c.Shape.Stop;
                    if(c==probe) probe=null;
                    c.Gear?.Stopped(c.Shape.Stop);
                    lines.RemoveAt(i);
                }
                foreach(var c in lines)c.CommitTow();
            }
            catch(Exception e)
            {
                Clear();
                Error="Rope simulation stopped: "+e.Message;
                LegacyLogger.Error(Error,e);
            }
        }
    }

    [HarmonyPatch(typeof(Level),nameof(Level.Remove))]
    private static class ResetPatch
    {
        private static void Prefix(Level __instance){
            if (level==__instance) Clear();
#if CLIENT
            if(__instance==Level.Loaded)CrewSafety.Clear();
#endif
        }
    }

    // One opt-in test line. Equipment can own additional
    // lines through Join without depending on the console or the controlled diver.
    internal static void Register() => Services.DebugConsole.RegisterCommand("legacy_rope",
        "legacy_rope attach <m> | length <m> | secure | loose | release | status",
        CommandFlags.DoNotRelayToServer,args=>Services.DebugConsole.NewMessage(Command(args),Color.LightBlue));

    internal static string Command(string[] args)
    {
#if CLIENT
        const string usage="legacy_rope attach <1-40> | length <1-40> | secure | loose | release | status";
        if (args.Length==1 && args[0]=="release")
        {
            if(probe!=null){ probe.Shape.Release(); lines.Remove(probe); probe=null; LastStop=LineStop.Released; }
            return "Released.";
        }
        if (!Active) return Error ?? "Requires an active single-player level and cable physics.";
        if (args.Length==1 && args[0]=="status")
            return probe==null ? $"Lines {lines.Count}/16. Last stop: {LastStop}." :
                FormattableString.Invariant($"Length {probe.Shape.Length:F2} m, path {probe.Shape.Route:F2} m, load {probe.Applied:F1} N, contacts {probe.Shape.Contacts}.");
        if (args.Length==1 && args[0]=="secure" && probe?.A.Owner is Submarine host)
            return probe.Secure(host) ? "Second end secured." : "Bring the attached diver inside the same submarine.";
        if (args.Length==1 && args[0]=="loose" && probe!=null)
        {
            probe.Drop();
            return "Free end.";
        }
        if(args.Length!=2 || !float.TryParse(args[1],NumberStyles.Float,CultureInfo.InvariantCulture,out float length) ||
            !(length>=Cable.Min && length<=Cable.Max)) return usage;
        if(args[0]=="length" && probe!=null && probe.Shape.Set(length))return "Length requested.";
        if(args[0]!="attach")return usage;
        if(probe!=null)return "Release the previous line first.";
        if(Character.Controlled is not {} actor || actor.Submarine is not {PhysicsBody: {} } vessel ||
            vessel.Info.Type!=SubmarineType.Player) return "Start inside a player submarine.";
        var end=CableEnd.On(actor);
        if(!end.Sample(out var sample))return "No physical endpoint.";
        probe=Join(CableEnd.On(vessel,sample.End.Point),end,length,LineSpec.Utility);
        return probe==null ? "Attachment rejected." : "Attached at current position. Use legacy_rope release to disconnect.";
#else
        return "Single player only.";
#endif
    }
}