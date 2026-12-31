using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Barotrauma;
using Barotrauma.Items.Components;
using BarotraumaLegacyRestoration.Configuration;
using HarmonyLib;
using Microsoft.Xna.Framework;
#if CLIENT
using Barotrauma.Lights;
using BarotraumaLegacyRestoration.Sprites;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
#endif

namespace BarotraumaLegacyRestoration.Gameplay;

/// <summary>
/// Restores Barotrauma Legacy's distinctive ship turret &amp; periscope mechanics (compiled into
/// BOTH Client and Server and gated by the ServerAuthority setting 'legacy_turret_mechanics' for
/// full SP &amp; MP parity):
///
/// 1. Direct Proportional Rotation Physics (Legacy Turret.cs lines 124-154):
///    Replaces modern spring-damper inertia, low-skill wobble, and limit-bounce (angularVelocity *= -0.5f)
///    with Legacy's crisp proportional velocity step:
///        deltaRotation = Clamp(WrapAngle(targetRotation - rotation), -0.5f, 0.5f) * 5.0f;
///        rotation += deltaRotation * deltaTime;
///    stopping dead on target and dead at rotation limits.
///
/// 2. Legacy Hold-RMB Periscope Turret Control (Legacy Character.cs:982-986 &amp; Controller.cs:157-239):
///    - Interacting with a periscope / turret controller positions the player at the periscope WITHOUT
///      immediately locking the camera onto the turret.
///    - Holding RMB (InputType.Aim) transfers camera &amp; aiming control to the linked turret/searchlight/camera,
///      hides crew/chat/inventory HUDs, shows the Legacy Turret HUD, and enables LMB firing.
///    - Releasing RMB immediately returns camera &amp; normal HUD/inventory back to the character and blocks
///      accidental firing while not looking through the periscope.
///    - Cleanly handles modern default keybinding collision (Deselect == SecondaryMouse == Aim) and
///      allows stepping off with E / Escape / A / D while not holding RMB (synced via EmulateInput in MP).
///    - AI crew bots (AICharacter) are unaffected and continue operating turrets normally.
///
/// 3. Legacy Top-Center Turret HUD &amp; Single-Cursor Crosshair (Client-only, Legacy Turret.cs lines 98-151):
///    - Legacy HudTint overlay
///    - Top-center 220x28 supercapacitor charge bar (Green/Red) with white required-charge threshold mark
///    - Top-center 60x32 ammo slots row directly beneath the charge bar
///    - Legacy ready/disabled crosshair at mouse position + crisp barrel alignment indicator when slewing.
/// </summary>
[HarmonyPatch(typeof(Turret))]
internal static class TurretMechanicsPatch
{
    private static readonly AccessTools.FieldRef<Turret, float> MinRotationField =
        AccessTools.FieldRefAccess<Turret, float>("minRotation");
    private static readonly AccessTools.FieldRef<Turret, float> MaxRotationField =
        AccessTools.FieldRefAccess<Turret, float>("maxRotation");
    private static readonly AccessTools.FieldRef<Turret, float> TargetRotationField =
        AccessTools.FieldRefAccess<Turret, float>("targetRotation");
    private static readonly AccessTools.FieldRef<Turret, float> BarrelRotationField =
        AccessTools.FieldRefAccess<Turret, float>("barrelRotation");
#if CLIENT
    private static readonly AccessTools.FieldRef<Turret, float> RailSpriteRotationField =
        AccessTools.FieldRefAccess<Turret, float>("railSpriteRotation");
#endif
    private static readonly AccessTools.FieldRef<Turret, float> AngularVelocityField =
        AccessTools.FieldRefAccess<Turret, float>("angularVelocity");
    private static readonly AccessTools.FieldRef<Turret, float> ReloadField =
        AccessTools.FieldRefAccess<Turret, float>("reload");
    private static readonly AccessTools.FieldRef<Turret, bool> IsSlowTurretField =
        AccessTools.FieldRefAccess<Turret, bool>("isSlowTurret");

    [HarmonyPatch(nameof(Turret.Update))]
    [HarmonyPrefix]
    private static void UpdatePrefix(Turret __instance, out (bool Active, float PrevBarrelRot) __state)
    {
        if (!LegacyConfig.LegacyTurretMechanics)
        {
            __state = default;
            return;
        }
        __state = (true, __instance.BarrelRotation);
    }

    [HarmonyPatch(nameof(Turret.Update))]
    [HarmonyPostfix]
    private static void UpdatePostfix(Turret __instance, float deltaTime, (bool Active, float PrevBarrelRot) __state)
    {
        if (!__state.Active || !LegacyConfig.LegacyTurretMechanics) { return; }

        float minRot = MinRotationField(__instance);
        float maxRot = MaxRotationField(__instance);
        if (MathUtils.NearlyEqual(minRot, maxRot)) { return; }

        float targetRot = TargetRotationField(__instance);
        float mid = (minRot + maxRot) * 0.5f;
        float maxDist = (maxRot - minRot) * 0.5f;
        bool fullCircle = (maxRot - minRot) >= (MathHelper.TwoPi - 0.02f);

        if (!fullCircle)
        {
            float targetMidDiff = MathHelper.WrapAngle(targetRot - mid);
            if (Math.Abs(targetMidDiff) > maxDist)
            {
                targetRot = targetMidDiff < 0.0f ? minRot : maxRot;
                TargetRotationField(__instance) = targetRot;
            }
        }

        // Exact Legacy Turret.cs proportional clamped angular step (zero spring inertia, zero wobble!)
        float diff = MathHelper.WrapAngle(targetRot - __state.PrevBarrelRot);
        if (!fullCircle)
        {
            float rotMidDiff = MathHelper.WrapAngle(__state.PrevBarrelRot - mid);
            float distMax = MathHelper.WrapAngle(targetRot - maxRot);
            float distMin = MathHelper.WrapAngle(targetRot - minRot);
            if (Math.Abs(distMax) < Math.Abs(distMin) && rotMidDiff < 0f && diff < 0f)
            {
                diff += MathHelper.TwoPi;
            }
            else if (Math.Abs(distMax) > Math.Abs(distMin) && rotMidDiff > 0f && diff > 0f)
            {
                diff -= MathHelper.TwoPi;
            }
        }

        float maxVel = IsSlowTurretField(__instance) ? 2.1f : 2.5f; // Legacy: Clamp(diff, -0.5, 0.5) * 5.0 = ±2.5 rad/s
        float deltaRotation = MathHelper.Clamp(diff * 5.0f, -maxVel, maxVel);
        float newRotation = __state.PrevBarrelRot + deltaRotation * deltaTime;

        if (!fullCircle)
        {
            float newMidDiff = MathHelper.WrapAngle(newRotation - mid);
            if (newMidDiff < -maxDist)
            {
                newRotation = minRot;
                deltaRotation = 0f;
            }
            else if (newMidDiff > maxDist)
            {
                newRotation = maxRot;
                deltaRotation = 0f;
            }
        }

        BarrelRotationField(__instance) = newRotation;
#if CLIENT
        RailSpriteRotationField(__instance) = newRotation + MathHelper.PiOver2;
#endif
        // Report instantaneous velocity for audio without spring bounce/wobble
        AngularVelocityField(__instance) = Math.Abs(diff) < 0.005f ? 0f : deltaRotation;
        __instance.UpdateLightComponents();
    }

#if CLIENT
    private static readonly AccessTools.FieldRef<Turret, Camera?> CamField =
        AccessTools.FieldRefAccess<Turret, Camera?>("cam");
    private static readonly AccessTools.FieldRef<Turret, Vector2> CrosshairPosField =
        AccessTools.FieldRefAccess<Turret, Vector2>("crosshairPos");

    [HarmonyPatch(nameof(Turret.DrawHUD))]
    [HarmonyPrefix]
    private static bool DrawHUDPrefix(Turret __instance, SpriteBatch spriteBatch, Character character)
    {
        if (!LegacyConfig.LegacyTurretMechanics) { return true; }

        // 1. Legacy HudTint overlay (exact Legacy Turret.cs lines 100-104)
        if (__instance.HudTint.A > 0)
        {
            GUI.DrawRectangle(
                spriteBatch,
                new Rectangle(0, 0, GameMain.GraphicsWidth, GameMain.GraphicsHeight),
                new Color(__instance.HudTint.R, __instance.HudTint.G, __instance.HudTint.B) * (__instance.HudTint.A / 255.0f),
                isFilled: true);
        }

        // Gather loaded ammo from turret + linked loaders
        var availableAmmo = new List<Item?>();
        void AddContainerAmmo(ItemContainer? container)
        {
            if (container?.Inventory == null) { return; }
            var items = container.Inventory.AllItems.ToList();
            availableAmmo.AddRange(items);
            int emptySlots = Math.Max(0, container.Inventory.Capacity - items.Count);
            for (int i = 0; i < emptySlots; i++) { availableAmmo.Add(null); }
        }
        AddContainerAmmo(__instance.Item.GetComponent<ItemContainer>());
        foreach (MapEntity linked in __instance.Item.linkedTo)
        {
            if (linked is Item linkedItem) { AddContainerAmmo(linkedItem.GetComponent<ItemContainer>()); }
        }

        // Gather connected battery/supercapacitor charge
        float availableCharge = 0f;
        float batteryCapacity = 0f;
        foreach (PowerContainer battery in __instance.Item.GetConnectedComponents<PowerContainer>())
        {
            if (battery.OutputDisabled) { continue; }
            availableCharge += battery.Charge;
            batteryCapacity += battery.Capacity;
        }

        float reqPower = __instance.GetPowerRequiredToShoot();
        float chargeRate = reqPower <= 0f ? 1f : (batteryCapacity > 0f ? MathHelper.Clamp(availableCharge / batteryCapacity, 0f, 1f) : 0f);
        bool charged = reqPower <= 0f || __instance.HasPowerToShoot();
        float reload = ReloadField(__instance);
        bool hasAmmo = __instance.LaunchWithoutProjectile || availableAmmo.Any(a => a != null);
        bool readyToFire = reload <= 0f && charged && !__instance.MaxActiveProjectilesReached && hasAmmo;

        // 2. Legacy TOP-CENTER 220x28 supercapacitor charge bar (exact Legacy Turret.cs lines 56-57 & 116-126)
        int barW = GUI.IntScale(220f);
        int barH = GUI.IntScale(28f);
        int barX = GameMain.GraphicsWidth / 2 - barW / 2;
        int barY = GUI.IntScale(20f);

        if (Industry.ClassicIndustryUnit.IsSaw(__instance.Item) && __instance.Item.GetComponent<Industry.ClassicIndustryUnit>() is {} saw)
        {
            float percent=saw.PowerPack()?.ConditionPercentage ?? 0;
            var rect=new Rectangle(barX,barY,barW,barH);
            GUI.DrawRectangle(spriteBatch,rect,new Color(8,12,18,215),isFilled:true);
            GUI.DrawRectangle(spriteBatch,new Rectangle(barX+2,barY+2,(int)((barW-4)*percent/100f),barH-4),new Color(72,116,92),isFilled:true);
            GUI.DrawString(spriteBatch,new Vector2(barX+6,barY+2),TextManager.Get("classicindustry.packcharge").Value+" "+(int)percent+"%",Color.White,font:GUIStyle.SmallFont);
        }
        else if (__instance.ShowChargeIndicator && reqPower > 0f)
        {
            Rectangle barRect = new Rectangle(barX, barY, barW, barH);
            GUI.DrawRectangle(spriteBatch, barRect, new Color(8, 12, 18, 210), isFilled: true);

            Color fillColor = charged ? new Color(75, 200, 95, 235) : new Color(215, 50, 50, 235);
            int fillW = (int)((barW - 4) * chargeRate);
            if (fillW > 0)
            {
                GUI.DrawRectangle(spriteBatch, new Rectangle(barX + 2, barY + 2, fillW, barH - 4), fillColor, isFilled: true);
            }

            // White vertical required-charge threshold tick (exact Legacy Turret.cs lines 122-125)
            if (batteryCapacity > 0f)
            {
                float reqRatio = MathHelper.Clamp(reqPower / (batteryCapacity * 3600f), 0f, 1f);
                int reqX = barX + (int)(reqRatio * barW);
                GUI.DrawRectangle(spriteBatch, new Rectangle(reqX, barY, 3, barH), Color.White * 0.65f, isFilled: true);
            }

            GUI.DrawRectangle(spriteBatch, barRect, new Color(135, 160, 182, 220), isFilled: false, thickness: 1.5f);
        }

        // 3. Legacy TOP-CENTER loaded projectiles row at Y=60 (exact Legacy Turret.cs lines 128-141)
        if (__instance.ShowProjectileIndicator && availableAmmo.Count > 0)
        {
            Point slotSize = new Point(GUI.IntScale(60f), GUI.IntScale(32f));
            int spacing = GUI.IntScale(5f);
            int slotsPerRow = Math.Min(availableAmmo.Count, 6);
            int totalW = slotSize.X * slotsPerRow + spacing * (slotsPerRow - 1);
            Point basePos = new Point(GameMain.GraphicsWidth / 2 - totalW / 2, barY + barH + GUI.IntScale(12f));

            for (int i = 0; i < availableAmmo.Count; i++)
            {
                int col = i % slotsPerRow;
                int row = i / slotsPerRow;
                Rectangle slotRect = new Rectangle(
                    basePos.X + col * (slotSize.X + spacing),
                    basePos.Y + row * (slotSize.Y + spacing),
                    slotSize.X,
                    slotSize.Y);

                GUI.DrawRectangle(spriteBatch, slotRect, new Color(12, 18, 26, 200), isFilled: true);
                GUI.DrawRectangle(spriteBatch, slotRect, new Color(110, 134, 156, 200), isFilled: false, thickness: 1f);

                Item? ammoItem = availableAmmo[i];
                if (ammoItem != null)
                {
                    Sprite? icon = ammoItem.Prefab.InventoryIcon ?? ammoItem.Sprite;
                    if (icon != null)
                    {
                        float iconScale = Math.Min(
                            (slotRect.Width - 6f) / Math.Max(1f, icon.size.X),
                            (slotRect.Height - 6f) / Math.Max(1f, icon.size.Y));
                        icon.Draw(spriteBatch, slotRect.Center.ToVector2(), ammoItem.GetInventoryIconColor(), icon.Origin, 0f, iconScale);
                    }
                    // Condition bar for ammo boxes (e.g. coilgun/pulse laser/chaingun)
                    if (ammoItem.ConditionPercentage < 99.9f)
                    {
                        float cond = MathHelper.Clamp(ammoItem.Condition / Math.Max(1f, ammoItem.MaxCondition), 0f, 1f);
                        GUI.DrawRectangle(
                            spriteBatch,
                            new Rectangle(slotRect.X + 2, slotRect.Bottom - 5, (int)((slotRect.Width - 4) * cond), 3),
                            cond > 0.25f ? new Color(110, 195, 135) : new Color(220, 65, 65),
                            isFilled: true);
                    }
                }
            }
        }

        // 4. Legacy Crosshair at MousePosition (ready vs disabled) + subtle barrel-alignment dot while slewing
        GUI.HideCursor = GUI.MouseOn == null && !GameMain.Instance.Paused;
        if (GUI.HideCursor)
        {
            Vector2 mousePos = PlayerInput.MousePosition;
            Vector2 barrelScreenPos = CrosshairPosField(__instance);
            Camera? cam = CamField(__instance);
            float scale = cam == null ? 1f : MathF.Sqrt(Math.Max(0.25f, cam.Zoom));

            if (LegacySpriteManager.TryGetTurretCrosshair(__instance.Item, readyToFire, out Texture2D? chTex, out Rectangle chRect) && chTex != null)
            {
                spriteBatch.Draw(
                    chTex,
                    mousePos,
                    chRect,
                    readyToFire ? Color.White : Color.White * 0.55f,
                    0f,
                    new Vector2(chRect.Width / 2f, chRect.Height / 2f),
                    scale,
                    SpriteEffects.None,
                    0f);
            }
            else
            {
                // Crisp fallback industrial crosshair if sprite unavailable
                Color chColor = readyToFire ? new Color(170, 225, 255, 220) : new Color(210, 75, 75, 165);
                int r = GUI.IntScale(14f);
                GUI.DrawLine(spriteBatch, mousePos - new Vector2(r, 0), mousePos + new Vector2(r, 0), chColor, width: 1.5f);
                GUI.DrawLine(spriteBatch, mousePos - new Vector2(0, r), mousePos + new Vector2(0, r), chColor, width: 1.5f);
            }

            // Show subtle barrel direction marker when barrel hasn't reached mouse cursor yet
            if (Vector2.DistanceSquared(barrelScreenPos, mousePos) > 144f)
            {
                Color aimCol = readyToFire ? new Color(125, 205, 235, 145) : new Color(200, 90, 90, 110);
                int m = GUI.IntScale(5f);
                GUI.DrawRectangle(
                    spriteBatch,
                    new Rectangle((int)barrelScreenPos.X - m, (int)barrelScreenPos.Y - m, m * 2, m * 2),
                    aimCol,
                    isFilled: false,
                    thickness: 1.5f);
            }
        }

        return false;
    }
#endif
}

/// <summary>
/// Restores Barotrauma Legacy's hold-RMB periscope / turret control interaction (v0.9.10),
/// gated by <see cref="LegacyConfig.LegacyTurretMechanics"/> (ServerAuthority, ON by default):
/// - Selecting a periscope or position_out turret controller positions the player at the device
///   WITHOUT hijacking the camera.
/// - Holding RMB (<see cref="InputType.Aim"/>) shifts camera &amp; light focus to the linked turret,
///   enables cursor aiming and LMB firing, and displays the Legacy Turret HUD.
/// - Releasing RMB smoothly returns the camera and standard HUD/inventory to the character.
/// - AI bots are never gated by Aim input and operate turrets normally.
/// </summary>
internal static class LegacyPeriscopeControlManager
{
    private static readonly FieldInfo? FocusTargetFieldInfo = AccessTools.Field(typeof(Controller), "focusTarget");
    private static readonly FieldInfo? ControllerCamFieldInfo = AccessTools.Field(typeof(Controller), "cam");
    private static readonly AccessTools.FieldRef<Controller, Item?>? FocusTargetRef =
        FocusTargetFieldInfo != null ? AccessTools.FieldRefAccess<Controller, Item?>(FocusTargetFieldInfo) : null;
    private static readonly AccessTools.FieldRef<Controller, Camera?>? ControllerCamRef =
        ControllerCamFieldInfo != null ? AccessTools.FieldRefAccess<Controller, Camera?>(ControllerCamFieldInfo) : null;

#if CLIENT
    private static readonly MethodInfo? HideHUDsMethod = AccessTools.Method(typeof(Controller), "HideHUDs", new[] { typeof(bool) });
    private static readonly Action<Controller, bool>? HideHUDsDelegate =
        HideHUDsMethod != null ? (Action<Controller, bool>)Delegate.CreateDelegate(typeof(Action<Controller, bool>), HideHUDsMethod) : null;
#endif

    private static readonly Identifier PeriscopeTag = "periscope".ToIdentifier();

    /// <summary>
    /// Identifies periscopes and remote turret/camera controllers (items with a "position_out" output
    /// or "periscope" tag, excluding ForceUserToStayAttached pods/crates, chairs, beds, buttons, and switches).
    /// </summary>
    internal static bool IsTurretPeriscopeController(Controller? controller)
    {
        if (controller?.Item == null || controller.ForceUserToStayAttached) { return false; }
        if (controller.Item.HasTag(PeriscopeTag)) { return true; }
        if (controller.Item.Connections != null)
        {
            foreach (Connection c in controller.Item.Connections)
            {
                if (c.Name == "position_out")
                {
                    return true;
                }
            }
        }
        return false;
    }

    /// <summary>
    /// Returns true when Legacy hold-RMB gating applies to this (controller, character) pair.
    /// Explicitly restricts hold-RMB gating to human-controlled characters (local Controlled player or
    /// multiplayer remote player) so AI crew gunners and NPCs always operate turrets normally.
    /// </summary>
    internal static bool ShouldRequireHoldRmb(Controller? controller, Character? character)
    {
        if (!LegacyConfig.LegacyTurretMechanics || controller == null || character == null) { return false; }
        if (!IsTurretPeriscopeController(controller)) { return false; }
        if (!character.IsPlayer && !character.IsRemotePlayer) { return false; }
        return true;
    }

    internal static bool HandleControllerSecondaryUsePrefix(Controller controller, float deltaTime, Character? character, ref bool result)
    {
        if (!ShouldRequireHoldRmb(controller, character) || character == null)
        {
            return true;
        }

        if (character.IsKeyDown(InputType.Aim))
        {
            // Holding RMB: let vanilla Controller.SecondaryUse transfer ViewTarget/camera to linked turret & aim!
            return true;
        }

        // Not holding RMB: keep camera & HUD on character and stop sending turret aiming signals
        if (FocusTargetRef != null)
        {
            FocusTargetRef(controller) = null;
        }

        if (character.ViewTarget is Item)
        {
            character.ViewTarget = null;
        }

#if CLIENT
        if (character == Character.Controlled)
        {
            if (LightManager.ViewTarget != character)
            {
                LightManager.ViewTarget = character;
            }
            HideHUDsDelegate?.Invoke(controller, false);

            Camera? cam = ControllerCamRef?.Invoke(controller) ?? GameMain.GameScreen?.Cam;
            if (cam != null)
            {
                cam.TargetPos = character.WorldPosition;
                float returnOffset = GameSettings.CurrentConfig.EnableMouseLook ? 250f : 0f;
                cam.OffsetAmount = MathHelper.Lerp(cam.OffsetAmount, returnOffset, MathHelper.Clamp(deltaTime * 10.0f, 0f, 1f));
            }
        }
#endif

        result = false;
        return false;
    }

    internal static bool HandleControllerUsePrefix(Controller controller, Character? activator, ref bool result)
    {
        if (!ShouldRequireHoldRmb(controller, activator) || activator == null)
        {
            return true;
        }

        // Exact Legacy Controller.cs:171: RequireAimToUse — cannot fire turret while not holding RMB
        if (!activator.IsKeyDown(InputType.Aim))
        {
            result = false;
            return false;
        }

        return true;
    }

#if CLIENT
    /// <summary>
    /// Called from PluginHandleEscapeKeyDelegate BEFORE GameMain.Update considers opening the Pause Menu.
    /// When the local player is standing at a Legacy periscope (whether actively aiming via RMB or in
    /// standby without ViewTarget), Escape cleanly steps off the periscope FIRST without simultaneously
    /// toggling the Pause Menu; a subsequent Escape press opens the Pause Menu normally.
    /// </summary>
    internal static bool TryHandleEscapeStepOff(Character? character)
    {
        if (!LegacyConfig.LegacyTurretMechanics || character == null || character != Character.Controlled)
        {
            return false;
        }

        Item? selected = character.SelectedItem;
        Controller? ctrl = selected?.GetComponent<Controller>();
        if (ctrl == null || ctrl.User != character || !ShouldRequireHoldRmb(ctrl, character))
        {
            return false;
        }

        if (GameMain.Client != null)
        {
            character.EmulateInput(InputType.Deselect);
        }
        character.SelectedItem = null;
        character.ViewTarget = null;
        character.FollowCursor = true;
        if (LightManager.ViewTarget != character)
        {
            LightManager.ViewTarget = character;
        }
        HideHUDsDelegate?.Invoke(ctrl, false);
        return true;
    }

    internal static bool HandleLocalPeriscopeInteractionPrefix(Character character)
    {
        if (!LegacyConfig.LegacyTurretMechanics || character == null || character != Character.Controlled)
        {
            return true;
        }

        Item? selected = character.SelectedItem;
        Controller? ctrl = selected?.GetComponent<Controller>();
        if (ctrl == null || ctrl.User != character || !ShouldRequireHoldRmb(ctrl, character))
        {
            return true;
        }

        var bindings = GameSettings.CurrentConfig.KeyMap.Bindings;
        bool deselectSharesAim = bindings[InputType.Deselect] == bindings[InputType.Aim];

        // Prevent modern default Deselect=SecondaryMouse from kicking the player off the periscope when holding RMB!
        if (deselectSharesAim)
        {
            character.ClearInput(InputType.Deselect);
        }

        bool holdingAim = character.IsKeyDown(InputType.Aim);
        if (!holdingAim)
        {
            bool useIsKeyboard = bindings[InputType.Use].MouseButton == MouseButton.None;
            bool selectIsKeyboard = bindings[InputType.Select].MouseButton == MouseButton.None;

            // v0.9.11: Allow A/D step-off on periscopes even when ctrl.UserPos == Vector2.Zero
            // (where modern UserInCorrectPosition is false), and ensure FollowCursor stays enabled on exit.
            bool canStepOffHorizontal = ctrl.UserInCorrectPosition || ctrl.UserPos == Vector2.Zero;
            bool wantsStepOff =
                PlayerInput.KeyHit(Keys.Escape) ||
                (useIsKeyboard && character.IsKeyHit(InputType.Use)) ||
                (selectIsKeyboard && character.IsKeyHit(InputType.Select)) ||
                (canStepOffHorizontal && (character.IsKeyHit(InputType.Left) || character.IsKeyHit(InputType.Right)));

            if (wantsStepOff)
            {
                if (GameMain.Client != null)
                {
                    character.EmulateInput(InputType.Deselect);
                }
                character.SelectedItem = null;
                character.ViewTarget = null;
                character.FollowCursor = true;
                if (LightManager.ViewTarget != character)
                {
                    LightManager.ViewTarget = character;
                }
                HideHUDsDelegate?.Invoke(ctrl, false);
                return false;
            }
        }

        return true;
    }

    internal static void DrawStandbyPeriscopeHint(Controller controller, SpriteBatch spriteBatch, Character? character)
    {
        if (character == null || character != Character.Controlled) { return; }
        if (character.ViewTarget != null || !ShouldRequireHoldRmb(controller, character)) { return; }
        if (character.SelectedItem != controller.Item || controller.User != character) { return; }
        if (GUI.PauseMenuOpen || GUI.InputBlockingMenuOpen) { return; }

        string aimKey = GameSettings.CurrentConfig.KeyMap.Bindings[InputType.Aim].Name.Value;
        string releaseKey = GameSettings.CurrentConfig.KeyMap.Bindings[InputType.Use].MouseButton == MouseButton.None
            ? GameSettings.CurrentConfig.KeyMap.Bindings[InputType.Use].Name.Value
            : "E";

        LocalizedString prompt = TextManager.GetWithVariables(
            "legacyrestoration.periscope.holdaimhint",
            ("[aim]", aimKey),
            ("[release]", releaseKey))
            .Fallback($"Hold [{aimKey}] to operate turret  |  [{releaseKey} / A / D] Step away");

        GUIFont? font = GUIStyle.SmallFont ?? GUIStyle.Font;
        if (font == null) { return; }

        Vector2 size = font.MeasureString(prompt);
        int padX = GUI.IntScale(12f);
        int padY = GUI.IntScale(5f);
        int boxW = (int)size.X + padX * 2;
        int boxH = (int)size.Y + padY * 2;
        Rectangle rect = new Rectangle(
            GameMain.GraphicsWidth / 2 - boxW / 2,
            GameMain.GraphicsHeight - boxH - GUI.IntScale(24f),
            boxW,
            boxH);

        GUI.DrawRectangle(spriteBatch, rect, new Color(10, 15, 22, 195), isFilled: true);
        GUI.DrawRectangle(spriteBatch, rect, new Color(110, 140, 165, 200), isFilled: false, thickness: 1f);
        font.DrawString(spriteBatch, prompt.Value, new Vector2(rect.X + padX, rect.Y + padY), new Color(205, 224, 240, 235));
    }
#endif
}

[HarmonyPatch(typeof(Controller))]
internal static class LegacyPeriscopeControllerPatches
{
    [HarmonyPatch(nameof(Controller.SecondaryUse))]
    [HarmonyPrefix]
    private static bool SecondaryUsePrefix(Controller __instance, float deltaTime, Character character, ref bool __result)
    {
        return LegacyPeriscopeControlManager.HandleControllerSecondaryUsePrefix(__instance, deltaTime, character, ref __result);
    }

    [HarmonyPatch(nameof(Controller.Use))]
    [HarmonyPrefix]
    private static bool UsePrefix(Controller __instance, Character activator, ref bool __result)
    {
        return LegacyPeriscopeControlManager.HandleControllerUsePrefix(__instance, activator, ref __result);
    }

#if CLIENT
    [HarmonyPatch(nameof(Controller.DrawHUD))]
    [HarmonyPostfix]
    private static void DrawHUDPostfix(Controller __instance, SpriteBatch spriteBatch, Character character)
    {
        LegacyPeriscopeControlManager.DrawStandbyPeriscopeHint(__instance, spriteBatch, character);
    }
#endif
}

#if CLIENT
[HarmonyPatch(typeof(Character), nameof(Character.DoInteractionUpdate))]
internal static class LegacyPeriscopeInteractionPatch
{
    private static bool Prefix(Character __instance)
    {
        return LegacyPeriscopeControlManager.HandleLocalPeriscopeInteractionPrefix(__instance);
    }
}

[HarmonyPatch(typeof(CharacterHUD), nameof(CharacterHUD.ShouldDrawInventory))]
internal static class LegacyPeriscopeInventoryVisibilityPatch
{
    private static void Postfix(Character character, ref bool __result)
    {
        if (__result || !LegacyConfig.LegacyTurretMechanics || character == null || character.Removed || character.IsKnockedDown)
        {
            return;
        }
        if (CharacterHUD.HideHUD || CharacterHUD.IsCampaignInterfaceOpen || ConversationAction.FadeScreenToBlack)
        {
            return;
        }
        if (Screen.Selected is GameScreen { ForceFadeToBlack: not false })
        {
            return;
        }

        // Keep player HUD/inventory visible while standing at a periscope without holding RMB
        Controller? ctrl = character.SelectedItem?.GetComponent<Controller>();
        if (ctrl != null && ctrl.User == character && character.ViewTarget == null &&
            LegacyPeriscopeControlManager.ShouldRequireHoldRmb(ctrl, character))
        {
            __result = true;
        }
    }
}
#endif
