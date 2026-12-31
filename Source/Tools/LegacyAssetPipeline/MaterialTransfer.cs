using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Pixels = LegacyAssetPipeline.LegacyWallMaterials.Pixels;

namespace LegacyAssetPipeline;

// Experimental, offline. The normal Authentic and Hybrid-A paths never construct this object.
internal sealed class MaterialTransfer
{
    internal const string Version=BarotraumaLegacyRestoration.ArtCacheFormat.TransferVersion;
    private readonly MaterialProfiles? profiles;
    internal string Variant { get; }
    internal string CacheSignature { get; }
    private readonly Dictionary<string,Donor> donors=new();
    private readonly Dictionary<(string,string),XElement> recipes=new();

    internal MaterialTransfer(string variant,string specFile,string legacy)
    {
        if(variant is not ("B" or "C" or "D" or "MaterialAware"))throw new ArgumentException("Expected transfer B, C or D.");
        Variant=variant;
        var root=XElement.Load(specFile);
        var hashes=new List<string>{Version,variant,ArtPilotBuilder.Hash(specFile)};
        foreach(var element in root.Elements("Donor"))
        {
            string path=ArtPilotBuilder.Under(legacy,(string)element.Attribute("atlas")!);
            var sheet=Pixels.Read(path);var rect=ArtPilotBuilder.Rect((string)element.Attribute("rect")!);
            if(!QualityFilter.Bounds(sheet).Contains(rect))throw new InvalidDataException("Donor outside atlas");
            var sample=QualityFilter.Crop(sheet,rect);
            string id=(string)element.Attribute("id")!;
            if(Variant=="MaterialAware")sample=MaterialProfiles.Interior(sample,(int)element.Attribute("micro")!);
            donors.Add(id,new Donor(sample,(int)element.Attribute("pitch")!, (double)element.Attribute("unit")!));
            hashes.Add(ArtPilotBuilder.Hash(path));
        }
        foreach(var cell in root.Elements("Cell"))recipes.Add(((string)cell.Attribute("group")!,(string)cell.Attribute("rect")!),cell);
        if(Variant=="MaterialAware")profiles=new MaterialProfiles(donors,root);
        CacheSignature=string.Join("|",hashes);
    }
    // A detached full-body specimen never enters an atlas index, including on an unmodified v1.0 package.
    internal static int Study(string[] args)
    {
        if(args.Length!=6)throw new ArgumentException("--material-study B|C|D LegacyContent ModernContent ClassicRoot NewOutput");
        string path=Path.Combine(args[4],"Source","Tools","LegacyAssetPipeline","MaterialTransfer.xml");
        string dir=ArtPilotBuilder.StudyDirectory(args[5],args[2],args[3],args[4]);
        var study=XElement.Load(path).Element("Study")!;
        var transfer=new MaterialTransfer(args[1],path,args[2]);
        var cells=XElement.Load(Path.Combine(args[4],"Source","Tools","LegacyAssetPipeline","ArtPilot.xml")).Descendants("Cell");
        var listed=cells.First(e=>(string?)e.Attribute("group")=="fabricator");
        string original=ArtPilotBuilder.Under(args[3],(string)listed.Attribute("sheet")!);
        if(ArtPilotBuilder.Hash(original)!=(string)listed.Attribute("sourceSha")!)throw new InvalidDataException("Unreviewed source atlas");
        var pixels=QualityFilter.Crop(Pixels.Read(original),ArtPilotBuilder.Rect((string)study.Attribute("rect")!));
        transfer.recipes.Add(("fabricator",(string)study.Attribute("rect")!),study);
        using(var reference=QualityFilter.Image(pixels))reference.Save(Path.Combine(dir,"source.png"),System.Drawing.Imaging.ImageFormat.Png);
        var result=transfer.Apply(study,pixels,pixels,Array.Empty<Rectangle>(),false,dir,"housing",1);
        using var bitmap=QualityFilter.Image(result);bitmap.Save(Path.Combine(dir,"housing.png"),System.Drawing.Imaging.ImageFormat.Png);
        return 0;
    }

    internal bool Selected(XElement cell)=> Variant=="MaterialAware" || (string?)cell.Attribute("owner")=="Vanilla" &&
        recipes.ContainsKey(((string)cell.Attribute("group")!,(string)cell.Attribute("rect")!));

    internal static double Light(byte[] d,int i)=>.0722*d[i]+.7152*d[i+1]+.2126*d[i+2];
    internal static double Unit(double x)=>Math.Clamp(x,0,1);
    private static double Ease(double x){x=Unit(x);return x*x*(3-2*x);}
    private static byte Byte(double value)=>(byte)Math.Clamp((int)Math.Round(value),0,255);

    // Normalized, alpha-weighted box mean, summed areas. Periodic samples cross both edges of a tile.
    internal static float[] Illumination(Pixels im,int radius,bool tile)
    {
        int w=im.Width,h=im.Height, stride=w+2*radius+1,rows=h+2*radius+1;
        var sums=new double[stride*rows];var weights=new double[sums.Length];
        int Pos(int v,int n)=>tile?(v%n+n)%n:Math.Clamp(v,0,n-1);
        for(int y=1;y<rows;y++)
        {
            double total=0,mass=0;int sy=Pos(y-radius-1,h);
            for(int x=1;x<stride;x++){
                int i=im.At(Pos(x-radius-1,w),sy),q=y*stride+x;
                int a=im.Data[i+3];total+=a*Light(im.Data,i);mass+=a;
                sums[q]=total+sums[q-stride];weights[q]=mass+weights[q-stride];
            }
        }
        var result=new float[w*h];int width=radius*2+1;
        for(int y=0;y<h;y++)for(int x=0;x<w;x++){
            int k=y*stride+x,b=k+width*stride;
            double Area(double[] data)=>data[b+width]-data[b]-data[k+width]+data[k];
            result[y*w+x]=(float)(Area(sums)/Math.Max(1,Area(weights)));
        }
        return result;
    }

    internal sealed class Donor
    {
        internal readonly Pixels Image;
        internal readonly int Pitch;
        internal readonly double UnitSize,Mean,Contrast;
        internal readonly float[] Broad;
        internal Donor(Pixels image,int pitch,double unit)
        {
            Image=image;Pitch=pitch;UnitSize=unit;
            var luma=new double[image.Width*image.Height];
            for(int i=0;i<luma.Length;i++){
                if(image.Data[i*4+3]<224)throw new InvalidDataException("Choose an opaque interior for the donor");
                luma[i]=Light(image.Data,i*4);
            }
            Broad=Illumination(image,Math.Clamp(Math.Min(image.Width,image.Height)/5,3,17),false);
            Mean=luma.Average();
            Contrast=Math.Sqrt(luma.Select(v=>(v-Mean)*(v-Mean)).Average());
        }
        private static int Mirror(int x,int n){int r=(x%(n*2)+n*2)%(n*2);return r<n?r:n*2-1-r;}
        internal int At(int x,int y)=>Image.At(Mirror(x,Image.Width),Mirror(y,Image.Height));
    }

    private sealed class Shape
    {
        private readonly string kind;
        private readonly double[] coords;
        private readonly double radius;
        internal readonly Rectangle Bounds;
        internal Shape(XElement e)
        {
            kind=(string)e.Attribute("shape")!;radius=(double?)e.Attribute("width")/2??0;
            coords=((string)e.Attribute("points")!).Split(new[]{',',' '},StringSplitOptions.RemoveEmptyEntries)
                .Select(s=>double.Parse(s,CultureInfo.InvariantCulture)).ToArray();
            if(kind is "box" or "ellipse"){
                if(coords.Length!=4||coords[2]<=0||coords[3]<=0)throw new InvalidDataException("Invalid rectangle");
                Bounds=Rectangle.Ceiling(new RectangleF((float)coords[0],(float)coords[1],(float)coords[2],(float)coords[3]));
            }else{
                if((kind!="polygon"&&kind!="stroke")||coords.Length%2!=0||coords.Length<(kind=="polygon"?6:4))throw new InvalidDataException("Invalid region");
                var xs=coords.Where((v,i)=>i%2==0);var ys=coords.Where((v,i)=>i%2==1);
                Bounds=Rectangle.FromLTRB((int)Math.Floor(xs.Min()-radius),(int)Math.Floor(ys.Min()-radius),
                    (int)Math.Ceiling(xs.Max()+radius),(int)Math.Ceiling(ys.Max()+radius));
            }
        }
        // Use arc length and angular distance around the nearest pipe segment. The sample follows elbows.
        internal (double Along,double Across) Surface(double x,double y)
        {
            if(kind!="stroke")return (x-Bounds.X,y-Bounds.Y);
            double best=double.MaxValue,along=0,across=0,distance=0;
            for(int i=0;i<coords.Length-2;i+=2){
                double dx=coords[i+2]-coords[i],dy=coords[i+3]-coords[i+1],length=Math.Sqrt(dx*dx+dy*dy);
                if(length<=0)continue;
                double ax=x-coords[i],ay=y-coords[i+1],t=Unit((ax*dx+ay*dy)/(length*length));
                double ex=ax-t*dx,ey=ay-t*dy,d=ex*ex+ey*ey;
                if(d<best){best=d;along=distance+t*length;across=radius*Math.Asin(Math.Clamp((ay*dx-ax*dy)/(length*radius),-1,1));}
                distance+=length;
            }
            return (along,across);
        }
        internal bool IsStroke=>kind=="stroke";
        internal double Coverage(double x,double y)
        {
            double feather=Math.Clamp(Math.Min(Bounds.Width,Bounds.Height)*.055,1,6);
            if(kind=="box")return Ease((.5+Math.Min(Math.Min(x-coords[0],coords[0]+coords[2]-x),Math.Min(y-coords[1],coords[1]+coords[3]-y)))/feather);
            if(kind=="ellipse"){
                double dx=(x-coords[0])/coords[2]*2-1,dy=(y-coords[1])/coords[3]*2-1;
                return Unit(.5+(1-Math.Sqrt(dx*dx+dy*dy))*Math.Min(coords[2],coords[3])/2);
            }
            bool inside=false;double distance=double.MaxValue;
            for(int k=0;k<coords.Length;k+=2){
                int j=(k+2)%coords.Length;if(j==0&&kind=="stroke")break;
                double ax=coords[k],ay=coords[k+1],bx=coords[j],by=coords[j+1],dx=bx-ax,dy=by-ay;
                double t=Unit(((x-ax)*dx+(y-ay)*dy)/Math.Max(.0001,dx*dx+dy*dy));
                double ex=x-ax-t*dx,ey=y-ay-t*dy;distance=Math.Min(distance,ex*ex+ey*ey);
                if((ay>y)!=(by>y) && x<ax+(y-ay)*dx/dy)inside=!inside;
            }
            distance=Math.Sqrt(distance);
            return kind=="stroke"?Ease((radius-distance+.5)/Math.Clamp(radius*.29,1,5)):Ease((.5+(inside?distance:-distance))/feather);
        }
    }

    private static double Gate(string gate,Pixels stock,int i,float medium)
    {
        var d=stock.Data;double warm=d[i+2]-d[i],lum=Light(d,i);
        return gate switch{
            "painted"=>.2+.8*Ease((medium-21)/40),
            "rust"=>Ease((warm+2)/20)*(.24+.76*Ease((62-lum)/48)),
            "outcrop"=>.25+.75*Ease((medium-2)/18),
            "crevice"=>(1-Ease((medium-2)/10))*.72,
            ""=>1,
            _=>throw new InvalidDataException("Unknown material gate: "+gate)
        };
    }

    internal Pixels Apply(XElement cell,Pixels baseline,Pixels stock,Rectangle[] keep,bool tile,string? evidence,string stem,double intensity)
    {
        var key=((string)cell.Attribute("group")!,(string)cell.Attribute("rect")!);
        if(!recipes.TryGetValue(key,out var recipe) || ((string?)cell.Attribute("owner") is string owner && owner!="Vanilla"))
        {
            if(profiles==null)throw new InvalidDataException("Missing reviewed recipe");
            return profiles.Apply(cell,baseline,stock,(string)cell.Attribute("category")!,keep,tile,intensity);
        }
        var output=QualityFilter.Crop(baseline,QualityFilter.Bounds(baseline));
        if(intensity==0)return output;
        int w=stock.Width,h=stock.Height;
        int radius=Math.Clamp(Math.Min(w,h)/12,3,23);
        var lighting=Illumination(stock,radius,tile);var medium=Illumination(stock,Math.Max(2,radius/3),tile);
        var protectedPixels=new bool[w*h];var cutouts=recipe.Elements("Preserve").Select(e=>new Shape(e)).ToArray();
        for(int y=0;y<h;y++)for(int x=0;x<w;x++){
            int q=y*w+x;
            protectedPixels[q]=baseline.Data[q*4+3]<224||stock.Data[q*4+3]<224||LegacyTextureStylizer.Protected(keep,x,y)||
                cutouts.Any(s=>s.Bounds.Contains(x,y)&&s.Coverage(x+.5,y+.5)>0);
        }
        // Preserve the label itself exactly and ease the surrounding coating into its edge.
        // Two Manhattan distance passes also prevent hard rectangles around a glass inset.
        int feather=Math.Clamp(Math.Min(w,h)/42,2,7);
        var padding=new int[w*h];
        for(int y=0;y<h;y++)for(int x=0;x<w;x++){
            int i=y*w+x;int d=protectedPixels[i]?0:feather;
            if(x>0)d=Math.Min(d,padding[i-1]+1);if(y>0)d=Math.Min(d,padding[i-w]+1);padding[i]=d;
        }
        for(int y=h-1;y>=0;y--)for(int x=w-1;x>=0;x--){
            int i=y*w+x;if(x+1<w)padding[i]=Math.Min(padding[i],padding[i+1]+1);
            if(y+1<h)padding[i]=Math.Min(padding[i],padding[i+w]+1);
        }
        var maskPicture=QualityFilter.Crop(baseline,QualityFilter.Bounds(baseline));
        Array.Clear(maskPicture.Data);
        int order=0;
        foreach(var region in recipe.Elements("Region")){
            var shape=new Shape(region);var bounds=Rectangle.Intersect(QualityFilter.Bounds(stock),shape.Bounds);
            if(bounds.IsEmpty)throw new InvalidDataException("Empty material mask");
            string id=(string)region.Attribute("donor")!;var donor=donors[id];
            string gate=(string?)region.Attribute("gate")??"";
            var mask=new byte[bounds.Width*bounds.Height];
            for(int y=0;y<bounds.Height;y++)for(int x=0;x<bounds.Width;x++){
                int gx=bounds.X+x,gy=bounds.Y+y,q=gy*w+gx;if(protectedPixels[q])continue;
                double coverage=shape.Coverage(gx+.5,gy+.5)*Gate(gate,stock,q*4,medium[q])*Ease(padding[q]/(double)feather);
                if(tile)coverage*=Ease(Math.Min(Math.Min(gx,w-1-gx),Math.Min(gy,h-1-gy))/18d);
                mask[y*bounds.Width+x]=Byte(coverage*255);
            }
            if(!mask.Any(n=>n>0))throw new InvalidDataException("Empty reviewed mask "+stem+"/"+id);
            double unit=(double?)region.Attribute("unit")??donor.UnitSize;
            double angle=((double?)region.Attribute("angle")??0)*Math.PI/180;
            double ca=Math.Cos(angle)/unit,sa=Math.Sin(angle)/unit;
            order++;
            var surface=profiles?.Profile(id);
            string method=surface==null?Variant:surface.Rough?"C":"D";
            var quilting=method=="B"?null:MaterialQuilting.Build(donor,bounds,mask,medium,w,unit,angle,order);
            using var scratch=new Bitmap(bounds.Width,bounds.Height);
            var material=new Pixels(scratch);
            for(int y=0;y<bounds.Height;y++)for(int x=0;x<bounds.Width;x++){
                int k=y*bounds.Width+x,opacity=mask[k];if(opacity==0)continue;
                int q=(bounds.Y+y)*w+bounds.X+x,ip=q*4;
                var uv=shape.Surface(bounds.X+x+.5,bounds.Y+y+.5);
                int projected=shape.IsStroke
                    ?donor.At((int)Math.Floor(uv.Along/unit)+order*19,(int)Math.Floor(uv.Across/unit)+order*5)
                    :donor.At((int)Math.Floor(uv.Along*ca+uv.Across*sa),(int)Math.Floor(-uv.Along*sa+uv.Across*ca));
                int matched=quilting==null?projected:quilting[k];
                double mix=method switch{"B"=>0,"C"=>1,_=>id is "tube" or "paint" or "polymer"?.28:.80};
                var d=donor.Image.Data;double sampleL=Light(d,projected)*(1-mix)+Light(d,matched)*mix;
                // Re-light exemplar albedo using the target's broad form and its intermediate creases.
                double srcL=Light(stock.Data,ip),light=lighting[q];
                bool geological=id is "ice" or "stone";
                double toneWeight=id=="stone"?.13:.32;
                double baseTone=(1-toneWeight)*light+toneWeight*donor.Mean;
                double baked=(1-mix)*donor.Broad[projected/4]+mix*donor.Broad[matched/4]-donor.Mean;
                double displacement=(sampleL-donor.Mean-.48*baked)*Math.Clamp(36/Math.Max(donor.Contrast,1),.85,2.6);
                if(id is "tube" or "cast" or "oxidized")
                    displacement=48*Math.Tanh(displacement/48);
                double broad=baseTone+.84*(medium[q]-light)+.40*(srcL-medium[q]);
                double response=.47+.61*Unit((medium[q]+12)/118);
                double ink=Unit(((geological?medium[q]:srcL)+3)/28);
                double originalTint=id is "flesh" or "hide"?.65:.21;
                for(int ch=0;ch<3;ch++){
                    double inkColor=(1-mix)*d[projected+ch]+mix*d[matched+ch]-sampleL;
                    material.Data[k*4+ch]=Byte((broad+displacement*response+.86*inkColor+originalTint*(stock.Data[ip+ch]-srcL))*(.52+.48*ink));
                }
                material.Data[k*4+3]=(byte)opacity;
            }
            // Degrader integrates only samples inside this material, excluding cutouts, adjacent parts and transparent texels.
            if(method=="D")material=QualityFilter.Apply(material,new QualityFilter.Method("combined-transfer",(double)recipe.Attribute("ratio")!,0,0),tile,tile);
            int palette=Array.IndexOf(donors.Keys.ToArray(),id);
            for(int y=0;y<bounds.Height;y++)for(int x=0;x<bounds.Width;x++){
                int k=y*bounds.Width+x;if(mask[k]==0)continue;
                int q=output.At(bounds.X+x,bounds.Y+y);double a=mask[k]/255d*intensity*(surface?.Strength??1);
                for(int ch=0;ch<3;ch++)output.Data[q+ch]=Byte(output.Data[q+ch]*(1-a)+material.Data[k*4+ch]*a);
                maskPicture.Data[q]=(byte)(65+palette*67%180);maskPicture.Data[q+1]=(byte)(65+palette*37%180);
                maskPicture.Data[q+2]=(byte)(65+palette*109%180);maskPicture.Data[q+3]=Math.Max(maskPicture.Data[q+3],mask[k]);
            }
        }
        if(evidence!=null){using var bmp=QualityFilter.Image(maskPicture);bmp.Save(Path.Combine(evidence,stem+"-mask.png"),System.Drawing.Imaging.ImageFormat.Png);}
        return output;
    }
}
