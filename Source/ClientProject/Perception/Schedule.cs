using System;

namespace BarotraumaLegacyRestoration.Perception;

internal enum Vision
{
    Bleed, Burn, Breath, Weak,
    Flood, Smoke, Flame, Sparks, Lamp, Crack, Shadow, Outside,
    Echo, Approach, FloodAlarm, Damage, Heat, Air, ScreenShadow, ScreenSmoke, Noise,
    Steps, Knock, Creak, Inhale, Wake, Beep, Count
}
internal enum Track { Body, Room, Display, Audio }
internal readonly record struct Episode(Vision Kind,float Intensity,float Duration,float Seed)
{
    internal Track Lane=>Schedule.Lane(Kind);
    internal float Envelope(float age)
    {
        float t=Math.Clamp(Math.Min(age/1.05f,(Duration-age)/1.8f),0,1);
        return t*t*(3-2*t)*Intensity;
    }
}

// One clock per local viewing session. No simulation RNG, save data or entities.
internal sealed class Schedule
{
    private readonly Random dice;
    internal Schedule(Random? random=null)=>dice=random??new();
    private readonly float[] retry=new float[(int)Vision.Count];
    private readonly float[] groups=new float[4];
    private Vision last=Vision.Count;
    private float gap;
    internal static Track Lane(Vision kind)=>kind switch {
        < Vision.Flood=>Track.Body, < Vision.Echo=>Track.Room,
        < Vision.Steps=>Track.Display, _=>Track.Audio
    };
    internal static float Severity(float psychosis,float fatigue)
        =>float.IsFinite(psychosis+fatigue)?Math.Clamp(psychosis*.01f,0,1)*(1+.12f*Math.Clamp(fatigue*.01f,0,1)):0;
    internal static float Interval(float level,float scale,float sample)
        =>(6+45*MathF.Pow(1-Math.Min(level,1),2))*(.85f+.63f*sample)/MathF.Sqrt(scale);
    internal void Start(float level,float scale)
    {
        Array.Clear(retry);Array.Clear(groups);last=Vision.Count;
        gap=Interval(level,scale,dice.NextSingle())*.52f;
    }
    internal bool Advance(float dt,float level,float scale,int occupied,Func<Vision,bool> allowed,out Episode episode)
    {
        episode=default;
        if(!float.IsFinite(level+scale+dt) || level<=0 || dt<=0 || dt>.5f)return false;
        scale=Math.Clamp(scale,.4f,1.5f);
        for(int i=0;i<retry.Length;i++)retry[i]=Math.Max(0,retry[i]-dt);
        for(int i=0;i<groups.Length;i++)groups[i]=Math.Max(0,groups[i]-dt);
        gap-=dt;
        if(gap>0 || occupied>=(level>=.72f?2:1))return false;
        gap=1;
        float sum=0;
        var chosen=Vision.Count;
        for(int i=0;i<retry.Length;i++){
            var k=(Vision)i;
            var lane=Lane(k);
            if(k==last || retry[i]>0 || groups[(int)lane]>0 || !allowed(k))continue;
            if(level<.23f && k is Vision.Flame or Vision.Flood or Vision.Heat or Vision.FloodAlarm or Vision.Approach)continue;
            float weight=lane switch {Track.Display=>4f,Track.Audio=>.64f,Track.Body=>.96f,_=>1f};
            sum+=weight;
            if(dice.NextSingle()*sum<weight)chosen=k;
        }
        if(chosen==Vision.Count)return false;
        float duration=(3.6f+level*7f)*(.83f+dice.NextSingle()*.45f);
        var group=Lane(chosen);
        if(chosen is Vision.Noise or Vision.Sparks or Vision.Lamp)duration=Math.Min(duration,4.6f);
        if(group==Track.Audio)duration=2.7f;
        if(level>.77f && chosen is Vision.Shadow or Vision.Outside or Vision.ScreenShadow && dice.NextDouble()<.2)duration*=1.6f;
        float strength=Math.Clamp((.29f+.64f*level)*(.54f+.46f*scale),.14f,1);
        episode=new(chosen,strength,duration,dice.NextSingle());
        last=chosen;
        retry[(int)chosen]=duration+42+28*dice.NextSingle();
        groups[(int)group]=duration+(group==Track.Audio?22:group==Track.Display?16:group==Track.Body?7:2);
        gap=Interval(level,scale,dice.NextSingle());
        return true;
    }
}
