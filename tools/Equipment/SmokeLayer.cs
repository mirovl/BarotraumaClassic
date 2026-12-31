using System.Drawing;
using System.Drawing.Imaging;

internal static class SmokeLayer
{
    // Periodic horizontal value noise. The lower boundary breaks up before fading to clear air.
    private static double Noise(double x, double y, int frequency)
    {
        double u=x*frequency,v=y*frequency;
        int i=(int)Math.Floor(u),j=(int)Math.Floor(v);
        static double Smooth(double t)=>t*t*(3-2*t);
        double fx=Smooth(u-i),fy=Smooth(v-j);
        double Corner(int a,int b)
        {
            uint h=unchecked((uint)((a%frequency)*713697+(b+31)*17389+9577));
            h^=h>>16;h*=2246822519u;h^=h>>13;
            return (h & 65535)/65535.0;
        }
        double top=Corner(i,j)*(1-fx)+Corner(i+1,j)*fx;
        double bottom=Corner(i,j+1)*(1-fx)+Corner(i+1,j+1)*fx;
        return top*(1-fy)+bottom*fy;
    }

    internal static void Write(string file)
    {
        using var bitmap=new Bitmap(384,160,PixelFormat.Format32bppArgb);
        for(int y=0;y<bitmap.Height;y++)
        for(int x=0;x<bitmap.Width;x++)
        {
            double u=(x+.5)/bitmap.Width,v=(y+.5)/bitmap.Height;
            double bend=Noise(u,v,3);
            // Wrap the distorted coordinate before sampling to keep both horizontal edges continuous.
            double q=u+.12*bend;
            double n=.54*Noise(q,v*.65+.22*bend,5)+.31*Noise(q,v+.15*bend,12)+.15*Noise(q,v,29);
            double distance=Math.Clamp((v-.43-.24*n)/(.52-.12*n),0,1);
            double opacity=(1-distance*distance*(3-2*distance))*(.53+.45*n);
            int tint=(int)(55+87*n);
            bitmap.SetPixel(x,y,Color.FromArgb((int)(255*opacity),tint,tint+2,tint+3));
        }
        bitmap.Save(file,ImageFormat.Png);
    }
}
