using BarotraumaLegacyRestoration.Animation;
using BarotraumaLegacyRestoration.Configuration;

namespace BarotraumaLegacyRestoration.Core;

public sealed partial class Plugin
{
    partial void InitServer()
    {
        LegacyHumanoidAnimEngine.Init();
        LegacyConfig.AnySettingChanged += OnServerSettingChanged;
        LegacyLogger.Info("Server plugin side initialized (Legacy animation engine, turret, autopilot, reactor & gameplay server-authoritative hooks active).");
    }

    partial void OnContentLoadedServer()
    {
    }

    partial void DisposeServer()
    {
        LegacyConfig.AnySettingChanged -= OnServerSettingChanged;
        LegacyHumanoidAnimEngine.Dispose();
    }

    private static void OnServerSettingChanged(string id, bool value)
    {
        if (id == "legacy_animations")
        {
            LegacyHumanoidAnimEngine.OnSettingChanged(value);
        }
    }
}
