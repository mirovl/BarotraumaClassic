using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

internal static class AtmosphereArt
{
    public static void Render(params string[] args)
    {
        if (args is ["--smoke-layer", var output])
        {
            SmokeLayer.Write(output);
            return;
        }
        
        // Row order matches Content/Atmospherics/Devices.xml. Sample the accepted industrial casing.
        if(args.Length!=2) throw new ArgumentException("AtmosphereArt <Industry.png> <Atmospherics.png>");
        using var steel=new Bitmap(args[0]);
        using var sheet=new Bitmap(320,12*72+24,PixelFormat.Format32bppArgb);
        using var atlas=Graphics.FromImage(sheet);
        string[] marks={"VENT","P-2","SCRUB","MV","EV","T","O2","kPa","TEMP","HEAT","FIRE","AIR"};
        for(int k=0;k<marks.Length;k++){
            bool small=k is 3 or 4 or 5 or 6 or 7 or 8;
            int w=small?58:92,h=small?46:62;
            using var unit=new Bitmap(w,h);
            using var g=Graphics.FromImage(unit);
            void Box(Color c,int x,int y,int width,int height){using var b=new SolidBrush(c);g.FillRectangle(b,x,y,width,height);}
            void Stroke(Color c,float pen,int x,int y,int x2,int y2){using var p=new Pen(c,pen);g.DrawLine(p,x,y,x2,y2);}
            var rim=Color.FromArgb(63,68,64);var brass=Color.FromArgb(157,133,78);
            Box(Color.FromArgb(45,48,47),3,5,w-6,h-9);
            g.DrawImage(steel,new Rectangle(5,6,w-10,h-13),new Rectangle(9,53,24,7),GraphicsUnit.Pixel);
            Box(rim,5,6,w-10,3);Box(rim,5,h-10,w-10,3);
            for(int x=6;x<w-5;x+=w-15)for(int y=8;y<h-5;y+=h-20)g.FillEllipse(Brushes.DimGray,x,y,4,4);
            if(k<=5){
                Box(rim,0,h/2-5,12,10);Box(rim,w-12,h/2-5,12,10);
                Stroke(brass,2,2,h/2-3,10,h/2-3);Stroke(brass,2,w-11,h/2-3,w-2,h/2-3);
            }
            int cx=w/2,cy=h/2-2;
            switch(k){
                case 0:
                    Box(rim,13,12,w-26,h-28);
                    for(int y=15;y<h-19;y+=5)Stroke(Color.DarkGray,2,16,y,w-18,y-1);
                    break;
                case 1:case 3:case 4:
                    g.FillEllipse(Brushes.DarkSlateGray,cx-15,cy-15,30,30);
                    using(var p=new Pen(k==1?Color.SlateGray:Color.IndianRed,4))g.DrawEllipse(p,cx-12,cy-12,24,24);
                    for(int d=0;d<3;d++){double a=d*Math.PI*2/3;Stroke(brass,3,cx,cy,cx+(int)(11*Math.Cos(a)),cy+(int)(11*Math.Sin(a)));}
                    if(k==4) Box(rim,6,6,11,10);
                    break;
                case 2:case 10:
                    for(int n=0;n<3;n++){int x=12+n*22;Box(rim,x,12,18,32);Box(k==2?Color.DarkOliveGreen:Color.Brown,x+2,15,14,24);
                        Stroke(Color.DarkGray,2,x+1,20,x+16,20);Stroke(Color.DimGray,2,x+1,35,x+16,35);}
                    break;
                case 5:Stroke(Color.DarkSlateGray,9,7,cy,w-7,cy);Stroke(Color.DarkSlateGray,9,cx,cy,cx,h-7);break;
                case 9:
                    Box(rim,12,12,69,32);
                    for(int x=18;x<78;x+=8)Stroke(Color.Sienna,3,x,15,x-3,39);
                    break;
                case 11:
                    Box(Color.FromArgb(30,40,38),12,12,57,32);
                    for(int y=17;y<39;y+=6)Stroke(Color.CadetBlue,1,16,y,51+y%9,y);
                    for(int y=14;y<38;y+=8)Box(brass,74,y,5,4);
                    break;
                default:
                    g.FillEllipse(Brushes.DarkSlateGray,cx-13,cy-13,26,26);
                    g.FillEllipse(Brushes.DarkKhaki,cx-10,cy-10,20,20);
                    Stroke(Color.FromArgb(60,40,32),2,cx,cy,cx+5,cy-6);break;
            }
            using var font=new Font(FontFamily.GenericMonospace,7,FontStyle.Bold,GraphicsUnit.Pixel);
            g.DrawString(marks[k],font,Brushes.Black,12,h-16);
            atlas.DrawImageUnscaled(unit,0,k*72);
            using var broken=new Bitmap(unit);
            using(var damaged=Graphics.FromImage(broken)){
                damaged.DrawLines(Pens.Black,new Point[]{new(cx-13,12),new(cx-5,cy),new(cx-8,cy+3),new(cx+4,h-11)});
                using var stain=new SolidBrush(Color.FromArgb(95,49,32,19));damaged.FillEllipse(stain,cx-8,cy-7,22,17);
            }
            atlas.DrawImageUnscaled(broken,96,k*72);
            float zoom=Math.Min(49f/w,49f/h);
            atlas.DrawImage(unit,new Rectangle(192+(int)((56-w*zoom)/2),k*72+(int)((56-h*zoom)/2),(int)(w*zoom),(int)(h*zoom)));
        }
        // The 16px repeating pipe sleeve and separate status lens have no shared atlas borders.
        int row=12*72;
        atlas.FillRectangle(Brushes.DarkSlateGray,2,row+4,16,10);atlas.FillRectangle(Brushes.CadetBlue,2,row+6,16,4);
        atlas.FillRectangle(Brushes.DarkGoldenrod,4,row+4,3,10);atlas.FillRectangle(Brushes.LightGray,4,row+5,3,2);
        atlas.FillEllipse(Brushes.LightGreen,36,row+4,6,6);
        atlas.DrawEllipse(Pens.DarkGreen,36,row+4,6,6);
        using(var coil=new Pen(Color.CadetBlue,4))for(int n=0;n<3;n++)atlas.DrawEllipse(coil,62+n*3,row+3,23,14);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(args[1]))!);
        sheet.Save(args[1],ImageFormat.Png);
    }
}
