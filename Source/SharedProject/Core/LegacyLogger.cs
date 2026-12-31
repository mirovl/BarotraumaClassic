using System;
using System.IO;
using Microsoft.Xna.Framework;

namespace BarotraumaLegacyRestoration.Core;

internal static class LegacyLogger
{
    private const string Prefix = "[Barotrauma Classic] ";
    private static readonly object FileLock = new();
    private static string? logFilePath;

    public static void Init(string? saveFolder)
    {
        if (string.IsNullOrWhiteSpace(saveFolder)) { return; }
        try
        {
            Directory.CreateDirectory(saveFolder);
            string side =
#if CLIENT
                "client";
#else
                "server";
#endif
            logFilePath = Path.Combine(saveFolder, $"legacy_restoration_{side}.log");
            File.WriteAllText(logFilePath, $"=== Barotrauma Classic ({side}) initialized at {DateTime.UtcNow:O} ==={Environment.NewLine}");
        }
        catch
        {
            logFilePath = null;
        }
    }

    public static void Info(string message)
    {
        string line = Prefix + message;
        try { Services.DebugConsole.NewMessage(line, new Color(160, 200, 225)); } catch { }
        WriteToFile("INFO", message);
    }

    // Only fixed operation names are keys. Never retain exception objects or player data.
    private static readonly System.Collections.Generic.HashSet<string> reportedFailures = new();

    public static void WarnOnce(string operation, Exception error)
    {
        lock (FileLock)
        {
            if (!reportedFailures.Add(operation)) { return; }
        }
        Warning($"{operation} failed ({error.GetType().Name}): {error.Message}");
    }

    public static void Warning(string message)
    {
        string line = Prefix + "WARN: " + message;
        try { Services.DebugConsole.AddWarning(line); } catch { }
        WriteToFile("WARN", message);
    }

    public static void Error(string message, Exception? ex = null)
    {
        string full = ex == null ? message : $"{message}: {ex.GetType().Name}: {ex.Message}";
        try { Services.DebugConsole.ThrowError(Prefix + full, ex); } catch { }
        WriteToFile("ERROR", ex == null ? message : $"{message}{Environment.NewLine}{ex}");
    }

    private static void WriteToFile(string level, string message)
    {
        string? path = logFilePath;
        if (path == null) { return; }
        try
        {
            lock (FileLock)
            {
                File.AppendAllText(path, $"[{DateTime.UtcNow:HH:mm:ss.fff}] [{level}] {message}{Environment.NewLine}");
            }
        }
        catch
        {
            // Never crash the game due to diagnostic logging.
        }
    }

    public static void Clear()
    {
        lock (FileLock) { reportedFailures.Clear(); }
        logFilePath = null;
    }
}
