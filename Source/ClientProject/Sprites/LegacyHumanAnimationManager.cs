using BarotraumaLegacyRestoration.Animation;

namespace BarotraumaLegacyRestoration.Sprites;

/// <summary>
/// Thin client-side facade forwarding to the SharedProject <see cref="LegacyHumanoidAnimEngine"/>.
/// All legacy human animation replacement hooks (UpdateStanding, UpdateSwimming, UpdateClimbing,
/// HandIK, and reversible live ragdoll physics calibration) now run identically on both Client
/// and DedicatedServer via Harmony Prefix without mutating modern AnimationParams or layering
/// conflicting Postfix torques.
/// </summary>
internal static class LegacyHumanAnimationManager
{
    public static int StyledAnimCount => LegacyHumanoidAnimEngine.CalibratedRagdollCount;

    public static void Init()
    {
        LegacyHumanoidAnimEngine.Init();
    }

    public static void OnContentLoaded()
    {
    }

    public static void OnSettingChanged(bool enabled)
    {
        LegacyHumanoidAnimEngine.OnSettingChanged(enabled);
    }

    public static void ApplyToAllCached()
    {
    }

    public static void RestoreAll()
    {
        LegacyHumanoidAnimEngine.OnSettingChanged(false);
    }

    public static void Dispose()
    {
        LegacyHumanoidAnimEngine.Dispose();
    }
}
