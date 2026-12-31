using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

internal static class EngineeringArt
{
    public static void Render(params string[] args)
    {
        // Render authored faces and damage states from the original Legacy panel materials.
        if(args.Length!=2)throw new ArgumentException("EngineeringArt <Legacy Content> <output PNG>");
        using var metal=new Bitmap(Path.Combine(args[0],"Map/testroom.png"));
        using var damage=new Bitmap(Path.Combine(args[0],"Items/Electricity/junctionbox.png"));
        using var atlas=new Bitmap(384,576,PixelFormat.Format32bppArgb);
        var sizes=new Size[]{new(124,92),new(60,49),new(53,42),new(53,42),new(70,43),new(115,81)};
        for(int n=0;n<sizes.Length;n++){
         int w=sizes[n].Width,h=sizes[n].Height;
         for(int state=0;state<3;state++){
         using var face=new Bitmap(w,h,PixelFormat.Format32bppArgb);
         using var g=Graphics.FromImage(face);g.SmoothingMode=SmoothingMode.AntiAlias;
         using var pen=new Pen(Color.FromArgb(38,42,37),2);
         void Box(Color c,int x,int y,int width,int height){using var b=new SolidBrush(c);g.FillRectangle(b,x,y,width,height);}
         void Line(Color c,int x,int y,int x2,int y2){using var p=new Pen(c);g.DrawLine(p,x,y,x2,y2);}
         void Sheet(Rectangle target){g.DrawImage(metal,target,new Rectangle(727,347,191,169),GraphicsUnit.Pixel);g.DrawRectangle(pen,target);}
         void Screw(int x,int y){g.FillEllipse(Brushes.DimGray,x-2,y-2,4,4);Line(Color.FromArgb(36,38,33),x-1,y+1,x+1,y-1);}
         void Tube(int x,int y,int width,int height){Box(Color.FromArgb(33,34,32),x-4,y-4,width+8,height+8);Box(Color.FromArgb(74,76,62),x-2,y-2,width+4,height+4);Box(Color.FromArgb(25,41,38),x,y,width,height);
         for(int j=2;j<height-2;j+=3)Line(Color.FromArgb(39,58,50),x+2,y+j,x+width-3,y+j);
         Line(Color.FromArgb(76,92,77),x+3,y+1,x+width-6,y+1);}
         int right=w-1,bottom=h-1;
         if(n==4){Sheet(new(2,27,17,13));Box(Color.FromArgb(59,60,54),13,23,26,8);Sheet(new(18,3,44,23));Box(Color.FromArgb(33,38,34),60,7,9,16);g.FillEllipse(Brushes.DarkSlateGray,59,9,9,12);Line(Color.CadetBlue,64,11,65,16);Screw(7,33);}
         else{
         Sheet(new(2,3,w-5,h-6));Line(Color.FromArgb(172,174,153),5,5,right-5,5);
         if(n==0||n==5){
         Tube(12,13,w-42,n==0?47:54);
         for(int j=17;j<h-19;j+=8){Box(Color.FromArgb(36,40,36),w-24,j,11,3);Line(Color.FromArgb(146,139,112),w-24,j+3,w-13,j+3);}
         if(n==0){Box(Color.FromArgb(56,58,51),9,67,w-19,16);for(int r=0;r<3;r++)for(int k=0;k<14;k++)Box(Color.FromArgb(113-r*9,111-r*9,94-r*9),14+k*7+r,69+r*4,5,3);
         for(int y=19;y<46;y+=6)Line(Color.FromArgb(92,132,97),17,y,28+(y*7)%39,y);}
         }else{
         Box(Color.FromArgb(56,56,48),9,10,w-17,h-21);
         if(n==1){Box(Color.FromArgb(34,43,38),16,15,22,12);for(int k=0;k<4;k++)Line(Color.DarkSeaGreen,19+k*4,19,19+k*4,23);}
         else{int from=n==2?13:w-14,to=n==2?w-14:13;for(int j=0;j<3;j++){Line(Color.DarkKhaki,from,15+j*5,(from+to)/2,15+j*5);Line(Color.DarkKhaki,(from+to)/2,15+j*5,to,20);}}
         for(int i=10;i<w-9;i+=7){Box(Color.FromArgb(49,44,37),i,h-10,4,6);Line(Color.Khaki,i+1,h-8,i+3,h-8);}}
         Screw(6,7);Screw(w-7,h-8);Box(Color.FromArgb(152,115,66),w-19,h-13,6,3);
         }
         if(state==1){using var clip=new Region(new Rectangle(4,4,w-9,h-9));g.Clip=clip;
         g.DrawImage(damage,new Rectangle(w/4,h/3,w/4,h/4),new Rectangle(149,37,35,22),GraphicsUnit.Pixel);
         if(n==0||n==5){Line(Color.Black,20,19,32,31);Line(Color.Black,32,31,28,44);Line(Color.Silver,32,30,44,25);}
         g.ResetClip(); // Preserve the silhouette of the intact sprite, including the camera bracket cutout.
         }
         g.Flush();
         if(state==1){for(int y=0;y<h;y++)for(int x=0;x<w;x++){var c=face.GetPixel(x,y);var alpha=atlas.GetPixel(x,n*96+y).A;if(c.A!=alpha)face.SetPixel(x,y,Color.FromArgb(alpha,c.R,c.G,c.B));}}
         using var sheet=Graphics.FromImage(atlas);
         if(state==2){float ratio=Math.Min(52f/w,52f/h);var width=(int)(w*ratio);var height=(int)(h*ratio);sheet.InterpolationMode=InterpolationMode.HighQualityBicubic;sheet.DrawImage(face,new Rectangle(256+(56-width)/2,n*96+(56-height)/2,width,height));}
         else sheet.DrawImageUnscaled(face,state*128,n*96);
         }
        }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(args[1]))!);atlas.Save(args[1],ImageFormat.Png);
    }
}
