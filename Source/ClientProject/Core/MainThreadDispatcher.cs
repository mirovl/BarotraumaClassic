using System;
using System.Threading;
using Barotrauma;

namespace BarotraumaLegacyRestoration.Core;

/// <summary>
/// FONT-1 (v0.9.12.3): single entry point for running client work that mutates render state (fonts, sprite
/// textures, GUI trees) strictly between frames. Barotrauma drains <see cref="CrossThread"/> at the start of
/// GameMain.Update, never inside GameMain.Draw, so work queued here can never interleave with a SpriteBatch
/// that is currently drawing the loading screen or the menu.
/// </summary>
internal static class MainThreadDispatcher
{
    internal static bool IsMainThread =>
        GameMain.MainThread == null || Thread.CurrentThread == GameMain.MainThread;

    /// <summary>
    /// Runs <paramref name="action"/> on the main thread and waits for it. Runs inline when already on the
    /// main thread, or when the main thread no longer exists (process shutdown) so the caller can never hang.
    /// </summary>
    internal static void RunAndWait(Action action)
    {
        if (action == null) { return; }
        Thread? main = GameMain.MainThread;
        if (main == null || Thread.CurrentThread == main || !main.IsAlive)
        {
            action();
            return;
        }
        Exception? failure = null;
        CrossThread.RequestExecutionOnMainThread(() =>
        {
            try { action(); }
            catch (Exception ex) { failure = ex; }
        });
        if (failure != null)
        {
            throw new InvalidOperationException("Main-thread dispatched action failed", failure);
        }
    }
}
