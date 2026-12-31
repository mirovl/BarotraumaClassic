using System;
using System.Collections.Generic;
using Barotrauma;
using FarseerPhysics;
using FarseerPhysics.Dynamics;
using Microsoft.Xna.Framework;

namespace BarotraumaLegacyRestoration.PhysicsFoundation;

// Owned by HullRoll while the main submarine is undocked. Positions below are Farseer metres.
internal sealed class VesselDynamics
{
    private readonly Submarine ship;
    private readonly Body body;
    private readonly HashSet<Item> shellItems = new();
    private readonly List<Hull> rooms = new();
    private float shellMass, shellInertia, cargoInertia, refresh, waterRefresh;
    private int fixtureCount;
    private Vector2 shellCenter, cargoMoment, waterCenter, volumeCenter;
    private Vector2 oldVelocity, oldOrigin;
    private float oldSpin;
    private bool sampled, nativeImpact;
    internal float CargoMass { get; private set; }
    internal float WaterMass { get; private set; }
    internal float TrimTorque { get; private set; }
    internal float EngineTorque { get; set; }
    internal Vector2 Acceleration { get; private set; }
    internal float AngularAcceleration { get; private set; }
    private Vector2 interiorAcceleration;

    internal VesselDynamics(Submarine sub)
    {
        ship = sub;
        body = sub.PhysicsBody.FarseerBody;
        ReadShell();
    }

    private void ReadShell()
    {
        shellMass = body.Mass;
        shellCenter = body.LocalCenter;
        shellInertia = body.Inertia;
        fixtureCount = body.FixtureList.Count;
        shellItems.Clear();
        foreach (var f in body.FixtureList)
            if (f.UserData is Item item) shellItems.Add(item);
        refresh = waterRefresh = 0;
    }

    private Vector2 LocalMetres(Vector2 position) => ConvertUnits.ToSimUnits(position - ship.HiddenSubPosition);

    private void ReadCargo()
    {
        rooms.Clear();
        foreach (var h in Hull.HullList)
            if (!h.Removed && h.Submarine == ship) rooms.Add(h);
        float mass = 0, inertia = 0;
        var moment = Vector2.Zero;
        foreach (var item in Item.ItemList)
        {
            if (item.Removed || shellItems.Contains(item)) continue;
            var owner = item.GetRootInventoryOwner();
            if (owner?.Submarine != ship) continue;
            // Each inventory child occurs once in ItemList. Use its outermost carrier's position.
            float kg = item.body?.Mass ?? 0;
            if (!(kg > 0) && item.ParentInventory == null && item.GetComponent<Barotrauma.Items.Components.Repairable>() != null)
                kg = Math.Clamp(item.Rect.Width * (float)item.Rect.Height / 1400f, 1, 150);
            if (!(kg > 0) || !float.IsFinite(kg)) continue;
            var offset = LocalMetres(owner.Position);
            mass += kg;
            moment += offset * kg;
            inertia += kg * offset.LengthSquared();
        }
        CargoMass = mass;
        cargoMoment = moment;
        cargoInertia = inertia;
    }

    internal void UpdateMass(float dt)
    {
        if (body.FixtureList.Count != fixtureCount)
        {
            body.ResetMassData();
            ReadShell();
        }
        refresh -= dt;
        waterRefresh -= dt;
        if (refresh <= 0) { ReadCargo(); refresh = .5f; waterRefresh = 0; }
        if (waterRefresh > 0) return;
        waterRefresh = .10f;
        float volume = 0, water = 0, waterSecondMoment = 0;
        var wet = Vector2.Zero;
        var space = Vector2.Zero;
        foreach (var h in rooms)
        {
            if (h.Removed || h.Volume <= 0) continue;
            float amount = Math.Clamp(h.WaterVolume, 0, h.Volume);
            var centre = LocalMetres(h.Position);
            var filled = centre - Vector2.UnitY * ConvertUnits.ToSimUnits(h.Rect.Height) * .5f * (1 - amount / h.Volume);
#if CLIENT
            if (CabinWater.Get(h) is {} tank)
                filled = centre + ConvertUnits.ToSimUnits(tank.Surface.Centroid);
#endif
            volume += h.Volume;
            water += amount;
            space += centre * h.Volume;
            wet += filled * amount;
            waterSecondMoment += filled.LengthSquared() * amount;
        }
        volumeCenter = volume > 0 ? space / volume : shellCenter;
        waterCenter = water > 0 ? wet / water : volumeCenter;
        float density = volume > 0 ? shellMass / volume : 0;
        WaterMass = water * density;
        float mass = shellMass + CargoMass + WaterMass;
        var center = (shellMass * shellCenter + cargoMoment + density * wet) / mass;
        float inertia = shellInertia + cargoInertia + density * waterSecondMoment;
        if (!float.IsFinite(inertia) || !float.IsFinite(center.LengthSquared()) || inertia <= mass * center.LengthSquared()) return;
        if (Math.Abs(body.Mass - mass) < .001f && Vector2.DistanceSquared(body.LocalCenter,center) < 1e-10f && Math.Abs(body.Inertia-inertia)<.01f) return;
        body.Mass = mass;
        body.LocalCenter = center;
        body.Inertia = inertia;
    }

    internal float CentralInertia => Math.Max(1f, body.Inertia - body.Mass * body.LocalCenter.LengthSquared());

    internal void DistributeBuoyancy(Vector2 native, bool levelling)
    {
        TrimTorque = 0;
        if (Submarine.LockY || levelling) return;
        // Transfer the stock resultant from body.Position to the centroid of the sealed spaces.
        // Add force couples with zero resultant for floodwater and payload. The stock heave is retained.
        float liftX = (body.GetWorldPoint(volumeCenter) - body.Position).X;
        float wetArm = (body.GetWorldPoint(waterCenter) - body.GetWorldPoint(volumeCenter)).X;
        var cargo = CargoMass > 0 ? cargoMoment / CargoMass : shellCenter;
        float cargoArm = (body.GetWorldPoint(cargo) - body.GetWorldPoint(shellCenter)).X;
        float torque = liftX * native.Y - 10f * (WaterMass * wetArm + CargoMass * cargoArm);
        TrimTorque = Math.Clamp(torque, -CentralInertia * .85f, CentralInertia * .85f);
        body.ApplyTorque(TrimTorque);
    }

    private static Vector2 Limit(Vector2 value, float maximum)
    {
        float length = value.Length();
        if (!float.IsFinite(length)) return Vector2.Zero;
        return length > maximum ? value * (maximum / length) : value;
    }

    internal void NativeImpact() => nativeImpact = true;

    internal void SampleAcceleration(float dt, VesselFrame frame)
    {
        var velocity = body.GetLinearVelocityFromWorldPoint(body.Position);
        bool continuous = sampled && dt > 0 && Vector2.DistanceSquared(oldOrigin, body.Position) < MathF.Pow(2 + velocity.Length() * dt,2);
        Acceleration = continuous ? Limit(frame.InteriorVector((velocity - oldVelocity) / dt),25) : Vector2.Zero;
        AngularAcceleration = continuous ? Math.Clamp((body.AngularVelocity - oldSpin) / dt, -4, 4) : 0;
        interiorAcceleration = nativeImpact ? Vector2.Zero : Acceleration;
        if (nativeImpact) AngularAcceleration = 0;
        nativeImpact = false;
        oldVelocity = velocity;
        oldSpin = body.AngularVelocity;
        oldOrigin = body.Position;
        sampled = true;
    }

    internal Vector2 InertialAcceleration(PhysicsBody p)
    {
        var r = p.FarseerBody.WorldCenter - ConvertUnits.ToSimUnits(ship.HiddenSubPosition);
        float spin = body.AngularVelocity;
        var velocity = p.LinearVelocity;
        var apparent = -interiorAcceleration - AngularAcceleration * new Vector2(-r.Y,r.X)
            + spin * spin * r - 2 * spin * new Vector2(-velocity.Y,velocity.X);
        // Keep contact constraints under the native solver's control, especially for standing characters.
        return Limit(apparent, p.UserData is Character or Limb ? 4f : 7f);
    }

    internal void Restore()
    {
        if (body.BodyType == BodyType.Dynamic && !ship.Removed) body.ResetMassData();
        shellItems.Clear();
        rooms.Clear();
    }
}
