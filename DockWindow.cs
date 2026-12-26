using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace DotDock;

internal partial class Flyout : ContextMenu
{
    public Flyout() => InitializeComponent();
}

internal sealed class DockView(DockEntry[]? entries) : FrameworkElement
{
    public readonly Motion State = new(entries);
    public readonly Glass Glass = new();
    private readonly DockPainter painter = new();
    public double PixelScale { get; set; } = 1;
    internal event Action? FrameDrawn;

    protected override void OnRender(DrawingContext dc)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        dc.PushTransform(new TranslateTransform(RenderSize.Width/2,RenderSize.Height/2));
        dc.PushTransform(new ScaleTransform(PixelScale/dpi.DpiScaleX,PixelScale/dpi.DpiScaleY));
        dc.PushTransform(new TranslateTransform(-Motion.Cx,-Motion.Cy));
        painter.Paint(dc,State,Glass,PixelScale);
        dc.Pop();
        dc.Pop();
        dc.Pop();
        FrameDrawn?.Invoke();
    }
}

internal sealed partial class DockWindow : Window
{
    private readonly DockView view;
    private readonly DesktopShell shell;
    internal Func<bool> ToggleIcons {get;init;}
    private readonly Preferences settings;
    private SettingsWindow? panel;
    private bool useLens, ready, pendingSettings;
    private readonly Flyout flyout = new();
    private readonly DispatcherTimer idleTimer = new(DispatcherPriority.Input);
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly Forms.NotifyIcon tray = new();
    private Motion State => view.State;
    private nint hwnd;
    private GlassWorker? lens;
    private Point anchor, center, pressPoint, pressOrigin;
    private double last, nextSample, nextCheck, lastHeld;
    private bool tracking, composing, finished, supportLens;
    private TimeSpan lastRender=TimeSpan.MinValue;
    private double fullRateUntil, nextIdle;
    private int menuIndex=Motion.None, wheel;
    private double lastWheel;
    internal bool CanRefract => supportLens;
    internal DockView Surface => view;
    internal Flyout Menu => flyout;
    internal SettingsWindow? Panel => panel;
    internal StartupRegistration? Startup {get;init;}
    internal Func<Point> ReadCursor { get; init; } = Placement.Cursor;

    public DockWindow(DesktopShell desktop, Preferences prefs)
    {
        shell = desktop;
        ToggleIcons = shell.ToggleIcons;
        settings = prefs;
        view = new DockView(prefs.Entries);
        State.Options=prefs.Options.Normalized();
        State.Vertical=prefs.LastVertical;
        useLens=prefs.Refraction;
        State.Changed += entries =>
        {
            nextRunning=0;
            settings.Entries=entries;
            panel?.Icons.Sync(entries);
            DockPainter.PrepareVisible(State);
            nextSample=0;
            if (!settings.Save()) State.Notify("无法保存布局，请检查配置目录权限");
        };
        Title = "DotDock";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = Topmost = true;
        Background = Brushes.Transparent;
        ShowActivated = ShowInTaskbar = false;
        Width = Motion.CanvasWidth;
        Height = Motion.CanvasHeight;
        Content = view;
        AllowDrop=view.AllowDrop=true;
        PreviewDragEnter += Offer;
        PreviewDragOver += Offer;
        PreviewDrop += DropFiles;
        PreviewDragLeave += (_,e) =>
        {
            if (State.Receiving) State.CancelEdit();
            e.Handled=true;
        };
        Cursor = Cursors.Hand;
        RenderOptions.SetBitmapScalingMode(view, BitmapScalingMode.Linear);
        flyout.PlacementTarget = this;
        flyout.Opened+=(_,_)=>{
            if(State.Reduced || flyout.Template.FindName("Sheet",flyout) is not Grid sheet) return;
            var expand=new DoubleAnimation(.94,1,TimeSpan.FromMilliseconds(160))
                {DecelerationRatio=.92,FillBehavior=FillBehavior.Stop};
            sheet.RenderTransform=new ScaleTransform();
            sheet.RenderTransform.BeginAnimation(ScaleTransform.ScaleXProperty,expand);
            sheet.RenderTransform.BeginAnimation(ScaleTransform.ScaleYProperty,expand);
            sheet.BeginAnimation(OpacityProperty,new DoubleAnimation(.28,1,TimeSpan.FromMilliseconds(125)));
        };
        flyout.Closed += (_,_) => State.MenuOpen = false;
        flyout.Running.SubmenuOpened+=async (_,_)=>await ShowRunningApps();
        flyout.Running.SubmenuClosed+=(_,_)=>runningRequest++;
        flyout.Settings.Click+=(_,_)=>Dispatcher.BeginInvoke(DispatcherPriority.Input,OpenSettings);
        flyout.OpenEntry.Click+=(_,_)=>{
            if(menuIndex<0 || menuIndex>=State.Items.Count) return;
            OpenTile(menuIndex);
        };
        flyout.OpenChatGPT.Click+=(_,_)=>{
            if(flyout.OpenChatGPT.CommandParameter is string folder && !ShellActions.OpenInChatGPT(folder))
                State.Notify("无法打开，请检查文件夹和 ChatGPT 安装");
        };
        flyout.PinEntry.Click+=(_,_)=>{
            if(menuIndex>=State.FixedCount && menuIndex<State.Items.Count)
                State.PinEntry(State.Items[menuIndex].Entry);
        };
        flyout.RemoveEntry.Click += (_,_) => State.Remove(menuIndex);
        flyout.Undo.Click += (_,_) => State.Undo();
        flyout.Pin.Click += (_,_) => TogglePin();
        flyout.Desktop.Click += (_,_) => ToggleDesktop();
        flyout.Reset.Click += (_,_) => Recenter();
        flyout.Restart.Click += (_,_) => RequestExit(restart:true);
        flyout.Quit.Click += (_,_) => RequestExit(restart:false);
        tray.Text = "DotDock  ·  单击移回底部，右键打开菜单";
        tray.Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        tray.MouseClick += (_,e) =>
        {
            if (e.Button == Forms.MouseButtons.Right) ShowMenu();
            else if (e.Button == Forms.MouseButtons.Left) Recenter();
        };
        idleTimer.Tick += (_,_) => UpdateFrame();
        idleTimer.Interval = TimeSpan.FromMilliseconds(30);
        visibilityTimer.Tick+=(_,_)=>CheckFullscreen();
        Loaded += (_,_) => Start();
        ContentRendered+=(_,_)=>Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,PrepareDesktop);
    }

    private void RequestExit(bool restart)
    {
        // Let the menu release its capture before destroying the HWND.
        flyout.IsOpen=false;
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle,() =>
        {
            if (finished) return;
            if (restart && !Program.StartReplacement())
            {
                State.Notify("重启失败，请检查应用路径");
                return;
            }
            Close();
        });
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        hwnd = new WindowInteropHelper(this).Handle;
        Placement.Configure(hwnd);
        HwndSource.FromHwnd(hwnd)!.AddHook(Messages);
        Move(Placement.Restore(settings));
    }

    private void Start()
    {
        if(lens!=null) return;
        visibilityTimer.Start();
        Move(Placement.Restore(settings));
        DockPainter.PrepareVisible(State);
        lens=new GlassWorker(hwnd,available =>
        {
            supportLens=available;
            ready=true;
            if(pendingSettings) OpenSettings();
        },pixels =>
        {
            if (pixels!=null) view.Glass.Present(pixels);
            else
            {
                ClearLens();
                nextSample=clock.Elapsed.TotalSeconds+1;
            }
        });
        tray.Visible = true;
        last = clock.Elapsed.TotalSeconds;
        idleTimer.Start();
        CheckFullscreen();
        UpdateFrame();
    }

    private void Move(Point? target)
    {
        DismissDesktop(true);
        (anchor,center,view.PixelScale) = Placement.Move(hwnd,State,target);
        panel?.SetAxis(State.Vertical,State.Flip,State.CornerSign);
        DockIcons.Prepare(view.PixelScale);
        ClearLens();
        view.InvalidateVisual();
    }

    private void SavePosition(bool reset = false)
    {
        settings.X = reset ? null : (int)anchor.X;
        settings.Y = reset ? null : (int)anchor.Y;
        settings.LastVertical=State.Vertical;
        settings.Save();
    }

    internal void Recenter()
    {
        if (finished) return;
        State.Fold();
        Move(null);
        SavePosition(true);
        State.Pulse(Motion.Core);
    }

    private Point Local(Point screen) =>
        State.Axes(new Point((screen.X-center.X)/view.PixelScale,(screen.Y-center.Y)/view.PixelScale));

    private Point ToScreen(double u,double v)
    {
        var relative=State.Axes(new Point(u,v));
        return new Point(center.X+relative.X*view.PixelScale,center.Y+relative.Y*view.PixelScale);
    }

    private void FollowCompositor(bool value)
    {
        if (value == composing) return;
        composing = value;
        if (composing)
        {
            idleTimer.Stop();
            CompositionTarget.Rendering += RenderFrame;
        }
        else
        {
            CompositionTarget.Rendering -= RenderFrame;
            idleTimer.Start();
        }
    }

    private void RenderFrame(object? sender, EventArgs args)
    {
        var time=((RenderingEventArgs)args).RenderingTime;
        if(time==lastRender) return;
        lastRender=time;
        // Drive every interaction at the compositor's cadence. Only relax the
        // frame budget after the pointer and the animation have both settled.
        var now=clock.Elapsed.TotalSeconds;
        if (tracking || State.Animating || State.Contains(State.Pointer,94))
            fullRateUntil=now+.75;
        if (now>fullRateUntil && State.Options.IdleFps>0)
        {
            if(now<nextIdle) return;
            double interval=1d/State.Options.IdleFps;
            nextIdle=(now-nextIdle>interval ? now : nextIdle)+interval;
        }
        UpdateFrame();
    }

    private void UpdateFrame()
    {
        if (finished || suspended) return;
        double now = clock.Elapsed.TotalSeconds;
        double dt = Math.Clamp(now-last,0,.065);
        last = now;
        var pos = ReadCursor();
        State.MenuOpen=flyout.IsOpen;
        if(now>=nextRunning && (State.Options.ShowRunningApps || State.FixedCount<State.Items.Count))
            UpdateRunning(now);
        if(State.Receiving && now-lastOffer>.15 && (!Placement.PrimaryHeld() || Placement.EscapeHeld()))
            State.CancelEdit();
        // Inactive tool windows may lose capture outside their visible region.
        // Allow time for a queued button-up, then cancel without launching an app.
        if (tracking && State.Sorting && Placement.CancelHeld()) EndDrag();
        else if (tracking && Placement.PrimaryHeld())
        {
            lastHeld = now;
            TryDrag(pos);
            if (State.Dragging) Move(pressOrigin+(pos-pressPoint));
        }
        else if (tracking && now-lastHeld > .055)
        {
            if(State.Sorting) CompletePress(pos);
            else EndDrag();
        }
        if (now > nextCheck)
        {
            nextCheck = now+.55;
            State.Reduced = State.Options.ReduceMotion || !SystemParameters.ClientAreaAnimation;
            State.IconsVisible = shell.IconsVisible;
        }
        var local=panel?.IsMouseOver==true && !tracking ? new Point(9999,9999) : Local(pos);
        State.Step(dt,local);
        UpdateDesktop(dt,now,pos,local);
        if (State.Open > 0 && State.Options.GlassOpacity>0 && !State.Dragging && useLens && supportLens && lens != null)
        {
            if (now >= nextSample && !State.MenuOpen)
            {
                // Each capture briefly excludes this HWND from screen output.
                // Reuse the opening sample throughout hover, including gaps between icons.
                bool refresh=nextSample==0 || (State.Pinned && !State.DesktopOpen &&
                    !State.Editing && !tracking && !State.Contains(local,28));
                if(State.Fan) lens.RequestFan(ToScreen(State.FanSample.X,State.FanSample.Y),view.PixelScale,refresh);
                else lens.Request(ToScreen(State.SampleX,0),view.PixelScale,State.SampleWidth,State.Vertical,refresh);
                nextSample = now+.1;
            }
        }
        else if (lens?.Active==true || view.Glass.Image!=null) ClearLens();

        FollowCompositor(!State.Reduced);
        view.InvalidateVisual();
    }

    private void ClearLens()
    {
        lens?.Clear();
        view.Glass.Clear();
        nextSample = 0;
    }

    private void BeginPress(Point pos)
    {
        if (flyout.IsOpen || tracking || State.Editing) return;
        pressPoint = pos;
        var local = Local(pressPoint);
        if (!State.Contains(local)) return;
        pressOrigin = State.Open > .5 ? ToScreen(State.X,State.Y) : anchor;
        State.Pressed = State.Hit(local);
        if(State.Pressed!=Motion.Core) DismissDesktop();
        lastHeld = clock.Elapsed.TotalSeconds;
        tracking = true;
        Placement.SetCapture(hwnd);
    }

    private void TryDrag(Point pos)
    {
        if(State.Pressed>=0 && State.Pressed<State.FixedCount && !State.Sorting && (pos-pressPoint).Length>view.PixelScale*6)
        {
            State.BeginSort(State.Pressed,Local(pos));
            Cursor=State.Fan?Cursors.SizeAll:State.Vertical?Cursors.SizeNS:Cursors.SizeWE;
        }
        if(State.Sorting) State.SetTarget(Local(pos));
        if (!State.Options.LockPosition && !State.Dragging && (State.Pressed is Motion.Core or Motion.None) &&
            (pos-pressPoint).Length > view.PixelScale*5)
        {
            State.Dragging = true;
            Cursor = Cursors.SizeAll;
        }
    }

    private void CompletePress(Point pos,bool control=false)
    {
        if (!tracking) return;
        if (State.Sorting)
        {
            State.DropSort(Local(pos));
            EndDrag();
            return;
        }
        int pressed = State.Pressed;
        bool dragged = State.Dragging;
        if (dragged) Move(pressOrigin+(pos-pressPoint));
        EndDrag();
        if (dragged || pressed==Motion.None) return;
        if (pressed == Motion.Core && (pos-pressPoint).Length <= 5*view.PixelScale)
        {
            if(control) ToggleDesktopPanel();
            else
            {
                DismissDesktop();
                requireLeave=true;
                State.Pulse(Motion.Core);
                ToggleDesktop();
            }
        }
        else if (pressed == State.Hit(Local(pos)) && pressed is Motion.Prev or Motion.Next)
            State.Scroll(pressed==Motion.Prev ? -1 : 1);
        else if (pressed>=0 && pressed == State.Hit(Local(pos)))
        {
            State.Pulse(pressed);
            OpenTile(pressed);
        }
    }

    private void EndDrag(bool release = true)
    {
        tracking = false;
        if (State.Sorting) State.CancelEdit();
        Cursor = Cursors.Hand;
        State.Pressed = Motion.None;
        if (State.Dragging)
        {
            State.Dragging = false;
            if (!State.Pinned) State.Fold();
            SavePosition();
            Cursor = Cursors.Hand;
        }
        if (release) Placement.ReleaseCapture();
    }

    private async void Launch(DockEntry entry)
    {
        bool ok = await Task.Run(entry.Launch);
        if (!ok) State.Notify("无法打开  ·  " + entry.Label);
    }

    // Advertise link/copy only. Never grant the source permission to delete
    // or move its file. No shell object is retained after the drag session.
    private void Offer(object sender,DragEventArgs e)
    {
        e.Handled=true;
        var effect=(e.AllowedEffects & DragDropEffects.Link)!=0
            ? DragDropEffects.Link : e.AllowedEffects & DragDropEffects.Copy;
        e.Effects=DragDropEffects.None;
        if (tracking || State.MenuOpen || effect==DragDropEffects.None) return;
        var p=Local(view.PointToScreen(e.GetPosition(view)));
        if (!State.Contains(p,State.Receiving?14:4)) return;
        if(!State.Receiving)
        {
            try
            {
                if(!e.Data.GetDataPresent(DataFormats.FileDrop) ||
                    e.Data.GetData(DataFormats.FileDrop) is not string[] files ||
                    !State.BeginReceive(DockEntry.FromPaths(files),p)) return;
            }
            catch(Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or
                InvalidOperationException or ArgumentException or System.IO.IOException or NotSupportedException)
            { return; }
        }
        State.SetTarget(p);
        lastOffer=clock.Elapsed.TotalSeconds;
        if(State.AddedCount>0) e.Effects=effect;
        view.InvalidateVisual();
    }

    private void DropFiles(object sender,DragEventArgs e)
    {
        Offer(sender,e);
        if(e.Effects==DragDropEffects.None) State.CancelEdit();
        else if(!State.DropFiles()) e.Effects=DragDropEffects.None;
    }

    private void TogglePin()
    {
        if (State.Pinned) State.Fold();
        else State.Pinned = true;
        State.Pulse(Motion.Core);
        State.Notify(State.Pinned ? "已固定展开" : "已取消固定");
    }

    private void ToggleDesktop()
    {
        if (!ToggleIcons()) State.Notify("无法切换桌面图标");
        else
        {
            State.IconsVisible = shell.IconsVisible;
            State.Notify(State.IconsVisible == false ? "已隐藏桌面图标" : "已显示桌面图标");
            nextSample = 0;
        }
        flyout.Desktop.IsChecked=shell.IconsVisible==true;
    }

    internal void ApplyAppearance(DockOptions options,bool refraction)
    {
        if(finished) return;
        var old=State.Options;
        State.Options=options;
        desktop?.ApplyLayout();
        if(old.ShowRunningApps!=options.ShowRunningApps) nextRunning=0;
        State.Reduced=options.ReduceMotion || !SystemParameters.ClientAreaAnimation;
        if(useLens!=refraction || options.GlassOpacity==0) ClearLens();
        useLens=refraction;
        if(old.DockScale!=options.DockScale || old.OrbSize!=options.OrbSize || old.Direction!=options.Direction || old.CornerFan!=options.CornerFan)
            Move(Placement.Restore(settings));
        if(old.Palette!=options.Palette) State.Pulse(Motion.Core);
        nextIdle=0;
        view.InvalidateVisual();
    }

    private bool CommitAppearance(DockOptions options,bool refraction,DockEntry[] entries)
    {
        var previous=settings.Options;
        bool previousLens=settings.Refraction;
        var previousEntries=settings.Entries;
        var lastVertical=settings.LastVertical;
        settings.LastVertical=State.Vertical;
        settings.Entries=DockEntry.Restore(entries);
        settings.Options=options;
        settings.Refraction=refraction;
        if(!settings.Save())
        {
            settings.Options=previous;
            settings.Refraction=previousLens;
            settings.Entries=previousEntries;
            settings.LastVertical=lastVertical;
            return false;
        }
        State.AdoptLayout(settings.Entries);
        nextRunning=0;
        DockPainter.PrepareVisible(State);
        ApplyAppearance(options,refraction);
        return true;
    }

    internal void OpenSettings()
    {
        if(finished) return;
        if(!ready) { pendingSettings=true; return; }
        pendingSettings=false;
        DismissDesktop(true);
        flyout.IsOpen=false;
        if(panel!=null) { if(!panel.IsVisible) panel.Show(); panel.Activate(); return; }
        panel=new SettingsWindow(settings.Options,settings.Refraction,supportLens,State.FixedEntries(),
            ApplyAppearance,CommitAppearance,anchor,Startup) {Owner=this};
        panel.SetAxis(State.Vertical,State.Flip,State.CornerSign);
        panel.Closed+=(_,_)=>panel=null;
        panel.Show();
        panel.Activate();
    }

    private void ShowMenu(int index=Motion.None)
    {
        if (finished || flyout.IsOpen || State.Editing || index>=State.Items.Count) return;
        DismissDesktop(true);
        menuIndex=index;
        flyout.OpenEntry.Visibility=index>=0 ? Visibility.Visible : Visibility.Collapsed;
        string? path=index>=0?State.Items[index].Entry.Path:null;
        flyout.OpenChatGPT.CommandParameter=path;
        flyout.OpenChatGPT.Visibility=System.IO.Directory.Exists(path)?Visibility.Visible:Visibility.Collapsed;
        flyout.Brand.Source=SettingsWindow.Swatch(State.Options.Palette);
        if(index>=0)
        {
            var tile=State.Items[index];
            flyout.OpenEntry.Header=State.Label(index);
            flyout.EntryImage.Source=DockPainter.GetImage(tile);
        }
        bool temporary=index>=State.FixedCount;
        flyout.PinEntry.Visibility=temporary ? Visibility.Visible : Visibility.Collapsed;
        flyout.RemoveEntry.Visibility=index>=0 && !temporary ? Visibility.Visible : Visibility.Collapsed;
        flyout.Undo.Visibility=State.CanUndo ? Visibility.Visible : Visibility.Collapsed;
        flyout.EditDivider.Visibility=index>=0 || State.CanUndo
            ? Visibility.Visible : Visibility.Collapsed;
        State.MenuOpen = true;
        flyout.Pin.IsChecked = State.Pinned;
        flyout.Desktop.IsEnabled = shell.IconsVisible != null;
        flyout.Desktop.IsChecked = shell.IconsVisible==true;
        flyout.Reset.IsEnabled=!State.Options.LockPosition;
        flyout.IsOpen = true;
    }

    private nint Messages(nint h, int msg, nint wParam, nint lParam, ref bool handled)
    {
        switch (msg)
        {
            case 0x201: // WM_LBUTTONDOWN
                BeginPress(Placement.MousePoint(h,lParam));
                handled = true;
                return 0;
            case 0x200 when tracking && (wParam & 1) != 0: // WM_MOUSEMOVE
                TryDrag(Placement.MousePoint(h,lParam));
                break;
            case 0x200:
                fullRateUntil=clock.Elapsed.TotalSeconds+.75;
                break;
            case 0x202: // WM_LBUTTONUP
                CompletePress(Placement.MousePoint(h,lParam),control:(wParam & 8)!=0);
                handled = true;
                return 0;
            case 0x215 when tracking: // WM_CAPTURECHANGED
                EndDrag(false);
                break;
            case 0x1f when tracking: // WM_CANCELMODE
                EndDrag();
                break;
            case 0x205: // WM_RBUTTONUP can arrive while this tool window is inactive.
                int item=State.Hit(Local(Placement.MousePoint(h,lParam)));
                if (!tracking) Dispatcher.BeginInvoke(()=>ShowMenu(item));
                handled = true;
                return 0;
            case 0x20a: // WM_MOUSEWHEEL
            case 0x20e: // WM_MOUSEHWHEEL
                if(State.Overflow && State.Open>.5 && !State.MenuOpen && (!tracking || State.Sorting))
                {
                    double now=clock.Elapsed.TotalSeconds;
                    int delta=(short)(wParam.ToInt64()>>16)*(msg==0x20a ? -1 : 1);
                    if (now-lastWheel>.4 || Math.Sign(wheel)!=Math.Sign(delta)) wheel=0;
                    wheel+=delta;
                    lastWheel=now;
                    if(Math.Abs(wheel)>=120) { State.Scroll(wheel/120); wheel%=120; }
                    handled=true;
                }
                return 0;
            case 0x84: // WM_NCHITTEST
                var screen = new Point((short)(lParam.ToInt64() & 0xffff),(short)(lParam.ToInt64() >> 16));
                if (!tracking && !State.Contains(Local(screen),State.Receiving?14:0)) { handled = true; return -1; }
                break;
            case 0x21: // WM_MOUSEACTIVATE
                handled = true;
                return 3;
            case 0x2e0: // WM_DPICHANGED
            case 0x7e:  // WM_DISPLAYCHANGE
            case 0x1a when wParam == 47: // SPI_SETWORKAREA
                Dispatcher.BeginInvoke(() => { if (!finished) Move(tracking ? anchor : Placement.Restore(settings)); });
                break;
        }
        return 0;
    }

    protected override void OnClosed(EventArgs e)
    {
        finished = true;
        visibilityTimer.Stop();
        DismissDesktop(true);
        prepared?.Close();
        desktopIcons.Clear();
        CompositionTarget.Rendering -= RenderFrame;
        idleTimer.Stop();
        flyout.IsOpen = false;
        if(panel?.IsVisible==true) panel.Close();
        tray.Visible = false;
        tray.Icon?.Dispose();
        tray.Dispose();
        lens?.Dispose();
        shell.Dispose();
        base.OnClosed(e);
    }
}
