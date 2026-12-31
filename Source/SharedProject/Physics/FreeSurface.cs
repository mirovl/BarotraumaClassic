using System;
using Microsoft.Xna.Framework;

namespace BarotraumaLegacyRestoration.PhysicsFoundation;

// A rectangular tank with one damped slosh mode. Coordinates are relative to the tank centre.
internal sealed class FreeSurface
{
    internal Vector2 Up { get; private set; } = Vector2.UnitY;
    internal Vector2 Centroid { get; private set; }
    internal float Height { get; private set; }
    internal float Rate { get; private set; }
    private float slope;
    private bool initialized;
    internal float Depth(Vector2 offset) => Height - Vector2.Dot(offset, Up);

    internal void Advance(Vector2 size, float fraction, Vector2 effectiveUp, float dt)
    {
        if (!float.IsFinite(effectiveUp.LengthSquared()) || effectiveUp.LengthSquared() < .01f) effectiveUp = Up;
        float equilibrium = MathF.Atan2(effectiveUp.X, effectiveUp.Y);
        if (!initialized || fraction <= 0 || fraction >= 1)
        {
            slope = equilibrium;
            Rate = 0;
            initialized = true;
        }
        else
        {
            // First gravity wave in a tank, omega² = g k tanh(k d), k = pi / span.
            float span = Math.Max(30, Math.Abs(Up.Y)*size.X + Math.Abs(Up.X)*size.Y);
            float k = MathF.PI/span;
            float depth = fraction*size.X*size.Y/span;
            float omega = Math.Clamp(MathF.Sqrt(980*k*MathF.Tanh(k*depth)),1.6f,6f);
            float error = MathHelper.WrapAngle(equilibrium-slope);
            Rate = Math.Clamp(Rate + (omega*omega*error - 1.15f*omega*Rate)*dt,-3,3);
            slope = MathHelper.WrapAngle(slope+Rate*dt);
        }
        Up = new Vector2(MathF.Sin(slope), MathF.Cos(slope));
        Refill(size, fraction);
    }

    internal void Refill(Vector2 size,float fraction)
    {
        float a = Math.Abs(Up.X)*size.X, b = Math.Abs(Up.Y)*size.Y;
        float wide = Math.Max(a,b), narrow = Math.Min(a,b);
        float q = Math.Clamp(fraction,0,1);
        float tail = Math.Min(q,1-q);
        // Invert the triangular ends and central trapezoid of the projected area CDF.
        float distance = tail*wide < .5f*narrow ? MathF.Sqrt(2*tail*wide*narrow) : tail*wide+.5f*narrow;
        Height = (.5f*(wide+narrow)-distance)*(q<.5f?-1:1);
        if (q is 0 or 1) { Centroid=Vector2.Zero; return; }
        Span<Vector2> points = stackalloc Vector2[6];
        int count = Polygon(size,points,true);
        Vector2 moment=Vector2.Zero;
        float area=0;
        for(int i=2;i<count;i++)
        {
            Vector2 v=points[i-1]-points[0], w=points[i]-points[0];
            float twice = Math.Abs(v.X*w.Y-v.Y*w.X);
            area+=twice;
            moment+=(points[0]+points[i-1]+points[i])*twice;
        }
        Centroid=area>1e-6f?moment/(3*area):Vector2.Zero;
    }

    internal int Polygon(Vector2 size,Span<Vector2> result,bool wet,float inset=0)
    {
        var half=size*.5f;
        Span<Vector2> corners=stackalloc Vector2[4] {
            new(-half.X,half.Y), half, new(half.X,-half.Y), -half };
        int n=0;
        var last=corners[3];
        float prev=(Depth(last)-inset)*(wet?1:-1);
        foreach(var point in corners)
        {
            float d=(Depth(point)-inset)*(wet?1:-1);
            if((d>=0)!=(prev>=0))result[n++]=Vector2.Lerp(last,point,prev/(prev-d));
            if(d>=0)result[n++]=point;
            prev=d; last=point;
        }
        return n;
    }
}
