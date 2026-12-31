using Barotrauma.Plugins;

namespace BarotraumaLegacyRestoration.Core;

internal static class Services
{
    public static IItemComponentRegistrar ItemComponentRegistrar => PluginServiceProvider.GetService<IItemComponentRegistrar>();
    public static IDebugConsole DebugConsole => PluginServiceProvider.GetService<IDebugConsole>();
    public static IHarmonyProvider HarmonyProvider => PluginServiceProvider.GetService<IHarmonyProvider>();
    public static ISimpleHookService HookService => PluginServiceProvider.GetService<ISimpleHookService>();
    public static ISettingsService SettingsService => PluginServiceProvider.GetService<ISettingsService>();
    public static IContentPackageRetrievalService ContentPackageRetrieval => PluginServiceProvider.GetService<IContentPackageRetrievalService>();
    public static IGameNetwork GameNetwork => PluginServiceProvider.GetService<IGameNetwork>();
}
