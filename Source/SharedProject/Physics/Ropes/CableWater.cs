using System;
using Barotrauma;
using FarseerPhysics;
using FarseerPhysics.Dynamics;
using Microsoft.Xna.Framework;
using Voronoi2;

namespace BarotraumaLegacyRestoration.PhysicsFoundation.Ropes;

// Single-threaded during World.Step prefix. No geometry cache: a freshly cut
// fixture disappears from the very next query. One delegate per active line.
internal sealed class CableWater : ICableWater, ICableInterior
{
    private readonly Func<Fixture,Vector2,Vector2,float,float> callback;
    private Submarine? host;
    private CableWater? other;
    internal void Frames(Submarine? a,Submarine? b)
    {
        SetFrame(a??b);
        if(a!=null && b!=null && a!=b)(other??=new CableWater()).SetFrame(b);
        else other=null;
    }
    private Hull? room;
    private VesselFrame frame, previous;
    private bool interior;
    private float fraction;
    private Vector2 point, normal;
    internal CableWater() => callback = Visit;
    internal void SetFrame(Submarine? vessel)
    {
        if (vessel != host || room?.Removed==true) room=null;
        if (vessel!=null)
        {
            var next=CableEnd.Frame(vessel);
            previous=vessel==host?frame:next;
            frame=next;
        }
        host=vessel;
    }
    public Vector2 Carry(Vector2 p)=>host==null || other!=null ? p : frame.SimToWorld(previous.SimToInterior(p));
    public bool SameRoom(Vector2 a,Vector2 b)
    {
        if(host==null)return false;
        var h=Hull.FindHull(ConvertUnits.ToDisplayUnits(frame.SimToInterior(a)),room,useWorldCoordinates:false);
        return h!=null && h.Submarine==host && Hull.FindHull(ConvertUnits.ToDisplayUnits(frame.SimToInterior(b)),h,useWorldCoordinates:false)==h;
    }
    public Vector2 Flow(Vector2 p)
    {
        if (host!=null)
        {
            Vector2 local=ConvertUnits.ToDisplayUnits(frame.SimToInterior(p));
            room=Hull.FindHull(local,room,useWorldCoordinates:false);
            if (room?.Submarine==host)
            {
                var u=host.PhysicsBody.FarseerBody.GetLinearVelocityFromWorldPoint(p);
#if CLIENT
                if (CabinWater.Get(room) is {} wet && wet.Depth(local)>0) u+=frame.WorldVector(wet.Flow(local));
#endif
                return u;
            }
        }
        if(other!=null)return other.Flow(p);
        return DynamicOcean.EnvironmentalFlow(ConvertUnits.ToDisplayUnits(p));
    }

    private float Visit(Fixture f,Vector2 hit,Vector2 n,float t)
    {
        if (f.IsSensor || t>=fraction || !f.Body.Enabled) return -1;
        if (interior)
        {
            if ((f.CollisionCategories & Physics.CollisionWall)==0 ||
                f.Body.UserData is not Entity e || e.Submarine!=host) return -1;
        }
        else if (f.UserData is not VoronoiCell && (f.CollisionCategories & Physics.CollisionLevel)==0) return -1;
        fraction=t;
        point=interior ? frame.SimToWorld(hit) : hit;
        normal=interior ? frame.WorldVector(n) : n;
        return t;
    }

    public bool Trace(Vector2 from,Vector2 to,out Vector2 position,out Vector2 outward)
        => Cast(from,to,false,out position,out outward);

    // Against a moving fixture, compare last step's local start to this step's
    // local finish. Rock stays in the inertial world frame for both endpoints.
    public bool Sweep(Vector2 from,Vector2 to,out Vector2 position,out Vector2 outward)
        => Cast(from,to,true,out position,out outward);

    private bool Cast(Vector2 from,Vector2 to,bool sweep,out Vector2 position,out Vector2 outward)
    {
        position=outward=default;
        fraction=2;
        interior=false;
        if(Vector2.DistanceSquared(from,to)>=1e-10f)GameMain.World.RayCast(callback,from,to);
        if (host!=null)
        {
            interior=true;
            var a=(sweep?previous:frame).SimToInterior(from);var b=frame.SimToInterior(to);
            if(Vector2.DistanceSquared(a,b)>=1e-10f)GameMain.World.RayCast(callback,a,b);
        }
        if(other!=null){
            other.interior=true;other.fraction=fraction;
            var a=(sweep?other.previous:other.frame).SimToInterior(from);
            var b=other.frame.SimToInterior(to);
            if(Vector2.DistanceSquared(a,b)>=1e-10f)GameMain.World.RayCast(other.callback,a,b);
            if(other.fraction<fraction){position=other.point;outward=other.normal;return true;}
        }
        if (fraction>1) return false;
        position=point;
        outward=normal;
        return true;
    }
}