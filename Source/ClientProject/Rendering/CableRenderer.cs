using Barotrauma;
using FarseerPhysics;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace BarotraumaLegacyRestoration.PhysicsFoundation.Ropes;

// Draw in the existing world batch, before lighting. No texture ownership,
// extra render target, or physics updates from the renderer.
[HarmonyPatch(typeof(Submarine),nameof(Submarine.DrawFront))]
internal static class CableRenderer
{
    private static Vector2 Screen(Vector2 sim)
    {
        var p=ConvertUnits.ToDisplayUnits(sim);
        return new(p.X,-p.Y);
    }
    private static void Postfix(SpriteBatch __0,bool __1)
    {
        if(!__1)Draw(__0);
    }
    internal static void Draw(SpriteBatch __0)
    {
        if (!RopeWorld.Active) return;
        ClassicDivingGear.DrawBags(__0);
        for (int k=0;k<RopeWorld.Lines.Count;k++)
        {
            var c=RopeWorld.Lines[k];
            var rope=c.Shape;
            var fibre=c.Gear?.Kind switch {
                ClassicDivingGear.Tow=>new Color(168,155,102),
                ClassicDivingGear.Hose=>new Color(98,171,181),
                ClassicDivingGear.Utility=>new Color(183,109,66),
                _=>new Color(209,171,95)
            };
            var shade=Color.Lerp(fibre,new Color(255,87,46),
                MathHelper.Clamp(rope.Tension/(c.Gear?.Spec.Strength??1500),0,1));
            int width=c.Gear?.Kind switch { ClassicDivingGear.Tow=>7,ClassicDivingGear.Utility=>5,ClassicDivingGear.Hose=>4,_=>2 };
            bool towing=c.Gear?.Kind==ClassicDivingGear.Tow;
            Vector2 a=Screen(rope[0]);
            c.Gear?.Winder?.DrawDrum(__0,a,shade);
            for (int i=1;i<=rope.Segments;i++)
            {
                Vector2 b=Screen(rope[i]);
                if (Vector2.DistanceSquared(a,b)>.01f)
                {
                    GUI.DrawLine(__0,a,b,new Color(28,31,27),towing?.006f:.052f,width+3);
                    GUI.DrawLine(__0,a,b,shade,towing?.0055f:.051f,width);
                    if (i%3==0 || i==1 || i==rope.Segments) GUI.DrawLine(__0,a,Vector2.Lerp(a,b,.12f),new Color(116,109,87),towing?.005f:.050f,width+2);
                }
                a=b;
            }
        }
    }
}