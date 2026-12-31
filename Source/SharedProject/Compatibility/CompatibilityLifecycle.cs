using Barotrauma;
using HarmonyLib;

namespace BarotraumaLegacyRestoration.Compatibility;

[HarmonyPatch(typeof(ContentPackageManager.EnabledPackages), "SortContent")]
internal static class CompatibilityContentPatch
{
    private static void Postfix() => CompatibilityManager.AfterContentSort();
}

[HarmonyPatch(typeof(GameSession), nameof(GameSession.StartRound), typeof(LevelData), typeof(bool))]
internal static class CompatibilityRoundStartPatch
{
    private static void Prefix() { CompatibilityManager.RefreshPlan(); CompatibilityManager.BeginRound(); }

    private static void Finalizer(GameSession __instance, System.Exception? __exception)
    {
        if (__exception != null || !__instance.IsRunning) { CompatibilityManager.EndRound(); }
    }
}

[HarmonyPatch(typeof(GameSession), nameof(GameSession.EndRound))]
internal static class CompatibilityRoundEndPatch
{
    private static void Postfix()
    {
        Animation.LegacyHumanoidAnimEngine.ReleaseRound();
        CompatibilityManager.EndRound();
    }
}

#if CLIENT
[HarmonyPatch(typeof(Barotrauma.Networking.GameClient), "StartGame", typeof(Barotrauma.Networking.IReadMessage))]
internal static class CompatibilityClientStartPatch
{
    private static bool Prefix(Barotrauma.Networking.GameClient __instance,
        ref System.Collections.Generic.IEnumerable<CoroutineStatus> __result)
    {
        if (CompatibilityManager.CheckNetworkFileGroups() is not { } issue) { return true; }
        BarotraumaLegacyRestoration.Core.LegacyLogger.Warning(issue);
        __result = new[] { CoroutineStatus.Failure };
        __instance.Quit();
        return false;
    }
}
#endif
