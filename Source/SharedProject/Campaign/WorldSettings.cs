using System;
using Barotrauma;
using Barotrauma.Plugins;
using Microsoft.Xna.Framework;

namespace BarotraumaLegacyRestoration.Campaign;

internal static class WorldSettings
{
    internal sealed record Parameter(string Key,int Initial,int Min,int Max,int Step)
    {
        private FloatSetting? setting;
        internal int Value => setting!=null && float.IsFinite(setting.Value)
            ? Math.Clamp((int)Math.Round(setting.Value),Min,Max) : Initial;
        internal void Change(int sign) => setting?.Set(Math.Clamp(Value+sign*Step,Min,Max));
        internal void Select(int option) => setting?.Set(Math.Clamp(option,Min,Max));
        internal LocalizedString Label=>TextManager.Get("legacyrestoration.world."+Key).Fallback(Key);

        internal void Register(ISettingsService service)
        {
            setting=new FloatSetting(("classic_world_"+Key).ToIdentifier(),Initial,Label)
            {
                SyncMode=SettingSyncMode.NoSync, ShowInUI=false, Range=new Vector2(Min,Max),
                UseSlider=true, StepValue=Step, IsAllowedToSet=static (_,_)=>true
            };
            service.RegisterSetting(setting);
        }
    }

    internal static readonly Parameter Size=new("size",1,0,3,1);
    internal static readonly Parameter[] Options={
        new("width",8000,7200,10400,400), new("height",2400,1600,3400,200),
        new("density",100,75,130,5), new("outposts",120,100,150,5), new("routes",100,75,130,5)
    };
    internal static WorldProfile Selected=>WorldProfile.Create((WorldSize)Size.Value,
        Options[0].Value,Options[1].Value,Options[2].Value,Options[3].Value,Options[4].Value);
    internal static void Register(ISettingsService service)
    {
        Size.Register(service);
        foreach(var option in Options)option.Register(service);
    }
}