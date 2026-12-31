using System.Drawing;
using System.Drawing.Imaging;

internal static class Coating
{
    public static void Render(params string[] args)
    {
        // Original powder-coated steel and fractures. Coordinates match the two sampling windows
        // used by the Classic instrument builders. These canvases require no input artwork.
        Directory.CreateDirectory("Map");
        Directory.CreateDirectory("Items/Electricity");
        using (var plate = new Bitmap(918,516))
        {
            var grain = new Random(5571);
            for (int y=0;y<169;y++)
            {
                int streak = grain.Next(-3,4);
                for (int x=0;x<191;x++)
                {
                    int m = 66 - y/11 + streak + grain.Next(-4,5);
                    int edge = Math.Min(x,190-x);
                    if(edge<6) m -= (6-edge)*4;
                    if(y<4) m+=16;
                    if(y>162) m-=16;
                    plate.SetPixel(727+x,347+y,Color.FromArgb(Math.Max(0,m-8),m+5,m+8));
                }
            }
            using var g = Graphics.FromImage(plate);
            g.TranslateTransform(727,347);
            using var light = new Pen(Color.FromArgb(147,154,158));
            using var dark = new Pen(Color.FromArgb(21,29,32),2);
            using var scratch = new Pen(Color.FromArgb(75,148,142,121));
            foreach (var y in new[]{11,154})
            {
                g.DrawLine(dark,7,y,183,y);g.DrawLine(light,8,y+2,182,y+2);
            }
            foreach (var x in new[]{12,171})
            foreach (var y in new[]{18,137})
            {
                g.DrawEllipse(light,x,y+1,8,8);
                g.DrawEllipse(dark,x,y,8,8);
                g.DrawLine(dark,x+2,y+5,x+6,y+3);
            }
            for (int i=0;i<76;i++)
            {
                int x=grain.Next(8,177),y=grain.Next(6,158);
                g.DrawLine(scratch,x,y,x+grain.Next(2,9),y-1);
            }
            plate.Save("Map/testroom.png",ImageFormat.Png);
        }
        using var chip = new Bitmap(184,59);
        using(var g = Graphics.FromImage(chip))
        {
            g.TranslateTransform(149,37);
            Point[] path = [new(1,18),new(10,12),new(13,13),new(19,5),new(25,6),new(33,1)];
            using var soot = new Pen(Color.FromArgb(133,40,25,17),5);
            using var rim = new Pen(Color.FromArgb(185,154,116),2);
            using var split = new Pen(Color.FromArgb(13,17,20),2);
            g.DrawLines(soot,path);
            g.TranslateTransform(0,1);g.DrawLines(rim,path);g.TranslateTransform(0,-1);
            g.DrawLines(split,path);g.DrawLines(split,new Point[]{new(13,13),new(18,16),new(19,20)});
        }
        chip.Save("Items/Electricity/junctionbox.png",ImageFormat.Png);
    }
}
