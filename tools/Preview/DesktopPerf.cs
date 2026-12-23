using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DotDock;

// Use a synthetic pointer and a sample directory. No launch, desktop files,
// mouse movements or clipboard actions are involved in this measurement.
internal static class DesktopPerf
{
    public static void Run(bool fromOrb=false)
    {
        var root=Path.GetFullPath("artifacts/SampleDesktop");
        if(!Directory.Exists(root)) throw new InvalidOperationException("Run the desktop checks first.");
        var app=new Application{ShutdownMode=ShutdownMode.OnMainWindowClose};
        using var shell=new DesktopShell();
        var prefs=new Preferences{X=660,Y=720};
        var far=new Point(-800,-800);
        var cursor=far;
        var clock=Stopwatch.StartNew();
        bool armed=false;
        double start=0,shown=0,listed=0,ready=0,last=0,gap=0,expanded=0,lag=0;
        long alloc=0;
        Point Read()
        {
            if(armed && start==0)
            {
                start=last=clock.Elapsed.TotalMilliseconds;
                alloc=GC.GetAllocatedBytesForCurrentThread();
            }
            return cursor;
        }
        var w=new DockWindow(shell,prefs){ReadCursor=Read,DesktopRoot=root,DetectFullscreen=(_,_)=>false};
        app.MainWindow=w;
        void Frame(object? sender,EventArgs args)
        {
            if(!armed || start==0) return;
            var time=clock.Elapsed.TotalMilliseconds;
            gap=Math.Max(gap,time-last);
            last=time;
            if(expanded==0 && w.Surface.State.Open>=.99) expanded=time-start;
            if(w.DesktopPanel is not {IsLoaded:true,IsVisible:true} mini) return;
            if(shown==0) shown=time-start;
            if(ready!=0 || mini.ItemCount==0 || !mini.Tiles.IsArrangeValid || mini.Tiles.Children.Count<15) return;
            if(listed==0) listed=time-start;
            for(int i=0;i<15;i++)
            {
                var tile=mini.TileAt(i);
                var icon=(Image)((StackPanel)((Button)tile.Children[0]).Content).Children[0];
                if(icon.Source==null || !icon.IsArrangeValid) return;
            }
            ready=time-start;
        }
        w.ContentRendered+=async (_,_)=>{
            try
            {
                w.Surface.State.Pinned=!fromOrb;
                await Task.Delay(1750);
                var center=w.Surface.PointToScreen(new Point(w.Surface.ActualWidth*.5,w.Surface.ActualHeight*.5));
                CompositionTarget.Rendering+=Frame;
                var results=new double[7];
                for(int i=0;i<results.Length;i++)
                {
                    cursor=center;
                    start=shown=listed=ready=last=gap=expanded=0;
                    armed=true;
                    for(int j=0;j<180 && (ready==0 || clock.Elapsed.TotalMilliseconds-start<shown+265);j++) await Task.Delay(12);
                    armed=false;
                    if(ready<=0) throw new Exception("first viewport not ready");
                    results[i]=ready;
                    lag=Math.Max(lag,ready-expanded);
                    if(fromOrb) Console.WriteLine($"unfolding {expanded:F1} ms, post-expansion grid wait {ready-expanded:F1} ms");
                    Console.WriteLine($"open #{i+1}: show {shown:F1} ms, grid {listed:F1} ms, 15 icons {ready:F1} ms, longest rendering gap {gap:F1} ms, UI allocations {(GC.GetAllocatedBytesForCurrentThread()-alloc)/1024} KiB");
                    cursor=far;
                    for(int j=0;j<80 && (w.DesktopPanel!=null || (fromOrb && w.Surface.State.Open>0));j++) await Task.Delay(20);
                    if(w.DesktopPanel!=null) throw new Exception("panel stuck");
                    await Task.Delay(190);
                }
                Console.WriteLine($"first opening {results[0]:F1} ms; warm median {(results.Skip(1).Order().ElementAt(2)+results.Skip(1).Order().ElementAt(3))/2:F1} ms");
                if(fromOrb) Console.WriteLine($"max post-expansion wait {lag:F1} ms");
            }
            catch(Exception ex){Console.WriteLine(ex);Environment.ExitCode=1;}
            finally {CompositionTarget.Rendering-=Frame;w.Close();}
        };
        app.Run(w);
    }
}
