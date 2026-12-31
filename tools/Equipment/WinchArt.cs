using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

internal static class WinchArt
{
    public static void Render(params string[] args)
    {
        // Original machined fittings. Coordinates are in atlas texels. No input textures.
        using var sheet=new Bitmap(480,260);
        using var atlas=Graphics.FromImage(sheet);
        atlas.InterpolationMode=InterpolationMode.HighQualityBicubic;
        for(int kind=0;kind<2;kind++)
        for(int damage=0;damage<2;damage++)
        {
            int w=kind==0?132:188, h=kind==0?92:128;
            using var tile=new Bitmap(w,h);
            using var g=Graphics.FromImage(tile);
            g.SmoothingMode=SmoothingMode.AntiAlias;
            Color C(int rgb)=>Color.FromArgb((rgb>>16)&255,(rgb>>8)&255,rgb&255);
            const int black=0x141d20, dark=0x354043, mid=0x6a7372, high=0xa7aaa0, brass=0xb49156, light=0xe0d6ac;
            int accent=new[]{0xb48842,0x9c5039,0xb35e38,0xc79440,0x8c4334,0x577979}[kind];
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
            int cx=w/2,cy=h/2,r=kind==0?25:36;
            M(6,7,w-12,h-14,0x495756);
            M(1,h-13,w-2,11,0x74746b);
            M(4,1,w-8,10,mid);
            for(int j=0;j<2;j++){
                int dx=j*(w-20);
                for(int i=14;i<h-17;i+=9)M(dx+3,i,13,7,dark);
                Bolt(dx+11,7);Bolt(dx+11,h-8);
                M(j==0?cx-r-8:cx+r-3,10,11,h-20,accent);
            }
            M(11,cy-21,cx-17,43,0x797e77);
            M(w-38,cy-23,26,47,0x666960);
            for(int i=0;i<6;i++)L(18,cy-16+i*6,cx-29,cy-16+i*6,black,2);
            O(cx,cy,r+7,black);O(cx,cy,r+4,accent);O(cx,cy,r+1,black);
            for(int i=r;i>=r-7;i-=2)O(cx,cy,i,i%4==0?mid:brass);
            O(cx,cy,r-8,mid);O(cx,cy,r-11,dark);O(cx,cy,6,high);O(cx,cy,3,black);
            for(int i=0;i<6;i++)
            {
                double a=i*Math.PI/3;
                Bolt(cx+(int)(Math.Cos(a)*(r-5)),cy+(int)(Math.Sin(a)*(r-5)));
            }
            M(15,13,21,13,dark);R(18,16,6,5,damage==0?0x95b385:0x5b3931);R(27,16,5,5,0x6a3730);
            O(w-25,cy-10,9,light);L(w-25,cy-10,w-21,cy-14,black);
            for(int i=0;i<3;i++)M(w-32,cy+3+5*i,13,3,i==0?accent:black);
            for(int i=cx-22;i<cx+25;i+=9)L(i,h-11,i+6,h-5,i%2==0?black:accent,4);
            if(kind==1){
                M(19,80,30,18,accent);R(22,83,24,12,black);
                for(int i=0;i<4;i++)R(24+5*i,84,2,9,mid);
                Port(w-44,19);Port(w-44,h-42);
                L(23,39,23,29,black,6);L(23,29,45,29,black,6);
                for(int i=0;i<4;i++)Bolt(48+i*30,h-18);
            }
            if(damage!=0){
                L(cx+10,cy-r,cx+3,cy-7,black,4);L(cx+3,cy-7,cx+17,cy+6,black,3);
                L(cx+17,cy+6,cx+12,cy+r,black,3);L(cx+2,cy-5,cx-12,cy-2,black,2);
                L(w-35,cy-15,w-22,cy,black,2);
                L(21,cy-13,26,cy+17,accent,2);
            }
            var random=new Random(kind+604);
            for(int y=0;y<h;y++)for(int x=0;x<w;x++){
                var c=tile.GetPixel(x,y);if(c.A==0)continue;
                int n=random.Next(-9,10)+(random.Next(43)==0?35:0);
                int Shade(int channel)=>Math.Clamp((int)(channel*(damage==0?1:.66))+n,0,255);
                tile.SetPixel(x,y,Color.FromArgb(c.A,Shade(c.R),Shade(c.G),Shade(c.B)));
            }
            atlas.DrawImageUnscaled(tile,192*damage,kind*130);
            if(damage==0){int height=h*56/w;atlas.DrawImage(tile,400,kind*130+4+(56-height)/2,56,height);}
        }
        sheet.Save(args[0],ImageFormat.Png);
    }
}
