using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Barotrauma;
using BarotraumaLegacyRestoration.Configuration;
using BarotraumaLegacyRestoration.Core;
using BarotraumaLegacyRestoration.UI;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace BarotraumaLegacyRestoration.Menu;

/// <summary>
/// Faithful restoration of Barotrauma Legacy's LoadingScreen + MainMenuScreen:
/// - Exact Legacy underwater animated scene: titleBackground.png (scale * 1.5f on black),
///   40-second looping swimming mudraptor silhouette (titleMonster.png) pre-warmed so it enters the light shaft promptly,
///   two-pass titleText.png emerging from underwater waterbump distortion and lerping smoothly to top-left.
/// - Authentic Legacy main menu composition: clean left vertical button column (x=50, y=30%),
///   separate bottom-right Quit button, bottom-left version line, tabs positioned cleanly to the right,
///   hiding modern zigzag category icons, promotional remote content banners, and review prompts,
///   while preserving 100% of modern features (Mods, DLC, Character Editor, Sub Editor, Tutorials, Multiplayer, Settings, Wiki, Credits).
/// - Also exposes DrawUnderwaterScene() so LegacyLoadingScreenManager reuses the exact same underwater canvas (just like Legacy).
/// </summary>
internal static class LegacyMainMenuRenderer
{
    private static Texture2D? backgroundTexture;
    private static Texture2D? monsterTexture;
    private static Texture2D? titleTexture;
    private static Texture2D? waterBumpTexture;
    private static RenderTarget2D? renderTarget;
    private static Effect? menuWaterEffect;
    private static bool waterShaderLogEmitted;

    // Separate intro fade timer vs continuous monster cycle timer (started at 10.5s so mudraptor glides into view within ~2s)
    private static float introState;
    private static float monsterState;
    private static Vector2 centerPosition;
    private static Vector2 titlePosition;
    private static bool titlePositionInitialized;
    private static Vector2 wavePos;
    private static float screenFadeAlpha;
    private static bool texturesAttempted;
    private static bool menuLayoutApplied;
    private static Point builtForResolution;

    // Built Legacy menu overlay hosted inside MainMenuScreen.Frame (completely removed on toggle-off / dispose)
    private static GUIFrame? legacyOverlayRoot;
    private static readonly List<(GUIButton Button, object? TabEnumValue)> LegacyTabButtons = new();
    private static GUIButton? legacyModsButton;
    private static GUIButton? legacyModUpdatesBadge;
    private static GUIButton? legacyDlcNotifBadge;
    private static GUIButton? legacyQuitButton;
    private static GUITextBlock? legacyVersionText;
    private static GUIFrame? legacyLegalContainer;

    // Saved original Modern MainMenuScreen state for 100% clean restoration
    private static readonly List<(GUIComponent Component, bool OriginalVisible)> HiddenModernElements = new();

    private static readonly FieldInfo? TitleTextField = AccessTools.Field(typeof(MainMenuScreen), "titleText");
    private static readonly FieldInfo? ButtonsParentField = AccessTools.Field(typeof(MainMenuScreen), "buttonsParent");
    private static readonly FieldInfo? RemoteContentField = AccessTools.Field(typeof(MainMenuScreen), "remoteContentContainer");
    private static readonly FieldInfo? LeftFooterField = AccessTools.Field(typeof(MainMenuScreen), "leftTextFooterLayout");
    private static readonly FieldInfo? RightFooterField = AccessTools.Field(typeof(MainMenuScreen), "rightTextFooterLayout");
    private static readonly FieldInfo? MenuTabsField = AccessTools.Field(typeof(MainMenuScreen), "menuTabs");
    private static readonly FieldInfo? SelectedTabField = AccessTools.Field(typeof(MainMenuScreen), "selectedTab");
    private static readonly FieldInfo? ModUpdatesBtnField = AccessTools.Field(typeof(MainMenuScreen), "modUpdatesButton");
    private static readonly FieldInfo? ExtraContentNotifBtnField = AccessTools.Field(typeof(MainMenuScreen), "extraContentNotificationButton");
    private static readonly MethodInfo? SelectTabMethod = AccessTools.Method(typeof(MainMenuScreen), "SelectTab", new[] { typeof(GUIButton), typeof(object) });
    private static readonly MethodInfo? QuitClickedMethod = AccessTools.Method(typeof(MainMenuScreen), "QuitClicked");

    public static bool IsReady => backgroundTexture != null && monsterTexture != null && titleTexture != null;

    // Legacy steel-blue industrial palette matching Content/UI/style.xml
    private static readonly Color LegacyBtnBg = new(14, 21, 30, 218);
    private static readonly Color LegacyBtnHoverBg = new(32, 50, 70, 240);
    private static readonly Color LegacyBtnSelectedBg = new(44, 70, 96, 245);
    private static readonly Color LegacyBtnBorder = new(96, 122, 146, 220);
    private static readonly Color LegacyBtnHoverBorder = new(175, 212, 240, 255);
    private static readonly Color LegacyTextNormal = new(186, 206, 224, 255);
    private static readonly Color LegacyTextHover = new(240, 248, 255, 255);

    public static void Init()
    {
        introState = 0f;
        monsterState = 10.5f; // Pre-warmed like post-LoadingScreen state in original Legacy so mudraptor glides across light shaft promptly
        wavePos = Vector2.Zero;
        screenFadeAlpha = 1.0f;
        titlePositionInitialized = false;
        texturesAttempted = false;
        menuLayoutApplied = false;
        builtForResolution = Point.Zero;
    }

    public static void OnContentLoaded()
    {
        if (GameMain.MainMenuScreen != null)
        {
            ApplyOrRestoreMenuLayout(GameMain.MainMenuScreen, LegacyConfig.LegacyMenu);
        }
    }

    public static void OnSettingChanged(bool enabled)
    {
        if (enabled)
        {
            introState = Math.Min(introState, 1.5f);
            screenFadeAlpha = 0.65f;
        }
        if (GameMain.MainMenuScreen != null)
        {
            ApplyOrRestoreMenuLayout(GameMain.MainMenuScreen, enabled);
        }
    }

    /// <summary>
    /// Forces a clean rebuild of the Legacy main menu overlay &amp; tab positioning on a live MainMenuScreen.
    /// Used after hot-load (late activation), font recalculation, and LegacyUI / LegacyMenu toggles.
    /// </summary>
    public static void ForceRefreshLayout()
    {
        menuLayoutApplied = false;
        if (GameMain.MainMenuScreen != null)
        {
            ApplyOrRestoreMenuLayout(GameMain.MainMenuScreen, LegacyConfig.LegacyMenu);
            if (LegacyConfig.LegacyMenu)
            {
                PositionMenuTabsForLegacy(GameMain.MainMenuScreen);
                SyncSelectedTabHighlight(GameMain.MainMenuScreen);
            }
        }
    }

    public static void OnMainMenuSelected(MainMenuScreen menu)
    {
        screenFadeAlpha = 0.75f;
        if (!titlePositionInitialized)
        {
            introState = 0f;
            monsterState = 10.5f;
        }
        ApplyOrRestoreMenuLayout(menu, LegacyConfig.LegacyMenu);
        SyncSelectedTabHighlight(menu);
    }

    public static void EnsureLoaded(GraphicsDevice graphics)
    {
        if (!texturesAttempted)
        {
            texturesAttempted = true;
            backgroundTexture = LoadTextureSafe(graphics, Path.Combine(LegacyPaths.LegacyUI, "titleBackground.png"));
            monsterTexture = LoadTextureSafe(graphics, Path.Combine(LegacyPaths.LegacyUI, "titleMonster.png"));
            titleTexture = LoadTextureSafe(graphics, Path.Combine(LegacyPaths.LegacyUI, "titleText.png"));
            waterBumpTexture = LoadTextureSafe(graphics, Path.Combine(LegacyPaths.LegacyUI, "waterbump.png"));
            LegacyLogger.Info($"LegacyMainMenuRenderer loaded: bg={backgroundTexture != null}, monster={monsterTexture != null}, title={titleTexture != null}, waterbump={waterBumpTexture != null}");
        }

        int w = Math.Max(1, GameMain.GraphicsWidth);
        int h = Math.Max(1, GameMain.GraphicsHeight);
        if (renderTarget == null || renderTarget.IsDisposed || renderTarget.Width != w || renderTarget.Height != h)
        {
            renderTarget?.Dispose();
            renderTarget = new RenderTarget2D(graphics, w, h, mipMap: false, SurfaceFormat.Color, DepthFormat.None);
        }
    }

    private static Texture2D? LoadTextureSafe(GraphicsDevice graphics, string path)
    {
        if (!File.Exists(path))
        {
            LegacyLogger.Warning($"Menu texture missing: {path}");
            return null;
        }
        try
        {
            using FileStream fs = File.OpenRead(path);
            return Texture2D.FromStream(graphics, fs);
        }
        catch (Exception ex)
        {
            LegacyLogger.Error($"Failed to load menu texture {path}", ex);
            return null;
        }
    }

    public static void AdvanceAnimation(float deltaTime)
    {
        deltaTime = MathHelper.Clamp(deltaTime, 0f, 0.1f);
        introState += deltaTime;
        monsterState += deltaTime;
        wavePos.X = (wavePos.X + 0.008f * deltaTime) % 1.0f;
        wavePos.Y = (wavePos.Y + 0.006f * deltaTime) % 1.0f;
        if (screenFadeAlpha > 0f)
        {
            screenFadeAlpha = Math.Max(0f, screenFadeAlpha - deltaTime * 1.5f);
        }
    }

    public static void Update(MainMenuScreen menu, float deltaTime)
    {
        if (!LegacyConfig.LegacyMenu) { return; }

        AdvanceAnimation(deltaTime);

        float scale = GetLogoScale();
        centerPosition = new Vector2(GameMain.GraphicsWidth * 0.32f, GameMain.GraphicsHeight * 0.50f);

        if (titleTexture != null)
        {
            Vector2 targetPos = new Vector2(
                titleTexture.Width / 2.0f * scale + GUI.IntScale(36f),
                titleTexture.Height / 2.0f * scale + GUI.IntScale(30f));

            if (!titlePositionInitialized)
            {
                titlePosition = new Vector2(GameMain.GraphicsWidth * 0.48f, GameMain.GraphicsHeight * 0.46f);
                titlePositionInitialized = true;
            }
            else
            {
                float lerpAmount = 1.0f - MathF.Pow(1.0f - 0.1f, deltaTime * 60.0f);
                titlePosition = Vector2.Lerp(titlePosition, targetPos, MathHelper.Clamp(lerpAmount, 0.01f, 0.25f));
            }
        }

        // Keep ALL modern vanilla overlays hidden even if SelectTab(Tab), FetchRemoteContent(), or ResolutionChanged re-enabled them
        EnforceHiddenModernElements(menu);

        // Rebuild Legacy layout cleanly if resolution changed
        Point curRes = new(GameMain.GraphicsWidth, GameMain.GraphicsHeight);
        if (!menuLayoutApplied || builtForResolution != curRes || legacyOverlayRoot == null || legacyOverlayRoot.Parent != menu.Frame)
        {
            ApplyOrRestoreMenuLayout(menu, true);
        }

        // Hide bottom footer & quit overlay cleanly when Credits tab is active
        bool showFooters = !IsCreditsOpen(menu);
        if (legacyVersionText != null && legacyVersionText.Visible != showFooters)
        {
            legacyVersionText.Visible = showFooters;
        }
        if (legacyLegalContainer != null && legacyLegalContainer.Visible != showFooters)
        {
            legacyLegalContainer.Visible = showFooters;
        }
        if (legacyQuitButton != null && legacyQuitButton.Visible != showFooters)
        {
            legacyQuitButton.Visible = showFooters;
        }

        // Sync mod-update and DLC notification indicators from hidden modern buttons
        if (legacyModUpdatesBadge != null && ModUpdatesBtnField?.GetValue(menu) is GUIButton origModUpd)
        {
            legacyModUpdatesBadge.Visible = origModUpd.Visible;
        }
        if (legacyDlcNotifBadge != null && ExtraContentNotifBtnField?.GetValue(menu) is GUIButton origDlcNotif)
        {
            legacyDlcNotifBadge.Visible = origDlcNotif.Visible;
        }
    }

    private static float GetSceneScale() => GameMain.GraphicsHeight / 1500.0f;

    private static float GetLogoScale()
    {
        float baseScale = GetSceneScale();
        if (titleTexture == null) { return baseScale; }
        float maxScaleForWidth = (GameMain.GraphicsWidth * 0.44f) / Math.Max(1f, titleTexture.Width);
        return Math.Min(baseScale, maxScaleForWidth);
    }

    public static bool DrawLegacyBackground(MainMenuScreen menu, GraphicsDevice graphics, SpriteBatch spriteBatch)
    {
        if (!LegacyConfig.LegacyMenu) { return false; }

        EnsureLoaded(graphics);
        if (!IsReady || renderTarget == null) { return false; }

        if (Screen.Selected != menu)
        {
            AdvanceAnimation((float)Timing.Step);
            centerPosition = new Vector2(GameMain.GraphicsWidth * 0.32f, GameMain.GraphicsHeight * 0.50f);
        }

        bool isOnMainMenu = Screen.Selected == menu;
        bool showTitle = isOnMainMenu && !IsCreditsOpen(menu);

        // End caller's GUI spriteBatch cleanly
        spriteBatch.End();

        DrawUnderwaterScene(graphics, spriteBatch, showTitle, loadingCenteredTitle: false, fadeOverlay: screenFadeAlpha);

        // Re-open caller's GUI spriteBatch in exact modern GUI state
        spriteBatch.Begin(SpriteSortMode.Deferred, null, GUI.SamplerState, null, GameMain.ScissorTestEnable);
        return true;
    }

    /// <summary>
    /// Shared exact Legacy LoadingScreen underwater canvas used by BOTH MainMenuScreen and LegacyLoadingScreenManager.
    /// </summary>
    public static void DrawUnderwaterScene(
        GraphicsDevice graphics,
        SpriteBatch spriteBatch,
        bool showTitle,
        bool loadingCenteredTitle,
        float fadeOverlay)
    {
        EnsureLoaded(graphics);
        if (!IsReady || renderTarget == null) { return; }

        float sceneScale = GetSceneScale();
        float logoScale = loadingCenteredTitle ? sceneScale : GetLogoScale();
        Vector2 bgCenter = new Vector2(GameMain.GraphicsWidth * 0.32f, GameMain.GraphicsHeight * 0.50f);
        Vector2 drawTitlePos = loadingCenteredTitle
            ? new Vector2(
                Math.Min(bgCenter.X + MathF.Sqrt(Math.Max(0f, introState)) * 220.0f * sceneScale, GameMain.GraphicsWidth * 0.5f),
                bgCenter.Y)
            : titlePosition;

        var prevTargets = graphics.GetRenderTargets();
        graphics.SetRenderTarget(renderTarget);
        graphics.Clear(Color.Black);

        spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied, SamplerState.LinearClamp);

        // 1. Ice light shaft background — exact Legacy scale * 1.5f on pure black (no distorted ultrawide stretch!)
        float bgAlpha = MathHelper.Clamp(introState / 4.0f, 0.25f, 1.0f);
        spriteBatch.Draw(
            backgroundTexture!,
            bgCenter,
            null,
            Color.White * bgAlpha,
            0.0f,
            new Vector2(backgroundTexture!.Width / 2.0f, backgroundTexture.Height / 2.0f),
            sceneScale * 1.5f,
            SpriteEffects.None,
            0.2f);

        // 2. Mudraptor silhouette swimming diagonally across the ice light shaft every 34 seconds
        // (exact Legacy formula: X goes -1600 -> +1800, Y goes -220 -> +800 so it passes squarely across the bright shaft)
        float cycle = monsterState % 34.0f;
        Vector2 monsterPos = bgCenter + new Vector2(
            cycle * 105.0f - 1650.0f,
            cycle * 28.0f - 280.0f) * sceneScale;

        spriteBatch.Draw(
            monsterTexture!,
            monsterPos,
            null,
            Color.White,
            0.0f,
            Vector2.Zero,
            sceneScale,
            SpriteEffects.None,
            0.1f);

        // 3. First pass of BAROTRAUMA logo UNDER the underwater distortion shader (exact Legacy LoadingScreen.cs line 133)
        if (showTitle && titleTexture != null)
        {
            float underAlpha = loadingCenteredTitle
                ? MathHelper.Clamp((introState - 0.3f) / 3.0f, 0.0f, 1.0f)
                : MathHelper.Clamp((introState - 0.5f) / 3.5f, 0.0f, 1.0f);
            spriteBatch.Draw(
                titleTexture,
                drawTitlePos,
                null,
                Color.White * underAlpha,
                0.0f,
                new Vector2(titleTexture.Width / 2.0f, titleTexture.Height / 2.0f),
                logoScale,
                SpriteEffects.None,
                0.0f);
        }

        spriteBatch.End();

        graphics.SetRenderTargets(prevTargets);
        graphics.Clear(Color.Black);

        // 4. Underwater wave distortion shader pass using Barotrauma's built-in PostProcessEffect "Distort" + Legacy waterbump.png
        RenderUnderwaterPass(graphics, spriteBatch, renderTarget);

        // 5. Crisp second logo pass ABOVE the distortion (exact Legacy LoadingScreen.cs line 149) + transition fade
        spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied, SamplerState.LinearClamp);
        if (showTitle && titleTexture != null)
        {
            float overAlpha = loadingCenteredTitle
                ? MathHelper.Clamp((introState - 1.2f) / 3.0f, 0.0f, 1.0f)
                : MathHelper.Clamp((introState - 1.8f) / 3.5f, 0.0f, 1.0f);
            spriteBatch.Draw(
                titleTexture,
                drawTitlePos,
                null,
                Color.White * overAlpha,
                0.0f,
                new Vector2(titleTexture.Width / 2.0f, titleTexture.Height / 2.0f),
                logoScale,
                SpriteEffects.None,
                0.0f);
        }

        if (fadeOverlay > 0.001f)
        {
            GUI.DrawRectangle(
                spriteBatch,
                new Rectangle(0, 0, GameMain.GraphicsWidth, GameMain.GraphicsHeight),
                Color.Black * MathHelper.Clamp(fadeOverlay, 0f, 1f),
                isFilled: true);
        }
        spriteBatch.End();
    }

    // Fullscreen quad in [0..2, 0..-2] matching Barotrauma Content/Effects/watershader.xnb:
    //   xTransform   = Matrix.CreateTranslation(-1f, 1f, 0f)  -> maps (0,0)->(-1,+1) TL, (2,-2)->(+1,-1) BR
    //   xUvTransform = Matrix.CreateScale(0.5f, -0.5f, 0f)    -> maps (0,0)->(0,0) TL,   (2,-2)->(1,1) BR
    //   WaterVertexData(distortX=1.0, distortY=1.0, waterColorStrength=0.0, waterAlpha=1.0)
    //     -> 100% pure Legacy wave refraction with ZERO murky waterColor tint darkening!
    private static readonly Color PureRefractionVertexColor = new WaterVertexData(1.0f, 1.0f, 0.0f, 1.0f);
    private static readonly VertexPositionColorTexture[] WaterQuadVerts =
    {
        new(new Vector3(0f,  0f, 0.1f), PureRefractionVertexColor, new Vector2(0f, 0f)),
        new(new Vector3(2f,  0f, 0.1f), PureRefractionVertexColor, new Vector2(1f, 0f)),
        new(new Vector3(2f, -2f, 0.1f), PureRefractionVertexColor, new Vector2(1f, 1f)),
        new(new Vector3(0f,  0f, 0.1f), PureRefractionVertexColor, new Vector2(0f, 0f)),
        new(new Vector3(2f, -2f, 0.1f), PureRefractionVertexColor, new Vector2(1f, 1f)),
        new(new Vector3(0f, -2f, 0.1f), PureRefractionVertexColor, new Vector2(0f, 1f)),
    };

    private static readonly VertexPositionTexture[] FullscreenQuadVerts =
    {
        new(new Vector3(-1f,  1f, 0f), new Vector2(0f, 0f)),
        new(new Vector3( 1f,  1f, 0f), new Vector2(1f, 0f)),
        new(new Vector3( 1f, -1f, 0f), new Vector2(1f, 1f)),
        new(new Vector3(-1f,  1f, 0f), new Vector2(0f, 0f)),
        new(new Vector3( 1f, -1f, 0f), new Vector2(1f, 1f)),
        new(new Vector3(-1f, -1f, 0f), new Vector2(0f, 1f)),
    };

    private static Effect? EnsureMenuWaterEffect()
    {
        if (menuWaterEffect != null && !menuWaterEffect.IsDisposed) { return menuWaterEffect; }
        try
        {
            Effect? baseEff = WaterRenderer.Instance?.WaterEffect ?? GameMain.Instance?.Content?.Load<Effect>("Effects/watershader");
            if (baseEff != null && !baseEff.IsDisposed)
            {
                menuWaterEffect = baseEff.Clone();
            }
        }
        catch (Exception ex)
        {
            LegacyLogger.Warning($"Failed to clone Effects/watershader for Legacy main menu: {ex.Message}");
        }
        return menuWaterEffect;
    }

    /// <summary>
    /// Exact Barotrauma Legacy LoadingScreen.cs + WaterRenderer.RenderBack() underwater refraction pass:
    /// Uses Barotrauma's native cross-platform Effects/watershader with Legacy waterbump.png,
    /// xWaveWidth = 0.05f, xWaveHeight = 0.05f (exact Legacy WaterRenderer.cs lines 43-44),
    /// dual scrolling UV offsets (wavePos += 0.006 * deltaTime), and LinearWrap bump sampling!
    /// </summary>
    private static void RenderUnderwaterPass(GraphicsDevice graphics, SpriteBatch spriteBatch, RenderTarget2D source)
    {
        Effect? waterEffect = EnsureMenuWaterEffect();
        if (waterEffect != null && !waterEffect.IsDisposed && waterBumpTexture != null && !waterBumpTexture.IsDisposed)
        {
            RasterizerState prevRaster = graphics.RasterizerState;
            BlendState prevBlend = graphics.BlendState;
            DepthStencilState prevDepth = graphics.DepthStencilState;
            try
            {
                graphics.BlendState = BlendState.Opaque;
                graphics.DepthStencilState = DepthStencilState.None;
                graphics.RasterizerState = RasterizerState.CullNone;
                graphics.SamplerStates[0] = SamplerState.LinearClamp;
                graphics.SamplerStates[1] = SamplerState.LinearWrap;

                // Exact Legacy WaterRenderer.cs wave refraction parameters (Images 6, 7, 8, 9!)
                waterEffect.CurrentTechnique = waterEffect.Techniques["WaterShader"];
                waterEffect.Parameters["xTexture"]?.SetValue(source);
                waterEffect.Parameters["xWaterBumpMap"]?.SetValue(waterBumpTexture);
                waterEffect.Parameters["xWaveWidth"]?.SetValue(0.05f);
                waterEffect.Parameters["xWaveHeight"]?.SetValue(0.05f);
                waterEffect.Parameters["xUvOffset"]?.SetValue(wavePos);
                waterEffect.Parameters["xBumpPos"]?.SetValue(new Vector2(-wavePos.X * 1.4f, wavePos.Y * 0.85f));
                float aspect = Math.Max(1f, (float)GameMain.GraphicsWidth / Math.Max(1f, GameMain.GraphicsHeight));
                waterEffect.Parameters["xBumpScale"]?.SetValue(new Vector2(aspect * 0.72f, 1.0f));
                waterEffect.Parameters["waterColor"]?.SetValue(Vector4.One);
                waterEffect.Parameters["xTransform"]?.SetValue(Matrix.CreateTranslation(-1f, 1f, 0f));
                waterEffect.Parameters["xUvTransform"]?.SetValue(Matrix.CreateScale(0.5f, -0.5f, 0f));

                waterEffect.CurrentTechnique.Passes[0].Apply();
                graphics.DrawUserPrimitives(PrimitiveType.TriangleList, WaterQuadVerts, 0, 2);

                if (!waterShaderLogEmitted)
                {
                    waterShaderLogEmitted = true;
                    LegacyLogger.Info($"LegacyMainMenuRenderer active water distortion shader: Effects/watershader (xWaveWidth=0.05, xWaveHeight=0.05, waterbump={waterBumpTexture.Width}x{waterBumpTexture.Height}).");
                }
                return;
            }
            catch (Exception ex)
            {
                LegacyLogger.Warning($"Menu Effects/watershader pass failed, falling back to PostProcess Distort: {ex.Message}");
            }
            finally
            {
                waterEffect.Parameters["xTexture"]?.SetValue((Texture2D?)null);
                graphics.RasterizerState = prevRaster;
                graphics.BlendState = prevBlend;
                graphics.DepthStencilState = prevDepth;
            }
        }

        // Secondary fallback: PostProcessEffect "Distort" with properly scaled distortion strength (1.25f, NOT 0.014f!)
        Effect? postEffect = GameMain.GameScreen?.PostProcessEffect;
        if (postEffect != null && postEffect.Techniques["Distort"] != null)
        {
            Texture? originalDistortTex = null;
            var distortTexParam = postEffect.Parameters["xDistortTexture"];
            try
            {
                if (distortTexParam != null && waterBumpTexture != null)
                {
                    originalDistortTex = distortTexParam.GetValueTexture2D();
                    distortTexParam.SetValue(waterBumpTexture);
                }

                graphics.BlendState = BlendState.Opaque;
                graphics.SamplerStates[0] = SamplerState.LinearClamp;
                graphics.SamplerStates[1] = SamplerState.LinearWrap;
                graphics.DepthStencilState = DepthStencilState.None;

                postEffect.Parameters["MatrixTransform"]?.SetValue(Matrix.Identity);
                postEffect.Parameters["xTexture"]?.SetValue(source);
                postEffect.Parameters["distortScale"]?.SetValue(new Vector2(1.25f, 1.25f));
                postEffect.Parameters["distortUvOffset"]?.SetValue(wavePos);
                postEffect.CurrentTechnique = postEffect.Techniques["Distort"];
                postEffect.CurrentTechnique.Passes[0].Apply();
                graphics.DrawUserPrimitives(PrimitiveType.TriangleList, FullscreenQuadVerts, 0, 2);
                return;
            }
            catch (Exception ex)
            {
                LegacyLogger.Warning($"Menu underwater shader fallback triggered: {ex.Message}");
            }
            finally
            {
                if (distortTexParam != null && originalDistortTex != null)
                {
                    distortTexParam.SetValue(originalDistortTex);
                }
            }
        }

        spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.Opaque, SamplerState.LinearClamp);
        spriteBatch.Draw(source, new Rectangle(0, 0, GameMain.GraphicsWidth, GameMain.GraphicsHeight), Color.White);
        spriteBatch.End();
    }

    private static bool IsCreditsOpen(MainMenuScreen menu)
    {
        try
        {
            object? selectedTab = SelectedTabField?.GetValue(menu);
            return selectedTab != null && selectedTab.ToString() == "Credits";
        }
        catch { return false; }
    }

    public static void ApplyOrRestoreMenuLayout(MainMenuScreen menu, bool enableLegacy)
    {
        try
        {
            if (menu.Frame == null) { return; }

            if (enableLegacy)
            {
                if (!menuLayoutApplied)
                {
                    CaptureAndHideModernElements(menu);
                    menuLayoutApplied = true;
                }
                else
                {
                    foreach (var (comp, _) in HiddenModernElements)
                    {
                        comp.Visible = false;
                    }
                }

                BuildLegacyMenuControls(menu);
                PositionMenuTabsForLegacy(menu);
                SyncSelectedTabHighlight(menu);
            }
            else
            {
                RemoveLegacyMenuControls(menu);

                if (menuLayoutApplied || HiddenModernElements.Count != 0)
                {
                    menuLayoutApplied = false;
                    foreach (var (comp, origVisible) in HiddenModernElements)
                    {
                        comp.Visible = origVisible;
                    }
                    HiddenModernElements.Clear();

                    // Trigger vanilla tab positioning reset
                    AccessTools.Method(typeof(MainMenuScreen), "SetMenuTabPositioning")?.Invoke(menu, null);
                }
            }
        }
        catch (Exception ex)
        {
            LegacyLogger.Warning($"Could not adjust MainMenuScreen layout: {ex.Message}");
        }
    }

    private static void CaptureAndHideModernElements(MainMenuScreen menu)
    {
        // Preserve already-captured OriginalVisible flags across hot-load / ForceRefreshLayout / resolution rebuilds!
        void Hide(GUIComponent? comp)
        {
            if (comp == null) { return; }
            if (!HiddenModernElements.Any(x => x.Component == comp))
            {
                HiddenModernElements.Add((comp, comp.Visible));
            }
            comp.Visible = false;
        }

        var titleComp = TitleTextField?.GetValue(menu) as GUIComponent;
        Hide(titleComp);
        Hide(ButtonsParentField?.GetValue(menu) as GUIComponent);
        Hide(RemoteContentField?.GetValue(menu) as GUIComponent);
        Hide(LeftFooterField?.GetValue(menu) as GUIComponent);
        Hide(RightFooterField?.GetValue(menu) as GUIComponent);

        if (menu.Frame != null)
        {
            foreach (GUIComponent child in menu.Frame.Children)
            {
                if (child is GUIImage img && img != titleComp &&
                    img.Style?.Name.Equals("TitleText", StringComparison.OrdinalIgnoreCase) == true)
                {
                    Hide(img);
                }
            }
        }
    }

    /// <summary>
    /// Enforces hiding of ALL modern vanilla MainMenuScreen overlay elements (bottom-right TitleText logo +
    /// its anonymous black drop-shadow sibling, buttonsParent, remoteContentContainer, leftTextFooterLayout
    /// with duplicate version/analytics text, and rightTextFooterLayout with overlapping copyright/privacy links).
    /// Called immediately after SelectTab(GUIButton, object), SelectTab(Tab), SetMenuTabPositioning, and Update.
    /// </summary>
    public static void EnforceHiddenModernElements(MainMenuScreen? menu)
    {
        // A constructor/positioning postfix may run before capture, or during restore.
        // Never hide the vanilla controls unless their original visibility is recorded.
        if (Plugin.Stopping || !menuLayoutApplied || menu == null || !LegacyConfig.LegacyMenu) { return; }

        void EnsureHidden(GUIComponent? comp)
        {
            if (comp == null) { return; }
            if (menuLayoutApplied && !HiddenModernElements.Any(x => x.Component == comp))
            {
                HiddenModernElements.Add((comp, comp.Visible));
            }
            if (comp.Visible)
            {
                comp.Visible = false;
            }
        }

        var titleComp = TitleTextField?.GetValue(menu) as GUIComponent;
        EnsureHidden(titleComp);
        EnsureHidden(ButtonsParentField?.GetValue(menu) as GUIComponent);
        EnsureHidden(RemoteContentField?.GetValue(menu) as GUIComponent);
        EnsureHidden(LeftFooterField?.GetValue(menu) as GUIComponent);
        EnsureHidden(RightFooterField?.GetValue(menu) as GUIComponent);

        foreach (var (comp, _) in HiddenModernElements)
        {
            if (comp != null && comp.Visible)
            {
                comp.Visible = false;
            }
        }

        if (menu.Frame != null)
        {
            foreach (GUIComponent child in menu.Frame.Children)
            {
                if (child is GUIImage img && img != titleComp &&
                    img.Style?.Name.Equals("TitleText", StringComparison.OrdinalIgnoreCase) == true)
                {
                    EnsureHidden(img);
                }
            }
        }
    }

    private static void BuildLegacyMenuControls(MainMenuScreen menu)
    {
        RemoveLegacyMenuControls(menu);

        builtForResolution = new Point(GameMain.GraphicsWidth, GameMain.GraphicsHeight);
        Type? tabEnumType = typeof(MainMenuScreen).GetNestedType("Tab", BindingFlags.NonPublic | BindingFlags.Public);
        object? ParseTab(string name) => tabEnumType != null && Enum.TryParse(tabEnumType, name, out object? val) ? val : null;

        legacyOverlayRoot = new GUIFrame(new RectTransform(Vector2.One, menu.Frame.RectTransform), style: null)
        {
            CanBeFocused = false
        };
        // Place Legacy buttons BEFORE menuTabs so open tabs/dialogs/credits always render cleanly above background buttons
        legacyOverlayRoot.RectTransform.SetAsFirstChild();

        int colX = GUI.IntScale(52f);
        int btnW = GUI.IntScale(250f);
        int btnH = GUI.IntScale(32f);
        int stepY = GUI.IntScale(38f);
        int groupGap = GUI.IntScale(18f);
        int curY = Math.Max(GUI.IntScale(210f), (int)(GameMain.GraphicsHeight * 0.255f));

        // Exact Legacy grouping extended cleanly with modern features so nothing is lost:
        // Group 1: Tutorial
        AddLegacyTabButton(menu, TextManager.Get("TutorialButton"), ParseTab("Tutorials"), colX, curY, btnW, btnH);
        curY += stepY + groupGap;

        // Group 2: Singleplayer Campaign (New Game / Load Game — exact Legacy order!)
        AddLegacyTabButton(menu, TextManager.Get("NewGameButton"), ParseTab("NewGame"), colX, curY, btnW, btnH);
        curY += stepY;
        AddLegacyTabButton(menu, TextManager.Get("LoadGameButton"), ParseTab("LoadGame"), colX, curY, btnW, btnH);
        curY += stepY + groupGap;

        // Group 3: Multiplayer (Join Server / Host Server — exact Legacy order!)
        AddLegacyTabButton(menu, TextManager.Get("JoinServerButton"), ParseTab("JoinServer"), colX, curY, btnW, btnH);
        curY += stepY;
        AddLegacyTabButton(menu, TextManager.Get("HostServerButton"), ParseTab("HostServer"), colX, curY, btnW, btnH);
        curY += stepY + groupGap;

        // Group 4: Editors & Content (Sub Editor, Character Editor, Mods, Extra Content / DLC)
        AddLegacyTabButton(menu, TextManager.Get("SubEditorButton"), ParseTab("SubmarineEditor"), colX, curY, btnW, btnH);
        curY += stepY;
        AddLegacyTabButton(menu, TextManager.Get("CharacterEditorButton"), ParseTab("CharacterEditor"), colX, curY, btnW, btnH);
        curY += stepY;

        legacyModsButton = AddLegacyTabButton(menu, TextManager.Get("settingstab.mods"), ParseTab("Mods"), colX, curY, btnW, btnH);
        legacyModUpdatesBadge = new GUIButton(
            new RectTransform(new Point(btnH - 6, btnH - 6), legacyModsButton.RectTransform, Anchor.CenterRight)
            {
                AbsoluteOffset = new Point(4, 0)
            },
            Alignment.Center, "GUIUpdateButton")
        {
            ToolTip = TextManager.Get("ModUpdatesAvailable"),
            Visible = (ModUpdatesBtnField?.GetValue(menu) as GUIButton)?.Visible ?? false,
            OnClicked = (_, _) =>
            {
                if (ModUpdatesBtnField?.GetValue(menu) is GUIButton orig && orig.OnClicked != null)
                {
                    return orig.OnClicked(orig, orig.UserData);
                }
                return false;
            }
        };
        curY += stepY;

        GUIButton dlcBtn = AddLegacyTabButton(menu, TextManager.Get("settingstab.dlc"), ParseTab("ExtraContent"), colX, curY, btnW, btnH);
        legacyDlcNotifBadge = new GUIButton(
            new RectTransform(new Point(btnH - 6, btnH - 6), dlcBtn.RectTransform, Anchor.CenterRight)
            {
                AbsoluteOffset = new Point(4, 0)
            },
            Alignment.Center, "TalentPointNotification")
        {
            ToolTip = TextManager.Get("DLCAvailable"),
            Visible = (ExtraContentNotifBtnField?.GetValue(menu) as GUIButton)?.Visible ?? false,
            OnClicked = (b, _) => InvokeSelectTab(menu, dlcBtn, ParseTab("ExtraContent"))
        };
        curY += stepY + groupGap;

        // Group 5: Settings + compact Wiki / Credits row
        AddLegacyTabButton(menu, TextManager.Get("SettingsButton"), ParseTab("Settings"), colX, curY, btnW, btnH);
        curY += stepY;

        int halfW = (btnW - GUI.IntScale(8f)) / 2;
        GUIButton wikiBtn = AddLegacyActionButton("Wiki", colX, curY, halfW, btnH - 2, () =>
        {
            string url = TextManager.Get("EditorDisclaimerWikiUrl").Fallback("https://barotraumagame.com/wiki").Value;
            GameMain.ShowOpenUriPrompt(url, "openlinkinbrowserprompt", "wikinotice");
            return true;
        });
        wikiBtn.ToolTip = TextManager.Get("EditorDisclaimerWikiLink").Fallback("Barotrauma Wiki");
        AddLegacyTabButton(menu, TextManager.Get("CreditsButton"), ParseTab("Credits"), colX + halfW + GUI.IntScale(8f), curY, halfW, btnH - 2);

        // Separate Bottom-Right Quit button (exact Legacy MainMenuScreen.cs line 73!)
        int quitW = GUI.IntScale(170f);
        int quitH = GUI.IntScale(32f);
        int quitRightMargin = GUI.IntScale(28f);
        int quitBottomMargin = GUI.IntScale(22f);
        legacyQuitButton = CreateStyledLegacyButton(
            new RectTransform(new Point(quitW, quitH), legacyOverlayRoot.RectTransform, Anchor.BottomRight)
            {
                AbsoluteOffset = new Point(quitRightMargin, quitBottomMargin)
            },
            TextManager.Get("QuitButton"),
            Alignment.Center);
        legacyQuitButton.OnClicked = (btn, ud) =>
        {
            if (QuitClickedMethod != null)
            {
                return (bool)(QuitClickedMethod.Invoke(menu, new object?[] { btn, ud }) ?? true);
            }
            GameMain.Instance.Exit();
            return true;
        };

        // Exact Legacy bottom-left SINGLE version line (Legacy MainMenuScreen.cs line 342 — zero duplicate vanilla version!)
        string modVer = typeof(LegacyMainMenuRenderer).Assembly.GetName().Version?.ToString(4) ?? "1.1.0";
        int versionW = Math.Min(GUI.IntScale(440f), Math.Max(GUI.IntScale(220f), GameMain.GraphicsWidth / 3));
        legacyVersionText = new GUITextBlock(
            new RectTransform(new Point(versionW, GUI.IntScale(24f)), legacyOverlayRoot.RectTransform, Anchor.BottomLeft)
            {
                AbsoluteOffset = new Point(GUI.IntScale(14f), GUI.IntScale(10f))
            },
            $"Barotrauma v{GameMain.Version}  —  {TextManager.Get("legacyrestoration.packagetitle").Fallback("Barotrauma Classic")} v{modVer}",
            textColor: new Color(172, 194, 214, 200),
            font: GUIStyle.SmallFont,
            textAlignment: Alignment.BottomLeft)
        {
            AutoScaleHorizontal = true,
            CanBeFocused = false
        };

        // Compact non-overlapping legal / Privacy Policy strip anchored strictly TO THE LEFT of the Quit button!
        int legalRightOffset = quitRightMargin + quitW + GUI.IntScale(24f);
        int legalW = Math.Clamp(
            GameMain.GraphicsWidth - versionW - legalRightOffset - GUI.IntScale(36f),
            GUI.IntScale(200f),
            GUI.IntScale(560f));
        int legalH = GUI.IntScale(34f);
        legacyLegalContainer = new GUIFrame(
            new RectTransform(new Point(legalW, legalH), legacyOverlayRoot.RectTransform, Anchor.BottomRight)
            {
                AbsoluteOffset = new Point(legalRightOffset, GUI.IntScale(10f))
            },
            style: null,
            color: Color.Transparent)
        {
            CanBeFocused = false
        };

        LocalizedString privacyLabel = TextManager.Get("privacypolicy").Fallback("Privacy policy");
        var privacyText = new GUITextBlock(
            new RectTransform(new Point(legalW, GUI.IntScale(16f)), legacyLegalContainer.RectTransform, Anchor.TopRight),
            privacyLabel,
            textColor: new Color(175, 196, 214, 195),
            font: GUIStyle.SmallFont,
            textAlignment: Alignment.CenterRight)
        {
            AutoScaleHorizontal = true,
            CanBeFocused = true
        };

        new GUICustomComponent(
            new RectTransform(Vector2.One, privacyText.RectTransform),
            (sb, _) =>
            {
                if (privacyText.Font == null) { return; }
                Vector2 textSz = privacyText.Font.MeasureString(privacyText.Text) * privacyText.TextScale;
                var linkRect = new Rectangle(
                    (int)(privacyText.Rect.Right - textSz.X - 4),
                    privacyText.Rect.Y,
                    (int)(textSz.X + 6),
                    privacyText.Rect.Height);
                bool hover = linkRect.Contains(PlayerInput.LatestMousePosition) && GUI.IsMouseOn(privacyText);
                Color col = hover ? new Color(240, 248, 255, 255) : new Color(175, 196, 214, 195);
                privacyText.TextColor = col;
                GUI.DrawLine(sb, new Vector2(linkRect.Left + 2, privacyText.Rect.Bottom - 1), new Vector2(linkRect.Right - 2, privacyText.Rect.Bottom - 1), col * 0.85f);
            },
            (_, _) =>
            {
                if (privacyText.Font == null) { return; }
                Vector2 textSz = privacyText.Font.MeasureString(privacyText.Text) * privacyText.TextScale;
                var linkRect = new Rectangle(
                    (int)(privacyText.Rect.Right - textSz.X - 4),
                    privacyText.Rect.Y,
                    (int)(textSz.X + 6),
                    privacyText.Rect.Height);
                if (linkRect.Contains(PlayerInput.LatestMousePosition) && GUI.IsMouseOn(privacyText) && PlayerInput.PrimaryMouseButtonClicked())
                {
                    GameMain.ShowOpenUriPrompt("https://privacypolicy.daedalic.com");
                }
            })
        {
            CanBeFocused = false
        };

        int year = DateTime.Now.Year;
        var copyrightText = new GUITextBlock(
            new RectTransform(new Point(legalW, GUI.IntScale(16f)), legacyLegalContainer.RectTransform, Anchor.BottomRight),
            $"© {year} Undertow Games, FakeFish & Daedalic Entertainment GmbH",
            textColor: new Color(148, 168, 186, 170),
            font: GUIStyle.SmallFont,
            textAlignment: Alignment.BottomRight)
        {
            AutoScaleHorizontal = true,
            CanBeFocused = false
        };
        _ = copyrightText;

        bool showFooters = !IsCreditsOpen(menu);
        legacyVersionText.Visible = showFooters;
        legacyLegalContainer.Visible = showFooters;
        legacyQuitButton.Visible = showFooters;
    }

    private static GUIButton AddLegacyTabButton(MainMenuScreen menu, LocalizedString label, object? tabEnum, int x, int y, int w, int h)
    {
        var btn = CreateStyledLegacyButton(
            new RectTransform(new Point(w, h), legacyOverlayRoot!.RectTransform, Anchor.TopLeft)
            {
                AbsoluteOffset = new Point(x, y)
            },
            label,
            Alignment.Left);

        btn.UserData = tabEnum;
        btn.OnClicked = (b, ud) => InvokeSelectTab(menu, b, tabEnum);
        LegacyTabButtons.Add((btn, tabEnum));
        return btn;
    }

    private static GUIButton AddLegacyActionButton(LocalizedString label, int x, int y, int w, int h, Func<bool> action)
    {
        var btn = CreateStyledLegacyButton(
            new RectTransform(new Point(w, h), legacyOverlayRoot!.RectTransform, Anchor.TopLeft)
            {
                AbsoluteOffset = new Point(x, y)
            },
            label,
            Alignment.Center);

        btn.OnClicked = (_, _) => action();
        return btn;
    }

    private static GUIButton CreateStyledLegacyButton(RectTransform rt, LocalizedString label, Alignment textAlign)
    {
        // Authentic Barotrauma Legacy glossy beveled metallic bar button (Image 8 — UI_Atlas.png 683,74,129,41)!
        var btn = new GUIButton(rt, label, textAlign, style: null)
        {
            ForceUpperCase = ForceUpperCase.No,
            Color = Color.Transparent,
            HoverColor = Color.Transparent,
            PressedColor = Color.Transparent,
            SelectedColor = Color.Transparent,
            OutlineColor = Color.Transparent,
            OutlineThickness = 0f,
            TextColor = new Color(172, 186, 198, 255),
            HoverTextColor = new Color(235, 245, 255, 255),
            SelectedTextColor = new Color(242, 248, 255, 255)
        };

        if (btn.TextBlock != null)
        {
            btn.TextBlock.Font = GUIStyle.Font;
            btn.TextBlock.AutoScaleHorizontal = true;
            btn.TextBlock.Padding = textAlign == Alignment.Left
                ? new Vector4(GUI.IntScale(12f), 2f, GUI.IntScale(8f), 2f)
                : new Vector4(6f, 2f, 6f, 2f);
        }

        // Draw exact 9-slice metallic Legacy UI_Atlas button surface (matching MainMenuScreen.cs button.Color * 0.8f!)
        new GUICustomComponent(new RectTransform(Vector2.One, btn.RectTransform), (sb, _) =>
        {
            bool hot = btn.State == GUIComponent.ComponentState.Hover || btn.State == GUIComponent.ComponentState.HoverSelected;
            bool sel = btn.Selected || btn.State == GUIComponent.ComponentState.Pressed;
            LegacyScreenLayoutManager.DrawLegacyButtonSurface(sb, btn.Rect, hovered: hot, selectedOrPressed: sel, alpha: 0.86f);
        })
        {
            CanBeFocused = false
        }.RectTransform.SetAsFirstChild();

        return btn;
    }

    private static bool InvokeSelectTab(MainMenuScreen menu, GUIButton btn, object? tabEnum)
    {
        if (tabEnum == null || SelectTabMethod == null) { return false; }
        try
        {
            // Toggle closed if clicking the already-selected tab (except direct screens)
            object? current = SelectedTabField?.GetValue(menu);
            Type? tabEnumType = typeof(MainMenuScreen).GetNestedType("Tab", BindingFlags.NonPublic | BindingFlags.Public);
            if (current != null && current.Equals(tabEnum) && tabEnumType != null &&
                Enum.TryParse(tabEnumType, "Empty", out object? emptyVal))
            {
                SelectTabMethod.Invoke(menu, new object?[] { null, emptyVal });
                SyncSelectedTabHighlight(menu);
                return true;
            }

            SelectTabMethod.Invoke(menu, new object?[] { btn, tabEnum });
            SyncSelectedTabHighlight(menu);
            return true;
        }
        catch (Exception ex)
        {
            LegacyLogger.Warning($"Legacy menu SelectTab failed: {ex.Message}");
            return false;
        }
    }

    public static void SyncSelectedTabHighlight(MainMenuScreen menu)
    {
        if (!LegacyConfig.LegacyMenu) { return; }
        EnforceHiddenModernElements(menu);
        object? selected = SelectedTabField?.GetValue(menu);
        foreach (var (btn, tabVal) in LegacyTabButtons)
        {
            btn.Selected = selected != null && tabVal != null && selected.Equals(tabVal);
        }
        bool showFooters = !IsCreditsOpen(menu);
        if (legacyVersionText != null) { legacyVersionText.Visible = showFooters; }
        if (legacyLegalContainer != null) { legacyLegalContainer.Visible = showFooters; }
        if (legacyQuitButton != null) { legacyQuitButton.Visible = showFooters; }
    }

    public static void PositionMenuTabsForLegacy(MainMenuScreen menu)
    {
        if (!LegacyConfig.LegacyMenu) { return; }
        if (MenuTabsField?.GetValue(menu) is not IDictionary tabsDict) { return; }

        int leftClearance = GUI.IntScale(330f);
        int rightMargin = GUI.IntScale(36f);
        int topClearance = Math.Max(GUI.IntScale(120f), (int)(GameMain.GraphicsHeight * 0.14f));
        int availW = Math.Max(GUI.IntScale(520f), GameMain.GraphicsWidth - leftClearance - rightMargin);
        int legacyTopY = Math.Max(GUI.IntScale(210f), (int)(GameMain.GraphicsHeight * 0.255f));

        foreach (DictionaryEntry entry in tabsDict)
        {
            string tabKey = entry.Key?.ToString() ?? string.Empty;
            if (tabKey == "Credits") { continue; }
            if (entry.Value is not GUIFrame tabFrame) { continue; }

            if (tabKey is "NewGame" or "LoadGame" or "HostServer")
            {
                // Exact Barotrauma Legacy MainMenuScreen.cs panelRect (Images 6 & 7: compact notched metallic window right beside menu buttons!)
                int w = Math.Min(availW, GUI.IntScale(tabKey == "HostServer" ? 560f : 620f));
                int h = Math.Min(GameMain.GraphicsHeight - legacyTopY - GUI.IntScale(70f), GUI.IntScale(tabKey == "HostServer" ? 410f : 440f));
                tabFrame.RectTransform.SetPosition(Anchor.TopLeft, Pivot.TopLeft);
                tabFrame.RectTransform.RelativeSize = Vector2.Zero;
                tabFrame.RectTransform.MinSize = new Point(w, h);
                tabFrame.RectTransform.MaxSize = new Point(w, h);
                tabFrame.RectTransform.NonScaledSize = new Point(w, h);
                tabFrame.RectTransform.RelativeOffset = Vector2.Zero;
                tabFrame.RectTransform.AbsoluteOffset = new Point(leftClearance, legacyTopY);
                tabFrame.RectTransform.RecalculateChildren(true);

                if (tabKey == "HostServer")
                {
                    BuildLegacyHostServerOverlay(menu, tabFrame);
                }
                else if (tabKey == "NewGame")
                {
                    Campaign.LegacyCampaignFlowManager.ApplyToMainMenuCampaignSetup(menu);
                }
            }
            else
            {
                tabFrame.RectTransform.SetPosition(Anchor.CenterLeft, Pivot.CenterLeft);
                tabFrame.RectTransform.RelativeOffset = Vector2.Zero;
                tabFrame.RectTransform.AbsoluteOffset = new Point(leftClearance, GUI.IntScale(18f));

                int maxW = Math.Min(availW, GUI.IntScale(1160f));
                if (tabFrame.Rect.Width > maxW)
                {
                    tabFrame.RectTransform.MaxSize = new Point(maxW, GameMain.GraphicsHeight - topClearance - GUI.IntScale(70f));
                }
            }
        }
    }

    private static readonly FieldInfo? HostServerNameField = AccessTools.Field(typeof(MainMenuScreen), "serverNameBox");
    private static readonly FieldInfo? HostPasswordField = AccessTools.Field(typeof(MainMenuScreen), "passwordBox");
    private static readonly FieldInfo? HostMaxPlayersField = AccessTools.Field(typeof(MainMenuScreen), "maxPlayersBox");
    private static readonly FieldInfo? HostIsPublicField = AccessTools.Field(typeof(MainMenuScreen), "isPublicBox");
    private static readonly MethodInfo? HostTryStartMethod = AccessTools.Method(typeof(MainMenuScreen), "TryStartServer");

    /// <summary>
    /// Rebuilds the Host Server tab in exact Barotrauma Legacy MainMenuScreen.cs (Image 6) layout:
    /// Server name, Server port, Max players [- 8 +], Password, Public server, Attempt UPnP,
    /// compact Advanced... toggle (reveals full modern server options), and metallic Start button!
    /// </summary>
    private static void BuildLegacyHostServerOverlay(MainMenuScreen menu, GUIFrame hostTab)
    {
        if (!LegacyConfig.LegacyUI || hostTab == null) { return; }
        try
        {
            if (hostTab.FindChild(c => c.UserData as string == "LegacyHostServerRoot") != null) { return; }

            var modernChildren = hostTab.Children.ToList();
            foreach (GUIComponent mc in modernChildren)
            {
                mc.Visible = false;
            }

            var origName = HostServerNameField?.GetValue(menu) as GUITextBox;
            var origPass = HostPasswordField?.GetValue(menu) as GUITextBox;
            var origMaxPlayers = HostMaxPlayersField?.GetValue(menu) as GUINumberInput;
            var origPublic = HostIsPublicField?.GetValue(menu) as GUITickBox;

            var root = new GUIFrame(new RectTransform(new Vector2(0.88f, 0.84f), hostTab.RectTransform, Anchor.Center), style: null, color: Color.Transparent)
            {
                UserData = "LegacyHostServerRoot",
                CanBeFocused = false
            };

            int labelW = GUI.IntScale(165f);
            int inputX = GUI.IntScale(175f);
            int inputW = GUI.IntScale(250f);
            int rowH = GUI.IntScale(30f);
            int stepY = GUI.IntScale(46f);
            int y = GUI.IntScale(10f);
            Color lblCol = new Color(175, 192, 206);

            // Row 1: Server name
            new GUITextBlock(new RectTransform(new Point(labelW, rowH), root.RectTransform, Anchor.TopLeft) { AbsoluteOffset = new Point(0, y) },
                TextManager.Get("ServerName"), lblCol, GUIStyle.Font, Alignment.CenterLeft);
            var nameBox = new GUITextBox(new RectTransform(new Point(inputW, rowH), root.RectTransform, Anchor.TopLeft) { AbsoluteOffset = new Point(inputX, y) },
                origName?.Text ?? "", font: GUIStyle.Font, style: "GUITextBox");
            nameBox.OnTextChanged += (_, txt) => { if (origName != null) { origName.Text = txt; } return true; };

            y += stepY;
            // Row 2: Server port (reads/writes modern portBox if present, defaults to 27015)
            GUITextBox? origPort = hostTab.GetAllChildren<GUITextBox>().FirstOrDefault(tb => tb != origName && tb != origPass && tb != nameBox && int.TryParse(tb.Text, out int p) && p > 1000);
            new GUITextBlock(new RectTransform(new Point(labelW, rowH), root.RectTransform, Anchor.TopLeft) { AbsoluteOffset = new Point(0, y) },
                TextManager.Get("ServerPort"), lblCol, GUIStyle.Font, Alignment.CenterLeft);
            var portBox = new GUITextBox(new RectTransform(new Point(inputW, rowH), root.RectTransform, Anchor.TopLeft) { AbsoluteOffset = new Point(inputX, y) },
                origPort?.Text ?? "27015", font: GUIStyle.Font, style: "GUITextBox");
            portBox.OnTextChanged += (_, txt) => { if (origPort != null) { origPort.Text = txt; } return true; };

            y += stepY;
            // Row 3: Max players [- 8 +] (exact Image 6!)
            int curMax = origMaxPlayers?.IntValue ?? 8;
            new GUITextBlock(new RectTransform(new Point(labelW, rowH), root.RectTransform, Anchor.TopLeft) { AbsoluteOffset = new Point(0, y) },
                TextManager.Get("MaxPlayers"), lblCol, GUIStyle.Font, Alignment.CenterLeft);
            var maxValText = new GUITextBlock(new RectTransform(new Point(GUI.IntScale(42f), rowH), root.RectTransform, Anchor.TopLeft) { AbsoluteOffset = new Point(inputX + GUI.IntScale(36f), y) },
                curMax.ToString(), new Color(210, 224, 236), GUIStyle.Font, Alignment.Center);
            var minusBtn = new GUIButton(new RectTransform(new Point(GUI.IntScale(30f), rowH), root.RectTransform, Anchor.TopLeft) { AbsoluteOffset = new Point(inputX, y) }, "-", style: "GUIButton")
            {
                OnClicked = (_, _) =>
                {
                    curMax = Math.Clamp(curMax - 1, 1, 16);
                    maxValText.Text = curMax.ToString();
                    if (origMaxPlayers != null) { origMaxPlayers.IntValue = curMax; }
                    return true;
                }
            };
            var plusBtn = new GUIButton(new RectTransform(new Point(GUI.IntScale(30f), rowH), root.RectTransform, Anchor.TopLeft) { AbsoluteOffset = new Point(inputX + GUI.IntScale(82f), y) }, "+", style: "GUIButton")
            {
                OnClicked = (_, _) =>
                {
                    curMax = Math.Clamp(curMax + 1, 1, 16);
                    maxValText.Text = curMax.ToString();
                    if (origMaxPlayers != null) { origMaxPlayers.IntValue = curMax; }
                    return true;
                }
            };
            _ = minusBtn; _ = plusBtn;

            y += stepY;
            // Row 4: Password
            new GUITextBlock(new RectTransform(new Point(labelW, rowH), root.RectTransform, Anchor.TopLeft) { AbsoluteOffset = new Point(0, y) },
                TextManager.Get("Password"), lblCol, GUIStyle.Font, Alignment.CenterLeft);
            var passBox = new GUITextBox(new RectTransform(new Point(inputW, rowH), root.RectTransform, Anchor.TopLeft) { AbsoluteOffset = new Point(inputX, y) },
                origPass?.Text ?? "", font: GUIStyle.Font, style: "GUITextBox");
            passBox.OnTextChanged += (_, txt) => { if (origPass != null) { origPass.Text = txt; } return true; };

            y += stepY;
            // Row 5: Public server tickbox
            var pubTick = new GUITickBox(new RectTransform(new Point(GUI.IntScale(260f), GUI.IntScale(24f)), root.RectTransform, Anchor.TopLeft) { AbsoluteOffset = new Point(GUI.IntScale(6f), y) },
                TextManager.Get("PublicServer"))
            {
                Selected = origPublic?.Selected ?? false,
                OnSelected = tb => { if (origPublic != null) { origPublic.Selected = tb.Selected; } return true; }
            };
            _ = pubTick;

            y += GUI.IntScale(36f);
            // Row 6: Attempt UPnP / Advanced toggle
            GUITickBox? origUpnp = hostTab.GetAllChildren<GUITickBox>().FirstOrDefault(t => t != origPublic && t != pubTick);
            var upnpTick = new GUITickBox(new RectTransform(new Point(GUI.IntScale(280f), GUI.IntScale(24f)), root.RectTransform, Anchor.TopLeft) { AbsoluteOffset = new Point(GUI.IntScale(6f), y) },
                TextManager.Get("AttemptUPnP").Fallback("Attempt UPnP port forwarding"))
            {
                Selected = origUpnp?.Selected ?? false,
                OnSelected = tb => { if (origUpnp != null) { origUpnp.Selected = tb.Selected; } return true; }
            };
            _ = upnpTick;

            // Compact "Advanced..." button bottom-left to access all modern Steam/PlayStyle/Campaign server options
            var advBtn = new GUIButton(
                new RectTransform(new Point(GUI.IntScale(120f), GUI.IntScale(28f)), root.RectTransform, Anchor.BottomLeft)
                {
                    AbsoluteOffset = new Point(0, GUI.IntScale(4f))
                },
                TextManager.Get("SettingsButton").Fallback("Advanced"),
                style: "GUIButton")
            {
                OnClicked = (_, _) =>
                {
                    root.Visible = false;
                    foreach (GUIComponent mc in modernChildren) { mc.Visible = true; }
                    // Expand hostTab cleanly for modern advanced view
                    hostTab.RectTransform.MaxSize = new Point(GUI.IntScale(1060f), GameMain.GraphicsHeight - GUI.IntScale(180f));
                    hostTab.RectTransform.NonScaledSize = new Point(GUI.IntScale(920f), GUI.IntScale(620f));
                    hostTab.RectTransform.RecalculateChildren(true);
                    return true;
                }
            };
            _ = advBtn;

            // Metallic "Start" button bottom-right (exact Image 6!)
            var startBtn = new GUIButton(
                new RectTransform(new Point(GUI.IntScale(120f), GUI.IntScale(32f)), root.RectTransform, Anchor.BottomRight)
                {
                    AbsoluteOffset = new Point(0, GUI.IntScale(4f))
                },
                TextManager.Get("StartServerButton"),
                style: "GUIButton")
            {
                OnClicked = (b, ud) =>
                {
                    if (origName != null) { origName.Text = nameBox.Text; }
                    if (origPass != null) { origPass.Text = passBox.Text; }
                    if (origPort != null) { origPort.Text = portBox.Text; }
                    if (origMaxPlayers != null) { origMaxPlayers.IntValue = curMax; }
                    if (origPublic != null) { origPublic.Selected = pubTick.Selected; }
                    if (origUpnp != null) { origUpnp.Selected = upnpTick.Selected; }
                    if (HostTryStartMethod != null)
                    {
                        return (bool)(HostTryStartMethod.Invoke(menu, new object?[] { b, ud }) ?? true);
                    }
                    return false;
                }
            };
            _ = startBtn;

            root.RectTransform.RecalculateChildren(true);
            LegacyUIStyleManager.RefreshComponentTree(root, new HashSet<GUIComponent>());
        }
        catch (Exception ex)
        {
            LegacyLogger.Warning($"BuildLegacyHostServerOverlay failed: {ex.Message}");
        }
    }

    private static void RemoveLegacyMenuControls(MainMenuScreen menu)
    {
        if (legacyOverlayRoot != null)
        {
            menu.Frame?.RemoveChild(legacyOverlayRoot);
            legacyOverlayRoot = null;
        }
        LegacyTabButtons.Clear();
        legacyModsButton = null;
        legacyModUpdatesBadge = null;
        legacyDlcNotifBadge = null;
        legacyQuitButton = null;
        legacyVersionText = null;
        legacyLegalContainer = null;
    }

    public static void Dispose()
    {
        try
        {
            if (GameMain.MainMenuScreen != null)
            {
                ApplyOrRestoreMenuLayout(GameMain.MainMenuScreen, false);
            }
        }
        catch (Exception ex) { LegacyLogger.WarnOnce("Main menu layout restoration", ex); }

        HiddenModernElements.Clear();
        LegacyTabButtons.Clear();
        backgroundTexture?.Dispose(); backgroundTexture = null;
        monsterTexture?.Dispose(); monsterTexture = null;
        titleTexture?.Dispose(); titleTexture = null;
        waterBumpTexture?.Dispose(); waterBumpTexture = null;
        menuWaterEffect?.Dispose(); menuWaterEffect = null;
        renderTarget?.Dispose(); renderTarget = null;
        waterShaderLogEmitted = false;
        texturesAttempted = false;
        menuLayoutApplied = false;
    }
}
