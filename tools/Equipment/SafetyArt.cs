using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

internal static class SafetyArt
{
    public static void Render(params string[] args)
    {
        // Hand-placed enamel tubing, cast cleats, rubber wraps and zinc bolts.
        // Draw every tile from primitives, including each icon. No source artwork.
        using var sheet=new Bitmap(448,272);
        using var atlas=Graphics.FromImage(sheet);
        Color C(int n)=>Color.FromArgb(n>>16,(n>>8)&255,n&255);
        for(int type=0;type<2;type++)
        for(int wear=0;wear<2;wear++)
        for(int icon=0;icon<=1-wear;icon++){
            bool small=icon==1;
            int w=small?56:216,h=small?56:40,cy=h/2,x0=small?9:20,x1=w-x0;
            using var tile=new Bitmap(w,h);
            using(var g=Graphics.FromImage(tile)){
                g.SmoothingMode=SmoothingMode.AntiAlias;
                void L(int ink,float x,float y,float a,float b,float size=1){
                    using var pen=new Pen(C(ink),size){StartCap=LineCap.Round,EndCap=LineCap.Round};
                    g.DrawLine(pen,x,y,a,b);
                }
                void Plate(int x,int y,int u,int v,int dark,int light){
                    var rect=new Rectangle(x,y,u,v);
                    using var brush=new LinearGradientBrush(rect,C(light),C(dark),90);
                    brush.InterpolationColors=new ColorBlend{Positions=[0,.24f,.45f,.86f,1],Colors=[C(dark),C(light),C(light),C(dark),C(0x171d1c)]};
                    using var border=new Pen(C(0x13181a),1.6f);
                    g.FillRectangle(brush,rect);g.DrawRectangle(border,rect);
                }
                const int border=0x1b2223;
                foreach(int x in new[]{x0,x1}){
                    int d=small?7:15;
                    Plate(x-d,cy-16,d*2,32,0x293030,0x687777);
                    L(0xa6b1a2,x-d+2,cy-15,x+d-2,cy-15);
                    foreach(int u in new[]{-1,1})foreach(int v in new[]{-1,1}){
                        int a=x+u*(d-4),b=cy+v*11;
                        L(0x182122,a,b,a+.1f,b,5);
                        L(0xa1a898,a,b-1,a+.1f,b,2);
                    }
                    Plate(x-d/2,cy-11,d,22,0x3e433e,0x979b85);
                }
                int bright=wear==1?0x9f754d:0xe6b353,basecoat=wear==1?0x533824:0x83541e;
                L(border,x0,cy+1,x1,cy+1,small?11:16);
                Plate(x0,cy-6,x1-x0,12,basecoat,bright);
                L(0xf7d590,x0+2,cy-4,x1-2,cy-4);
                foreach(int dir in new[]{-1,1}){
                    int x=dir<0?x0:x1;
                    Plate(x-3,cy-8,6,16,0x212b2c,0x96a099);
                    if(small)continue;
                    for(int i=10;i<29;i+=9)L(0x38342c,x-dir*i,cy-5,x-dir*(i+4),cy+4,4);
                }
                int grip=small?7:48;
                Plate(w/2-grip,cy-7,grip*2,14,0x141e21,0x434e4b);
                for(int i=-grip+2;i<grip-2;i+=4){
                    L(0x182323,w/2+i+2,cy-5,w/2+i-1,cy+5,2);
                    L(0x75837d,w/2+i+3,cy-5,w/2+i+2,cy-1);
                }
                if(!small){
                    var rng=new Random(462+type);
                    for(int i=0;i<32+wear*105;i++){
                        int x=rng.Next(x0,x1-3),y=cy+rng.Next(-5,5);
                        L(i%2==0?0x353b38:wear==0?0x9c9b81:0x704638,x,y,x+rng.Next(1,4),y+1);
                    }
                    if(wear==1){
                        L(0x171b1c,99,cy-7,104,cy,4);L(0x171b1c,104,cy,100,cy+7,4);
                        L(0xb78d63,107,cy,104,cy+6);
                    }
                }
            }
            if(type==1)tile.RotateFlip(RotateFlipType.Rotate90FlipNone);
            atlas.DrawImageUnscaled(tile,small?104+64*type:wear*(type==1?48:224),type==1||small?48:0);
        }
        sheet.Save(args[0],ImageFormat.Png);
    }
}
