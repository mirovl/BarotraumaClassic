using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

internal static class TowingArt
{
    public static void Render(params string[] args)
    {
        // Original atlas in texel units. Column 2 carries worn metal and torn fabric.
        using var sheet=new Bitmap(560,1000);
        using var atlas=Graphics.FromImage(sheet);
        int[] widths=[104,88,228,86,120,184,184],heights=[84,76,144,82,108,184,184];
        Color Ink(int c)=>Color.FromArgb(255,c>>16,(c>>8)&255,c&255);
        const int shadow=0x171f20,oil=0x303938,iron=0x54605f,rim=0x899490,shine=0xc7c8b3,gold=0xd9a440;
        for(int id=0;id<7;id++)
        for(int wear=0;wear<(id<5?2:1);wear++){
         int w=widths[id],h=heights[id],x=w/2,y=h/2;
         using var tile=new Bitmap(w,h);
         using(var g=Graphics.FromImage(tile)){
         g.SmoothingMode=SmoothingMode.AntiAlias;
         void L(float a,float b,float c,float d,int colour,float t=1){
            using var p=new Pen(Ink(colour),t){StartCap=LineCap.Round,EndCap=LineCap.Round};
            g.DrawLine(p,a,b,c,d);
         }
         void Panel(int a,int b,int u,int v,int colour,int light,int edge=2,bool oval=false){
            var box=new Rectangle(a,b,u,v);
            using var fill=new LinearGradientBrush(box,Ink(light),Ink(colour),86f);
            fill.InterpolationColors=new ColorBlend{Colors=[Ink(colour),Ink(light),Ink(colour),Ink(shadow)],Positions=[0,.27f,.84f,1]};
            using var p=new Pen(Ink(shadow),edge);
            if(oval){g.FillEllipse(fill,box);g.DrawEllipse(p,box);}
            else{g.FillRectangle(fill,box);g.DrawRectangle(p,box);L(a+1,b+1,a+u-1,b+1,light);}
         }
         void Hub(int a,int b,int r,int col=iron){
            Panel(a-r,b-r,r*2,r*2,col,rim,2,true);
            Panel(a-r/2,b-r/2,r,r,oil,col,1,true);
            L(a-1,b+1,a+1,b-1,shine);
         }
         int cloth=id is 4 or 6?0x9c4430:0xb87525,glow=id is 4 or 6?0xd87145:0xebb34e;
         if(id==0){
            for(int k=0;k<8;k++){
                var rect=new Rectangle(6+k*2,5+k,73,55);
                using var dark=new Pen(Ink(shadow),9);g.DrawEllipse(dark,rect);
                using var hemp=new Pen(Ink(k%2==0?0xaf9360:0x908164),5);g.DrawEllipse(hemp,rect);
                for(float t=0;t<6;t+=.21f){float a=rect.X+36+36*MathF.Cos(t),b=rect.Y+27+27*MathF.Sin(t);L(a-1,b-2,a+2,b+1,0x645535,1.4f);}
            }
            Panel(22,4,14,24,iron,shine);Panel(67,43,13,28,iron,shine);
            L(32,59,15,73,shadow,11);L(32,59,15,73,iron,6);Hub(14,70,10);L(11,63,18,70,gold,3);
         } else if(id==1){
            Panel(4,9,80,61,iron,rim,4);Panel(15,13,58,50,oil,iron);
            for(int i=0;i<4;i++)Hub(12+i%2*64,17+i/2*44,6);
            Panel(20,6,48,57,0x804d1b,gold,4,true);
            Panel(30,16,28,34,shadow,oil,2,true);
            Panel(13,44,62,15,iron,shine);Hub(44,52,10);
         } else if(id==2){
            Panel(6,23,215,103,oil,iron,4);Panel(4,116,220,21,iron,rim,3);
            for(int i=0;i<3;i++){Panel(16+i*69,8,56,123,iron,rim,3);Hub(26+i*69,18,6);Hub(62+i*69,120,6);}
            Panel(8,38,212,69,iron,rim,4);
            for(int i=0;i<27;i++)L(13+i*7,43,10+i*7,101,i%2==0?oil:shadow,4);
            foreach(int a in new[]{46,182}){Panel(a-15,19,30,105,0x733e2c,0xc57750,3);Hub(a,72,13);}
            Hub(x,y,62);Hub(x,y,53,oil);
            for(int i=0;i<29;i++){
                float t=i*.21666f;
                L(x+43*MathF.Cos(t),y+43*MathF.Sin(t),x+49*MathF.Cos(t+.02f),y+49*MathF.Sin(t+.02f),i%4==0?shine:rim,4);
            }
            Hub(x,y,39,0x77633c);Hub(x,y,28);Hub(x,y,13);
            Panel(183,64,36,37,oil,iron);L(190,72,208,72,0x84b893,4);L(190,82,208,82,shadow,4);
            for(int i=0;i<5;i++)L(14+i*10,131,19+i*10,122,gold,5);
         } else {
            bool open=id>4;
            int a=open?12:5,b=open?9:8;
            if(open){L(22,92,91,170,oil,7);L(161,92,91,170,oil,7);Hub(92,168,10);}
            Panel(a,b,w-2*a,h-(open?53:15),cloth,glow,4,open);
            for(int j=-2;j<=2;j++){
                int dx=j*w/6;
                Panel(x+dx-w/12,b+Math.Abs(j)*(open?9:1),w/6,h-(open?58:21)-Math.Abs(j)*(open?17:1),cloth,glow,1,open);
            }
            for(int j=-1;j<=1;j+=2){
                int u=x+j*w/4;L(u,b+6,u,h-(open?57:10),oil,open?10:7);
                L(u-2,b+7,u-2,h-(open?57:13),rim,1);
                Panel(u-6,y-8,12,15,iron,shine);L(u-3,y,u+3,y,shadow,4);
            }
            L(x-w/6,y-15,x+w/6,y-15,shine,6);L(x-w/6,y-10,x+w/6,y-10,oil,2);
            Hub(x,y+7,9);L(x-5,y+7,x+5,y+7,gold,3);
         }
         if(wear==1){for(int i=0;i<4;i++){L(x-i*3,y-17,x+i,y+9,shadow,3);L(x+i,y+9,x-16+i,y+18,oil,2);}L(x-14,y+20,x+2,y+11,rim);}
         }
         var rng=new Random(id+137);
         for(int j=0;j<h;j++)for(int i=0;i<w;i++){
            var c=tile.GetPixel(i,j);if(c.A==0)continue;
            int q=rng.Next(-12,13)+(rng.Next(47)==0?28:0);
            int V(int k)=>Math.Clamp((wear==0?k:k*73/100)+q,0,255);
            tile.SetPixel(i,j,Color.FromArgb(c.A,V(c.R),V(c.G),V(c.B)));
         }
         if(id>=5)atlas.DrawImageUnscaled(tile,(id-5)*192,800);
         else{
            atlas.DrawImageUnscaled(tile,wear*240,id*160);
            if(wear==0){atlas.InterpolationMode=InterpolationMode.HighQualityBicubic;atlas.DrawImage(tile,490,id*160+28-27*h/w,54,54*h/w);}
         }
        }
        sheet.Save(args[0],ImageFormat.Png);
    }
}
