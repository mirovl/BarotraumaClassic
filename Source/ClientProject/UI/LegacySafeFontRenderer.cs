using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace BarotraumaLegacyRestoration.UI;

/// <summary>
/// Thread-safe readiness validator and fallback resolver for Barotrauma's ScalableFont.
/// Root cause fixed (v0.9.9):
/// During cold startup (Selected screen: None) or font reload, ScalableFont.RenderAtlas runs on
/// the background loading thread: it clears `textures` and `texCoords`, queues `textures.Add(...)`
/// via CrossThread.RequestExecutionOnMainThread, and immediately populates `texCoords` with
/// `TexIndex = 0, 1, ...` inside WriteLock(rwl). Meanwhile, the main thread's LoadingScreen.Draw
/// calls ScalableFont.DrawString -> DrawChar without acquiring `rwl` and without bounds-checking
/// `textures[gd.TexIndex]`, throwing ArgumentOutOfRangeException at ScalableFont.cs:699 before
/// CrossThread.ProcessTasks() has uploaded the new Texture2D pages.
/// </summary>
internal static class LegacySafeFontRenderer
{
    private static readonly FieldInfo? RwlField = AccessTools.Field(typeof(ScalableFont), "rwl");
    private static readonly FieldInfo? TexturesField = AccessTools.Field(typeof(ScalableFont), "textures");
    private static readonly FieldInfo? TexCoordsField = AccessTools.Field(typeof(ScalableFont), "texCoords");
    internal static string TrimToWidth(string text, GUIFont? font, float maxW)
    {
        if (string.IsNullOrEmpty(text) || font == null || maxW <= 20f) { return text; }
        if (font.MeasureString(text).X <= maxW) { return text; }
        string s = text;
        while (s.Length > 3 && font.MeasureString(s + "..").X > maxW)
        {
            s = s[..^1];
        }
        return s + "..";
    }

    private const uint ReplacementGlyphCode = 9633u; // '□'

    /// <summary>
    /// Returns true if `sf` is NOT currently write-locked by background RenderAtlas and every
    /// glyph needed for `text` points to an already-uploaded, non-disposed Texture2D page.
    /// </summary>
    internal static bool IsScalableFontReadyForText(ScalableFont? sf, string? text)
    {
        if (sf == null) { return false; }

        ReaderWriterLockSlim? rwl = RwlField?.GetValue(sf) as ReaderWriterLockSlim;
        bool lockTaken = false;
        try
        {
            if (rwl != null)
            {
                if (!rwl.TryEnterReadLock(0))
                {
                    // Background RenderAtlas currently holds WriteLock -> atlas is mid-rebuild!
                    return false;
                }
                lockTaken = true;
            }

            if (TexturesField?.GetValue(sf) is not List<Texture2D> textures) { return false; }

            if (sf.DynamicLoading)
            {
                // DynamicLoading uploads missing glyphs synchronously on the main thread inside DrawString;
                // just verify any already-created textures are valid and not disposed.
                for (int i = 0; i < textures.Count; i++)
                {
                    Texture2D? t = textures[i];
                    if (t == null || t.IsDisposed) { return false; }
                }
                return true;
            }

            if (textures.Count == 0) { return false; }
            for (int i = 0; i < textures.Count; i++)
            {
                Texture2D? t = textures[i];
                if (t == null || t.IsDisposed) { return false; }
            }

            if (string.IsNullOrEmpty(text)) { return true; }

            // Match the native dictionary so neither keys nor GlyphData structs are
            // boxed per character. Do not retain glyphs or texture pages after the lock.
            if (TexCoordsField?.GetValue(sf) is not Dictionary<uint, ScalableFont.GlyphData> glyphs)
            {
                return false;
            }
            bool hasFallback = glyphs.TryGetValue(ReplacementGlyphCode, out var replacement);
            foreach (char ch in text)
            {
                if (ch is '\n' or '\r') { continue; }
                if (!glyphs.TryGetValue(ch, out var glyph))
                {
                    if (!hasFallback) { continue; }
                    glyph = replacement;
                }
                // A negative index is a blank character and needs no texture.
                if (glyph.TexIndex >= textures.Count) { return false; }
            }
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (lockTaken && rwl != null)
            {
                rwl.ExitReadLock();
            }
        }
    }

    /// <summary>
    /// Fast O(1) bounds &amp; disposal check used by ScalableFont.DrawChar prefix so no glyph
    /// can ever index past `textures.Count` during concurrent font atlas rebuilds.
    /// </summary>
    internal static bool HasTextureBinding => TexturesField?.FieldType == typeof(List<Texture2D>);

    internal static bool CanDrawGlyph(ScalableFont? sf, int texIndex)
    {
        if (sf == null) { return false; }
        if (texIndex < 0) { return false; }
        if (TexturesField?.GetValue(sf) is not List<Texture2D> textures) { return false; }
        if ((uint)texIndex >= (uint)textures.Count) { return false; }
        Texture2D? tex = textures[texIndex];
        return tex != null && !tex.IsDisposed;
    }

    /// <summary>
    /// Resolves the first GUIFont from `candidates` whose underlying ScalableFont for `text`
    /// is completely rendered and safe to measure &amp; draw on the current frame.
    /// </summary>
    internal static GUIFont? ResolveReadyFont(string? text, params GUIFont?[] candidates)
    {
        string probe = text ?? string.Empty;
        for (int i = 0; i < candidates.Length; i++)
        {
            GUIFont? candidate = candidates[i];
            if (candidate == null || !candidate.HasValue) { continue; }

            ScalableFont? sf = ResolveUnderlyingScalableFont(candidate, probe);
            if (IsScalableFontReadyForText(sf, probe))
            {
                return candidate;
            }
        }
        return null;
    }

    internal static ScalableFont? ResolveReadyScalableFont(string text, params GUIFont?[] candidates)
    {
        foreach (GUIFont? candidate in candidates)
        {
            if (Ready(candidate, text) is { } font) { return font; }
        }
        return null;
    }

    private static ScalableFont? Ready(GUIFont? candidate, string text)
    {
        var font = ResolveUnderlyingScalableFont(candidate, text);
        return IsScalableFontReadyForText(font, text) ? font : null;
    }

    internal static void DrawString(SpriteBatch sb, GUIFont? font, string? text, Vector2 pos, Color color)
    {
        if (sb == null || string.IsNullOrEmpty(text)) { return; }
        var ready = Ready(font, text) ?? Ready(GUIStyle.SmallFont, text) ?? Ready(GUIStyle.Font, text);
        ready?.DrawString(sb, text, pos, color);
    }

    internal static ScalableFont? ResolveUnderlyingScalableFont(GUIFont? font, string text)
    {
        if (font == null || !font.HasValue) { return null; }
        return string.IsNullOrEmpty(text) ? font.Value : font.GetFontForStr(text) ?? font.Value;
    }
}

/// <summary>
/// Defensive guard against vanilla's RenderAtlas (worker thread) vs DrawChar (main thread) race: skips only glyphs
/// whose Texture2D page has not yet been uploaded onto the main thread (`TexIndex >= textures.Count`) or is disposed.
/// FONT-1 (v0.9.12.3): this check is NOT atomic with the subsequent SpriteBatch.Draw — vanilla RenderAtlas and
/// ScalableFont.Dispose release pages outside `rwl`, so a page disposed by another thread between this check and
/// SpriteBatch.Draw still throws "Texture is disposed". The actual fix is that the mod never rebuilds fonts off the
/// main thread (Plugin.OnContentLoaded/Dispose → MainThreadDispatcher). This guard only covers vanilla's own
/// out-of-range window.
/// </summary>
[HarmonyPatch(typeof(ScalableFont), nameof(ScalableFont.DrawChar))]
internal static class LegacyScalableFontDrawCharGuardPatch
{
    private static bool Prefix(ScalableFont __instance, ScalableFont.GlyphData gd)
    {
        return !LegacySafeFontRenderer.HasTextureBinding ||
            LegacySafeFontRenderer.CanDrawGlyph(__instance, gd.TexIndex);
    }
}
