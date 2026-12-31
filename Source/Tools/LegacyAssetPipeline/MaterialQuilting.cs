using System;
using System.Drawing;

namespace LegacyAssetPipeline;

internal static class MaterialQuilting
{
    // Fixed integer sequence makes the sampling order independent of process hash seeds.
    private struct Sequence
    {
        private uint state;
        internal Sequence(int seed){state=(uint)seed+7331;}
        internal int Next(int maximum){state=unchecked(state*1664525u+1013904223u);return (int)((state>>8)%(uint)maximum);}
    }

    internal static int[] Build(MaterialTransfer.Donor source,Rectangle area,byte[] mask,float[] guide,
        int stride,double scale,double angle,int seed)
    {
        int w=area.Width,h=area.Height,patch=Math.Min(source.Pitch,Math.Max(6,Math.Min(w,h)));
        int overlap=Math.Max(2,patch/4),step=patch-overlap;
        var placed=new int[w*h];Array.Fill(placed,-1);
        var chooser=new Sequence(seed+w*19+h*97);
        var d=source.Image.Data;
        var luminance=new float[d.Length/4];
        for(int p=0;p<luminance.Length;p++)luminance[p]=(float)MaterialTransfer.Light(d,p*4);
        var offsetX=new int[patch*patch];var offsetY=new int[patch*patch];
        for(int y=0;y<patch;y++)for(int x=0;x<patch;x++){
            offsetX[y*patch+x]=(int)Math.Floor((x*Math.Cos(angle)+y*Math.Sin(angle))/scale);
            offsetY[y*patch+x]=(int)Math.Floor((-x*Math.Sin(angle)+y*Math.Cos(angle))/scale);
        }
        for(int oy=0;oy<h;oy+=step)for(int ox=0;ox<w;ox+=step){
            int pw=Math.Min(w-ox,patch),ph=Math.Min(h-oy,patch);
            int startY=area.Y+oy,startX=area.X+ox;
            float mean=guide[(startY+ph/2)*stride+startX+pw/2];
            int bestX=0,bestY=0;double best=double.MaxValue;
            // SSD in previously placed overlap plus a target-structure guide. No random noise is added to the image.
            for(int candidate=0;candidate<22;candidate++){
                int sx=chooser.Next(source.Image.Width),sy=chooser.Next(source.Image.Height);
                double error=0;int samples=0;
                for(int y=0;y<ph;y+=3)for(int x=0;x<pw;x+=3){
                    int q=(oy+y)*w+ox+x;if(mask[q]==0)continue;
                    int k=y*patch+x,index=source.At(sx+offsetX[k],sy+offsetY[k])/4;
                    double target=.65*(guide[(startY+y)*stride+startX+x]-mean);
                    double difference=luminance[index]-source.Mean-target;
                    error+=.28*difference*difference;
                    if(placed[q]>=0){
                        double mismatch=luminance[index]-luminance[placed[q]/4];
                        error+=1.4*mismatch*mismatch;
                    }
                    samples++;
                }
                if(samples==0){bestX=sx;bestY=sy;break;}
                if(error<best){best=error;bestX=sx;bestY=sy;}
            }
            int DonorAt(int x,int y){int k=y*patch+x;return source.At(bestX+offsetX[k],bestY+offsetY[k]);}
            float Cost(int x,int y){
                int q=(oy+y)*w+ox+x;if(placed[q]<0||mask[q]==0)return 0;
                float delta=luminance[placed[q]/4]-luminance[DonorAt(x,y)/4];return delta*delta;
            }
            var left=ox==0?null:Cut(ph,Math.Min(overlap,pw),(i,j)=>Cost(j,i));
            var top=oy==0?null:Cut(pw,Math.Min(overlap,ph),(i,j)=>Cost(i,j));
            for(int y=0;y<ph;y++)for(int x=0;x<pw;x++){
                int q=(oy+y)*w+ox+x;
                if(placed[q]>=0 && ((left!=null&&x<left[y])||(top!=null&&y<top[x])))continue;
                placed[q]=DonorAt(x,y);
            }
        }
        return placed;
    }

    // Dynamic programming through the overlap strip. Transposing the cost gives a horizontal cut.
    private static int[] Cut(int length,int width,Func<int,int,float> cost)
    {
        var path=new int[length];var prev=new float[width];var next=new float[width];var back=new int[length*width];
        for(int j=0;j<width;j++)prev[j]=cost(0,j);
        for(int i=1;i<length;i++){
            for(int j=0;j<width;j++){
                int k=j;
                if(j>0&&prev[j-1]<prev[k])k=j-1;
                if(j+1<width&&prev[j+1]<prev[k])k=j+1;
                next[j]=prev[k]+cost(i,j);back[i*width+j]=k;
            }
            (prev,next)=(next,prev);
        }
        int end=0;for(int j=1;j<width;j++)if(prev[j]<prev[end])end=j;
        for(int i=length-1;i>=0;i--){path[i]=end;end=back[i*width+end];}
        return path;
    }
}
