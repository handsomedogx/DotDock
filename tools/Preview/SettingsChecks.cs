using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Runtime.InteropServices;
using DotDock;

internal static class SettingsChecks
{
    [DllImport("user32.dll")] private static extern nint SendMessageW(nint hwnd,int msg,nint wParam,nint lParam);
    private static void Check(bool value,string what)
    {
        if(!value) throw new Exception(what);
    }
    private static void Capture(FrameworkElement element,string name)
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

    public static void Startup()
    {
        var app=new Application {ShutdownMode=ShutdownMode.OnExplicitShutdown};
        string path=@"Software\DotDock.Test."+Guid.NewGuid().ToString("N");
        var startup=new StartupRegistration(path);
        SettingsWindow Open(bool success=true)=>new(new DockOptions(),true,true,DockEntry.Defaults(),
            (_,_)=>{},(_,_,_)=>success,new Point(),startup);
        void Click(Button item)=>item.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        try
        {
            var panel=Open();
            Check(panel.Toggle("AutoStart").IsChecked==false,"startup default");
            panel.Toggle("AutoStart").IsChecked=true;
            Click(panel.Discard);
            Check(startup.TryRead(out var command) && command==null,"cancel startup");
            panel=Open();
            panel.Toggle("AutoStart").IsChecked=true;
            Click(panel.Save);
            Check(startup.TryRead(out command) && command==$"\"{Environment.ProcessPath}\"","startup executable");
            panel=Open(false);
            Check(panel.Toggle("AutoStart").IsChecked==true,"startup reopened");
            panel.Toggle("AutoStart").IsChecked=false;
            Click(panel.Save);
            Check(startup.TryRead(out var restored) && restored==command,"startup rollback");
            Click(panel.Discard);
            panel=Open();
            Click(panel.Reset);
            Check(panel.Toggle("AutoStart").IsChecked==false,"reset startup");
            Click(panel.Save);
            Check(startup.TryRead(out command) && command==null,"remove startup");
            Console.WriteLine("Startup settings checks passed.");
        }
        finally
        {
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKey(path,false);
            app.Shutdown();
        }
    }

    public static void Run()
    {
        var app=new Application {ShutdownMode=ShutdownMode.OnMainWindowClose};
        using var shell=new DesktopShell();
        var prefs=new Preferences();
        // Reset + save must never change the user's real Windows startup entry.
        var w=new DockWindow(shell,prefs){DetectFullscreen=(_,_)=>false,
            Startup=new StartupRegistration(@"Software\DotDock.Test."+Guid.NewGuid().ToString("N"))};
        app.MainWindow=w;
        app.DispatcherUnhandledException+=(_,args)=>{
            Console.WriteLine(args.Exception);
            Environment.ExitCode=1;
            args.Handled=true;
            app.Shutdown(1);
        };
        w.ContentRendered+=async (_,_)=>{
            try
            {
                await Task.Delay(450);
                var hwnd=new WindowInteropHelper(w).Handle;
                var menu=w.Menu;
                void Right(int x=0)
                {
                    int where=((int)(Motion.Cy*w.Surface.PixelScale)<<16) | (int)((Motion.Cx+x)*w.Surface.PixelScale);
                    SendMessageW(hwnd,0x205,0,where);
                }
                void Command(MenuItem item)=>item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                void Click(Button item)=>item.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                async Task<SettingsWindow> OpenPanel()
                {
                    Right();
                    await Task.Delay(300);
                    Check(menu.IsOpen,"right click");
                    if(prefs.Options.Palette==0) Capture(menu,"dot-menu");
                    Command(menu.Settings);
                    await Task.Delay(730);
                    Check(w.Panel?.IsVisible==true,"open settings");
                    return w.Panel!;
                }
                var panel=await OpenPanel();
                Capture(panel,"settings");
                panel.DesktopTab.IsChecked=true;
                await Task.Delay(300);
                Capture(panel,"desktop-settings");
                Check(panel.DesktopMode(0).IsChecked==true && panel.Draft.DesktopDelay==0,"instant by default");
                Check(panel.DesktopView(0).IsChecked==true && panel.CardSize(1).IsChecked==true &&
                    panel.DesktopSample.Columns==5 && panel.CardSizes.IsVisible && !panel.ListSizes.IsVisible,"default card preview");
                panel.CardSize(2).IsChecked=true;
                Check(panel.DesktopSample.Columns==4,"large cards preview");
                panel.DesktopView(1).IsChecked=true;
                panel.ListSize(0).IsChecked=true;
                panel.UpdateLayout();
                Capture(panel,"desktop-list-settings");
                Check(panel.DesktopSample.Columns==1 && !panel.CardSizes.IsVisible && panel.ListSizes.IsVisible &&
                    w.Surface.State.Options is {DesktopList:true,DesktopCardSize:2,DesktopListSize:0} &&
                    prefs.Options==new DockOptions(),"list preview without saving");
                panel.DesktopView(0).IsChecked=true;
                Check(panel.DesktopSample.Columns==4 && panel.CardSize(2).IsChecked==true,"remember card size");
                panel.DesktopView(1).IsChecked=true;
                Check(panel.ListSize(0).IsChecked==true,"remember list density");
                panel.Toggle("ShowRunningApps").IsChecked=true;
                Check(panel.Draft.ShowRunningApps && w.Surface.State.Options.ShowRunningApps,"running icons preview");
                panel.Toggle("ShowRunningApps").IsChecked=false;
                panel.DesktopMode(1).IsChecked=true;
                Check(panel.Draft.OpenWithDock,"follow dock");
                panel.DesktopMode(2).IsChecked=true;
                Check(panel.Toggle("MaximizeHide").IsChecked==true,"maximize hiding default");
                panel.Toggle("MaximizeHide").IsChecked=false;
                panel.Range("DesktopDelay").Value=650;
                Check(w.Surface.State.Options is {HoverDesktop:false,MaximizeHide:false,DesktopDelay:650},"desktop options");
                panel.InputTab.IsChecked=true;
                panel.SetAxis(false,false,new Vector(-1,1));
                await Task.Delay(620);
                Capture(panel,"fan-settings");
                panel.Toggle("CornerFan").IsChecked=false;
                Check(!w.Surface.State.Options.CornerFan,"toggle corners");
                panel.Toggle("CornerFan").IsChecked=true;
                panel.SetAxis(false,false,default);
                panel.LookTab.IsChecked=true;
                panel.Range("GlassOpacity").Value=0;
                panel.ShowMirrors(panel.Looks);
                panel.Toggle("Reflections").IsChecked=true;
                panel.Range("ReflectionOpacity").Value=66;
                panel.Range("ReflectionLength").Value=50;
                panel.Range("ReflectionGap").Value=3;
                await Task.Delay(480);
                Check(w.Surface.State.Options is { GlassOpacity:0,Reflections:true, ReflectionGap:3,ReflectionLength:50,ReflectionOpacity:66 },"mirror settings");
                Capture(panel,"mirrors");
                panel.IconsTab.IsChecked=true;
                await Task.Delay(450);
                Capture(panel,"icons");
                var editor=panel.Icons;
                Click(editor.BuiltinButton);
                editor.Builtin("terminal").IsChecked=false;
                editor.Builtin("web").IsChecked=false;
                await Task.Delay(520);
                Capture(panel,"builtins");
                Check(editor.Entries.Length==5 && w.Surface.State.Items.Count==7,"draft isolation");
                Click(editor.AddAll);
                Check(editor.Entries.Length==7,"restore all");
                Click(editor.BuiltinBack);
                editor.Edit(0);
                editor.AliasInput.Text="我的文件";
                editor.ItemSize.Value=105;
                editor.Reflect.IsChecked=false;
                await editor.SetImage(Path.GetFullPath("Art/DotDock.ico"));
                await Task.Delay(510);
                Check(editor.Entries[0] is {Alias:"我的文件",Size:105,Reflect:false,Artwork:not null},"custom artwork");
                Capture(panel,"icon-detail");
                Click(editor.Remove);
                Check(editor.Entries.Length==6,"remove in settings");
                Click(editor.Undo);
                Check(editor.Entries[0].Alias=="我的文件","undo in settings");
                panel.LookTab.IsChecked=true;
                panel.ColorChoice(1).IsChecked=true;
                panel.Range("OrbSize").Value=125;
                await Task.Delay(520);
                Check(w.Surface.State.Options.Palette==1 && prefs.Options.Palette==0,"preview draft");
                Capture(panel,"mint");
                panel.MotionTab.IsChecked=true;
                panel.Range("Magnification").Value=45;
                await Task.Delay(610);
                Capture(panel,"effects");
                panel.InputTab.IsChecked=true;
                panel.DirectionChoice(2).IsChecked=true;
                await Task.Delay(610);
                Check(w.Surface.State.Vertical,"vertical direction");
                Capture(panel,"direction");
                panel.Toggle("LockPosition").IsChecked=true;
                panel.Range("OpenDelay").Value=150;
                await Task.Delay(230);
                Capture(panel,"interaction");
                Click(panel.Discard);
                await Task.Delay(130);
                Check(w.Panel==null && !w.Surface.State.Vertical && w.Surface.State.Options==new DockOptions() && w.Surface.State.Items[0].Entry.Alias==null,"revert");
                panel=await OpenPanel();
                panel.DesktopTab.IsChecked=true;
                panel.CardSize(0).IsChecked=true;
                panel.DesktopView(1).IsChecked=true;
                panel.ListSize(2).IsChecked=true;
                panel.LookTab.IsChecked=true;
                panel.Range("DockScale").Value=120;
                panel.ColorChoice(2).IsChecked=true;
                panel.Toggle("Orbit").IsChecked=false;
                panel.Toggle("Lens").IsChecked=false;
                panel.IconsTab.IsChecked=true;
                editor=panel.Icons;
                editor.AddPaths([Path.GetFullPath("README.md"),AppContext.BaseDirectory]);
                editor.Edit(7);
                editor.AliasInput.Text="项目手册";
                editor.ItemSize.Value=90;
                await editor.SetImage(Path.GetFullPath("Art/DotDock.ico"));
                Click(editor.DetailBack);
                editor.Move(7,-1);
                Click(editor.BuiltinButton);
                editor.Builtin("web").IsChecked=false;
                panel.Toggle("Reflections").IsChecked=true;
                panel.Range("GlassOpacity").Value=0;
                Click(panel.Save);
                await Task.Delay(250);
                Check(w.Panel==null && prefs.Options is {DockScale:120,Palette:2,Orbit:false,
                    DesktopList:true,DesktopCardSize:0,DesktopListSize:2} && !prefs.Refraction,"save");
                var copy=JsonSerializer.Deserialize<Preferences>(JsonSerializer.Serialize(prefs))!;
                Check(copy.Options==prefs.Options,"roundtrip");
                Check(copy.Entries is {Length:8} && copy.Entries[5] is {Alias:"项目手册",Size:90,Artwork:not null} &&
                    w.Surface.State.Items[5].Entry==copy.Entries[5] && copy.Options.Reflections && copy.Options.GlassOpacity==0,"saved icon list");
                panel=await OpenPanel();
                Check(panel.Draft==copy.Options,"reopen");
                Check(panel.Icons.Entries[5].Label=="项目手册","icon roundtrip");
                panel.DesktopTab.IsChecked=true;
                Check(panel.DesktopView(1).IsChecked==true && panel.ListSize(2).IsChecked==true &&
                    panel.CardSize(0).IsChecked==true,"reopen both desktop sizes");
                Click(panel.Reset);
                Check(panel.DesktopView(0).IsChecked==true && panel.DesktopSample.Columns==5 &&
                    panel.ListSize(1).IsChecked==true,"reset desktop preview");
                Click(panel.Save);
                Check(prefs.Options==new DockOptions() && prefs.Refraction,"reset");
                Check(prefs.Entries!.Length==8 && prefs.Entries[5].Label=="项目手册","reset preserves icons");
                w.Surface.State.Pinned=true;
                await Task.Delay(650);
                Right(-124);
                await Task.Delay(330);
                Check(menu.RemoveEntry.IsVisible && menu.OpenEntry.IsVisible,"item menu context");
                Capture(menu,"item-menu");
                menu.IsOpen=false;
                await Task.Delay(120);
                menu.Placement=PlacementMode.AbsolutePoint;
                var work=SystemParameters.WorkArea;
                menu.HorizontalOffset=work.Right-3;
                menu.VerticalOffset=work.Bottom-4;
                Right(-124);
                await Task.Delay(300);
                var end=menu.PointToScreen(new Point(menu.ActualWidth,menu.ActualHeight));
                var dpi=VisualTreeHelper.GetDpi(menu);
                Check(end.X<=work.Right*dpi.DpiScaleX+2 && end.Y<=work.Bottom*dpi.DpiScaleY+2,"menu work area");
                menu.IsOpen=false;
                await Task.Delay(120);
                Console.WriteLine("Settings preview, icon editor, desktop options, reflections, five pages, cancellation, save, reopen, reset and item menu passed.");
            }
            catch(Exception e) { Console.WriteLine(e); Environment.ExitCode=1; }
            finally { w.Close(); }
        };
        app.Run(w);
    }
}
