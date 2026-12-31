using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.Lights;
using BarotraumaLegacyRestoration.Configuration;
using BarotraumaLegacyRestoration.Core;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace BarotraumaLegacyRestoration.Rendering;

[HarmonyPatch(typeof(Item), nameof(Item.Draw), typeof(SpriteBatch), typeof(bool), typeof(bool), typeof(Color?), typeof(float?), typeof(float?))]
internal static class HistoricalItemDraw
{
    [ThreadStatic] private static Item? current;
    private static readonly Identifier Furniture = "classic_furniture".ToIdentifier();

    internal static int Column(Item item) => item.Prefab.Identifier == "navterminal" ? 0 :
        item.Prefab.Identifier == "sonarmonitor" ? 64 : -1;

    internal static Rectangle? ConsoleCell(Sprite sprite)
    {
        int x = current is { } candidate ? Column(candidate) : -1;
        if (x >= 0 && current is { } item)
        {
            if (ReferenceEquals(sprite, item.Prefab.Sprite)) { return new Rectangle(x,0,64,128); }
            foreach (var broken in item.Prefab.BrokenSprites)
            {
                if (ReferenceEquals(sprite, broken.Sprite))
                { return new Rectangle(x,broken.MaxConditionPercentage <= 0 ? 256 : 128,64,128); }
            }
        }
        return HistoricalLightSprite.ConsoleCell(sprite);
    }

    internal static bool Fits(Item item) => item.body == null && item.HasTag(Furniture)
        && item.Prefab.ContentPackage == ContentPackageManager.VanillaCorePackage;

    internal static Vector2 Fit(Item item)
    {
        Vector2 size = item.Prefab.Sprite.size * item.Scale;
        return size.X > 0 && size.Y > 0 ? new Vector2(item.Rect.Width / size.X, item.Rect.Height / size.Y) : Vector2.One;
    }

    private static void Prefix(Item __instance, bool editing, float? highlightBlurDistance, ref Color? overrideColor, out Item? __state)
    {
        __state = current;
        current = Fits(__instance) ? __instance : null;
        if (editing || highlightBlurDistance.HasValue || overrideColor.HasValue || !LegacyFocusTint.UseFor(__instance)) { return; }
        Color color = __instance.GetSpriteColor();
        overrideColor = new Color(color.R, (byte)(color.G * 165 / 255), (byte)0, color.A);
    }

    private static void Finalizer(Item? __state) => current = __state;

    internal static void FitSprite(Sprite sprite, ref Vector2 scale)
    {
        if (current is not { } item) { return; }
        if (ReferenceEquals(sprite, item.Sprite) || ReferenceEquals(sprite, item.Prefab.Sprite))
        { scale *= Fit(item); return; }
        foreach (var broken in item.Prefab.BrokenSprites)
        {
            if (ReferenceEquals(sprite, broken.Sprite)) { scale *= Fit(item); return; }
        }
    }
}

[HarmonyPatch(typeof(LightManager), "UpdateHighlights")]
internal static class LegacyFocusTint
{
    internal static bool Bound { get; private set; }

    internal static bool UseFor(Item item) => Bound && LegacyConfig.LegacySprites && !GUI.DisableItemHighlights
        && Character.Controlled is { } user && user.FocusedItem == item && !user.IsKeyDown(InputType.Aim)
        && item.Prefab.ContentPackage == ContentPackageManager.VanillaCorePackage
        && !item.ExternalHighlight && !item.HighlightColor.HasValue && item.IconStyle == null;

    // Replace only the focused-item insertion. Keep the equipped scanner, mission/order,
    // character, editor and explicitly colored highlights on the game's normal path.
    private static void AddFocused(List<Entity> list, Entity entity)
    {
        if (entity is not Item item || !UseFor(item)) { list.Add(entity); }
    }

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        var getter = AccessTools.PropertyGetter(typeof(Character), nameof(Character.FocusedItem));
        var add = AccessTools.Method(typeof(List<Entity>), nameof(List<Entity>.Add));
        int index = -1;
        for (int i = 1; i < code.Count; i++)
        {
            if (!code[i - 1].Calls(getter) || !code[i].Calls(add)) { continue; }
            if (index >= 0) { index = -1; break; }
            index = i;
        }
        Bound = index >= 0;
        if (Bound)
        {
            code[index].opcode = OpCodes.Call;
            code[index].operand = AccessTools.Method(typeof(LegacyFocusTint), nameof(AddFocused));
        }
        else { LegacyLogger.Warning("Focused item tint unavailable: unexpected LightManager.UpdateHighlights call site."); }
        return code;
    }
}

[HarmonyPatch(typeof(LightSource), nameof(LightSource.DrawSprite))]
internal static class HistoricalLightSprite
{
    private static ConditionalWeakTable<LightSource, Item> owners = new();
    private sealed record Cell(Rectangle Rect);
    private static ConditionalWeakTable<Sprite, Cell> consoleLights = new();
    internal static string? ConsoleAtlas { get; private set; }
    internal static Rectangle? ConsoleCell(Sprite sprite) =>
        sprite.SourceRect.Width == 384 && sprite.SourceRect.X is 0 or 400 &&
        consoleLights.TryGetValue(sprite, out var cell) ? cell.Rect : null;

    internal static void Register(LightComponent component)
    {
        Item item = component.Item;
        if (item.Prefab.ContentPackage == ContentPackageManager.VanillaCorePackage &&
            (item.Prefab.Identifier == "button" || HistoricalItemDraw.Fits(item)))
        {
            owners.AddOrUpdate(component.Light, item);
            int x = HistoricalItemDraw.Column(item);
            if (x >= 0 && component.Light.LightSprite is { } sprite && sprite.SourceRect.X is 0 or 400 &&
                sprite.FilePath?.Value.EndsWith("navigatorLights.png",StringComparison.OrdinalIgnoreCase) == true)
            { consoleLights.AddOrUpdate(sprite, new Cell(new Rectangle(x,sprite.SourceRect.X == 0 ? 384 : 512,64,128))); }
        }
    }

    internal static void Refresh()
    {
        Clear();
        ConsoleAtlas = LegacyPaths.ResolveLegacy("historical_consoles.png");
        foreach (Item item in Item.ItemList)
        {
            foreach (LightComponent light in item.GetComponents<LightComponent>()) { Register(light); }
        }
    }

    internal static void Clear() { owners = new(); consoleLights = new(); ConsoleAtlas = null; }

    private static bool Prefix(LightSource __instance, out Vector2? __state)
    {
        __state = null;
        if (!owners.TryGetValue(__instance, out Item? item)) { return true; }
        if (item.Prefab.Identifier == "button")
        {
            // Only the stock permanently emissive button decal. Real colored light, pulsed
            // indicators, switch state and the actual light volume keep their native paths.
            return !(LegacyConfig.LegacySprites && __instance.Color == new Color(237, 151, 151, 0) &&
                __instance.LightSprite?.SourceRect == new Rectangle(28, 33, 34, 35) &&
                __instance.LightSourceParams.OverrideLightSpriteAlpha == 0.75f);
        }
        if (HistoricalItemDraw.Fits(item))
        {
            __state = __instance.SpriteScale;
            __instance.SpriteScale *= HistoricalItemDraw.Fit(item);
        }
        return true;
    }

    private static void Finalizer(LightSource __instance, Vector2? __state)
    {
        if (__state.HasValue) { __instance.SpriteScale = __state.Value; }
    }
}

[HarmonyPatch(typeof(LightComponent), nameof(LightComponent.OnItemLoaded))]
internal static class HistoricalLightRegistration
{
    private static void Postfix(LightComponent __instance) => HistoricalLightSprite.Register(__instance);
}
