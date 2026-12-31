using System;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using BarotraumaLegacyRestoration.Configuration;
using BarotraumaLegacyRestoration.PhysicsFoundation.Ropes;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace BarotraumaLegacyRestoration.PhysicsFoundation;

internal static class Exertion
{
    internal sealed class Record
    {
        internal readonly EnergyBudget Budget=new();
        internal float Mass, Current, Grade, Holding, Turning, Working, Swings, Shock, Speed;
        internal double WeighAt, BeatAt, SampleAt;
        internal InjuryProfile Trauma, Target;
        internal int Rest;
        internal bool Running;
        internal float Factor=>1+.16f*Budget.Breath;
        internal void EndTick(){ Grade=Holding=Turning=Working=Swings=Shock=0; }
    }
    private static ConditionalWeakTable<CharacterInfo,Record> entries=new();
    internal static void Clear()
    {
        ExertionFeedback.Clear();
        CurrentEchoes.Clear();
        entries=new();
    }
    internal static bool Endurance=>LegacyConfig.StaminaSetting?.Value==true;
    internal static bool LongTerm=>LegacyConfig.FatigueSetting?.Value==true;
    internal static bool Air=>LegacyConfig.EffortOxygenSetting?.Value==true;
    private static bool Active=>GameMain.NetworkMember==null && GameMain.GameSession?.IsRunning==true && Level.Loaded!=null;
    private static Record? Get(Character? c,bool create=false)
    {
        if(!Active || c==null || c.Removed || c.IsDead || !c.IsHuman || !c.IsOnPlayerTeam || c.Info==null)return null;
        return create?entries.GetOrCreateValue(c.Info):entries.TryGetValue(c.Info,out var r)?r:null;
    }
    internal static Record? Inspect(Character c)=>Get(c);
    internal static InjuryProfile Gait(Character c)=>LegacyConfig.LimpSetting?.Value==true?Get(c)?.Trauma??default:default;
    internal static InjuryProfile Ability(Character c)=>LegacyConfig.InjurySetting?.Value==true?Get(c)?.Trauma??default:default;

    private static InjuryProfile ReadHealth(Character c,HumanoidAnimController a)
    {
        float Damage(Limb? l)=>l==null?0:c.CharacterHealth.GetLimbDamage(l,Identifier.Empty);
        float Side(LimbType end,LimbType middle,LimbType root)
        {
            // Standard human limbs share one health slot per side. Never sum repeated slots.
            var e=a.GetLimb(end,excludeSevered:false);
            var m=a.GetLimb(middle,excludeSevered:false);
            var b=a.GetLimb(root,excludeSevered:false);
            float value=Damage(e);
            if(m?.HealthIndex!=e?.HealthIndex)value=Math.Max(value,Damage(m));
            if(b?.HealthIndex!=e?.HealthIndex && b?.HealthIndex!=m?.HealthIndex)value=Math.Max(value,Damage(b));
            return InjuryProfile.Local(value);
        }
        return new(Side(LimbType.LeftFoot,LimbType.LeftLeg,LimbType.LeftThigh),
            Side(LimbType.RightFoot,LimbType.RightLeg,LimbType.RightThigh),
            Side(LimbType.LeftHand,LimbType.LeftForearm,LimbType.LeftArm),
            Side(LimbType.RightHand,LimbType.RightForearm,LimbType.RightArm),
            InjuryProfile.Systemic(c.HealthPercentage));
    }

    internal static float OxygenFactor(Character c)=>Air && Get(c) is {} r?r.Factor:1;
    internal static float Strain(Character c)=>Endurance && Get(c) is {} r?r.Budget.Strain(LongTerm):0;
    internal static void Footing(Character c,bool grounded,float grade,float surge,float shock)
    {
        if(Get(c) is not {} r)return;
        if(grounded)r.Grade=Math.Min(90,grade);
        r.Shock=EnergyBudget.Ramp(2,12,Math.Max(shock,surge));
    }
    internal static void Holding(Character c,float force,float gravity)
    {
        if(Get(c) is {} r)
            r.Holding=Math.Max(r.Holding,.94f*EnergyBudget.Ramp(3,17,force)*EnergyBudget.Ramp(1,7,Math.Abs(gravity)));
    }
    internal static void Winding(Character c,float rate,float tension)
    {
        if(Get(c) is not {} r)return;
        foreach(var it in c.HeldItems)
            if(it.Prefab.Identifier==ClassicDivingGear.Reel){
                r.Turning=Math.Max(r.Turning,Math.Clamp(rate,0,1.15f)*(.22f+.93f*EnergyBudget.Ramp(1,95,tension)));
                return;
            }
    }

    private static float Mass(Item item,int depth)
    {
        float m=item.body?.Mass??0;
        if(!float.IsFinite(m)||m<0)m=0;
        if(depth<4 && item.OwnInventory is {} inv)
            foreach(var sub in inv.AllItems)m+=Mass(sub,depth+1);
        return Math.Min(m,100);
    }
    private static float Cargo(Character c)
    {
        float kg=0;
        if(c.Inventory==null)return 0;
        var left=c.Inventory.GetItemInLimbSlot(InvSlotType.LeftHand);
        var right=c.Inventory.GetItemInLimbSlot(InvSlotType.RightHand);
        foreach(var item in c.Inventory.AllItems)
        {
            // CharacterInventory enumerates two-handed items once. Supported gear is easier to carry.
            bool held=item==left || item==right;
            kg+=Mass(item,0)*(held?1f:.3f);
            // Heavy two-handed equipment can have a very light or disabled pickup body.
            if(held && item.HasTag("heavyitem".ToIdentifier()))kg=Math.Max(kg,26);
        }
        if(c.SelectedCharacter is { IsIncapacitated:true } patient)kg+=Math.Min(45,patient.Mass*.5f);
        return Math.Min(kg,100);
    }

    private static int Sitting(Character c,Item? item)
    {
        if(item==null || item.Removed || item.Condition<=0)return 0;
        foreach(var seat in item.GetComponents<Controller>())
            if(seat.User==c && seat.UserInCorrectPosition && seat.ControlCharacterPose){
                if(item.HasTag("bunklarge".ToIdentifier()) || item.HasTag("bunksingle".ToIdentifier()) || item.Prefab.Identifier=="opdeco_hospitalbed")return 2;
                if(item.HasTag("chair".ToIdentifier()))return 1;
            }
        return 0;
    }

    // One update for both the player and human crew AI, independent of what is visible.
    [HarmonyPatch(typeof(Character),nameof(Character.Update),typeof(float),typeof(Camera))]
    private static class Metabolism
    {
        private static void Postfix(Character __instance,float __0)
        {
            var c=__instance;
            if(Get(c,true) is not {} r || !(__0>0 && __0<=.25f))return;
            if(c.AnimController is not HumanoidAnimController a || a.Collider==null ||
               c.IsIncapacitated || !a.Collider.Enabled){r.EndTick();r.Budget.Breath=0;return;}
            if(Timing.TotalTimeUnpaused>=r.SampleAt){
                r.Target=ReadHealth(c,a);
                r.SampleAt=Timing.TotalTimeUnpaused+.08;
            }
            if(r.Trauma!=r.Target)r.Trauma=r.Trauma.Approach(r.Target,__0);
            var health=LegacyConfig.InjurySetting?.Value==true && Endurance ? r.Trauma : default;
            r.Budget.CapacityFactor=health.Capacity;
            r.Budget.RecoveryFactor=health.Recovery;
            var hull=a.CurrentHull;
            bool wet=a.InWater;
            bool safe=!wet && hull!=null && hull.OxygenPercentage>65 && hull.WaterPercentage<25 && hull.FireSources.Count==0;
            bool adverse=c.OxygenAvailable<35 || (hull!=null && !wet && hull.FireSources.Count>0);
            if(Timing.TotalTimeUnpaused>=r.WeighAt){
                r.Mass=Cargo(c);
                r.WeighAt=Timing.TotalTimeUnpaused+.32;
            }
            var v=a.Collider.LinearVelocity;
            var input=a.TargetMovement;
            bool ladder=a.IsClimbing;
            bool supported=a.OnGround || (c.Submarine is {} sub && MathF.Cos(CableEnd.Frame(sub).Angle)<-.72f && HullRoll.Ceiling(a,out _,out _));
            if(!wet && !ladder){input.Y=0;v.Y=0;}
            if(ladder){input.X=0;v.X=0;}
            bool acting=c.CanMove && !c.IsRagdolled && c.Stun<=0 && (wet || ladder || supported) && input.LengthSquared()>.015f;
            float progress=0;
            r.Rest=safe?Math.Max(Sitting(c,c.SelectedItem),Sitting(c,c.SelectedSecondaryItem)):0;
            r.Current=0;
            if(acting && r.Rest==0)
            {
                var direction=Vector2.Normalize(input);
                progress=Math.Max(0,Vector2.Dot(v,direction));
                if(wet && !ladder && progress>.08f)
                {
                    var flow=hull!=null ? CabinWater.Get(hull)?.Flow(c.Position)??Vector2.Zero :
                        c.Submarine==null ? DynamicOcean.EnvironmentalFlow(c.WorldPosition) : Vector2.Zero;
                    r.Current=-Vector2.Dot(flow,direction);
                }
            }
            r.Speed=progress;
            r.Running=a.IsMovingFastWithoutSpeedMultiplier || (acting && c.IsKeyDown(InputType.Run) && c.CanRun);
            float motion=EnergyBudget.Locomotion(progress,r.Mass,r.Current,wet&&!ladder,ladder,r.Running,r.Grade);
            if(ladder && input.Y<0)motion*=.35f;
            float work=motion+r.Holding+r.Turning+r.Working;
            if(work>.35f)work*=1+.17f*r.Shock+.1f*EnergyBudget.Ramp(12,75,100-c.HealthPercentage);
            r.Budget.Advance(__0,work,r.Swings,adverse,safe,r.Rest,Endurance,LongTerm);
            ExertionFeedback.Track(c,r);
            r.EndTick();
            if(Endurance && c==Character.Controlled && r.Budget.Stamina<r.Budget.Maximum(LongTerm)*.14f &&
               r.Budget.Demand>.35f && Timing.TotalTimeUnpaused>=r.BeatAt){
                r.BeatAt=Timing.TotalTimeUnpaused+2.6;
                SoundPlayer.PlaySound("heartbeatsystole",.32f);
            }
        }
    }

    // Scale only the fast part of the command. Preserve slow swimming, walking, climbing and medical limits.
    [HarmonyPatch(typeof(Character),nameof(Character.ApplyMovementLimits),typeof(Vector2),typeof(float))]
    private static class Pace
    {
        private static void Prefix(Character __instance)
        {
            var health=Ability(__instance);
            if(health==default || __instance.AnimController is not HumanoidAnimController a ||
               a.IsClimbing || Animation.LegacyHumanoidAnimEngine.IsMedicalAnimation(a.CurrentAnimationParams))return;
            float limit=health.Supplement(__instance.ApplyTemporarySpeedLimits(1),a.InWater);
            if(limit<1)__instance.StackSpeedMultiplier(limit);
        }
        private static void Postfix(Character __instance,float __1,ref Vector2 __result)
        {
            float strain=Strain(__instance);
            if(strain<=0 || __instance.AnimController is not HumanoidAnimController a ||
               a.IsClimbing || __result.LengthSquared()<.001f)return;
            float low=a.GetCurrentSpeed(false);
            if(__1<=low+.02f)return;
            // Tired crew pace routine dry travel slightly earlier. Keep emergency work and swimming available.
            if(__instance.IsBot && !a.InWater && a.CurrentHull is { } room && room.FireSources.Count==0 &&
               room.WaterPercentage<10 && room.OxygenPercentage>75 && __instance.HealthPercentage>85)
                strain=Math.Min(1,strain*1.12f);
            float factor=1-(a.InWater?.20f:.29f)*strain;
            __result*=Math.Clamp(Math.Max(factor,low/__1),.7f,1);
        }
    }

    // The native component returns false even after a successful swing.
    [HarmonyPatch]
    private static class Strike
    {
        private static System.Reflection.MethodBase TargetMethod() =>
            AccessTools.DeclaredMethod(typeof(Character).Assembly.GetType("Barotrauma.Items.Components.MeleeWeapon",true),"Use",new[]{typeof(float),typeof(Character)});
        private static void Prefix(bool ___hitting,out bool __state)=>__state=___hitting;
        private static void Postfix(Character __1,bool __state,bool ___hitting,ref float ___reloadTimer)
        {
            if(__state || !___hitting || Get(__1,true) is not {} r)return;
            bool heavy=___reloadTimer>=.75f;
            r.Swings+=heavy?1.35f:.8f;
            if(heavy)___reloadTimer*=1+.22f*Strain(__1);
        }
    }

    [HarmonyPatch(typeof(Repairable),nameof(Repairable.Update),typeof(float),typeof(Camera))]
    private static class Repairs
    {
        private static void Prefix(Repairable __instance,out (Character Fixer,float Condition) __state)
            =>__state=(__instance.CurrentFixer,__instance.Item.Condition);
        private static void Postfix(Repairable __instance,(Character Fixer,float Condition) __state)
        {
            if(__state.Fixer!=null && __instance.Item.Condition>__state.Condition && Get(__state.Fixer,true) is {} r)r.Working=.53f;
        }
    }

    [HarmonyPatch(typeof(ItemContainer),nameof(ItemContainer.Update),typeof(float),typeof(Camera))]
    private static class Respirator
    {
        private static void Prefix(ItemContainer __instance,out (Item? Bottle,float Before,float Extra) __state)
        {
            __state=default;
            var it=__instance.Item;
            if(!Air || it.ParentInventory?.Owner is not Character c || !c.NeedsAir ||
               it.GetComponent<Wearable>()?.IsActive!=true || it.OwnInventory==null ||
               !(it.HasTag("diving".ToIdentifier()) || it.HasTag("deepdiving".ToIdentifier()) || it.HasTag("lightdiving".ToIdentifier())))return;
            float extra=OxygenFactor(c)-1;
            if(extra<=0 || ClassicDivingGear.Attached(c) is {Supplied:true} g && g.Suit==it)return;
            foreach(var b in it.OwnInventory.AllItems)
                if(b.Prefab.Identifier=="oxygentank" && b.Condition>0){__state=(b,b.Condition,extra);return;}
        }
        private static void Postfix((Item? Bottle,float Before,float Extra) __state,float __0)
        {
            if(__state.Bottle is not {} b || b.Removed || b.Condition<=0)return;
            float used=__state.Before-b.Condition;
            if(used>0 && used<=__0*.45f)b.Condition=Math.Max(0,b.Condition-used*__state.Extra);
        }
    }

    [HarmonyPatch(typeof(CharacterInfo),nameof(CharacterInfo.Save),typeof(XElement),typeof(bool),typeof(bool),typeof(bool))]
    private static class Store
    {
        private static void Postfix(CharacterInfo __instance,XElement __result)
        {
            if(GameMain.NetworkMember!=null || __result==null || !entries.TryGetValue(__instance,out var r))return;
            __result.SetAttributeValue("classicstamina",r.Budget.Stamina);
            __result.SetAttributeValue("classicfatigue",r.Budget.Fatigue);
            __result.SetAttributeValue("classicdepleted",r.Budget.Depleted);
        }
    }
    [HarmonyPatch(typeof(CharacterInfo),MethodType.Constructor,typeof(ContentXElement),typeof(ValueTuple<Identifier,Identifier>))]
    private static class Restore
    {
        private static void Postfix(CharacterInfo __instance,ContentXElement __0)
        {
            if(GameMain.NetworkMember!=null || __0==null)return;
            float fatigue=__0.GetAttributeFloat("classicfatigue",0);
            float stamina=__0.GetAttributeFloat("classicstamina",100);
            if(!float.IsFinite(fatigue+stamina) || fatigue==0 && stamina==100)return;
            var b=entries.GetOrCreateValue(__instance).Budget;
            b.Stamina=Math.Clamp(stamina,0,100);
            b.Fatigue=Math.Clamp(fatigue,0,100);
            b.Depleted=__0.GetAttributeBool("classicdepleted",false);
        }
    }

    [HarmonyPatch(typeof(CharacterHUD),nameof(CharacterHUD.Draw))]
    private static class Gauge
    {
        private static void Postfix(SpriteBatch __0,Character __1)
        {
            if(__1==null || __1!=Character.Controlled || !Active || !Endurance && !LongTerm ||
               LegacyConfig.StaminaDisplaySetting?.Mode!="bar")return;
            var window=CharacterHealth.OpenHealthWindow;
            if(Get(window?.Character??__1) is not {} r)return;
            var b=r.Budget;
            float max=b.Maximum(LongTerm),pct=b.Stamina/max;
            if(window==null && (!Endurance || LegacyConfig.StaminaAlwaysSetting?.Value!=true && !b.ShowGauge(LongTerm)))return;

            // One continuous meter. Fatigue is a slower, separate quantity, not
            // the missing part of the current health-adjusted stamina reserve.
            string reserve=Endurance?TextManager.Get("classicenergy.stamina").Value+" "+b.Stamina.ToString("0.0")+" / "+max.ToString("0.0"):"";
            string tired=LongTerm && (window!=null || b.Fatigue>=1f)
                ?TextManager.Get("classicenergy.fatigue").Value+" "+b.Fatigue.ToString("0.0")+"%":"";
            var font=GUIStyle.SmallFont;
            var left=font.MeasureString(reserve);
            var right=font.MeasureString(tired);
            int gap=left.X>0 && right.X>0?16:0;
            int textWidth=(int)MathF.Ceiling(left.X+gap+right.X);
            int width=Math.Max(textWidth,(int)Math.Clamp(GameMain.GraphicsWidth*.156f,204,340));
            int x=(GameMain.GraphicsWidth-width)/2,y=Math.Clamp((int)(GameMain.GraphicsHeight*.028f),14,42);
            int row=Endurance?11:0;
            int panelHeight=row+(int)MathF.Ceiling(Math.Max(left.Y,right.Y))+9;
            // In a campaign the travel button occupies the same top-centre slot
            // in port. Leave the separate arrival/docking announcement clear.
            if(GameMain.GameSession?.Campaign?.EndRoundButton is {Visible:true} travel &&
               travel.Rect.Intersects(new Rectangle(x-6,y-4,width+12,panelHeight))){
                y=travel.Rect.Bottom+8;
                if(y+panelHeight>GameMain.GraphicsHeight*.106f)
                    y=Math.Max(y,(int)(GameMain.GraphicsHeight*.185f));
            }
            var col=pct<.16f?new Color(246,128,92):pct<.38f?new Color(236,205,127):new Color(148,218,191);
            GUI.DrawRectangle(__0,new Rectangle(x-6,y-4,width+12,panelHeight),new Color(12,24,27,224),true);
            if(Endurance){
                GUI.DrawRectangle(__0,new Rectangle(x,y,width,8),new Color(54,73,75),true);
                int fill=(int)MathF.Round(width*Math.Clamp(pct,0,1));
                if(fill>0)GUI.DrawRectangle(__0,new Rectangle(x,y,fill,8),col,true);
            }
            var pos=new Vector2((GameMain.GraphicsWidth-textWidth)/2,y+row);
            if(reserve.Length>0)GUI.DrawString(__0,pos,reserve,col,font:font);
            if(tired.Length>0)GUI.DrawString(__0,pos+Vector2.UnitX*(left.X+gap),tired,new Color(246,186,112),font:font);
        }
    }
}
