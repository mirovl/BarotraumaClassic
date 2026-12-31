using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace BarotraumaLegacyRestoration.HUD;

// Rectangles are screen pixels from the displayed layout. Only Update may commit an action.
internal sealed class LegacyPointerActions
{
    private readonly record struct Target(Rectangle Rect, object Key, Action Action, bool Secondary);
    private readonly List<Target> targets = new();
    private (object Key, Rectangle Rect)? primary, secondary;

    internal void BeginLayout() => targets.Clear();
    internal void Cancel() { primary = null; secondary = null; }
    internal void Reset() { Cancel(); BeginLayout(); }
    internal void Add(Rectangle rect, object key, Action action, bool right = false) =>
        targets.Add(new Target(rect, key, action, right));

    internal bool Update(Point mouse, bool down, bool released, bool right = false)
    {
        if (!down && !released) { return false; }
        ref var captured = ref (right ? ref secondary : ref primary);
        Target? hit = null;
        foreach (var t in targets)
        {
            if (t.Secondary == right && t.Rect.Contains(mouse)) { hit = t; break; }
        }
        if (down) { captured = hit is Target button ? (button.Key, button.Rect) : null; }
        if (!released) { return false; }
        var previous = captured;
        captured = null;
        if (previous == null || hit is not Target current || !Equals(previous.Value.Key, current.Key) ||
            previous.Value.Rect != current.Rect) { return false; }
        Reset();
        current.Action();
        return true;
    }
}
