using System;

namespace BarotraumaLegacyRestoration.PhysicsFoundation;

// A filtered view of CharacterHealth. Never owns an affliction, limb or character.
internal readonly record struct InjuryProfile(float Left, float Right, float LeftArm, float RightArm, float General)
{
    internal static float Local(float damage) => EnergyBudget.Ramp(.06f,.82f,damage);
    internal static float Systemic(float healthPercent) => EnergyBudget.Ramp(35,85,100-healthPercent);
    private float Leg => Math.Max(Left,Right);
    private float OtherLeg => Math.Min(Left,Right);
    private float Arm => Math.Max(LeftArm,RightArm);
    private float OtherArm => Math.Min(LeftArm,RightArm);
    internal bool Limp => Leg>0 || General>0;
    internal float Capacity => 1-Math.Min(.36f,.12f*Leg+.06f*OtherLeg+.075f*Arm+.04f*OtherArm+.18f*General);
    internal float Recovery => 1-Math.Min(.45f,.17f*Leg+.08f*OtherLeg+.10f*Arm+.05f*OtherArm+.24f*General);
    internal float Instability => .65f*Leg+.23f*OtherLeg;
    internal float Haul => 1-Math.Min(.55f,.34f*Arm+.18f*OtherArm+.13f*General);
    internal float Grip(bool left) => 1-.36f*(left?LeftArm:RightArm)-.13f*General;

    // ApplyMovementLimits already clamps for feet (also hands in water). Only offer
    // the missing fraction to the native strongest-slow / strongest-bonus stack.
    internal float Supplement(float native,bool swimming)
    {
        float limit=swimming ? 1-Math.Min(.40f,.28f*Arm+.09f*OtherArm+.19f*Leg+.08f*OtherLeg+.12f*General)
                             : 1-Math.Min(.64f,.50f*Leg+.18f*OtherLeg+.20f*General);
        return native>limit && float.IsFinite(native) ? limit/native : 1;
    }

    internal InjuryProfile Approach(InjuryProfile target,float dt)
    {
        float Filter(float a,float b)
        {
            if(Math.Abs(a-b)<.001f)return b;
            return b+(a-b)*MathF.Exp(-dt*(b>a?6:2.4f));
        }
        return new(Filter(Left,target.Left),Filter(Right,target.Right),
            Filter(LeftArm,target.LeftArm),Filter(RightArm,target.RightArm),Filter(General,target.General));
    }

    // Positive sin is the left swing. The loaded side is the opposite one.
    internal float Support(float phase) => .5f*(Left*(1-phase)+Right*(1+phase));
    internal float Guard(bool left) => .65f*(left?Left:Right)+.09f*(left?Right:Left)+.21f*General;
    internal float Flex(bool left) => (left?Left:Right);
}
