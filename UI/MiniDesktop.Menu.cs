using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace DotDock;

internal sealed partial class DesktopFlyout : ContextMenu
{
    public DesktopFlyout()=>InitializeComponent();
}

internal partial class MiniDesktop
{
    private enum Edit { Rename, NewFolder, NewText, Recycle }
    private DesktopFlyout? flyout;
    private DesktopFlyout menu
    {
        get
        {
            if(flyout==null)
            {
                flyout=new DesktopFlyout();
                WireFlyout(flyout);
            }
            return flyout;
        }
    }
    internal DesktopFlyout Commands=>menu;
    internal Func<nint,string,string?> RecycleItem {get;set;}=DesktopOperations.Recycle;
    private DesktopItem? selected;
    private Point nativePoint;
    private Cell? highlighted;
    private Edit editing;
    private string promptDirectory="";
    private bool working,ignoreEscape;
    private long holdUntil;
    private int toastId;
    private nint Handle=>new WindowInteropHelper(this).Handle;
    private string DirectoryHere=>root??DesktopCatalog.DesktopPath;
    private bool InPrompt=>PromptLayer.Visibility==Visibility.Visible;
    private bool BlockInput=>working || movingItem!=null || InPrompt || flyout?.IsOpen==true;
    internal bool ContextActive
    {
        get
        {
            if(ignoreEscape && !Placement.EscapeHeld()) ignoreEscape=false;
            return BlockInput || ignoreEscape || Environment.TickCount64<holdUntil;
        }
    }

    private void InitializeMenu()
    {
        SourceInitialized+=(_,_)=>HwndSource.FromHwnd(Handle)!.AddHook(MenuMessage);
        MoreActions.Click+=(_,_)=>ShowCommands(null,MoreActions.TranslatePoint(new Point(0,MoreActions.ActualHeight),this));
        CancelEdit.Click+=(_,_)=>EndPrompt();
        ConfirmEdit.Click+=async (_,_)=>await Confirm();
    }

    private void WireFlyout(DesktopFlyout menu)
    {
        menu.CustomPopupPlacementCallback=PlaceBesidePointer;
        menu.Opened+=(_,_)=>{
            if(reduced || menu.Template.FindName("Sheet",menu) is not Grid sheet) return;
            sheet.RenderTransform=new ScaleTransform();
            sheet.RenderTransform.BeginAnimation(ScaleTransform.ScaleXProperty,Ease(.945,1,145));
            sheet.RenderTransform.BeginAnimation(ScaleTransform.ScaleYProperty,Ease(.945,1,145));
            sheet.BeginAnimation(OpacityProperty,Ease(.25,1,120));
        };
        menu.Closed+=(_,_)=>{
            ReleaseInteraction();
            if(highlighted!=null) highlighted.Background=Brushes.Transparent;
            highlighted=null;
        };

        menu.Open.Click+=(_,_)=>RunAction(()=>{if(selected!=null) OpenPath(selected.Path);});
        menu.OpenChatGPT.Click+=(_,_)=>RunAction(()=>{
            if(selected is not { IsFolder:true }) return;
            if(ShellActions.OpenInChatGPT(selected.Path)) finish(null);
            else ToastMessage("无法打开，请检查文件夹和 ChatGPT 安装");
        });
        menu.Pin.Click+=(_,_)=>RunAction(ToggleDock);
        menu.Cut.Click+=(_,_)=>RunAction(()=>SetClipboard(true));
        menu.Copy.Click+=(_,_)=>RunAction(()=>SetClipboard(false));
        menu.CopyPath.Click+=(_,_)=>RunAction(()=>Report(DesktopClipboard.PutPath(selected?.Path??DirectoryHere),"已复制路径"));
        menu.Paste.Click+=(_,_)=>RunAction(PasteHere);
        menu.Rename.Click+=(_,_)=>RunAction(()=>BeginPrompt(Edit.Rename,menu.Thumb.Source));
        menu.Recycle.Click+=(_,_)=>RunAction(()=>BeginPrompt(Edit.Recycle,menu.Thumb.Source));
        menu.NewFolder.Click+=(_,_)=>RunAction(()=>BeginPrompt(Edit.NewFolder));
        menu.NewText.Click+=(_,_)=>RunAction(()=>BeginPrompt(Edit.NewText));
        menu.RefreshItems.Click+=(_,_)=>RunAction(RefreshManually);
        menu.Reveal.Click+=(_,_)=>RunAction(()=>{
            if(selected==null) OpenPath(DirectoryHere);
            else if(ShellActions.Reveal(selected.Path)) finish(null);
            else ToastMessage("无法定位项目，请检查原路径");
        });
        menu.Details.Click+=(_,_)=>RunAction(()=>{
            if(!ShellActions.Properties(0,selected?.Path??DirectoryHere)) ToastMessage("无法打开属性");
        });
        menu.More.Click+=(_,_)=>RunAction(()=>{
            if(selected!=null && !ShellActions.ShowClassicMenu(Handle,selected.Path,nativePoint))
                ToastMessage("无法打开 Windows 菜单");
        });
        menu.ByName.Click+=(_,_)=>RunAction(()=>Sort(0));
        menu.ByType.Click+=(_,_)=>RunAction(()=>Sort(1));
        menu.ByDate.Click+=(_,_)=>RunAction(()=>Sort(2));
    }

    // The hover window need not be focused. Resolve the target from the actual
    // button-up position, including padding, rather than the last hover state.
    private nint MenuMessage(nint hwnd,int msg,nint wParam,nint lParam,ref bool handled)
    {
        // The animation can cross the dock. Leave the pearl and app icons
        // clickable while the panel passes over them.
        if(msg==0x84) // WM_NCHITTEST uses signed screen coordinates.
        {
            var screen=new Point((short)(lParam.ToInt64() & 0xffff),(short)(lParam.ToInt64() >> 16));
            if(!IsMouseCaptureWithin && (ending || !BoundsPixels.Contains(screen)))
            {
                handled=true;
                return -1;
            }
            return 0;
        }
        if(msg!=0x205 || BlockInput || ending) return 0;
        var click=Placement.MousePoint(hwnd,lParam);
        if(!BoundsPixels.Contains(click)) return 0;
        var p=PointFromScreen(click);
        var source=InputHitTest(p) as FrameworkElement;
        var item=source?.DataContext as DesktopItem;
        StopScroll();
        handled=true;
        int ticket=session;
        Dispatcher.BeginInvoke(DispatcherPriority.Input,()=>{if(session==ticket) ShowCommands(item,p,besidePointer:true);});
        return 0;
    }

    private bool MenuKeys(KeyEventArgs e)
    {
        if(InPrompt)
        {
            if(e.Key==Key.Escape) { e.Handled=true; if(!working) EndPrompt(); }
            else if(e.Key==Key.Enter && editing!=Edit.Recycle)
            {
                e.Handled=true;
                if(!working && !e.IsRepeat) _=Confirm();
            }
            return true;
        }
        if(BlockInput) return true;
        var focused=Keyboard.FocusedElement as FrameworkElement;
        var item=focused?.DataContext as DesktopItem;
        if(e.Key==Key.Apps || (e.Key==Key.F10 && Keyboard.Modifiers==ModifierKeys.Shift))
        {
            var p=focused?.TranslatePoint(new Point(8,8),this)??Sheet.TranslatePoint(new Point(36,56),this);
            ShowCommands(item,p);
        }
        else if(e.Key==Key.F5) RunAction(RefreshManually);
        else if(e.Key==Key.V && Keyboard.Modifiers==ModifierKeys.Control)
        {
            selected=null;
            RunAction(PasteHere);
        }
        else if(e.Key==Key.N && Keyboard.Modifiers==(ModifierKeys.Control|ModifierKeys.Shift))
        {
            selected=null;
            RunAction(()=>BeginPrompt(Edit.NewFolder));
        }
        else if(item!=null && e.Key is Key.F2 or Key.Delete)
        {
            selected=item;
            RunAction(()=>BeginPrompt(e.Key==Key.Delete?Edit.Recycle:Edit.Rename));
        }
        else if(item!=null && Keyboard.Modifiers==ModifierKeys.Control && e.Key is Key.C or Key.X)
        {
            selected=item;
            RunAction(()=>SetClipboard(e.Key==Key.X));
        }
        else return false;
        e.Handled=true;
        return true;
    }

    private void ShowCommands(DesktopItem? item,Point point,bool besidePointer=false)
    {
        if(BlockInput || ending || !IsVisible) return;
        StopScroll();
        Toast.Visibility=Visibility.Collapsed;
        selected=item;
        nativePoint=PointToScreen(point);
        var chosen=item==null?Visibility.Collapsed:Visibility.Visible;
        var blank=item==null?Visibility.Visible:Visibility.Collapsed;
        menu.Actions.Visibility=menu.Open.Visibility=menu.Pin.Visibility=chosen;
        menu.OpenChatGPT.Visibility=item is { IsFolder:true }?Visibility.Visible:Visibility.Collapsed;
        menu.More.Visibility=menu.ExtraLine.Visibility=chosen;
        menu.RefreshItems.Visibility=menu.NewFolder.Visibility=menu.NewText.Visibility=menu.SortOptions.Visibility=blank;
        menu.Paste.Visibility=item is { IsFolder:false }?Visibility.Collapsed:Visibility.Visible;
        menu.Paste.IsEnabled=menu.Paste.Visibility==Visibility.Visible && DesktopClipboard.HasFiles();
        menu.Paste.Header=item==null?"粘贴":"粘贴到此文件夹";
        menu.Paste.InputGestureText=item==null?"Ctrl+V":"";
        menu.Reveal.Header=item==null?"在资源管理器中打开":"在资源管理器中显示";
        menu.CopyPath.Header=item==null?"复制文件夹路径":"复制路径";
        menu.Details.Header=item==null?"文件夹属性":"属性";
        menu.Title.Text=item?.Label??Heading.Text;
        menu.Title.ToolTip=item?.Path??DirectoryHere;
        if(item!=null)
        {
            bool pinned=dock.DesktopIndex(item.Path)>=0;
            menu.Pin.Header=pinned?"从 Dock 移除":"添加到 Dock";
            menu.PinIcon.Data=Geometry.Parse("M10 1 A9 9 0 1 1 9.99 1Z M6 10H14"+(pinned?"":" M10 6V14"));
            highlighted=visible.Values.Select(t=>t.Element).FirstOrDefault(g=>g.DataContext is DesktopItem i && i.Path==item.Path);
            if(highlighted!=null)
            {
                highlighted.Background=new SolidColorBrush(Color.FromArgb(42,95,156,252));
                menu.Thumb.Source=highlighted.Icon.Source;
            }
            else menu.Thumb.Source=null;
            menu.Thumb.Source??=ShellIcons.Placeholder(item.Path);
            string ext=Path.GetExtension(item.Path).TrimStart('.').ToUpperInvariant();
            string type=item.IsFolder?"文件夹":ext switch
            {
                "LNK" or "URL" or "WEBSITE" or "APPREF-MS"=>"快捷方式",
                "EXE"=>"应用程序",
                ""=>"文件",
                _=>ext+" 文件"
            };
            menu.Subtitle.Text=pinned?type+"  ·  已添加到 Dock":type;
        }
        else
        {
            menu.Thumb.Source=Brand.Source;
            menu.Subtitle.Text=$"{items.Length} 个项目  ·  排序方式";
            menu.ByName.IsChecked=preferences.DesktopSort==0;
            menu.ByType.IsChecked=preferences.DesktopSort==1;
            menu.ByDate.IsChecked=preferences.DesktopSort==2;
        }

        menu.PlacementTarget=this;
        menu.Placement=besidePointer?PlacementMode.Custom:PlacementMode.RelativePoint;
        menu.PlacementRectangle=new Rect(point,new Size());
        menu.HorizontalOffset=besidePointer?0:-8;
        menu.VerticalOffset=besidePointer?0:-6;
        menu.IsOpen=true;
    }

    private CustomPopupPlacement[] PlaceBesidePointer(Size popup,Size target,Point offset)
    {
        // WPF supplies the measured popup in screen pixels. Align the shortcut
        // row with the click, sliding just enough to stay above the taskbar.
        var work=System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)nativePoint.X,(int)nativePoint.Y)).WorkingArea;
        var dpi=VisualTreeHelper.GetDpi(menu);
        FrameworkElement row=selected==null?menu.SortOptions:menu.Actions;
        double middle=row.TranslatePoint(new Point(0,row.ActualHeight/2),menu).Y*dpi.DpiScaleY;
        double y=Math.Clamp(nativePoint.Y-middle,work.Top,Math.Max(work.Top,work.Bottom-popup.Height))-nativePoint.Y;
        // The sheet has 14 DIP of transparent shadow on each side. Leave an
        // 8 DIP gap to the visible edge, preferring the right side.
        double inset=6*dpi.DpiScaleX;
        return [
            new CustomPopupPlacement(new Point(-inset,y),PopupPrimaryAxis.Vertical),
            new CustomPopupPlacement(new Point(inset-popup.Width,y),PopupPrimaryAxis.Vertical)
        ];
    }

    private void ReleaseInteraction()
    {
        ignoreEscape=Placement.EscapeHeld();
        holdUntil=Environment.TickCount64+280;
    }

    private void CloseMenu()
    {
        if(flyout!=null) flyout.IsOpen=false;
        selected=null;
        if(highlighted!=null) highlighted.Background=Brushes.Transparent;
        highlighted=null;
        toastId++;
    }

    private void ResetMenu()
    {
        working=ignoreEscape=false;
        holdUntil=0;
        PromptLayer.Visibility=Toast.Visibility=Visibility.Collapsed;
        Browser.IsEnabled=Editor.IsEnabled=ConfirmEdit.IsEnabled=CancelEdit.IsEnabled=true;
    }

    private async void RunAction(Action action)
    {
        if(ending || working || InPrompt) return;
        int ticket=session;
        working=true;
        if(flyout!=null) flyout.IsOpen=false;
        try
        {
            // Let WPF release menu capture before opening a native shell popup.
            await Dispatcher.Yield(DispatcherPriority.Background);
            if(!ending && ticket==session) action();
        }
        catch(Exception ex) when(ex is not OutOfMemoryException)
        { if(!ending && ticket==session) ToastMessage("操作未完成，请刷新后重试"); }
        finally { if(ticket==session) { working=false;ReleaseInteraction(); } }
    }

    private void ToggleDock()
    {
        if(selected==null) return;
        int index=dock.DesktopIndex(selected.Path);
        if(index>=0)
        {
            dock.Remove(index);
            ToastMessage("已从 Dock 移除，原项目已保留");
        }
        else ToastMessage(dock.AddDesktopItem(selected.Path)?"已添加到 Dock":"未能添加到 Dock");
        Refilter(Scroller.VerticalOffset);
    }

    private void SetClipboard(bool cut)
    {
        if(selected!=null) Report(DesktopClipboard.PutFile(selected.Path,cut),cut?"已剪切，粘贴后移动":"已复制");
    }

    private void PasteHere()
    {
        var destination=selected is {IsFolder:true}?selected.Path:DirectoryHere;
        Report(DesktopClipboard.Paste(Handle,destination),"已提交粘贴");
    }

    private void Report(string? errorText,string success)=>ToastMessage(errorText??success);

    private async void ToastMessage(string text)
    {
        if(ending) return;
        int stamp=++toastId;
        Feedback.Text=text;
        Toast.Visibility=Visibility.Visible;
        if(!reduced) Toast.BeginAnimation(OpacityProperty,Ease(.1,1,130));
        await Task.Delay(1700);
        if(stamp==toastId && !ending) Toast.Visibility=Visibility.Collapsed;
    }

    private void RefreshManually()
    {
        icons.Clear();
        _=Refresh(force:true);
        ToastMessage("已刷新");
    }

    private void Sort(int value)
    {
        preferences.DesktopSort=value;
        Refilter(0);
        if(!preferences.Save()) ToastMessage("排序已切换，但未能保存偏好");
    }

    private void BeginPrompt(Edit action,ImageSource? icon=null)
    {
        if(action is Edit.Rename or Edit.Recycle && selected==null) return;
        Toast.Visibility=Visibility.Collapsed;
        editing=action;
        promptDirectory=DirectoryHere;
        bool recycle=action==Edit.Recycle;
        string? path=selected?.Path;
        PromptImage.Source=action switch
        {
            Edit.NewFolder=>DockIcons.Get("files"),
            Edit.NewText=>DockIcons.Get("notes"),
            _=>icon??ShellIcons.Placeholder(path!)
        };
        PromptTitle.Text=action switch
        {
            Edit.NewFolder=>"新建文件夹",Edit.NewText=>"新建文本文档",
            Edit.Recycle=>"移到回收站？",_=>"重命名"
        };
        PromptText.Visibility=recycle?Visibility.Visible:Visibility.Collapsed;
        PromptText.Text=recycle?$"将“{Path.GetFileName(path)}”{(selected!.IsFolder?"及全部内容":"")}从原位置移到 Windows 回收站。":"";
        EditorBox.Visibility=recycle?Visibility.Collapsed:Visibility.Visible;
        Editor.Text=action switch
        {
            Edit.NewFolder=>"新建文件夹",Edit.NewText=>"新建文本文档.txt",
            _=>Path.GetFileName(path)??""
        };
        ConfirmEdit.Content=recycle?"移到回收站":action==Edit.Rename?"确定":"创建";
        ConfirmEdit.Background=recycle?RecycleBrush:(Brush)FindResource("Active");
        PromptError.Visibility=Visibility.Collapsed;
        PromptLayer.Visibility=Visibility.Visible;
        Browser.IsEnabled=false;
        StopScroll();
        if(!reduced) PromptLayer.BeginAnimation(OpacityProperty,Ease(.2,1,135));
        Activate();
        if(recycle) CancelEdit.Focus();
        else
        {
            Editor.Focus();
            int dot=Editor.Text.LastIndexOf('.');
            Editor.Select(0,selected?.IsFolder==true || dot<=0?Editor.Text.Length:dot);
        }
    }

    private void EndPrompt()
    {
        PromptLayer.Visibility=Visibility.Collapsed;
        Browser.IsEnabled=true;
        ReleaseInteraction();
    }

    private async Task Confirm()
    {
        if(working || !InPrompt || ending) return;
        int ticket=session;
        working=true;
        ConfirmEdit.IsEnabled=CancelEdit.IsEnabled=Editor.IsEnabled=false;
        string name=Editor.Text;
        var entry=selected;
        string? result;
        try
        {
            if(editing!=Edit.Recycle && (string.IsNullOrWhiteSpace(name) || name is "." or "..")) result="请输入有效名称";
            else if(editing==Edit.Recycle) result=RecycleItem(Handle,entry!.Path);
            else
            {
                if(editing==Edit.NewText && !name.EndsWith(".txt",StringComparison.OrdinalIgnoreCase)) name+=".txt";
                if(editing==Edit.Rename && !entry!.IsFolder && !Path.HasExtension(name))
                    name+=Path.GetExtension(entry.Path);
                var edit=editing;
                var directory=promptDirectory;
                result=await Task.Run(()=>edit switch
                {
                    Edit.NewFolder=>DesktopOperations.CreateFolder(directory,name),
                    Edit.NewText=>DesktopOperations.CreateTextFile(directory,name),
                    _=>DesktopOperations.Rename(entry!.Path,name,entry.IsFolder)
                });
                if(result==null && edit==Edit.Rename)
                {
                    string next=Path.Combine(Path.GetDirectoryName(entry!.Path)!,name);
                    dock.DesktopRenamed(entry.Path,next,entry.IsFolder);
                    icons.Invalidate(entry.Path);
                    icons.Invalidate(next);
                }
            }
            if(ending || ticket!=session) return;
            if(result!=null)
            {
                PromptError.Text=result;
                PromptError.Visibility=Visibility.Visible;
                return;
            }
            EndPrompt();
            ToastMessage(editing switch {Edit.Rename=>"已重命名",Edit.Recycle=>"已移到回收站",_=>"已创建"});
            if(editing is Edit.NewFolder or Edit.NewText)
            {
                loading=true;
                chips[filter=0].IsChecked=true;
                loading=false;
                SlidePill(true);
            }
            await Refresh();
            if(!ending && ticket==session && editing!=Edit.Recycle)
            {
                var file=Path.Combine(editing==Edit.Rename?Path.GetDirectoryName(entry!.Path)!:promptDirectory,name);
                int index=Array.FindIndex(filtered,t=>string.Equals(t.Path,file,StringComparison.OrdinalIgnoreCase));
                if(index>=0)
                {
                    double rowTop=index/Columns*RowHeight;
                    double bottom=rowTop+RowHeight;
                    if(rowTop<Scroller.VerticalOffset) Scroller.ScrollToVerticalOffset(rowTop);
                    else if(bottom>Scroller.VerticalOffset+Scroller.ViewportHeight)
                        Scroller.ScrollToVerticalOffset(bottom-Scroller.ViewportHeight);
                }
            }
        }
        catch(Exception ex) when(ex is not OutOfMemoryException)
        {
            if(ticket==session)
            {
                PromptError.Text="无法完成操作，请检查名称或权限";
                PromptError.Visibility=Visibility.Visible;
            }
        }
        finally
        {
            if(ticket==session)
            {
                working=false;
                ConfirmEdit.IsEnabled=CancelEdit.IsEnabled=Editor.IsEnabled=true;
                ReleaseInteraction();
            }
        }
    }
}
