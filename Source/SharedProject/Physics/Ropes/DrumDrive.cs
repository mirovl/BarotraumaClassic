using System;

namespace BarotraumaLegacyRestoration.PhysicsFoundation.Ropes;

internal enum DriveMode { Stop, In, Out, Length, Tension, Free, Rescue }
internal enum BrakeCause { None, Empty, Unpowered, Broken, Blocked, Limit, Overload, Pinch, Released, Held, Off }

// No world state in the regulator. Input and output lengths are in metres.
// Negative rim velocity reels in. A locked brake is passive even without electricity.
internal sealed class DrumDrive
{
    internal readonly float Capacity, Speed, Rated, Motor, Idle;
    internal DriveMode Mode;
    internal BrakeCause Cause=BrakeCause.Empty;
    internal float Requested=3, SetForce=32, Rim, SpeedNow, Phase, MaxPull;
    internal bool Braked=true;
    private float filtered, stall, pause;
    private bool trip;
    internal DrumDrive(bool heavy,bool towing=false)
    {
        if(towing){Capacity=40;Speed=1.35f;Rated=52000;Motor=1450;Idle=26;SetForce=8000;return;}
        Capacity=heavy?24:12; Speed=heavy?1.95f:1.15f;
        Rated=heavy?2100:760; Motor=heavy?780:290; Idle=heavy?18:8;
    }
    internal void Set(DriveMode mode)
    {
        if(Mode==mode)return;
        Mode=mode;
        trip=false;stall=pause=0;
        Rim=0;
    }
    internal void Reset(BrakeCause cause)
    {
        Mode=DriveMode.Stop;Cause=cause;Rim=SpeedNow=filtered=stall=pause=0;
        trip=false;Braked=true;
    }
    internal float Step(float dt,float length,float path,float measured,float strength,
        float stiffness,float bodyCap,float available,bool powered,bool obstructed,bool diver)
    {
        float Hold(BrakeCause reason)
        {
            Cause=reason;Rim=0;Braked=true;
            return length;
        }
        if(!(dt>0 && dt<=.04f) || !float.IsFinite(path+measured+length+bodyCap) || !(stiffness>0))
            return Hold(BrakeCause.Overload);
        MaxPull=Math.Min(Math.Min(Rated,strength*.76f),bodyCap);
        filtered+=(measured-filtered)*Math.Min(1,dt*14);
        if(!powered)return Hold(BrakeCause.Unpowered);
        if(Mode==DriveMode.Stop)return Hold(BrakeCause.Held);
        if(trip)return Hold(BrakeCause.Overload);
        if(Mode==DriveMode.Rescue && !diver)return Hold(BrakeCause.Blocked);
        available=Math.Min(Capacity,available);
        float speed=0;
        float delta=path-length;
        switch(Mode)
        {
            case DriveMode.Free:
                // Freewheel pays out only under load. No powered retrieval.
                Braked=false;Cause=BrakeCause.None;
                Rim=Math.Clamp((delta+.012f)*32,0,Speed*1.35f);
                return Math.Min(available,length+Rim*dt);
            case DriveMode.In: speed=-Speed;break;
            case DriveMode.Out: speed=Speed;break;
            case DriveMode.Length:
            case DriveMode.Rescue:
                float goal=Mode==DriveMode.Rescue?1.08f:Math.Clamp(Requested,1,available);
                speed=Math.Clamp((goal-length)*2.8f,-Speed,Speed);
                if(Math.Abs(length-goal)<.015f)return Hold(BrakeCause.Held);
                break;
            case DriveMode.Tension:
                float set=Math.Clamp(SetForce,1,Math.Max(1,MaxPull*.85f));
                float error=(filtered-set)/set;
                if(delta<-.04f)speed=Math.Max(-Speed,delta*2);
                else if(Math.Abs(error)>.08f)speed=Math.Clamp(error*.28f,-.35f,.48f);
                break;
        }
        if(obstructed && speed<=0)
        {
            pause=.18f;
            return Hold(BrakeCause.Blocked);
        }
        if(pause>0 && speed<=0){pause-=dt;return Hold(BrakeCause.Blocked);}
        if(speed<0 && (measured>MaxPull*1.12f || filtered>MaxPull*1.02f))
        {
            stall+=dt;
            if(stall>.65f)trip=true;
            return Hold(BrakeCause.Overload);
        }
        stall=Math.Max(0,stall-dt*2);
        // Keep the extension proportional to the force limit, including on very light cargo.
        float floor=Math.Max(1,path-.91f*MaxPull/stiffness);
        if(speed<0 && delta>-.35f)speed=Math.Max(speed,-Math.Max(Rated>2100?.55f:.14f,-delta*3.4f));
        Rim+=Math.Clamp(speed-Rim,-Speed*dt*5,Speed*dt*5);
        if(speed==0 || Rim*speed<0)Rim=0;
        float next=Math.Clamp(length+Rim*dt,1,available);
        if(next<length)next=Math.Min(length,Math.Max(floor,next));
        if(Math.Abs(next-length)<.000003f)
            return Hold(length<=1.001f || length>=available-.001f?BrakeCause.Limit:BrakeCause.Held);
        Braked=false;Cause=BrakeCause.None;
        return next;
    }
    internal void Observe(float before,float after,float dt)
    {
        SpeedNow=dt>0?(after-before)/dt:0;
        Phase=(Phase+(after-before)/(Capacity>12?.24f:.16f))%6.2831853f;
    }
    internal float WattsInKilowatts => Idle+(Mode==DriveMode.Free?0:
        Motor*Math.Clamp(Math.Abs(SpeedNow)/Speed,0,1)*(.35f+.65f*Math.Clamp(filtered/Math.Max(1,Rated),0,1)));
}
