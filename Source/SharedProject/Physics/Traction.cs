using System;
namespace BarotraumaLegacyRestoration.PhysicsFoundation;

// Grade is the angle between a measured support normal and world up.
// This controller supplies grip, never a second copy of gravity or inertia.
internal sealed class Traction
{
    internal float Travel=1, Angle, Exposure;
    internal bool Slipping, Fallen;
    private float recovery;
    internal static float Ramp(float a,float b,float value)
    {
        float t=Math.Clamp((value-a)/(b-a),0,1);
        return t*t*(3-2*t);
    }
    // Farseer joins the treads into a single ramp. Subtract the prefab pitch
    // only for its upper face. Preserve any extra rotation applied at placement.
    internal static float TreadAngle(float bodyRadians,float signedPitchDegrees)
        =>bodyRadians-Math.Clamp(signedPitchDegrees,-75f,75f)*(MathF.PI/180f);

    internal static float Pace(float degrees)
        =>1-.16f*Ramp(15,31,degrees)-.57f*Ramp(29,48,degrees)-.27f*Ramp(44,59,degrees);
    internal bool Sample(float dt,float grade,bool grounded,float surge,float shock,float speed,float weakness,
                         float immersion,bool braced,bool crouch)
    {
        if(!float.IsFinite(dt+grade+surge+shock+speed+weakness+immersion) || dt<=0 || dt>.25f)return false;
        Angle=grade;
        float run=Ramp(1.7f,4.7f,Math.Abs(speed));
        float penalty=(run*3+Math.Clamp(weakness,0,1)*5+Math.Clamp(immersion,0,1)*2-(crouch?4:0))*Ramp(15,36,grade);
        float demand=grade+penalty+Math.Clamp(surge-1.6f,0,8)*2.1f;
        if(braced)demand=Math.Max(0,demand-12);
        if(grounded && demand>45)Slipping=true;
        else if(demand<39)Slipping=false;
        Travel=grounded ? Math.Min(Pace(demand),Pace(grade)) : 0;
        if(braced)Travel=Math.Min(Travel,.72f);
        bool upset=!braced && (demand>56 || (Slipping && demand>52 && Math.Abs(speed)>2.6f));
        Exposure=Math.Clamp(Exposure+dt*(upset?1:-2),0,.45f);
        recovery=grounded && demand<40 && shock<5 ? recovery+dt : 0;
        if(recovery>.48f)Fallen=false;
        if(!Fallen && !braced && (Exposure>.23f || shock>16 && grade>8 || shock>21)){
            Fallen=true;recovery=0;return true;
        }
        return false;
    }
}
