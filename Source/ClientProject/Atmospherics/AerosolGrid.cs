using System;
using Microsoft.Xna.Framework;

namespace BarotraumaLegacyRestoration.Atmospherics;

// Finite volume tracer model derived from the 1.5.0 Medium experiment.
// The authoritative inventory is reconciled at the boundary, never written back by this grid.
internal sealed class AerosolGrid
{
    internal readonly int Width, Height;
    internal readonly Vector2 Cell;
    internal readonly float[] Soot, Heat, Vapor;
    internal readonly Vector2[] Velocity;
    private readonly Vector2[] jets;
    private readonly float[] delta;
    private readonly bool[] dry;
    private int openCells;
    internal int Index(Vector2 p) => Math.Clamp((int)(p.X/Cell.X),0,Width-1)
        + Width*Math.Clamp((int)(p.Y/Cell.Y),0,Height-1);
    internal Vector2 Point(int i) => new((i%Width+.5f)*Cell.X,(i/Width+.5f)*Cell.Y);
    internal AerosolGrid(Vector2 size)
    {
        Width=Math.Clamp((int)Math.Ceiling(size.X/24),4,42);
        Height=Math.Clamp((int)Math.Ceiling(size.Y/24),4,24);
        Cell=new(size.X/Width,size.Y/Height);
        int n=Width*Height;
        Soot=new float[n];Heat=new float[n];Vapor=new float[n];delta=new float[n];
        jets=new Vector2[n];Velocity=new Vector2[n];dry=new bool[n];
        Array.Fill(dry,true);openCells=n;
    }

    private int NearestDry(int start)
    {
        if(dry[start] || openCells==0)return start;
        int target=start;
        float best=float.MaxValue;
        for(int i=0;i<dry.Length;i++)
        {
            if(!dry[i])continue;
            float d=Vector2.DistanceSquared(Point(i),Point(start));
            if(d<best){best=d;target=i;}
        }
        return target;
    }
    internal void Water(Vector2 up,float level)
    {
        openCells=0;
        for(int i=0;i<dry.Length;i++)
        {
            dry[i]=Vector2.Dot(Point(i),up)>level;
            if(dry[i])openCells++;
        }
        // A compressed pocket has an inventory even if no cell centre is dry.
        if(openCells==0)return;
        for(int i=0;i<dry.Length;i++)
        {
            if(dry[i] || Soot[i]+Heat[i]+Vapor[i]<=0)continue;
            int k=NearestDry(i);
            Soot[k]+=Soot[i]; Heat[k]+=Heat[i]; Vapor[k]+=Vapor[i];
            Soot[i]=Heat[i]=Vapor[i]=0;
        }
    }
    internal void Add(Vector2 p,float mass,float heat,float steam)
    {
        int i=NearestDry(Index(p));
        Soot[i]+=Math.Max(0,mass);
        Heat[i]=Math.Min(350,Heat[i]+heat);
        Vapor[i]=Math.Min(1e4f,Vapor[i]+steam);
    }
    internal bool Mobile(Vector2 p)=>Vapor[Index(p)]+Heat[Index(p)]>.01f;
    internal bool IsDry(int i)=>dry[i];
    internal void Connect(Vector2 p,AerosolGrid other,Vector2 q,float fraction)
    {
        int i=Index(p),j=other.Index(q);
        if(!dry[i] || !other.dry[j])return;
        float f=Math.Clamp(fraction,0,.25f);
        float heat=(Heat[i]-other.Heat[j])*f,steam=(Vapor[i]-other.Vapor[j])*f;
        Heat[i]-=heat;other.Heat[j]+=heat;
        Vapor[i]-=steam;other.Vapor[j]+=steam;
    }
    internal void Wind(Vector2 p,Vector2 velocity)
    {
        for(int i=0;i<jets.Length;i++)
            jets[i]+=velocity/(1+Vector2.DistanceSquared(p,Point(i))/5200);
    }
    internal void Reconcile(float total,Vector2 source)
    {
        if(!float.IsFinite(total) || total<=0){Array.Clear(Soot);return;}
        double current=0;
        foreach(float m in Soot)current+=m;
        if(total>current){Add(source,total-(float)current,0,0);return;}
        float ratio=(float)(total/current);
        for(int i=0;i<Soot.Length;i++)Soot[i]*=ratio;
    }
    internal void Step(Vector2 up)
    {
        // Four 62.5 ms steps per Atmospherics tick. Limit the sum of outgoing face fractions.
        for(int sub=0;sub<4;sub++)
        {
            for(int i=0;i<Velocity.Length;i++)
            {
                var v=jets[i]+up*(5+Math.Min(92,Heat[i]*2+Vapor[i]*.35f));
                Velocity[i]=v/Math.Max(1,v.Length()/110);
                jets[i]*=.85f;
            }
            Move(Soot,1);
            Move(Heat,.991f);
            Move(Vapor,.977f); // condensation, optical tracer only
        }
    }
    private void Move(float[] q,float retain)
    {
        Array.Clear(delta);
        for(int i=0;i<dry.Length;i++)
        {
            if(!dry[i])continue;
            if(i%Width+1<Width && dry[i+1])
                Face(i,i+1,(Velocity[i].X+Velocity[i+1].X)*.03125f/Cell.X,q);
            if(i+Width<dry.Length && dry[i+Width])
                Face(i,i+Width,(Velocity[i].Y+Velocity[i+Width].Y)*.03125f/Cell.Y,q);
        }
        for(int i=0;i<q.Length;i++)q[i]=Math.Max(0,(q[i]+delta[i])*retain);
    }
    private void Face(int a,int b,float amount,float[] q)
    {
        float c=Math.Clamp(amount,-.17f,.17f);
        // A hot rising plume cannot park the entire room inventory in one ceiling cell.
        // Back pressure slows advection into a dense cell. Diffusion can still spread it
        // sideways and down. Both cells use exactly the same signed face flux.
        if(ReferenceEquals(q,Soot))
        {
            float receiving=c>0?q[b]:q[a];
            float loading=receiving/(.018f*Cell.X*Cell.Y);
            c/=1+loading*loading;
        }
        float flux=c*(c>0?q[a]:q[b])+.065f*(q[a]-q[b]);
        delta[a]-=flux; delta[b]+=flux;
    }
}
