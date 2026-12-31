using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.Sounds;
using BarotraumaLegacyRestoration.Audio;
using BarotraumaLegacyRestoration.Configuration;
using BarotraumaLegacyRestoration.Core;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace BarotraumaLegacyRestoration.Diagnostics;

/// <summary>
/// In-client self-tests (v0.9.12.2). They run the real game code in the running client:
///   legacy_selftest audio             — non-destructive audio ownership / policy checks (T-A2, T-A5, T-A6-lite, T-A7)
///   legacy_selftest audio destructive — additionally reproduces the ItemComponent.PlaySound mismatch on a live
///                                        looping item (T-A1). Only in a prepared test session.
///   legacy_selftest docking           — T-D1/T-D2/T-D3 on the current docked state (non-destructive)
///   legacy_selftest docking cycle     — undock + redock and re-check (T-D4). Only in a prepared test session.
/// A prepared test session is: not a campaign (sandbox / sub-editor test / mission mode), or a campaign whose save
/// file name contains "legacy_selftest".
/// </summary>
internal static class LegacySelfTest
{
    internal static void Out(string text, Color color) => Services.DebugConsole.NewMessage(text, color);
    internal static void Pass(string id, string detail) { Out($"[PASS] {id}: {detail}", Color.LightGreen); LegacyLogger.Info($"[SelfTest PASS] {id}: {detail}"); }
    internal static void Fail(string id, string detail) { Out($"[FAIL] {id}: {detail}", Color.OrangeRed); LegacyLogger.Warning($"[SelfTest FAIL] {id}: {detail}"); }
    internal static void Info(string text) { Out(text, Color.LightBlue); LegacyLogger.Info("[SelfTest] " + text); }

    public static bool IsPreparedTestSession(out string reason)
    {
        GameSession? session = GameMain.GameSession;
        if (session == null) { reason = "no game session"; return false; }
        if (session.Campaign == null) { reason = $"non-campaign session ({session.GameMode?.GetType().Name})"; return true; }
        string save = session.DataPath.SavePath ?? "";
        if (Path.GetFileName(save).Contains("legacy_selftest", StringComparison.OrdinalIgnoreCase))
        {
            reason = $"campaign save '{Path.GetFileName(save)}' is marked legacy_selftest";
            return true;
        }
        reason = $"campaign save '{Path.GetFileName(save)}' is not a prepared test campaign (its name must contain 'legacy_selftest')";
        return false;
    }

    public static void Run(string[] args)
    {
        string what = args.Length > 0 ? args[0].ToLowerInvariant() : "";
        bool destructive = args.Skip(1).Any(a => a.Equals("destructive", StringComparison.OrdinalIgnoreCase) || a.Equals("cycle", StringComparison.OrdinalIgnoreCase));
        switch (what)
        {
            case "audio":
                RunAudio(destructive);
                break;
            case "docking":
                RunDocking(destructive);
                break;
            case "fonts":
                LegacyFontSelfTest.Run();
                break;
            default:
                Out("Usage: legacy_selftest audio [destructive] | docking [cycle] | fonts", Color.Yellow);
                break;
        }
    }

    // =====================================================================================================
    // AUDIO
    // =====================================================================================================

    private static List<RoundSound> LiveRoundSounds()
    {
        FieldInfo? f = AccessTools.Field(typeof(RoundSound), "roundSounds");
        return (f?.GetValue(null) as List<RoundSound>)?.ToList() ?? new List<RoundSound>();
    }

    private static IEnumerable<(ItemComponent Component, object LoopingSound, SoundChannel? Channel)> LiveLoopingComponents()
    {
        foreach (Item item in Item.ItemList)
        {
            foreach (ItemComponent ic in item.Components)
            {
                object? ls = ItemComponentSoundGuard.LoopingSoundRef(ic);
                if (ls != null)
                {
                    yield return (ic, ls, ItemComponentSoundGuard.LoopingChannelRef(ic));
                }
            }
        }
    }

    private static void RunAudio(bool destructive)
    {
        Info("=== legacy_selftest audio ===");
        if (GameMain.SoundManager == null || GameMain.SoundManager.Disabled)
        {
            Fail("audio", "SoundManager is disabled; audio self-test cannot run.");
            return;
        }
        List<RoundSound> roundSounds = LiveRoundSounds();
        Info($"Live RoundSounds={roundSounds.Count}, policy legacySounds={LegacyAudioManager.RoundPolicyLegacySounds}, legacySonar={LegacyAudioManager.RoundPolicyLegacySonar}, pending={LegacyAudioManager.RoundPolicyChangePending}, " +
             $"redirects since init={LegacyAudioManager.AppliedRoundSoundCount}, guard interventions: mismatch={ItemComponentSoundGuard.MismatchInterventions}, null={ItemComponentSoundGuard.NullSoundInterventions}, exceptions={ItemComponentSoundGuard.ExceptionsObserved}");

        // AUD-2 ownership: no RoundSound may hold a mod-cached Sound.
        int modOwned = roundSounds.Count(rs => rs.Sound != null && LegacyAudioManager.IsModOwnedSound(rs.Sound));
        if (modOwned == 0) { Pass("AUD-2.ownership", $"0 of {roundSounds.Count} RoundSounds reference a mod-cached Sound (vanilla owns every RoundSound.Sound)"); }
        else { Fail("AUD-2.ownership", $"{modOwned} RoundSounds reference a mod-cached Sound"); }

        // Creation-time substitution consistency: every RoundSound follows the current round policy.
        int inconsistent = 0;
        foreach (RoundSound rs in roundSounds)
        {
            if (rs.Sound == null || rs.Filename == null) { continue; }
            string original = LegacyAudioManager.TryGetRoundSoundOriginalPath(rs, out string? orig) && orig != null ? orig : rs.Filename;
            bool isLegacyFile = rs.Filename.Contains("BarotraumaLegacyRestoration", StringComparison.OrdinalIgnoreCase);
            bool resolvable = LegacyAudioManager.TryResolveLegacySoundPath(original, out _);
            bool sonar = Path.GetFileName(original).StartsWith("SonarPing", StringComparison.OrdinalIgnoreCase);
            bool expectLegacy = resolvable && (sonar ? LegacyAudioManager.RoundPolicyLegacySonar : LegacyAudioManager.RoundPolicyLegacySounds);
            if (resolvable && isLegacyFile != expectLegacy) { inconsistent++; }
        }
        if (inconsistent == 0) { Pass("AUD-1.policy", "every live RoundSound uses the file chosen by the current round policy"); }
        else { Fail("AUD-1.policy", $"{inconsistent} RoundSounds disagree with the round policy"); }

        // T-A2: a setting change during a round must not touch any RoundSound.Sound.
        if (roundSounds.Count > 0)
        {
            var before = roundSounds.Select(rs => rs.Sound).ToList();
            bool startValue = LegacyConfig.LegacySounds;
            LegacyConfig.TryToggle("legacy_sounds", !startValue);
            bool pendingAfterToggle = LegacyAudioManager.RoundPolicyChangePending;
            LegacyConfig.TryToggle("legacy_sounds", startValue);
            int changed = roundSounds.Where((rs, i) => !ReferenceEquals(rs.Sound, before[i])).Count();
            int exceptions = 0;
            foreach (var (ic, _, _) in LiveLoopingComponents().ToList())
            {
                try { ic.PlaySound(ActionType.OnActive); }
                catch (Exception ex) { exceptions++; Fail("T-A2.playsound", $"{ic.Item.Prefab.Identifier}: {ex.GetType().Name}"); }
            }
            if (changed == 0 && pendingAfterToggle && exceptions == 0)
            {
                Pass("T-A2.deferred", $"legacy_sounds off/on during the round: 0 RoundSound.Sound changes, change was deferred to the next round, PlaySound on all live loops ok");
            }
            else
            {
                Fail("T-A2.deferred", $"changed={changed}, pendingAfterToggle={pendingAfterToggle}, exceptions={exceptions}");
            }
        }
        else
        {
            Info("T-A2 skipped: no live RoundSounds (start a round first).");
        }

        // T-A5: no SoundPrefab references a disposed Sound.
        int disposedPrefabs = SoundPrefab.Prefabs.Count(p => p.Sound != null && p.Sound.Disposed);
        if (disposedPrefabs == 0) { Pass("T-A5.prefabs", $"0 of {SoundPrefab.Prefabs.Count()} SoundPrefabs reference a disposed Sound (tracked={LegacyAudioManager.TrackedSoundPrefabCount}, swapped={LegacyAudioManager.AppliedSoundPrefabCount})"); }
        else { Fail("T-A5.prefabs", $"{disposedPrefabs} SoundPrefabs reference a disposed Sound"); }

        Info($"T-A7 bookkeeping: tracked prefabs={LegacyAudioManager.TrackedSoundPrefabCount}, pending prefab swaps={LegacyAudioManager.PendingSoundPrefabSwapCount}, mod cache={LegacyAudioManager.CachedSoundCount}. " +
             "Repeat after several rounds: none of these may grow with the number of rounds.");

        if (!destructive) { return; }
        if (!IsPreparedTestSession(out string reason))
        {
            Fail("T-A1", $"destructive test refused: {reason}");
            return;
        }
        Info($"T-A1 running in prepared session: {reason}");
        RunAudioMismatchReproduction();
    }

    /// <summary>
    /// T-A1: reproduces what v0.9.12.1 did (RoundSound.Sound reassigned while an item loop is active) on a live item and
    /// calls the real ItemComponent.PlaySound. With the guard the call must not throw and the loop must continue with
    /// the new Sound. The original Sound is restored afterwards.
    /// </summary>
    private static void RunAudioMismatchReproduction()
    {
        var target = LiveLoopingComponents().FirstOrDefault(c => c.Channel != null && ItemComponentSoundGuard.RoundSoundOf(c.LoopingSound)?.Sound != null);
        if (target.Component == null)
        {
            Fail("T-A1", "no item with an active looping sound channel found (stand next to a running pump/engine/reactor)");
            return;
        }
        RoundSound rs = ItemComponentSoundGuard.RoundSoundOf(target.LoopingSound)!;
        Sound original = rs.Sound!;
        Sound? alternate = null;
        int interventionsBefore = ItemComponentSoundGuard.MismatchInterventions;
        try
        {
            alternate = GameMain.SoundManager.LoadSound(original.Filename, original.Stream);
            rs.Sound = alternate;
            target.Component.PlaySound(ActionType.OnActive);
            object? loopAfter = ItemComponentSoundGuard.LoopingSoundRef(target.Component);
            SoundChannel? chAfter = ItemComponentSoundGuard.LoopingChannelRef(target.Component);
            bool ok = loopAfter != null && (chAfter == null || ReferenceEquals(chAfter.Sound, alternate)) &&
                      ItemComponentSoundGuard.MismatchInterventions == interventionsBefore + 1;
            if (ok) { Pass("T-A1", $"{target.Component.Item.Prefab.Identifier}: RoundSound.Sound swapped under a live loop, PlaySound did not throw, loop continued with the new Sound (guard intervened once)"); }
            else { Fail("T-A1", $"loopingSound kept={loopAfter != null}, channel uses new sound={chAfter == null || ReferenceEquals(chAfter?.Sound, alternate)}, guard interventions +{ItemComponentSoundGuard.MismatchInterventions - interventionsBefore}"); }
        }
        catch (Exception ex)
        {
            Fail("T-A1", $"ItemComponent.PlaySound threw {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            rs.Sound = original;
            try { target.Component.PlaySound(ActionType.OnActive); } catch { /* reported above if it happens */ }
            alternate?.Dispose();
        }
    }

    // =====================================================================================================
    // DOCKING
    // =====================================================================================================

    private static void RunDocking(bool cycle)
    {
        Info("=== legacy_selftest docking ===");
        Submarine? sub = Submarine.MainSub;
        if (sub == null) { Fail("docking", "no main submarine loaded"); return; }
        foreach (string line in LegacyDockingDiagnostics.BuildReport(sub)) { Info(line); }

        var c3 = LegacyDockingDiagnostics.CheckNoCollarButton(sub);
        Report(c3);

        DockingPort? port = LegacyDockingDiagnostics.PortsOf(sub).FirstOrDefault(p => p.Docked) ??
                            LegacyDockingDiagnostics.PortsOf(sub).FirstOrDefault(p => p.MainDockingPort);
        if (port == null) { Fail("docking", "the main submarine has no docking port"); return; }
        if (!port.Docked)
        {
            Info("Main submarine is not docked: dock at an outpost (or start the round docked) and run the command again for T-D1/T-D2.");
            return;
        }
        foreach (var c in LegacyDockingDiagnostics.CheckDockedInvariants(port)) { Report(c); }
        Report(LegacyDockingDiagnostics.CheckPathAcross(port));

        if (!cycle) { return; }
        if (!IsPreparedTestSession(out string reason))
        {
            Fail("T-D4", $"undock/redock cycle refused: {reason}");
            return;
        }
        Info($"T-D4 running in prepared session: {reason}");
        CoroutineManager.StartCoroutine(DockCycle(port), "LegacySelfTest.DockCycle");
    }

    private static void Report(LegacyDockingDiagnostics.Check c)
    {
        if (c.Passed) { Pass(c.Id, c.Detail); } else { Fail(c.Id, c.Detail); }
    }

    private static IEnumerable<CoroutineStatus> DockCycle(DockingPort port)
    {
        DockingPort? target = port.DockingTarget;
        if (target == null) { yield return CoroutineStatus.Success; }
        Info("T-D4: undocking...");
        port.Docked = false;
        float t = 0f;
        while (t < 3f) { t += CoroutineManager.DeltaTime; yield return CoroutineStatus.Running; }
        Door? door = port.Door;
        bool undockedOk = !port.Docked && port.DockingTarget == null && (door == null || !door.IsOpen);
        if (undockedOk) { Pass("T-D4.undock", $"undocked, hatch closed (isOpen={door?.IsOpen})"); }
        else { Fail("T-D4.undock", $"docked={port.Docked}, target={(port.DockingTarget != null)}, hatch open={door?.IsOpen}"); }

        Info("T-D4: docking again...");
        port.Docked = true;
        t = 0f;
        while (t < 4f && !port.IsLocked) { t += CoroutineManager.DeltaTime; yield return CoroutineStatus.Running; }
        t = 0f;
        while (t < 2f) { t += CoroutineManager.DeltaTime; yield return CoroutineStatus.Running; }
        foreach (var c in LegacyDockingDiagnostics.CheckDockedInvariants(port)) { Report(c with { Id = c.Id.Replace("T-D1", "T-D4") }); }
        Report(LegacyDockingDiagnostics.CheckPathAcross(port) with { Id = "T-D4.path" });
        Info("T-D4 finished. Save and reload the campaign manually, then run 'legacy_selftest docking' again (manual part of T-D4).");
        yield return CoroutineStatus.Success;
    }
}
