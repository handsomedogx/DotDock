using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace DotDock;

internal partial class MiniDesktop
{
    private readonly DispatcherTimer moveTimer=new(){Interval=TimeSpan.FromMilliseconds(40)};
    private DesktopItem? movingItem;
    private FrameworkElement? destination;
    private static readonly Brush DropBrush=new SolidColorBrush(Color.FromArgb(110,76,150,255));
    private static readonly Brush RecycleBrush=new SolidColorBrush(Color.FromRgb(218,45,76));

    private void WireMove(Cell tile)
    {
        // Let the button handle normal clicks. Transfer capture only after a drag.
        Point start=default;
        DesktopItem? pressed=null;
        tile.Open.PreviewMouseLeftButtonDown+=(_,e)=>{
            pressed=BlockInput || ending ? null : tile.DataContext as DesktopItem;
            start=e.GetPosition(Sheet);
        };
        tile.Open.PreviewMouseMove+=(_,e)=>{
            if(pressed==null || !tile.Open.IsMouseCaptured || e.LeftButton!=MouseButtonState.Pressed ||
                ending || BlockInput || !ReferenceEquals(pressed,tile.DataContext)) return;
            var p=e.GetPosition(Sheet);
            var d=p-start;
            if(Math.Abs(d.X)<SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(d.Y)<SystemParameters.MinimumVerticalDragDistance) return;
            pressed=null;
            e.Handled=BeginMove(tile,p);
        };
    }

    internal bool BeginMove(Grid source,Point p)
    {
        if(ending || BlockInput || source is not Cell tile ||
            tile.DataContext is not DesktopItem item || !Sheet.CaptureMouse()) return false;
        movingItem=item;
        DragIcon.Source=tile.Icon.Source;
        DragIcon.Visibility=Visibility.Visible;
        UpdateMove(p);
        moveTimer.Start();
        return true;
    }

    private void InitializeMove()
    {
        Sheet.LostMouseCapture+=(_,_)=>{if(!Sheet.IsMouseCaptured) CancelMove();};
        Sheet.PreviewMouseMove+=(_,e)=>{
            if(movingItem==null) return;
            if(e.LeftButton!=MouseButtonState.Pressed) CancelMove();
            else UpdateMove(e.GetPosition(Sheet));
            e.Handled=true;
        };
        Sheet.PreviewMouseLeftButtonUp+=async (_,e)=>{
            if(movingItem==null) return;
            e.Handled=true;
            await FinishMove(e.GetPosition(Sheet));
        };
        moveTimer.Tick+=(_,_)=>{
            if(Placement.EscapeHeld() || !Sheet.IsMouseCaptured) { CancelMove(); return; }
            var p=Mouse.GetPosition(Scroller);
            if(new Rect(Scroller.RenderSize).Contains(p))
            {
                if(p.Y<20) ScrollBy(-14);
                else if(p.Y>Scroller.ActualHeight-20) ScrollBy(14);
            }
            UpdateMove(Mouse.GetPosition(Sheet));
        };
    }

    private FrameworkElement? DropTargetAt(Point point)
    {
        var hit=Sheet.InputHitTest(point) as DependencyObject;
        while(hit!=null && hit!=Sheet)
        {
            if(hit==RecycleBin) return RecycleBin;
            if(hit is Cell cell)
                return cell.DataContext is DesktopItem {IsFolder:true} folder &&
                    !string.Equals(folder.Path,movingItem?.Path,StringComparison.OrdinalIgnoreCase) ? cell : null;
            hit=VisualTreeHelper.GetParent(hit);
        }
        return null;
    }

    private void UpdateMove(Point p)
    {
        SetDestination(DropTargetAt(p));
        // Keep the dragged icon beside the button so its release hint stays readable.
        if(destination==RecycleBin) p=RecycleBin.TranslatePoint(new Point(-24,RecycleBin.ActualHeight/2),Sheet);
        Canvas.SetLeft(DragIcon,p.X-19);
        Canvas.SetTop(DragIcon,p.Y-19);
    }

    private void SetDestination(FrameworkElement? next)
    {
        if(next==destination) return;
        if(destination is Cell old) old.Background=Brushes.Transparent;
        else if(destination==RecycleBin)
        {
            RecycleBin.ClearValue(Control.BackgroundProperty);
            RecycleBin.ClearValue(Control.ForegroundProperty);
            RecycleLabel.Text="回收站";
        }
        destination=next;
        if(next is Cell folder) folder.Background=DropBrush;
        else if(next==RecycleBin)
        {
            RecycleBin.Background=RecycleBrush;
            RecycleBin.Foreground=Brushes.White;
            RecycleLabel.Text="松手确认";
        }
    }

    private void CancelMove()
    {
        if(movingItem==null) return;
        movingItem=null;
        moveTimer.Stop();
        StopScroll();
        SetDestination(null);
        DragIcon.Source=null;
        DragIcon.Visibility=Visibility.Collapsed;
        if(Sheet.IsMouseCaptured) Sheet.ReleaseMouseCapture();
        ReleaseInteraction();
    }

    internal async Task FinishMove(Point point)
    {
        if(movingItem==null) return;
        var source=movingItem;
        var icon=DragIcon.Source;
        var target=DropTargetAt(point);
        bool accept=target!=null && target==destination && !Placement.EscapeHeld();
        CancelMove();
        if(!accept || ending || BlockInput) return;
        if(target==RecycleBin)
        {
            selected=source;
            BeginPrompt(Edit.Recycle,icon);
            return;
        }
        if(target is not Cell {DataContext:DesktopItem folder}) return;
        int ticket=session;
        working=true;
        Browser.IsEnabled=false;
        try
        {
            var error=await Task.Run(()=>DesktopOperations.MoveInto(source,folder.Path));
            if(error==null)
            {
                string next=Path.Combine(folder.Path,Path.GetFileName(source.Path));
                dock.DesktopRenamed(source.Path,next,source.IsFolder);
                icons.Invalidate(source.Path);
                icons.Invalidate(next);
                icons.Invalidate(folder.Path);
            }
            if(ending || ticket!=session) return;
            ToastMessage(error??$"已移入「{folder.Label}」");
            await Refresh();
        }
        finally
        {
            if(ticket==session)
            {
                working=false;
                Browser.IsEnabled=true;
                ReleaseInteraction();
            }
        }
    }
}
