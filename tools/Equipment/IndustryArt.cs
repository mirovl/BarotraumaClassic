using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

internal static class IndustryArt
{
    public static void Render(params string[] args)
    {
        // Rebuild with the original testroom atlas and the destination PNG as arguments.
        if (args.Length == 2 && args[0] == "--destruction") { DestructionArt.Save(args[1]); return; }
        if (args.Length != 2) throw new ArgumentException("IndustryArt <testroom.png> <Industry.png>");
        using var steel = new Bitmap(args[0]);
        using var sheet = new Bitmap(384,288,PixelFormat.Format32bppArgb);
        using var atlas = Graphics.FromImage(sheet);
        for (int row=0; row<2; row++)
        {
            int w=row==0?118:108, h=row==0?76:90;
            using var face=new Bitmap(w,h);
            using var g=Graphics.FromImage(face);
            g.SmoothingMode=SmoothingMode.AntiAlias;
            void Fill(string c,int x,int y,int width,int height) {using var b=new SolidBrush(ColorTranslator.FromHtml(c));g.FillRectangle(b,x,y,width,height);}
            void Line(string c,float thick,int x,int y,int u,int v) {using var p=new Pen(ColorTranslator.FromHtml(c),thick);g.DrawLine(p,x,y,u,v);}
            void Panel(int x,int y,int width,int height) {
                Fill("#232825",x-2,y-2,width+4,height+4);
                g.DrawImage(steel,new Rectangle(x,y,width,height),new Rectangle(727,347,191,169),GraphicsUnit.Pixel);
                Line("#9c9b86",1,x,y,x+width-1,y);
                for(int i=0;i<2;i++) for(int j=0;j<2;j++) {
                    int u=x+3+i*(width-8),v=y+3+j*(height-8);
                    g.FillEllipse(Brushes.DimGray,u-2,v-2,5,5); Line("#272725",1,u-1,v+2,u+2,v-1);
                }
            }
            if(row==0) {
                Panel(4,51,108,19); Panel(10,32,89,20);Panel(26,12,65,21);
                Fill("#272c27",14,18,22,22);
                for(int y=19;y<=37;y+=4) Line("#737668",2,14,y,34,y);
                Panel(80,26,32,16);
                for(int i=0;i<4;i++) Line("#b89b58",3,6+7*i,56,11+7*i,63);
                g.FillEllipse(Brushes.Black,36,14,42,42);g.FillEllipse(Brushes.DimGray,39,17,36,36);
                Fill("#7e5031",93,51,10,5);
            } else {
                Panel(5,32,98,51);Panel(15,9,80,23);
                Fill("#292d26",22,13,64,13);
                for(int i=0;i<9;i++) Line("#939084",2,23+i*7,14,28+i*7,23);
                Panel(11,40,44,32); Fill("#303a32",15,44,35,12);
                Line("#7d9a83",2,19,51,43,48);
                for(int i=0;i<4;i++) Line("#302e27",2,61,44+i*5,93,44+i*5);
                Fill("#926740",16,62,7,5);Fill("#3c6154",27,62,7,5);
                Fill("#343630",13,83,16,6); Fill("#343630",80,83,15,6);
            }
            atlas.DrawImageUnscaled(face,0,row*96);
            Line("#352d23",2,34,32,43,41);Line("#352d23",2,43,41,38,53);Line("#685647",1,43,41,52,39);
            atlas.DrawImageUnscaled(face,128,row*96);
            atlas.InterpolationMode=InterpolationMode.HighQualityBicubic;
            float scale=Math.Min(52f/w,52f/h);
            atlas.DrawImage(sheet,new Rectangle(256+(int)(56-w*scale)/2,row*96+(int)(56-h*scale)/2,(int)(w*scale),(int)(h*scale)),new Rectangle(0,row*96,w,h),GraphicsUnit.Pixel);
        }
        using (var wheel=new Bitmap(48,48)) {
         using var g=Graphics.FromImage(wheel);g.SmoothingMode=SmoothingMode.AntiAlias;g.TranslateTransform(24,24);
         for(int j=0;j<8;j++){g.RotateTransform(45);g.FillPolygon(Brushes.DarkKhaki,new Point[]{new(-3,-13),new(-2,-22),new(4,-18),new(6,-12)});}
         g.FillEllipse(Brushes.DarkSlateGray,-16,-16,32,32);g.DrawEllipse(Pens.Gray,-12,-12,24,24);
         g.FillEllipse(Brushes.DimGray,-6,-6,12,12);atlas.DrawImageUnscaled(wheel,320,0);
         atlas.DrawImage(wheel,new Rectangle(271,16,21,21));
        }
        for (int k=0;k<2;k++){
         using var core=new Bitmap(60,54);using var g=Graphics.FromImage(core);
         Point[] edge={new(2,31),new(12,13),new(31,4),new(48,9),new(58,28),new(44,45),new(26,51),new(8,44)};
         using var clip=new GraphicsPath();clip.AddPolygon(edge);g.SetClip(clip);
         g.DrawImage(steel,new Rectangle(0,0,60,54),new Rectangle(768,392,73,55),GraphicsUnit.Pixel);
         using var vein=new Pen(k==0?Color.FromArgb(146,82,59):Color.FromArgb(83,141,124),4);
         for(int x=0;x<55;x+=14)g.DrawLines(vein,new Point[]{new(x,53),new(x+6,30),new(x+2,21),new(x+18,0)});
         g.ResetClip();g.DrawPolygon(Pens.DarkSlateGray,edge);atlas.DrawImageUnscaled(core,k*64,198);
        }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(args[1]))!);
        sheet.Save(args[1],ImageFormat.Png);
    }
}
