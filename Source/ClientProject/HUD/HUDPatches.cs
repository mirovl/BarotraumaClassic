using System.Collections.Generic;
using System.Reflection.Emit;
using Barotrauma;
using Barotrauma.Items.Components;
using BarotraumaLegacyRestoration.Configuration;
using BarotraumaLegacyRestoration.UI;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace BarotraumaLegacyRestoration.HUD;

[HarmonyPatch(typeof(CharacterHUD))]
internal static class HUDPatches
{
    [HarmonyPatch(nameof(CharacterHUD.Draw))]
    [HarmonyPrefix]
    private static void DrawPrefix(out bool __state)
    {
        // Temporarily suppress modern floating boxed item highlight text while Legacy bottom-center
        // plain interaction prompt (Image 1) is enabled, restoring GUI.DisableItemHighlights cleanly in Postfix!
        __state = GUI.DisableItemHighlights;
        if (LegacyHUDWidgets.IsLegacyHudActive)
        {
            GUI.DisableItemHighlights = true;
        }
    }

    [HarmonyPatch(nameof(CharacterHUD.Draw))]
    [HarmonyPostfix]
    private static void DrawPostfix(SpriteBatch spriteBatch, Character character, Camera cam, bool __state)
    {
        GUI.DisableItemHighlights = __state;
        PhysicsFoundation.DynamicOcean.Draw(spriteBatch,character,cam);
        if (!LegacyConfig.LegacyHUD) { return; }
        LegacyHUDManager.DrawLegacyHUD(spriteBatch, character);
        LegacyHUDWidgets.DrawLegacyInteractionPrompt(spriteBatch, character);
        LegacyHUDWidgets.DrawAndHandleLegacyCrewList(spriteBatch);
        LegacyCrewCommanderUI.DrawAndHandle(spriteBatch, GameMain.GameSession?.CrewManager);
    }

    [HarmonyPatch(nameof(CharacterHUD.MouseOnCharacterPortrait))]
    [HarmonyPrefix]
    private static bool MouseOnCharacterPortraitPrefix(ref bool __result)
    {
        if (LegacyHUDWidgets.IsLegacyHudActive)
        {
            // Bottom-right portrait card is suppressed in Legacy HUD; medical access is via H or bottom-left [+] / Health bar
            __result = false;
            return false;
        }
        return true;
    }
}

/// <summary>
/// Suppresses vanilla's duplicate bottom-right character portrait card (Background, JobIcon, Portrait, Wallet Foreground)
/// ONLY inside HUDLayoutSettings.BottomRightInfoArea / PortraitArea when Legacy HUD is active, leaving all other
/// CharacterInfo portraits (Top-Left Legacy Crew List, TabMenu, Lobby, Character Editor) 100% untouched!
/// </summary>
[HarmonyPatch(typeof(CharacterInfo))]
internal static class LegacyBottomRightPortraitSuppressPatches
{
    [HarmonyPatch(nameof(CharacterInfo.DrawBackground))]
    [HarmonyPrefix]
    private static bool DrawBackgroundPrefix() => !LegacyHUDWidgets.IsLegacyHudActive;

    [HarmonyPatch(nameof(CharacterInfo.DrawForeground))]
    [HarmonyPrefix]
    private static bool DrawForegroundPrefix() => !LegacyHUDWidgets.IsLegacyHudActive;

    [HarmonyPatch(nameof(CharacterInfo.DrawJobIcon))]
    [HarmonyPrefix]
    private static bool DrawJobIconPrefix(Rectangle area)
    {
        if (LegacyHUDWidgets.IsLegacyHudActive && area.Intersects(HUDLayoutSettings.BottomRightInfoArea))
        {
            return false;
        }
        return true;
    }

    [HarmonyPatch(nameof(CharacterInfo.DrawIcon))]
    [HarmonyPrefix]
    [HarmonyPriority(Priority.First)]
    private static bool DrawIconPrefix(Vector2 screenPos, bool flip)
    {
        if (LegacyHUDWidgets.IsLegacyHudActive && flip)
        {
            Point pt = screenPos.ToPoint();
            if (HUDLayoutSettings.PortraitArea.Contains(pt) || HUDLayoutSettings.BottomRightInfoArea.Contains(pt))
            {
                return false;
            }
        }
        return true;
    }
}

/// <summary>
/// Restores Barotrauma Legacy's compact bottom-left CharacterInventory AND functional two-hand-slot mechanics:
/// - Keeps LeftHand &amp; RightHand slots permanently visible (HideIfEmpty = false) so items physically move
///   between Any pockets and LeftHand/RightHand instead of staying dual-slotted in pockets;
/// - Merges LeftHand + RightHand rects into a single double-wide slot when holding 2-handed items;
/// - Remembers each equipped item's home pocket slot so pressing hotkeys 1..0 on an empty pocket toggles
///   the held item cleanly back into that pocket, and double-click unequip restores it to its home pocket;
/// - Smoothly handles dragging a 2-handed item onto an empty hand while the other hand holds a stowable 1H item;
/// - Locks personalSlotArea and clears invisible modern EquipButtonRect hitboxes.
/// </summary>
[HarmonyPatch(typeof(CharacterInventory))]
internal static class LegacyCharacterInventoryPatches
{
    [HarmonyPatch("SetSlotPositions")]
    [HarmonyPostfix]
    private static void SetSlotPositionsPostfix(CharacterInventory __instance)
    {
        LegacyHUDWidgets.SyncLegacyHandSlots(__instance);
        LegacyHUDWidgets.ApplyLegacyInventorySlotLayout(__instance);
    }

    [HarmonyPatch(nameof(CharacterInventory.CreateSlots))]
    [HarmonyPostfix]
    private static void CreateSlotsPostfix(CharacterInventory __instance)
    {
        LegacyHUDWidgets.SyncLegacyHandSlots(__instance);
        LegacyHUDWidgets.ApplyLegacyInventorySlotLayout(__instance);
    }

    [HarmonyPatch(nameof(CharacterInventory.HideSlot))]
    [HarmonyPostfix]
    private static void HideSlotPostfix(CharacterInventory __instance, int i, ref bool __result)
    {
        LegacyHUDWidgets.AdjustHideSlotForLegacyHands(__instance, i, ref __result);
    }

    [HarmonyPatch(nameof(CharacterInventory.Update))]
    [HarmonyPrefix]
    private static void UpdatePrefix(CharacterInventory __instance)
    {
        LegacyHUDWidgets.SyncLegacyHandSlots(__instance);
    }

    [HarmonyPatch(nameof(CharacterInventory.UpdateSlotInput))]
    [HarmonyPrefix]
    private static void UpdateSlotInputPrefix(CharacterInventory __instance, out int __state)
    {
        __state = LegacyHUDWidgets.PrepareLegacySlotHotkeyInput(__instance);
    }

    [HarmonyPatch(nameof(CharacterInventory.UpdateSlotInput))]
    [HarmonyPostfix]
    private static void UpdateSlotInputPostfix(CharacterInventory __instance, int __state)
    {
        LegacyHUDWidgets.CompleteLegacyEmptyPocketHotkeyToggle(__instance, __state);
    }

    [HarmonyPatch("QuickUseItem")]
    [HarmonyPrefix]
    private static bool QuickUseItemPrefix(
        CharacterInventory __instance,
        object[] __args)
    {
        if (__args == null || __args.Length < 6 || __args[0] is not Item item)
        {
            return true;
        }
        bool allowEquip = __args[1] is bool ae && ae;
        bool allowInventorySwap = __args[2] is bool ais && ais;
        bool allowApplyTreatment = __args[3] is bool aat && aat;
        string? actionName = __args[4]?.ToString();
        bool playSound = __args[5] is bool ps && ps;
        return LegacyHUDWidgets.OnLegacyQuickUseItem(__instance, item, allowEquip, allowInventorySwap, allowApplyTreatment, actionName, playSound);
    }

    [HarmonyPatch(nameof(CharacterInventory.TryPutItem), new[]
    {
        typeof(Item),
        typeof(int),
        typeof(bool),
        typeof(bool),
        typeof(Character),
        typeof(bool),
        typeof(bool),
        typeof(bool),
        typeof(bool),
        typeof(bool)
    })]
    [HarmonyPrefix]
    private static bool TryPutItemByIndexPrefix(
        CharacterInventory __instance,
        Item item,
        int index,
        bool allowSwapping,
        bool allowCombine,
        Character user,
        bool createNetworkEvent,
        bool ignoreCondition,
        bool triggerOnInsertedEffects,
        bool ignoreStuckInHand,
        bool allowReplacingIntactLimb,
        ref bool __result)
    {
        return LegacyHUDWidgets.OnLegacyTryPutItemByIndex(
            __instance,
            item,
            index,
            allowSwapping,
            allowCombine,
            user,
            createNetworkEvent,
            ignoreCondition,
            triggerOnInsertedEffects,
            ignoreStuckInHand,
            allowReplacingIntactLimb,
            ref __result);
    }

    [HarmonyPatch("HandleButtonEquipStates")]
    [HarmonyPrefix]
    private static bool HandleButtonEquipStatesPrefix(VisualSlot slot)
    {
        if (LegacyHUDWidgets.IsLegacyHudActive)
        {
            if (slot != null)
            {
                slot.EquipButtonState = GUIComponent.ComponentState.None;
                slot.QuickUseButtonToolTip = LocalizedString.EmptyString;
            }
            return false;
        }
        return true;
    }

    [HarmonyPatch(nameof(CharacterInventory.DrawOwn))]
    [HarmonyPrefix]
    private static bool DrawOwnPrefix(CharacterInventory __instance, SpriteBatch spriteBatch)
    {
        return !LegacyHUDWidgets.TryDrawLegacyCharacterInventory(spriteBatch, __instance);
    }
}

/// <summary>
/// Full Legacy replacement renderer for Inventory.DrawSlot (exact Image 3 square slots, top/bottom inner
/// green/red condition strips, Legacy equipment silhouettes, crisp corner hotkey numbers, zero SlotSpriteSmall bleed).
/// Falls back cleanly to subtle backdrop framing if LegacyHUD is on while LegacyUI is off.
/// </summary>
[HarmonyPatch(typeof(Inventory), nameof(Inventory.DrawSlot))]
internal static class LegacyInventorySlotBackdropPatch
{
    private static bool Prefix(
        SpriteBatch spriteBatch,
        Inventory inventory,
        VisualSlot slot,
        Item item,
        int slotIndex,
        bool drawItem,
        InvSlotType type)
    {
        if (!LegacyConfig.LegacyHUD || slot == null) { return true; }
        if (LegacyConfig.LegacyUI)
        {
            return !LegacyHUDWidgets.TryDrawLegacyInventorySlot(spriteBatch, inventory, slot, item, slotIndex, drawItem, type);
        }

        Rectangle rect = slot.Rect;
        rect.Location += slot.DrawOffset.ToPoint();
        LegacyHUDManager.DrawLegacySlotBackground(spriteBatch, rect, Color.White);
        return true;
    }
}

/// <summary>
/// Synchronizes GameSession top-left buttons (hiding redundant crewListButton / commandButton / tabMenuButton
/// while preserving deathChoiceInfoFrame for MP respawn &amp; Take Over Bot!) BOTH before and after
/// AddToGUIUpdateList so hidden buttons never slip into GUI.updateList for even a single frame.
/// </summary>
[HarmonyPatch(typeof(GameSession), nameof(GameSession.AddToGUIUpdateList))]
internal static class LegacyGameSessionHudCleanupPatch
{
    private static void Prefix(GameSession __instance)
    {
        LegacyHUDWidgets.SyncVanillaTopLeftButtons(__instance);
    }

    private static void Postfix(GameSession __instance)
    {
        LegacyHUDWidgets.SyncVanillaTopLeftButtons(__instance);
    }
}

/// <summary>
/// Hides CrewManager.crewArea AND its child crewList (never CrewManager.guiFrame!) before and after
/// AddToGUIUpdateList/Update so vanilla's duplicate crew menu NEVER slides over our Legacy Crew List,
/// and routes the C key (InputType.CrewOrders) directly to our LegacyCrewCommanderUI order panel.
/// </summary>
[HarmonyPatch(typeof(CrewManager))]
internal static class LegacyCrewManagerSyncPatch
{
    [HarmonyPatch(nameof(CrewManager.Update))]
    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> CrewKey(IEnumerable<CodeInstruction> instructions)
    {
        var keyHit = AccessTools.Method(typeof(PlayerInput), nameof(PlayerInput.KeyHit), new[] { typeof(InputType) });
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(keyHit)) { instruction.operand = AccessTools.Method(typeof(LegacyCrewManagerSyncPatch), nameof(NativeKeyHit)); }
            yield return instruction;
        }
    }

    private static bool NativeKeyHit(InputType key) =>
        (key != InputType.CrewOrders || !LegacyHUDWidgets.IsLegacyHudActive) && PlayerInput.KeyHit(key);

    [HarmonyPatch(nameof(CrewManager.Update))]
    [HarmonyPrefix]
    private static void UpdatePrefix(CrewManager __instance)
    {
        if (!LegacyHUDWidgets.IsLegacyHudActive) { return; }

        if (!GUI.DisableHUD &&
            !GUI.DisableUpperHUD &&
            GUI.KeyboardDispatcher.Subscriber == null &&
            !CharacterHUD.IsCampaignInterfaceOpen &&
            !GameSession.IsTabMenuOpen &&
            !GUI.PauseMenuOpen &&
            PlayerInput.KeyHit(InputType.CrewOrders))
        {
            LegacyCrewCommanderUI.Toggle(__instance, playSound: true);
        }

        LegacyHUDWidgets.UpdateCrewListInput();
        LegacyCrewCommanderUI.Update(__instance);
    }

    [HarmonyPatch(nameof(CrewManager.Update))]
    [HarmonyPostfix]
    private static void UpdatePostfix(CrewManager __instance)
    {
        LegacyHUDWidgets.SyncModernCrewAndChatVisibility(__instance);
    }

    [HarmonyPatch(nameof(CrewManager.AddToGUIUpdateList))]
    [HarmonyPrefix]
    private static void AddToGUIUpdateListPrefix(CrewManager __instance)
    {
        LegacyHUDWidgets.SyncModernCrewAndChatVisibility(__instance);
    }

    [HarmonyPatch(nameof(CrewManager.AddToGUIUpdateList))]
    [HarmonyPostfix]
    private static void AddToGUIUpdateListPostfix(CrewManager __instance)
    {
        LegacyHUDWidgets.SyncModernCrewAndChatVisibility(__instance);
        LegacyCrewCommanderUI.AddInputShield();
    }
}

/// <summary>
/// Blocks world clicks, weapon firing, and camera zoom bleed-through while LegacyCrewCommanderUI is open.
/// </summary>
[HarmonyPatch(typeof(GUI), nameof(GUI.InputBlockingMenuOpen), MethodType.Getter)]
internal static class LegacyCrewCommanderInputBlockPatch
{
    private static void Postfix(ref bool __result)
    {
        if (LegacyCrewCommanderUI.BlocksWorld)
        {
            __result = true;
        }
    }
}

/// <summary>
/// Docks ChatBox &amp; ReportButtonFrame cleanly to the bottom-right corner (exact Legacy NetworkMember.cs:58)
/// so bottom-left belongs 100% to Legacy's compact Inventory &amp; Health/Oxygen HUD.
/// </summary>
[HarmonyPatch(typeof(ChatBox), nameof(ChatBox.Update))]
internal static class LegacyChatBoxPositionPatch
{
    private static void Postfix(ChatBox __instance)
    {
        LegacyHUDWidgets.ApplyLegacyBottomRightChatLayout(__instance);
    }
}

/// <summary>
/// Frames CharacterHealth's medical window in Legacy chrome AND suppresses duplicate vanilla bottom-right
/// healthBarHolder / afflictionIconContainer while preserving Health Window, CPR, and Give In buttons.
/// </summary>
[HarmonyPatch(typeof(CharacterHealth))]
internal static class LegacyCharacterHealthWindowPatch
{
    [HarmonyPatch(nameof(CharacterHealth.DrawHUD))]
    [HarmonyPrefix]
    private static void DrawHUDPrefix(CharacterHealth __instance)
    {
        LegacyScreenLayoutManager.ApplyToHealthWindow(__instance);
        LegacyHUDWidgets.SyncVanillaHealthBarVisibility(__instance);
    }

    [HarmonyPatch(nameof(CharacterHealth.AddToGUIUpdateList))]
    [HarmonyPrefix]
    private static void AddToGUIUpdateListPrefix(CharacterHealth __instance)
    {
        LegacyHUDWidgets.SyncVanillaHealthBarVisibility(__instance);
    }
}

/// <summary>
/// Frames machine/equipment GUIs (Reactor, Nav Terminal, Status Monitor, Fabricator, Deconstructor,
/// Pump, Battery, Turret, Junction Box) in crisp Legacy industrial borders, AND draws Legacy Reactor.cs's
/// live scrolling Output/Load/Fission/Turbine oscilloscope telemetry strip when operating a Reactor!
/// </summary>
[HarmonyPatch(typeof(ItemComponent), nameof(ItemComponent.DrawHUD))]
internal static class LegacyMachineGuiAndReactorGraphPatch
{
    private static void Postfix(ItemComponent __instance, SpriteBatch spriteBatch)
    {
        if (__instance == null) { return; }
        LegacyScreenLayoutManager.ApplyToMachineGuiFrame(__instance);
        if (__instance is Reactor reactor)
        {
            LegacyScreenLayoutManager.DrawLegacyReactorTelemetryStrip(spriteBatch, reactor);
        }
    }
}

/// <summary>
/// Restores Barotrauma Legacy's cursor-based weapon aiming:
/// In Legacy, handheld firearms did not replace the mouse cursor with a modern converging crosshair.
/// Temporarily hides RangedWeapon's crosshairSprite &amp; crosshairPointerSprite during DrawHUD so
/// GUI.HideCursor stays false and the regular Legacy cursor remains visible for aiming, without
/// affecting ballistics, spread, recoil, multiplayer sync, Turret periscopes, or modded weapon GuiFrames.
/// </summary>
[HarmonyPatch(typeof(RangedWeapon), nameof(RangedWeapon.DrawHUD))]
internal static class LegacyRangedWeaponNoCrosshairPatch
{
    private static readonly AccessTools.FieldRef<RangedWeapon, Sprite?> CrosshairField =
        AccessTools.FieldRefAccess<RangedWeapon, Sprite?>("crosshairSprite");
    private static readonly AccessTools.FieldRef<RangedWeapon, Sprite?> CrosshairPointerField =
        AccessTools.FieldRefAccess<RangedWeapon, Sprite?>("crosshairPointerSprite");

    private static void Prefix(RangedWeapon __instance, out (Sprite? Crosshair, Sprite? Pointer, bool Hidden) __state)
    {
        __state = default;
        if (!LegacyConfig.LegacyHUD || __instance == null) { return; }

        Sprite? ch = CrosshairField(__instance);
        Sprite? ptr = CrosshairPointerField(__instance);
        if (ch == null && ptr == null) { return; }

        __state = (ch, ptr, true);
        CrosshairField(__instance) = null;
        CrosshairPointerField(__instance) = null;
    }

    private static void Postfix(RangedWeapon __instance, (Sprite? Crosshair, Sprite? Pointer, bool Hidden) __state)
    {
        if (!__state.Hidden || __instance == null) { return; }

        CrosshairField(__instance) = __state.Crosshair;
        CrosshairPointerField(__instance) = __state.Pointer;
    }
}
