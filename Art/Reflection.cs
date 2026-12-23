using System;
using System.Buffers;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static System.Math;

namespace DotDock;

internal sealed partial class DockPainter
{
    // Key by the actual artwork, so changing DPI, replacing an icon, or toggling
    // the desktop icon will automatically select a different reflection.
    // Keep the settings preview independent from the live desktop's fade length.
    private readonly ConditionalWeakTable<ImageSource, Reflection> mirrors = new();

    // In a vertical dock the logical X axis is the screen's downward axis.
    // A sort spring can temporarily change the visual order, so use positions
    // rather than assuming the next list entry is the next visible neighbor.
    private static double ReflectionRoom(Motion s,int index,Rect area)
    {
        var tile=s.Items[index];
        if(!s.Options.Reflections || !tile.Entry.Reflect || s.Open<=.35) return 0;
        double center=area.X+area.Width*.5;
        double limit=s.AvailableHalf;
        if(s.Overflow) limit=Min(limit,s.TrayX+s.Width*.5-26);
        else if(s.Options.GlassOpacity>0) limit=Min(limit,s.TrayX+s.Width*.5-3);
        if(center<s.X) limit=Min(limit,s.X-17-3.1*s.CoreFocus-4.8*s.CoreBounce);
        if(s.Editing && s.Gap>=0 && s.GapX>center)
            limit=Min(limit,s.GapX-s.IconSize*.5-4);
        for(int i=0;i<s.Items.Count;i++)
        {
            if(!s.OnStage(i)) continue;
            double delta=s.Items[i].X-tile.X;
            // Distant tiles cannot reach this reflection, even at peak magnification.
            if(delta<=0 || delta>200) continue;
            var next=s.IconRect(i);
            double tilt=Sign(s.Items[i].X)*9*(1-s.Reveal(i))+Clamp(s.Items[i].Velocity*.006,-5,5);
            limit=Min(limit,next.Left-next.Width*.5*Abs(Sin(tilt*PI/180)));
        }
        return Max(0,limit-area.Right-1.5)*Motion.Smooth(.35,.65,s.Open);
    }

    private static double FanReflectionRoom(Motion s,int index,Rect area)
    {
        if(!s.Options.Reflections || !s.Items[index].Entry.Reflect) return 0;
        double phase=Motion.Smooth(.44,.77,s.FanPhase(index));
        if(phase<=0) return 0;

        // Reflections fall down the screen in every corner. Use the actual
        // animated bounds rather than slot order, which reverses at the bottom.
        double edge=s.CornerSign.Y<0 ? 48 : Glass.FanSpan-6;
        double reach=area.Height*.62+s.Options.ReflectionGap+2;
        double room=Min(reach,edge-area.Bottom);
        void Avoid(Point center,double radius)
        {
            if(center.Y+radius<=area.Bottom || center.Y-radius>area.Bottom+reach) return;
            double dx=Max(area.Left-center.X,center.X-area.Right)-radius;
            if(dx>=5) return;
            double gap=Max(0,center.Y-radius-area.Bottom-1.5);
            // A short lateral transition avoids a pop when neighbors move apart.
            room=Min(room,gap+(reach-gap)*Motion.Smooth(0,5,dx));
        }
        if(s.Overflow)
        {
            Avoid(s.FanArrow(Motion.Prev),16);
            Avoid(s.FanArrow(Motion.Next),16);
        }
        if(s.Editing && s.Gap>=0) Avoid(s.FanSlot(s.Gap),s.IconSize*.5+4);
        for(int i=0;i<s.Items.Count && room>0;i++)
        {
            if(i==index || !s.OnStage(i)) continue;
            var other=s.IconRect(i);
            double r=other.Width*.5;
            Avoid(new Point(other.Left+r,other.Top+r),r+Min(4,Abs(s.Items[i].Velocity)*.003));
        }
        return Max(0,room)*phase;
    }

    private void DrawReflection(DrawingContext dc,ImageSource image,Rect area,double angle,DockOptions options,
                                bool vertical,double room)
    {
        if(room<=0) return;
        var mirror=mirrors.GetValue(image,static _=>new Reflection());
        // Use a shorter source strip for a column, preserving the reflected
        // artwork's aspect ratio until adjacent tiles actually begin to crowd it.
        int length=vertical ? (options.ReflectionLength*6+5)/10 : options.ReflectionLength;
        mirror.Prepare(image,length);
        if(mirror.Texture==null) return;

        double floor=area.Top+area.Height*mirror.Baseline;
        double top=floor+options.ReflectionGap;
        double height=area.Height*mirror.Fraction, opacity=options.ReflectionOpacity*.01;
        bool tilted=Abs(angle)>.01;
        double overhang=tilted ? area.Width*Abs(Sin(angle*PI/180)) : 0;
        top+=overhang;
        if(double.IsFinite(room))
        {
            // Compress the cached reflection into the free space, fading out
            // gracefully as magnification brings two neighboring icons together.
            double space=area.Bottom+room-top-overhang*.5;
            if(space<=1.5) return;
            opacity*=Motion.Smooth(1.5,Clamp(height,3,8),space);
            height=Min(height,space);
        }
        if(tilted)
        {
            // Keep the lowest rotated corner above its reflected counterpart.
            dc.PushTransform(new RotateTransform(-angle,area.X+area.Width*.5,top+floor-area.Y-area.Height*.5));
        }
        dc.PushOpacity(opacity);
        dc.DrawImage(mirror.Texture,new Rect(area.Left,top,area.Width,height));
        dc.Pop();
        if(tilted) dc.Pop();
    }

    private sealed class Reflection
    {
        public BitmapSource? Texture { get; private set; }
        public double Baseline { get; private set; }
        public double Fraction { get; private set; }
        private int length=-1;

        public void Prepare(ImageSource image,int percent)
        {
            if(percent==length) return;
            var source=Pixels(image);
            int width=source.PixelWidth, height=source.PixelHeight, stride=width*4;
            int offset=height*stride;
            byte[] buffer=ArrayPool<byte>.Shared.Rent(2*offset);
            try
            {
                // Keep the original in the upper half of a shared scratch buffer.
                // The lower half receives only the visible, vertically flipped strip.
                source.CopyPixels(buffer,stride,offset);
                int bottom=height;
                while(bottom>0 && !VisibleRow(buffer,offset+(bottom-1)*stride,stride)) bottom--;
                int rows=Min(bottom,(int)Ceiling(height*percent*.01));
                for(int y=0;y<rows;y++)
                {
                    double t=(y+.5)/rows;
                    int fade=(int)Round(256*(1-t)*(1-t)*(1+1.35*t));
                    int from=offset+(bottom-1-y)*stride, to=y*stride;
                    // Fade all four premultiplied channels identically, preserving
                    // holes and soft alpha edges without a per-frame opacity mask.
                    for(int j=0;j<stride;j++)
                        buffer[to+j]=(byte)((buffer[from+j]*fade+128)>>8);
                }
                Texture=rows>0 ? Frozen(BitmapSource.Create(width,rows,96,96,PixelFormats.Pbgra32,null,buffer,stride)) : null;
                Baseline=(double)bottom/height;
                Fraction=(double)rows/height;
                length=percent;
            }
            finally { ArrayPool<byte>.Shared.Return(buffer); }
        }

        private static bool VisibleRow(byte[] pixels,int start,int stride)
        {
            for(int i=start+3;i<start+stride;i+=4)
                if(pixels[i]>=8) return true;
            return false;
        }

        private static BitmapSource Pixels(ImageSource image)
        {
            if(image is BitmapSource source && Max(source.PixelWidth,source.PixelHeight)<=256)
                return source.Format==PixelFormats.Pbgra32 ? source
                    : new FormatConvertedBitmap(source,PixelFormats.Pbgra32,null,0);

            // Vector fallback artwork, or an unusually large custom icon.
            double scale=160/Max(image.Width,image.Height);
            int w=Max(1,(int)Round(image.Width*scale)), h=Max(1,(int)Round(image.Height*scale));
            var visual=new DrawingVisual();
            using(var ctx=visual.RenderOpen()) ctx.DrawImage(image,new Rect(0,0,w,h));
            var raster=new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);
            raster.Render(visual);
            return raster;
        }
    }
}
