using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;
using System.Xml.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using BarotraumaLegacyRestoration.Configuration;
using BarotraumaLegacyRestoration.Core;
using HarmonyLib;

namespace BarotraumaLegacyRestoration.Gameplay;

/// <summary>
/// Restores authentic Barotrauma Legacy revolver reloading mechanics (Legacy weapons.xml:139-141:
/// &lt;ItemContainer capacity="6" hideitems="true"&gt; with 6 individual single-round chambers):
/// - Converts the modern 1-slot/maxstacksize=6 revolver cylinder into 6 individual 1-round chambers
///   on both Client and Server (gated by ServerAuthority 'legacy_gameplay' for full MP sync).
/// - Preserves original revolver capacity (6), damage, spread, fire rate, prices, trading,
///   fabrication, AI compatibility, and pocket/crate ammo stacking.
/// - Enforces one-bullet-at-a-time insertion on double-click and drag-onto-revolver, supporting
///   partial loading (1..6 rounds), mixed ammo types, individual unloading, and both Legacy hand slots.
/// - Sets ShowTotalStackCapacityInContainedStateIndicator = true + MainContainerCapacity = 6 on client
///   so the top ammo bar displays exact loaded/6 fraction (0/6..6/6) rather than inverted EmptySlotCount.
/// - Keeps the Vanilla save layout for stackable ammunition. Character inventories and
///   submarine containers have different serialization paths (see RevolverSaveLayout).
/// </summary>
internal static class LegacyRevolverReloadHelper
{
    internal const int LegacyRevolverChambers = 6;
    internal const int LegacyRevolverMaxStackPerChamber = 1;

    private static readonly Identifier RevolverId = "revolver".ToIdentifier();

    internal static readonly FieldInfo? InventoryField =
        AccessTools.Field(typeof(ItemContainer), nameof(ItemContainer.Inventory));

    internal static readonly FieldInfo? CapacityField =
        AccessTools.Field(typeof(ItemContainer), "capacity");

    internal static readonly FieldInfo? MainContainerCapacityField =
        AccessTools.Field(typeof(ItemContainer), "<MainContainerCapacity>k__BackingField");

    internal static readonly FieldInfo? MaxStackSizeField =
        AccessTools.Field(typeof(ItemContainer), "maxStackSize");

    internal static readonly FieldInfo? SlotRestrictionsField =
        AccessTools.Field(typeof(ItemContainer), "slotRestrictions");

    internal static readonly FieldInfo? ItemIdsField =
        AccessTools.Field(typeof(ItemContainer), "itemIds");

    internal static readonly Type? SlotRestrictionsType =
        typeof(ItemContainer).GetNestedType("SlotRestrictions", BindingFlags.NonPublic | BindingFlags.Public);

    internal static readonly ConstructorInfo? SlotRestrictionsCtor =
        SlotRestrictionsType?.GetConstructor(
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
            null,
            new[] { typeof(int), typeof(List<RelatedItem>), typeof(bool) },
            null);

    private static readonly MethodInfo? ImmutableArrayCreateRangeMethod = ResolveCreateRangeMethod();

    internal static string? CompatibilityIssue =>
        InventoryField?.FieldType != typeof(ItemInventory) ? "ItemContainer.Inventory (ItemInventory) is unavailable." :
        CapacityField?.FieldType != typeof(int) ? "ItemContainer.capacity (int) is unavailable." :
        MainContainerCapacityField?.FieldType != typeof(int) ? "ItemContainer.MainContainerCapacity (int) backing field is unavailable." :
        MaxStackSizeField?.FieldType != typeof(int) ? "ItemContainer.maxStackSize (int) is unavailable." :
        ItemIdsField?.FieldType != typeof(List<ushort>[]) ? "ItemContainer.itemIds (List<ushort>[]) is unavailable." :
        SlotRestrictionsCtor == null ? "SlotRestrictions(int, List<RelatedItem>, bool) is unavailable." :
        ImmutableArrayCreateRangeMethod == null || SlotRestrictionsField?.FieldType != ImmutableArrayCreateRangeMethod.ReturnType
            ? "ItemContainer.slotRestrictions does not match ImmutableArray<SlotRestrictions>." : null;

    private static MethodInfo? ResolveCreateRangeMethod()
    {
        if (SlotRestrictionsType == null) { return null; }
        foreach (MethodInfo m in typeof(ImmutableArray).GetMethods(BindingFlags.Public | BindingFlags.Static))
        {
            if (m.Name != nameof(ImmutableArray.CreateRange) || !m.IsGenericMethodDefinition) { continue; }
            ParameterInfo[] p = m.GetParameters();
            if (p.Length == 1 && p[0].ParameterType.IsGenericType
                && p[0].ParameterType.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            {
                return m.MakeGenericMethod(SlotRestrictionsType);
            }
        }
        return null;
    }

#if CLIENT
    internal static readonly FieldInfo? SlotIconsField =
        AccessTools.Field(typeof(ItemContainer), "slotIcons");

    internal static readonly FieldInfo? ShowTotalStackCapacityField =
        AccessTools.Field(typeof(ItemContainer), "<ShowTotalStackCapacityInContainedStateIndicator>k__BackingField");

    internal static readonly FieldInfo? CharInvCharacterField =
        AccessTools.Field(typeof(CharacterInventory), "character");

    internal static readonly MethodInfo? GetActiveEquippedSubInventoryMethod =
        AccessTools.Method(typeof(CharacterInventory), "GetActiveEquippedSubInventory", new[] { typeof(int) });
#endif

    internal static bool IsVanillaRevolverItem(Item? item)
    {
        return item?.Prefab != null && item.Prefab.Identifier == RevolverId;
    }

    internal static bool IsModernSingleSlotRevolver(ItemContainer? container)
    {
        return container != null
            && IsVanillaRevolverItem(container.Item)
            && !container.HasSubContainers
            && container.Capacity == 1
            && container.MaxStackSize == LegacyRevolverChambers;
    }

    internal static bool IsLegacySixChamberRevolver(ItemContainer? container)
    {
        return container != null
            && IsVanillaRevolverItem(container.Item)
            && !container.HasSubContainers
            && container.Inventory != null
            && container.Inventory.Capacity == LegacyRevolverChambers
            && container.MaxStackSize == LegacyRevolverMaxStackPerChamber;
    }

    /// <summary>
    /// Converts a newly constructed modern 1x6 revolver ItemContainer into Legacy's 6x1 individual
    /// cylinder chambers before Item.AddComponent caches Item.OwnInventory / OwnInventories.
    /// </summary>
    internal static bool ApplyLegacySixChamberLayout(ItemContainer container)
    {
        if (container?.Item == null || InventoryField == null || CapacityField == null
            || MainContainerCapacityField == null || MaxStackSizeField == null
            || SlotRestrictionsField == null || SlotRestrictionsType == null
            || SlotRestrictionsCtor == null || ImmutableArrayCreateRangeMethod == null)
        {
            return false;
        }


        Array restrictionsArray = Array.CreateInstance(SlotRestrictionsType, LegacyRevolverChambers);
        for (int i = 0; i < LegacyRevolverChambers; i++)
        {
            object restriction = SlotRestrictionsCtor.Invoke(new object?[]
            {
                LegacyRevolverMaxStackPerChamber,
                container.ContainableItems,
                false
            });
            restrictionsArray.SetValue(restriction, i);
        }

        object? immutableRestrictions = ImmutableArrayCreateRangeMethod.Invoke(null, new object[] { restrictionsArray });
        if (immutableRestrictions == null) { return false; }
        var sixChamberInventory = new ItemInventory(container.Item, container, LegacyRevolverChambers, container.SlotsPerRow);
        CapacityField.SetValue(container, LegacyRevolverChambers);
        MainContainerCapacityField.SetValue(container, LegacyRevolverChambers);
        MaxStackSizeField.SetValue(container, LegacyRevolverMaxStackPerChamber);
        InventoryField.SetValue(container, sixChamberInventory);
        SlotRestrictionsField.SetValue(container, immutableRestrictions);

#if CLIENT
        // Critical: ItemContainer.GetContainedIndicatorState returns inverted EmptySlotCount/Capacity
        // when Capacity > 1 unless ShowTotalStackCapacityInContainedStateIndicator is true.
        ShowTotalStackCapacityField?.SetValue(container, true);

        if (SlotIconsField?.GetValue(container) is Sprite?[] existingIcons)
        {
            Sprite? bulletIcon = existingIcons.Length > 0 ? existingIcons[0] : null;
            var expandedIcons = new Sprite?[LegacyRevolverChambers];
            for (int i = 0; i < LegacyRevolverChambers; i++)
            {
                expandedIcons[i] = bulletIcon;
            }
            SlotIconsField.SetValue(container, expandedIcons);
        }
#endif
        return true;
    }

    /// <summary>
    /// Pure, lossless bidirectional save-slot migrator for revolver contained item IDs:
    /// - Vanilla 1x6 save ([id1..id6]) -> Legacy 6x1 chambers ([id1], [id2], ..., [id6]).
    /// - Legacy 6x1 save ([id1], [], [id3], ...) -> preserves exact chamber positions when already 6x1.
    /// - Legacy 6x1 save loaded with LegacyGameplay OFF (1x6) -> repacks all rounds into [id1..id6].
    /// </summary>
    internal static bool TryMigrateRevolverItemIds(
        List<ushort>[]? existingItemIds,
        int targetCapacity,
        int targetMaxStackSize,
        out List<ushort>[]? migratedItemIds)
    {
        migratedItemIds = null;
        if (existingItemIds == null || targetCapacity <= 0 || targetMaxStackSize <= 0)
        {
            return false;
        }

        bool alreadyCompatible = existingItemIds.Length == targetCapacity;
        if (alreadyCompatible)
        {
            for (int i = 0; i < existingItemIds.Length; i++)
            {
                if (existingItemIds[i] != null && existingItemIds[i].Count > targetMaxStackSize)
                {
                    alreadyCompatible = false;
                    break;
                }
            }
        }

        if (alreadyCompatible)
        {
            return false;
        }

        var allIds = new List<ushort>(LegacyRevolverChambers);
        for (int i = 0; i < existingItemIds.Length; i++)
        {
            List<ushort>? slotIds = existingItemIds[i];
            if (slotIds == null) { continue; }
            for (int j = 0; j < slotIds.Count; j++)
            {
                if (slotIds[j] != 0)
                {
                    allIds.Add(slotIds[j]);
                }
            }
        }

        var result = new List<ushort>[targetCapacity];
        for (int i = 0; i < targetCapacity; i++)
        {
            result[i] = new List<ushort>(Math.Min(targetMaxStackSize, LegacyRevolverChambers));
        }

        int slotIndex = 0;
        for (int k = 0; k < allIds.Count; k++)
        {
            while (slotIndex < targetCapacity - 1 && result[slotIndex].Count >= targetMaxStackSize)
            {
                slotIndex++;
            }
            result[slotIndex].Add(allIds[k]);
        }

        migratedItemIds = result;
        return true;
    }

#if CLIENT
    /// <summary>
    /// Mirrors CharacterInventory.QuickUseItem's PutToEquippedItem priority ordering to determine
    /// whether the winning held container for <paramref name="ammoItem"/> is a Legacy 6-chamber revolver.
    /// </summary>
    internal static bool IsWinningEquippedQuickUseTargetLegacyRevolver(CharacterInventory inv, Item ammoItem)
    {
        if (inv == null || ammoItem == null) { return false; }
        Character? character = CharInvCharacterField?.GetValue(inv) as Character;
        if (character == null) { return false; }

        Item? bestTarget = null;
        float bestPriority = float.NegativeInfinity;

        foreach (Item heldItem in character.HeldItems)
        {
            ItemInventory? ownInv = heldItem?.OwnInventory;
            ItemContainer? container = ownInv?.Container;
            if (ownInv == null || container == null || !container.DrawInventory) { continue; }
            if (!character.CanAccessInventory(ownInv) || !ownInv.CanBePut(ammoItem)) { continue; }

            float priority = ComputeContainPriority(ammoItem, container);
            if (bestTarget == null || priority > bestPriority)
            {
                bestTarget = heldItem;
                bestPriority = priority;
            }
        }

        return bestTarget != null && IsLegacySixChamberRevolver(bestTarget.OwnInventory?.Container);
    }

    /// <summary>
    /// Mirrors CharacterInventory.QuickUseItem's TakeFromContainer active-equipped sub-inventory lookup.
    /// </summary>
    internal static bool IsActiveEquippedSubInventoryLegacyRevolver(CharacterInventory inv, Item ammoItem)
    {
        if (inv == null || ammoItem == null || GetActiveEquippedSubInventoryMethod == null) { return false; }

        for (int i = 0; i < inv.Capacity; i++)
        {
            if (GetActiveEquippedSubInventoryMethod.Invoke(inv, new object[] { i }) is ItemInventory activeSub)
            {
                return IsLegacySixChamberRevolver(activeSub.Container) && activeSub.CanBePut(ammoItem);
            }
        }

        return false;
    }

    private static float ComputeContainPriority(Item ammoItem, ItemContainer container)
    {
        ItemInventory inv = container.Inventory;
        for (int i = 0; i < inv.Capacity; i++)
        {
            if (inv.GetItemsAt(i).Any() && inv.CanBePutInSlot(ammoItem, i))
            {
                return 10f;
            }
        }
        return -container.GetContainedIndicatorState();
    }
#endif
}

[HarmonyPatch(typeof(ItemContainer), MethodType.Constructor, new[] { typeof(Item), typeof(ContentXElement) })]
internal static class LegacyRevolverContainerCtorPatch
{
    private static void Postfix(ItemContainer __instance)
    {
        if (!LegacyRevolverRoundLayout.UseSixChambers || LegacyRevolverReloadHelper.CompatibilityIssue != null) { return; }
        if (!LegacyRevolverReloadHelper.IsModernSingleSlotRevolver(__instance)) { return; }

        try
        {
            LegacyRevolverReloadHelper.ApplyLegacySixChamberLayout(__instance);
        }
        catch (Exception ex)
        {
            LegacyLogger.Warning($"LegacyRevolverContainerCtorPatch failed: {ex.Message}");
        }
    }
}

// Only the serialized view changes. Never move a live round, replace its ID or resize a live inventory.
internal static class RevolverSaveLayout
{
    private static bool CanWriteSingleStack(ItemContainer container)
    {
        if (GameMain.NetworkMember != null || !LegacyRevolverReloadHelper.IsLegacySixChamberRevolver(container))
        {
            return false;
        }

        // Vanilla rejects heterogeneous stacks. Keep the original chambers for such saves.
        Item? first = null;
        int count = 0;
        foreach (Item round in container.Inventory.AllItems)
        {
            first ??= round;
            if (round.Prefab != first.Prefab || round.Quality != first.Quality ||
                ++count > LegacyRevolverReloadHelper.LegacyRevolverChambers ||
                count > first.Prefab.GetMaxStackSize(container.Inventory)) { return false; }
        }
        return count <= 1 || container.Inventory.AllItems.All(round => round.IsFullCondition);
    }

    // Submarine inventories encode a slot with semicolons and delimit slots with commas.
    // Vanilla will read only slot zero once the plugin has been disabled.
    [HarmonyPatch(typeof(ItemContainer), nameof(ItemContainer.Save), typeof(XElement))]
    internal static class SaveContainer
    {
        private static void Postfix(ItemContainer __instance, XElement __result)
        {
            if (CanWriteSingleStack(__instance) && __result?.Attribute("contained") is { } ids)
            {
                ids.Value = string.Join(';', ids.Value.Split(',', StringSplitOptions.RemoveEmptyEntries));
            }
        }
    }

    // Character equipment lives in a separate recursive XML tree. Its "i" is the slot,
    // independent of the contained-ID list written by ItemContainer.Save.
    [HarmonyPatch(typeof(Character), nameof(Character.SaveInventory), typeof(Inventory), typeof(XElement), typeof(bool))]
    internal static class SaveEquipment
    {
        private static void Postfix(Inventory inventory, XElement parentElement)
        {
            if (inventory is not ItemInventory inv || !CanWriteSingleStack(inv.Container) || parentElement == null) { return; }
            foreach (XElement entry in parentElement.Elements())
            {
                if (entry.Attribute("i") is { } index) { index.Value = "0"; }
            }
        }
    }

    [HarmonyPatch(typeof(Character), "SpawnInventoryItemsRecursive", typeof(Inventory), typeof(ContentXElement), typeof(List<Item>), typeof(bool))]
    internal static class LoadEquipment
    {
        private static void Prefix(Inventory inventory, ref ContentXElement element)
        {
            if (GameMain.NetworkMember != null || inventory is not ItemInventory inv ||
                !LegacyRevolverReloadHelper.IsLegacySixChamberRevolver(inv.Container)) { return; }

            // Only expand a Vanilla stack. Preserve sparse old cylinders and leave malformed
            // or oversized data to the game's normal overflow handling, including Duffel Bags.
            int count = 0;
            foreach (XElement round in element.Element.Elements())
            {
                if ((string?)round.Attribute("i") != "0" || ++count > inventory.Capacity) { return; }
            }
            if (count < 2) { return; }

            var copy = new XElement(element.Element);
            int slot = 0;
            foreach (XElement round in copy.Elements()) { round.SetAttributeValue("i", slot++); }
            element = new ContentXElement(element.ContentPackage, copy);
        }
    }
}

[HarmonyPatch(typeof(ItemContainer), nameof(ItemContainer.OnMapLoaded))]
internal static class LegacyRevolverOnMapLoadedPatch
{
    private static void Prefix(ItemContainer __instance)
    {
        if (__instance?.Inventory == null || !LegacyRevolverReloadHelper.IsVanillaRevolverItem(__instance.Item))
        {
            return;
        }

        try
        {
            if (LegacyRevolverReloadHelper.ItemIdsField?.GetValue(__instance) is not List<ushort>[] existingIds)
            {
                return;
            }

            int targetCap = __instance.Inventory.Capacity;
            int targetMaxStack = Math.Max(1, __instance.MaxStackSize);
            if (LegacyRevolverReloadHelper.TryMigrateRevolverItemIds(existingIds, targetCap, targetMaxStack, out List<ushort>[]? migrated)
                && migrated != null)
            {
                LegacyRevolverReloadHelper.ItemIdsField.SetValue(__instance, migrated);
            }
        }
        catch (Exception ex)
        {
            LegacyLogger.Warning($"LegacyRevolverOnMapLoadedPatch failed: {ex.Message}");
        }
    }
}

#if CLIENT
[HarmonyPatch(typeof(ItemContainer), nameof(ItemContainer.Combine))]
internal static class LegacyRevolverCombineOneByOnePatch
{
    private static bool Prefix(ItemContainer __instance, Item item, Character? user, ref bool __result)
    {
        if (!LegacyRevolverReloadHelper.IsLegacySixChamberRevolver(__instance))
        {
            return true;
        }

        // When the local player drags a stack of rounds directly onto the Revolver icon,
        // insert exactly ONE round per drop instead of dumping up to 6 rounds at once.
        if (user != null
            && user == Character.Controlled
            && Inventory.DraggingItems != null
            && Inventory.DraggingItems.Count > 1
            && !ReferenceEquals(item, Inventory.DraggingItems[0]))
        {
            __result = false;
            return false;
        }

        return true;
    }
}

[HarmonyPatch(typeof(CharacterInventory), "GetQuickUseAction")]
internal static class LegacyRevolverDoubleClickOneByOnePatch
{
    private static void Postfix(CharacterInventory __instance, Item item, object? __result)
    {
        if (Inventory.doubleClickedItems == null || Inventory.doubleClickedItems.Count <= 1) { return; }
        if (!ReferenceEquals(item, Inventory.doubleClickedItems[0])) { return; }

        string? actionName = __result?.ToString();
        if (string.IsNullOrEmpty(actionName)) { return; }

        bool loadSingleRound =
            (actionName == "PutToEquippedItem"
                && LegacyRevolverReloadHelper.IsWinningEquippedQuickUseTargetLegacyRevolver(__instance, item))
            || (actionName == "TakeFromContainer"
                && LegacyRevolverReloadHelper.IsActiveEquippedSubInventoryLegacyRevolver(__instance, item));

        if (loadSingleRound)
        {
            Inventory.doubleClickedItems.RemoveRange(1, Inventory.doubleClickedItems.Count - 1);
        }
    }
}
#endif
