using System;
using System.Collections.Generic;
using System.Linq;
using Barotrauma;
using BarotraumaLegacyRestoration.Configuration;
using BarotraumaLegacyRestoration.Core;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace BarotraumaLegacyRestoration.Campaign;

/// <summary>Rows belong to the native new campaign settings list. No references to closed menus are retained.</summary>
[HarmonyPatch(typeof(CampaignSetupUI),"CreateCampaignSettingList")]
internal static class WorldSetup
{
    private static void Postfix(GUIComponent parent,bool isSinglePlayer)
    {
        if(!isSinglePlayer || parent.Children.OfType<GUIListBox>().FirstOrDefault() is not { } list) return;
        bool blocked=LegacyCampaignGenerationManager.HasConflict() || LegacyCampaignGenerationManager.CompatibilityIssue!=null;
        var controls=new List<(GUIFrame Row,GUITextBlock Label,WorldSettings.Parameter Setting)>();
        void Refresh()
        {
            bool enabled=LegacyConfig.LegacyCampaignGeneration && !blocked;
            var size=enabled ? WorldSettings.Selected.Size : WorldSize.Vanilla;
            foreach(var (row,label,setting) in controls)
            {
                if(setting==WorldSettings.Size)
                {
                    string value=blocked ? TextManager.Get("legacyrestoration.world.conflict").Fallback("External generator").Value :
                        TextManager.Get("legacyrestoration.world."+size.ToString().ToLowerInvariant()).Fallback(size.ToString()).Value;
                    label.Text=setting.Label.Value+"   "+value;
                }
                else
                {
                    row.Visible=size==WorldSize.Custom;
                    label.Text=setting.Label.Value+"   "+setting.Value+(setting.Max<=150?"%":"");
                }
            }
        }

        void Add(WorldSettings.Parameter setting)
        {
            var row=new GUIFrame(new RectTransform(new Vector2(1f,0f),list.Content.RectTransform)
                { MinSize=new Point(0,GUI.IntScale(36f)) },style:null);
            row.RectTransform.SetAsFirstChild();
            var text=new GUITextBlock(new RectTransform(new Vector2(.76f,1f),row.RectTransform,Anchor.Center),
                setting.Label,textAlignment:Alignment.Center,font:GUIStyle.SmallFont);
            controls.Add((row,text,setting));
            foreach(int direction in new[]{-1,1})
            {
                _=new GUIButton(new RectTransform(new Vector2(.11f,1f),row.RectTransform,
                    direction<0?Anchor.CenterLeft:Anchor.CenterRight),direction<0?"-":"+")
                {
                    Enabled=!blocked,
                    UserData="classic_world_"+setting.Key+(direction>0?"_inc":"_dec"),
                    OnClicked=(_,_)=>{
                        if(setting==WorldSettings.Size)
                        {
                            int current=LegacyConfig.LegacyCampaignGeneration ? setting.Value : 0;
                            int next=(current+direction+4)%4;
                            if(next!=0) setting.Select(next);
                            LegacyConfig.LegacyCampaignGenerationSetting.Set(next!=0);
                        }
                        else setting.Change(direction);
                        Services.SettingsService.Save();
                        Refresh();
                        return true;
                    }
                };
            }
        }
        foreach(var option in WorldSettings.Options.Reverse()) Add(option);
        Add(WorldSettings.Size);
        Refresh();
    }
}

[HarmonyPatch(typeof(Map),"ClampDrawOffset")]
internal static class RegionCamera
{
    // Native clamping assumes a very wide strip. Keep the centre on the chart even at its edges.
    private static bool Prefix(Map __instance, Vector2 __0, ref Vector2 __result)
    {
        if(!LegacyCampaignGenerationManager.IsClassic(__instance) ||
           Compatibility.CompatibilityManager.PreserveSpecialistMap) return true;
        __result=Vector2.Clamp(__0,new Vector2(-__instance.Width,-__instance.Height),Vector2.Zero);
        return false;
    }
}
