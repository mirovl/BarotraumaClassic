using System;
using System.Reflection;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Threading;
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.Sounds;
using BarotraumaLegacyRestoration.Core;
using HarmonyLib;

namespace BarotraumaLegacyRestoration.Audio;

/// <summary>
/// Defence in depth for the latent vanilla branch in ItemComponent.PlaySound(ActionType, Character)
/// (Barotrauma 1.15.38.1, ItemComponent.cs:337-346):
///
///   if (loopingSoundChannel != null &amp;&amp; loopingSoundChannel.Sound != loopingSound.RoundSound.Sound)
///   {   loopingSoundChannel.FadeOutAndDispose(); loopingSoundChannel = null; loopingSound = null;   }
///   if (loopingSoundChannel == null || !loopingSoundChannel.IsPlaying)
///       loopingSoundChannel = loopingSound.RoundSound.Sound.Play(...);   // NRE: loopingSound was just nulled
///
/// The root cause in this mod (RoundSound.Sound being reassigned during a round) is removed in
/// LegacyAudioManager. This guard only makes the method robust against any other mutator (other mods, future code):
/// on a mismatch it disposes the stale channel but keeps loopingSound, so vanilla restarts the loop with the
/// current Sound instead of dereferencing null. It does not replace the root-cause fix.
///
/// The finalizer records which item failed if the method still throws, and rethrows (never swallows).
/// </summary>
[HarmonyPatch(typeof(ItemComponent), nameof(ItemComponent.PlaySound), new[] { typeof(ActionType), typeof(Character) })]
internal static class ItemComponentSoundGuard
{
    // ItemSound is internal to Barotrauma: hold it as object and read ItemSound.RoundSound through a compiled accessor.
    internal static readonly AccessTools.FieldRef<ItemComponent, object?> LoopingSoundRef =
        AccessTools.FieldRefAccess<ItemComponent, object?>("loopingSound");
    private static readonly Func<object, RoundSound?>? GetItemSoundRoundSound = BuildRoundSoundGetter();
    internal static readonly AccessTools.FieldRef<ItemComponent, SoundChannel?> LoopingChannelRef =
        AccessTools.FieldRefAccess<ItemComponent, SoundChannel?>("loopingSoundChannel");

    /// <summary>False if the ItemSound layout of this game version is not recognised: the guard then stays out of the way.</summary>
    internal static bool Available => GetItemSoundRoundSound != null;

    private static Func<object, RoundSound?>? BuildRoundSoundGetter()
    {
        try
        {
            // Barotrauma 1.15.38.1: internal class Barotrauma.Items.Components.ItemSound { public readonly RoundSound RoundSound; }
            Type? itemSoundType = typeof(ItemComponent).Assembly.GetType("Barotrauma.Items.Components.ItemSound");
            FieldInfo? field = itemSoundType?.GetField("RoundSound", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (itemSoundType == null || field == null || field.FieldType != typeof(RoundSound))
            {
                LegacyLogger.Warning("ItemComponent sound guard disabled: ItemSound.RoundSound not found in this Barotrauma version.");
                return null;
            }
            var p = Expression.Parameter(typeof(object), "s");
            var body = Expression.Field(Expression.Convert(p, itemSoundType), field);
            return Expression.Lambda<Func<object, RoundSound?>>(body, p).Compile();
        }
        catch (Exception ex)
        {
            LegacyLogger.Warning($"ItemComponent sound guard disabled: {ex.Message}");
            return null;
        }
    }

    internal static RoundSound? RoundSoundOf(object? itemSound) =>
        itemSound == null || GetItemSoundRoundSound == null ? null : GetItemSoundRoundSound(itemSound);

    private static int mismatchInterventions;
    private static int nullSoundInterventions;
    private static int exceptionsObserved;
    private static readonly HashSet<string> ReportedItems = new(StringComparer.OrdinalIgnoreCase);

    public static int MismatchInterventions => Volatile.Read(ref mismatchInterventions);
    public static int NullSoundInterventions => Volatile.Read(ref nullSoundInterventions);
    public static int ExceptionsObserved => Volatile.Read(ref exceptionsObserved);

    private static bool Prefix(ItemComponent __instance)
    {
        if (!Available) { return true; }
        object? looping = LoopingSoundRef(__instance);
        if (looping == null) { return true; }

        Sound? current = RoundSoundOf(looping)?.Sound;
        SoundChannel? channel = LoopingChannelRef(__instance);
        if (current == null)
        {
            // Vanilla would dereference RoundSound.Sound (null) a few lines later. Stop the loop for this frame instead.
            if (channel != null)
            {
                channel.FadeOutAndDispose();
                LoopingChannelRef(__instance) = null;
            }
            LoopingSoundRef(__instance) = null;
            Interlocked.Increment(ref nullSoundInterventions);
            Report(__instance, "RoundSound.Sound was null");
            return false;
        }

        if (channel != null && !ReferenceEquals(channel.Sound, current))
        {
            channel.FadeOutAndDispose();
            LoopingChannelRef(__instance) = null; // loopingSound is kept → vanilla restarts the loop with `current`
            Interlocked.Increment(ref mismatchInterventions);
            Report(__instance, $"looping channel sound '{channel.Sound?.Filename}' != RoundSound.Sound '{current.Filename}'");
        }
        return true;
    }

    private static Exception? Finalizer(Exception? __exception, ItemComponent __instance)
    {
        if (__exception != null)
        {
            Interlocked.Increment(ref exceptionsObserved);
            try
            {
                object? looping = LoopingSoundRef(__instance);
                SoundChannel? channel = LoopingChannelRef(__instance);
                LegacyLogger.Warning(
                    $"ItemComponent.PlaySound threw {__exception.GetType().Name} on item '{__instance?.Item?.Prefab?.Identifier}' " +
                    $"(component {__instance?.GetType().Name}, loopingSound file '{RoundSoundOf(looping)?.Filename}', " +
                    $"RoundSound.Sound '{RoundSoundOf(looping)?.Sound?.Filename}', channel sound '{channel?.Sound?.Filename}').");
            }
            catch
            {
                // diagnostics must never mask the original exception
            }
        }
        return __exception;
    }

    private static void Report(ItemComponent component, string what)
    {
        string key = $"{component?.Item?.Prefab?.Identifier}/{component?.GetType().Name}";
        lock (ReportedItems)
        {
            if (ReportedItems.Count > 256 || !ReportedItems.Add(key)) { return; }
        }
        LegacyLogger.Warning($"ItemComponent.PlaySound guard intervened on '{key}': {what}.");
    }

    public static void ResetDiagnostics()
    {
        Volatile.Write(ref mismatchInterventions, 0);
        Volatile.Write(ref nullSoundInterventions, 0);
        Volatile.Write(ref exceptionsObserved, 0);
        lock (ReportedItems) { ReportedItems.Clear(); }
    }
}
