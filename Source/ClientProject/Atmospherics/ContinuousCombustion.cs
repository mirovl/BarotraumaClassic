using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace BarotraumaLegacyRestoration.Atmospherics;

// Some vanilla fires are sustained status effects, not entries in Hull.FireSources.
// Select the actual oxygen transaction. Neither the blast nor the particles pay for it.
[HarmonyPatch(typeof(StatusEffect),"Apply",new Type[]{typeof(float),typeof(Entity),typeof(IReadOnlyList<ISerializableEntity>),typeof(Vector2?)})]
internal static class ContinuousCombustion
{
    private sealed class Profile
    {
        internal readonly bool Flame;
        internal Profile(ItemPrefab prefab)
        {
            foreach(var e in prefab.ConfigElement.Element.Descendants())
            {
                if(!e.Name.LocalName.Equals("StatusEffect",StringComparison.OrdinalIgnoreCase) ||
                   !string.Equals((string?)e.Attribute("type"),"OnActive",StringComparison.OrdinalIgnoreCase))continue;
                foreach(var child in e.Elements())
                {
                    string particle=(string?)child.Attribute("particle")??"";
                    if(particle.Contains("flame",StringComparison.OrdinalIgnoreCase) ||
                       particle.Equals("fire",StringComparison.OrdinalIgnoreCase)){Flame=true;return;}
                }
            }
        }
    }
    private static readonly ConditionalWeakTable<ItemPrefab,Profile> Profiles=new();
    private static void Prefix(StatusEffect __instance,Entity entity,IReadOnlyList<ISerializableEntity> targets,out Hull? __state)
    {
        __state=null;
        if(!SpatialAir.Enabled || __instance.Type!=ActionType.OnActive || entity is not Item item ||
           targets is not {Count:1} || targets[0] is not Hull h || h.Submarine==null || item.Submarine!=h.Submarine)return;
        foreach(var effect in __instance.PropertyEffects)
        {
            if(effect.propertyName!="oxygen" || !Profiles.GetValue(item.Prefab,static p=>new Profile(p)).Flame)continue;
            SpatialAir.Ignite(h);
            if(!Atmosphere.Managed(h))return;
            Atmosphere.Reconcile(h);
            __state=h;
            return;
        }
    }
    private static void Postfix(Entity entity,Hull? __state)
    {
        if(__state==null || Atmosphere.Get(__state) is not {} air)return;
        double before=air.Smoke;
        Atmosphere.Reconcile(__state,burning:true);
        double smoke=air.Smoke-before;
        if(smoke<=0)return;
        SpatialAir.BurnAt(__state,entity.Position,smoke);
        Atmosphere.Warm(__state,smoke*135/(50*.21*.20));
    }
}
