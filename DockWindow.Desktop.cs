using System;
using System.Windows;
using System.Windows.Threading;

namespace DotDock;

internal sealed partial class DockWindow
{
    private readonly DispatcherTimer visibilityTimer=new(DispatcherPriority.Normal) {Interval=TimeSpan.FromMilliseconds(110)};
    private bool confirmRestore;
    internal Func<Point,bool,bool> DetectFullscreen {get;init;}=new FullscreenDetector().ShouldHide;
    internal Action<DockEntry>? LaunchDesktopItem {get;init;}
    internal string? DesktopRoot {get;init;}
    internal MiniDesktop? DesktopPanel=>desktop;
    private readonly DesktopIconCache desktopIcons=new();
    private MiniDesktop? desktop,prepared;
    private bool warming;
    private bool suspended,requireLeave,reachedPanel,openedThisCycle;
    private double desktopDwell,outsideSince=-1,openedAt,lastOffer;
    private Point lastDesktopPosition;

    private void CheckFullscreen()
    {
        if(finished) return;
        bool hide=State.Options.FullscreenHide && DetectFullscreen(anchor,State.Options.MaximizeHide);
        // Avoid flashing the orb when Windows gives a transient popup focus.
        if(suspended && !hide && State.Options.FullscreenHide && !confirmRestore)
        {
            confirmRestore=true;
            return;
        }
        confirmRestore=false;
        if(hide==suspended) return;
        suspended=hide;
        if(hide)
        {
            warming=false;
            flyout.IsOpen=false;
            var retiring=desktop;
            DismissDesktop(true);
            if(retiring==null) prepared?.Retire(true);
            if(tracking) EndDrag();
            State.Suspend();
            ClearLens();
            FollowCompositor(false);
            idleTimer.Stop();
            Hide();
        }
        else
        {
            last=clock.Elapsed.TotalSeconds;
            nextIdle=0;
            fullRateUntil=last+.4;
            Show();
            idleTimer.Start();
            UpdateFrame();
        }
    }

    private void ToggleDesktopPanel()
    {
        if(desktop!=null)
        {
            DismissDesktop();
            if(!State.Pinned) State.Fold();
            return;
        }
        requireLeave=false;
        State.Pulse(Motion.Core);
        RequestDesktop();
    }

    private void DismissDesktop(bool instant=false)
    {
        var old=desktop;
        if(old!=null) requireLeave=State.OverCore(State.Pointer);
        desktop=null;
        State.DesktopOpen=false;
        State.DesktopProgress=desktopDwell=0;
        outsideSince=-1;
        old?.Retire(instant);
    }

    private void RequestDesktop()
    {
        if(desktop!=null || finished || suspended) return;
        State.DesktopOpen=true;
        openedThisCycle=true;
        State.DesktopProgress=desktopDwell=0;
        bool sideways=State.Vertical || State.Fan;
        bool positive=State.Fan ? State.CornerSign.X>0 : State.Flip;
        var pos=ToScreen(State.ExpandedCoreX,0);
        var popup=GetDesktop();
        desktop=popup;
        reachedPanel=false;
        openedAt=clock.Elapsed.TotalSeconds;
        outsideSince=-1;
        lastDesktopPosition=pos;
        popup.OpenAt(pos,sideways,positive,(State.Fan?State.TargetRadius+53:53)*view.PixelScale,
            State.Reduced,State.Options.Palette);
    }

    private MiniDesktop GetDesktop()
    {
        if(prepared!=null) return prepared;
        var popup=new MiniDesktop(State,settings,path=>
        {
            DismissDesktop();
            if(!State.Pinned) State.Fold();
            if(!string.IsNullOrEmpty(path)) (LaunchDesktopItem??Launch)(new DockEntry(null,path));
        },desktopIcons,DesktopRoot){Owner=this};
        popup.Closed+=(_,_)=>{
            if(ReferenceEquals(prepared,popup)) prepared=null;
            if(ReferenceEquals(desktop,popup)) DismissDesktop();
        };
        return prepared=popup;
    }

    private void PrepareDesktop()
    {
        // Build the hidden visual tree after the dock's own first paint. Defer
        // directory access until the dock starts opening, not process startup.
        if(finished || suspended || desktop!=null) return;
        var popup=GetDesktop();
        popup.Prepare();
        if(warming) popup.WarmRoot();
    }

    private void UpdateDesktop(double dt,double now,Point screen,Point local)
    {
        bool core=State.OverCore(local);
        if(State.Open==0 && warming)
        {
            warming=false;
            prepared?.PauseIfHidden();
        }
        else if(!warming && State.Open>0 && !State.Editing && !State.Dragging && desktop==null &&
                (State.Options.HoverDesktop || State.Options.OpenWithDock))
        {
            warming=true;
            Dispatcher.BeginInvoke(DispatcherPriority.Background,PrepareDesktop);
        }
        if((local-new Point(State.X,State.Y)).Length>29 && (local-State.Anchor).Length>32) requireLeave=false;
        if(State.Open<.8 && desktop==null) openedThisCycle=false;
        if(State.MenuOpen || State.Editing || State.Dragging || panel?.IsMouseOver==true || suspended)
        {
            DismissDesktop();
            return;
        }
        if(desktop==null)
        {
            if(tracking || Placement.PrimaryHeld() || requireLeave)
            {
                State.DesktopProgress=desktopDwell=0;
                return;
            }
            if(State.Options.OpenWithDock && !openedThisCycle && State.Open>=.99)
            {
                RequestDesktop();
                return;
            }
            if(!State.Options.HoverDesktop || !core)
            {
                State.DesktopProgress=desktopDwell=0;
                return;
            }
            if(State.Options.DesktopDelay==0 || State.Options.OpenWithDock)
            {
                RequestDesktop();
                return;
            }
            desktopDwell+=dt;
            State.DesktopProgress=Math.Min(1,1000*desktopDwell/State.Options.DesktopDelay);
            if(State.DesktopProgress>=1) RequestDesktop();
            return;
        }

        // Keep the panel alive while crossing the gap from the pearl. Its
        // transparent margins never form a permanent hover target.
        if(desktop.ContextActive)
        {
            outsideSince=-1;
            return;
        }
        var bounds=desktop.BoundsPixels;
        bool overPanel=bounds.Contains(screen);
        reachedPanel|=overPanel;
        var corePos=ToScreen(State.X,State.Y);
        bool overCore=(screen-corePos).Length<view.PixelScale*29;
        var bridge=Rect.Union(bounds,corePos);
        bridge.Inflate(5,5);
        bool moving=(screen-lastDesktopPosition).LengthSquared>0;
        lastDesktopPosition=screen;
        if(Placement.EscapeHeld())
        {
            DismissDesktop();
            if(!State.Pinned) State.Fold();
            return;
        }
        if(overCore || overPanel || desktop.IsMouseCaptureWithin || (tracking && State.Pressed==Motion.Core)
            || (!reachedPanel && State.Open<.99) || (State.Options.OpenWithDock && State.Contains(local))
            || (moving && bridge.Contains(screen) && !reachedPanel && now-openedAt<1.6))
            outsideSince=-1;
        else
        {
            if(outsideSince<0) outsideSince=now;
            if(Placement.PrimaryHeld() || now-outsideSince>=Math.Max(.2,State.Options.CloseDelay*.001))
                DismissDesktop();
        }
    }
}
