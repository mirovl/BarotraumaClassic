using System;
using System.Collections.Generic;
using System.Reflection;
using Barotrauma;
using Barotrauma.Items.Components;
using BarotraumaLegacyRestoration.Configuration;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace BarotraumaLegacyRestoration.Sprites;

[HarmonyPatch(typeof(Sprite))]
internal static class SpriteDrawPatches
{
    private static readonly AccessTools.FieldRef<Sprite, Texture2D?> TexField =
        AccessTools.FieldRefAccess<Sprite, Texture2D?>("<texture>k__BackingField");
    private static readonly AccessTools.FieldRef<Sprite, Rectangle> SourceRectField =
        AccessTools.FieldRefAccess<Sprite, Rectangle>("sourceRect");

    [HarmonyPatch(nameof(Sprite.Draw), new[]
    {
        typeof(ISpriteBatch), typeof(Vector2), typeof(Color), typeof(Vector2),
        typeof(float), typeof(Vector2), typeof(SpriteEffects), typeof(float?)
    })]
    [HarmonyPrefix]
    private static bool DrawPrefix(
        Sprite __instance,
        ISpriteBatch spriteBatch,
        Vector2 pos,
        ref Color color,
        Vector2 origin,
        float rotate,
        ref Vector2 scale,
        SpriteEffects spriteEffect,
        float? depth)
    {
        Rendering.HistoricalItemDraw.FitSprite(__instance, ref scale);
        if (LegacySpriteManager.TryDrawSpriteOverride(
            __instance, spriteBatch, pos, color, origin, rotate, scale, spriteEffect, depth))
        {
            return false;
        }

        if (LegacyConfig.LegacyStyledModernContent)
        {
            color = LegacySpriteManager.ApplyLegacyModernContentGrade(__instance, color);
        }
        return true;
    }

    [HarmonyPatch(nameof(Sprite.DrawTiled), new[]
    {
        typeof(ISpriteBatch), typeof(Vector2), typeof(Vector2), typeof(SpriteEffects),
        typeof(float), typeof(Vector2?), typeof(Color?), typeof(Vector2?), typeof(Vector2?), typeof(float?)
    })]
    [HarmonyPrefix]
    private static void DrawTiledPrefix(
        Sprite __instance,
        ref Color? color,
        out (Texture2D? OrigTex, Rectangle OrigRect, bool Swapped) __state)
    {
        __state = default;
        if (LegacySpriteManager.TryGetTiledOverride(__instance, out Texture2D? legTex, out Rectangle legRect) && legTex != null)
        {
            __state = (TexField(__instance), SourceRectField(__instance), true);
            TexField(__instance) = legTex;
            SourceRectField(__instance) = legRect;
        }
        else if (LegacyConfig.LegacyStyledModernContent)
        {
            Color baseCol = color ?? Color.White;
            color = LegacySpriteManager.ApplyLegacyModernContentGrade(__instance, baseCol);
        }
    }

    [HarmonyPatch(nameof(Sprite.DrawTiled), new[]
    {
        typeof(ISpriteBatch), typeof(Vector2), typeof(Vector2), typeof(SpriteEffects),
        typeof(float), typeof(Vector2?), typeof(Color?), typeof(Vector2?), typeof(Vector2?), typeof(float?)
    })]
    [HarmonyFinalizer]
    private static Exception? DrawTiledFinalizer(
        Exception? __exception,
        Sprite __instance,
        (Texture2D? OrigTex, Rectangle OrigRect, bool Swapped) __state)
    {
        // PR-2: a finalizer (unlike a postfix) also runs when the original DrawTiled throws, so the shared Sprite
        // never keeps the temporarily swapped Legacy texture/sourceRect. The exception is rethrown unchanged.
        if (__state.Swapped)
        {
            TexField(__instance) = __state.OrigTex;
            SourceRectField(__instance) = __state.OrigRect;
        }
        return __exception;
    }
}

[HarmonyPatch(typeof(TextureLoader), nameof(TextureLoader.FromFile))]
internal static class TextureLoaderRedirectPatch
{
    private static void Postfix(string path, Texture2D? __result) => LegacySpriteManager.RecordLoaded(path, __result);

    private static void Prefix(ref string path)
    {
        if (LegacySpriteManager.TryGetTexturePathRedirect(path, out string legacyPath))
        {
            path = legacyPath;
        }
    }
}

[HarmonyPatch(typeof(Turret), MethodType.Constructor, new[] { typeof(Item), typeof(ContentXElement) })]
internal static class TurretSpriteBindPatch
{
    private static void Postfix(Turret __instance)
    {
        LegacySpriteManager.BindTurretSprites(__instance);
    }
}

/// <summary>
/// Restores authentic photorealistic Barotrauma Legacy heads (head1..8.png, fhead1..8.png) in UI portraits
/// (Crew List, HUD portrait, Character Info) for Singleplayer while preserving full Multiplayer customization:
/// - In Singleplayer (GameMain.NetworkMember == null), Legacy heads already include authentic photographic
///   hair and faces, so we draw the crisp untinted Legacy head directly (no cartoon hair/beard wig on top!).
/// - In Multiplayer, native DrawIcon runs untouched so player-customized appearances display accurately.
/// </summary>
[HarmonyPatch(typeof(CharacterInfo), nameof(CharacterInfo.DrawIcon))]
internal static class LegacyPortraitDrawPatch
{
    private static readonly MethodInfo? CalcOffsetMethod =
        AccessTools.Method(typeof(CharacterInfo), "CalculateOffset", new[] { typeof(Sprite), typeof(Point) });

    private static bool Prefix(CharacterInfo __instance, SpriteBatch spriteBatch, Vector2 screenPos, Vector2 targetAreaSize, bool flip, bool __runOriginal)
    {
        // Honor higher-priority suppression patches (e.g. LegacyBottomRightPortraitSuppressPatches)!
        if (!__runOriginal) { return false; }
        if (!LegacyConfig.LegacySprites || GameMain.NetworkMember != null) { return true; }
        if (__instance == null || __instance.SpeciesName != CharacterPrefab.HumanSpeciesName) { return true; }
        Sprite? headSprite = __instance.HeadSprite;
        if (headSprite == null || __instance.Head == null) { return true; }
        if (headSprite.Texture == null || headSprite.Texture.IsDisposed) { return true; }

        Rectangle origRect = headSprite.SourceRect;
        try
        {
            if (CalcOffsetMethod != null)
            {
                Point offset = (Point)CalcOffsetMethod.Invoke(__instance, new object[] { headSprite, __instance.Head.SheetIndex.ToPoint() })!;
                headSprite.SourceRect = new Rectangle(offset, origRect.Size);
            }

            float scale = Math.Min(targetAreaSize.X / Math.Max(1f, headSprite.size.X), targetAreaSize.Y / Math.Max(1f, headSprite.size.Y));
            SpriteEffects fx = flip ? SpriteEffects.FlipHorizontally : SpriteEffects.None;
            Vector2 origin = headSprite.Origin;
            if (flip)
            {
                origin.X = headSprite.size.X - origin.X;
            }

            // Draw crisp original Legacy photographic head with Color.White (no flat cartoon SkinColor wash-out!)
            headSprite.Draw(spriteBatch, screenPos, Color.White, origin, 0f, scale, fx);
            return false;
        }
        finally { headSprite.SourceRect = origRect; }
    }
}

/// <summary>
/// Restores Barotrauma Legacy's authentic head/neck/collar draw layering WITHOUT cropping the neck out of Legacy
/// photographic head textures (malehead*.png / femalehead*.png):
/// - In Legacy (captaingear.xml depthlimb="Head", engigear/doctorgear depth="0.01", divinggear depth="0.004"),
///   every uniform torso drew IN FRONT of the head's lower neck so the neck tucked cleanly inside the collar.
/// - In Modern Ragdoll.SetupDrawOrder(), limbs receive ultra-tight 1E-05f depth slots:
///     RightArm (index 2) &lt; Head (index 3) &lt; Torso (index 4) &lt; RightThigh (index 5)
///   so modern Torso &amp; Torso uniforms render BEHIND Head, exposing the raw lower neck on top of collars.
/// - Here we cleanly swap Head &lt;-&gt; Torso inside Ragdoll.SetupDrawOrder() (both ActiveSprite.Depth and
///   inversedLimbDrawOrder, keeping the character's exact 0.001f depth band &amp; Ragdoll.GetDepthOffset() intact!):
///     RightArm (2E-05) &lt; Equipped Headgear (~2.45E-05) &lt; Torso+Uniforms/Armor (2.7..3.0E-05)
///     &lt; Head Hair/Beard/Husk (3.6..3.9E-05) &lt; Bare Head+Neck (4.0E-05) &lt; RightThigh (5.0E-05).
/// - 100% reversible when toggling LegacySprites OFF or unloading the plugin.
/// </summary>
[HarmonyPatch(typeof(Ragdoll), "SetupDrawOrder")]
internal static class LegacyHumanHeadDepthPatch
{
    private static readonly AccessTools.FieldRef<Ragdoll, Limb[]?> InversedDrawOrderRef =
        AccessTools.FieldRefAccess<Ragdoll, Limb[]?>("inversedLimbDrawOrder");
    private static readonly MethodInfo? SetupDrawOrderMethod =
        AccessTools.Method(typeof(Ragdoll), "SetupDrawOrder");

    private static bool suppressLegacySwap;

    private static void Postfix(Ragdoll __instance)
    {
        if (suppressLegacySwap || !LegacyConfig.LegacySprites) { return; }
        ApplyLegacyHeadBehindTorso(__instance);
    }

    internal static void ApplyLegacyHeadBehindTorso(Ragdoll? ragdoll)
    {
        if (ragdoll == null || ragdoll.Limbs == null) { return; }
        Character? ch = ragdoll.Character;
        if (ch == null || !ch.IsHuman) { return; }

        Limb? head = null;
        Limb? torso = null;
        foreach (Limb? l in ragdoll.Limbs)
        {
            if (l == null) { continue; }
            if (l.type == LimbType.Head) { head = l; }
            else if (l.type == LimbType.Torso) { torso = l; }
        }

        if (head?.ActiveSprite == null || torso?.ActiveSprite == null) { return; }

        // Only swap when Head is currently in front of Torso (smaller Depth = drawn in front in BackToFront mode)
        if (head.ActiveSprite.Depth >= torso.ActiveSprite.Depth) { return; }

        float headDepth = head.ActiveSprite.Depth;
        float torsoDepth = torso.ActiveSprite.Depth;

        torso.ActiveSprite.Depth = headDepth;
        head.ActiveSprite.Depth = torsoDepth;

        SyncExclusiveConditionalDepths(torso, headDepth);
        SyncExclusiveConditionalDepths(head, torsoDepth);

        Limb[]? order = InversedDrawOrderRef(ragdoll);
        if (order != null)
        {
            int headIdx = Array.IndexOf(order, head);
            int torsoIdx = Array.IndexOf(order, torso);
            if (headIdx >= 0 && torsoIdx >= 0 && headIdx > torsoIdx)
            {
                order[headIdx] = torso;
                order[torsoIdx] = head;
            }
        }
    }

    private static void SyncExclusiveConditionalDepths(Limb limb, float depth)
    {
        if (limb.ConditionalSprites == null) { return; }
        foreach (ConditionalSprite cs in limb.ConditionalSprites)
        {
            if (cs.Exclusive && cs.ActiveSprite != null)
            {
                cs.ActiveSprite.Depth = depth;
            }
        }
    }

    internal static void RefreshAllHumanHeadDepths(bool forceVanilla = false)
    {
        if (SetupDrawOrderMethod == null) { return; }
        bool prevSuppress = suppressLegacySwap;
        suppressLegacySwap = forceVanilla;
        try
        {
            foreach (Character ch in Character.CharacterList)
            {
                if (ch == null || ch.Removed || !ch.IsHuman) { continue; }
                Ragdoll? ragdoll = ch.AnimController;
                if (ragdoll == null || ragdoll.Limbs == null) { continue; }
                SetupDrawOrderMethod.Invoke(ragdoll, null);
            }
        }
        catch { }
        finally
        {
            suppressLegacySwap = prevSuppress;
        }
    }
}

/// <summary>
/// 1. Suppresses modern cartoon Hair/Beard/Moustache wearable layers in Singleplayer so authentic photorealistic
///    Legacy heads (head1..8.png, fhead1..8.png) render cleanly in-world under caps, helmets, headsets, and masks.
///    Multiplayer keeps full player customization intact.
/// 2. Elevates equipped Headgear items (hats, caps, helmets, diving suit helmets, masks, headsets, glasses)
///    strictly IN FRONT OF Torso/Uniform/DivingSuit collars (~2.45E-05) and strictly BEHIND RightArm (2.00E-05),
///    preserving relative depth ordering among multiple head items, alpha-clipping, flip Left/Right, and
///    Ragdoll.GetDepthOffset() on ladders and controllers.
/// </summary>
[HarmonyPatch(typeof(Limb))]
internal static class LegacyHumanWorldLimbPatches
{
    private static readonly AccessTools.FieldRef<Limb, HashSet<WearableType>>? WearableTypesToHideRef =
        AccessTools.Field(typeof(Limb), "wearableTypesToHide") != null
            ? AccessTools.FieldRefAccess<Limb, HashSet<WearableType>>("wearableTypesToHide")
            : null;

    private struct HeadSuppressionState
    {
        public bool Active;
        public WearableSprite? SavedHairWithHat;
        public byte AddedMask; // bit 0=Hair, 1=Beard, 2=Moustache, 3=FaceAttachment
    }

    /// <summary>
    /// Guarantees modern cartoon Hair, HairWithHat, Beard, Moustache, and FaceAttachment layers NEVER draw
    /// over authentic photorealistic Legacy heads in Singleplayer — even if .NET JIT inlined private DrawWearable
    /// during hot-load — while leaving all equipped headgear (caps, helmets, masks, headsets, diving helmets),
    /// Husk/Herpes overlays, and full Multiplayer appearance customization 100% untouched!
    /// </summary>
    [HarmonyPatch(nameof(Limb.Draw))]
    [HarmonyPrefix]
    private static void DrawPrefix(Limb __instance, out HeadSuppressionState __state)
    {
        __state = default;
        if (!LegacyConfig.LegacySprites || GameMain.NetworkMember != null) { return; }
        if (__instance == null || __instance.type != LimbType.Head) { return; }
        if (__instance.character == null || !__instance.character.IsHuman) { return; }

        __state.Active = true;
        __state.SavedHairWithHat = __instance.HairWithHatSprite;
        if (__state.SavedHairWithHat != null)
        {
            __instance.HairWithHatSprite = null;
        }

        if (WearableTypesToHideRef != null)
        {
            HashSet<WearableType>? hidden = WearableTypesToHideRef(__instance);
            if (hidden != null)
            {
                if (hidden.Add(WearableType.Hair)) { __state.AddedMask |= 1; }
                if (hidden.Add(WearableType.Beard)) { __state.AddedMask |= 2; }
                if (hidden.Add(WearableType.Moustache)) { __state.AddedMask |= 4; }
                if (hidden.Add(WearableType.FaceAttachment)) { __state.AddedMask |= 8; }
            }
        }
    }

    [HarmonyPatch(nameof(Limb.Draw))]
    [HarmonyPostfix]
    private static void DrawPostfix(Limb __instance, HeadSuppressionState __state)
    {
        if (!__state.Active || __instance == null) { return; }

        if (__state.SavedHairWithHat != null)
        {
            __instance.HairWithHatSprite = __state.SavedHairWithHat;
        }

        if (__state.AddedMask != 0 && WearableTypesToHideRef != null)
        {
            HashSet<WearableType>? hidden = WearableTypesToHideRef(__instance);
            if (hidden != null)
            {
                if ((__state.AddedMask & 1) != 0) { hidden.Remove(WearableType.Hair); }
                if ((__state.AddedMask & 2) != 0) { hidden.Remove(WearableType.Beard); }
                if ((__state.AddedMask & 4) != 0) { hidden.Remove(WearableType.Moustache); }
                if ((__state.AddedMask & 8) != 0) { hidden.Remove(WearableType.FaceAttachment); }
            }
        }
    }

    [HarmonyPatch("DrawWearable")]
    [HarmonyPrefix]
    private static bool DrawWearablePrefix(Limb __instance, WearableSprite wearable)
    {
        if (!LegacyConfig.LegacySprites || GameMain.NetworkMember != null) { return true; }
        if (__instance == null || wearable == null) { return true; }
        if (__instance.type != LimbType.Head) { return true; }
        if (__instance.character == null || !__instance.character.IsHuman) { return true; }

        // Hide modern cartoon wigs/beards/face attachments over photorealistic Legacy heads in SP; keep all hats/caps/helmets/masks/headsets!
        if (wearable.Type is WearableType.Hair or WearableType.Beard or WearableType.Moustache or WearableType.FaceAttachment)
        {
            return false;
        }
        return true;
    }

    [HarmonyPatch("CalculateDrawParameters")]
    [HarmonyPostfix]
    private static void CalculateDrawParametersPostfix(
        Limb __instance,
        WearableSprite wearable,
        ref (Color FinalColor, Vector2 Origin, float Rotation, float Scale, float Depth) __result)
    {
        if (!LegacyConfig.LegacySprites) { return; }
        if (__instance == null || wearable == null) { return; }
        if (__instance.type != LimbType.Head) { return; }
        if (__instance.character == null || !__instance.character.IsHuman) { return; }

        // Only elevate equipped Headgear items (caps, helmets, diving suit helmets, diving masks, headsets, glasses).
        // Non-item OtherWearables (Hair, Beard, Moustache, Husk, Herpes: WearableComponent == null) stay right on Head
        // so they tuck cleanly behind uniform collars and headgear!
        if (wearable.WearableComponent == null) { return; }
        if (!wearable.InheritLimbDepth || wearable.DepthLimb != LimbType.None) { return; }

        Limb[]? limbs = __instance.character.AnimController?.Limbs;
        if (limbs == null || __instance.ActiveSprite == null) { return; }

        Limb? torso = null;
        Limb? rightArm = null;
        for (int i = 0; i < limbs.Length; i++)
        {
            Limb? l = limbs[i];
            if (l == null || l.Removed || l.IsSevered) { continue; }
            if (l.type == LimbType.Torso) { torso = l; }
            else if (l.type == LimbType.RightArm) { rightArm = l; }
        }
        if (torso?.ActiveSprite == null) { return; }

        float headTorsoGap = __instance.ActiveSprite.Depth - torso.ActiveSprite.Depth;
        // Only adjust when our Legacy Head-behind-Torso swap is active (normally headTorsoGap == 1.0E-05f)
        if (headTorsoGap <= 1E-07f) { return; }

        // Shift equipped headgear from Head's swapped slot (num+4E-05) cleanly in front of Torso & Torso armor
        // (num+2.7..3.0E-05) to ~num+2.45E-05 (preserving RelativeDepth, OuterClothes -depthStep, and multi-item order).
        // Ragdoll.Draw's depthOffset cancels out in headTorsoGap, so ladders/controllers automatically track accurately!
        float adjustedDepth = __result.Depth - (headTorsoGap + 4.5E-06f);

        // Guarantee headgear never crosses in front of RightArm (normally num+2.0E-05)
        if (rightArm?.ActiveSprite != null)
        {
            float minDepthBehindRightArm = rightArm.ActiveSprite.Depth + 1.0E-06f;
            if (adjustedDepth < minDepthBehindRightArm)
            {
                adjustedDepth = minDepthBehindRightArm;
            }
        }

        __result.Depth = adjustedDepth;
    }
}

/// <summary>
/// v0.9.11.2: GUIImage.Draw calls spriteBatch.Draw(sprite.Texture, ..., sourceRect, ...) directly,
/// completely bypassing Sprite.Draw! This Prefix/Postfix pair ensures any non-inlaid item still using
/// LegacySpriteManager.SpriteOverrides renders identically across Store, Fabricator, Deconstructor,
/// SubEditor, Tooltips, and Crew Equipment previews (while inlaid items already read directly from
/// WorldAdapted/Items/InventoryIconAtlas*.png via TextureLoader redirect).
/// </summary>
[HarmonyPatch(typeof(GUIImage), "Draw")]
internal static class LegacyGuiImageSpriteOverridePatch
{
    internal static string? CompatibilityIssue { get; } =
        AccessTools.Field(typeof(Sprite), "<texture>k__BackingField")?.FieldType != typeof(Texture2D) ? "Sprite.texture must be Texture2D." :
        AccessTools.Field(typeof(GUIImage), "sourceRect")?.FieldType != typeof(Rectangle) ? "GUIImage.sourceRect must be Rectangle." :
        AccessTools.Field(typeof(GUIImage), "origin")?.FieldType != typeof(Vector2) ? "GUIImage.origin must be Vector2." :
        AccessTools.Field(typeof(GUIImage), "loading")?.FieldType != typeof(bool) ? "GUIImage.loading must be bool." : null;

    private static class Bindings
    {
        internal static readonly AccessTools.FieldRef<Sprite, Texture2D?> SpriteTexField =
            AccessTools.FieldRefAccess<Sprite, Texture2D?>("<texture>k__BackingField");
        internal static readonly AccessTools.FieldRef<GUIImage, Rectangle> GuiImageSourceRectField =
            AccessTools.FieldRefAccess<GUIImage, Rectangle>("sourceRect");
        internal static readonly AccessTools.FieldRef<GUIImage, Vector2> GuiImageOriginField =
            AccessTools.FieldRefAccess<GUIImage, Vector2>("origin");
        internal static readonly AccessTools.FieldRef<GUIImage, bool> GuiImageLoadingField =
            AccessTools.FieldRefAccess<GUIImage, bool>("loading");
    }

    private struct GuiImageSwapState
    {
        public bool Swapped;
        public Sprite? Sprite;
        public Texture2D? OrigTex;
        public Rectangle OrigSourceRect;
        public Vector2 OrigOrigin;
        public float OrigScale;
    }

    private static void Prefix(GUIImage __instance, out GuiImageSwapState __state)
    {
        __state = default;
        if (CompatibilityIssue != null || __instance == null || !__instance.Visible ||
            Bindings.GuiImageLoadingField(__instance)) { return; }
        if (__instance.Style != null) { return; }
        Sprite? sp = __instance.Sprite;
        if (sp == null) { return; }

        if (!LegacySpriteManager.TryGetTiledOverride(sp, out Texture2D? legTex, out Rectangle legRect) ||
            legTex == null || legTex.IsDisposed || legRect.Width <= 0 || legRect.Height <= 0)
        {
            return;
        }

        Rectangle origRect = Bindings.GuiImageSourceRectField(__instance);
        float origW = Math.Max(1f, origRect.Width > 0 ? origRect.Width : sp.SourceRect.Width);
        float origH = Math.Max(1f, origRect.Height > 0 ? origRect.Height : sp.SourceRect.Height);
        float fitMult = Math.Min(origW / legRect.Width, origH / legRect.Height);

        __state = new GuiImageSwapState
        {
            Swapped = true,
            Sprite = sp,
            OrigTex = Bindings.SpriteTexField(sp),
            OrigSourceRect = origRect,
            OrigOrigin = Bindings.GuiImageOriginField(__instance),
            OrigScale = __instance.Scale
        };

        Bindings.SpriteTexField(sp) = legTex;
        Bindings.GuiImageSourceRectField(__instance) = legRect;
        Bindings.GuiImageOriginField(__instance) = new Vector2(legRect.Width * 0.5f, legRect.Height * 0.5f);
        __instance.Scale = __state.OrigScale * fitMult;
    }

    private static Exception? Finalizer(Exception? __exception, GUIImage __instance, GuiImageSwapState __state)
    {
        if (!__state.Swapped || __instance == null || __state.Sprite == null) { return __exception; }
        Bindings.SpriteTexField(__state.Sprite) = __state.OrigTex;
        Bindings.GuiImageSourceRectField(__instance) = __state.OrigSourceRect;
        Bindings.GuiImageOriginField(__instance) = __state.OrigOrigin;
        __instance.Scale = __state.OrigScale;
        return __exception;
    }
}

/// <summary>
/// v0.9.11.2: Suppresses ONLY misaligned modern animated mechanical DecorativeSprites (bellows, laser arms,
/// spinning impellers/gears) on Legacy-inlaid machines (oxygenerator, fabricator, deconstructor, medicalfabricator,
/// pump, smallpump) while preserving all lights, sparks, smoke, collisions, wiring, and interactions.
/// </summary>
[HarmonyPatch(typeof(Item), nameof(Item.DrawDecorativeSprites))]
internal static class LegacyItemDecorativeSpritePatch
{
    private static bool Prefix(Item __instance, float? highlightBlurDistance)
    {
        if (!LegacySpriteManager.ShouldSuppressInlaidDecorativeSprites(__instance))
        {
            return true;
        }
        if (highlightBlurDistance.HasValue && GameMain.LightManager?.SolidColorEffect != null)
        {
            GameMain.LightManager.SolidColorEffect.Parameters["blurDistance"]?.SetValue(highlightBlurDistance.Value);
        }
        return false;
    }
}

[HarmonyPatch(typeof(GUI), "DrawBackgroundSprite", new[] {
    typeof(SpriteBatch), typeof(Sprite), typeof(Color), typeof(Rectangle?), typeof(SpriteEffects) })]
internal static class LegacyLobbyBackgroundPatch
{
    [HarmonyPrefix]
    private static bool Prefix(SpriteBatch spriteBatch, Sprite backgroundSprite, Color color,
        Rectangle? drawArea, SpriteEffects spriteEffects)
    {
        // The banner also uses this function, with an explicit subrectangle.
        if (drawArea.HasValue || Screen.Selected != GameMain.NetLobbyScreen ||
            !LegacySpriteManager.TryGetTiledOverride(backgroundSprite, out Texture2D? texture, out Rectangle source) ||
            texture == null) { return true; }
        var center = new Vector2(GameMain.GraphicsWidth, GameMain.GraphicsHeight) * 0.5f;
        float scale = Math.Max(GameMain.GraphicsWidth / (float)source.Width, GameMain.GraphicsHeight / (float)source.Height);
        spriteBatch.Draw(texture, center, source, color, 0f, new Vector2(source.Width, source.Height) * 0.5f,
            scale, spriteEffects, 0f);
        return false;
    }
}
