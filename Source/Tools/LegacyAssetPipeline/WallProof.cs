using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;

namespace LegacyAssetPipeline;

internal static class WallProof
{
    internal static void Run(string legacy, string modern, string restored, string oldMod, string evidence)
    {
        Directory.CreateDirectory(evidence);
        string previous=Path.Combine(oldMod,"Content","Legacy");
        var plan=LegacyWallMaterials.Plan(legacy,modern);
        var inventory=new List<object>();
        foreach (var group in plan.GroupBy(m=>m.Slot.Atlas))
        {
            var stock=LegacyWallMaterials.Pixels.Read(Path.Combine(modern,group.Key));
            var current=LegacyWallMaterials.Pixels.Read(Path.Combine(restored,LegacyWallMaterials.Target(group.Key)));
            var prior=LegacyWallMaterials.Pixels.Read(group.Key==LegacyWallMaterials.HistoricSheet
                ? Path.Combine(modern,group.Key) : Path.Combine(previous,LegacyWallMaterials.Target(group.Key)));
            if (current.Width!=stock.Width || current.Height!=stock.Height || prior.Width!=stock.Width || prior.Height!=stock.Height)
            { throw new InvalidDataException(group.Key+" size"); }
            var owned=new bool[stock.Width*stock.Height];
            foreach (var m in group)
            {
                var r=m.Slot.Rect;
                int changed=0,opaque=0;
                var real=Rectangle.Intersect(r,new Rectangle(0,0,stock.Width,stock.Height));
                for (int y=real.Y;y<real.Bottom;y++)
                for (int x=real.X;x<real.Right;x++)
                {
                    int i=stock.At(x,y);
                    owned[i/4]=true;
                    if (current.Data[i+3]!=stock.Data[i+3]) { throw new InvalidDataException(group.Key+" alpha"); }
                    if (current.Data[i+3]==0) { continue; }
                    opaque++;
                    if (!prior.Data.AsSpan(i,4).SequenceEqual(current.Data.AsSpan(i,4))) { changed++; }
                }
                double? Edge(LegacyWallMaterials.Pixels texture,bool horizontal)
                {
                    long distance=0; int pairs=0;
                    for (int q=0;q<(horizontal?real.Height:real.Width);q++)
                    {
                        int a=horizontal?texture.At(real.Left,real.Top+q):texture.At(real.Left+q,real.Top);
                        int b=horizontal?texture.At(real.Right-1,real.Top+q):texture.At(real.Left+q,real.Bottom-1);
                        if (texture.Data[a+3]<224 || texture.Data[b+3]<224) { continue; }
                        for (int c=0;c<3;c++) { distance+=Math.Abs(texture.Data[a+c]-texture.Data[b+c]); }
                        pairs++;
                    }
                    return pairs==0?null:Math.Round(distance/(pairs*3.0),2);
                }
                inventory.Add(new {m.Slot.Id,m.Slot.Layer,m.Slot.Atlas, Rect=new[]{r.X,r.Y,r.Width,r.Height},
                    donor=m.Donor.Id, source=m.Donor.Atlas, donorRect=new[]{m.Donor.Rect.X,m.Donor.Rect.Y,m.Donor.Rect.Width,m.Donor.Rect.Height},
                    m.Exact,m.Wreck,m.Panel,m.Slot.TileX,m.Slot.TileY,coveredPixels=opaque,changedPixels=changed,
                    seamX=Edge(current,true), seamY=Edge(current,false), priorSeamX=Edge(prior,true), priorSeamY=Edge(prior,false)});
            }
            for (int pixel=0;pixel<owned.Length;pixel++)
            {
                int i=pixel*4;
                if (!owned[pixel] && !current.Data.AsSpan(i,4).SequenceEqual(prior.Data.AsSpan(i,4)))
                { throw new InvalidDataException(group.Key+" outside selected rectangles at "+pixel); }
            }
        }
        File.WriteAllText(Path.Combine(evidence,"wall-slots.json"),JsonSerializer.Serialize(inventory,new JsonSerializerOptions{WriteIndented=true}));
        var oldManifest=XDocument.Load(Path.Combine(previous,"sprite_manifest.xml"));
        var oldBindings=oldManifest.Descendants("Structure").ToDictionary(e=>(string)e.Attribute("id")!,StringComparer.OrdinalIgnoreCase);
        void Plate(string file, (string Label,string Id,string Layer)[] picks)
        {
            using var sheet=new Bitmap(920,52+118*picks.Length);
            using var g=Graphics.FromImage(sheet);
            g.Clear(Color.FromArgb(27,31,34));
            g.InterpolationMode=InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode=PixelOffsetMode.Half;
            using var font=new Font("Segoe UI",10);
            string[] headings={"Original Legacy donor","Previous Classic source","Restored stock crop","Repeated + flipped"};
            for (int c=0;c<4;c++) { g.DrawString(headings[c],font,Brushes.White,c*230+5,7); }
            for (int row=0;row<picks.Length;row++)
            {
                var p=picks[row];
                var m=plan.First(m=>m.Slot.Id==p.Id && m.Slot.Layer==p.Layer);
                var r=m.Slot.Rect;
                int y=36+row*118;
                g.DrawString(p.Label+"   /   "+p.Id+"   /   "+p.Layer,font,Brushes.Gainsboro,4,y);
                int top=y+23;
                using var original=new Bitmap(Path.Combine(legacy,m.Donor.Atlas));
                string before=m.Slot.Atlas==LegacyWallMaterials.HistoricSheet ? Path.Combine(modern,m.Slot.Atlas)
                    : Path.Combine(previous,LegacyWallMaterials.Target(m.Slot.Atlas));
                Rectangle prevRect=r;
                if (oldBindings.TryGetValue(p.Id,out var binding))
                {
                    before=Path.Combine(previous,(string)binding.Attribute("texture")!);
                    int[] v=((string)binding.Attribute("sourcerect")!).Split(',').Select(int.Parse).ToArray();
                    prevRect=new Rectangle(v[0],v[1],v[2],v[3]);
                }
                using var prior=new Bitmap(before);
                using var next=new Bitmap(Path.Combine(restored,LegacyWallMaterials.Target(m.Slot.Atlas)));
                void Draw(int col,Bitmap image,Rectangle rect,bool repeat=false)
                {
                    var box=new Rectangle(col*230+4,top,221,84);
                    using var hatch=new HatchBrush(HatchStyle.LargeCheckerBoard,Color.FromArgb(59,67,70),Color.FromArgb(46,52,55));
                    g.FillRectangle(hatch,box);
                    double scale=Math.Min((double)box.Width/(repeat ? 2*rect.Width : rect.Width),(double)box.Height/rect.Height);
                    int w=Math.Max(1,(int)Math.Round(rect.Width*scale)), h=Math.Max(1,(int)Math.Round(rect.Height*scale));
                    var dst=new Rectangle(box.X+(box.Width-w*(repeat?2:1))/2,box.Y+(box.Height-h)/2,w,h);
                    g.DrawImage(image,dst,rect,GraphicsUnit.Pixel);
                    if (repeat)
                    {
                        using var tile=image.Clone(rect,PixelFormat.Format32bppArgb);
                        tile.RotateFlip(RotateFlipType.RotateNoneFlipX);
                        dst.Offset(w,0);
                        g.DrawImage(tile,dst,new Rectangle(0,0,tile.Width,tile.Height),GraphicsUnit.Pixel);
                    }
                }
                Draw(0,original,m.Donor.Rect); Draw(1,prior,prevRect); Draw(2,next,r); Draw(3,next,r,true);
            }
            sheet.Save(Path.Combine(evidence,file),ImageFormat.Png);
        }
        Plate("rooms.png",new[]{("Vellamo","bgpanels","sprite"),("Aegir Mark III","slopeforward","sprite"),
            ("Dugong","ff_wall_c1","sprite"),("Humpback","ff_wall_d2","sprite"),
            ("AdminModule_01L","opbg_generic2","sprite"),("Abandoned hall","opbg_generic5","sprite")});
        Plate("frames.png",new[]{("Vellamo / Aegir","topwindow","backgroundsprite"),("Dugong","ff_x_wall","sprite"),
            ("Humpback","shella0deg","sprite"),("Hull inner layer","shella0deg","backgroundsprite"),
            ("Shuttle frame","sshella01","sprite"),("Wreck breach","shella0degwrecked","sprite")});
        string ambientFile=Path.Combine(evidence,"ambient.json");
        if (File.Exists(ambientFile)) { DetailPlate(plan,restored,evidence,ambientFile); }
        Console.WriteLine($"{plan.Count} XML layers, {plan.Select(m=>m.Slot.Atlas).Distinct().Count()} verified sheets; evidence written to {evidence}.");
    }
    // Native-size texels across a repeat boundary. Ambient columns isolate only the measured
    // hull tone; the game also composites point lights, water and damage in separate passes.
    private static void DetailPlate(List<LegacyWallMaterials.Material> plan,string restored,string evidence,string ambientFile)
    {
        var tones=JsonSerializer.Deserialize<Dictionary<string,int[]>>(File.ReadAllText(ambientFile))!;
        var rows=new[]{("ff_wall_d2","sprite"),("opbg_generic2","sprite"),("bgpanelswindow","sprite"),
            ("topwindow","backgroundsprite"),("shella0degwrecked","sprite")};
        const int width=208, height=86;
        using var image=new Bitmap(4*(width+4),rows.Length*(height+27)+52);
        using var g=Graphics.FromImage(image);
        using var font=new Font("Segoe UI",10);
        g.Clear(Color.FromArgb(27,31,34));
        var headings=new[]{"Repeat at centre / 1:1","Mirrored neighbour","Hull ambient / white","Hull ambient / emergency"};
        for (int c=0;c<4;c++) { g.DrawString(headings[c],font,Brushes.White,c*(width+4)+2,4); }
        for (int row=0;row<rows.Length;row++)
        {
            var (id,layer)=rows[row];
            var m=plan.First(m=>m.Slot.Id==id && m.Slot.Layer==layer);
            var pixels=LegacyWallMaterials.Pixels.Read(Path.Combine(restored,LegacyWallMaterials.Target(m.Slot.Atlas)));
            var r=Rectangle.Intersect(m.Slot.Rect,new Rectangle(0,0,pixels.Width,pixels.Height));
            int top=26+row*(height+27);
            g.DrawString(id+" / "+layer,font,Brushes.Gainsboro,2,top);
            for (int col=0;col<4;col++)
            {
                using var inset=new Bitmap(width,height,PixelFormat.Format32bppArgb);
                var tile=new LegacyWallMaterials.Pixels(inset);
                for (int y=0;y<height;y++)
                for (int x=0;x<width;x++)
                {
                    int u=((x-width/2)%r.Width+r.Width)%r.Width;
                    if (col==1 && x>=width/2) { u=r.Width-1-u; }
                    int v=(y+Math.Max(0,(r.Height-height)/2))%r.Height;
                    int src=pixels.At(r.X+u,r.Y+v), dst=tile.At(x,y);
                    int a=pixels.Data[src+3];
                    int checker=((x/8+y/8)%2==0)?48:64;
                    for (int c=0;c<3;c++)
                    {
                        int channel=pixels.Data[src+c];
                        if (col>=2) { channel=channel*tones[col==2?"white":"emergency"][2-c]/255; }
                        tile.Data[dst+c]=(byte)((a*channel+(255-a)*checker)/255);
                    }
                    tile.Data[dst+3]=255;
                }
                tile.Transfer(inset,true);
                g.DrawImageUnscaled(inset,col*(width+4)+2,top+21);
            }
        }
        g.DrawString("Stock crop and alpha. Ambient-only multiplication; point lights, water and the wall damage shader require a client frame.",
            font,Brushes.Gainsboro,2,image.Height-23);
        image.Save(Path.Combine(evidence,"joints-lighting.png"),ImageFormat.Png);
    }

}
