using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Xml.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.Sounds;
using BarotraumaLegacyRestoration.Configuration;
using BarotraumaLegacyRestoration.Core;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace BarotraumaLegacyRestoration.Audio;

/// <summary>
/// Restores Barotrauma Legacy's soundtrack, stark single-track music switching logic,
/// startup drone, two-layer water ambience, eerie underwater ambient sounds, splashes, footsteps,
/// damage sounds, and mapped Legacy item/weapon/machine/creature audio.
///
/// Ownership and lifecycle model (v0.9.12.2, remediation of audit AUD-1…AUD-5):
///
/// 1. RoundSound (item/character/status-effect sounds, including looping machine sounds)
///    The Legacy file path is substituted BEFORE vanilla creates the Sound (RoundSound.Load / RoundSound.Reload
///    → SoundManager.LoadSound redirect). The mod never assigns RoundSound.Sound. Vanilla owns these Sound objects and
///    disposes them in RoundSound.RemoveAllRoundSounds(). Because RoundSound.Sound never changes while a round is
///    running, vanilla ItemComponent.PlaySound's `loopingSoundChannel.Sound != loopingSound.RoundSound.Sound` branch
///    (which nulls loopingSound and then dereferences it) can no longer be reached through this mod.
///    The decision "Legacy or vanilla file" is a per-round snapshot: a change of legacy_sounds / legacy_sonar while
///    any RoundSound exists takes effect after RoundSound.RemoveAllRoundSounds() (end of round / leaving the editor).
///
/// 2. SoundPrefab (UI, damage, flow, splash, fire, zap … one-shot sounds)
///    The prefab's Sound is swapped at runtime to a mod-owned Sound from the mod cache. These sounds are never handed
///    to RoundSound. Before vanilla disposes a SoundPrefab its original Sound is put back (SoundPrefab.Dispose prefix),
///    so vanilla disposes only what it created and the mod disposes only what it created.
///    Water-ambience prefabs are never swapped (vanilla matches ambience channels by Sound reference).
///
/// 3. Mod cache (LoadedSounds): music, ambience, splashes, tagged sounds, SoundPrefab replacements, one-shot
///    replacements. Owned and disposed by the mod only (Dispose()).
/// </summary>
internal static class LegacyAudioManager
{
    private const float MusicLerpSpeed = 1.0f;
    private const float UpdateMusicInterval = 5.0f;

    private static readonly FieldInfo? RoundSoundsListField = AccessTools.Field(typeof(RoundSound), "roundSounds");
    private static readonly FieldInfo? SoundPrefabSoundField = AccessTools.Field(typeof(SoundPrefab), "<Sound>k__BackingField");
    private static readonly FieldInfo? GUISoundPrefabsField = ResolveStaticCollectionField("Barotrauma.GUISound", "GUISoundPrefabs");
    private static readonly FieldInfo? DamageSoundPrefabsField = ResolveStaticCollectionField("Barotrauma.DamageSound", "DamageSoundPrefabs");
    private static readonly FieldInfo? VanillaMusicChannelField = AccessTools.Field(typeof(SoundPlayer), "musicChannel");

    private static FieldInfo? ResolveStaticCollectionField(string typeName, string memberName)
    {
        Type? t = AccessTools.TypeByName(typeName);
        if (t == null) { return null; }
        const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        return t.GetField(memberName, Flags) ?? t.GetField($"<{memberName}>k__BackingField", Flags);
    }

    private sealed class LegacyMusicTrack
    {
        public readonly string FilePath;
        public readonly string Type;
        public Sound? Sound;

        public LegacyMusicTrack(string filePath, string type)
        {
            FilePath = filePath;
            Type = type;
        }
    }

    private static readonly List<LegacyMusicTrack> MusicTracks = new();
    private static LegacyMusicTrack? currentTrack;
    private static LegacyMusicTrack? targetTrack;
    private static SoundChannel? activeMusicChannel;
    private static float musicUpdateTimer;
    private static float currentMusicGain;

    // Path resolution tables: written only in Init()/Dispose() on the main thread, read-only otherwise
    // (also read from the content/round loading thread by the RoundSound path redirect).
    private static readonly Dictionary<string, List<string>> TagSoundPaths = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string> RelativePathToLegacyPath = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string> FilenameToLegacyPath = new(StringComparer.OrdinalIgnoreCase);
    private static readonly List<string> SplashPaths = new();
    private static readonly List<string> FlowPaths = new();
    private static readonly List<string> WaterAmbiencePaths = new();
    private static readonly List<(string FilePath, string DamageType, Vector2 Range, string RequiredTag)> DamageSoundEntries = new();

    // Mod-owned sound cache keyed by (fullPath + "|" + stream). NEVER handed to RoundSound.
    private static readonly object CacheSync = new();
    private static readonly Dictionary<string, Sound> LoadedSounds = new(StringComparer.OrdinalIgnoreCase);

    // ---------------- RoundSound: creation-time path substitution ----------------
    private static volatile bool roundPolicyLegacySounds;
    private static volatile bool roundPolicyLegacySonar;
    private static volatile bool roundPolicyChangePending;
    private static volatile bool roundPolicyInitialized;
    private static int roundSoundRedirectCount;
    // Weak tables: entries disappear with their RoundSound / Sound, so they cannot grow without bound (AUD-4).
    private static readonly ConditionalWeakTable<RoundSound, string> RoundSoundOriginalPaths = new();
    private static readonly ConditionalWeakTable<Sound, object> RoundSoundOwnedSounds = new();
    private static readonly object OwnedMarker = new();

    [ThreadStatic] private static int roundSoundLoadDepth;
    [ThreadStatic] private static string? roundSoundOriginalPath;

    // ---------------- SoundPrefab: runtime swap with explicit ownership ----------------
    private static readonly object PrefabSync = new();
    private static readonly ConcurrentQueue<SoundPrefab> NewSoundPrefabs = new();
    private static readonly Dictionary<SoundPrefab, Sound> OriginalSoundPrefabs = new();
    private static readonly Dictionary<SoundPrefab, Sound> InstalledSounds = new();
    private static int soundGeneration;
    private static readonly Dictionary<SoundPrefab, Sound> PendingSoundPrefabSwaps = new();

    private static readonly SoundChannel?[] WaterAmbienceChannels = new SoundChannel?[2];
    private static bool startupDronePending;
    private static bool startupDronePlayed;

    public static int MusicTrackCount => MusicTracks.Count;
    public static int RelativePathOverrideCount => RelativePathToLegacyPath.Count;
    public static int SoundOverrideCount => FilenameToLegacyPath.Count;
    /// <summary>Number of RoundSound loads redirected to a Legacy file since Init.</summary>
    public static int AppliedRoundSoundCount => Volatile.Read(ref roundSoundRedirectCount);
    public static int AppliedSoundPrefabCount { get { lock (PrefabSync) { return OriginalSoundPrefabs.Count(kv => SoundPrefabSoundField?.GetValue(kv.Key) != kv.Value); } } }
    public static int TrackedSoundPrefabCount { get { lock (PrefabSync) { return OriginalSoundPrefabs.Count; } } }
    public static int PendingSoundPrefabSwapCount { get { lock (PrefabSync) { return PendingSoundPrefabSwaps.Count; } } }
    public static int CachedSoundCount { get { lock (CacheSync) { return LoadedSounds.Count; } } }
    public static bool RoundPolicyLegacySounds => roundPolicyLegacySounds;
    public static bool RoundPolicyLegacySonar => roundPolicyLegacySonar;
    public static bool RoundPolicyChangePending => roundPolicyChangePending;

    public static void Init()
    {
        MusicTracks.Clear();
        TagSoundPaths.Clear();
        RelativePathToLegacyPath.Clear();
        FilenameToLegacyPath.Clear();
        SplashPaths.Clear();
        FlowPaths.Clear();
        WaterAmbiencePaths.Clear();
        DamageSoundEntries.Clear();
        lock (PrefabSync)
        {
            InstalledSounds.Clear();
            OriginalSoundPrefabs.Clear();
            PendingSoundPrefabSwaps.Clear();
        }
        while (NewSoundPrefabs.TryDequeue(out _)) { }
        startupDronePending = false;
        startupDronePlayed = false;
        musicUpdateTimer = 0f;
        currentMusicGain = 0f;
        Volatile.Write(ref roundSoundRedirectCount, 0);

        RegisterLegacyMusicTracks();
        RegisterLegacySoundTags();
        LoadSoundManifest();

        // Settings are registered before client modules initialize; snapshot the RoundSound policy now so
        // RoundSounds created during a hot-load round already follow it.
        roundPolicyLegacySounds = LegacyConfig.LegacySounds;
        roundPolicyLegacySonar = LegacyConfig.LegacySonar;
        roundPolicyChangePending = false;
        roundPolicyInitialized = true;

        LegacyLogger.Info($"LegacyAudioManager indexed {MusicTracks.Count} music tracks, {RelativePathToLegacyPath.Count} path-specific + {FilenameToLegacyPath.Count} filename sound overrides.");
    }

    public static void OnContentLoaded()
    {
        PreloadCoreTaggedSounds();
        ProcessNewSoundPrefabs();

        if (LegacyConfig.LegacySounds)
        {
            ApplyOrRestoreAllSoundPrefabs(true);
            if (!startupDronePlayed)
            {
                startupDronePending = true;
                TryPlayPendingStartupDrone();
            }
        }
        RequestRoundSoundPolicyUpdate("content loaded");
        if (LegacyConfig.LegacyMusic)
        {
            FadeOutModernMusic();
            musicUpdateTimer = 0f;
        }
    }

    public static void OnMusicSettingChanged(bool enabled)
    {
        if (enabled)
        {
            FadeOutModernMusic();
            musicUpdateTimer = 0f;
        }
        else
        {
            StopLegacyMusic();
            SoundPlayer.ForceMusicUpdate(immediate: true);
        }
    }

    public static void OnSoundsSettingChanged(bool enabled)
    {
        ApplyOrRestoreAllSoundPrefabs(enabled);
        if (!enabled)
        {
            StopLegacyWaterAmbience();
        }
        RequestRoundSoundPolicyUpdate("legacy_sounds changed");
    }

    public static void OnSonarAudioSettingChanged()
    {
        RequestRoundSoundPolicyUpdate("legacy_sonar changed");
    }

    /// <summary>
    /// Deferred post-load / hot-load audio refresh: picks up SoundPrefabs loaded late during package reload and fades
    /// already-playing modern menu music into the Legacy soundtrack. RoundSounds are never touched here.
    /// </summary>
    public static void OnHotLoadRefresh()
    {
        ProcessNewSoundPrefabs();
        if (LegacyConfig.LegacySounds)
        {
            ApplyOrRestoreAllSoundPrefabs(true);
        }
        RequestRoundSoundPolicyUpdate("hot-load refresh");
        if (LegacyConfig.LegacyMusic)
        {
            FadeOutModernMusic();
            musicUpdateTimer = 0f;
        }
    }

    // ======================================================================================
    // RoundSound policy (creation-time substitution)
    // ======================================================================================

    private static bool IsSonarPingSound(string? filename)
    {
        if (string.IsNullOrEmpty(filename)) { return false; }
        string name = Path.GetFileName(filename);
        return name.Equals("SonarPing.ogg", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("SonarPing2.ogg", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("SonarPingFar.ogg", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("SonarPingFar2.ogg", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Number of live vanilla RoundSounds. While it is non-zero, ItemComponents may hold looping channels.</summary>
    public static int LiveRoundSoundCount => RoundSoundsListField?.GetValue(null) is List<RoundSound> list ? list.Count : 0;

    /// <summary>
    /// Applies the current legacy_sounds / legacy_sonar values to future RoundSound loads. If any RoundSound exists,
    /// the change is deferred until RoundSound.RemoveAllRoundSounds() (end of round) so that no RoundSound created in
    /// the current round can disagree with another one created later in the same round.
    /// </summary>
    public static void RequestRoundSoundPolicyUpdate(string reason)
    {
        bool wantSounds = LegacyConfig.LegacySounds;
        bool wantSonar = LegacyConfig.LegacySonar;
        if (roundPolicyInitialized && wantSounds == roundPolicyLegacySounds && wantSonar == roundPolicyLegacySonar)
        {
            roundPolicyChangePending = false;
            return;
        }
        if (LiveRoundSoundCount > 0)
        {
            if (!roundPolicyChangePending)
            {
                LegacyLogger.Info($"Item/character sound change ({reason}) will apply from the next round: {LiveRoundSoundCount} RoundSounds are live in the current round.");
            }
            roundPolicyChangePending = true;
            return;
        }
        ApplyRoundSoundPolicyNow(reason);
    }

    private static void ApplyRoundSoundPolicyNow(string reason)
    {
        roundPolicyLegacySounds = LegacyConfig.LegacySounds;
        roundPolicyLegacySonar = LegacyConfig.LegacySonar;
        roundPolicyChangePending = false;
        roundPolicyInitialized = true;
        LegacyLogger.Info($"RoundSound policy ({reason}): Legacy item sounds={roundPolicyLegacySounds}, Legacy sonar pings={roundPolicyLegacySonar}.");
    }

    /// <summary>Called after vanilla RoundSound.RemoveAllRoundSounds(): the only point where no RoundSound is alive.</summary>
    public static void OnAllRoundSoundsRemoved()
    {
        if (roundPolicyChangePending ||
            roundPolicyLegacySounds != LegacyConfig.LegacySounds ||
            roundPolicyLegacySonar != LegacyConfig.LegacySonar)
        {
            ApplyRoundSoundPolicyNow("round ended");
        }
    }

    private static bool ShouldUseLegacyForRoundSound(string originalPath)
    {
        return IsSonarPingSound(originalPath) ? roundPolicyLegacySonar : roundPolicyLegacySounds;
    }

    /// <summary>RoundSound.Load prefix: marks the thread as being inside RoundSound creation.</summary>
    public static void BeginRoundSoundLoad(string? originalPath)
    {
        roundSoundLoadDepth++;
        roundSoundOriginalPath = originalPath;
    }

    /// <summary>RoundSound.Reload prefix: the original (vanilla) path is remembered even if the RoundSound uses a Legacy file.</summary>
    public static void BeginRoundSoundReload(RoundSound rs)
    {
        roundSoundLoadDepth++;
        roundSoundOriginalPath = rs != null && RoundSoundOriginalPaths.TryGetValue(rs, out string? orig) ? orig : rs?.Filename;
    }

    public static void EndRoundSoundLoad()
    {
        if (roundSoundLoadDepth > 0) { roundSoundLoadDepth--; }
        if (roundSoundLoadDepth == 0) { roundSoundOriginalPath = null; }
    }

    /// <summary>
    /// SoundManager.LoadSound(string, bool) prefix. Only acts while the current thread is inside RoundSound.Load/Reload.
    /// Rewrites the path vanilla is about to load to the Legacy (or back to the vanilla) file, so the RoundSound is
    /// born with its final Sound and vanilla owns it.
    /// </summary>
    public static void RedirectRoundSoundFile(ref string filename)
    {
        if (roundSoundLoadDepth <= 0 || string.IsNullOrEmpty(filename)) { return; }
        string original = roundSoundOriginalPath ?? filename;
        string target = original;
        if (ShouldUseLegacyForRoundSound(original) &&
            TryResolveLegacySoundPath(original, out string? legacyPath) && !string.IsNullOrEmpty(legacyPath))
        {
            target = legacyPath;
        }
        if (!string.Equals(target, filename, StringComparison.OrdinalIgnoreCase))
        {
            if (!ReferenceEquals(target, original)) { Interlocked.Increment(ref roundSoundRedirectCount); }
            filename = target;
        }
    }

    /// <summary>RoundSound.Load / Reload postfix: remember the vanilla path and mark the Sound as RoundSound-owned.</summary>
    public static void OnRoundSoundLoaded(RoundSound? rs, string? originalPath)
    {
        if (rs == null) { return; }
        if (!string.IsNullOrEmpty(originalPath) && !string.Equals(originalPath, rs.Filename, StringComparison.OrdinalIgnoreCase))
        {
            RoundSoundOriginalPaths.AddOrUpdate(rs, originalPath);
        }
        if (rs.Sound != null)
        {
            RoundSoundOwnedSounds.AddOrUpdate(rs.Sound, OwnedMarker);
        }
    }

    public static string? CurrentRoundSoundOriginalPath => roundSoundOriginalPath;

    public static bool TryGetRoundSoundOriginalPath(RoundSound rs, out string? originalPath)
    {
        return RoundSoundOriginalPaths.TryGetValue(rs, out originalPath);
    }

    /// <summary>True for any Sound created for a RoundSound. Such Sounds are never replaced by the mod at play time.</summary>
    public static bool IsRoundSoundOwned(Sound sound)
    {
        return sound != null && RoundSoundOwnedSounds.TryGetValue(sound, out _);
    }

    /// <summary>Returns true if the Sound is in the mod cache (mod-owned).</summary>
    public static bool IsModOwnedSound(Sound sound)
    {
        if (sound == null) { return false; }
        lock (CacheSync)
        {
            foreach (Sound s in LoadedSounds.Values)
            {
                if (ReferenceEquals(s, sound)) { return true; }
            }
        }
        return false;
    }

    public static void TickPendingAudio()
    {
        if (startupDronePending && !startupDronePlayed && LegacyConfig.LegacySounds)
        {
            TryPlayPendingStartupDrone();
        }

        if (Plugin.Stopping) { return; }
        ProcessNewSoundPrefabs();

        lock (PrefabSync)
        {
            if (PendingSoundPrefabSwaps.Count == 0) { return; }
            List<SoundPrefab>? done = null;
            foreach (var (prefab, legSound) in PendingSoundPrefabSwaps)
            {
                if (legSound.Disposed || !OriginalSoundPrefabs.ContainsKey(prefab))
                {
                    (done ??= new List<SoundPrefab>()).Add(prefab);
                    continue;
                }
                if (!legSound.Loading)
                {
                    if (!Plugin.Stopping && LegacyConfig.LegacySounds && SoundPrefabSoundField != null && ReferenceEquals(prefab.Sound, OriginalSoundPrefabs[prefab]))
                    {
                        SoundPrefabSoundField.SetValue(prefab, legSound);
                        InstalledSounds[prefab] = legSound;
                    }
                    (done ??= new List<SoundPrefab>()).Add(prefab);
                }
            }
            if (done != null)
            {
                foreach (SoundPrefab p in done) { PendingSoundPrefabSwaps.Remove(p); }
            }
        }
    }

    // ======================================================================================
    // SoundPrefab: runtime swap with explicit ownership
    // ======================================================================================

    /// <summary>SoundPrefab constructor postfix. May run on the content loading thread: only enqueue here.</summary>
    public static void OnSoundPrefabCreated(SoundPrefab? prefab)
    {
        if (prefab == null) { return; }
        lock (PrefabSync) { if (!Plugin.Stopping) { NewSoundPrefabs.Enqueue(prefab); } }
    }

    private static void ProcessNewSoundPrefabs()
    {
        if (NewSoundPrefabs.IsEmpty) { return; }
        bool enable = LegacyConfig.LegacySounds;
        while (NewSoundPrefabs.TryDequeue(out SoundPrefab? prefab))
        {
            if (prefab == null) { continue; }
            lock (PrefabSync)
            {
                if (Plugin.Stopping || !TryRegisterSoundPrefab(prefab)) { continue; }
                if (enable) { TryScheduleSoundPrefabSwap(prefab); }
            }
        }
    }

    private static bool IsSwappableSoundPrefab(SoundPrefab sp)
    {
        if (sp.Sound == null) { return false; }
        if (sp.GetType().Name == "BackgroundMusic") { return false; }
        string elementName = sp.ElementName.Value ?? string.Empty;
        // Vanilla SoundPlayer.UpdateWaterAmbience finds its looping channels by Sound reference; swapping would orphan them.
        if (elementName.StartsWith("waterambience", StringComparison.OrdinalIgnoreCase)) { return false; }
        string? rawPath = sp.SoundPath?.Value ?? sp.Sound.Filename;
        if (string.IsNullOrEmpty(rawPath)) { return false; }
        if (rawPath.Contains("BarotraumaLegacyRestoration", StringComparison.OrdinalIgnoreCase)) { return false; }
        if (rawPath.Contains("/Music/", StringComparison.OrdinalIgnoreCase) || rawPath.Contains("\\Music\\", StringComparison.OrdinalIgnoreCase)) { return false; }
        return true;
    }

    /// <summary>Caller holds PrefabSync.</summary>
    private static bool TryRegisterSoundPrefab(SoundPrefab sp)
    {
        if (OriginalSoundPrefabs.ContainsKey(sp)) { return true; }
        if (!IsSwappableSoundPrefab(sp)) { return false; }
        // A prefab is registered before the mod ever swaps it, so prefab.Sound is the vanilla-owned original.
        if (sp.Sound == null || sp.Sound.Disposed || IsModOwnedSound(sp.Sound)) { return false; }
        OriginalSoundPrefabs[sp] = sp.Sound;
        return true;
    }

    private static IEnumerable<SoundPrefab> EnumerateAllLiveSoundPrefabs()
    {
        var seen = new HashSet<SoundPrefab>();
        if (SoundPrefab.Prefabs != null)
        {
            foreach (SoundPrefab sp in SoundPrefab.Prefabs)
            {
                if (sp != null && seen.Add(sp)) { yield return sp; }
            }
        }
        if (GUISoundPrefabsField?.GetValue(null) is System.Collections.IEnumerable guiPrefabs)
        {
            foreach (object obj in guiPrefabs)
            {
                if (obj is SoundPrefab gsp && seen.Add(gsp)) { yield return gsp; }
            }
        }
        if (DamageSoundPrefabsField?.GetValue(null) is System.Collections.IEnumerable dmgPrefabs)
        {
            foreach (object obj in dmgPrefabs)
            {
                if (obj is SoundPrefab dsp && seen.Add(dsp)) { yield return dsp; }
            }
        }
        if (SoundPrefab.FlowSounds != null)
        {
            foreach (SoundPrefab sp in SoundPrefab.FlowSounds)
            {
                if (sp != null && seen.Add(sp)) { yield return sp; }
            }
        }
        if (SoundPrefab.SplashSounds != null)
        {
            foreach (SoundPrefab sp in SoundPrefab.SplashSounds)
            {
                if (sp != null && seen.Add(sp)) { yield return sp; }
            }
        }
    }

    /// <summary>
    /// enable=true: swap every registered prefab to its Legacy sound (async-safe).
    /// enable=false: restore only the exact references installed here. Never loads anything in that case (AUD-3).
    /// </summary>
    public static void ApplyOrRestoreAllSoundPrefabs(bool enable)
    {
        if (SoundPrefabSoundField == null) { return; }
        lock (PrefabSync)
        {
            PendingSoundPrefabSwaps.Clear();
            if (enable)
            {
                try
                {
                    foreach (SoundPrefab sp in EnumerateAllLiveSoundPrefabs())
                    {
                        TryRegisterSoundPrefab(sp);
                    }
                }
                catch (Exception ex)
                {
                    LegacyLogger.Warning($"ApplyOrRestoreAllSoundPrefabs enumeration error: {ex.Message}");
                }

                int swapped = 0;
                int queued = 0;
                foreach (SoundPrefab sp in OriginalSoundPrefabs.Keys.ToList())
                {
                    int res = TryScheduleSoundPrefabSwap(sp);
                    if (res == 1) { swapped++; }
                    else if (res == 2) { queued++; }
                }
                LegacyLogger.Info($"LegacyAudioManager SoundPrefab overrides (UI/Damage/Flow/Footsteps/Fire/Zap): {swapped} immediate, {queued} preloading.");
            }
            else
            {
                int restored = 0;
                foreach (var (sp, origSound) in OriginalSoundPrefabs)
                {
                    if (InstalledSounds.TryGetValue(sp, out var installed) && ReferenceEquals(sp.Sound, installed))
                    {
                        SoundPrefabSoundField.SetValue(sp, origSound);
                        restored++;
                    }
                }
                InstalledSounds.Clear();
                if (restored > 0)
                {
                    LegacyLogger.Info($"LegacyAudioManager restored {restored} vanilla SoundPrefab sounds.");
                }
            }
        }
    }

    /// <summary>Caller holds PrefabSync. 0 = no override, 1 = applied, 2 = queued until async decode finishes.</summary>
    private static int TryScheduleSoundPrefabSwap(SoundPrefab sp)
    {
        if (SoundPrefabSoundField == null) { return 0; }
        if (!OriginalSoundPrefabs.TryGetValue(sp, out Sound? original)) { return 0; }
        if (Plugin.Stopping || sp.Sound == null) { return 0; }
        if (!ReferenceEquals(sp.Sound, original))
        {
            return InstalledSounds.TryGetValue(sp, out var installed) && ReferenceEquals(sp.Sound, installed) ? 1 : 0;
        }
        string? rawPath = sp.SoundPath?.Value;
        if (string.IsNullOrEmpty(rawPath)) { rawPath = original.Filename; }
        if (!TryResolveLegacySoundPath(rawPath, out string? legacyPath) || string.IsNullOrEmpty(legacyPath)) { return 0; }

        Sound? legacySound = GetOrLoadSound(legacyPath, stream: original.Stream);
        if (legacySound == null || legacySound.Disposed) { return 0; }
        if (ReferenceEquals(sp.Sound, legacySound)) { return 1; }

        if (!legacySound.Loading)
        {
            SoundPrefabSoundField.SetValue(sp, legacySound);
            InstalledSounds[sp] = legacySound;
            return 1;
        }

        PendingSoundPrefabSwaps[sp] = legacySound;
        return 2;
    }

    /// <summary>
    /// SoundPrefab.Dispose prefix: give vanilla back the Sound it created before it disposes it, and forget the prefab.
    /// Prevents vanilla from disposing a mod-cached Legacy sound (AUD-2) and bounds the bookkeeping (AUD-4).
    /// </summary>
    public static void OnSoundPrefabDisposing(SoundPrefab sp)
    {
        if (sp == null) { return; }
        lock (PrefabSync)
        {
            PendingSoundPrefabSwaps.Remove(sp);
            if (OriginalSoundPrefabs.TryGetValue(sp, out Sound? original))
            {
                if (InstalledSounds.Remove(sp, out var installed) && SoundPrefabSoundField != null && ReferenceEquals(sp.Sound, installed))
                {
                    SoundPrefabSoundField.SetValue(sp, original);
                }
                OriginalSoundPrefabs.Remove(sp);
            }
        }
    }

    public static string NormalizeSoundRelativePath(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath)) { return string.Empty; }
        string norm = rawPath.Trim().Replace('\\', '/');
        int contentIdx = norm.LastIndexOf("/Content/", StringComparison.OrdinalIgnoreCase);
        if (contentIdx >= 0)
        {
            norm = norm.Substring(contentIdx + "/Content/".Length);
        }
        else if (norm.StartsWith("Content/", StringComparison.OrdinalIgnoreCase))
        {
            norm = norm.Substring("Content/".Length);
        }
        return norm.TrimStart('/');
    }

    public static bool TryResolveLegacySoundPath(string? rawPath, out string? legacyPath)
    {
        legacyPath = null;
        if (string.IsNullOrWhiteSpace(rawPath)) { return false; }
        string rel;
        try
        {
            // Game content paths are relative to the game directory. Scope both the exact and
            // basename fallback to the stock content tree before consulting the manifest.
            rel = Path.GetRelativePath("Content", rawPath.Replace('\\', '/')).Replace('\\', '/');
            if (Path.IsPathRooted(rel) || rel == ".." || rel.StartsWith("../", StringComparison.Ordinal)) { return false; }
        }
        catch (ArgumentException) { return false; }
        catch (IOException) { return false; }
        catch (NotSupportedException) { return false; }
        if (!RelativePathToLegacyPath.TryGetValue(rel, out var selected) &&
            !FilenameToLegacyPath.TryGetValue(Path.GetFileName(rel), out selected)) { return false; }
        if (Compatibility.CompatibilityManager.Active.IsProtectedAudio(rawPath)) { return false; }
        legacyPath = selected;
        return true;
    }

    private static void PreloadCoreTaggedSounds()
    {
        if (GameMain.SoundManager == null || GameMain.SoundManager.Disabled) { return; }

        if (TagSoundPaths.TryGetValue("startupsound", out var startList) && startList.Count > 0)
        {
            GetOrLoadSound(startList[0], stream: false);
        }
        foreach (string p in WaterAmbiencePaths)
        {
            GetOrLoadSound(p, stream: false);
        }
        foreach (string p in SplashPaths)
        {
            GetOrLoadSound(p, stream: false);
        }
        if (TagSoundPaths.TryGetValue("ambient", out var ambList))
        {
            foreach (string p in ambList)
            {
                GetOrLoadSound(p, stream: false);
            }
        }
    }

    private static void RegisterLegacyMusicTracks()
    {
        string musicDir = LegacyPaths.LegacyMusic;
        AddTrack(musicDir, "Simplex.ogg", "default");
        AddTrack(musicDir, "Tenebrous Brothers Carnival - Prelude.ogg", "default");
        AddTrack(musicDir, "The Descent.ogg", "endround");
        AddTrack(musicDir, "Road to Hell.ogg", "crewdead");
        AddTrack(musicDir, "Enter the Maze.ogg", "repair");
        AddTrack(musicDir, "Static Motion.ogg", "repair");
        AddTrack(musicDir, "Phantom From Space.ogg", "monster");
        AddTrack(musicDir, "Unseen Horrors.ogg", "monster");
        AddTrack(musicDir, "amb_JD_drone_clattering_machine.ogg", "deep");
        AddTrack(musicDir, "Controlled Chaos.ogg", "ruins");
        AddTrack(musicDir, "Controlled Chaos 2.ogg", "ruins");
    }

    private static void AddTrack(string musicDir, string filename, string type)
    {
        string full = Path.Combine(musicDir, filename);
        if (File.Exists(full))
        {
            MusicTracks.Add(new LegacyMusicTrack(full, type));
        }
    }

    private static void RegisterLegacySoundTags()
    {
        string snd = LegacyPaths.LegacySounds;

        AddTagFiles("startupsound", Path.Combine(snd, "startDrone.ogg"));
        AddTagFiles("implode", Path.Combine(snd, "Damage", "implode.ogg"));
        AddTagFiles("drown",
            Path.Combine(snd, "Water", "Drown1.ogg"),
            Path.Combine(snd, "Water", "Drown2.ogg"),
            Path.Combine(snd, "Water", "Drown3.ogg"),
            Path.Combine(snd, "Water", "Drown4.ogg"));
        AddTagFiles("drownmale",
            Path.Combine(snd, "Water", "Drown1.ogg"),
            Path.Combine(snd, "Water", "Drown2.ogg"),
            Path.Combine(snd, "Water", "Drown3.ogg"),
            Path.Combine(snd, "Water", "Drown4.ogg"));
        AddTagFiles("drownfemale",
            Path.Combine(snd, "Water", "Drown1.ogg"),
            Path.Combine(snd, "Water", "Drown2.ogg"),
            Path.Combine(snd, "Water", "Drown3.ogg"),
            Path.Combine(snd, "Water", "Drown4.ogg"));

        AddTagFiles("fire", Path.Combine(snd, "fire.ogg"));
        AddTagFiles("firemedium", Path.Combine(snd, "fire.ogg"));
        AddTagFiles("firelarge", Path.Combine(snd, "firelarge.ogg"));

        string itemsDir = LegacyPaths.LegacyItems;
        for (int i = 1; i <= 4; i++)
        {
            string z = Path.Combine(itemsDir, "Electricity", $"zap{i}.ogg");
            AddTagFiles("zap", z);
            AddTagFiles("zap_buzz", z);
        }

        AddTagFiles("impact_soft", Path.Combine(itemsDir, "Tools", "bump.ogg"));
        AddTagFiles("impact_metal_light",
            Path.Combine(itemsDir, "Tools", "bump.ogg"),
            Path.Combine(snd, "Damage", "StructureBlunt1.ogg"),
            Path.Combine(snd, "Damage", "StructureBlunt2.ogg"));
        AddTagFiles("impact_metal_heavy",
            Path.Combine(snd, "Damage", "StructureBlunt3.ogg"),
            Path.Combine(snd, "Damage", "StructureBlunt4.ogg"),
            Path.Combine(snd, "Damage", "StructureBlunt5.ogg"));

        for (int i = 0; i <= 9; i++)
        {
            string p = Path.Combine(snd, "Water", $"Splash{i}.ogg");
            if (File.Exists(p))
            {
                SplashPaths.Add(p);
                if (i <= 4) { AddTagFiles("footstep_water", p); }
            }
        }

        foreach (string f in new[] { "FlowSmall.ogg", "FlowMedium.ogg", "FlowLarge.ogg" })
        {
            string p = Path.Combine(snd, "Water", f);
            if (File.Exists(p)) { FlowPaths.Add(p); }
        }

        foreach (string f in new[] { "WaterAmbience1.ogg", "WaterAmbience2.ogg" })
        {
            string p = Path.Combine(snd, "Water", f);
            if (File.Exists(p)) { WaterAmbiencePaths.Add(p); }
        }

        AddTagFiles("footstep", Path.Combine(snd, "Footsteps", "step.ogg"));
        for (int i = 1; i <= 7; i++)
        {
            AddTagFiles("footstep_metal", Path.Combine(snd, "Footsteps", "Metal", $"metal-0{i}.ogg"));
        }
        for (int i = 1; i <= 3; i++)
        {
            string armorStep = Path.Combine(snd, "Footsteps", "Armor", $"armor-0{i}.ogg");
            AddTagFiles("footstep_armor", armorStep);
            AddTagFiles("footstep_armor_heavy", armorStep);
        }
        for (int i = 1; i <= 2; i++)
        {
            AddTagFiles("footstep_clown", Path.Combine(snd, "Footsteps", "Clown", $"clown-0{i}.ogg"));
        }

        for (int i = 1; i <= 13; i++)
        {
            AddTagFiles("ambient", Path.Combine(snd, "Ambient", $"Ambient{i}.ogg"));
        }
        for (int i = 1; i <= 3; i++)
        {
            AddTagFiles("ambient", Path.Combine(snd, "Ambient", $"DistantPod{i}.ogg"));
        }
        AddTagFiles("ambient", Path.Combine(snd, "Ambient", "GlacialMovement.ogg"));

        for (int i = 1; i <= 5; i++)
        {
            string p = Path.Combine(snd, "Damage", $"creak{i}.ogg");
            AddTagFiles("hull", p);
            AddDamageEntry(p, "Pressure", new Vector2(0f, 100f), "");
        }

        AddDamageEntry(Path.Combine(snd, "Damage", "StructureBlunt1.ogg"), "StructureBlunt", new Vector2(0f, 30f), "");
        AddDamageEntry(Path.Combine(snd, "Damage", "StructureBlunt2.ogg"), "StructureBlunt", new Vector2(20f, 30f), "");
        AddDamageEntry(Path.Combine(snd, "Damage", "StructureBlunt3.ogg"), "StructureBlunt", new Vector2(25f, 50f), "");
        AddDamageEntry(Path.Combine(snd, "Damage", "StructureBlunt4.ogg"), "StructureBlunt", new Vector2(25f, 50f), "");
        AddDamageEntry(Path.Combine(snd, "Damage", "StructureBlunt5.ogg"), "StructureBlunt", new Vector2(40f, 60f), "");
        AddDamageEntry(Path.Combine(snd, "Damage", "StructureBlunt6.ogg"), "StructureBlunt", new Vector2(40f, 70f), "");
        AddDamageEntry(Path.Combine(snd, "Damage", "StructureBlunt7.ogg"), "StructureBlunt", new Vector2(60f, 90f), "");
        AddDamageEntry(Path.Combine(snd, "Damage", "StructureBlunt8.ogg"), "StructureBlunt", new Vector2(60f, 90f), "");
        AddDamageEntry(Path.Combine(snd, "Damage", "StructureBlunt9.ogg"), "StructureBlunt", new Vector2(80f, 100f), "");
        AddDamageEntry(Path.Combine(snd, "Damage", "StructureBlunt10.ogg"), "StructureBlunt", new Vector2(80f, 100f), "");

        AddDamageEntry(Path.Combine(snd, "Damage", "GlassImpact1.ogg"), "StructureBlunt", new Vector2(0f, 10f), "glass");
        AddDamageEntry(Path.Combine(snd, "Damage", "GlassImpact2.ogg"), "StructureBlunt", new Vector2(5f, 15f), "glass");
        AddDamageEntry(Path.Combine(snd, "Damage", "GlassImpact3.ogg"), "StructureBlunt", new Vector2(10f, 20f), "glass");
        AddDamageEntry(Path.Combine(snd, "Damage", "GlassBreak1.ogg"), "StructureBlunt", new Vector2(20f, 50f), "glass");
        AddDamageEntry(Path.Combine(snd, "Damage", "GlassBreak2.ogg"), "StructureBlunt", new Vector2(25f, 80f), "glass");
        AddDamageEntry(Path.Combine(snd, "Damage", "GlassBreak3.ogg"), "StructureBlunt", new Vector2(50f, 100f), "glass");

        AddDamageEntry(Path.Combine(snd, "Damage", "StructureCrunch1.ogg"), "StructureSlash", new Vector2(0f, 40f), "");
        AddDamageEntry(Path.Combine(snd, "Damage", "StructureCrunch2.ogg"), "StructureSlash", new Vector2(5f, 70f), "");
        AddDamageEntry(Path.Combine(snd, "Damage", "StructureCrunch3.ogg"), "StructureSlash", new Vector2(5f, 70f), "");
        AddDamageEntry(Path.Combine(snd, "Damage", "StructureCrunch4.ogg"), "StructureSlash", new Vector2(25f, 100f), "");
        AddDamageEntry(Path.Combine(snd, "Damage", "StructureCrunch5.ogg"), "StructureSlash", new Vector2(25f, 100f), "");

        AddDamageEntry(Path.Combine(snd, "Damage", "LimbBlunt1.ogg"), "LimbBlunt", new Vector2(0f, 40f), "");
        AddDamageEntry(Path.Combine(snd, "Damage", "LimbBlunt2.ogg"), "LimbBlunt", new Vector2(0f, 40f), "");
        AddDamageEntry(Path.Combine(snd, "Damage", "LimbBlunt3.ogg"), "LimbBlunt", new Vector2(5f, 40f), "");
        AddDamageEntry(Path.Combine(snd, "Damage", "LimbBlunt4.ogg"), "LimbBlunt", new Vector2(25f, 75f), "");
        AddDamageEntry(Path.Combine(snd, "Damage", "LimbBlunt5.ogg"), "LimbBlunt", new Vector2(50f, 100f), "");

        AddDamageEntry(Path.Combine(snd, "Damage", "LimbSlash1.ogg"), "LimbSlash", new Vector2(0f, 40f), "");
        AddDamageEntry(Path.Combine(snd, "Damage", "LimbSlash2.ogg"), "LimbSlash", new Vector2(0f, 80f), "");
        AddDamageEntry(Path.Combine(snd, "Damage", "LimbSlash3.ogg"), "LimbSlash", new Vector2(40f, 100f), "");

        AddDamageEntry(Path.Combine(snd, "Damage", "HitArmor1.ogg"), "LimbArmor", new Vector2(5f, 80f), "");
        AddDamageEntry(Path.Combine(snd, "Damage", "HitArmor2.ogg"), "LimbArmor", new Vector2(5f, 80f), "");
        AddDamageEntry(Path.Combine(snd, "Damage", "HitArmor3.ogg"), "LimbArmor", new Vector2(40f, 100f), "");

        AddDamageEntry(Path.Combine(snd, "Damage", "HitClown1.ogg"), "LimbClown", new Vector2(0f, 40f), "");
        AddDamageEntry(Path.Combine(snd, "Damage", "HitClown2.ogg"), "LimbClown", new Vector2(0f, 40f), "");
        AddDamageEntry(Path.Combine(snd, "Damage", "HitClown3.ogg"), "LimbClown", new Vector2(25f, 75f), "");
        AddDamageEntry(Path.Combine(snd, "Damage", "HitClown4.ogg"), "LimbClown", new Vector2(50f, 100f), "");
    }

    private static void AddTagFiles(string tag, params string[] paths)
    {
        if (!TagSoundPaths.TryGetValue(tag, out var list))
        {
            list = new List<string>();
            TagSoundPaths[tag] = list;
        }
        foreach (string p in paths)
        {
            if (File.Exists(p)) { list.Add(p); }
        }
    }

    private static void AddDamageEntry(string path, string type, Vector2 range, string reqTag)
    {
        if (File.Exists(path))
        {
            DamageSoundEntries.Add((path, type, range, reqTag));
        }
    }

    private static void LoadSoundManifest()
    {
        string manifestPath = LegacyPaths.SoundManifestPath;
        if (!File.Exists(manifestPath)) { return; }

        try
        {
            XDocument doc = XDocument.Load(manifestPath);
            foreach (XElement el in doc.Descendants("Sound"))
            {
                string? modernPath = el.Attribute("modernPath")?.Value;
                string? fileName = el.Attribute("fileName")?.Value;
                string? relPath = el.Attribute("legacyPath")?.Value;
                if (string.IsNullOrWhiteSpace(relPath)) { continue; }
                if (relPath.StartsWith("Sounds/Music/", StringComparison.OrdinalIgnoreCase)) { continue; }
                string full = LegacyPaths.ResolveLegacy(relPath);
                if (!File.Exists(full)) { continue; }

                if (!string.IsNullOrWhiteSpace(modernPath))
                {
                    string normModern = NormalizeSoundRelativePath(modernPath);
                    if (!string.IsNullOrEmpty(normModern) && !RelativePathToLegacyPath.ContainsKey(normModern))
                    {
                        RelativePathToLegacyPath[normModern] = full;
                    }
                }

                if (!string.IsNullOrWhiteSpace(fileName) && !FilenameToLegacyPath.ContainsKey(fileName))
                {
                    FilenameToLegacyPath[fileName] = full;
                }
            }
        }
        catch (Exception ex)
        {
            LegacyLogger.Warning($"Failed to read sound_manifest.xml: {ex.Message}");
        }
    }

    private static Sound? GetOrLoadSound(string fullPath, bool stream = false)
    {
        if (GameMain.SoundManager == null || GameMain.SoundManager.Disabled) { return null; }
        if (!File.Exists(fullPath)) { return null; }

        int generation = System.Threading.Volatile.Read(ref soundGeneration);
        if (Plugin.Stopping) { return null; }
        string cacheKey = stream ? fullPath + "|S" : fullPath + "|B";
        lock (CacheSync)
        {
            if (LoadedSounds.TryGetValue(cacheKey, out Sound? cached))
            {
                if (!cached.Disposed) { return cached; }
                LoadedSounds.Remove(cacheKey);
            }
        }

        try
        {
            Sound loaded = GameMain.SoundManager.LoadSound(fullPath, stream);
            if (loaded != null)
            {
                lock (CacheSync)
                {
                    if (Plugin.Stopping || generation != soundGeneration)
                    {
                        loaded.Dispose();
                        return null;
                    }
                    if (LoadedSounds.TryGetValue(cacheKey, out Sound? raced) && !raced.Disposed)
                    {
                        if (!ReferenceEquals(loaded, raced)) { loaded.Dispose(); }
                        return raced;
                    }
                    LoadedSounds[cacheKey] = loaded;
                }
            }
            return loaded;
        }
        catch (Exception ex)
        {
            LegacyLogger.Warning($"Could not load Legacy sound '{fullPath}': {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Initiates loading if not yet cached, and returns the Sound ONLY once async OGG decode has finished (!Loading).
    /// Prevents Barotrauma's "Attempted to play sound while it was still loading" warning and null channel returns.
    /// </summary>
    private static Sound? GetReadySound(string fullPath, bool stream = false)
    {
        Sound? s = GetOrLoadSound(fullPath, stream);
        if (s == null || s.Disposed || s.Loading)
        {
            return null;
        }
        return s;
    }

    private static void TryPlayPendingStartupDrone()
    {
        if (TagSoundPaths.TryGetValue("startupsound", out var list) && list.Count > 0)
        {
            Sound? s = GetReadySound(list[0], stream: false);
            if (s != null)
            {
                startupDronePending = false;
                startupDronePlayed = true;
                s.Play(0.85f, SoundManager.SoundCategoryDefault);
            }
        }
        else
        {
            startupDronePending = false;
        }
    }

    public static bool UpdateLegacyMusic(float deltaTime)
    {
        if (!LegacyConfig.LegacyMusic || MusicTracks.Count == 0) { return false; }
        if (GameMain.SoundManager == null || GameMain.SoundManager.Disabled) { return true; }

        if (SoundPlayer.OverrideMusicType != Identifier.Empty && SoundPlayer.OverrideMusicDuration.HasValue)
        {
            SoundPlayer.OverrideMusicDuration -= deltaTime;
            if (SoundPlayer.OverrideMusicDuration <= 0.0f)
            {
                SoundPlayer.OverrideMusicType = Identifier.Empty;
                SoundPlayer.OverrideMusicDuration = null;
            }
        }

        musicUpdateTimer -= deltaTime;
        if (musicUpdateTimer <= 0.0f)
        {
            // Vanilla UpdateMusic is suppressed while Legacy music is active; periodically make sure no vanilla
            // music channel survived a ForceMusicUpdate or a settings switch (AUD-5: no longer per frame).
            FadeOutModernMusic();
            string musicType = GetLegacyMusicType();
            var suitable = MusicTracks.Where(t => t.Type.Equals(musicType, StringComparison.OrdinalIgnoreCase)).ToList();
            if (suitable.Count == 0)
            {
                suitable = MusicTracks.Where(t => t.Type == "default").ToList();
            }

            if (suitable.Count == 0)
            {
                targetTrack = null;
            }
            else if (currentTrack == null || !suitable.Contains(currentTrack))
            {
                targetTrack = suitable[Rand.Int(suitable.Count)];
            }
            musicUpdateTimer = UpdateMusicInterval;
        }

        bool mutedBySfx = false;
        for (int i = 0; i < 32; i++)
        {
            SoundChannel? ch = GameMain.SoundManager.GetSoundChannelFromIndex(SoundManager.SourcePoolIndex.Default, i);
            if (ch != null && ch.MuteBackgroundMusic && ch.IsPlaying)
            {
                mutedBySfx = true;
                break;
            }
        }

        if (targetTrack == null || currentTrack == null || targetTrack != currentTrack)
        {
            currentMusicGain = MathHelper.Lerp(currentMusicGain, 0.0f, MusicLerpSpeed * deltaTime);
            if (activeMusicChannel != null && activeMusicChannel.IsPlaying)
            {
                activeMusicChannel.Gain = currentMusicGain;
            }

            if (currentMusicGain < 0.015f || activeMusicChannel == null || !activeMusicChannel.IsPlaying)
            {
                activeMusicChannel?.Dispose();
                activeMusicChannel = null;
                currentTrack = targetTrack;

                if (currentTrack != null)
                {
                    currentTrack.Sound ??= GetOrLoadSound(currentTrack.FilePath, stream: true);
                    if (currentTrack.Sound != null && !currentTrack.Sound.Disposed && !currentTrack.Sound.Loading)
                    {
                        activeMusicChannel = currentTrack.Sound.Play(0.0f, SoundManager.SoundCategoryMusic);
                        if (activeMusicChannel != null)
                        {
                            activeMusicChannel.Looping = true;
                        }
                    }
                }
            }
        }
        else
        {
            if (activeMusicChannel == null || !activeMusicChannel.IsPlaying)
            {
                currentTrack.Sound ??= GetOrLoadSound(currentTrack.FilePath, stream: true);
                if (currentTrack.Sound != null && !currentTrack.Sound.Disposed && !currentTrack.Sound.Loading)
                {
                    activeMusicChannel = currentTrack.Sound.Play(0.0f, SoundManager.SoundCategoryMusic);
                    if (activeMusicChannel != null)
                    {
                        activeMusicChannel.Looping = true;
                    }
                }
            }

            float targetGain = mutedBySfx ? 0.0f : 0.85f;
            currentMusicGain = MathHelper.Lerp(currentMusicGain, targetGain, MusicLerpSpeed * deltaTime);
            if (activeMusicChannel != null)
            {
                activeMusicChannel.Gain = currentMusicGain;
            }
        }

        return true;
    }

    private static string GetLegacyMusicType()
    {
        if (!SoundPlayer.OverrideMusicType.IsEmpty)
        {
            string ov = SoundPlayer.OverrideMusicType.Value.ToLowerInvariant();
            if (ov.Contains("end")) { return "endround"; }
            if (ov.Contains("dead") || ov.Contains("gameover")) { return "crewdead"; }
            if (ov.Contains("ruin") || ov.Contains("wreck")) { return "ruins"; }
            if (ov.Contains("deep") || ov.Contains("abyss")) { return "deep"; }
            if (ov.Contains("monster") || ov.Contains("combat") || ov.Contains("boss")) { return "monster"; }
            if (ov.Contains("repair") || ov.Contains("flood")) { return "repair"; }
            return "default";
        }

        if (Screen.Selected != GameMain.GameScreen)
        {
            return "default";
        }

        if (Character.Controlled != null &&
            Level.Loaded?.Ruins != null &&
            Level.Loaded.Ruins.Any(r => r.Area.Contains(Character.Controlled.WorldPosition)))
        {
            return "ruins";
        }

        Submarine? targetSub = Character.Controlled?.Submarine;

        if ((targetSub != null && targetSub.AtDamageDepth) ||
            (Level.Loaded != null && GameMain.GameScreen?.Cam != null && GameMain.GameScreen.Cam.Position.Y < Level.Loaded.AbyssStart))
        {
            return "deep";
        }

        if (targetSub != null && !targetSub.Info.IsOutpost)
        {
            bool hasReactor = false;
            bool anyReactorActive = false;
            foreach (Item item in Item.ItemList)
            {
                if (item.Submarine != targetSub) { continue; }
                var reactor = item.GetComponent<Reactor>();
                if (reactor != null)
                {
                    hasReactor = true;
                    if (reactor.Temperature >= 1.0f) { anyReactorActive = true; }
                }
            }
            if (hasReactor && !anyReactorActive)
            {
                return "repair";
            }

            float floodedArea = 0f;
            float totalArea = 0f;
            foreach (Hull hull in Hull.HullList)
            {
                if (hull.Submarine != targetSub) { continue; }
                floodedArea += hull.WaterVolume;
                totalArea += hull.Volume;
            }
            if (totalArea > 0f && floodedArea / totalArea > 0.25f)
            {
                return "repair";
            }
        }

        float enemyDistThreshold = 5000.0f;
        if (targetSub != null)
        {
            enemyDistThreshold = Math.Max(enemyDistThreshold, Math.Max(targetSub.Borders.Width, targetSub.Borders.Height) * 2.0f);
        }
        float threshSq = enemyDistThreshold * enemyDistThreshold;

        foreach (Character c in Character.CharacterList)
        {
            if (c.IsDead || !c.Enabled) { continue; }
            if (c.AIController is not EnemyAIController enemyAI || !enemyAI.Enabled) { continue; }
            if (!enemyAI.AttackHumans && !enemyAI.AttackRooms) { continue; }

            if (targetSub != null)
            {
                if (Vector2.DistanceSquared(c.WorldPosition, targetSub.WorldPosition) < threshSq)
                {
                    return "monster";
                }
            }
            else if (Character.Controlled != null)
            {
                if (Vector2.DistanceSquared(c.WorldPosition, Character.Controlled.WorldPosition) < threshSq)
                {
                    return "monster";
                }
            }
        }

        return "default";
    }

    private static void FadeOutModernMusic()
    {
        // Cached FieldInfo (AUD-5): no per-call member lookup. Called on enable/track evaluation, not every frame.
        if (VanillaMusicChannelField?.GetValue(null) is not SoundChannel?[] channels) { return; }
        for (int i = 0; i < channels.Length; i++)
        {
            SoundChannel? ch = channels[i];
            if (ch != null && ch.IsPlaying)
            {
                ch.FadeOutAndDispose();
                channels[i] = null;
            }
        }
    }

    public static Sound? TryGetLegacyTaggedSound(string soundTag)
    {
        if (!LegacyConfig.LegacySounds || string.IsNullOrEmpty(soundTag)) { return null; }
        if (!TagSoundPaths.TryGetValue(soundTag, out var paths) || paths.Count == 0) { return null; }
        return GetReadySound(paths[Rand.Int(paths.Count)], stream: false);
    }

    public static Sound? TryGetReadyLegacySoundReplacement(Sound? originalSound)
    {
        if (!LegacyConfig.LegacySounds || originalSound == null) { return null; }
        string? file = originalSound.Filename;
        if (string.IsNullOrEmpty(file)) { return null; }
        if (file.Contains("BarotraumaLegacyRestoration", StringComparison.OrdinalIgnoreCase)) { return null; }

        if (TryResolveLegacySoundPath(file, out string? legacyPath) && !string.IsNullOrEmpty(legacyPath))
        {
            return GetReadySound(legacyPath, stream: originalSound.Stream);
        }
        return null;
    }

    public static bool TryPlayLegacySplash(Vector2 worldPosition, float strength)
    {
        if (!LegacyConfig.LegacySounds || SplashPaths.Count == 0) { return false; }
        int idx = MathHelper.Clamp((int)(strength + Rand.Range(-2, 2)), 0, SplashPaths.Count - 1);
        Sound? s = GetReadySound(SplashPaths[idx], stream: false);
        if (s == null) { return false; }
        SoundPlayer.PlaySound(s, worldPosition, 1.0f, 800.0f);
        return true;
    }

    public static bool TryUpdateLegacyWaterAmbience(float ambienceVolume, float deltaTime)
    {
        if (!LegacyConfig.LegacySounds || WaterAmbiencePaths.Count < 2) { return false; }
        if (GameMain.SoundManager == null || GameMain.SoundManager.Disabled || GameMain.GameScreen?.Cam == null) { return true; }

        float movementVolume = 0.0f;
        foreach (Submarine sub in Submarine.Loaded)
        {
            if (sub == null || sub.Removed) { continue; }
            float factor = (sub.Velocity == Vector2.Zero) ? 0.0f : MathHelper.Clamp(sub.Velocity.Length() / 10.0f, 0.0f, 1.0f);
            if (Character.Controlled == null || Character.Controlled.Submarine != sub)
            {
                float dist = Vector2.Distance(GameMain.GameScreen.Cam.WorldViewCenter, sub.WorldPosition);
                factor /= Math.Max(dist / 1000.0f, 1.0f);
            }
            movementVolume = Math.Max(movementVolume, factor);
        }

        UpdateAmbienceSlot(0, WaterAmbiencePaths[0], MathHelper.Clamp(ambienceVolume * (1.0f - movementVolume) * 0.75f, 0f, 1f), deltaTime);
        UpdateAmbienceSlot(1, WaterAmbiencePaths[1], MathHelper.Clamp(ambienceVolume * movementVolume * 0.75f, 0f, 1f), deltaTime);
        return true;
    }

    private static void UpdateAmbienceSlot(int index, string path, float targetGain, float deltaTime)
    {
        SoundChannel? ch = WaterAmbienceChannels[index];
        if (ch == null || !ch.IsPlaying)
        {
            if (targetGain < 0.01f) { return; }
            Sound? s = GetReadySound(path, stream: false);
            if (s == null) { return; }
            ch = s.Play(targetGain, SoundManager.SoundCategoryWaterAmbience);
            if (ch != null)
            {
                ch.Looping = true;
                WaterAmbienceChannels[index] = ch;
            }
        }
        else
        {
            ch.Gain = MathHelper.Lerp(ch.Gain, targetGain, Math.Min(1f, deltaTime * 2f));
            if (ch.Gain < 0.005f && targetGain < 0.01f)
            {
                ch.FadeOutAndDispose();
                WaterAmbienceChannels[index] = null;
            }
        }
    }

    public static void StopLegacyWaterAmbience()
    {
        for (int i = 0; i < WaterAmbienceChannels.Length; i++)
        {
            WaterAmbienceChannels[i]?.FadeOutAndDispose();
            WaterAmbienceChannels[i] = null;
        }
    }

    private static void StopLegacyMusic()
    {
        activeMusicChannel?.FadeOutAndDispose();
        activeMusicChannel = null;
        currentTrack = null;
        targetTrack = null;
        currentMusicGain = 0f;
    }

    public static void Dispose()
    {
        System.Threading.Interlocked.Increment(ref soundGeneration);
        startupDronePending = false;
        StopLegacyMusic();
        StopLegacyWaterAmbience();

        // 1. Restore only the prefab slots still owned by Classic (independent of current config, AUD-3).
        //    Nothing is loaded here.
        ApplyOrRestoreAllSoundPrefabs(false);
        lock (PrefabSync)
        {
            OriginalSoundPrefabs.Clear();
            PendingSoundPrefabSwaps.Clear();
        }
        while (NewSoundPrefabs.TryDequeue(out _)) { }

        // 2. RoundSounds are vanilla-owned (Legacy file substituted at creation). They are not touched: the files stay
        //    valid and vanilla disposes them at the end of the round. Future loads use vanilla paths (patches removed).
        roundPolicyInitialized = false;
        roundPolicyChangePending = false;

        // 3. Dispose only what the mod created. No vanilla container references these objects any more.
        List<Sound> toDispose;
        lock (CacheSync)
        {
            toDispose = LoadedSounds.Values.ToList();
            LoadedSounds.Clear();
        }
        foreach (Sound s in toDispose)
        {
            try { s.Dispose(); } catch (Exception ex) { LegacyLogger.Warning($"Disposing Legacy sound '{s.Filename}' failed: {ex.Message}"); }
        }
        foreach (LegacyMusicTrack t in MusicTracks) { t.Sound = null; }
        MusicTracks.Clear();
        TagSoundPaths.Clear();
        RelativePathToLegacyPath.Clear();
        FilenameToLegacyPath.Clear();
        SplashPaths.Clear();
        FlowPaths.Clear();
        WaterAmbiencePaths.Clear();
        DamageSoundEntries.Clear();
    }
}
