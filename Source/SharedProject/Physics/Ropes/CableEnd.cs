using System;
using Barotrauma;
using Barotrauma.Items.Components;
using FarseerPhysics;
using FarseerPhysics.Dynamics;
using Microsoft.Xna.Framework;

namespace BarotraumaLegacyRestoration.PhysicsFoundation.Ropes;

// Endpoints, unlike nodes, may change coordinate system in the middle of a run.
internal enum Attachment { Loose, Vessel, Diver, Cargo, World }
internal readonly record struct CableEnd(Attachment Kind, Entity? Owner, Vector2 Offset)
{
    internal static CableEnd Loose(Vector2 point) => new(Attachment.Loose,null,point);
    internal static CableEnd Fixed(Vector2 point) => new(Attachment.World,null,point);
    internal static CableEnd On(Submarine ship, Vector2 worldMetres) =>
        new(Attachment.Vessel,ship,ship.PhysicsBody.FarseerBody.GetLocalPoint(worldMetres));
    internal static CableEnd On(Character actor) => new(Attachment.Diver,actor,default);
    internal static CableEnd On(Item cargo) => new(Attachment.Cargo,cargo,default);

    internal static VesselFrame Frame(Submarine s) =>
        HullRoll.TryFrame(s,out var frame) ? frame : new VesselFrame(s.HiddenSubPosition,s.WorldPosition,s.PhysicsBody.Rotation);

    internal bool Sample(out Binding binding)
    {
        binding = default;
        if (Owner?.Removed==true || !Cable.Valid(Offset)) return false;
        PhysicsBody? part;
        switch (Kind)
        {
            case Attachment.Loose:
            case Attachment.World:
                binding=new(new Terminal(Offset,default,Kind==Attachment.World),null,null,default);
                return true;
            case Attachment.Vessel when Owner is Submarine {PhysicsBody: {} root}:
                var hull=root.FarseerBody;
                if (hull==null || !hull.Enabled) return false;
                var point=hull.GetWorldPoint(Offset);
                binding=new(new Terminal(point,hull.GetLinearVelocityFromWorldPoint(point)),hull,null,point);
                return true;
            case Attachment.Cargo when Owner is Item item && item.ParentInventory==null &&
                item.GetComponent<Holdable>()?.Attached!=true:
                part=item.body;
                break;
            case Attachment.Diver when Owner is Character actor && actor.AnimController!=null:
                part=actor.AnimController.Collider;
                // Unconscious or ragdolled swimmers may disable the walking collider.
                if (part?.FarseerBody?.Enabled!=true || actor.IsRagdolled || actor.IsUnconscious)
                    part=actor.AnimController.MainLimb?.body;
                break;
            default: return false;
        }
        if (part?.FarseerBody is not { Enabled:true, BodyType:BodyType.Dynamic } body || body.Mass<=0) return false;
        var pos=body.WorldCenter;
        var vel=body.GetLinearVelocityFromWorldPoint(pos);
        var space=part.Submarine ?? Owner?.Submarine;
        if (space==null) binding=new(new Terminal(pos,vel),body,null,pos);
        else
        {
            if (space.Removed || space.PhysicsBody?.FarseerBody is not {} ship) return false;
            var frame = Frame(space);
            var p=frame.SimToWorld(pos);
            binding=new(new Terminal(p,frame.WorldVector(vel)+ship.GetLinearVelocityFromWorldPoint(p)),body,space,pos);
        }
        return true;
    }
}

internal readonly record struct Binding(Terminal End, Body? Body, Submarine? Interior, Vector2 Arm)
{
    internal float Capacity => Body is {BodyType: BodyType.Dynamic} b ? Math.Min(20000, b.Mass*14) : 20000;
    internal void Pull(Vector2 force)
    {
        if (Body is not {BodyType:BodyType.Dynamic} || force.LengthSquared()<1e-8f) return;
        // The Farseer body is the sole owner of its velocity. No direct position or impulse edits.
        Body.ApplyForce(Interior==null ? force : CableEnd.Frame(Interior).InteriorVector(force),Arm);
    }
}