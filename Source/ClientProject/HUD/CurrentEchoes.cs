using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Barotrauma;
using Barotrauma.Items.Components;
using BarotraumaLegacyRestoration.Configuration;
using BarotraumaLegacyRestoration.Core;
using FarseerPhysics;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace BarotraumaLegacyRestoration.PhysicsFoundation;

[HarmonyPatch]
internal static class CurrentEchoes
{
    private static readonly Type? Sonar = typeof(ItemComponent).Assembly.GetType("Barotrauma.Items.Components.Sonar");
    private static readonly ConditionalWeakTable<Powered, Scan> Displays = new();
    private static Bindings Input = null!;
    private const float Lifetime = 1.65f;
    private const float PassiveFade = .32f;
    internal static void Clear() => Displays.Clear();

    // Bind once. The engine's Sonar and ActivePing types are internal.
    private sealed class Bindings
    {
        private static Func<object,T> Read<T>(Type type, string name)
        {
            var obj = Expression.Parameter(typeof(object));
            var member = Expression.PropertyOrField(Expression.Convert(obj, type), name);
            return Expression.Lambda<Func<object,T>>(Expression.Convert(member, typeof(T)), obj).Compile();
        }
        private static Type Nested(string member) => Sonar!.GetNestedType(member, BindingFlags.NonPublic)
            ?? throw new MissingMemberException(member);
        internal readonly Func<object,int> Mode = Read<int>(Sonar!, "currentMode"), Index = Read<int>(Sonar!, "currentPingIndex");
        internal readonly Func<object,bool> External = Read<bool>(Sonar!, "UseTransducers"),
            Walls = Read<bool>(Sonar!, "DetectSubmarineWalls"), Sector = Read<bool>(Nested("ActivePing"), "IsDirectional");
        internal readonly Func<object,Vector2> Offset = Read<Vector2>(Sonar!, "DisplayOffset"),
            Direction = Read<Vector2>(Nested("ActivePing"), "Direction");
        internal readonly Func<object,float> Radius = Read<float>(Sonar!, "DisplayRadius"),
            Scale = Read<float>(Sonar!, "DisplayScale"), Zoom = Read<float>(Sonar!, "Zoom"),
            Front = Read<float>(Nested("ActivePing"), "PrevPingRadius"), State = Read<float>(Nested("ActivePing"), "State"),
            Signal = Read<float>(Nested("ConnectedTransducer"), "SignalStrength");
        internal readonly Func<object,IList> Transducers = Read<IList>(Sonar!, "connectedTransducers");
        internal readonly Func<object,Array> Pings = Read<Array>(Sonar!, "activePings");
    }

    private static MethodBase TargetMethod() => AccessTools.Method(Sonar, "DrawSonar", new[] {typeof(SpriteBatch),typeof(Rectangle)});
    private static bool Prepare()
    {
        try
        {
            if (Sonar != null && typeof(Powered).IsAssignableFrom(Sonar) && TargetMethod() != null &&
                AccessTools.Method(Sonar,"GetTransducerPos")?.ReturnType == typeof(Vector2))
            {
                Input = new Bindings();
                return true;
            }
        }
        catch (Exception ex) { LegacyLogger.Error("Current echoes: incompatible sonar bindings", ex); }
        LegacyLogger.Info("Current echoes unavailable. Original sonar retained.");
        return false;
    }

    // Reuse the exact world origin already computed by DrawSonar, after the
    // background/ping, before the game draws any contacts, hulls or navigation.
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var code = new List<CodeInstruction>(instructions);
        var origin = AccessTools.Method(Sonar,"GetTransducerPos");
        int found = code.FindIndex(i => i.Calls(origin));
        if (found < 0 || found != code.FindLastIndex(i => i.Calls(origin)))
        {
            LegacyLogger.Info("Current echoes: unknown DrawSonar layout. Original sonar retained.");
            return code;
        }
        code.InsertRange(found+1, new[] {
            new CodeInstruction(OpCodes.Dup), new CodeInstruction(OpCodes.Ldarg_0),
            new CodeInstruction(OpCodes.Ldarg_1), new CodeInstruction(OpCodes.Ldarg_2),
            new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(CurrentEchoes), nameof(Paint)))
        });
        return code;
    }

    private readonly record struct Echo(Vector2 Point, Vector2 Flow, double Time);
    private sealed class Scan
    {
        internal readonly Echo[] Echoes = new Echo[128];
        internal double Last, PassiveSince = -1;
        internal int Count, Next, Total;
        internal float Previous, Scale;
        internal bool Sector;
        internal Vector2 Direction;
        internal uint Seed;
        internal object? Pulse;
    }

    private static void Paint(Vector2 origin, Powered sonar, SpriteBatch batch, Rectangle rect)
    {
        var item = sonar.Item;
        if (LegacyConfig.OceanSonarSetting?.Value != true || !DynamicOcean.Active ||
            DynamicOcean.OceanSeed is not uint seed || item.Submarine == null || item.ParentInventory != null ||
            !sonar.HasPower || item.Condition <= 0 || (Input.Walls(sonar) && item.CurrentHull != null))
        {
            Displays.Remove(sonar);
            return;
        }
        bool active = Input.Mode(sonar) == 0;
        if (!Displays.TryGetValue(sonar, out var scan))
        {
            if (!active) return;
            scan = Displays.GetOrCreateValue(sonar);
        }
        float signal = 1;
        if (Input.External(sonar))
        {
            signal = 0;
            var transducers = Input.Transducers(sonar);
            for (int i=0; i<transducers.Count; i++)
                signal = Math.Max(signal, Input.Signal(transducers[i]!));
            if (!(signal > 0)) { Displays.Remove(sonar); return; }
        }

        double now = DynamicOcean.Seconds;
        float radius = Input.Radius(sonar), scale = Input.Scale(sonar), zoom = Input.Zoom(sonar);
        if (!(scale > 0 && radius > 0 && zoom >= 1)) return;
        origin += Input.Offset(sonar);
        if (scan.Seed != seed || scan.Scale != scale || now < scan.Last || now - scan.Last > .3)
        {
            scan.Count = 0;
            scan.Pulse = null;
            scan.Seed = seed;
            scan.Scale = scale;
        }
        scan.Last = now;
        float opacity = Math.Min(1,signal);
        if (!active)
        {
            if (scan.PassiveSince < 0) scan.PassiveSince = now;
            opacity *= 1f - (float)(now - scan.PassiveSince) / PassiveFade;
            if (opacity <= 0 || scan.Count == 0) { Displays.Remove(sonar); return; }
        }
        else
        {
            scan.PassiveSince = -1;
            int index = Input.Index(sonar);
            if (index >= 0 && Input.Pings(sonar).GetValue(index) is { } pulse)
                Sweep(scan, pulse, origin, radius, zoom, now);
        }
        if (scan.Count > 0) Draw(scan, batch, origin, rect.Center.ToVector2(), radius, opacity, now);
    }

    private static void Sweep(Scan scan, object pulse, Vector2 origin, float radius, float zoom, double now)
    {
        // PrevPingRadius is the last radius actually processed by UpdateHUD.Ping.
        float reach = radius / zoom;
        float front = Math.Clamp(Math.Min(Input.Front(pulse) / reach, Input.State(pulse)), 0, 1);
        bool sector = Input.Sector(pulse);
        var direction = Input.Direction(pulse);
        if (scan.Pulse != pulse || front < scan.Previous || scan.Sector != sector || (sector && direction != scan.Direction))
        {
            // Keep the preceding ring until its own fade completes. A different
            // sector must never inherit soundings from another bearing.
            if (scan.Sector != sector || (sector && direction != scan.Direction)) scan.Count = 0;
            scan.Pulse = pulse;
            scan.Sector = sector;
            scan.Direction = direction;
            scan.Total = Math.Clamp((int)(reach * reach / 690f), 18, scan.Echoes.Length);
            if (sector) scan.Total = Math.Max(5, scan.Total / 7);
            // Reopening mid-ping never reveals the already traversed disc.
            scan.Next = (int)(front * front * scan.Total);
        }
        scan.Previous = front;
        float area = front * front * scan.Total;
        if (scan.Next + .5f > area) return;
        int live = 0;
        for (int j=0; j<scan.Count; ++j)
            if (now - scan.Echoes[j].Time < Lifetime) scan.Echoes[live++] = scan.Echoes[j];
        scan.Count = live;
        while (scan.Next < scan.Total && scan.Next + .5f <= area)
        {
            int i = scan.Next++;
            float r = reach * MathF.Sqrt((i + .5f) / scan.Total);
            float angle = sector
                ? MathF.Atan2(direction.Y,direction.X) + ((i * .618034f + .5f) % 1f - .5f) * .49f
                : i * 2.399963f;
            Vector2 point = origin + new Vector2(MathF.Cos(angle),-MathF.Sin(angle)) * (r / scan.Scale);
            if (point.X < 0 || point.X > Level.Loaded.Size.X || point.Y > Level.Loaded.Size.Y ||
                point.Y < Level.Loaded.GetBottomPosition(point.X).Y || Hull.FindHull(point) != null) continue;
            var flow = DynamicOcean.Flow(point);
            if (scan.Count < scan.Echoes.Length && flow.LengthSquared() >= .05f * .05f) scan.Echoes[scan.Count++] = new Echo(point, flow, now);
        }
    }

    private static void Draw(Scan scan, SpriteBatch batch, Vector2 origin, Vector2 center, float radius, float opacity, double now)
    {
        // GUI.DrawLine truncates width to an integer. A sub-pixel tail disappears.
        float unit = Math.Clamp(radius / 235f, .85f, 1.6f);
        for (int i = 0; i < scan.Count; i++)
        {
            var echo = scan.Echoes[i];
            float age = (float)(now - echo.Time);
            if (age >= Lifetime) continue;
            float speed = echo.Flow.Length();
            var pos = (echo.Point + ConvertUnits.ToDisplayUnits(echo.Flow) * age - origin) * scan.Scale;
            pos.Y = -pos.Y;
            if (pos.LengthSquared() > (radius-6)*(radius-6) || pos.LengthSquared() < 12*12) continue;
            if (scan.Sector && Vector2.Dot(scan.Direction, Vector2.Normalize(pos)) < .965926f) continue;
            var dir = new Vector2(echo.Flow.X,-echo.Flow.Y) / speed;
            var tip = center + pos;
            float length = unit * (7f + 5f * Math.Min(speed, 2f));
            var color = speed > 2f ? new Color(255,185,92) : new Color(119,214,199);
            float fade = MathHelper.SmoothStep(1,0,age/Lifetime) * opacity * (.41f + .44f * Math.Min(1f, speed));
            GUI.DrawLine(batch,tip-dir*length,tip,color*(.80f*fade),width:MathF.Max(1f,unit));
            GUI.DrawLine(batch,tip-dir*(length*.32f),tip,color*fade,width:MathF.Max(2f,2.4f*unit));
        }
    }
}
