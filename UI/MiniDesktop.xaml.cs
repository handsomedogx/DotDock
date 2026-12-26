using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Interop;
using System.Windows.Threading;
using Screen=System.Windows.Forms.Screen;

namespace DotDock;

internal partial class MiniDesktop : Window
{
    private DesktopLayout layout;
    private int Columns=>layout.Columns;
    private int RowHeight=>layout.RowHeight;
    private int ViewRows=>(int)Math.Ceiling(Scroller.ViewportHeight/RowHeight);
    private readonly DesktopCatalog catalog;
    private readonly Motion dock;
    private readonly Preferences preferences;
    private readonly Action<DockEntry?> finish;
    private bool reduced;
    private Point frameOrigin;
    private double pixelsPerDip;
    private readonly string? root;
    private bool disposed,measured,openingRead;
    private int session,brandPalette=-1;
    private DesktopListing? rootListing;
    private readonly DesktopIconCache icons;
    private sealed class Cell(DesktopLayout layout) : Grid
    {
        public readonly DesktopItemView Content=new(layout);
        public Image Icon=>Content.Icon;
        public readonly Button Open=new();
        public readonly Button Plus=new();
    }
    private readonly Stack<Cell> pool=new();
    private readonly Dictionary<int,(Cell Element,CancellationTokenSource Fetch)> visible=new();
    private CancellationTokenSource? read;
    private DesktopItem[] items=[];
    private DesktopItem[] filtered=[];
    private int filter, firstIndex=-1, lastIndex=-1;
    private int message;
    private bool loading,ending=true,scrolling,resettingOffset;
    private double goal, position, tileWidth;
    private TimeSpan lastTick;
    private string? error;
    private readonly RadioButton[] chips;
    internal Rect BoundsPixels {get;private set;}
    internal string? DirectoryPath=>root;
    internal int ItemCount=>items.Length;
    internal int FilteredCount=>filtered.Length;
    internal Grid TileAt(int index)=>visible[index].Element;
    internal bool Ending=>ending;
    internal bool Transitioning=>Zoom.HasAnimatedProperties;

    public MiniDesktop(Motion dock,Preferences preferences,Action<DockEntry?> finish,DesktopIconCache icons,string? root=null)
    {
        this.root=root;
        this.dock=dock;
        this.preferences=preferences;
        this.finish=finish;
        this.icons=icons;
        layout=DesktopLayout.From(dock.Options);
        InitializeComponent();
        InitializeMenu();
        InitializeMove();
        catalog=new DesktopCatalog(()=>{if(!ending) _=Refresh();});
        chips=[All,Folders,Apps,Files];
        foreach(var chip in chips)
        {
            // The moving category bar can cross a stationary pointer.
            chip.MouseEnter+=(_,_)=>{if(!Transitioning) HoverCategory(chip);};
            chip.Checked+=(_,_)=>{
                if(loading) return;
                filter=Array.IndexOf(chips,chip);
                SlidePill(true);
                Refilter(0);
            };
        }
        Categories.SizeChanged+=(_,_)=>SlidePill(false);
        Tiles.SizeChanged+=(_,_)=>Realize();
        Scroller.ScrollChanged+=(_,_)=>Realize();
        Scroller.PreviewMouseDown+=(_,_)=>StopScroll();
        Scroller.PreviewTouchDown+=(_,_)=>StopScroll();
        Dismiss.Click+=(_,_)=>finish(null);
        Explorer.Click+=(_,_)=>OpenPath(DirectoryHere);
        RecycleBin.Click+=(_,_)=>{
            if(!ending && !BlockInput) finish(new DockEntry("recyclebin",null,"回收站"));
        };
        PreviewMouseWheel+=(_,e)=>{
            if(!BlockInput || movingItem!=null) ScrollBy(-e.Delta*RowHeight*(layout.IsList?2:1)/120d);
            e.Handled=true;
        };
        PreviewKeyDown+=(_,e)=>{
            if(movingItem!=null)
            {
                if(e.Key==Key.Escape) CancelMove();
                e.Handled=true;
                return;
            }
            if(MenuKeys(e)) return;
            if(e.Key==Key.Escape) finish(null);
            else if(e.Key==Key.PageDown) ScrollBy(Scroller.ViewportHeight);
            else if(e.Key==Key.PageUp) ScrollBy(-Scroller.ViewportHeight);
            else if(e.Key==Key.Home) ScrollBy(-Scroller.ExtentHeight);
            else if(e.Key==Key.End) ScrollBy(Scroller.ExtentHeight);
            else return;
            e.Handled=true;
        };
        Closed+=(_,_)=>{
            disposed=ending=true;
            CancelMove();
            session++;
            CloseMenu();
            CancelRead();
            StopScroll();
            ClearTiles();
            pool.Clear();
            catalog.Dispose();
        };
    }

    private void OpenPath(string path)=>finish(string.IsNullOrEmpty(path)?null:new DockEntry(null,path));

    private void HoverCategory(RadioButton chip)
    {
        if(!ending && !BlockInput && !Scroller.IsMouseCaptureWithin) chip.IsChecked=true;
    }

    private void UpdateBrand(int palette)
    {
        if(brandPalette==palette) return;
        Brand.Source=SettingsWindow.Swatch(palette);
        brandPalette=palette;
    }

    private void LayoutSheet()
    {
        // The Viewbox always measures this child at its design size.
        Sheet.Measure(new Size(Sheet.Width,Sheet.Height));
        Sheet.Arrange(new Rect(0,0,Sheet.Width,Sheet.Height));
    }

    public void Prepare()
    {
        if(disposed || measured) return;
        measured=true;
        UpdateBrand(dock.Options.Palette);
        new WindowInteropHelper(this).EnsureHandle();
        LayoutSheet();
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,PrimeCells);
    }

    private void PrimeCells()
    {
        if(disposed || !ending || openingRead || items.Length>0 || pool.Count>=Columns*(ViewRows+1)) return;
        // Give input and painting a chance to run between template builds.
        double width=Tiles.ActualWidth/Columns;
        for(int i=0;i<Columns;i++)
        {
            var tile=BuildCell();
            tile.Measure(new Size(width,RowHeight));
            tile.Arrange(new Rect(0,0,width,RowHeight));
            pool.Push(tile);
        }
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,PrimeCells);
    }

    public void WarmRoot()
    {
        if(disposed || !ending || IsVisible || openingRead) return;
        ResetRoot();
        if(catalog.IsCurrent && rootListing!=null) return;
        _=Refresh(0,true);
    }

    internal void PauseIfHidden()
    {
        if(ending && !disposed) {CancelRead();catalog.Pause();}
    }

    private void ResetRoot()
    {
        // A parked window skips live previews. Refresh its layout on reuse.
        ApplyLayout();
        bool changed=filter!=0 || Scroller.VerticalOffset!=0 ||
            (rootListing!=null && rootListing.Items.Length!=items.Length);
        loading=true;
        filter=0;
        All.IsChecked=true;
        loading=false;
        SlidePill(false);
        message++;
        if(changed)
        {
            items=rootListing?.Items??[];
            error=rootListing?.Error;
            Refilter(0);
        }
        if(rootListing==null)
        {
            Count.Text="";
            Blank.Visibility=Visibility.Visible;
            Hint.Text="正在读取…";
        }
        else Count.Text=$"{filtered.Length} 个项目";
        foreach(var cell in visible.Values)
        {
            var plus=cell.Element.Plus;
            if(plus.Content is not "✓") continue;
            plus.Content="+";
            plus.ToolTip="添加到 Dock";
        }
    }

    internal void OpenAt(Point origin,Point anchor,Point pearl,double pixelScale)
    {
        Prepare();
        session++;
        reduced=dock.Reduced;
        ending=false;
        IsHitTestVisible=true;
        ResetMenu();
        // A reversal is still showing the previous view. Keep its filter
        // and scroll position until the window has actually been hidden.
        bool reversing=IsVisible;
        if(reversing) ApplyLayout();
        else ResetRoot();
        UpdateBrand(dock.Options.Palette);
        Position(origin,anchor,pixelScale);
        TrackPearl(pearl);
        Transition();
        if(!IsVisible) Show();
        if(!openingRead && (!catalog.IsCurrent || rootListing==null)) _=Refresh(reversing?null:0);
    }

    private void Position(Point origin,Point anchor,double pixelScale)
    {
        var screen=Screen.FromPoint(new System.Drawing.Point((int)origin.X,(int)origin.Y)).WorkingArea;
        // A parked window may still have the previous monitor's DPI.
        pixelsPerDip=VisualTreeHelper.GetDpi(Owner).DpiScaleX;
        var (frame,bounds,windowOrigin)=Placement.PlaceDesktop(Handle,screen,origin,anchor,dock,pixelScale,pixelsPerDip);
        BoundsPixels=bounds;
        frameOrigin=frame.TopLeft;
        Viewport.Width=frame.Width/pixelsPerDip;
        Viewport.Height=frame.Height/pixelsPerDip;
        // Set the offset on the same transform as the zoom. A layout offset
        // would still be at the old edge on the first frame after a move.
        FrameOffset.X=(frame.X-windowOrigin.X)/pixelsPerDip;
        FrameOffset.Y=(frame.Y-windowOrigin.Y)/pixelsPerDip;
    }

    internal void TrackPearl(Point pearl)
    {
        // Zoom around the actual pearl, which lies outside the final panel.
        var pivot=(pearl-frameOrigin)/pixelsPerDip;
        if(Zoom.CenterX!=pivot.X) Zoom.CenterX=pivot.X;
        if(Zoom.CenterY!=pivot.Y) Zoom.CenterY=pivot.Y;
    }

    private static DoubleAnimation Ease(double start,double end,int ms)=>new(start,end,TimeSpan.FromMilliseconds(ms))
        {EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut}};

    private void CancelRead()
    {
        openingRead=false;
        read?.Cancel();
        read?.Dispose();
        read=null;
    }
    private async Task Refresh(double? restoreOffset=null,bool warm=false,bool force=false)
    {
        if(disposed || (ending && !warm)) return;
        CancelRead();
        openingRead=true;
        read=new CancellationTokenSource();
        var token=read.Token;
        try
        {
            var listing=await catalog.ReadAsync(root,token);
            if(disposed || token.IsCancellationRequested) return;
            bool initial=rootListing==null;
            rootListing=listing;
            if(!initial && !force && error==listing.Error && items.AsSpan().SequenceEqual(listing.Items))
            {
                // Shortcuts and file associations can change independently of
                // directory metadata. Honor cache expiry without clearing a tile.
                foreach(var (index,cell) in visible)
                    Fill(cell.Element.Icon,filtered[index],cell.Fetch.Token);
                return;
            }
            items=listing.Items;
            error=listing.Error;
            Refilter(restoreOffset??Scroller.VerticalOffset);
            if(ending) LayoutSheet();
        }
        catch(OperationCanceledException) { }
        finally
        {
            if(read?.Token==token)
            {
                openingRead=false;
                read.Dispose();
                read=null;
            }
        }
    }

    private static int Kind(DesktopItem item)=>item.IsFolder?1:
        Path.GetExtension(item.Path).ToLowerInvariant() is ".lnk" or ".exe" or ".url" or ".website" or ".appref-ms" ? 2 : 3;

    private void SlidePill(bool animate)
    {
        var width=Categories.ActualWidth/chips.Length;
        Pill.Width=width;
        var x=filter*width;
        double old=PillPosition.X;
        PillPosition.BeginAnimation(TranslateTransform.XProperty,null);
        PillPosition.X=x;
        if(animate && !reduced && old!=x)
            PillPosition.BeginAnimation(TranslateTransform.XProperty,Ease(old,x,155));
    }

    internal void ApplyLayout()
    {
        var next=DesktopLayout.From(dock.Options);
        if(disposed || layout==next) return;
        int first=(int)(Scroller.VerticalOffset/RowHeight)*Columns;
        StopScroll();
        ClearTiles();
        pool.Clear();
        layout=next;
        if(filtered.Length>0) LayoutTiles(first/Columns*RowHeight);
    }

    private void Refilter(double offset)
    {
        StopScroll();
        ClearTiles();
        filtered=filter==0?items:items.Where(i=>Kind(i)==filter).ToArray();
        if(preferences.DesktopSort==1)
            filtered=filtered.OrderBy(Kind).ThenBy(i=>i.IsFolder?"":Path.GetExtension(i.Path),StringComparer.OrdinalIgnoreCase).ToArray();
        else if(preferences.DesktopSort==2)
            filtered=filtered.OrderByDescending(i=>i.Modified).ToArray();
        message++;
        Count.Text=$"{filtered.Length} 个项目";
        Blank.Visibility=filtered.Length==0?Visibility.Visible:Visibility.Collapsed;
        Hint.Text=error??(filter==0?"桌面上还没有项目":"当前目录中没有此类项目");
        LayoutTiles(offset);
    }

    private void LayoutTiles(double offset)
    {
        Tiles.Height=((filtered.Length+Columns-1)/Columns)*(double)RowHeight;
        offset=Math.Clamp(offset,0,Math.Max(0,Tiles.Height-Scroller.ViewportHeight));
        // ScrollViewer updates its extent on the next layout pass. A wheel
        // event in the same frame must already use the new category's extent.
        position=goal=offset;
        resettingOffset=true;
        Scroller.ScrollToVerticalOffset(offset);
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,()=>resettingOffset=false);
        Realize(offset);
    }

    private void ScrollBy(double pixels)
    {
        double limit=Math.Max(0,Tiles.Height-Scroller.ViewportHeight);
        if(ending || filtered.Length==0 || limit<=0) return;
        if(!scrolling && !resettingOffset) goal=position=Scroller.VerticalOffset;
        if(Math.Sign(goal-position)!=Math.Sign(pixels)) goal=position;
        goal=Math.Clamp(goal+pixels,0,limit);
        if(reduced) { Scroller.ScrollToVerticalOffset(goal);return; }
        if(scrolling || goal==position) return;
        scrolling=true;
        lastTick=TimeSpan.Zero;
        CompositionTarget.Rendering+=Advance;
    }

    private void Advance(object? sender,EventArgs args)
    {
        var now=((RenderingEventArgs)args).RenderingTime;
        if(now==lastTick) return;
        double dt=lastTick==TimeSpan.Zero?.009:Math.Clamp((now-lastTick).TotalSeconds,0,.06);
        lastTick=now;
        position+=(goal-position)*(1-Math.Exp(-dt*26));
        if(Math.Abs(goal-position)<.4){position=goal;StopScroll();}
        Scroller.ScrollToVerticalOffset(position);
    }

    private void StopScroll()
    {
        if(!scrolling) return;
        CompositionTarget.Rendering-=Advance;
        scrolling=false;
    }

    private void ClearTiles()
    {
        CancelMove();
        foreach(var cell in visible.Values) ReturnCell(cell);
        visible.Clear();
        firstIndex=lastIndex=-1;
        Tiles.Children.Clear();
    }

    private void ReturnCell((Cell Element,CancellationTokenSource Fetch) cell)
    {
        cell.Fetch.Cancel();
        cell.Fetch.Dispose();
        var tile=cell.Element;
        if(destination==tile) SetDestination(null);
        tile.DataContext=null;
        tile.Icon.Source=null;
        if(!disposed && pool.Count<Columns*(ViewRows+3)) pool.Push(tile);
    }

    // The canvas has the full extent of the directory. Only rows within one
    // row of the viewport need UI elements or requests to the Windows shell.
    private void Realize(double? requested=null)
    {
        if(disposed || filtered.Length==0 || Tiles.ActualWidth<1 || Scroller.ViewportHeight<1) return;
        double offset=requested??Scroller.VerticalOffset;
        int start=Math.Max(0,((int)(offset/RowHeight)-1)*Columns);
        int end=Math.Min(filtered.Length,((int)Math.Ceiling((offset+Scroller.ViewportHeight)/RowHeight)+1)*Columns);
        double width=Tiles.ActualWidth/Columns;
        if(start==firstIndex && end==lastIndex && width==tileWidth) return;
        firstIndex=start;
        lastIndex=end;
        tileWidth=width;
        foreach(int i in visible.Keys.Where(i=>i<start||i>=end).ToArray())
        {
            var cell=visible[i];
            Tiles.Children.Remove(cell.Element);
            ReturnCell(cell);
            visible.Remove(i);
        }
        for(int i=start;i<end;i++)
        {
            if(!visible.TryGetValue(i,out var cell))
            {
                var source=new CancellationTokenSource();
                var element=pool.Count>0?pool.Pop():BuildCell();
                Bind(element,filtered[i],source.Token);
                cell=(element,source);
                visible.Add(i,cell);
                Tiles.Children.Add(cell.Element);
                Canvas.SetTop(cell.Element,i/Columns*RowHeight);
                cell.Element.Height=RowHeight-4;
                KeyboardNavigation.SetTabIndex(cell.Element,i);
            }
            Canvas.SetLeft(cell.Element,i%Columns*width);
            cell.Element.Width=width-4;
        }
    }

    private async void Fill(Image target,DesktopItem item,CancellationToken token)
    {
        var image=await icons.GetAsync(item.Path,token,item.Modified,item.IsFolder);
        if(!disposed && !token.IsCancellationRequested && !ReferenceEquals(image,target.Source)) target.Source=image;
    }

    private void Bind(Cell cell,DesktopItem item,CancellationToken token)
    {
        cell.DataContext=item;
        cell.Content.SetText(item.Label,item.Modified);
        cell.Open.ToolTip=item.Label;
        AutomationProperties.SetName(cell.Open,item.Label);
        cell.Background=Brushes.Transparent;
        cell.Plus.BeginAnimation(OpacityProperty,null);
        cell.Plus.Opacity=0;
        cell.Plus.IsHitTestVisible=false;
        cell.Plus.Content="+";
        cell.Plus.ToolTip="添加到 Dock";
        var scale=(ScaleTransform)cell.Icon.RenderTransform;
        scale.BeginAnimation(ScaleTransform.ScaleXProperty,null);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty,null);
        Fill(cell.Icon,item,token);
    }

    private Cell BuildCell()
    {
        var tile=new Cell(layout){Margin=new Thickness(2),Background=Brushes.Transparent};
        var scale=(ScaleTransform)tile.Icon.RenderTransform;
        var open=tile.Open;
        WireMove(tile);
        open.Style=(Style)FindResource("Item");
        open.Content=tile.Content;
        ToolTipService.SetInitialShowDelay(open,670);
        open.Click+=(_,_)=>{if(!ending && tile.DataContext is DesktopItem target) OpenPath(target.Path);};
        tile.Children.Add(open);
        var plus=tile.Plus;
        plus.Style=(Style)FindResource("Circle");
        plus.Width=plus.Height=19;
        plus.FontSize=14;
        plus.HorizontalAlignment=HorizontalAlignment.Right;
        plus.VerticalAlignment=layout.IsList?VerticalAlignment.Center:VerticalAlignment.Top;
        plus.Foreground=Brushes.White;
        plus.Background=(Brush)FindResource("Active");
        plus.Margin=layout.IsList?new Thickness(0,0,8,0):new Thickness(0,1,1,0);
        AutomationProperties.SetName(plus,"添加到 Dock");
        plus.Click+=async (_,_)=>{
            if(ending || tile.DataContext is not DesktopItem item) return;
            bool added=dock.AddDesktopItem(item.Path);
            plus.Content="✓";
            plus.ToolTip=added?"已添加":"已在 Dock 中";
            int stamp=++message;
            Count.Text=added?"已添加到 Dock":"已在 Dock 中";
            await Task.Delay(1250);
            if(!ending && message==stamp) Count.Text=$"{filtered.Length} 个项目";
        };
        void Hover(bool inside)
        {
            double size=inside?1.14:1;
            plus.IsHitTestVisible=inside;
            if(!reduced)
            {
                plus.BeginAnimation(OpacityProperty,Ease(plus.Opacity,inside?1:0,140));
                scale.BeginAnimation(ScaleTransform.ScaleXProperty,Ease(scale.ScaleX,size,145));
                scale.BeginAnimation(ScaleTransform.ScaleYProperty,Ease(scale.ScaleY,size,145));
            }
            else plus.Opacity=inside?1:0;
        }
        tile.MouseEnter+=(_,_)=>Hover(true);
        tile.MouseLeave+=(_,_)=>Hover(false);
        tile.Children.Add(plus);
        return tile;
    }

    internal void Retire(bool instant)
    {
        if(disposed || (ending && !instant)) return;
        session++;
        ending=true;
        IsHitTestVisible=false;
        CancelMove();
        CloseMenu();
        StopScroll();
        CancelRead();
        catalog.Pause();
        Transition(instant);
    }

    private void Transition(bool instant=false)
    {
        const double tipOpacity=.6;
        int ticket=session;
        void Complete()
        {
            if(disposed || ticket!=session) return;
            if(ending && IsVisible) Hide();
            Zoom.ScaleX=Zoom.ScaleY=ending?0:1;
            Sheet.BeginAnimation(OpacityProperty,null);
            Zoom.BeginAnimation(ScaleTransform.ScaleXProperty,null);
            Zoom.BeginAnimation(ScaleTransform.ScaleYProperty,null);
            Sheet.CacheMode=null;
            if(!ending && Categories.IsMouseOver)
                foreach(var chip in chips)
                    if(chip.IsMouseOver) HoverCategory(chip);
            // Rebuild a scrolled/filtered viewport off the last animation frame.
            if(ending && (filter!=0 || Scroller.VerticalOffset!=0))
                Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,()=>{
                    if(!disposed && ticket==session && ending) ResetRoot();
                });
        }

        // Reverse from the live values, including an interrupted fade-out.
        double alpha=IsVisible?Sheet.Opacity:tipOpacity, scale=IsVisible?Zoom.ScaleX:0;
        double toAlpha=ending?tipOpacity:1, toScale=ending?0:1;
        double remaining=Math.Abs(toScale-scale);
        if(instant || reduced || remaining<.001) { Complete();return; }

        // Composite one surface during the zoom. Release it at rest so text
        // stays sharp and scrolling doesn't invalidate a panel-sized bitmap.
        Sheet.CacheMode??=new BitmapCache(VisualTreeHelper.GetDpi(this).DpiScaleX);
        // Keep the small end visible right up to the pearl. Reverse the
        // easing on close so the panel follows the same path back into it.
        var duration=TimeSpan.FromMilliseconds((ending?235:165)*Math.Sqrt(remaining)*100/dock.Options.Speed);
        var fade=new DoubleAnimation(alpha,toAlpha,duration)
            {AccelerationRatio=ending?.94:0,DecelerationRatio=ending?0:.94};
        var zoom=new DoubleAnimation(scale,toScale,duration)
            {AccelerationRatio=ending?.8:.08,DecelerationRatio=ending?.16:.86};
        fade.Completed+=(_,_)=>Complete();
        // Show can paint before the animation clock receives its first tick.
        // Never expose the full-sized sheet for a frame on a new opening.
        if(!IsVisible) Zoom.ScaleX=Zoom.ScaleY=0;
        Sheet.BeginAnimation(OpacityProperty,fade);
        Zoom.BeginAnimation(ScaleTransform.ScaleXProperty,zoom);
        Zoom.BeginAnimation(ScaleTransform.ScaleYProperty,zoom);
    }
}
