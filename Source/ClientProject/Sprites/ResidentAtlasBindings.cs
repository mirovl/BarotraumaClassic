using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Barotrauma;
using BarotraumaLegacyRestoration.Core;
using HarmonyLib;
using Microsoft.Xna.Framework.Graphics;

namespace BarotraumaLegacyRestoration.Sprites;

internal static partial class LegacySpriteManager
{
    // Vanilla retains its native Texture2D and refcounter. A same-size replacement is borrowed
    // by SpriteBatch or the deform shader at submission. The vanilla Sprite and refcount retain their owner.
    private sealed record DrawBinding(Texture2D Borrowed, string Path);
    private sealed record LoadOrigin(string Path,bool ExternalArt);
    private static readonly ConditionalWeakTable<Texture2D, LoadOrigin> origins = new();
    private static ConditionalWeakTable<Texture2D, DrawBinding> drawBindings = new();
    private static readonly Dictionary<string, Texture2D> residentPool = new(StringComparer.OrdinalIgnoreCase);
    private static readonly AccessTools.FieldRef<Sprite, Texture2D?> residentTexture =
        AccessTools.FieldRefAccess<Sprite, Texture2D?>("<texture>k__BackingField");
    private static HashSet<string>? watchPaths;
    private static readonly HashSet<string> submittedPaths = new(StringComparer.OrdinalIgnoreCase);
    private static bool hasDrawBindings;

    internal static void RecordLoaded(string path, Texture2D? texture)
    {
        if (texture == null || texture.IsDisposed || string.IsNullOrEmpty(path)) { return; }
        string full = Path.GetFullPath(path);
        origins.AddOrUpdate(texture, new LoadOrigin(full,ExperimentalArtCache.OwnsExternalOutput(full)));
        if (full.StartsWith(LegacyPaths.LegacyRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            lock (RuntimeUsedRedirectPaths) { if (RuntimeUsedRedirectPaths.Count < 1024) { RuntimeUsedRedirectPaths.Add(full); } }
        }
    }

    private static void BindResidentAtlases()
    {
        if (!MainThreadDispatcher.IsMainThread) { return; }
        var pending = new Dictionary<Texture2D, (string? Target, bool Compress)>();
        foreach (var sprite in Sprite.LoadedSprites)
        {
            var native = residentTexture(sprite);
            string? path = sprite.FilePath?.Value;
            if (native == null || native.IsDisposed || string.IsNullOrEmpty(path)) { continue; }
            string? desired = null;
            bool known = origins.TryGetValue(native, out var from);
            if ((known && from!.ExternalArt) || IsVanillaContentPath(path, redirects.VanillaContentRoot) || ExperimentalArtCache.TryExternal(path, out _))
            {
                bool redirected = TryGetTexturePathRedirect(path, out string replacement);
                string original = Path.GetFullPath(path, Path.GetDirectoryName(redirects.VanillaContentRoot.TrimEnd('/','\\'))!);
                string target = redirected ? replacement : original;
                if (known ? !string.Equals(from!.Path, target, StringComparison.OrdinalIgnoreCase) : redirected)
                { desired = target; }
            }
            // An aliased object with conflicting consumers has no safe texture-wide replacement.
            if (pending.TryGetValue(native, out var prior) && !string.Equals(prior.Target, desired, StringComparison.OrdinalIgnoreCase))
            { desired = null; }
            pending[native] = (desired, sprite.Compress);
        }
        var next = new ConditionalWeakTable<Texture2D, DrawBinding>();
        int count = 0;
        foreach (var (native, choice) in pending)
        {
            if (choice.Target is not string path) { continue; }
            string key = (choice.Compress ? "C:" : "U:") + path;
            if (!residentPool.TryGetValue(key, out var replacement) || replacement.IsDisposed)
            {
                // Use the native decoder, including its selected compression mode. Ownership stays here.
                if (native.GraphicsDevice == null || native.GraphicsDevice.IsDisposed) { continue; }
                try
                {
                    using var stream = File.OpenRead(path);
                    replacement = TextureLoader.FromStream(stream, path, choice.Compress);
                }
                catch (Exception ex) { LegacyLogger.Warning($"Resident atlas {path}: {ex.Message}"); continue; }
                if (replacement == null) { continue; }
                RecordLoaded(path, replacement);
                residentPool[key] = replacement;
            }
            if (native.Width != replacement.Width || native.Height != replacement.Height) { continue; }
            next.Add(native, new DrawBinding(replacement, path));
            count++;
        }
        drawBindings = next;
        hasDrawBindings = count != 0;
    }

    internal static bool HasResidentBindings => hasDrawBindings;

    internal static void SelectDrawTexture(ref Texture2D texture)
    {
        if (hasDrawBindings && texture != null && drawBindings.TryGetValue(texture, out var bound) &&
            !bound.Borrowed.IsDisposed) { texture = bound.Borrowed; }
    }

    internal static void ObserveSubmission(Texture2D texture)
    {
        if (watchPaths != null && texture != null && origins.TryGetValue(texture, out var origin) &&
            watchPaths.Contains(origin.Path)) { submittedPaths.Add(origin.Path); }
    }

    private static void ClearDrawBindings()
    {
        hasDrawBindings = false;
        drawBindings = new();
        watchPaths = null;
        submittedPaths.Clear();
        foreach (var texture in residentPool.Values) { texture.Dispose(); }
        residentPool.Clear();
    }
}

[HarmonyPatch]
internal static class ResidentAtlasDrawPatch
{
    private static IEnumerable<MethodBase> TargetMethods() => typeof(SpriteBatch)
        .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
        .Where(m => m.Name == "Draw" && m.ReturnType == typeof(void) &&
            m.GetParameters().FirstOrDefault()?.ParameterType == typeof(Texture2D));
    private static void Prefix(ref Texture2D __0) => LegacySpriteManager.SelectDrawTexture(ref __0);
    private static void Postfix(Texture2D __0) => LegacySpriteManager.ObserveSubmission(__0);
}


// DeformableSprite sends its diffuse texture directly to a shader instead of SpriteBatch.
// Keep the original Sprite, UV buffers and native refcounts. Only the shader argument is borrowed.
[HarmonyPatch(typeof(DeformableSprite), nameof(DeformableSprite.Draw))]
internal static class ResidentDeformableDrawPatch
{
    internal static string Status { get; private set; } = "not bound";

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        var getter = AccessTools.PropertyGetter(typeof(Sprite), nameof(Sprite.Texture));
        var sites = Enumerable.Range(1, code.Count - 1).Where(i =>
            code[i-1].Calls(getter) && code[i].operand is MethodInfo m &&
            m.DeclaringType == typeof(EffectParameter) && m.Name == "SetValue" &&
            m.GetParameters() is [{ ParameterType: var t }] && (t == typeof(Texture2D) || t == typeof(Texture))).ToArray();
        if (sites.Length == 1)
        {
            code.Insert(sites[0], CodeInstruction.Call(typeof(ResidentDeformableDrawPatch), nameof(Borrow)));
            Status = "diffuse texture bound";
        }
        else { Status = $"vanilla fallback ({sites.Length} diffuse bindings)"; LegacyLogger.Warning(Status); }
        return code;
    }

    private static Texture2D Borrow(Texture2D native)
    {
        LegacySpriteManager.SelectDrawTexture(ref native);
        LegacySpriteManager.ObserveSubmission(native);
        return native;
    }
}

// Terrain batches retain their native textures in LevelWallVertexBuffer across content activation.
// BasicEffect has already selected the diffuse sampler at each of these immediate submissions.
[HarmonyPatch(typeof(LevelRenderer), nameof(LevelRenderer.RenderWalls), typeof(GraphicsDevice), typeof(Camera))]
internal static class ResidentLevelWallDrawPatch
{
    internal static string Status { get; private set; } = "not bound";

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        var draw = AccessTools.Method(typeof(GraphicsDevice), nameof(GraphicsDevice.DrawPrimitives),
            new[] { typeof(PrimitiveType), typeof(int), typeof(int) });
        var sites = code.Where(instruction => instruction.Calls(draw)).ToArray();
        if (sites.Length != 8)
        {
            Status = $"vanilla fallback ({sites.Length} terrain submissions)";
            LegacyLogger.Warning(Status);
            return code;
        }
        var submit = AccessTools.Method(typeof(ResidentLevelWallDrawPatch), nameof(Draw));
        foreach (var instruction in sites)
        {
            instruction.opcode = System.Reflection.Emit.OpCodes.Call;
            instruction.operand = submit;
        }
        Status = "terrain diffuse sampler bound";
        return code;
    }

    private static void Draw(GraphicsDevice device, PrimitiveType type, int start, int count)
    {
        if (!LegacySpriteManager.HasResidentBindings || device.Textures[0] is not Texture2D native)
        {
            device.DrawPrimitives(type, start, count);
            return;
        }
        var selected = native;
        LegacySpriteManager.SelectDrawTexture(ref selected);
        if (ReferenceEquals(selected, native))
        {
            device.DrawPrimitives(type, start, count);
            return;
        }
        device.Textures[0] = selected;
        try { device.DrawPrimitives(type, start, count); }
        finally { device.Textures[0] = native; }
    }
}
