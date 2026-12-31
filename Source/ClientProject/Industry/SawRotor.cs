using System;
using Barotrauma;
using Barotrauma.Items.Components;
using BarotraumaLegacyRestoration.Engineering;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace BarotraumaLegacyRestoration.Industry;

[HarmonyPatch(typeof(Turret),nameof(Turret.Draw))]
internal static class SawRotor
{
    private static readonly Rectangle Disc=new(128,0,64,64);
    static void Postfix(Turret __instance,SpriteBatch spriteBatch,Color? overrideColor)
    {
        var item=__instance.Item;
        if(!ClassicIndustryUnit.IsSaw(item) ||
            item.GetComponent<ClassicIndustryUnit>() is not {} drive || !drive.Installed)return;
        float rotation=__instance.BarrelRotation;
        var axis=new Vector2(MathF.Cos(rotation),MathF.Sin(rotation));
        var origin=new Vector2(item.Rect.X+item.Rect.Width*.5f,-item.Rect.Y+item.Rect.Height*.5f);
        if(item.Submarine is {} sub)origin+=new Vector2(sub.DrawPosition.X,-sub.DrawPosition.Y);
        var tip=origin+axis*(82*item.Scale);
        spriteBatch.Draw(item.Sprite.Texture,tip,Disc,overrideColor??item.SpriteColor,
            rotation+drive.DiscPhase,new Vector2(32),item.Scale,SpriteEffects.None,item.SpriteDepth-.003f);
    }
}
