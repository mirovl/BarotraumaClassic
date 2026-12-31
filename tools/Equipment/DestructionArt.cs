using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

internal static class DestructionArt
{
    internal static void Save(string file)
    {
        using var atlas=new Bitmap(320,192,PixelFormat.Format32bppArgb);
        using var g=Graphics.FromImage(atlas);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        using var dark=new SolidBrush(Color.FromArgb(52,56,52));
        using var alloy=new SolidBrush(Color.FromArgb(110,119,112));
        using var ochre=new Pen(Color.FromArgb(177,145,77),3);
        using var seam=new Pen(Color.FromArgb(46,45,43),2);
        // Circular mounting plate, reinforcing ribs, and service cover.
        g.FillEllipse(dark,3,7,88,71);g.FillEllipse(alloy,8,11,78,61);
        g.FillRectangle(dark,16,24,64,36);g.DrawRectangle(Pens.Gray,16,24,64,36);
        for(int x=20;x<72;x+=8)g.DrawLine(Pens.DimGray,x,33,x+3,45);
        foreach(int x in new[]{18,71})foreach(int y in new[]{21,58})g.FillEllipse(Brushes.Silver,x,y,4,4);
        g.DrawLine(ochre,24,54,49,54);
        // Native barrels point up at their authored zero angle.
        g.FillPolygon(dark,new Point[]{new(99,101),new(100,14),new(107,5),new(119,11),new(121,101)});
        g.FillRectangle(alloy,102,17,13,72);g.DrawLine(ochre,104,27,112,23);g.DrawLine(ochre,104,37,112,33);
        g.FillEllipse(dark,97,86,26,26);g.DrawEllipse(Pens.Gray,98,87,24,24);
        var teeth=new PointF[48];
        for(int i=0;i<teeth.Length;i++){
            double a=2*Math.PI*i/teeth.Length;
            float radius=i%2==0?31:26;
            teeth[i]=new(160+radius*(float)Math.Cos(a),32+radius*(float)Math.Sin(a));
        }
        g.FillPolygon(alloy,teeth);g.DrawPolygon(Pens.DarkSlateGray,teeth);
        g.DrawEllipse(Pens.Silver,137,9,46,46);g.FillEllipse(dark,153,25,14,14);
        for(int i=0;i<3;i++){double a=i*Math.PI*2/3;g.DrawArc(seam,144,16,32,32,(int)(a*180/Math.PI),57);}
        using var baseIcon=atlas.Clone(new Rectangle(0,0,96,84),PixelFormat.Format32bppArgb);
        using var wheel=atlas.Clone(new Rectangle(128,0,64,64),PixelFormat.Format32bppArgb);
        g.DrawImage(baseIcon,new Rectangle(197,26,42,37));g.DrawLine(ochre,220,43,246,21);
        g.DrawImage(wheel,new Rectangle(227,0,35,35));
        var rock=new[]{new Point(3,146),new Point(9,129),new Point(33,119),new Point(56,131),new Point(58,148),new Point(35,165),new Point(13,159)};
        for(int ice=0;ice<2;ice++)
        {
            var st=g.Save();g.TranslateTransform(ice*67,0);
            var shades=ice==0?new[]{Color.FromArgb(88,80,68),Color.FromArgb(127,123,105),Color.FromArgb(69,69,62)}:
                new[]{Color.FromArgb(122,167,176),Color.FromArgb(181,213,213),Color.FromArgb(88,126,150)};
            using var front=new SolidBrush(shades[0]);using var upper=new SolidBrush(shades[1]);using var lower=new SolidBrush(shades[2]);
            g.FillPolygon(front,rock);g.FillPolygon(upper,new[]{rock[0],rock[1],rock[2],rock[3],new Point(34,139)});
            g.FillPolygon(lower,new[]{new Point(34,139),rock[3],rock[4],rock[5]});g.DrawPolygon(seam,rock);
            g.DrawLines(Pens.DimGray,new[]{rock[1],new Point(23,136),new Point(20,146)});
            g.Restore(st);
        }
        atlas.Save(file,ImageFormat.Png);
    }
}
