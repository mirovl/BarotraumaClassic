using Barotrauma;
using Barotrauma.Plugins;
using Microsoft.Xna.Framework;

namespace BarotraumaLegacyRestoration.Configuration;

internal sealed class DisplaySetting : StringSetting
{
    // Missing key in 1.9.1: respect a deliberate "always on" choice. An explicit
    // "native" must survive saving even when the previous toggle is still true.
    private const string Key = "classic_stamina_display";
    private const string Tag = "legacyrestoration.setting." + Key;

    internal DisplaySetting() : base(Key.ToIdentifier(), "auto", TextManager.Get(Tag))
    {
        ToolTip = TextManager.Get(Tag + ".tooltip");
        ShowInUI = true;
        SyncMode = SettingSyncMode.NoSync;
    }

    private static string Resolve(string value) => value switch
    {
        "native" or "hidden" or "bar" => value,
        _ => LegacyConfig.StaminaAlwaysSetting?.Value == true ? "bar" : "native"
    };
    internal string Mode => Resolve(Value);

    public override void CreateUI()
    {
        MainUI = new GUIFrame(new RectTransform((1f, 0.12f), null), null);
        var group = new GUILayoutGroup(new RectTransform(Vector2.One, MainUI.RectTransform));
        new GUITextBlock(new RectTransform((1f, 0.35f), group.RectTransform), Label);
        var list = new GUIDropDown(new RectTransform((1f, 0.65f), group.RectTransform), elementCount: 3)
        {
            ToolTip = ToolTip!
        };
        foreach (var mode in new[] { "native", "bar", "hidden" })
            list.AddItem(TextManager.Get("classicexertion.mode." + mode), mode);
        list.SelectItem(Resolve(PendingValue));
        bool refreshing = false;
        list.OnSelected = (_, item) =>
        {
            if (!refreshing && item is string mode) PendingValue = mode;
            return true;
        };
        list.OnAddedToGUIUpdateList = _ =>
        {
            list.Enabled = CanClientEdit;
            var mode = Resolve(PendingValue);
            if (list.SelectedData as string == mode) return;
            refreshing = true;
            list.SelectItem(mode);
            refreshing = false;
        };
    }
}
