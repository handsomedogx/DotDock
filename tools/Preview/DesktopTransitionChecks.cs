using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using DotDock;
using Screen=System.Windows.Forms.Screen;

// Drive the real windows with a synthetic pointer. All coordinates below are
// screen pixels, including the native bounds that clip the animated sheet.
internal static class DesktopTransitionChecks
{
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left,Top,Right,Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd,out NativeRect rect);

    private static void Require(bool test,string detail)
    {
        if(!test) throw new InvalidOperationException(detail);
    }

    private static async Task Until(Func<bool> done,string detail)
    {
        for(int i=0;i<200;i++)
        {
            if(done()) return;
            await Task.Delay(20);
        }
        throw new TimeoutException(detail);
    }

    private static Point Pearl(DockView view)
    {
        var state=view.State;
        var offset=state.Axes(new Point(state.X,state.Y));
        var dpi=VisualTreeHelper.GetDpi(view);
        return view.PointToScreen(new Point(view.ActualWidth/2+offset.X*view.PixelScale/dpi.DpiScaleX,
                                            view.ActualHeight/2+offset.Y*view.PixelScale/dpi.DpiScaleY));
    }

    private readonly record struct Sample(double Zoom,Point Pearl,Point First,Point Last,Rect Window);

    private static Sample Capture(DockView view,MiniDesktop mini)
    {
        var sheet=mini.Sheet;
        GetWindowRect(new WindowInteropHelper(mini).Handle,out var r);
        var window=new Rect(new Point(r.Left,r.Top),new Point(r.Right,r.Bottom));
        window.Inflate(1,1); // Round-off at fractional DPI.
        return new Sample(mini.Zoom.ScaleX,Pearl(view),sheet.PointToScreen(default),
            sheet.PointToScreen(new Point(sheet.ActualWidth,sheet.ActualHeight)),window);
    }

    private static void CheckPath(string name,List<Sample> samples,Sample full,bool opening)
    {
        double previous=opening?0:1;
        bool nearPearl=false,midway=false;
        foreach(var frame in samples)
        {
            double z=frame.Zoom;
            var stage=$"{name} at scale {z:F3}";
            Require(opening?z>=previous-.001:z<=previous+.001,$"{stage} reversed direction");
            previous=z;
            nearPearl|=z<.25;
            midway|=z is >.25 and <.8;
            Point Project(Point p)=>frame.Pearl+(p-frame.Pearl)*z;
            Require((frame.First-Project(full.First)).Length<3 && (frame.Last-Project(full.Last)).Length<3,
                $"{stage} did not scale about the pearl at {frame.Pearl}, sheet {frame.First} to {frame.Last}");
            Require(frame.Window.Contains(frame.First) && frame.Window.Contains(frame.Last),
                $"{stage} clipped by HWND {frame.Window}, sheet {frame.First} to {frame.Last}");
        }
        Require(nearPearl && midway,$"{name} missed the pearl or intermediate sizes ({samples.Count} samples)");
    }

    public static void Run()
    {
        var root=Directory.CreateDirectory(Path.GetFullPath("artifacts/TransitionDesktop")).FullName;
        var app=new Application{ShutdownMode=ShutdownMode.OnMainWindowClose};
        using var shell=new DesktopShell();
        var prefs=new Preferences{Refraction=false,Options=new DockOptions{Speed=60,CloseDelay=0}};
        var far=new Point(-9999,-9999);
        var cursor=far;
        var w=new DockWindow(shell,prefs){ReadCursor=()=>cursor,DesktopRoot=root,DetectFullscreen=(_,_)=>false};
        app.MainWindow=w;
        var view=w.Surface;
        var state=view.State;
        async Task Check(string name,int direction,int x,int y,bool retractDock=false)
        {
            prefs.X=x;
            prefs.Y=y;
            w.ApplyAppearance(prefs.Options with{Direction=direction},false);
            await Until(()=>state.Open==1 && view.IsArrangeValid,$"{name} dock did not unfold");
            await Task.Delay(100);
            Require(state.Vertical==(direction==2) && state.Fan==(direction==0),$"{name} placement");
            MiniDesktop? panel=null;
            var opening=new List<Sample>();
            var closing=new List<Sample>();
            void Frame(object? sender,EventArgs args)
            {
                panel??=w.DesktopPanel;
                if(panel is not {IsLoaded:true,IsVisible:true,IsArrangeValid:true} || !panel.Sheet.IsArrangeValid) return;
                (panel.Ending?closing:opening).Add(Capture(view,panel));
            }
            CompositionTarget.Rendering+=Frame;
            try
            {
                cursor=Pearl(view);
                await Until(()=>panel is {IsLoaded:true,IsVisible:true},$"{name} panel not shown");
                var mini=panel!;
                // Use the settled geometry as the reference even when a small
                // work area has scaled the design-size Viewbox down.
                await Until(()=>mini.Zoom.ScaleX==1 && mini.Sheet.Opacity==1 &&
                    (state.Reduced || opening.Exists(s=>s.Zoom<.8)),$"{name} panel did not finish opening");
                var full=Capture(view,mini);
                var size=full.Last-full.First;
                double scale=size.X/512;
                var bounds=mini.BoundsPixels;
                Require(scale>0 && Math.Abs(size.Y-435*scale)<3 &&
                    (full.First+new Vector(15,11)*scale-bounds.TopLeft).Length<3 &&
                    (full.Last-new Vector(15,19)*scale-bounds.BottomRight).Length<3,
                    $"{name} final sheet {full.First} to {full.Last} misaligned with {bounds}");
                if(retractDock) state.Pinned=false;
                cursor=far;
                await Until(()=>!mini.IsVisible,$"{name} panel did not hide");
                Require(w.DesktopPanel==null && !state.DesktopOpen,$"{name} panel stayed active");
                if(!state.Reduced)
                {
                    CheckPath(name+" opening",opening,full,true);
                    CheckPath(name+" closing",closing,full,false);
                    if(retractDock) Require(closing.Exists(s=>(s.Pearl-full.Pearl).Length>5),
                        "Edge case did not exercise a moving pearl");
                }
                Console.WriteLine($"{name} passed: {(state.Reduced?"reduced motion endpoints":$"{opening.Count} opening and {closing.Count} closing samples")}");
            }
            finally {CompositionTarget.Rendering-=Frame;}
        }
        w.ContentRendered+=async (_,_)=>{
            try
            {
                state.Pinned=true;
                var area=Screen.PrimaryScreen!.WorkingArea;
                await Check("horizontal",1,area.Left+area.Width/2,area.Bottom-74);
                await Check("vertical",2,area.Left+64,area.Top+area.Height/2);
                await Check("corner fan",0,area.Right-52,area.Top+52);
                await Check("moving pearl",1,area.Left+55,area.Bottom-74,retractDock:true);
            }
            catch(Exception e){Console.WriteLine(e);Environment.ExitCode=1;}
            finally {w.Close();}
        };
        app.Run(w);
    }
}
