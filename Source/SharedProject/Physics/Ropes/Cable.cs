using System;
using Microsoft.Xna.Framework;

namespace BarotraumaLegacyRestoration.PhysicsFoundation.Ropes;

// All node positions are in world metres, Y up. Owned by a single level.
// Contacts never retain an engine body, fixture, or vertex reference.
internal interface ICableInterior
{
    bool SameRoom(Vector2 a,Vector2 b);
    Vector2 Carry(Vector2 p);
}
internal interface ICableWater
{
    Vector2 Flow(Vector2 point);
    bool Sweep(Vector2 from,Vector2 to,out Vector2 position,out Vector2 outward)
        =>Trace(from,to,out position,out outward);
    bool Trace(Vector2 from, Vector2 to, out Vector2 position, out Vector2 normal);
}

internal readonly record struct Terminal(Vector2 Point, Vector2 Velocity, bool Pinned = true);
internal readonly record struct LineSpec(float Strength, float Stiffness, float Damping, float ReelSpeed, bool Lashing=false)
{
    internal static LineSpec Utility => new(1750, 4200, 155, 2.5f);
    // A ship-sized spring saturates the acceleration limiter on a loose 0.6 kg
    // ingot. Select the lower stiffness before damping so the strap can brake
    // the return stroke instead of pumping energy into a pendulum.
    internal LineSpec ForRestraint(float mass)
    {
        if(!Lashing || !float.IsFinite(mass) || mass<=0)return this;
        float k=Math.Min(Stiffness,mass*560);
        return this with { Stiffness=k, Damping=1.8f*MathF.Sqrt(mass*k) };
    }
    internal const float RestraintLimit=42;
    internal bool Valid => Strength is > 0 and <= 72000 && Stiffness is > 0 and <= 80000 &&
        Damping is >= 0 and <= 24000 && ReelSpeed is > 0 and <= 8;
}

internal enum LineStop { None, Overload, Obstruction, Invalid, Released, LostEnd }

internal sealed class Cable
{
    internal const float Min = 1, Max = 40;
    private readonly Vector2[] p, prior, origin;
    private readonly bool[] contact;
    private readonly LineSpec spec;
    private float overload;
    private readonly int last;
    internal bool IsRestraint => spec.Lashing;
    internal int Segments => last;
    internal Vector2 this[int index] => p[index];
    internal float Length { get; private set; }
    internal float Target { get; private set; }
    internal float Tension { get; private set; }
    internal float Route { get; private set; }
    internal Vector2 ForceA { get; private set; }
    internal Vector2 ForceB { get; private set; }
    internal int Contacts { get; private set; }
    internal LineStop Stop { get; private set; }
    internal static bool Valid(Vector2 v) => float.IsFinite(v.X) && float.IsFinite(v.Y);
    // Fingers remove slack, not elastic stretch. Recheck the live route at
    // every solver step, so queued wheel notches cannot wind through a load.
    internal bool TrimSlack(float sign,float limit,float dt)
    {
        float min=spec.Lashing?.3f:Min;
        if(!float.IsFinite(sign+limit+dt) || sign==0 || dt<=0 || dt>.04f ||
           limit<min || limit>Max || Stop!=LineStop.None)return false;
        float rate=spec.Strength>20000?.42f:spec.Lashing?.32f:.95f;
        float next=Length+MathF.CopySign(Math.Min(rate,spec.ReelSpeed)*dt,sign);
        if(sign<0){
            if(Tension>18 || Route<=0 || Route+.035f>=Length){Set(Length);return false;}
            next=Math.Max(next,Route+.035f);
        }
        return Set(Math.Clamp(next,min,limit));
    }

    internal bool Set(float length)
    {
        if (!(length >= (spec.Lashing?.3f:Min) && length <= Max)) return false;
        Target = length;
        return true;
    }

    internal Cable(Vector2 start, Vector2 end, float length, LineSpec spec, int segments=0)
    {
        this.spec = spec;
        if (!spec.Valid || !Valid(start) || !Valid(end) || !Set(length))
            throw new ArgumentOutOfRangeException(nameof(length));
        Length = length;
        last = Math.Clamp(segments>0 ? segments : (int)MathF.Ceiling(length / .65f), 8, 48);
        p = new Vector2[last + 1]; prior = new Vector2[last + 1];
        origin = new Vector2[last + 1]; contact = new bool[last + 1];
        for (int i = 0; i <= last; i++) p[i] = prior[i] = Vector2.Lerp(start,end,i/(float)last);
    }

    internal void Release(LineStop reason = LineStop.Released)
    {
        Stop = reason;
        ForceA = ForceB = Vector2.Zero;
        Tension = 0;
    }

    // A caller owns the identities of both terminals. Snapshots carry shape in
    // the owner's frame, never network ids or references to an old physics world.
    internal LineMemory Capture(Vector2 origin, float angle)
    {
        var shape = new Vector2[last+1];
        var turn = Matrix.CreateRotationZ(-angle);
        for (int i=0;i<=last;i++) shape[i]=Vector2.Transform(p[i]-origin,turn);
        return new LineMemory(Length,Target,shape);
    }

    internal static Cable? Restore(LineMemory m, Vector2 origin, float angle, LineSpec spec,
        Terminal a, Terminal b, ICableWater water)
    {
        if (!Valid(origin) || !float.IsFinite(angle) || !spec.Valid ||
            !(m.Length>=Min && m.Length<=Max) || m.Shape is not {Length: >=9 and <=49}) return null;
        var line=new Cable(a.Point,b.Point,m.Length,spec,m.Shape.Length-1);
        if (!line.Set(m.Target)) return null;
        var turn=Matrix.CreateRotationZ(angle);
        float total=0;
        for (int i=0;i<=line.last;i++)
        {
            var v=Vector2.Transform(m.Shape[i],turn)+origin;
            if (!Valid(v)) return null;
            if (i==0 && a.Pinned) { if (Vector2.Distance(v,a.Point)>.2f) return null; v=a.Point; }
            if (i==line.last && b.Pinned) { if (Vector2.Distance(v,b.Point)>.2f) return null; v=b.Point; }
            if (i>0)
            {
                total+=Vector2.Distance(line.p[i-1],v);
                if (total>m.Length*1.35f+1 || water.Trace(line.p[i-1],v,out _,out _)) return null;
            }
            line.prior[i]=line.p[i]=v;
        }
        return line;
    }

    private static Vector2 Limit(Vector2 v, float max)
    {
        float sq = v.LengthSquared();
        return sq > max * max ? v * (max / MathF.Sqrt(sq)) : v;
    }

    // Only positive strain is constrained. Slack links cannot push the ends apart.
    private void Project(int i, int first, int end, float rest)
    {
        var d = p[i+1] - p[i];
        float sq = d.LengthSquared();
        if (sq <= rest*rest) return;
        d *= 1 - rest/MathF.Sqrt(sq);
        bool a = i >= first, b = i+1 <= end;
        if (a && b) d *= .5f;
        if (a) p[i] += d;
        if (b) p[i+1] -= d;
    }

    private void Slide(int i, Vector2 at, Vector2 n)
    {
        var residual = p[i]-at;
        p[i] = at + n*.023f + Limit(residual - Vector2.Dot(residual,n)*n, .085f);
        prior[i] = p[i] - .35f*Limit(p[i]-origin[i], .08f);
        contact[i] = true;
    }

    // With unilateral length constraints, a long slack line may put most of
    // its samples at one contact. Spend one redundant sample on a long span.
    // Split an existing edge, preserving both its shape and Verlet history.
    private void Redistribute(ICableWater water,ICableInterior frame,float rest)
    {
        int redundant=-1, span=-1;
        float longest=rest*rest*.69f, close=rest*rest*.0064f;
        for(int i=0;i<last;i++)
        {
            float d=Vector2.DistanceSquared(p[i],p[i+1]);
            if(d>longest){span=i;longest=d;}
            if(i==0 || d>=close || redundant>=0 || Vector2.DistanceSquared(p[i-1],p[i])>=close)continue;
            var left=frame.Carry(p[i-1]);var right=frame.Carry(p[i+1]);
            if(!water.Trace(left,right,out _,out _) && !water.Trace(right,left,out _,out _))redundant=i;
        }
        if(redundant<0 || span<0)return;
        void Split(Vector2[] points){
            var mid=(points[span]+points[span+1])*.5f;
            if(redundant<span){
                Array.Copy(points,redundant+1,points,redundant,span-redundant);
                points[span]=mid;
            }else{
                Array.Copy(points,span+1,points,span+2,redundant-span-1);
                points[span+1]=mid;
            }
        }
        Split(p);Split(prior);
    }

    // A rotating corner may still require a bend at the last known support.
    // Accept only a collision-free two-sided path through that support. A
    // newly closed door or a moved endpoint behind a wall fails these tests.
    private bool KeepBend(int edge,ICableWater water,ICableInterior chart,float rest)
    {
        bool Clear(Vector2 a,Vector2 b)=>!water.Trace(a,b,out _,out _) && !water.Trace(b,a,out _,out _);
        for(int j=Math.Max(1,edge);j<=Math.Min(last-1,edge+1);j++){
            Vector2 v=chart.Carry(origin[j]);
            if(!Valid(v) || Vector2.Distance(v,p[j-1])+Vector2.Distance(v,p[j+1])>rest*2.35f ||
                water.Sweep(origin[j],v,out _,out _) || !Clear(p[j-1],v) || !Clear(v,p[j+1]))continue;
            prior[j]=origin[j];p[j]=v;contact[j]=true;return true;
        }
        return false;
    }

    // A folded link can be sandwiched between two faces of a moving shell.
    // Re-space just the trapped span, never a segment crossing a real barrier.
    private bool Unfold(int i,float rest,ICableWater water)
    {
        for(int extent=1;extent<=last;extent=extent<4?extent+1:extent==last?last+1:Math.Min(last,2*extent))
        {
            int left=Math.Max(0,i-extent),right=Math.Min(last,i+1+extent);
            Vector2 a=p[left],b=p[right];
            float limit=rest*(right-left)*1.12f;
            if(Vector2.DistanceSquared(a,b)>limit*limit || water.Trace(a,b,out _,out _) ||
                water.Trace(b,a,out _,out _)) continue;
            bool clear=true;
            for(int j=left+1;j<right;j++)
            {
                var target=Vector2.Lerp(a,b,(float)(j-left)/(right-left));
                if(water.Sweep(origin[j],target,out _,out _)){
                    // A grazing sweep can stop a millimetre short of the contact skin.
                    // Retry from the already projected, collision-tested point in the current frame.
                    if(!contact[j] || Vector2.DistanceSquared(origin[j],p[j])>.0225f ||
                       water.Trace(p[j],target,out _,out _) || water.Trace(target,p[j],out _,out _)){clear=false;break;}
                }
            }
            if(!clear)continue;
            for(int j=left+1;j<right;j++)
            {
                p[j]=prior[j]=Vector2.Lerp(a,b,(float)(j-left)/(right-left));
                contact[j]=false;
            }
            return true;
        }
        return false;
    }

    internal void Step(float dt, Terminal a, Terminal b, ICableWater water)
    {
        if (Stop != LineStop.None) return;
        if (!(dt > 0 && dt <= .04f) || !Valid(a.Point) || !Valid(b.Point) ||
            !Valid(a.Velocity) || !Valid(b.Velocity)) { Release(LineStop.Invalid); return; }
        float change=Math.Clamp(Target-Length,-spec.ReelSpeed*dt,spec.ReelSpeed*dt);
        Length+=change;
        int first = a.Pinned ? 1 : 0, end = b.Pinned ? last-1 : last;
        if(Contacts>1 && a.Pinned && b.Pinned && water is ICableInterior chart &&
            Vector2.DistanceSquared(a.Point,b.Point)<Length*Length*.81f)
            Redistribute(water,chart,Length/last);
        Contacts = 0;
        Array.Clear(contact);
        Array.Copy(p,origin,p.Length);
        if (a.Pinned) p[0] = prior[0] = a.Point;
        if (b.Pinned) p[last] = prior[last] = b.Point;

        // Verlet under negative buoyancy and drag relative to local water.
        for (int i=first;i<=end;i++)
        {
            var v = Limit((p[i]-prior[i])/dt, 15);
            var u = water.Flow(p[i]);
            if (!Valid(u)) { Release(LineStop.Invalid); return; }
            var acceleration = Limit((u-v)*2.1f, 27) - Vector2.UnitY*1.65f;
            prior[i] = p[i];
            p[i] += (v+acceleration*dt)*dt;
        }

        float rest = Length/last;
        for (int pass=0;pass<8;pass++)
        {
            for (int j=0;j<last;j++) Project((pass&1)==0 ? j : last-j-1, first, end, rest);
        }

        // Sweep motion as well as links. A ray along a link alone misses a node
        // which crossed a thin ledge in one step. Re-query live rock after every cut.
        for (int i=first;i<=end;i++)
            if (water.Sweep(origin[i],p[i],out var at,out var n)) Slide(i,at,n);
        for (int i=0;i<last;i++)
        {
            if (!water.Trace(p[i],p[i+1],out var at,out var n)) continue;
            int k = i+1<=end ? i+1 : i;
            if (k==i && water.Trace(p[i+1],p[i],out var back,out var normal))
                Slide(i,back,normal);
            else Slide(k,at,n);
        }

        // A late correction at the last link can displace an already tested
        // neighbour. Keep the line on its original side of a closing obstacle.
        // If that is impossible, separate instead of pulling through the wall.
        bool touched=false;
        for(int i=0;i<=last;i++) touched|=contact[i];
        if (touched)
        {
            for (int pass=0;pass<4;pass++)
            {
                bool blocked=false;
                for (int i=0;i<last;i++)
                {
                    if (!water.Trace(p[i],p[i+1],out var at,out var n)) continue;
                    blocked=true;
                    if(pass==2 && water is ICableInterior surface && a.Pinned && b.Pinned &&
                       Vector2.DistanceSquared(a.Point,b.Point)<Length*Length && KeepBend(i,water,surface,rest))continue;
                    if (pass==2 && Unfold(i,rest,water))continue;
                    if (pass==3) { Release(LineStop.Obstruction); return; }
                    if (i+1<=end) Slide(i+1,at,n);
                    else if (water.Trace(p[i+1],p[i],out var reverse,out var outward))
                        Slide(i,reverse,outward);
                }
                if (!blocked) break;
            }
        }
        // Estimate the taut path from the ordered supports rather than summing
        // stretched PBD edges. Thus numerical stretch cannot amplify winch loads.
        // A slack loop rubbing against the same face several times must not create
        // artificial tensile work. A clear chord is a lower path only when the old
        // strand can actually sweep onto it without crossing a wall or a rock.
        if(touched && a.Pinned && b.Pinned && water is ICableInterior cabin && cabin.SameRoom(a.Point,b.Point)
           && Vector2.DistanceSquared(a.Point,b.Point)<Length*Length && !water.Trace(a.Point,b.Point,out _,out _)
           && !water.Trace(b.Point,a.Point,out _,out _))
        {
            bool clear=true;
            for(int j=1;j<last;j++)
            {
                var target=Vector2.Lerp(a.Point,b.Point,(float)j/last);
                if(water.Trace(p[j],target,out _,out _) || water.Trace(target,p[j],out _,out _)){clear=false;break;}
            }
            if(clear){
                for(int j=1;j<last;j++)if(contact[j])Contacts++;
                Route=Vector2.Distance(a.Point,b.Point);
                overload=0;Tension=0;ForceA=ForceB=Vector2.Zero;
                return;
            }
        }
        Vector2 start = p[0], bearingA = Vector2.Zero, bearingB = Vector2.Zero;
        float path = 0;
        for (int i=1;i<=last;i++)
        {
            if (!Valid(p[i])) { Release(LineStop.Invalid); return; }
            if (i<last && !contact[i]) continue;
            if (contact[i]) Contacts++;
            var span = p[i]-start;
            float size = span.Length();
            if (size>1e-5f)
            {
                if (path==0) bearingA = span/size;
                bearingB = -span/size;
                path += size;
            }
            start = p[i];
        }
        Route = path;
        float extension = path-Length;
        // The damper resists relative extension, not speed already matched by
        // paid-out rope. Do not inject a winding impulse on a shortened span.
        float pulling = -Vector2.Dot(a.Velocity,bearingA)-Vector2.Dot(b.Velocity,bearingB);
        if(change>0 && pulling>0)pulling=Math.Max(0,pulling-change/dt);
        float demand = a.Pinned && b.Pinned && extension>0
            ? Math.Max(0, extension*spec.Stiffness + pulling*spec.Damping*Math.Min(1,extension/(spec.Lashing?.018f:.1f))) : 0;
        if (!float.IsFinite(demand) || !float.IsFinite(path)) { Release(LineStop.Invalid); return; }
        overload = demand>spec.Strength ? overload+dt : Math.Max(0,overload-dt*2);
        if (overload>=.18f || extension>Math.Max(.9f,Length*.12f))
        {
            Release(a.Pinned && b.Pinned ? LineStop.Overload : LineStop.Obstruction);
            return;
        }
        Tension = spec.Lashing || spec.Strength>20000 ? Math.Min(spec.Strength,demand) : MathHelper.Lerp(Tension,Math.Min(spec.Strength,demand),Math.Min(1,dt*22));
        if (extension<=0 || !a.Pinned || !b.Pinned) Tension=0;
        ForceA = bearingA*Tension;
        ForceB = bearingB*Tension;
    }
}
internal readonly record struct LineMemory(float Length, float Target, Vector2[] Shape);
