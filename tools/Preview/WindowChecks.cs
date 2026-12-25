using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DotDock;

internal static class WindowChecks
{
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint SendMessageW(nint hwnd, int msg, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern bool GetWindowDisplayAffinity(nint hwnd, out uint affinity);
    public static void Hover(bool lens)
    {
        var app=new Application {ShutdownMode=ShutdownMode.OnMainWindowClose};
        using var shell=new DesktopShell();
        var work=System.Windows.Forms.Screen.PrimaryScreen!.WorkingArea;
        var prefs=new Preferences {X=work.Left+work.Width/2,Y=work.Top+work.Height/2,Refraction=lens};
        var board=new Window {Width=700, Height=200, ShowActivated=false, Topmost=true, ShowInTaskbar=false,
            Background=Brushes.Magenta, WindowStyle=WindowStyle.None, ResizeMode=ResizeMode.NoResize,
            WindowStartupLocation=WindowStartupLocation.CenterScreen};
        board.Show();
        Point away=new(-3000,-3000), cursor=away;
        var w=new DockWindow(shell,prefs){ReadCursor=()=>cursor,DetectFullscreen=(_,_)=>false};
        w.ContentRendered+=async (_,_)=>{
            try
            {
                await Task.Delay(450);
                var view=w.Surface;
                var s=view.State;
                Check(!s.Fan && !s.Vertical,"horizontal strip");
                var center=view.PointToScreen(new Point(view.ActualWidth/2,view.ActualHeight/2));
                var hwnd=new WindowInteropHelper(w).Handle;
                async Task Hold(string name,Point point,int index)
                {
                    cursor=center+(point-new Point())*view.PixelScale;
                    await Task.Delay(1300);
                    int frames=0, failures=0;
                    double width=s.IconRect(0).Width;
                    void Inspect(object? sender,EventArgs args)
                    {
                        frames++;
                        if(!w.IsVisible || s.Open!=1 || s.Hover!=index ||
                            Math.Abs(s.IconRect(0).Width-width)>.05 ||
                            (view.Glass.Image!=null)!=(lens && w.CanRefract) ||
                            !GetWindowDisplayAffinity(hwnd,out uint affinity) || affinity!=0) failures++;
                    }
                    CompositionTarget.Rendering+=Inspect;
                    try
                    {
                        using var bmp=new System.Drawing.Bitmap(16,16);
                        using var graphics=System.Drawing.Graphics.FromImage(bmp);
                        int min=256;
                        for(int i=0;i<40;i++)
                        {
                            await Task.Delay(125);
                            var box=s.IconRect(0);
                            int x=(int)(center.X+(box.X+box.Width/2)*view.PixelScale);
                            int y=(int)(center.Y+(box.Y+box.Height/2)*view.PixelScale);
                            graphics.CopyFromScreen(x-8,y-8,0,0,bmp.Size);
                            int visible=0;
                            for(int row=0;row<16;row++)
                            for(int col=0;col<16;col++)
                                if(bmp.GetPixel(col,row).G>60) visible++;
                            min=Math.Min(min,visible);
                        }
                        Console.WriteLine($"{name}: frames={frames}, unstable={failures}, 40 screen samples, min visible pixels={min}/256");
                        Check(frames>0 && failures==0 && min>128,name);
                    }
                    finally {CompositionTarget.Rendering-=Inspect;}
                }
                await Hold("orb rim",new Point(-22,0),Motion.Core);
                await Hold("icon center",new Point(s.Slot(0),0),0);
                await Hold("icon edge",new Point(s.Slot(0)+23,24),0);
                cursor=away;
                await Task.Delay(1300);
                Check(s.Open==0,"retract");
            }
            catch(Exception e) { Console.WriteLine(e); Environment.ExitCode=1; }
            finally { board.Close(); w.Close(); }
        };
        app.Run(w);
    }
    public static void Run()
    {
        var app = new Application { ShutdownMode=ShutdownMode.OnMainWindowClose };
        using var shell = new DesktopShell();
        var board = new Window { Width=680, Height=176, ShowActivated=false, Topmost=true, ShowInTaskbar=false,
            Background = new SolidColorBrush(Color.FromRgb(20,44,82)), WindowStyle=WindowStyle.None,
            ResizeMode=ResizeMode.NoResize, Left=SystemParameters.WorkArea.Width/2-340,Top=SystemParameters.WorkArea.Bottom-168 };
        board.Show();
        var prefs = new Preferences { Entries=[..DockEntry.Defaults(),new(null,@"C:\Demo\extra.lnk")] };
        int toggles=0;
        var sampleApp=new DockEntry(null,Environment.ProcessPath!,"Test running app");
        DockEntry[]? simulated=null;
        DockEntry[] Scan()
        {
            if(simulated!=null) return simulated;
            var apps=RunningApps.Read();
            Console.WriteLine($"Detected {apps.Length} running applications.");
            return [sampleApp,..apps];
        }
        var away=new Point(-9999,-9999);
        var cursor=away;
        var w = new DockWindow(shell,prefs){ReadCursor=()=>cursor,ReadRunningApps=Scan,ToggleIcons=()=>++toggles>0,DesktopRoot=System.IO.Path.GetFullPath("Art"),DetectFullscreen=(_,_)=>false};
        app.MainWindow = w;
        var init = shell.IconsVisible;
        bool testingQuit=false;
        w.ContentRendered += async (_,_) =>
        {
            try
            {
                await Task.Delay(300);
                var hwnd = new WindowInteropHelper(w).Handle;
                var surface = w.Surface;
                var c = surface.PointToScreen(new Point(surface.ActualWidth/2,surface.ActualHeight/2));
                nint Hit(int x,int y) => SendMessageW(hwnd,0x84,0,(((int)c.X+x)&65535) | (((int)c.Y+y)<<16));
                Console.WriteLine($"Window {w.ActualWidth} x {w.ActualHeight}, DPI {VisualTreeHelper.GetDpi(w).PixelsPerInchX}. " +
                    $"Lens available: {w.CanRefract}. Idle: {surface.State.Open}, hit centre/off: {Hit(0,0)}/{Hit(102,0)}.");
                Check(GetForegroundWindow()!=hwnd,"Unexpected activation");
                Check(Hit(0,0)==1 && Hit(0,132)==-1,"HTCLIENT / HTTRANSPARENT");
                var where = ((int)Math.Round(Motion.Cy*surface.PixelScale)<<16) | (int)Math.Round(Motion.Cx*surface.PixelScale);
                void Click(int modifiers=0)
                {
                    SendMessageW(hwnd,0x201,1,where);
                    SendMessageW(hwnd,0x202,modifiers,where);
                }
                cursor=c;
                Click();
                Check(!surface.State.Pinned,"a click must not pin");
                await Task.Delay(580);
                Check(toggles==1 && w.DesktopPanel==null,"single click toggles icons without opening panel");
                Click(8);
                Check(w.DesktopPanel!=null && toggles==1,"Ctrl+click opens mini desktop");
                Click();
                await Task.Delay(700);
                Check(toggles==2 && w.DesktopPanel==null,"click dismisses panel and toggles icons once");
                cursor=away;
                void TogglePin()=>w.Menu.Pin.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
                TogglePin();
                Check(surface.State.Pinned,"Pin menu");
                await Task.Delay(900);
                Check(surface.State.Open==1,"open");
                Check(Hit(126,0)==1,"expanded click");
                GetWindowDisplayAffinity(hwnd, out var affinity);
                Console.WriteLine($"Pinned: {surface.State.Open}, sampled: {surface.Glass.Image!=null}, affinity: {affinity}.");
                Check(!w.CanRefract || surface.Glass.Image!=null,"Expected glass sampling");
                if (surface.Glass.Image is { } sample)
                {
                    var buf = new int[1];
                    sample.CopyPixels(new Int32Rect(296,43,1,1),buf,4,0);
                    Console.WriteLine($"Test card pixel after lens: {buf[0]:X8}");
                    Check(((buf[0]>>16)&255) < 55 && ((buf[0]>>8)&255) < 77 && (buf[0]&255) < 120, "feedback detected");
                }
                cursor=new Point(c.X+surface.State.Slot(5)*surface.PixelScale,c.Y);
                await Task.Delay(350);
                int BackgroundRed()
                {
                    int[] pixel=new int[1];
                    surface.Glass.Image!.CopyPixels(new Int32Rect(296,43,1,1),pixel,4,0);
                    return (pixel[0]>>16)&255;
                }
                board.Background=Brushes.Red;
                int visibleSamples=0;
                for(int i=0;i<20;i++)
                {
                    await Task.Delay(65);
                    Check(surface.State.Open==1 && surface.State.Hover==5,"unstable stationary hover");
                    if(GetWindowDisplayAffinity(hwnd,out affinity) && affinity==0) visibleSamples++;
                }
                Check(visibleSamples==20,"capture exclusion during hover");
                if(w.CanRefract) Check(BackgroundRed()<55,"background resampled during hover");
                cursor=away;
                await Task.Delay(550);
                if(w.CanRefract) Check(BackgroundRed()>150,"pinned background did not refresh after leave");
                TogglePin();
                Check(!surface.State.Pinned,"Unpin menu");
                await Task.Delay(680);
                GetWindowDisplayAffinity(hwnd,out affinity);
                Console.WriteLine($"Collapsed: {surface.State.Open}, affinity: {affinity}, focus preserved: {GetForegroundWindow()!=hwnd}.");
                Check(affinity==0,"window affinity wasn't restored");
                Check(shell.IconsVisible==init,"Desktop changed");
                var drag = where + 45 - (50<<16);
                SendMessageW(hwnd,0x201,1,where);
                SendMessageW(hwnd,0x200,1,drag);
                SendMessageW(hwnd,0x202,0,drag);
                Check(toggles==2,"drag must not toggle icons");
                Check(prefs.X == (int)c.X + 45 && prefs.Y == (int)c.Y - 50 && !surface.State.Pinned, "drag");
                Console.WriteLine("Drag released and stored at expected position.");
                w.Recenter();
                SendMessageW(hwnd,0x204,2,where);
                SendMessageW(hwnd,0x205,0,where);
                await Task.Delay(320);
                Check(w.Menu.IsOpen,"right click did not open menu");
                var preview = new RenderTargetBitmap((int)w.Menu.ActualWidth*2,(int)w.Menu.ActualHeight*2,192,192,PixelFormats.Pbgra32);
                preview.Render(w.Menu);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(preview));
                System.IO.Directory.CreateDirectory("artifacts");
                using (var stream = System.IO.File.Create("artifacts/menu.png")) enc.Save(stream);
                var running=w.Menu.Running;
                running.IsSubmenuOpen=true;
                for(int i=0;i<100 && running.Items[0] is System.Windows.Controls.MenuItem {Icon:null};i++) await Task.Delay(50);
                await Task.Delay(500);
                var row=(System.Windows.Controls.MenuItem)running.Items[0];
                Check(row.IsVisible && row.ActualWidth>100 && row.Icon is System.Windows.Controls.Image {Source:not null},
                    "running app icon and submenu: "+row.Header);
                var popup=(System.Windows.Controls.Primitives.Popup)running.Template.FindName("PART_Popup",running);
                var child=(FrameworkElement)popup.Child;
                var shot=new RenderTargetBitmap((int)child.ActualWidth,(int)child.ActualHeight,96,96,PixelFormats.Pbgra32);
                shot.Render(child);
                var png=new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(shot));
                using(var stream=System.IO.File.Create("artifacts/running.png")) png.Save(stream);
                row.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
                Check(!row.IsEnabled && prefs.Entries![^1]==sampleApp,"pin and persist running app");
                running.IsSubmenuOpen=false;
                running.IsSubmenuOpen=true;
                for(int i=0;i<100 && running.Items[0] is System.Windows.Controls.MenuItem {Icon:null};i++) await Task.Delay(50);
                Check(running.Items[0] is System.Windows.Controls.MenuItem {IsEnabled:false,Icon:not null},"already pinned");
                running.IsSubmenuOpen=false;
                surface.State.Remove(surface.State.Items.Count-1);
                w.Menu.IsOpen=false;
                Console.WriteLine("Context menu opened. Motion enabled: "+!surface.State.Reduced);
                await Task.Delay(220);
                Check(!w.Menu.IsOpen,"menu did not dismiss");
                await Task.Delay(400);
                var state=surface.State;
                var second=new DockEntry(null,System.IO.Path.Combine(Environment.SystemDirectory,"cmd.exe"));
                simulated=[sampleApp,second,state.Items[^1].Entry];
                state.Pinned=true;
                w.ApplyAppearance(prefs.Options with {ShowRunningApps=true},prefs.Refraction);
                await Task.Delay(800);
                Check(state.FixedCount==8 && state.Items.Count==10 && state.Items[^2].Temporary &&
                    state.Slot(8)>0 && prefs.Entries!.Length==8,"temporary suffix excludes pinned apps");
                int tempPoint=where+(int)Math.Round((state.X+state.Slot(8))*surface.PixelScale);
                SendMessageW(hwnd,0x205,0,tempPoint);
                await Task.Delay(300);
                Check(w.Menu.IsOpen && w.Menu.PinEntry.IsVisible && !w.Menu.RemoveEntry.IsVisible,"temporary context menu");
                w.Menu.PinEntry.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
                w.Menu.IsOpen=false;
                Check(state.FixedCount==9 && prefs.Entries!.Length==9 && prefs.Entries[^1]==sampleApp &&
                    state.Items.Count==10 && state.Items[^1].Temporary,"pin one without persisting other apps");
                simulated=[];
                await Task.Delay(1900);
                Check(state.Items.Count==9 && state.Items[^1].Entry==sampleApp,"exit removes only unpinned apps");
                simulated=[second];
                await Task.Delay(1800);
                Check(state.Items.Count==10,"new window appears");
                w.ApplyAppearance(prefs.Options,prefs.Refraction);
                await Task.Delay(180);
                Check(state.Items.Count==9 && state.FixedCount==9,"disable clears temporary icons");
                state.Remove(8);
                state.Pinned=false;
                await Task.Delay(1100);
                Console.WriteLine("Running strip, pin, exit, refresh and disable passed.");
                string[] files = [Environment.ProcessPath!,AppContext.BaseDirectory,System.IO.Path.GetFullPath("README.md")];
                Check(await DropProbe.DropAsync(c, files),"OLE file drop");
                await Task.Delay(600);
                Check(prefs.Entries?.Length==11,"three entries persisted");
                Console.WriteLine("External OLE drop passed.");
                var s=surface.State;
                s.Pinned=true;
                int At(double dx,double dy=0)=>where+(int)Math.Round(dx*surface.PixelScale)+
                    ((int)Math.Round(dy*surface.PixelScale)<<16);
                void Sort(int i,int to)
                {
                    SendMessageW(hwnd,0x201,1,At(s.Slot(i)));
                    SendMessageW(hwnd,0x200,1,to);
                    Check(s.Sorting,"lift");
                    SendMessageW(hwnd,0x202,0,to);
                }
                Sort(4,At(s.Slot(1)));
                Check(s.Items[1].Entry.Path==files[0] && prefs.Entries![1]==s.Items[1].Entry,"dropped item reordering");
                await Task.Delay(340);
                Sort(1,At(s.Slot(1),-113));
                Check(s.Items.Count==10 && s.CanUndo && System.IO.File.Exists(files[0]),"remove reference only");
                await Task.Delay(400);
                s.Undo();
                Check(s.Items[1].Entry.Path==files[0],"restored item");
                await Task.Delay(450);
                string[] more=System.IO.Directory.GetFiles(System.IO.Path.GetFullPath("Art")).Take(6).ToArray();
                Check(await DropProbe.DropAsync(c,more) && s.Overflow,"multiple external drop");
                await Task.Delay(380);
                int initial=s.First;
                void Wheel(int delta,int msg=0x20a) => SendMessageW(hwnd,msg,delta<<16,(int)c.X|((int)c.Y<<16));
                Wheel(-120);
                Check(s.First==initial+1,"mouse wheel down");
                Wheel(-30); Wheel(-30); Wheel(-30); Wheel(-30);
                Check(s.First==initial+2,"precision wheel");
                Wheel(120);
                Check(s.First==initial+1,"mouse wheel up");
                Wheel(-120,0x20e);
                Check(s.First==initial && GetForegroundWindow()!=hwnd,"horizontal wheel and activation");
                Console.WriteLine("Native reorder, remove, wheel and horizontal scroll passed.");
                SendMessageW(hwnd,0x205,0,where);
                await Task.Delay(280);
                Check(w.Menu.IsOpen,"reopen the menu");
                w.Menu.Quit.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
                testingQuit=true;
            }
            catch(Exception e) { Console.WriteLine(e); Environment.ExitCode = 1; }
            finally { board.Close(); if(!testingQuit) w.Close(); }
        };
        app.Run(w);
        Console.WriteLine("Quit menu command shut down the dispatcher.");
    }

    private static void Check(bool valid,string detail)
    {
        if (!valid) throw new Exception(detail);
    }
}

