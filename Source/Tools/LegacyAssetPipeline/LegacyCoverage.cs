using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using Pixels=LegacyAssetPipeline.LegacyWallMaterials.Pixels;
namespace LegacyAssetPipeline;

// Regenerate the old silhouette only in memory. Keep the authentic colour pass.
// Nearest colour propagation stops at the cell and connected silhouette boundary.
internal static class LegacyCoverage
{
    internal static readonly HashSet<string> Crops = new(StringComparer.OrdinalIgnoreCase) {
        "Items/Button/button.png",
        "Items/Containers/containers.png",
        "Items/Door/door.png",
        "Items/Door/hatch.png",
        "Items/Electricity/signalcomp.png",
        "Items/Engine/Engines.png",
        "Items/InventoryIconAtlas.png",
        "Items/InventoryIconAtlas2.png",
        "Items/OxygenGenerator/oxygengenerator.png",
        "Items/Pump/Pumps.png",
        "Items/Reactor/reactor.png",
        "Items/Tools/tools.png",
        "Items/Weapons/Turrets.png",
        "Items/Weapons/TurretsAndDepthCharges.png",
        "Items/Weapons/weapons_new.png"
    };
    private static byte[] Alpha(Pixels p)
    {
        byte[] a=new byte[p.Width*p.Height];for(int i=0;i<a.Length;i++){a[i]=p.Data[4*i+3];}return a;
    }
    private static readonly Point[] Steps={new(-1,0),new(1,0),new(0,-1),new(0,1)};
    internal static void Apply(string key, Bitmap bitmap,Bitmap silhouette,TextureQualityCatalog catalog)
    {
            var current=new Pixels(bitmap);
            var original=(byte[])current.Data.Clone();
            var sourceAlpha=Alpha(current);
            var approved=Alpha(new Pixels(silhouette));
            var zones=catalog.BySheet.TryGetValue(key,out var cells)?cells.Select(c=>c.Rect).Distinct().ToArray():Array.Empty<Rectangle>();
            for(int i=0;i<approved.Length;i++)
            {
                if(sourceAlpha[i]==approved[i] || LegacyAtlasInlays.UsesOriginalIconEdge(key, i%current.Width, i/current.Width)){continue;}
                int edge=-1;
                if(sourceAlpha[i]==0 && approved[i]>0)
                {
                    int x=i%current.Width,y=i/current.Width;
                    var bounds=new Rectangle(0,0,current.Width,current.Height);
                    foreach(var z in zones){if(z.Contains(x,y)){bounds=Rectangle.Intersect(bounds,z);}}
                    // Flood only through the connected approved silhouette. Do not fetch colour
                    // across transparent padding or across a neighbouring atlas cell.
                    var queue=new Queue<(int X,int Y)>();var seen=new HashSet<int>{i};queue.Enqueue((x,y));
                    while(queue.Count>0 && edge<0)
                    {
                        var q=queue.Dequeue();
                        foreach(var step in Steps)
                        {
                            int xx=q.X+step.X,yy=q.Y+step.Y,j=yy*current.Width+xx;
                            if(!bounds.Contains(xx,yy)||!seen.Add(j)||approved[j]==0){continue;}
                            if(sourceAlpha[j]>0){edge=j;break;}
                            queue.Enqueue((xx,yy));
                        }
                    }
                }
                if(edge>=0) original.AsSpan(edge*4,3).CopyTo(current.Data.AsSpan(i*4,3));
                current.Data[i*4+3]=approved[i];
            }
            current.Transfer(bitmap,true);
    }
}
