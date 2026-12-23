using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using DotDock;

internal static class FrameCheck
{
    public static void Run()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        using var shell = new DesktopShell();
        var prefs=new Preferences { Options=new DockOptions{HoverDesktop=false}, Entries=[..DockEntry.Defaults(),..DockEntry.FromPaths([
            Environment.SystemDirectory,Path.Combine(Environment.SystemDirectory,"notepad.exe"),
            Path.GetFullPath("README.md")])] };
        var board=new Window { ShowActivated=false,Topmost=true,ShowInTaskbar=false,WindowStyle=WindowStyle.None,
            ResizeMode=ResizeMode.NoResize,Width=880,Height=152,Top=SystemParameters.WorkArea.Bottom-154,
            Left=SystemParameters.WorkArea.Width/2-440,Background=new LinearGradientBrush(Colors.MidnightBlue,Colors.SlateBlue,15)};
        board.Show();
        var clock=Stopwatch.StartNew();
        var process=Process.GetCurrentProcess();
        var waits=new List<double>();
        var brush=new List<double>();
        var center=new Point(-900,-900);
        double started=0, last=0, scale=1;
        int phase=0;
        Point Pointer()
        {
            double now=clock.Elapsed.TotalMilliseconds;
            started=now;
            double x=phase switch {
                0=>-600,
                1=>(now%1250)<606 ? 0 : -600,
                _=>Math.Sin(now*.006)*300
            };
            return center+new Vector(x*scale,0);
        }
        var w=new DockWindow(shell,prefs){ReadCursor=Pointer,DetectFullscreen=(_,_)=>false};
        app.MainWindow=w;
        w.Surface.FrameDrawn+=()=>
        {
            double now=clock.Elapsed.TotalMilliseconds;
            if(last>0) waits.Add(now-last);
            last=now;
            brush.Add(now-started);
        };
        static double P(List<double> nums,double p)=>nums.Count==0?0:nums.Order().ElementAt((int)((nums.Count-1)*p));
        async Task Measure(string label,int stage,int duration)
        {
            phase=stage;
            await Task.Delay(400);
            last=0;
            waits.Clear();
            brush.Clear();
            var time=process.TotalProcessorTime;
            var begin=clock.Elapsed.TotalMilliseconds;
            await Task.Delay(duration);
            double cpu=(process.TotalProcessorTime-time).TotalMilliseconds/(clock.Elapsed.TotalMilliseconds-begin);
            Console.WriteLine($"{label} frames={waits.Count} fps={1000/waits.Average():F1} interval p50={P(waits,.5):F2}ms p95={P(waits,.95):F2}ms max={waits.Max():F2}ms UI p50={P(brush,.5):F2}ms p95={P(brush,.95):F2}ms CPU={cpu:F2} core");
        }
        w.ContentRendered+=async (_,_)=>{
            try
            {
                scale=w.Surface.PixelScale;
                center=w.Surface.PointToScreen(new Point(w.Surface.ActualWidth/2,w.Surface.ActualHeight/2));
                await Task.Delay(300);
                Console.WriteLine($"WPF tier={RenderCapability.Tier>>16} scale={scale} refraction={w.CanRefract} entries={prefs.Entries.Length}");
                await Measure("idle",0,1900);
                await Measure("open+close",1,3750);
                await Measure("hover",2,2250);
                w.ApplyAppearance(prefs.Options,false);
                await Measure("hover plain",2,2100);
            }
            finally {board.Close();w.Close();}
        };
        app.Run(w);
    }
}
