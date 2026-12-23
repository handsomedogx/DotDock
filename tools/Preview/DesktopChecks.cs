using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Interop;
using System.Windows.Input;
using DotDock;

internal static class DesktopChecks
{
    static void Require(bool test,string detail)
    {
        if(!test) throw new Exception(detail);
    }
    static void Click(Button button)=>button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    static async Task Until(Func<bool> test,string what)
    {
        for(int i=0;i<75;i++)
        {
            if(test()) return;
            await Task.Delay(40);
        }
        throw new Exception(what);
    }
    static void Capture(FrameworkElement element,string name)
    {
        var bitmap=new RenderTargetBitmap((int)Math.Round(element.ActualWidth*2),
            (int)Math.Round(element.ActualHeight*2),192,192,PixelFormats.Pbgra32);
        bitmap.Render(element);
        var enc=new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory("artifacts");
        using var stream=File.Create("artifacts/"+name+".png");
        enc.Save(stream);
    }

    public static void Run()
    {
        string root=Path.GetFullPath("artifacts/SampleDesktop");
        string directory=Path.Combine(root,"作品集");
        Directory.CreateDirectory(directory);
        Directory.CreateDirectory(Path.Combine(root,"照片"));
        Directory.CreateDirectory(Path.Combine(root,"项目资料"));
        foreach(string name in new[]{"壁纸.png","计划表.xlsx","灵感.md","演示文稿.pptx","游记.docx","四月.wav","安装说明.pdf","清单.txt","照片.jpg","草图.svg","城市.mp4","链接.url","相册.zip","封面.jpeg","笔记.txt"})
        {
            string path=Path.Combine(root,name);
            if(!File.Exists(path)) File.WriteAllBytes(path,[]);
        }
        File.Copy(Path.GetFullPath("Art/DotDock.ico"),Path.Combine(root,"DotDock.ico"),true);
        for(int i=0;i<40;i++)
        {
            var name=Path.Combine(root,$"资料-{i+1}.txt");
            if(!File.Exists(name)) File.WriteAllBytes(name,[]);
        }
        Require(Preferences.Parse("""{"Options":{"DesktopDelay":450,"HoverDesktop":true}}""").Options.DesktopDelay==0,"old preset migrated");
        Require(Preferences.Parse("""{"Options":{"DesktopDelay":450,"OpenWithDock":false}}""").Options.DesktopDelay==450,"explicit wait retained");
        var app=new Application {ShutdownMode=ShutdownMode.OnMainWindowClose};
        using var shell=new DesktopShell();
        bool full=false,max=false;
        var options=new DockOptions{MaximizeHide=false};
        var prefs=new Preferences{X=680,Y=84,Options=options};
        Point cursor=new(-9999,-9999);
        var w=new DockWindow(shell,prefs){ReadCursor=()=>cursor,DesktopRoot=root,
            DetectFullscreen=(_,includeMax)=>full || (max && includeMax)};
        var state=w.Surface.State;
        app.MainWindow=w;
        w.ContentRendered+=async (_,_)=>{
            try
            {
                await Task.Delay(420);
                Point Core()=>w.Surface.PointToScreen(new Point(w.Surface.ActualWidth/2,w.Surface.ActualHeight/2));
                var far=new Point(-9999,-9999);
                w.ApplyAppearance(options with {DesktopDelay=450},true);
                cursor=Core();
                await Until(()=>state.Open==1,"did not unfold");
                Require(w.DesktopPanel==null,"opened desktop too early");
                cursor=far;
                await Until(()=>state.Open==0,"did not fold");
                w.ApplyAppearance(options,true);
                cursor=Core();
                await Until(()=>state.Open>.16,"began unfolding");
                cursor=Core()+new Vector(64,0);
                await Until(()=>state.Open==1,"unfold");
                Require(w.DesktopPanel==null,"not on an ordinary dock icon");
                cursor=Core();
                await Until(()=>state.OverCore(state.Pointer),"move to center");
                Require(w.DesktopPanel!=null,"must open on reaching the center, without another wait");
                await Until(()=>w.DesktopPanel is {ItemCount:59},"desktop contents");
                var mini=w.DesktopPanel!;
                var b=mini.BoundsPixels;
                cursor=new Point(b.X+50,b.Y+135);
                await Task.Delay(750);
                Require(state.Open==1 && state.DesktopOpen && !state.Pinned,"held by panel");
                Capture(mini,"mini-desktop");
                Require(mini.ActualWidth==512 && mini.ActualHeight==435 && mini.FilteredCount==59 && mini.Scroller.ScrollableHeight>600,"fixed size + continuous list");
                void Roll(int delta)=>mini.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice,Environment.TickCount,delta){RoutedEvent=Mouse.PreviewMouseWheelEvent});
                void Hover(RadioButton chip)=>chip.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,Environment.TickCount){RoutedEvent=Mouse.MouseEnterEvent});
                var firstFolder=mini.TileAt(0);
                var dropPoint=firstFolder.TranslatePoint(new Point(35,35),mini.Sheet);
                Require(mini.BeginMove(mini.TileAt(4),dropPoint),"start drag before scroll");
                Require(firstFolder.Background!=Brushes.Transparent,"folder highlighted");
                mini.Scroller.ScrollToEnd();
                mini.UpdateLayout();
                await mini.FinishMove(dropPoint);
                Require(mini.ItemCount==59 && !mini.Sheet.IsMouseCaptured,"ignore recycled target");
                mini.Scroller.ScrollToTop();
                mini.UpdateLayout();
                await Task.Delay(120);
                Roll(-36);
                await Task.Delay(285);
                Require(mini.Scroller.VerticalOffset>0 && mini.Scroller.VerticalOffset<45,"precision scroll");
                Roll(-2400);
                await Task.Delay(650);
                Console.WriteLine($"Scrolled {mini.Scroller.VerticalOffset} / {mini.Scroller.ScrollableHeight}, tiles {mini.Tiles.Children.Count}, active {w.DesktopPanel!=null}, filtered {mini.FilteredCount}");
                await Until(()=>mini.Scroller.VerticalOffset>=mini.Scroller.ScrollableHeight-1,"reached last row");
                Require(mini.TileAt(58).IsVisible && mini.Tiles.Children.Count<36,"virtualized end");
                Capture(mini,"mini-end");
                for(int round=0;round<4;round++)
                {
                    Hover(mini.Folders); Hover(mini.Apps); Hover(mini.All); Hover(mini.Files);
                }
                Hover(mini.Apps);
                Require(mini.FilteredCount==1 && mini.Apps.IsChecked==true,"apps hover");
                Hover(mini.Files);
                Require(mini.FilteredCount==55 && mini.Files.IsChecked==true,"files hover");
                Hover(mini.Folders);
                await Task.Delay(200);
                Require(mini.Tiles.Children.Count==3,"folder filter");
                Capture(mini,"mini-folders");
                Hover(mini.All);
                Roll(-60);
                await Task.Delay(460);
                double oldOffset=mini.Scroller.VerticalOffset;
                Require(oldOffset>20,"partial scroll before entering folder");
                Click((Button)mini.TileAt(0).Children[0]);
                await Until(()=>mini.DirectoryPath!=root && mini.Hint.Text!="正在读取…","subfolder");
                int before=mini.ItemCount;
                var changeFile=Path.Combine(mini.DirectoryPath!,"watch-"+Guid.NewGuid().ToString("N")+".txt");
                File.WriteAllBytes(changeFile,[]);
                await Until(()=>mini.ItemCount==before+1,"watcher refresh");
                Click(mini.Back);
                await Until(()=>mini.ItemCount==59 && mini.All.IsChecked==true && Math.Abs(mini.Scroller.VerticalOffset-oldOffset)<1,"back navigation and scroll offset");
                Hover(mini.Folders);
                Hover(mini.All);
                await Task.Delay(200);
                Require(mini.Scroller.VerticalOffset==0 && mini.FilteredCount==59,"all hover reset");
                Click((Button)mini.TileAt(0).Children[1]);
                Require(prefs.Entries?.Length==9,"add from desktop");
                var firstTile=mini.TileAt(0);
                cursor=far;
                await Until(()=>w.DesktopPanel==null,"dismiss on leave");
                cursor=Core();
                await Until(()=>w.DesktopPanel!=null,"reopen during fade");
                await Task.Delay(290);
                Require(w.DesktopPanel==mini && mini.IsVisible && ReferenceEquals(firstTile,mini.TileAt(0)),"window and visible controls reused");
                Hover(mini.Folders);
                Click((Button)mini.TileAt(0).Children[0]);
                await Until(()=>mini.DirectoryPath!=root,"open subfolder before dismiss");
                cursor=far;
                await Until(()=>w.DesktopPanel==null && state.Open==0,"auto hide panel and dock");
                Console.WriteLine("Instant hover, fixed grid, continuous scroll, hover filtering, folders, refresh and dismissal passed.");
                w.ApplyAppearance(options with{HoverDesktop=false},true);
                cursor=Core();
                await Task.Delay(1200);
                Require(w.DesktopPanel==null && state.Open==1,"hover option");
                cursor=far;
                await Until(()=>state.Open==0,"close before switching to follow mode");
                w.ApplyAppearance(options with{OpenWithDock=true},true);
                cursor=Core();
                await Until(()=>state.Open>.2,"open shelf while switching to another icon");
                cursor=Core()+new Vector(-64,0);
                await Until(()=>w.DesktopPanel!=null,"follow dock on other icon");
                Require(w.DesktopPanel==mini && mini.DirectoryPath==root && mini.All.IsChecked==true && mini.Scroller.VerticalOffset==0,
                    "reopen restores root, filter and scroll");
                cursor=far;
                await Until(()=>w.DesktopPanel==null && state.Open==0,"leave follow mode");
                w.ApplyAppearance(options,true);
                cursor=Core();
                await Until(()=>w.DesktopPanel!=null,"desktop re-enable");
                full=true;
                await Until(()=>!w.IsVisible && w.DesktopPanel==null && state.Open==0,"fullscreen dismiss");
                cursor=far;
                full=false;
                await Until(()=>w.IsVisible,"fullscreen restore");
                max=true;
                await Task.Delay(460);
                Require(w.IsVisible,"maximized visible when maximize hiding is disabled");
                state.Pinned=true;
                w.ApplyAppearance(options with{MaximizeHide=true},true);
                await Until(()=>!w.IsVisible,"maximized hide opt-in");
                max=false;
                await Until(()=>w.IsVisible && state.Open==1 && state.Pinned,"pin restoration");
                full=true;
                w.ApplyAppearance(options with{FullscreenHide=false},true);
                await Task.Delay(400);
                Require(w.IsVisible,"fullscreen opt-out");
                Console.WriteLine("Fullscreen and maximized hide/show, settings and explicit pin restoration passed.");
                // Verify native monitor/frame measurements without taking over
                // the foreground or intercepting mouse input on the desktop.
                var surface=new Window{ WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,
                    AllowsTransparency=true,ShowInTaskbar=false,ShowActivated=false,Background=Brushes.Transparent,
                    Width=SystemParameters.PrimaryScreenWidth,Height=SystemParameters.PrimaryScreenHeight,Left=0,Top=0};
                surface.Show();
                try
                {
                    await Task.Delay(200);
                    var handle=new WindowInteropHelper(surface).Handle;
                    Require(FullscreenDetector.CoversMonitor(handle,Core(),false),"native fullscreen bounds");
                    surface.Height=SystemParameters.PrimaryScreenHeight*.72;
                    await Task.Delay(200);
                    Require(!FullscreenDetector.CoversMonitor(handle,Core(),false),"native non-fullscreen bounds");
                }
                finally { surface.Close(); }
                Console.WriteLine("Windows DWM fullscreen and partial-window measurements passed.");
            }
            catch(Exception e){Console.WriteLine(e);Environment.ExitCode=1;}
            finally {w.Close();}
        };
        app.Run(w);
    }
}
