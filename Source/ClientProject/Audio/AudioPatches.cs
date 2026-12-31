using System;
using Barotrauma;
using Barotrauma.Sounds;
using BarotraumaLegacyRestoration.Configuration;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace BarotraumaLegacyRestoration.Audio;

[HarmonyPatch(typeof(SoundPlayer))]
internal static class AudioPatches
{
    [HarmonyPatch("UpdateMusic")]
    [HarmonyPrefix]
    private static bool UpdateMusicPrefix(float deltaTime)
    {
        if (!LegacyConfig.LegacyMusic) { return true; }
        return !LegacyAudioManager.UpdateLegacyMusic(deltaTime);
    }

    [HarmonyPatch("UpdateWaterAmbience")]
    [HarmonyPrefix]
    private static bool UpdateWaterAmbiencePrefix(float ambienceVolume, float deltaTime)
    {
        if (!LegacyConfig.LegacySounds)
        {
            LegacyAudioManager.StopLegacyWaterAmbience();
            return true;
        }
        return !LegacyAudioManager.TryUpdateLegacyWaterAmbience(ambienceVolume, deltaTime);
    }

    [HarmonyPatch(nameof(SoundPlayer.Update))]
    [HarmonyPostfix]
    private static void UpdatePostfix()
    {
        LegacyAudioManager.TickPendingAudio();
        if (Submarine.MainSub == null || Screen.Selected != GameMain.GameScreen)
        {
            LegacyAudioManager.StopLegacyWaterAmbience();
        }
    }

    [HarmonyPatch(nameof(SoundPlayer.GetSound), new[] { typeof(string) })]
    [HarmonyPrefix]
    private static bool GetSoundPrefix(string soundTag, ref Sound? __result)
    {
        if (!LegacyConfig.LegacySounds) { return true; }
        Sound? legacy = LegacyAudioManager.TryGetLegacyTaggedSound(soundTag);
        if (legacy != null)
        {
            __result = legacy;
            return false;
        }
        return true;
    }

    [HarmonyPatch(nameof(SoundPlayer.PlaySplashSound))]
    [HarmonyPrefix]
    private static bool PlaySplashSoundPrefix(Vector2 worldPosition, float strength)
    {
        if (!LegacyConfig.LegacySounds) { return true; }
        return !LegacyAudioManager.TryPlayLegacySplash(worldPosition, strength);
    }

    [HarmonyPatch(nameof(SoundPlayer.PlaySound), new[] { typeof(Sound), typeof(Vector2), typeof(float?), typeof(float?), typeof(float?), typeof(Hull), typeof(bool), typeof(bool) })]
    [HarmonyPrefix]
    private static void PlaySoundReplacementPrefix(ref Sound sound)
    {
        if (!LegacyConfig.LegacySounds || sound == null) { return; }
        // Sounds created for a RoundSound are never replaced at play time: ItemComponent stores the returned channel as
        // loopingSoundChannel and compares channel.Sound with RoundSound.Sound on every update (audit AUD-1).
        // RoundSounds already receive their Legacy file at creation (RoundSoundLegacyPatches).
        if (LegacyAudioManager.IsRoundSoundOwned(sound)) { return; }

        Sound? replacement = LegacyAudioManager.TryGetReadyLegacySoundReplacement(sound);
        if (replacement != null)
        {
            sound = replacement;
        }
    }
}

/// <summary>
/// Creation-time Legacy path substitution for RoundSound (audit AUD-1/AUD-2 root fix).
/// RoundSound.Load / RoundSound.Reload mark the thread; the SoundManager.LoadSound(string, bool) prefix then rewrites
/// the path vanilla is about to load. Vanilla constructs, caches and later disposes the Sound itself.
/// </summary>
[HarmonyPatch(typeof(RoundSound))]
internal static class RoundSoundLegacyPatches
{
    [HarmonyPatch(nameof(RoundSound.Load))]
    [HarmonyPrefix]
    private static void LoadPrefix(ContentXElement element, out string? __state)
    {
        string? original = null;
        try
        {
            original = (element?.GetAttributeContentPath("file") ?? element?.GetAttributeContentPath("sound"))?.FullPath;
        }
        catch
        {
            original = null;
        }
        __state = original;
        LegacyAudioManager.BeginRoundSoundLoad(original);
    }

    [HarmonyPatch(nameof(RoundSound.Load))]
    [HarmonyPostfix]
    private static void LoadPostfix(RoundSound? __result, string? __state)
    {
        LegacyAudioManager.OnRoundSoundLoaded(__result, __state);
    }

    [HarmonyPatch(nameof(RoundSound.Load))]
    [HarmonyFinalizer]
    private static Exception? LoadFinalizer(Exception? __exception)
    {
        LegacyAudioManager.EndRoundSoundLoad();
        return __exception;
    }

    [HarmonyPatch(nameof(RoundSound.Reload))]
    [HarmonyPrefix]
    private static void ReloadPrefix(RoundSound roundSound, out string? __state)
    {
        LegacyAudioManager.BeginRoundSoundReload(roundSound);
        __state = LegacyAudioManager.CurrentRoundSoundOriginalPath;
    }

    [HarmonyPatch(nameof(RoundSound.Reload))]
    [HarmonyPostfix]
    private static void ReloadPostfix(RoundSound roundSound, string? __state)
    {
        LegacyAudioManager.OnRoundSoundLoaded(roundSound, __state);
    }

    [HarmonyPatch(nameof(RoundSound.Reload))]
    [HarmonyFinalizer]
    private static Exception? ReloadFinalizer(Exception? __exception)
    {
        LegacyAudioManager.EndRoundSoundLoad();
        return __exception;
    }

    [HarmonyPatch(nameof(RoundSound.RemoveAllRoundSounds))]
    [HarmonyPostfix]
    private static void RemoveAllRoundSoundsPostfix()
    {
        LegacyAudioManager.OnAllRoundSoundsRemoved();
    }
}

[HarmonyPatch(typeof(SoundManager), nameof(SoundManager.LoadSound), new[] { typeof(string), typeof(bool) })]
internal static class SoundManagerLoadSoundRedirectPatch
{
    private static void Prefix(ref string filename)
    {
        LegacyAudioManager.RedirectRoundSoundFile(ref filename);
    }
}

[HarmonyPatch(typeof(SoundPrefab), MethodType.Constructor, new[] { typeof(ContentXElement), typeof(SoundsFile), typeof(bool) })]
internal static class SoundPrefabLegacyPatch
{
    private static void Postfix(SoundPrefab __instance)
    {
        LegacyAudioManager.OnSoundPrefabCreated(__instance);
    }
}

[HarmonyPatch(typeof(SoundPrefab), nameof(SoundPrefab.Dispose))]
internal static class SoundPrefabDisposeOwnershipPatch
{
    private static void Prefix(SoundPrefab __instance)
    {
        LegacyAudioManager.OnSoundPrefabDisposing(__instance);
    }
}
