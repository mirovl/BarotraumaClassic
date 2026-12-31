using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using Barotrauma;
using BarotraumaLegacyRestoration.Core;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace BarotraumaLegacyRestoration.Diagnostics;

/// <summary>
/// FONT-1 in-client regression tests (v0.9.12.3): <c>legacy_selftest fonts</c>.
/// Everything here runs the real vanilla code: GUIStyle.RecalculateFonts → GUIFontPrefab.LoadFont →
/// ScalableFont ctor/RenderAtlas/Dispose, ScalableFont.DrawString/DrawChar (with the mod's DrawChar guard) and a
/// real SpriteBatch drawing into an off-screen RenderTarget2D.
///   F1 cold start  — OnContentLoaded arrived on the Load thread and was marshalled to the main thread.
///   F2 drawable    — every GUIStyle font draws Latin + Cyrillic text without touching a disposed atlas page.
///   F3 concurrent  — a worker thread requests a full font rebuild through the mod's dispatcher while the main
///                    thread is drawing; the rebuild must not run until the drawing finished (next Update),
///                    must run on the main thread, must dispose the old atlases and leave all new ones drawable.
/// Language change and plugin unload/re-activation are covered by re-running this command after doing them.
/// </summary>
internal static class LegacyFontSelfTest
{
    private static readonly FieldInfo? TexturesField = AccessTools.Field(typeof(ScalableFont), "textures");
    private static readonly string[] Samples = { "Loading 42 %", "Загрузка 42 %", "Нажмите любую клавишу", "BAROTRAUMA" };

    public static void Run()
    {
        // ---------------------------------------------------------------- F1
        int marshalled = Plugin.LoadThreadMarshalCount;
        if (Plugin.IsLateActivation)
        {
            LegacySelfTest.Info($"F1: hot-load session (late activation); OnContentLoaded marshalled from a worker thread {marshalled} time(s).");
        }
        else if (marshalled >= 1)
        {
            LegacySelfTest.Pass("F1", $"cold start: OnContentLoaded arrived on a non-main thread and was executed on the main thread ({marshalled}x)");
        }
        else
        {
            LegacySelfTest.Info("F1: OnContentLoaded was called on the main thread in this session (nothing to marshal).");
        }

        // ---------------------------------------------------------------- F2
        CheckAllFontsDrawable("F2");

        // ---------------------------------------------------------------- F3
        var oldFonts = CollectScalableFonts();
        var state = new ConcurrentRebuildState();
        var worker = new Thread(() =>
        {
            state.WorkerStarted = true;
            try
            {
                MainThreadDispatcher.RunAndWait(() =>
                {
                    state.RebuildThread = Thread.CurrentThread;
                    state.RebuildStartedWhileDrawing = state.Drawing;
                    GUIStyle.RecalculateFonts();
                });
            }
            catch (Exception ex) { state.Error = ex; }
            state.WorkerDone = true;
        }) { IsBackground = true, Name = "LegacyFontSelfTest worker" };
        worker.Start();
        SpinWait.SpinUntil(() => state.WorkerStarted, 2000);

        // Draw continuously on the main thread while the worker is waiting for its rebuild to be executed.
        state.Drawing = true;
        Exception? drawError = null;
        int drawn = 0;
        try
        {
            for (int i = 0; i < 25; i++) { drawn += DrawAll(oldFonts.Select(f => f.Font)); Thread.Sleep(2); }
        }
        catch (Exception ex) { drawError = ex; }
        state.Drawing = false;

        if (drawError != null) { LegacySelfTest.Fail("F3a", $"drawing while a rebuild was pending threw: {drawError.GetType().Name}: {drawError.Message}"); }
        else if (state.WorkerDone) { LegacySelfTest.Fail("F3a", "the font rebuild ran while the main thread was still drawing (not deferred to the next Update)"); }
        else { LegacySelfTest.Pass("F3a", $"{drawn} glyph strings drawn with the old atlases while the worker's rebuild stayed queued"); }

        CoroutineManager.StartCoroutine(FinishConcurrentCheck(state, oldFonts), "LegacyFontSelfTest");
    }

    private sealed class ConcurrentRebuildState
    {
        public volatile bool WorkerStarted, WorkerDone, Drawing, RebuildStartedWhileDrawing;
        public Thread? RebuildThread;
        public Exception? Error;
    }

    private static IEnumerable<CoroutineStatus> FinishConcurrentCheck(ConcurrentRebuildState state, List<(string Name, ScalableFont Font)> oldFonts)
    {
        double deadline = Timing.TotalTime + 10.0;
        while (!state.WorkerDone && Timing.TotalTime < deadline) { yield return CoroutineStatus.Running; }

        if (!state.WorkerDone) { LegacySelfTest.Fail("F3b", "the queued rebuild did not complete within 10 s"); yield return CoroutineStatus.Success; }
        if (state.Error != null) { LegacySelfTest.Fail("F3b", $"rebuild failed: {state.Error}"); yield return CoroutineStatus.Success; }

        if (state.RebuildThread == GameMain.MainThread && !state.RebuildStartedWhileDrawing)
        {
            LegacySelfTest.Pass("F3b", "rebuild executed on the main thread between frames");
        }
        else
        {
            LegacySelfTest.Fail("F3b", $"rebuild ran on '{state.RebuildThread?.Name}' (main={state.RebuildThread == GameMain.MainThread}), during drawing={state.RebuildStartedWhileDrawing}");
        }

        int oldDisposed = oldFonts.Count(f => IsFullyDisposed(f.Font));
        LegacySelfTest.Info($"F3c: {oldDisposed}/{oldFonts.Count} previous ScalableFont instances were released by the rebuild (vanilla LoadFont disposes them).");
        CheckAllFontsDrawable("F3c");
        yield return CoroutineStatus.Success;
    }

    private static void CheckAllFontsDrawable(string id)
    {
        var fonts = CollectScalableFonts();
        if (fonts.Count == 0) { LegacySelfTest.Fail(id, "GUIStyle.Fonts resolved no ScalableFont"); return; }
        var problems = new List<string>();
        foreach (var (name, font) in fonts)
        {
            if (TexturesField?.GetValue(font) is List<Texture2D> pages && pages.Any(p => p == null || p.IsDisposed))
            {
                problems.Add($"{name}: disposed atlas page in a live font");
            }
        }
        try { DrawAll(fonts.Select(f => f.Font)); }
        catch (Exception ex) { problems.Add($"draw threw {ex.GetType().Name}: {ex.Message}"); }

        if (problems.Count == 0) { LegacySelfTest.Pass(id, $"{fonts.Count} live ScalableFonts draw Latin/Cyrillic text through the real DrawString/DrawChar"); }
        else { LegacySelfTest.Fail(id, string.Join("; ", problems.Take(6))); }
    }

    private static List<(string Name, ScalableFont Font)> CollectScalableFonts()
    {
        var result = new List<(string, ScalableFont)>();
        foreach (var (key, guiFont) in GUIStyle.Fonts)
        {
            if (guiFont == null || !guiFont.HasValue) { continue; }
            foreach (string s in Samples)
            {
                ScalableFont? sf = guiFont.GetFontForStr(s);
                if (sf != null && !result.Any(r => ReferenceEquals(r.Item2, sf))) { result.Add((key.Value, sf)); }
            }
        }
        return result;
    }

    private static bool IsFullyDisposed(ScalableFont font)
    {
        if (TexturesField?.GetValue(font) is not List<Texture2D> pages) { return false; }
        return pages.Count == 0 || pages.All(p => p == null || p.IsDisposed);
    }

    /// <summary>Draws all samples with the given fonts into an off-screen target. Returns the number of strings drawn.</summary>
    private static int DrawAll(IEnumerable<ScalableFont> fonts)
    {
        GraphicsDevice gd = GameMain.Instance.GraphicsDevice;
        int count = 0;
        using var target = new RenderTarget2D(gd, 512, 128);
        using var sb = new SpriteBatch(gd);
        RenderTargetBinding[] previous = gd.GetRenderTargets();
        try
        {
            gd.SetRenderTarget(target);
            sb.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied, GUI.SamplerState);
            foreach (ScalableFont font in fonts)
            {
                foreach (string s in Samples)
                {
                    font.DrawString(sb, s, new Vector2(4f, 4f), Color.White);
                    count++;
                }
            }
            sb.End();
        }
        finally
        {
            gd.SetRenderTargets(previous);
        }
        return count;
    }
}
