using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using Barotrauma;
using BarotraumaLegacyRestoration.Core;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace BarotraumaLegacyRestoration.Menu;

internal static class LegacyWindowIconManager
{
    internal static readonly Type? Backend = typeof(GameWindow).Assembly.GetType("Microsoft.Xna.Framework.SdlGameWindow");
    private static readonly Type? Sdl = typeof(GameWindow).Assembly.GetType("Sdl");
    private static readonly FieldInfo? EngineIcon = Backend?.GetField("_icon", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo? SetIcon = Sdl?.GetNestedType("Window", BindingFlags.Public | BindingFlags.NonPublic)
        ?.GetField("SetIcon", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
    private static readonly FieldInfo? Free = Sdl?.GetField("FreeSurface", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
    private static readonly MethodInfo? ReadMemory = Sdl?.GetMethod("RwFromMem", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static,
        null, new[] { typeof(byte[]), typeof(int) }, null);
    private static readonly MethodInfo? LoadBitmap = Sdl?.GetMethod("LoadBMP_RW", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static,
        null, new[] { typeof(IntPtr), typeof(int) }, null);
    private static GameWindow? changed;
    private static bool requested;

    // SDL's Windows backend has no API to restore an absent _icon (the normal class/executable default).
    // We own only the new HICON. Previous per-window handles, including NULL, belong to their original owner.
    private static IntPtr hwnd, ownedIcon, previousSmall, previousBig;
    private const uint GetIcon = 0x007f, SetWindowIcon = 0x0080;
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr LoadImageW(IntPtr instance, string path, uint type, int width, int height, uint flags);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr SendMessageW(IntPtr window, uint message, IntPtr kind, IntPtr icon);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool DestroyIcon(IntPtr icon);

    private static void RestoreWindowsIcon(GameWindow window)
    {
        if (ownedIcon == IntPtr.Zero) { return; }
        if (hwnd != IntPtr.Zero && hwnd == window.Hwnd)
        {
            if (SendMessageW(hwnd, GetIcon, IntPtr.Zero, IntPtr.Zero) == ownedIcon)
                SendMessageW(hwnd, SetWindowIcon, IntPtr.Zero, previousSmall);
            if (SendMessageW(hwnd, GetIcon, (IntPtr)1, IntPtr.Zero) == ownedIcon)
                SendMessageW(hwnd, SetWindowIcon, (IntPtr)1, previousBig);
        }
        DestroyIcon(ownedIcon);
        hwnd = ownedIcon = previousSmall = previousBig = IntPtr.Zero;
        changed = null;
    }

    private static void ApplyWindows(GameWindow window)
    {
        if (window.Hwnd == IntPtr.Zero || (ownedIcon != IntPtr.Zero && window.Hwnd == hwnd)) { return; }
        RestoreWindowsIcon(window);
        var icon = LoadImageW(IntPtr.Zero, Path.Combine(LegacyPaths.LegacyUI, "WindowIcon.ico"), 1, 64, 64, 0x10);
        if (icon == IntPtr.Zero) { Warn("Windows could not load the original ICO."); return; }
        hwnd = window.Hwnd;
        previousSmall = SendMessageW(hwnd, SetWindowIcon, IntPtr.Zero, icon);
        previousBig = SendMessageW(hwnd, SetWindowIcon, (IntPtr)1, icon);
        ownedIcon = icon;
        changed = window;
    }

    internal static void BeforeWindowRecreated(GameWindow window)
    {
        if (OperatingSystem.IsWindows() && ownedIcon != IntPtr.Zero)
            MainThreadDispatcher.RunAndWait(() => RestoreWindowsIcon(window));
    }
    private static bool warned;

    internal static void SetEnabled(bool value) => MainThreadDispatcher.RunAndWait(() =>
    {
        requested = value;
        if (GameMain.Instance?.Window is { } window) { Apply(window, value); }
        if (!value) { changed = null; }
    });

    internal static void WindowCreated(GameWindow window)
    {
        if (requested) { MainThreadDispatcher.RunAndWait(() => Apply(window, true)); }
    }

    internal static void Apply(GameWindow window, bool enabled)
    {
        if (!enabled && !ReferenceEquals(changed, window)) { return; }
        try
        {
            if (OperatingSystem.IsWindows() && Backend?.IsInstanceOfType(window) == true)
            {
                if (enabled) { ApplyWindows(window); } else { RestoreWindowsIcon(window); }
                return;
            }
            if (Backend?.IsInstanceOfType(window) != true || window.Handle == IntPtr.Zero ||
                EngineIcon?.GetValue(window) is not IntPtr original || original == IntPtr.Zero ||
                SetIcon?.GetValue(null) is not Delegate set || Free?.GetValue(null) is not Delegate free ||
                ReadMemory == null || LoadBitmap == null)
            {
                Warn("No reversible SDL window icon binding on this backend.");
                return;
            }
            if (!enabled)
            {
                set.DynamicInvoke(window.Handle, original);
                changed = null;
                return;
            }
            var bytes = File.ReadAllBytes(Path.Combine(LegacyPaths.LegacyUI, "WindowIcon.bmp"));
            var pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            try
            {
                var stream = (IntPtr)ReadMemory.Invoke(null, new object[] { bytes, bytes.Length })!;
                if (stream == IntPtr.Zero) { Warn("SDL could not open the icon buffer."); return; }
                // freesrc=1 transfers the RWops to SDL_LoadBMP_RW. The engine retains its own original surface.
                var surface = (IntPtr)LoadBitmap.Invoke(null, new object[] { stream, 1 })!;
                if (surface == IntPtr.Zero) { Warn("SDL could not decode WindowIcon.bmp."); return; }
                try { set.DynamicInvoke(window.Handle, surface); changed = window; }
                finally { free.DynamicInvoke(surface); }
            }
            finally { pin.Free(); }
        }
        catch (Exception ex) { Warn(ex.GetBaseException().Message); }
    }

    private static void Warn(string message)
    {
        if (!warned) { warned = true; LegacyLogger.Warning("Window icon: " + message); }
    }
}

[HarmonyPatch]
internal static class LegacyWindowCreatedPatch
{
    private static MethodBase? TargetMethod() => LegacyWindowIconManager.Backend == null ? null :
        AccessTools.DeclaredMethod(LegacyWindowIconManager.Backend, "CreateWindow", Type.EmptyTypes);
    private static bool Prepare() => TargetMethod() != null;
    private static void Prefix(GameWindow __instance) => LegacyWindowIconManager.BeforeWindowRecreated(__instance);
    private static void Postfix(GameWindow __instance) => LegacyWindowIconManager.WindowCreated(__instance);
}
