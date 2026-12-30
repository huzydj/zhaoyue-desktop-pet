using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Zhaoyue;

// Built off-dispatcher from frozen PNGs. No mutation after publication.
internal sealed class DeskTextureCache
{
    readonly Dictionary<BitmapSource,DrawingGroup> layers = new();
    readonly int size;
    internal DeskTextureCache(int pixels) => size = pixels;

    internal void Add(BitmapSource source,Rect box,bool moving,CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        double target = size/1024.0;
        double ratio = Math.Min(1, target*(moving ? 1.5 : 1));
        int w = Math.Max(1,(int)Math.Round(source.PixelWidth*ratio));
        int h = Math.Max(1,(int)Math.Round(source.PixelHeight*ratio));
        var filtered = ResizePbgra(source,w,h,target,moving,stop);
        var drawing = new DrawingGroup();
        RenderOptions.SetBitmapScalingMode(drawing, BitmapScalingMode.Linear);
        using(var context = drawing.Open()) context.DrawImage(filtered,box);
        drawing.Freeze();
        layers.Add(source,drawing);
    }
    internal void Draw(DrawingContext dc, BitmapSource source) => dc.DrawDrawing(layers[source]);
    readonly record struct Kernel(int Start, float[] Coeff, float[] Cover);
    static double Sinc(double x) => Math.Abs(x)<1e-8 ? 1 : Math.Sin(Math.PI*x)/(Math.PI*x);
    static Kernel[] Weights(int src, int dst, double target)
    {
        var kernels = new Kernel[dst];
        double scale = Math.Min(1, target);
        for(int i=0;i<dst;i++)
        {
            double c=(i+.5)*src/dst-.5;
            int start=Math.Max(0,(int)Math.Ceiling(c-3/scale));
            int end=Math.Min(src-1,(int)Math.Floor(c+3/scale));
            var weights=new float[end-start+1];
            var cover=new float[weights.Length];
            double sum=0,area=0;
            for(int j=start;j<=end;j++)
            {
                double t=(j-c)*scale;
                double v=Sinc(t)*Sinc(t/3);
                weights[j-start]=(float)v;
                sum+=v;
                area+=cover[j-start]=(float)Math.Max(0,1-Math.Abs(t));
            }
            for(int j=0;j<weights.Length;j++)
            {
                weights[j]/=(float)sum;
                cover[j]/=(float)area;
            }
            kernels[i]=new(start,weights,cover);
        }
        return kernels;
    }
    static BitmapSource ResizePbgra(BitmapSource source,int w,int h,double target,bool moving,CancellationToken stop)
    {
        int sw=source.PixelWidth,sh=source.PixelHeight;
        BitmapSource input=source.Format==PixelFormats.Pbgra32 ? source :
            new FormatConvertedBitmap(source,PixelFormats.Pbgra32,null,0);
        var data=new byte[sw*sh*4];
        input.CopyPixels(data,sw*4,0);
        var kx=Weights(sw,w,target);
        var ky=Weights(sh,h,target);
        var temp=new Vector4[w*sh];
        var coverage=new Vector4[w*sh];
        var result=new Vector4[w*h];
        for(int y=0;y<sh;y++)
        for(int x=0;x<w;x++)
        {
            if(x==0 && (y & 31)==0) stop.ThrowIfCancellationRequested();
            var kernel=kx[x];
            var v=Vector4.Zero;
            var mask=Vector4.Zero;
            int k=0;
            int off=(y*sw+kernel.Start)*4;
            foreach(float f in kernel.Coeff)
            {
                if(data[off+3]!=0)
                {
                    var sample=new Vector4(data[off],data[off+1],data[off+2],data[off+3]);
                    v+=sample*f;
                    mask+=sample*kernel.Cover[k];
                }
                k++;
                off+=4;
            }
            temp[y*w+x]=v;
            coverage[y*w+x]=mask;
        }
        var edge=new Vector4[w];
        for(int y=0;y<h;y++)
        {
            if((y & 31)==0) stop.ThrowIfCancellationRequested();
            Array.Clear(edge);
            int k=0;
            var kernel=ky[y];
            int line=kernel.Start*w;
            foreach(float f in kernel.Coeff)
            {
                float a=kernel.Cover[k++];
                for(int x=0;x<w;x++)
                {
                    result[y*w+x]+=temp[line+x]*f;
                    edge[x]+=coverage[line+x]*a;
                }
                line+=w;
            }
            // Negative filter lobes should never create a halo around the silhouette.
            for(int x=0;x<w;x++)
            {
                if(edge[x].W<254.5f) result[y*w+x]=edge[x];
                else result[y*w+x].W=255;
            }
        }
        var output=new byte[w*h*4];
        for(int y=0;y<h;y++)
        for(int x=0;x<w;x++)
        {
            int i=y*w+x;
            var v=result[i];
            int alpha=Math.Clamp((int)MathF.Round(v.W),0,255);
            if(alpha==0)continue;
            // Small, bounded unsharp mask in opaque regions only. Never sharpen alpha.
            if(alpha>250 && x>0 && y>0 && x+1<w && y+1<h)
            {
                var mean=(result[i-1]+result[i+1]+result[i-w]+result[i+w])*.25f;
                if(mean.W>249)
                    v+=Vector4.Clamp((v-mean)*(moving?.32f:.20f),new(-12),new(12));
            }
            output[4*i]=(byte)Math.Clamp((int)MathF.Round(v.X),0,alpha);
            output[4*i+1]=(byte)Math.Clamp((int)MathF.Round(v.Y),0,alpha);
            output[4*i+2]=(byte)Math.Clamp((int)MathF.Round(v.Z),0,alpha);
            output[4*i+3]=(byte)alpha;
        }
        var bitmap=BitmapSource.Create(w,h,96,96,PixelFormats.Pbgra32,null,output,w*4);
        bitmap.Freeze();
        return bitmap;
    }
}


