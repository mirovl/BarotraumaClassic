using FarseerPhysics;
using System;
using Microsoft.Xna.Framework;
using Barotrauma;

namespace BarotraumaLegacyRestoration.PhysicsFoundation;

// Display coordinates are Y-up. Interior positions include HiddenSubPosition.
// Physical points are metres and use the exact same origin as the exterior fixtures.
internal readonly struct VesselFrame
{
    internal readonly Vector2 InteriorOrigin, WorldOrigin;
    internal readonly float Angle;
    private readonly float sine, cosine;

    internal VesselFrame(Vector2 interiorOrigin, Vector2 worldOrigin, float angle)
    {
        InteriorOrigin = interiorOrigin;
        WorldOrigin = worldOrigin;
        Angle = angle;
        sine = MathF.Sin(angle);
        cosine = MathF.Cos(angle);
    }
    internal Vector2 WorldVector(Vector2 v) => new(cosine * v.X - sine * v.Y, sine * v.X + cosine * v.Y);
    internal Vector2 InteriorVector(Vector2 v) => new(cosine * v.X + sine * v.Y, cosine * v.Y - sine * v.X);
    internal Vector2 WorldPoint(Vector2 interior) => WorldOrigin + WorldVector(interior - InteriorOrigin);
    internal Vector2 InteriorPoint(Vector2 world) => InteriorOrigin + InteriorVector(world - WorldOrigin);
    internal Vector2 RotateWorldPoint(Vector2 untranslated) => WorldOrigin + WorldVector(untranslated - WorldOrigin);
    internal Vector2 UnrotateWorldPoint(Vector2 world) => WorldOrigin + InteriorVector(world - WorldOrigin);
    internal float WorldAngle(float angle) => MathHelper.WrapAngle(angle + Angle);
    internal float InteriorAngle(float angle) => MathHelper.WrapAngle(angle - Angle);
    internal Vector2 SimToWorld(Vector2 interior) => ConvertUnits.ToSimUnits(WorldPoint(ConvertUnits.ToDisplayUnits(interior)));
    internal Vector2 SimToInterior(Vector2 world) => ConvertUnits.ToSimUnits(InteriorPoint(ConvertUnits.ToDisplayUnits(world)));
    private Vector2 Transport(Vector2 interiorMetres, float omega)
    {
        var arm = WorldVector(interiorMetres - ConvertUnits.ToSimUnits(InteriorOrigin));
        return omega * new Vector2(-arm.Y, arm.X);
    }
    internal Vector2 WorldVelocity(Vector2 velocity, Vector2 interiorMetres, Vector2 originVelocity, float omega)
        => originVelocity + Transport(interiorMetres, omega) + WorldVector(velocity);
    internal Vector2 InteriorVelocity(Vector2 velocity, Vector2 interiorMetres, Vector2 originVelocity, float omega)
        => InteriorVector(velocity - originVelocity - Transport(interiorMetres, omega));
#if CLIENT
    internal Vector2 ScreenPoint(Camera cam, Vector2 interior) => cam.WorldToScreen(WorldPoint(interior));
    internal Vector2 ScreenToInterior(Camera cam, Vector2 screen) => InteriorPoint(cam.ScreenToWorld(screen));
#endif
}
