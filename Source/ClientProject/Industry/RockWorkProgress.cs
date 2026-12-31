using System;
using System.Collections.Generic;
using System.Linq;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace BarotraumaLegacyRestoration.Industry;

// A cutter footprint is one cell. Both industrial heads share the same four subcells.
internal static class RockWorkProgress
{
    private const int Size=48, Capacity=2048;
    private readonly record struct Work(float Fraction,double LastUsed);
    private static readonly Dictionary<Point,Work> cells=new();
    private static readonly Dictionary<RockBox,object> bars=new();
    private static Character? viewer;
    internal static float Add(RockBox box,float increment,Vector2 contact)
    {
        float total=0;int count=0;
        for(int x=(int)box.Left;x<box.Right;x+=Size)
        for(int y=(int)box.Bottom;y<box.Top;y+=Size)
        {
            var key=new Point(x,y);
            if(TerrainExcavation.Excavated(new RockBox(x,y,x+Size,y+Size)))continue;
            if(!cells.TryGetValue(key,out var old) && cells.Count>=Capacity)
                cells.Remove(cells.MinBy(k=>k.Value.LastUsed).Key);
            float value=Math.Clamp(old.Fraction+increment,0f,1f);
            cells[key]=new(value,Timing.TotalTime);
            total+=value;count++;
        }
        float fraction=count==0?1:total/count;
        var actor=Character.Controlled;
        if(viewer!=actor){ClearBars();viewer=actor;}
        // The periscope can change ViewTarget between the signal tick and the HUD draw.
        // Screen projection at draw time also handles a remote camera or a moving submarine.
        if(actor!=null)
        {
            if(!bars.TryGetValue(box,out var token)){token=new object();bars.Add(box,token);}
            // Native world HUD, anchored to the terrain while the operator's submarine moves.
            if(!actor.HUDProgressBars.ContainsKey(token))
                actor.HUDProgressBars[token]=new HUDProgressBar(contact,"classicindustry.rockwork");
            actor.UpdateHUDProgressBar(token,contact+new Vector2(0,22),fraction,GUIStyle.Red,GUIStyle.Green,"classicindustry.rockwork");
        }
        return fraction;
    }
    internal static void Completed(RockBox box)
    {
        for(int x=(int)box.Left;x<box.Right;x+=Size)
        for(int y=(int)box.Bottom;y<box.Top;y+=Size)cells.Remove(new Point(x,y));
        foreach(var key in bars.Keys.Where(key=>box.Overlaps(key)).ToArray())RemoveBar(key);
    }
    internal static void PruneBars()
    {
        if(bars.Count==0)return;
        if(viewer!=Character.Controlled){ClearBars();return;}
        foreach(var pair in bars)
            if(viewer==null || !viewer.HUDProgressBars.ContainsKey(pair.Value)){bars.Remove(pair.Key);break;}
    }
    private static void RemoveBar(RockBox box)
    {
        if(bars.Remove(box,out var token))viewer?.HUDProgressBars.Remove(token);
    }
    private static void ClearBars()
    {
        if(viewer!=null)foreach(var token in bars.Values)viewer.HUDProgressBars.Remove(token);
        bars.Clear();viewer=null;
    }
    internal static void Reset(){ClearBars();cells.Clear();}
}
