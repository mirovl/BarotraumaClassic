using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Barotrauma;
using BarotraumaLegacyRestoration.Configuration;
using HarmonyLib;
using BarotraumaLegacyRestoration.HUD;
using Microsoft.Xna.Framework;

namespace BarotraumaLegacyRestoration.PhysicsFoundation;

// A real affliction, owned by the UI. Never insert it into the simulation's
// CharacterHealth.afflictions, even temporarily: callbacks can query that table.
internal static class ExertionFeedback
{
    private sealed class Entry
    {
        internal readonly Affliction Indicator;
        internal bool Visible;
        internal Entry(Affliction indicator) => Indicator = indicator;
    }
    private static readonly ConditionalWeakTable<CharacterHealth, Entry> Entries = new();
    private static readonly Identifier Id = "classicexertion".ToIdentifier();
    private static bool Enabled => Exertion.Endurance && LegacyConfig.StaminaDisplaySetting?.Mode == "native";

    private static readonly AccessTools.FieldRef<CharacterHealth,GUIComponent> Group =
        AccessTools.FieldRefAccess<CharacterHealth,GUIComponent>("afflictionIconContainer");
    internal static int RowHeight(CharacterHealth health) =>
        Group(health) is { Visible: true } group ? group.Rect.Height + GUI.IntScale(6f) : 0;

    internal static void Track(Character character, Exertion.Record record)
    {
        var health = character.CharacterHealth;
        if (health == null) return;
        if (!Enabled)
        {
            if (Entries.TryGetValue(health, out var old) && old.Visible)
            {
                old.Visible = false;
                Detach(health,old.Indicator);
            }
            return;
        }
        var budget = record.Budget;
        float maximum = budget.Maximum(Exertion.LongTerm);
        float remaining = maximum > 0 ? budget.Stamina / maximum : 1f;
        if (!Entries.TryGetValue(health, out var entry))
        {
            if (remaining >= .50f || !AfflictionPrefab.Prefabs.TryGet(Id, out var prefab) || prefab.Icon == null)
                return;
            entry = new Entry(prefab.Instantiate(1f));
            Entries.Add(health, entry);
        }
        // Compare in budget units to avoid division rounding against a changing maximum.
        bool wasVisible = entry.Visible;
        entry.Visible = maximum > 0 && budget.Stamina < maximum * (wasVisible ? .55f : .50f) - .00001f;
        if (wasVisible && !entry.Visible) Detach(health,entry.Indicator);
        if (entry.Visible)
            entry.Indicator.Strength = remaining < .05f ? 100f : Math.Clamp((.55f - remaining) * 200f, 1f, 99f);
    }

    private static Affliction? Display(CharacterHealth health) =>
        Enabled && Entries.TryGetValue(health, out var entry) && entry.Visible &&
        Exertion.Inspect(health.Character) != null ? entry.Indicator : null;

    [HarmonyPatch(typeof(CharacterHealth), nameof(CharacterHealth.UpdateStatusHUD))]
    private static class Status
    {
        private static void Prefix(CharacterHealth __instance, List<Affliction> ___currentDisplayedAfflictions,
            out Affliction? __state)
        {
            __state = Display(__instance);
            if (__state != null) ___currentDisplayedAfflictions.Add(__state);
        }
        private static void Postfix(CharacterHealth __instance, GUIComponent ___afflictionIconContainer,
            GUIComponent ___hiddenAfflictionIconContainer)
        {
            // The game restores both offsets each UpdateStatusHUD. Translate its
            // existing layout, including the hidden-status popover, as a unit.
            var group = ___afflictionIconContainer;
            if (!LegacyHUDWidgets.NativeStatus || !group.Visible || __instance.Character != Character.Controlled) return;
            int n = 0;
            for (int i = 0; i < group.CountChildren; ++i)
                if (group.GetChild(i).Visible) n++;
            if (n == 0) return;
            int top = LegacyHUDWidgets.LastInventoryTopY > 40 ? LegacyHUDWidgets.LastInventoryTopY :
                GameMain.GraphicsHeight - Math.Max(175, GUI.IntScale(180f));
            int right = Math.Max(14,LegacyHUDWidgets.LastInventoryLeftX) + n * group.Rect.Height +
                (n - 1) * GUI.IntScale(5f);
            int bottom = top - 2 * Math.Max(16,GUI.IntScale(18f)) - Math.Max(10,GUI.IntScale(12f))
                - 2 * Math.Max(6,GUI.IntScale(8f));
            var delta = new Point(right-group.Rect.Right, bottom-group.Rect.Bottom);
            group.RectTransform.ScreenSpaceOffset += delta;
            ___hiddenAfflictionIconContainer.RectTransform.ScreenSpaceOffset += delta;
        }

        private static void Finalizer(List<Affliction> ___currentDisplayedAfflictions, Affliction? __state)
        {
            if (__state != null) ___currentDisplayedAfflictions.Remove(__state);
        }
    }

    private static readonly Action<CharacterHealth,IEnumerable<Affliction>> BuildRows =
        AccessTools.Method(typeof(CharacterHealth), "CreateAfflictionInfos")
            .CreateDelegate<Action<CharacterHealth,IEnumerable<Affliction>>>();

    // Keep the native dirty check and treatment recommendations limited to actual
    // injuries. Rebuild the torso rows only on entry/exit or a vanilla list rebuild.
    [HarmonyPatch(typeof(CharacterHealth), "UpdateAfflictionContainer")]
    private static class Medical
    {
        private static void Prefix(CharacterHealth __instance, List<(Affliction, float)> ___displayedAfflictions)
        {
            if (Entries.TryGetValue(__instance, out var entry))
                RemoveRow(___displayedAfflictions, entry.Indicator);
        }

        private static void Postfix(CharacterHealth __instance, object? __0, IList ___limbHealths,
            List<(Affliction, float)> ___displayedAfflictions, GUIListBox ___afflictionIconList)
        {
            if (__0 == null || !Entries.TryGetValue(__instance, out var entry)) return;
            var indicator = entry.Indicator;
            bool present = ___afflictionIconList.Content.GetChildByUserData(indicator) != null;
            bool wanted = Display(__instance) != null && __instance.Character.AnimController?
                .GetLimb(indicator.Prefab.IndicatorLimb)?.HealthIndex == ___limbHealths.IndexOf(__0);
            if (wanted == present)
            {
                if (wanted) ___displayedAfflictions.Add((indicator, indicator.Strength));
                return;
            }
            var rows = new List<Affliction>(___displayedAfflictions.Count + 1);
            foreach (var row in ___displayedAfflictions) rows.Add(row.Item1);
            if (wanted) rows.Add(indicator);
            BuildRows(__instance, rows);
        }
    }

    private static void RemoveRow(List<(Affliction,float)> rows, Affliction owned)
    {
        for (int i = rows.Count - 1; i >= 0; --i)
            if (rows[i].Item1 == owned) rows.RemoveAt(i);
    }

    internal static void Clear()
    {
        // Detach only our own cached GUI rows before the package releases the icon.
        foreach (var (health, entry) in Entries) Detach(health,entry.Indicator);
        Entries.Clear();
    }

    private static void Detach(CharacterHealth health, Affliction a)
    {
        object? Read(string field) => AccessTools.Field(typeof(CharacterHealth), field)?.GetValue(health);
        void Unlink(GUIComponent? parent, object key)
        {
            if (parent?.GetChildByUserData(key) is { } child) parent.RemoveChild(child);
        }
        Unlink(Read("afflictionIconContainer") as GUIComponent, a.Prefab);
        Unlink(Read("hiddenAfflictionIconContainer") as GUIComponent, a.Prefab);
        Unlink((Read("afflictionIconList") as GUIListBox)?.Content, a);
        (Read("statusIconVisibleTime") as IDictionary)?.Remove(a.Prefab);
        (Read("displayedAfflictionStrengths") as IDictionary)?.Remove(a);
        (Read("statusIcons") as List<Affliction>)?.Remove(a);
        if (Read("displayedAfflictions") is List<(Affliction,float)> rows) RemoveRow(rows, a);
        if (Read("afflictionTooltip") is GUIListBox tooltip && tooltip.UserData == a)
        {
            tooltip.RectTransform.Parent = null;
            AccessTools.Field(typeof(CharacterHealth),"afflictionTooltip").SetValue(health,null);
        }
    }
}
