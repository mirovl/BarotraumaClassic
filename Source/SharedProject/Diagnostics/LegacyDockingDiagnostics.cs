using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using BarotraumaLegacyRestoration.Core;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace BarotraumaLegacyRestoration.Diagnostics;

/// <summary>
/// Runtime diagnostics for docking (audit DOC-2 / DOC-5, remediation v0.9.12.2).
/// Reads only the live game state — DockingPort, Door, Gap, Hull, Ladder and WayPoint objects that the game actually
/// loaded — so it shows which submarine copy is in use (package file vs. the copy embedded in a campaign save) and
/// whether vanilla docking produced a passable connection. It never changes game state.
/// </summary>
internal static class LegacyDockingDiagnostics
{
    public readonly record struct Check(string Id, bool Passed, string Detail);

    /// <summary>Names of the migrated Legacy submarines (SubmarineInfo.Name).</summary>
    private static readonly string[] LegacySubNames =
    {
        "Vellamo (Legacy)", "Aegir Mark III (Legacy)", "Nehalennia (Legacy)", "The Blind Carp (Legacy)", "The Nibbler (Legacy)"
    };

    public static bool IsLegacySub(Submarine? sub) =>
        sub?.Info != null && LegacySubNames.Any(n => string.Equals(n, sub.Info.Name, StringComparison.OrdinalIgnoreCase));

    public static IEnumerable<DockingPort> PortsOf(Submarine sub) =>
        DockingPort.List.Where(p => p?.Item != null && !p.Item.Removed && p.Item.Submarine == sub);

    private static IEnumerable<Item> ConnectedTo(Item item, string connectionName)
    {
        ConnectionPanel? panel = item.GetComponent<ConnectionPanel>();
        if (panel == null) { yield break; }
        foreach (Connection c in panel.Connections)
        {
            if (!c.Name.Equals(connectionName, StringComparison.OrdinalIgnoreCase)) { continue; }
            foreach (Connection other in c.Recipients)
            {
                if (other?.Item != null) { yield return other.Item; }
            }
        }
    }

    /// <summary>
    /// v0.9.12.1 and older generated a button wired to the main docking port's toggle input (audit DOC-3).
    /// If such a button is present on a migrated Legacy submarine, the game is running an older embedded copy
    /// (a campaign save created before v0.9.12.2), not the current package file.
    /// </summary>
    public static bool HasStaleCollarButton(Submarine sub)
    {
        if (!IsLegacySub(sub) || sub.Info.Name.StartsWith("The Nibbler", StringComparison.OrdinalIgnoreCase) ||
            sub.Info.Name.StartsWith("The Blind Carp", StringComparison.OrdinalIgnoreCase)) { return false; }
        foreach (DockingPort port in PortsOf(sub))
        {
            if (!port.MainDockingPort) { continue; }
            if (ConnectedTo(port.Item, "toggle").Any(i => i.Prefab.Identifier == "button")) { return true; }
        }
        return false;
    }

    public static string DescribeSubmarineSource(Submarine sub)
    {
        SubmarineInfo info = sub.Info;
        string path = info.FilePath ?? "";
        string normalized = path.Replace('\\', '/');
        string origin =
            normalized.Contains("/LocalMods/", StringComparison.OrdinalIgnoreCase) || normalized.Contains("/WorkshopMods/", StringComparison.OrdinalIgnoreCase)
                ? "package file"
                : normalized.Contains("/temp/", StringComparison.OrdinalIgnoreCase) || normalized.Length == 0
                    ? "copy embedded in the campaign save"
                    : "other";
        string md5 = info.MD5Hash?.StringRepresentation ?? "?";
        return $"'{info.Name}' from {origin} ({Path.GetFileName(path)}), md5={md5}, saved with game {info.GameVersion}";
    }

    public static List<string> BuildReport(Submarine? sub)
    {
        var lines = new List<string>();
        if (sub == null)
        {
            lines.Add("No submarine loaded.");
            return lines;
        }
        lines.Add($"Submarine {DescribeSubmarineSource(sub)}");
        if (HasStaleCollarButton(sub))
        {
            lines.Add("  WARNING: this copy still has the pre-v0.9.12.2 collar button wired to the docking toggle. " +
                      "It is an older copy embedded in a campaign save; fixes in the package .sub do not reach it. Start a new campaign to test the current submarine.");
        }
        foreach (DockingPort port in PortsOf(sub))
        {
            lines.AddRange(DescribePort(port));
        }
        return lines;
    }

    public static IEnumerable<string> DescribePort(DockingPort port)
    {
        Item it = port.Item;
        yield return $"  DockingPort #{it.ID} rect={it.Rect} main={port.MainDockingPort} horizontal={port.IsHorizontal} force={port.ForceDockingDirection} " +
                     $"docked={port.Docked} locked={port.IsLocked} dir={port.DockingDir} target={(port.DockingTarget == null ? "-" : $"#{port.DockingTarget.Item.ID} on '{port.DockingTarget.Item.Submarine?.Info?.Name}'")}";
        if (port.DockingTarget is { } target)
        {
            Vector2 offset = target.Item.WorldPosition - it.WorldPosition;
            yield return $"    Target world offset={offset}, axial={(port.IsHorizontal ? offset.X : offset.Y):0.0}, " +
                         $"lateral={(port.IsHorizontal ? offset.Y : offset.X):0.0}, opposing locked={target.IsLocked}";
        }
        string powerLinks = string.Join(", ", ConnectedTo(it, "power").Select(i => $"{i.Prefab.Identifier}#{i.ID}"));
        yield return $"    power wire peers=[{powerLinks}]";
        var toggleSources = it.GetComponent<ConnectionPanel>()?.Connections
            .FirstOrDefault(c => c.Name == "toggle")?.Recipients.Where(c => c != null).ToArray() ?? Array.Empty<Connection>();
        string toggles = string.Join(", ", toggleSources.Select(c => $"{c.Item.Prefab.Identifier}#{c.Item.ID}.{c.Name}"));
        if (toggleSources.Any(c => c.Item.GetComponent<Steering>() != null && c.Name != "toggle_docking"))
        {
            yield return "    FAULT: steering output is driving dock.toggle continuously. Check the ship copy in this save.";
        }
        string stateOut = string.Join(", ", ConnectedTo(it, "state_out").Select(i => $"{i.Prefab.Identifier}#{i.ID}"));
        yield return $"    toggle <- [{toggles}]  state_out -> [{stateOut}]";

        Door? door = port.Door;
        if (door == null)
        {
            yield return "    Door: NONE (DockingPort.InitializeLinks found no door) — the port cannot open a passage.";
            yield break;
        }
        Gap? gap = door.LinkedGap;
        yield return $"    Door #{door.Item.ID} {door.Item.Prefab.Identifier} isOpen={door.IsOpen} openState={door.OpenState:0.00} stuck={door.IsStuck} " +
                     $"set_state <- [{string.Join(", ", ConnectedTo(door.Item, "set_state").Select(i => $"{i.Prefab.Identifier}#{i.ID}"))}]";
        if (gap == null)
        {
            yield return "    Gap: NONE";
        }
        else
        {
            string hulls = string.Join(", ", gap.linkedTo.OfType<Hull>().Select(h => $"Hull#{h.ID}[{h.Submarine?.Info?.Name ?? "?"}] rect={h.Rect}"));
            yield return $"    Gap #{gap.ID} rect={gap.Rect} roomToRoom={gap.IsRoomToRoom} open={gap.Open:0.00} hulls=[{hulls}]";
        }
        string portHulls = string.Join(", ", it.linkedTo.OfType<Hull>().Select(h => $"Hull#{h.ID} rect={h.Rect}"));
        yield return $"    Docking hulls linked to port: [{portHulls}]";

        foreach (Item ladderItem in Item.ItemList.Where(i => i.Submarine == it.Submarine && i.GetComponent<Ladder>() != null &&
                                                             Math.Abs(i.Rect.Center.X - it.Rect.Center.X) <= it.Rect.Width / 2))
        {
            yield return $"    Ladder #{ladderItem.ID} rect={ladderItem.Rect} (top {ladderItem.Rect.Y - it.Rect.Y:+0;-0} px vs port top)";
        }
        if (gap != null)
        {
            foreach (WayPoint wp in WayPoint.WayPointList.Where(w => w.ConnectedGap == gap))
            {
                string links = string.Join(", ", wp.linkedTo.OfType<WayPoint>().Select(o =>
                    o.Submarine == wp.Submarine ? $"#{o.ID}" : $"#{o.ID}[{o.Submarine?.Info?.Name ?? "?"}]"));
                bool crossSub = wp.linkedTo.OfType<WayPoint>().Any(o => o.Submarine != wp.Submarine);
                yield return $"    WayPoint #{wp.ID} (gap waypoint) crossSubLink={crossSub} links=[{links}]";
            }
        }
    }

    /// <summary>
    /// Invariants that vanilla docking must satisfy after DockingPort.Lock() for the given port (T-D1).
    /// Only meaningful while the port is docked.
    /// </summary>
    public static List<Check> CheckDockedInvariants(DockingPort port)
    {
        var checks = new List<Check>();
        checks.Add(new Check("T-D1.docked", port.Docked && port.DockingTarget != null, $"Docked={port.Docked}, target={(port.DockingTarget != null)}"));
        checks.Add(new Check("T-D1.locked", port.IsLocked, $"IsLocked={port.IsLocked}"));
        Door? door = port.Door;
        checks.Add(new Check("T-D1.door", door != null, door == null ? "no Door linked to the port" : $"Door #{door.Item.ID}"));
        if (door == null) { return checks; }
        Gap? gap = door.LinkedGap;
        bool twoHulls = gap != null && gap.linkedTo.OfType<Hull>().Count() == 2;
        checks.Add(new Check("T-D1.gapHulls", twoHulls, gap == null ? "door has no gap" : $"gap #{gap.ID} linked hulls={gap.linkedTo.OfType<Hull>().Count()} (expected 2: own hull + docking hull)"));
        bool dockHulls = port.Item.linkedTo.OfType<Hull>().Any() || (port.DockingTarget?.Item.linkedTo.OfType<Hull>().Any() ?? false);
        checks.Add(new Check("T-D1.dockingHulls", dockHulls, "DockingPort.CreateHulls linked docking hulls to one of the ports"));
        bool followsLock = port.Item.GetComponent<ConnectionPanel>()?.Connections
            .FirstOrDefault(c => c.Name == "state_out")?.Recipients.Any(c => c?.Item == door.Item && c.Name == "set_state") == true;
        if (followsLock)
        {
            checks.Add(new Check("T-D1.doorOpen", door.IsOpen && door.OpenState > 0.9f,
                $"automatic hatch: isOpen={door.IsOpen}, openState={door.OpenState:0.00} (check after the opening stroke)"));
        }
        else
        {
            checks.Add(new Check("T-D1.doorControl", !door.IsStuck && !door.IsJammed,
                $"manual or logic-controlled hatch: isOpen={door.IsOpen}, stuck={door.IsStuck}, jammed={door.IsJammed}; test the local control"));
        }
        bool wpLinked = gap != null && WayPoint.WayPointList.Any(w => w.ConnectedGap == gap && w.linkedTo.OfType<WayPoint>().Any(o => o.Submarine != w.Submarine));
        checks.Add(new Check("T-D1.waypointBridge", wpLinked, "gap waypoint linked to a waypoint of the docked submarine (DockingPort.Lock)"));
        return checks;
    }

    /// <summary>
    /// T-D2: uses the vanilla PathFinder over the live WayPoint graph to find a path from a waypoint inside the
    /// submarine to a waypoint inside the docked target. Proves bot passability over the real navigation graph.
    /// </summary>
    public static Check CheckPathAcross(DockingPort port)
    {
        if (port.DockingTarget?.Item?.Submarine == null)
        {
            return new Check("T-D2.path", false, "port is not docked");
        }
        Submarine own = port.Item.Submarine;
        Submarine other = port.DockingTarget.Item.Submarine;
        WayPoint? start = WayPoint.WayPointList.Where(w => w.Submarine == own && w.SpawnType == SpawnType.Path && w.CurrentHull != null)
            .OrderByDescending(w => Vector2.DistanceSquared(w.WorldPosition, port.Item.WorldPosition)).FirstOrDefault();
        WayPoint? end = WayPoint.WayPointList.Where(w => w.Submarine == other && w.SpawnType == SpawnType.Path && w.CurrentHull != null)
            .OrderByDescending(w => Vector2.DistanceSquared(w.WorldPosition, port.DockingTarget.Item.WorldPosition)).FirstOrDefault();
        if (start == null || end == null)
        {
            return new Check("T-D2.path", false, "no path waypoints inside the hulls of one of the submarines");
        }
        var finder = new PathFinder(WayPoint.WayPointList, isCharacter: true);
        SteeringPath path = finder.FindPath(start.SimPosition, end.SimPosition, own, "LegacySelfTest", checkVisibility: false);
        bool ok = path != null && !path.Unreachable && path.Nodes.Count > 0;
        return new Check("T-D2.path", ok, $"vanilla PathFinder from WayPoint#{start.ID} ({own.Info.Name}) to WayPoint#{end.ID} ({other.Info.Name}): " +
                                          (ok ? $"{path!.Nodes.Count} nodes" : "UNREACHABLE"));
    }

    /// <summary>T-D3 (structural on the live sub): no button is wired to a main docking port's toggle input.</summary>
    public static Check CheckNoCollarButton(Submarine sub)
    {
        bool stale = HasStaleCollarButton(sub);
        return new Check("T-D3.noButtonOnDockToggle", !stale,
            stale ? "a button is wired to the main docking port toggle (pre-v0.9.12.2 copy, see DOC-2/DOC-3)" : "no button drives the main docking port toggle");
    }
}

/// <summary>DOC-2: logs which submarine copy and which docking state the round actually started with.</summary>
[HarmonyPatch(typeof(GameSession), nameof(GameSession.StartRound), new[] { typeof(LevelData), typeof(bool) })]
internal static class LegacyRoundStartDiagnosticsPatch
{
    private static void Postfix()
    {
        try
        {
            Submarine? sub = Submarine.MainSub;
            if (sub == null || !LegacyDockingDiagnostics.IsLegacySub(sub)) { return; }
            foreach (string line in LegacyDockingDiagnostics.BuildReport(sub))
            {
                LegacyLogger.Info("[RoundStart] " + line);
            }
        }
        catch (Exception ex)
        {
            LegacyLogger.Warning($"Round-start docking diagnostics failed: {ex.Message}");
        }
    }
}
