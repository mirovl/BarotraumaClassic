using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using Barotrauma;
using Barotrauma.Items.Components;
using BarotraumaLegacyRestoration.PhysicsFoundation;
using FarseerPhysics;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace BarotraumaLegacyRestoration.Industry;

[HarmonyPatch]
static class SonarHullAttitude
{
    private static readonly Type SonarType=typeof(ItemComponent).Assembly.GetType("Barotrauma.Items.Components.Sonar",true)!;
    private static MethodBase TargetMethod()=>AccessTools.Method(SonarType,"DrawOwnSubmarineBorders");
    private static readonly MethodInfo Draw=AccessTools.Method(SonarType,"DrawLine",new[]{typeof(SpriteBatch),typeof(Vector2),typeof(Vector2),typeof(Color),typeof(int)});
    private static readonly PropertyInfo Scale=AccessTools.Property(SonarType,"DisplayScale"), Radius=AccessTools.Property(SonarType,"DisplayRadius");
    static bool Prefix(ItemComponent __instance,SpriteBatch spriteBatch,Vector2 transducerCenter,float signalStrength,
        List<Submarine> ___connectedSubs,Vector2 ___center)
    {
        if(Draw==null || Scale==null || Radius==null || !HullRoll.TryFrame(__instance.Item.Submarine,out var own))return true;
        float scale=(float)Scale.GetValue(__instance)!*Physics.DisplayToSimRation;
        foreach(var sub in ___connectedSubs)
        {
            var points=sub.HullVertices;
            if(points==null || points.Count<2)continue;
            bool rotated=HullRoll.TryFrame(sub,out var frame);
            var offset=ConvertUnits.ToSimUnits(sub.WorldPosition-transducerCenter);
            Vector2 Screen(Vector2 local)
            {
                var point=((rotated?frame.WorldVector(local):local)+offset)*scale;
                return new(point.X,-point.Y);
            }
            for(int i=0;i<points.Count;i++)
                Draw.Invoke(__instance,new object[]{spriteBatch,Screen(points[i]),Screen(points[(i+1)%points.Count]),Color.LightBlue*signalStrength*.5f,4});
        }
        GUI.DrawString(spriteBatch,___center+new Vector2(-22,(float)Radius.GetValue(__instance)!*.78f),
            MathHelper.ToDegrees(MathHelper.WrapAngle(own.Angle)).ToString("+0.0;-0.0;0.0",CultureInfo.InvariantCulture)+"°",Color.LightBlue*signalStrength);
        return false;
    }
}
