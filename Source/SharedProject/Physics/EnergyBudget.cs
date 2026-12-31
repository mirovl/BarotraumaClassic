using System;

namespace BarotraumaLegacyRestoration.PhysicsFoundation;

// Quantities per simulated second, independent of frame rate. No game entity references.
internal sealed class EnergyBudget
{
    internal float Stamina=100, Fatigue, Demand, Breath, RecoveryDelay, Continuous;
    internal bool Depleted;
    internal float CapacityFactor=1, RecoveryFactor=1;
    internal float Maximum(bool fatigue) => (fatigue ? 100-.18f*Fatigue : 100)*CapacityFactor;
    internal bool ShowGauge(bool fatigue) => Stamina<Maximum(fatigue)-.05f || RecoveryDelay>0;
    internal float Strain(bool fatigue) => Ramp(.08f,.75f,1-Stamina/Maximum(fatigue));
    private static float Unit(float value) => float.IsFinite(value)?Math.Clamp(value,0,1):0;
    internal static float Ramp(float a,float b,float value)
    {
        float t=Unit((value-a)/(b-a));
        return t*t*(3-2*t);
    }

    // Reject intent without physical progress. A drift without control input is not swimming.
    internal static float Locomotion(float progress,float mass,float against,bool swim,bool ladder,bool fast,float slope)
    {
        float motion=Ramp(.08f,.68f,progress);
        float cargo=Ramp(6,47,mass);
        float pace=swim ? (fast?1.02f:.36f)*Math.Clamp(1+.26f*against,.65f,1.67f) :
            ladder ? .67f : fast ? 1f : .07f;
        return motion*(pace + cargo*(fast?.58f:.44f) + (swim || ladder?0:.26f*Ramp(16,54,slope)));
    }

    internal void Advance(float dt,float work,float swings,bool adverse,bool safe,int rest,bool stamina,bool fatigue)
    {
        if(!(dt>0 && dt<=.25f) || !float.IsFinite(work+swings))return;
        Demand=Math.Clamp(work,0,2.1f);
        float impulse=Math.Clamp(swings,0,3);
        float pulse=Unit(Demand*.74f);
        Breath=Unit(Breath+(pulse-Breath)*Math.Min(1,dt*(pulse>Breath?3f:.65f))+.3f*impulse);
        float max=Maximum(fatigue);
        float hard=Ramp(.35f,1.15f,Demand);
        Continuous=Math.Clamp(Continuous+dt*(Demand>.45f?1:-2)+impulse*.65f,0,55);
        if(stamina)
        {
            if(Demand>.28f || impulse>0)RecoveryDelay=1.35f;
            else RecoveryDelay=Math.Max(0,RecoveryDelay-dt);
            float cost=2.28f*Math.Max(0,Demand-.15f);
            float recovery=RecoveryDelay>0?0:(rest==2?7.2f:rest==1?6.6f:Demand>.04f?3.5f:5.35f)*
                RecoveryFactor*(adverse?.60f:1)*(fatigue?1-.36f*Fatigue/100:1);
            Stamina=Math.Clamp(Stamina+dt*(recovery-cost)-impulse*3.25f,0,max);
        }
        else { Stamina=max; RecoveryDelay=0; Depleted=false; }
        bool drained=stamina && Stamina<.08f*max;
        if(fatigue)
        {
            float gain=hard*(.027f+.109f*Ramp(6,38,Continuous))+(adverse?.022f:0);
            float ease=Demand>.22f || impulse>0 || adverse?0:
                safe ? (rest==2?.61f:rest==1?.17f:Demand<.04f?.061f:.023f):.012f;
            Fatigue=Math.Clamp(Fatigue+dt*(gain-ease)+impulse*.066f+(drained&&!Depleted?1.8f:0),0,100);
        }
        if(drained)Depleted=true;
        else if(Stamina>max*.5f)Depleted=false;
        Stamina=Math.Min(Stamina,Maximum(fatigue));
    }
}
