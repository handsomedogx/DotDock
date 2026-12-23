using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static System.Math;

namespace DotDock;

internal sealed class DemoSurface : FrameworkElement
{
    private static readonly Lazy<BitmapSource> scene = new(Wallpaper);
    private readonly Motion state = new([]) { Pinned=true,AvailableHalf=311 };
    private readonly DockPainter painter = new();
    private readonly Glass glass = new();
    private readonly GlassFilter filter = new();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private double last, cachedScale, cachedWidth;
    private bool refraction=true;
    private double Scale => state.Fan ? 166/(state.TargetRadius+92) :
        Min(.82*state.Options.DockScale/100,(state.Vertical?154:465)/Max(144,state.SampleWidth));
    private Point Origin => state.Fan ? new Point(state.CornerSign.X>0?40:ActualWidth-40,
        state.CornerSign.Y>0?8+44*Scale:ActualHeight-8-44*Scale) :
        state.Vertical ? new Point(state.Flip?56:ActualWidth-56,ActualHeight*.5) : new Point(ActualWidth*.5,Middle);
    private const double Middle=81;

    public DemoSurface()
    {
        Loaded+=(_,_) =>
        {
            last=clock.Elapsed.TotalSeconds;
            CompositionTarget.Rendering+=Tick;
            UpdateBackdrop();
        };
        Unloaded+=(_,_)=>CompositionTarget.Rendering-=Tick;
        SizeChanged+=(_,_)=>UpdateBackdrop();
        MouseLeftButtonUp+=(_,e)=>
        {
            int index=state.Hit(Local(e.GetPosition(this)));
            if(index==Motion.Next || index==Motion.Prev) state.Scroll(index==Motion.Next?1:-1);
            else if(index>=0) EntryClicked?.Invoke(index);
            else ModeRequested?.Invoke(!state.Pinned);
        };
        MouseWheel+=(_,e)=>{ if(state.Overflow) state.Scroll(e.Delta>0?-1:1);e.Handled=true; };
    }
    public event Action<bool>? ModeRequested;
    public event Action<int>? EntryClicked;
    private Point Local(Point p)
    {
        var local=state.Axes(new Point((p.X-Origin.X)/Scale,(p.Y-Origin.Y)/Scale));
        local.X+=state.TrayX-state.X;
        return local;
    }
    public void Layout(DockEntry[] entries,int focus)
    {
        state.AdoptLayout(entries);
        if(focus>=0 && focus<entries.Length)
        {
            if(focus<state.First) state.Scroll(focus-state.First);
            else if(focus>=state.First+state.VisibleCount) state.Scroll(focus-state.First-state.VisibleCount+1);
        }
        DockPainter.PrepareVisible(state);
        UpdateBackdrop();
        InvalidateVisual();
    }
    public void Update(DockOptions options,bool lens,bool expanded,bool vertical,bool flip,Vector corner)
    {
        if(state.Vertical!=vertical || state.Flip!=(vertical&&flip) || state.CornerSign!=corner) cachedScale=0;
        state.Vertical=vertical;
        state.CornerSign=corner;
        state.Flip=vertical&&flip;
        state.Options=options;
        state.Reduced=options.ReduceMotion || !SystemParameters.ClientAreaAnimation;
        if(!expanded && state.Pinned) state.Fold();
        state.Pinned=expanded;
        refraction=lens && options.GlassOpacity>0;
        UpdateBackdrop();
        InvalidateVisual();
    }
    private void UpdateBackdrop()
    {
        if(!refraction) { glass.Clear(); cachedScale=0; return; }
        if(RenderSize.Width<10 || RenderSize.Height<10 || (cachedScale==Scale && cachedWidth==state.SampleWidth)) return;
        cachedScale=Scale;
        cachedWidth=state.SampleWidth;
        var bg=scene.Value;
        double px=bg.PixelWidth/RenderSize.Width,py=bg.PixelHeight/RenderSize.Height;
        if(state.Fan)
        {
            int side=(int)Round(Glass.FanSpan*px*Scale);
            int left=(int)Round((Origin.X+state.FanSample.X*Scale)*px-side*.5);
            int top=(int)Round((Origin.Y+state.FanSample.Y*Scale)*py-side*.5);
            int[] image=new int[bg.PixelWidth*bg.PixelHeight],crop=new int[side*side];
            bg.CopyPixels(image,bg.PixelWidth*4,0);
            for(int y=0;y<side;y++)
            for(int x=0;x<side;x++) crop[y*side+x]=image[Clamp(top+y,0,bg.PixelHeight-1)*bg.PixelWidth+Clamp(left+x,0,bg.PixelWidth-1)];
            glass.Present(filter.DevelopFan(crop,side));
            return;
        }
        int w=Min(bg.PixelWidth,(int)Round(state.SampleWidth*px*Scale));
        int h=(int)Round(Glass.Height*py*Scale);
        var buffer=new int[w*h];
        if(state.Vertical)
        {
            var source=new int[w*h];
            bg.CopyPixels(new Int32Rect((int)(Origin.X*px)-h/2,(bg.PixelHeight-w)/2,h,w),source,h*4,0);
            for(int y=0;y<h;y++)
            for(int x=0;x<w;x++) buffer[y*w+x]=source[x*h+y];
        }
        else bg.CopyPixels(new Int32Rect((bg.PixelWidth-w)/2,(int)(Middle*py)-h/2,w,h),buffer,w*4,0);
        glass.Present(filter.Develop(buffer,w,h));
    }
    private void Tick(object? sender,EventArgs args)
    {
        if (!IsVisible || Window.GetWindow(this)?.IsActive!=true) return;
        double now=clock.Elapsed.TotalSeconds;
        if(now-last < (IsMouseOver ? 1d/120 : 1d/40)) return;
        var p=Mouse.GetPosition(this);
        var local=Local(p);
        state.Step(Min(.05,now-last),IsMouseOver ? local : new Point(900,900));
        last=now;
        InvalidateVisual();
    }
    protected override void OnRender(DrawingContext dc)
    {
        var bounds=new Rect(RenderSize);
        dc.PushClip(new RectangleGeometry(bounds,19,19));
        dc.DrawImage(scene.Value,bounds);
        dc.PushTransform(new TranslateTransform(Origin.X,Origin.Y));
        dc.PushTransform(new ScaleTransform(Scale,Scale));
        var shift=state.Axes(new Point(state.TrayX-state.X,0));
        dc.PushTransform(new TranslateTransform(-Motion.Cx-shift.X,-Motion.Cy-shift.Y));
        painter.LabelDistance=Min(82,64/Scale);
        painter.Paint(dc,state,glass,VisualTreeHelper.GetDpi(this).DpiScaleX*Scale);
        dc.Pop(); dc.Pop(); dc.Pop(); dc.Pop();
    }

    // A synthetic wallpaper keeps the preview independent of the user's desktop.
    private static BitmapSource Wallpaper()
    {
        const int w=1000,h=364;
        var pixels=new int[w*h];
        static float Bloom(float d,float radius) => MathF.Exp(-d*d/(radius*radius));
        for(int col=0;col<w;col++)
        {
            float x=col/(float)w;
            float crest=.39f+.40f*MathF.Cos(x*5.8f+.56f);
            float fold=.66f+.34f*MathF.Sin(x*5.3f+2.37f);
            float lower=.94f-.34f*MathF.Cos(x*6.4f-.03f);
            float lilac=Bloom(x-.48f,.35f), sunset=Bloom(x-.81f,.23f);
            for(int row=0;row<h;row++)
            {
                float y=row/(float)h;
                float a=y-crest, b=y-fold, c=y-lower;
                var color=new System.Numerics.Vector3(33,46,138)
                    +new System.Numerics.Vector3(83,35,123)*lilac
                    +new System.Numerics.Vector3(151,49,94)*sunset
                    +new System.Numerics.Vector3(52,95,109)*Bloom(a,.17f);
                if(a>0)
                {
                    color=new System.Numerics.Vector3(39,34,138)
                        +new System.Numerics.Vector3(41,43,88)*Bloom(a,.49f)
                        +new System.Numerics.Vector3(71,60,78)*Bloom(a,.085f)
                        +new System.Numerics.Vector3(163,39,65)*sunset*Bloom(a,.44f)
                        +new System.Numerics.Vector3(96,105,36)*Bloom(a,.023f);
                }
                if(b>0)
                {
                    color=new System.Numerics.Vector3(23,25,113)
                        +new System.Numerics.Vector3(45,55,132)*Bloom(b,.36f)
                        +new System.Numerics.Vector3(123,112,67)*Bloom(b,.068f)
                        +new System.Numerics.Vector3(97,11,86)*sunset
                        +new System.Numerics.Vector3(42,165,105)*Bloom(b,.017f);
                }
                if(c>0)
                {
                    color=new System.Numerics.Vector3(29,41,152)
                        +new System.Numerics.Vector3(0,104,116)*Bloom(c,.23f)
                        +new System.Numerics.Vector3(83,100,86)*Bloom(c,.051f)
                        +new System.Numerics.Vector3(92,0,83)*sunset;
                }
                var rgb=System.Numerics.Vector3.Clamp(color,System.Numerics.Vector3.Zero,new System.Numerics.Vector3(255));
                pixels[row*w+col]=((int)rgb.X<<16)|((int)rgb.Y<<8)|(int)rgb.Z;
            }
        }
        var image=BitmapSource.Create(w,h,96,96,PixelFormats.Bgr32,null,pixels,w*4);
        image.Freeze();
        return image;
    }
}
