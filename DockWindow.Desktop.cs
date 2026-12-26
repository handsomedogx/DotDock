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
    private bool suspended,requireLeave,openedThisCycle;
    private double desktopDwell,closeAt,nearestGap,lastOffer;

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
            if(prepared is {IsVisible:false}) prepared.PauseIfHidden();
            DismissDesktop(true);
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
        // During a fade the active reference is already cleared. A menu,
        // move or fullscreen transition must still hide that window now.
        if(instant && old==null && prepared?.IsVisible==true) old=prepared;
        old?.Retire(instant);
    }

    private void RequestDesktop()
    {
        if(desktop!=null || finished || suspended) return;
        State.DesktopOpen=true;
        openedThisCycle=true;
        State.DesktopProgress=desktopDwell=0;
        var pos=ToScreen(State.ExpandedCoreX,0);
        var popup=GetDesktop();
        desktop=popup;
        closeAt=0;
        popup.OpenAt(pos,anchor,ToScreen(State.X,State.Y),view.PixelScale);
        nearestGap=PanelDistanceSquared(popup.BoundsPixels,pos);
    }

    private static double PanelDistanceSquared(Rect bounds,Point p)
    {
        var nearest=new Point(Math.Clamp(p.X,bounds.Left,bounds.Right),Math.Clamp(p.Y,bounds.Top,bounds.Bottom));
        return (p-nearest).LengthSquared;
    }

    private MiniDesktop GetDesktop()
    {
        if(prepared!=null) return prepared;
        var popup=new MiniDesktop(State,settings,entry=>
        {
            DismissDesktop();
            if(!State.Pinned) State.Fold();
            if(entry!=null) (LaunchDesktopItem??Launch)(entry);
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
        // The dock may already be retracting after desktop was cleared.
        if(prepared?.Transitioning==true) prepared.TrackPearl(ToScreen(State.X,State.Y));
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
        if(!State.DesktopReady && desktop==null) openedThisCycle=false;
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
            if(State.Options.OpenWithDock && !openedThisCycle && State.DesktopReady &&
                (State.Pinned || State.Contains(local)))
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
            // Explicit dwell times still start when the dock has unfolded.
            if(State.Open<.99) return;
            desktopDwell+=dt;
            State.DesktopProgress=Math.Min(1,1000*desktopDwell/State.Options.DesktopDelay);
            if(State.DesktopProgress>=1) RequestDesktop();
            return;
        }

        if(desktop.ContextActive)
        {
            closeAt=0;
            return;
        }
        if(Placement.EscapeHeld())
        {
            DismissDesktop();
            if(!State.Pinned) State.Fold();
            return;
        }
        var bounds=desktop.BoundsPixels;
        double gap=PanelDistanceSquared(bounds,screen);
        // Use the same pearl footprint for entering and leaving. Ctrl+click
        // can also open the panel before the dock finishes unfolding.
        if(core || gap==0 || desktop.IsMouseCaptureWithin || (tracking && State.Pressed==Motion.Core)
            || ((!State.DesktopReady || State.Options.OpenWithDock) && State.Contains(local)))
        {
            closeAt=0;
            nearestGap=gap;
            return;
        }

        // A pass across the pearl should release the panel promptly. Once the
        // user has entered it (or follows the dock), honor the full leave delay.
        double delay=State.Options.CloseDelay*.001;
        if(closeAt==0) closeAt=now+(nearestGap==0 || State.Options.OpenWithDock ? delay : Math.Min(.1,delay));
        // Renew the crossing grace only on real progress toward the panel,
        // never on sideways motion or jitter over a neighboring icon.
        if(gap<nearestGap && Rect.Union(bounds,ToScreen(State.X,State.Y)).Contains(screen))
        {
            nearestGap=gap;
            closeAt=Math.Max(closeAt,now+.16);
        }
        if(Placement.PrimaryHeld() || now>=closeAt) DismissDesktop();
    }
}
