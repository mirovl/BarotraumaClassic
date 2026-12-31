using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

internal static class DivingArt
{
    public static void Render(params string[] args)
    {
        // Original machined fittings. Coordinates are in atlas texels. No input textures.
        using var sheet=new Bitmap(320,576);
        using var atlas=Graphics.FromImage(sheet);
        atlas.InterpolationMode=InterpolationMode.HighQualityBicubic;
        for(int kind=0;kind<6;kind++)
        for(int damage=0;damage<2;damage++)
        {
            int w=kind==5?124:kind==3?56:78, h=kind==5?86:kind==3?54:68;
            using var tile=new Bitmap(w,h);
            using var g=Graphics.FromImage(tile);
            g.SmoothingMode=SmoothingMode.AntiAlias;
            Color C(int rgb)=>Color.FromArgb((rgb>>16)&255,(rgb>>8)&255,rgb&255);
            const int black=0x141d20, dark=0x354043, mid=0x6a7372, high=0xa7aaa0, brass=0xb49156, light=0xe0d6ac;
            int accent=new[]{0xc89b48,0x498896,0xb35e38,0xc79440,0x8c4334,0x577979}[kind];
            void L(int x,int y,int u,int v,int c,float size=1)
            {using var p=new Pen(C(c),size){StartCap=LineCap.Round,EndCap=LineCap.Round};g.DrawLine(p,x,y,u,v);}
            void R(int x,int y,int a,int b,int c)
            {using var ink=new SolidBrush(C(c));g.FillRectangle(ink,x,y,a,b);}
            void M(int x,int y,int a,int b,int c=mid)
            {
                R(x-1,y-1,a+2,b+2,black);
                using var paint=new LinearGradientBrush(new Rectangle(x,y,a,b),C(c),C(dark),90f);
                g.FillRectangle(paint,x,y,a,b);L(x,y,x+a-1,y,high);L(x,y,x,y+b-1,mid);
            }
            void O(int x,int y,int r,int c)
            {
                using var paint=new LinearGradientBrush(new Rectangle(x-r,y-r,2*r,2*r),C(c),C(dark),80f);
                g.FillEllipse(paint,x-r,y-r,2*r,2*r);
                using var pen=new Pen(C(black),1.6f);g.DrawEllipse(pen,x-r,y-r,2*r,2*r);
            }
            void Bolt(int x,int y){O(x,y,3,high);L(x-1,y,x+1,y,dark);}
            void Port(int x,int y){
                M(x,y,13,11,brass);for(int i=1;i<12;i+=3)L(x+i,y+2,x+i,y+9,dark);M(x+12,y+1,6,9,high);}
            if(kind<3)
            {
                for(int i=0;i<4;i++){
                    int x=4+i*4,y=6+i*3;
                    using var shade=new Pen(C(black),8);using var jacket=new Pen(C(accent),5);
                    using var glint=new Pen(C(kind==0?light:high),1);
                    g.DrawEllipse(shade,x,y,58-i*5,52-i*6);
                    g.DrawEllipse(jacket,x,y,58-i*5,52-i*6);
                    g.DrawArc(glint,x,y,58-i*5,52-i*6,175,149);
                }
                M(23,1,13,19);M(23,45,13,18);Bolt(29,6);Bolt(29,56);
                L(44,52,60,46,black,8);L(44,52,60,46,accent,5);
                Port(54,41);
                if(kind==0){O(65,32,8,high);O(65,32,4,black);L(61,27,70,30,brass,2);}
                if(kind==1){M(61,31,9,9,high);R(63,33,5,4,0x85c7bd);}
                if(kind==2){L(43,15,57,20,black,6);M(54,17,14,9,brass);L(68,19,74,19,high,2);L(68,24,74,24,high,2);}
                if(damage!=0){L(5,27,19,36,black,7);L(6,23,17,31,brass,2);L(15,35,3,33,high,1);}
            }
            if(kind==3)
            {
                M(3,5,50,43);M(6,8,44,37,dark);
                for(int i=0;i<2;i++)for(int j=0;j<2;j++)Bolt(10+i*35,12+j*29);
                R(16,10,23,30,accent);O(28,26,15,high);O(28,26,9,black);M(12,33,31,7,high);Bolt(28,37);
                if(damage!=0)L(26,11,32,19,black,6);
            }
            if(kind==4)
            {
                M(7,50,45,9);M(24,7,28,44,accent);
                O(30,31,27,high);O(30,31,22,accent);O(30,31,16,black);
                for(int r=15;r>6;r-=3)O(30,31,r,brass);
                O(30,31,6,high);L(31,30,54,18,black,8);L(31,30,54,18,mid,5);M(51,14,21,8,brass);
                Bolt(30,30);Bolt(54,18);M(52,37,11,20,mid);
                if(damage!=0)L(40,20,47,29,black,4);
            }
            if(kind==5)
            {
                M(4,6,114,74);M(8,10,106,65,dark);
                for(int i=0;i<2;i++)for(int j=0;j<2;j++)Bolt(8+i*105,9+j*65);
                for(int i=0;i<2;i++){
                    int x=14+i*21;
                    M(x+5,9,8,9,brass);O(x+9,24,9,accent);M(x,24,18,42,accent);R(x+3,25,3,39,0x789692);
                    M(x-1,30,20,6);M(x-1,55,20,6);R(x+5,40,9,9,light);R(x+8,41,3,7,accent);R(x+6,43,7,3,accent);
                }
                M(58,14,50,41);O(74,30,12,light);L(74,30,damage==0?81:66,24,black,2);
                for(int i=0;i<5;i++)R(90,19+i*4,13,2,black);
                M(63,44,39,7,dark);R(67,46,9,3,accent);R(82,46,6,3,brass);R(93,46,6,3,0x853c2d);
                Port(61,60);Port(85,60);L(68,72,76,81,black,5);L(76,81,95,80,black,5);L(95,80,96,72,black,5);
                if(damage!=0){L(62,23,83,39,black,3);L(78,36,65,41,black,2);R(65,45,36,4,black);}
            }
            var random=new Random(kind+604);
            for(int y=0;y<h;y++)for(int x=0;x<w;x++){
                var c=tile.GetPixel(x,y);if(c.A==0)continue;
                int n=random.Next(-9,10)+(random.Next(43)==0?35:0);
                int Shade(int channel)=>Math.Clamp((int)(channel*(damage==0?1:.66))+n,0,255);
                tile.SetPixel(x,y,Color.FromArgb(c.A,Shade(c.R),Shade(c.G),Shade(c.B)));
            }
            atlas.DrawImageUnscaled(tile,128*damage,kind*96);
            if(damage==0){int height=h*56/w;atlas.DrawImage(tile,260,kind*96+4+(56-height)/2,56,height);}
        }
        sheet.Save(args[0],ImageFormat.Png);
    }
}
