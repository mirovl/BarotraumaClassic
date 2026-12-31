using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Barotrauma;
using BarotraumaLegacyRestoration.Configuration;
using BarotraumaLegacyRestoration.Core;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace BarotraumaLegacyRestoration.UI;

/// <summary>
/// Rebuilds Barotrauma's SettingsMenu into the authentic two-column Barotrauma Legacy SETTINGS window
/// (matching reference Image 9 and BarotraumaLegacy/GameSettings.cs lines 51-160) inside the iconic
/// notched dark-metallic UI_Atlas.png frame:
///   - Top centered bold "SETTINGS" header.
///   - Left column: Resolution dropdown, Display mode dropdown, Enable vertical sync tickbox,
///     Sound volume slider, Music volume slider, plus compact "Advanced..." and "Mods..." buttons
///     so EVERY modern graphics/audio/gameplay/mods setting remains 1 click away!
///   - Right column: Content package summary + 14-row Controls keybind list (click any keybox to rebind)
///     + glossy metallic "Apply" button bottom-right.
/// Zero virtual GUIComponent setters touched on uninitialized objects; cleanly switches to modern tabs on demand.
/// </summary>
internal static class LegacySettingsWindow
{
    private static readonly FieldInfo? MainFrameField = AccessTools.Field(AccessTools.TypeByName("Barotrauma.SettingsMenu"), "mainFrame");
    private static readonly FieldInfo? TabberField = AccessTools.Field(AccessTools.TypeByName("Barotrauma.SettingsMenu"), "tabber");
    private static readonly MethodInfo? SelectTabMethod = AccessTools.Method(AccessTools.TypeByName("Barotrauma.SettingsMenu"), "SelectTab");
    private static readonly MethodInfo? CloseMethod = AccessTools.Method(AccessTools.TypeByName("Barotrauma.SettingsMenu"), "Close");

    // A settings screen can outlive the package which supplied its button delegates.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GUIFrame, Action> Detach = new();

    internal static void Release()
    {
        ResetMode();
        foreach (var entry in Detach) { entry.Value(); }
        Detach.Clear();
    }

    private static bool advancedModeRequested;
    private static InputType? activeRebindInput;
    private static GUITextBox? activeRebindBox;

    private static readonly InputType[] LegacyControlOrder =
    {
        InputType.Select,
        InputType.Use,
        InputType.Aim,
        InputType.Up,
        InputType.Down,
        InputType.Left,
        InputType.Right,
        InputType.Attack,
        InputType.Run,
        InputType.Crouch,
        InputType.Chat,
        InputType.RadioChat,
        InputType.Command,
        InputType.Ragdoll
    };

    public static void ResetMode()
    {
        advancedModeRequested = false;
        activeRebindInput = null;
        activeRebindBox = null;
    }

    public static bool TryApplyLegacyTwoColumnSettings(object? settingsMenu)
    {
        if (!LegacyConfig.LegacyUI || settingsMenu == null) { return false; }
        if (advancedModeRequested) { return false; }

        try
        {
            if (MainFrameField?.GetValue(settingsMenu) is not GUIFrame mainFrame) { return false; }

            // If user explicitly navigated directly to Mods / ModSettings / ExtraContent (e.g. from Main Menu "Mods"),
            // honor that modern tab cleanly without hiding it!
            PropertyInfo? currentTabProp = settingsMenu.GetType().GetProperty("CurrentTab", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            string curTabName = currentTabProp?.GetValue(settingsMenu)?.ToString() ?? string.Empty;
            if (curTabName is "Mods" or "ModSettings" or "ExtraContent" or "Dlc")
            {
                return false;
            }

            // Already built for this SettingsMenu instance?
            if (mainFrame.FindChild(c => c.UserData as string == "LegacyTwoColumnSettingsRoot") != null)
            {
                return true;
            }

            // Hide modern tabbed children (kept alive so clicking "Advanced..." restores them instantly!)
            var modernChildren = mainFrame.Children.ToList();
            GUIFrame? overlay = null;
            var hidden = modernChildren.Where(c => c.Visible).ToArray();
            void RemoveOverlay()
            {
                if (overlay != null && overlay.Parent == mainFrame) { mainFrame.RemoveChild(overlay); }
                foreach (var child in hidden)
                {
                    if (child.Parent == mainFrame && !child.Visible) { child.Visible = true; }
                }
            }
            Detach.Add(mainFrame, RemoveOverlay);
            foreach (var child in hidden) { child.Visible = false; }

            // Compact centered notched Legacy SETTINGS dimensions (Image 9: ~540x530 scaled!)
            int boxW = Math.Min(GameMain.GraphicsWidth - 80, GUI.IntScale(560f));
            int boxH = Math.Min(GameMain.GraphicsHeight - 80, GUI.IntScale(555f));
            if (mainFrame.RectTransform != null)
            {
                mainFrame.RectTransform.RelativeSize = Vector2.Zero;
                mainFrame.RectTransform.MinSize = new Point(boxW, boxH);
                mainFrame.RectTransform.MaxSize = new Point(boxW, boxH);
                mainFrame.RectTransform.NonScaledSize = new Point(boxW, boxH);
                mainFrame.RectTransform.SetPosition(Anchor.Center, Pivot.Center);
                mainFrame.RectTransform.RecalculateChildren(true);
            }

            var root = new GUIFrame(new RectTransform(new Vector2(0.88f, 0.88f), mainFrame.RectTransform, Anchor.Center), style: null, color: Color.Transparent)
            {
                UserData = "LegacyTwoColumnSettingsRoot",
                CanBeFocused = false
            };

            overlay = root;
            GameSettings.Config workingCfg = GameSettings.CurrentConfig;
            int innerW = (int)(boxW * 0.88f);
            int col1X = GUI.IntScale(4f);
            int col1W = GUI.IntScale(205f);
            int col2X = GUI.IntScale(235f);
            int col2W = Math.Max(GUI.IntScale(235f), innerW - col2X - GUI.IntScale(4f));
            Color lblCol = new Color(172, 188, 204);

            // Top centered bold SETTINGS header (exact Image 9!)
            new GUITextBlock(
                new RectTransform(new Point(innerW, GUI.IntScale(32f)), root.RectTransform, Anchor.TopCenter)
                {
                    AbsoluteOffset = new Point(0, GUI.IntScale(2f))
                },
                TextManager.Get("Settings").ToUpper(),
                textColor: new Color(195, 212, 226),
                font: GUIStyle.LargeFont,
                textAlignment: Alignment.Center)
            {
                CanBeFocused = false
            };

            // ==================== LEFT COLUMN ====================
            int y = GUI.IntScale(48f);

            // 1. Resolution
            new GUITextBlock(new RectTransform(new Point(col1W, GUI.IntScale(20f)), root.RectTransform, Anchor.TopLeft) { AbsoluteOffset = new Point(col1X, y) },
                TextManager.Get("Resolution"), lblCol, GUIStyle.SmallFont, Alignment.CenterLeft);
            y += GUI.IntScale(20f);

            var resDD = new GUIDropDown(new RectTransform(new Point(col1W, GUI.IntScale(26f)), root.RectTransform, Anchor.TopLeft) { AbsoluteOffset = new Point(col1X, y) },
                elementCount: 8, style: "GUIDropDown");
            var seenModes = new HashSet<(int, int)>();
            foreach (DisplayMode mode in GraphicsAdapter.DefaultAdapter.SupportedDisplayModes.OrderByDescending(m => m.Width).ThenByDescending(m => m.Height))
            {
                if (mode.Width < 1024 || mode.Height < 540 || !seenModes.Add((mode.Width, mode.Height))) { continue; }
                resDD.AddItem($"{mode.Width}x{mode.Height}", new Point(mode.Width, mode.Height));
                if (mode.Width == workingCfg.Graphics.Width && mode.Height == workingCfg.Graphics.Height)
                {
                    resDD.SelectItem(new Point(mode.Width, mode.Height));
                }
            }
            resDD.OnSelected = (_, ud) =>
            {
                if (ud is Point pt)
                {
                    workingCfg.Graphics.Width = pt.X;
                    workingCfg.Graphics.Height = pt.Y;
                }
                return true;
            };

            y += GUI.IntScale(40f);
            // 2. Display mode
            new GUITextBlock(new RectTransform(new Point(col1W, GUI.IntScale(20f)), root.RectTransform, Anchor.TopLeft) { AbsoluteOffset = new Point(col1X, y) },
                TextManager.Get("DisplayMode"), lblCol, GUIStyle.SmallFont, Alignment.CenterLeft);
            y += GUI.IntScale(20f);

            var modeDD = new GUIDropDown(new RectTransform(new Point(col1W, GUI.IntScale(26f)), root.RectTransform, Anchor.TopLeft) { AbsoluteOffset = new Point(col1X, y) },
                elementCount: 3, style: "GUIDropDown");
            modeDD.AddItem(TextManager.Get("Fullscreen"), WindowMode.Fullscreen);
            modeDD.AddItem(TextManager.Get("Windowed"), WindowMode.Windowed);
            modeDD.AddItem(TextManager.Get("BorderlessWindowed"), WindowMode.BorderlessWindowed);
            modeDD.SelectItem(workingCfg.Graphics.DisplayMode);
            modeDD.OnSelected = (_, ud) =>
            {
                if (ud is WindowMode wm) { workingCfg.Graphics.DisplayMode = wm; }
                return true;
            };

            y += GUI.IntScale(46f);
            // 3. Enable vertical sync
            var vsyncTick = new GUITickBox(new RectTransform(new Point(col1W, GUI.IntScale(24f)), root.RectTransform, Anchor.TopLeft) { AbsoluteOffset = new Point(col1X, y) },
                TextManager.Get("EnableVSync"))
            {
                Selected = workingCfg.Graphics.VSync,
                OnSelected = tb =>
                {
                    workingCfg.Graphics.VSync = tb.Selected;
                    return true;
                }
            };
            _ = vsyncTick;

            y += GUI.IntScale(56f);
            // 4. Sound volume slider
            new GUITextBlock(new RectTransform(new Point(col1W, GUI.IntScale(20f)), root.RectTransform, Anchor.TopLeft) { AbsoluteOffset = new Point(col1X, y) },
                TextManager.Get("SoundVolume"), lblCol, GUIStyle.SmallFont, Alignment.CenterLeft);
            y += GUI.IntScale(22f);
            var soundSlider = new GUIScrollBar(new RectTransform(new Point(GUI.IntScale(175f), GUI.IntScale(18f)), root.RectTransform, Anchor.TopLeft) { AbsoluteOffset = new Point(col1X, y) },
                barSize: 0.12f, style: "GUISlider")
            {
                BarScroll = MathHelper.Clamp(workingCfg.Audio.SoundVolume, 0f, 1f),
                Step = 0.05f,
                OnMoved = (_, scroll) =>
                {
                    workingCfg.Audio.SoundVolume = MathHelper.Clamp(scroll, 0f, 1f);
                    return true;
                }
            };
            _ = soundSlider;

            y += GUI.IntScale(32f);
            // 5. Music volume slider
            new GUITextBlock(new RectTransform(new Point(col1W, GUI.IntScale(20f)), root.RectTransform, Anchor.TopLeft) { AbsoluteOffset = new Point(col1X, y) },
                TextManager.Get("MusicVolume"), lblCol, GUIStyle.SmallFont, Alignment.CenterLeft);
            y += GUI.IntScale(22f);
            var musicSlider = new GUIScrollBar(new RectTransform(new Point(GUI.IntScale(175f), GUI.IntScale(18f)), root.RectTransform, Anchor.TopLeft) { AbsoluteOffset = new Point(col1X, y) },
                barSize: 0.12f, style: "GUISlider")
            {
                BarScroll = MathHelper.Clamp(workingCfg.Audio.MusicVolume, 0f, 1f),
                Step = 0.05f,
                OnMoved = (_, scroll) =>
                {
                    workingCfg.Audio.MusicVolume = MathHelper.Clamp(scroll, 0f, 1f);
                    return true;
                }
            };
            _ = musicSlider;

            string artChoice=Sprites.ArtPreferences.Variant;
            new GUITextBlock(new RectTransform(new Point(col1W, GUI.IntScale(18f)),root.RectTransform,Anchor.TopLeft)
                { AbsoluteOffset=new Point(col1X,GUI.IntScale(330f)) },ClassicText.Get("art.profile","Texture profile"),lblCol,GUIStyle.SmallFont,Alignment.CenterLeft);
            var artProfiles=new GUIDropDown(new RectTransform(new Point(col1W,GUI.IntScale(26f)),root.RectTransform,Anchor.TopLeft)
                { AbsoluteOffset=new Point(col1X,GUI.IntScale(351f)) },elementCount:4,style:"GUIDropDown");
            foreach(string choice in new[]{"Authentic","Hybrid","Hybrid-Gentle","Vanilla"})
                artProfiles.AddItem(choice=="Hybrid-Gentle"?ClassicText.Get("art.gentle","Hybrid (gentle)"):choice,choice);
            artProfiles.SelectItem(artChoice);
            artProfiles.OnSelected=(_,data)=>{if(data is string choice)artChoice=choice;return true;};

            // Compact modern-access buttons at bottom of Left Column (Advanced Settings + Legacy Mod Options!)
            int btnY = GUI.IntScale(385f);
            var advBtn = new GUIButton(new RectTransform(new Point(GUI.IntScale(185f), GUI.IntScale(26f)), root.RectTransform, Anchor.TopLeft) { AbsoluteOffset = new Point(col1X, btnY) },
                TextManager.Get("Advanced").Fallback("Advanced Settings..."), style: "GUIButton")
            {
                OnClicked = (_, _) =>
                {
                    SwitchToModernAdvancedSettings(settingsMenu, mainFrame, root, modernChildren, targetTab: null);
                    return true;
                }
            };
            _ = advBtn;

            var modCfgBtn = new GUIButton(new RectTransform(new Point(GUI.IntScale(185f), GUI.IntScale(26f)), root.RectTransform, Anchor.TopLeft) { AbsoluteOffset = new Point(col1X, btnY + GUI.IntScale(34f)) },
                TextManager.Get("settingstab.modsettings").Fallback("Mod / Legacy Settings"), style: "GUIButton")
            {
                OnClicked = (_, _) =>
                {
                    SwitchToModernAdvancedSettings(settingsMenu, mainFrame, root, modernChildren, targetTab: "ModSettings");
                    return true;
                }
            };
            _ = modCfgBtn;

            // ==================== RIGHT COLUMN ====================
            int ry = GUI.IntScale(48f);

            // 1. Content package summary (with click-through to Mods tab!)
            new GUITextBlock(new RectTransform(new Point(col2W, GUI.IntScale(20f)), root.RectTransform, Anchor.TopLeft) { AbsoluteOffset = new Point(col2X, ry) },
                TextManager.Get("ContentPackage"), lblCol, GUIStyle.SmallFont, Alignment.CenterLeft);
            ry += GUI.IntScale(20f);

            string corePackName = ContentPackageManager.EnabledPackages.Core?.Name ?? "Vanilla";
            int regCount = ContentPackageManager.EnabledPackages.Regular.Count;
            var packBtn = new GUIButton(new RectTransform(new Point(col2W, GUI.IntScale(26f)), root.RectTransform, Anchor.TopLeft) { AbsoluteOffset = new Point(col2X, ry) },
                ClassicText.Format("settings.packages", "{0} (+{1} mods)", corePackName, regCount), Alignment.Left, style: "GUITextBox")
            {
                ToolTip = TextManager.Get("settingstab.mods"),
                OnClicked = (_, _) =>
                {
                    SwitchToModernAdvancedSettings(settingsMenu, mainFrame, root, modernChildren, targetTab: "Mods");
                    return true;
                }
            };
            _ = packBtn;

            ry += GUI.IntScale(38f);
            // 2. Controls header + 14 classic Legacy keybind rows (exact Image 9!)
            new GUITextBlock(new RectTransform(new Point(col2W, GUI.IntScale(20f)), root.RectTransform, Anchor.TopLeft) { AbsoluteOffset = new Point(col2X, ry) },
                TextManager.Get("Controls"), lblCol, GUIStyle.SmallFont, Alignment.CenterLeft);
            ry += GUI.IntScale(24f);

            int keyLabelW = GUI.IntScale(106f);
            int keyBoxW = Math.Max(GUI.IntScale(115f), col2W - keyLabelW);
            int keyRowH = GUI.IntScale(22f);

            foreach (InputType inputType in LegacyControlOrder)
            {
                string displayName = TextManager.Get(inputType == InputType.Command ? "inputtype.creworders" : "inputtype." + inputType).Fallback(inputType.ToString()).Value;
                new GUITextBlock(new RectTransform(new Point(keyLabelW, keyRowH), root.RectTransform, Anchor.TopLeft) { AbsoluteOffset = new Point(col2X, ry) },
                    displayName + ":", lblCol, GUIStyle.SmallFont, Alignment.CenterLeft);

                string curBind = workingCfg.KeyMap.Bindings.TryGetValue(inputType, out KeyOrMouse? km) && km != null ? km.ToString() : TextManager.Get("none").Fallback("None").Value;
                var keyBox = new GUITextBox(new RectTransform(new Point(keyBoxW, keyRowH - 2), root.RectTransform, Anchor.TopLeft) { AbsoluteOffset = new Point(col2X + keyLabelW, ry) },
                    curBind, font: GUIStyle.SmallFont, style: "GUITextBox")
                {
                    UserData = inputType
                };
                InputType capturedType = inputType;
                keyBox.OnSelected += (tb, _) =>
                {
                    activeRebindInput = capturedType;
                    activeRebindBox = tb;
                    tb.Text = "...";
                };
                ry += keyRowH;
            }

            // Key-capture poller hosted cleanly inside root (zero coroutine leaks!)
            new GUICustomComponent(new RectTransform(Point.Zero, root.RectTransform), (_, _) => { }, (_, _) =>
            {
                if (!activeRebindInput.HasValue || activeRebindBox == null) { return; }
                if (!activeRebindBox.Selected)
                {
                    activeRebindInput = null;
                    activeRebindBox = null;
                    return;
                }

                KeyOrMouse? captured = null;
                if (PlayerInput.PrimaryMouseButtonClicked() && !activeRebindBox.Rect.Contains(PlayerInput.MousePosition))
                {
                    captured = new KeyOrMouse(MouseButton.PrimaryMouse);
                }
                else if (PlayerInput.SecondaryMouseButtonClicked())
                {
                    captured = new KeyOrMouse(MouseButton.SecondaryMouse);
                }
                else
                {
                    Keys[] pressed = PlayerInput.GetKeyboardState.GetPressedKeys();
                    if (pressed.Length > 0 && pressed[0] != Keys.Escape)
                    {
                        captured = new KeyOrMouse(pressed[0]);
                    }
                    else if (pressed.Contains(Keys.Escape))
                    {
                        activeRebindBox.Deselect();
                        activeRebindInput = null;
                        activeRebindBox = null;
                        return;
                    }
                }

                if (captured != null)
                {
                    workingCfg.KeyMap.Bindings = workingCfg.KeyMap.Bindings.SetItem(activeRebindInput.Value, captured);
                    activeRebindBox.Text = captured.ToString();
                    activeRebindBox.Deselect();
                    activeRebindInput = null;
                    activeRebindBox = null;
                }
            })
            {
                CanBeFocused = false
            };

            // Bottom-right metallic "Apply" & "Close" buttons (exact Image 9!)
            var closeBtn = new GUIButton(
                new RectTransform(new Point(GUI.IntScale(92f), GUI.IntScale(26f)), root.RectTransform, Anchor.BottomRight)
                {
                    AbsoluteOffset = new Point(GUI.IntScale(112f), GUI.IntScale(2f))
                },
                TextManager.Get("Close"),
                style: "GUIButton")
            {
                OnClicked = (_, _) =>
                {
                    CloseMethod?.Invoke(settingsMenu, null);
                    return true;
                }
            };
            _ = closeBtn;

            var applyBtn = new GUIButton(
                new RectTransform(new Point(GUI.IntScale(104f), GUI.IntScale(26f)), root.RectTransform, Anchor.BottomRight)
                {
                    AbsoluteOffset = new Point(0, GUI.IntScale(2f))
                },
                TextManager.Get("ApplySettingsButton").Fallback("Apply"),
                style: "GUIButton")
            {
                OnClicked = (_, _) =>
                {
                    bool gfxChanged =
                        workingCfg.Graphics.Width != GameSettings.CurrentConfig.Graphics.Width ||
                        workingCfg.Graphics.Height != GameSettings.CurrentConfig.Graphics.Height ||
                        workingCfg.Graphics.DisplayMode != GameSettings.CurrentConfig.Graphics.DisplayMode ||
                        workingCfg.Graphics.VSync != GameSettings.CurrentConfig.Graphics.VSync;

                    if(artChoice!=Sprites.ArtPreferences.Variant){
                        try{Sprites.ArtPreferences.Configure(new[]{artChoice.Split('-')[0],artChoice=="Hybrid-Gentle"?"gentle":"normal"});}
                        catch(Exception ex){LegacyLogger.Warning("Art profile: "+ex.Message);}
                    }
                    GameSettings.SetCurrentConfig(in workingCfg);
                    GameSettings.SaveCurrentConfig();
                    if (gfxChanged)
                    {
                        GameMain.Instance?.ApplyGraphicsSettings();
                    }
                    mainFrame.Flash(new Color(85, 190, 125));
                    return true;
                }
            };
            _ = applyBtn;

            root.RectTransform.RecalculateChildren(true);
            LegacyUIStyleManager.RefreshComponentTree(root, new HashSet<GUIComponent>());
            return true;
        }
        catch (Exception ex)
        {
            Release();
            LegacyLogger.Warning($"LegacySettingsWindow failed: {ex.Message}");
            return false;
        }
    }

    private static void SwitchToModernAdvancedSettings(
        object settingsMenu,
        GUIFrame mainFrame,
        GUIFrame legacyRoot,
        List<GUIComponent> modernChildren,
        string? targetTab)
    {
        advancedModeRequested = true;
        legacyRoot.Visible = false;
        foreach (GUIComponent child in modernChildren)
        {
            child.Visible = true;
        }

        // Restore comfortable modern tabbed window size inside notched Legacy frame
        if (mainFrame.RectTransform != null)
        {
            mainFrame.RectTransform.MinSize = new Point(GUI.IntScale(780f), GUI.IntScale(580f));
            mainFrame.RectTransform.MaxSize = new Point(GameMain.GraphicsWidth - 80, GameMain.GraphicsHeight - 80);
            mainFrame.RectTransform.RelativeSize = new Vector2(0.72f, 0.82f);
            mainFrame.RectTransform.RecalculateChildren(true);
        }

        if (!string.IsNullOrEmpty(targetTab) && SelectTabMethod != null)
        {
            Type? tabEnum = SelectTabMethod.GetParameters().FirstOrDefault()?.ParameterType;
            if (tabEnum != null && Enum.TryParse(tabEnum, targetTab, ignoreCase: true, out object? tabVal))
            {
                SelectTabMethod.Invoke(settingsMenu, new[] { tabVal });
            }
        }
    }
}
