using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DotDock;

internal static class MenuChecks
{
    [DllImport("user32.dll")] private static extern nint SendMessageW(nint hwnd,int msg,nint wParam,nint lParam);
    private static void Assert(bool test,string detail)
    {
        if(!test) throw new Exception(detail);
    }
    private static async Task Until(Func<bool> predicate,string detail)
    {
        for(int i=0;i<100;i++)
        {
            if(predicate()) return;
            await Task.Delay(35);
        }
        throw new Exception(detail);
    }
    private static void Shot(FrameworkElement element,string name)
    {
        if(element is MiniDesktop mini) element=mini.Sheet;
        var bitmap=new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth*2),
            (int)Math.Ceiling(element.ActualHeight*2),192,192,PixelFormats.Pbgra32);
        bitmap.Render(element);
        var enc=new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory("artifacts");
        using var output=File.Create("artifacts/"+name+".png");
        enc.Save(output);
    }

    public static void Run()
    {
        string root=Directory.CreateTempSubdirectory("DotDock-Menu-").FullName;
        var folder=Directory.CreateDirectory(Path.Combine(root,"项目资料")).FullName;
        string old=Path.Combine(root,"工作笔记.txt");
        string updated=Path.Combine(root,"旅行计划.txt");
        File.WriteAllText(old,"sample");
        File.WriteAllText(Path.Combine(root,"设计稿.png"),"");
        var app=new Application {ShutdownMode=ShutdownMode.OnMainWindowClose};
        using var shell=new DesktopShell();
        var prefs=new Preferences();
        var far=new Point(-9999,-9999);
        var cursor=far;
        DockEntry? launched=null;
        var w=new DockWindow(shell,prefs){LaunchDesktopItem=entry=>launched=entry,ReadCursor=()=>cursor,DesktopRoot=root,DetectFullscreen=(_,_)=>false};
        app.MainWindow=w;
        w.ContentRendered+=async (_,_)=>{
            try
            {
                await Task.Delay(360);
                var view=w.Surface;
                var state=view.State;
                cursor=view.PointToScreen(new Point(view.ActualWidth/2,view.ActualHeight/2));
                await Until(()=>w.DesktopPanel is {ItemCount:3},"waiting for root");
                var mini=w.DesktopPanel!;
                var menu=mini.Commands;
                var hwnd=new WindowInteropHelper(mini).Handle;
                // Simulate the shell operation entirely within the temporary directory.
                var toRecycle=Path.Combine(root,"阅读清单.txt");
                var recycled=Path.Combine(root,"新资料","阅读清单.txt");
                int recycleCalls=0;
                mini.RecycleItem=(owner,path)=>{
                    if(++recycleCalls!=1 || owner!=hwnd || path!=toRecycle) return "Unexpected recycle target";
                    File.Move(path,recycled);
                    return null;
                };
                Assert(ShellActions.ShowClassicMenu(hwnd,old,new Point(),queryOnly:true),"native file menu construction");
                Assert(ShellActions.ShowClassicMenu(hwnd,folder,new Point(),queryOnly:true),"native folder menu construction");
                var b=mini.BoundsPixels;
                var inside=new Point(b.Left+90,b.Top+175);
                cursor=inside;
                await Task.Delay(360);
                int Find(string path)=>Enumerable.Range(0,mini.FilteredCount)
                    .First(i=>((DesktopItem)mini.TileAt(i).DataContext).Path==path);
                async Task Right(string? file)
                {
                    cursor=inside;
                    await Until(()=>!mini.ContextActive,"previous interaction finished");
                    mini.UpdateLayout();
                    var tile=file==null?null:mini.TileAt(Find(file));
                    Point pos=tile==null ? mini.Tiles.PointToScreen(new Point(145,184)) :
                        tile.PointToScreen(new Point(40,tile.ActualHeight/2));
                    var client=pos-mini.PointToScreen(new Point());
                    int point=((int)client.X&65535)|((int)client.Y<<16);
                    SendMessageW(hwnd,0x204,2,point);
                    SendMessageW(hwnd,0x205,0,point);
                    await Until(()=>menu.IsOpen,"right-click registered");
                    await Task.Delay(240);
                    Assert(menu.Open.IsVisible==(file!=null) && menu.RefreshItems.IsVisible==(file==null),"menu context");
                    Assert(menu.OpenChatGPT.IsVisible==Directory.Exists(file),"ChatGPT action only for folders");
                    if(file==folder)
                    {
                        // The default bottom dock leaves too little space to open the full menu below the click.
                        var work=System.Windows.Forms.Screen.PrimaryScreen!.WorkingArea;
                        var top=menu.PointToScreen(new Point());
                        var end=menu.PointToScreen(new Point(menu.ActualWidth,menu.ActualHeight));
                        var row=menu.Actions.PointToScreen(new Point(0,menu.Actions.ActualHeight/2));
                        double scale=VisualTreeHelper.GetDpi(menu).DpiScaleX;
                        if(work.Right-pos.X>=end.X-top.X+16*scale)
                            Assert(row.X>pos.X && row.X-pos.X<44*scale,"folder actions beside the click");
                        if(end.Y-top.Y<=work.Height)
                        {
                            double nearest=Math.Clamp(pos.Y,work.Top+(row.Y-top.Y),work.Bottom-(end.Y-row.Y));
                            Assert(Math.Abs(row.Y-nearest)<12*scale,"folder actions at nearest visible click height");
                        }
                    }
                }
                void Action(MenuItem command)=>command.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                void Click(ButtonBase button)=>button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                async Task Prompt()
                {
                    await Until(()=>mini.PromptLayer.IsVisible,"prompt did not open");
                    await Task.Delay(210);
                }
                async Task SetName(string text)
                {
                    mini.Editor.Text=text;
                    Click(mini.ConfirmEdit);
                    await Until(()=>!mini.PromptLayer.IsVisible,"prompt did not submit");
                    await Task.Delay(420);
                }
                void Escape()=>mini.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
                    PresentationSource.FromVisual(mini),Environment.TickCount,Key.Escape){RoutedEvent=Keyboard.PreviewKeyDownEvent});
                async Task DragToBin(string source,bool outside=false,bool confirm=false)
                {
                    mini.UpdateLayout();
                    var bin=mini.RecycleBin;
                    var normal=bin.Background;
                    var point=bin.TranslatePoint(new Point(bin.ActualWidth/2,bin.ActualHeight/2),mini.Sheet);
                    Assert(mini.BeginMove(mini.TileAt(Find(source)),point),"start recycle drag");
                    mini.UpdateLayout();
                    Assert(bin.Background!=normal && !mini.PromptLayer.IsVisible,"bin highlighted before release");
                    if(outside)
                    {
                        Escape();
                        Assert(!mini.Sheet.IsMouseCaptured && bin.Background==normal && !mini.PromptLayer.IsVisible,"escape cancels drag");
                        Assert(mini.BeginMove(mini.TileAt(Find(source)),point),"restart recycle drag");
                    }
                    if(!outside && source==old) Shot(mini,"mini-bin-drag");
                    await mini.FinishMove(outside?new Point(1,1):point);
                    Assert(bin.Background==normal && !mini.Sheet.IsMouseCaptured && !mini.DragIcon.IsVisible,"release recycle drag");
                    if(!outside)
                    {
                        await Prompt();
                        Assert(mini.PromptText.Text.Contains(Path.GetFileName(source)) && mini.CancelEdit.IsFocused &&
                            mini.PromptText.Text.Contains("及全部内容")==Directory.Exists(source) &&
                            Path.Exists(source),"confirm the dragged item with cancel focused");
                        if(source==old) Shot(mini,"mini-bin-confirm");
                        Assert(recycleCalls==0,"release alone never recycles");
                        if(confirm)
                        {
                            int count=mini.ItemCount;
                            Click(mini.ConfirmEdit);
                            await Until(()=>!mini.PromptLayer.IsVisible && mini.ItemCount==count-1,"refresh after confirmed recycle");
                            Assert(recycleCalls==1 && !File.Exists(source) && File.Exists(recycled) && launched==null,
                                "confirmed only the dragged file");
                            return;
                        }
                        if(Directory.Exists(source)) Escape();
                        else Click(mini.CancelEdit);
                    }
                    Assert(!mini.PromptLayer.IsVisible && Path.Exists(source) && launched==null && w.DesktopPanel==mini,
                        "cancelled or missed drop keeps item and never opens the bin");
                }
                await DragToBin(old,outside:true);
                await DragToBin(old);
                await Right(old);
                Shot(menu,"mini-item-menu");
                cursor=far;
                await Task.Delay(600);
                Assert(w.DesktopPanel==mini && state.Open==1,"menu lifetime");
                cursor=inside;
                Action(menu.Pin);
                await Until(()=>state.DesktopIndex(old)>=0,"pin");
                await Right(old);
                Assert((string)menu.Pin.Header=="从 Dock 移除","remove pin caption");
                Click(menu.Rename);
                await Prompt();
                Assert(mini.Editor.Text=="工作笔记.txt" && mini.Editor.SelectedText=="工作笔记","rename selection");
                Shot(mini,"mini-rename");
                mini.Editor.Text="设计稿.png";
                Click(mini.ConfirmEdit);
                await Until(()=>mini.PromptError.IsVisible,"duplicate name warning");
                Assert(File.ReadAllText(old)=="sample","original file preserved");
                await SetName("旅行计划");
                Assert(File.ReadAllText(updated)=="sample" && state.DesktopIndex(updated)>=0,"renamed file link");
                await Right(updated);
                Click(menu.Recycle);
                await Prompt();
                Assert(mini.PromptText.Text.Contains("旅行计划.txt"),"correct recycle confirmation");
                Click(mini.CancelEdit);
                Assert(File.Exists(updated),"cancel kept the file");
                await Right(updated);
                Action(menu.Pin);
                await Until(()=>state.DesktopIndex(updated)<0,"unpin");
                Assert(File.Exists(updated),"unpin kept the file");
                await Right(null);
                Shot(menu,"mini-blank-menu");
                Click(menu.ByDate);
                await Until(()=>prefs.DesktopSort==2,"sort order");
                await Right(null);
                Action(menu.NewFolder);
                await Prompt();
                await SetName("新资料");
                Assert(Directory.Exists(Path.Combine(root,"新资料")),"create folder");
                await Right(null);
                Action(menu.NewText);
                await Prompt();
                await SetName("阅读清单");
                Assert(File.Exists(Path.Combine(root,"阅读清单.txt")),"create text file");
                await Right(folder);
                Assert(menu.Paste.IsVisible,"paste inside folder");
                menu.IsOpen=false;
                await Task.Delay(350);
                Click(mini.MoreActions);
                await Until(()=>menu.IsOpen && menu.SortOptions.IsVisible,"ellipsis menu");
                menu.IsOpen=false;
                await Task.Delay(350);
                async Task Drag(string source,string destination,bool cancel=false)
                {
                    mini.UpdateLayout();
                    var target=mini.TileAt(Find(destination));
                    var point=target.TranslatePoint(new Point(35,target.ActualHeight/2),mini.Sheet);
                    Assert(mini.BeginMove(mini.TileAt(Find(source)),point),"start moving");
                    Assert(mini.DragIcon.IsVisible && mini.ContextActive,"drag feedback");
                    await mini.FinishMove(cancel?new Point(1,1):point);
                    Assert(!mini.DragIcon.IsVisible && !mini.Sheet.IsMouseCaptured,"release drag");
                    await Task.Delay(260);
                }
                string other=Path.Combine(root,"新资料");
                await Drag(updated,folder,true);
                await Drag(folder,folder);
                await Drag(updated,Path.Combine(root,"设计稿.png"));
                Assert(File.Exists(updated) && Directory.Exists(folder),"cancel, self and non-folder");
                string conflict=Path.Combine(other,Path.GetFileName(updated));
                File.WriteAllText(conflict,"keep");
                await Drag(updated,other);
                Assert(File.ReadAllText(updated)=="sample" && File.ReadAllText(conflict)=="keep","no overwrite");
                Assert(state.AddDesktopItem(updated),"pin before move");
                await Drag(updated,folder);
                string moved=Path.Combine(folder,Path.GetFileName(updated));
                Assert(!File.Exists(updated) && File.ReadAllText(moved)=="sample" &&
                    state.DesktopIndex(moved)>=0 && mini.ItemCount==4,"file move and pin");
                w.ApplyAppearance(prefs.Options with {DesktopList=true,DesktopListSize=0},true);
                await DragToBin(folder);
                await Drag(folder,other);
                string nested=Path.Combine(other,Path.GetFileName(folder),Path.GetFileName(updated));
                Assert(!Directory.Exists(folder) && File.ReadAllText(nested)=="sample" &&
                    state.DesktopIndex(nested)>=0 && mini.ItemCount==3,"folder move and nested pin");
                await DragToBin(toRecycle,confirm:true);
                Console.WriteLine("Mini desktop drop targets, recycle confirmation, cancellation, collisions, moves and pinned paths passed.");
                await Right(other);
                Action(menu.Open);
                await Until(()=>launched?.Path==other && w.DesktopPanel==null,"open folder externally");
                cursor=far;
                await Until(()=>state.Open==0,"automatic retraction restored");
                Console.WriteLine("Right-click item/folder/blank, outside hover, pin, rename, collision, recycle cancellation, sort, create, open folder, ellipsis and retraction passed.");
            }
            catch(Exception ex){Console.WriteLine(ex);Environment.ExitCode=1;}
            finally {w.Close();}
        };
        app.Run(w);
    }
}
