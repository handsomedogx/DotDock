using System;
using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DotDock;
using static System.Math;

internal static partial class Preview
{
    [STAThread]
    public static void Main(string[] args)
    {
        AppContext.SetSwitch("Switch.System.Windows.Input.Stylus.EnablePointerSupport",true);
        if (args is ["app-icon", var appId, var oldPath]) { CheckAppIcon(appId, oldPath); return; }
        if(Array.IndexOf(args,"actual-visibility")>=0) { ActualVisibility.Run(); return; }
        if (Array.IndexOf(args,"foreground") >= 0)
        {
            var prefs=Preferences.Load();
            var point=Placement.Restore(prefs)??new Point(SystemParameters.WorkArea.Width/2,SystemParameters.WorkArea.Height/2);
            var detector=new FullscreenDetector();
            Console.WriteLine($"Dock display: fullscreen only={detector.ShouldHide(point,false)}, including maximize={detector.ShouldHide(point,true)}, using saved settings={prefs.Options.FullscreenHide&&detector.ShouldHide(point,prefs.Options.MaximizeHide)}");
            return;
        }
        if (Array.IndexOf(args,"perf") >= 0) { FrameCheck.Run(); return; }
        if (Array.IndexOf(args,"desktop-perf") >= 0) { DesktopPerf.Run(Array.IndexOf(args,"orb")>=0); return; }
        if (Array.IndexOf(args,"desktop-transition") >= 0) { DesktopTransitionChecks.Run(); return; }
        if (Array.IndexOf(args,"hover") >= 0) { WindowChecks.Hover(Array.IndexOf(args,"lens")>=0); return; }
        if (Array.IndexOf(args,"window") >= 0) { WindowChecks.Run(); return; }
        if (Array.IndexOf(args,"startup") >= 0) { SettingsChecks.Startup(); return; }
        if (Array.IndexOf(args,"settings") >= 0) { SettingsChecks.Run(); return; }
        if (Array.IndexOf(args,"axis") >= 0) { AxisChecks.Run(); return; }
        if (Array.IndexOf(args,"desktop") >= 0) { DesktopChecks.Run(); return; }
        if (Array.IndexOf(args,"menu") >= 0) { MenuChecks.Run(); return; }
        Directory.CreateDirectory("artifacts");
        Check();
        EditChecks();
        OptionChecks.Run();
        AxisChecks.Logic();
        FanChecks();
        VisibilityChecks.Run();
        if (Array.IndexOf(args,"fan")>=0) { FanPreview(Array.IndexOf(args,"video")>=0);return; }
        if(Array.IndexOf(args,"check")>=0) return;
        if(Array.IndexOf(args,"edit")>=0) { EditPreview(Array.IndexOf(args,"video")>=0); return; }
        var pearl = new Pearl(256);
        Save(pearl.Render(3.7,Vector2.Zero),"artifacts/icon.png");
        var art = new DockPainter();
        var glass = new Glass();
        var background = MakeBackdrop(1600,800);
        var buffer = new int[Glass.Width*Glass.Height*4];
        background.CopyPixels(new Int32Rect(800-Glass.Width,400-Glass.Height,Glass.Width*2,Glass.Height*2),
                              buffer,Glass.Width*8,0);
        glass.Present(new GlassFilter().Develop(buffer,Glass.Width*2,Glass.Height*2));
        var state = new Motion();
        var away = new Point(-380,180);
        var centre = new Point(0,0);
        var hover = new Point(-118,-10);
        const int fps = 60;
        bool video = Array.IndexOf(args,"video")>=0;
        if (video) Directory.CreateDirectory("artifacts/frames");
        for (int f=0; f<fps*7; f++)
        {
            double t = (double)f / fps;
            var mouse = Blend(away,centre,.42,1.2,t);
            mouse = Blend(mouse,hover,1.77,2.54,t);
            mouse = Blend(mouse,new Point(190,-18),3.09,4.42,t);
            mouse = Blend(mouse,new Point(256,-10),4.9,5.35,t);
            mouse = Blend(mouse,new Point(395,-240),5.84,6.28,t);
            state.Step(1.0/fps,mouse);
            if (video) Save(Frame(art,glass,state,background,true), $"artifacts/frames/{f:D4}.png");
            if (f is 16 or 80 or 90 or 126 or 177 or 287 or 350 or 391 or 419)
                Save(Frame(art,glass,state,background,false),$"artifacts/frame{f}.png");
            if (f is 16 or 177)
                Save(Frame(art,new Glass(),state,null,false),$"artifacts/clear{f}.png");
        }
    }
    private static Point Blend(Point from, Point to, double start, double end, double t) =>
        from+(to-from)*Motion.Smooth(start,end,t);

    private static BitmapSource Frame(DockPainter art, Glass glass, Motion s, BitmapSource? bg, bool cursor)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            if (bg!=null) dc.DrawImage(bg,new Rect(0,0,bg.PixelWidth,800));
            else dc.DrawRectangle(Brushes.White,null,new Rect(0,0,1600,800));
            dc.PushTransform(new ScaleTransform(2,2));
            dc.PushTransform(new TranslateTransform((bg?.PixelWidth??1600)/4.0-Motion.Cx,200-Motion.Cy));
            art.Paint(dc,s,glass,2);
            if (cursor)
            {
                dc.PushTransform(new TranslateTransform(Motion.Cx+s.Pointer.X,Motion.Cy+s.Pointer.Y));
                var g = Geometry.Parse("M0 0 L.4 19.3 5.1 14.7 8.7 22.2 12.2 20.5 8.7 13.1 15.3 12.8 Z");
                dc.DrawGeometry(Brushes.Black,new Pen(Brushes.White,1.4){LineJoin=PenLineJoin.Round},g);
                dc.Pop();
            }
            dc.Pop();
            dc.Pop();
        }
        var bmp = new RenderTargetBitmap(bg?.PixelWidth??1600,800,96,96,PixelFormats.Pbgra32);
        bmp.Render(visual);
        return bmp;
    }

    // Generated test wallpaper. No screen capture or modifications to Explorer.
    private static BitmapSource MakeBackdrop(int w, int h)
    {
        var output = new int[w*h];
        for (int j=0,i=0;j<h;j++)
        for (int k=0;k<w;k++,i++)
        {
            double x = (double)k/w, y=(double)j/h;
            float G(double d, double width) => (float)Exp(-d*d/(width*width));
            double wave = .94+.28*Sin(x*5.1+.35)-.94*x;
            double y1 = y-wave;
            double y2 = y-(.39 + .35*Cos(5.1*x-.5)+.16*x);
            double y3 = y-(.75 + .87*Cos(2.3*x+1.45)+.75*x);
            Vector3 c = new Vector3(9,13,39) + new Vector3(38,34,98)*G(x-.17,.41)*G(y-.05,.65);
            c+=new Vector3(25,19,113)*G(y1,.54);
            c+=new Vector3(92,16,132)*G(y2,.21)*G(x-.69,.27);
            c+=new Vector3(100,93,191)*G(y1,.09)*G(x,.38);
            if (y1>0)
            {
                c=Vector3.Lerp(new Vector3(150,169,249),new Vector3(255,111,161),G(x-.58,.19))*
                    (.50f*G(y1,.29)+.51f*G(y1,.088))+new Vector3(25,13,79);
                c+=new Vector3(35,42,50)*G(y1,.016);
            }
            if (y2>0)
            {
                float a = G(x-.81,.42);
                float b = G(y2,.47);
                c=Vector3.Lerp(new Vector3(10,10,57),new Vector3(77,67,216),a*b);
                c+=new Vector3(29,104,141)*G(y2,.18)*a;
                c+=new Vector3(49,186,168)*G(y2,.025)*a;
                c+=new Vector3(225,62,106)*G(x-.4,.17)*G(y2,.14);
                c+=new Vector3(74,166,136)*G(x-.39,.18)*G(y2,.02);
            }
            if (y3 > 0)
            {
                c=Vector3.Lerp(new Vector3(51,93,209),new Vector3(4,10,39),G(y3-.37,.32));
                c+=new Vector3(107,123,138)*G(y3,.043)*G(x-.68,.41);
                c+=new Vector3(63,21,120)*G(x-.26,.27);
            }
            var col = Vector3.Clamp(c,Vector3.Zero,new Vector3(255));
            output[i] = ((int)col.X<<16) | ((int)col.Y<<8) | (int)col.Z;
        }
        return BitmapSource.Create(w,h,96,96,PixelFormats.Bgr32,null,output,w*4);
    }

    static void Check()
    {
        var s = new Motion();
        var far = new Point(-400,180);
        void Test(bool valid,string what) { if(!valid) throw new Exception(what); }
        void Run(int frames,Point pos) { for (int i=0;i<frames;i++) s.Step(1.0/60,pos); }
        Run(60,far);
        Test(s.Open==0 && !s.Contains(new Point(-48,0)),"idle bounds");
        Run(40,new Point());
        Test(s.Open==1 && s.Hit(new Point())==Motion.Core,"open");
        for (int i=0;i<s.Items.Count;i++)
        {
            var p=new Point(s.Slot(i),0);
            Run(28,p);
            Test(s.Hit(p)==i && s.Items[i].Focus>.95,"icon "+i);
        }
        Run(12,far);
        Test(s.Open==1,"hold");
        Run(16,far);
        Test(s.Open<1 && s.Open>0,"close");
        Run(48,new Point());
        Test(s.Open==1,"reverse");
        s.Pinned=true;
        Run(60,far);
        Test(s.Open==1,"pinned");
        s.Fold();
        Run(40,new Point());
        Test(s.Open==0,"fold");
        s.Anchor=new Point(233,6);
        Run(40,far);
        Run(40,s.Anchor);
        Test(s.Open==1 && s.TrayX+s.Width*.5<=s.AvailableHalf+.1 && s.Contains(s.Anchor),"edge");
        Run(40,far);
        Test(s.Open==0 && s.X==233,"return to anchor");
        Console.WriteLine("Motion checks passed.");
    }

    // Supply an installed application's ID and an obsolete executable path.
    // Neither launching the app nor reading the user's preferences is needed.
    private static void CheckAppIcon(string appId,string oldPath)
    {
        static BitmapSource Load(DockEntry entry)
        {
            var tile=new Motion([entry]).Items[0];
            return DockPainter.GetImageAsync(tile).GetAwaiter().GetResult() is BitmapSource {IsFrozen:true} icon
                ? icon : throw new InvalidOperationException("Expected an app bitmap, got a placeholder.");
        }
        static bool Same(BitmapSource a,BitmapSource b)
        {
            if(a.Format!=b.Format || a.PixelWidth!=b.PixelWidth || a.PixelHeight!=b.PixelHeight) return false;
            int stride=(a.PixelWidth*a.Format.BitsPerPixel+7)/8;
            var left=new byte[stride*a.PixelHeight];
            var right=new byte[left.Length];
            a.CopyPixels(left,stride,0);
            b.CopyPixels(right,stride,0);
            return left.AsSpan().SequenceEqual(right);
        }
        if(File.Exists(oldPath)) throw new InvalidOperationException("Supply a missing executable path.");
        var old=new DockEntry(null,oldPath,AppId:appId);
        var icon=Load(old);
        var local=old with {Path=Environment.ProcessPath,AppId="DotDock.NotInstalled_123456789abcd!App"};
        if(!Same(Load(local),Load(local with {AppId=null}))) throw new InvalidOperationException("Executable fallback failed.");
        var custom=old with {Artwork=Path.GetFullPath("Art/DotDock.ico")};
        if(!Same(Load(custom),Load(custom with {AppId=null}))) throw new InvalidOperationException("Custom artwork ignored.");
        Directory.CreateDirectory("artifacts");
        Save(icon,"artifacts/app-icon.png");
        Console.WriteLine($"Registered app icon {icon.PixelWidth} × {icon.PixelHeight}, executable fallback and custom artwork passed.");
    }

    static void Save(BitmapSource source, string file)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(source));
        using var stream = File.Create(file);
        enc.Save(stream);
    }
}
