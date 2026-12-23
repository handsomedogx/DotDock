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
    private const int Columns=5, RowHeight=92;
    private readonly DesktopCatalog catalog;
    private readonly Motion dock;
    private readonly Preferences preferences;
    private readonly Action<string?> finish;
    private bool reduced,vertical,positive;
    private Point origin;
    private double gap;
    private readonly string? root;
    private bool disposed,measured,openingRead;
    private int session,brandPalette=-1;
    private DesktopListing? rootListing;
    private readonly DesktopIconCache icons;
    private readonly Stack<(string? Folder,int Filter,double Offset)> history=new();
    private sealed class Cell : Grid
    {
        public readonly Image Icon=new(){Width=40,Height=40,Stretch=Stretch.Uniform,
            RenderTransformOrigin=new Point(.5,.8),RenderTransform=new ScaleTransform()};
        public readonly TextBlock Label=new(){FontSize=12,TextAlignment=TextAlignment.Center,
            TextTrimming=TextTrimming.CharacterEllipsis,Margin=new Thickness(3,5,3,0)};
        public readonly Button Open=new();
        public readonly Button Plus=new();
    }
    private readonly Stack<Cell> pool=new();
    private readonly Dictionary<int,(Cell Element,CancellationTokenSource Fetch)> visible=new();
    private CancellationTokenSource? read;
    private DesktopItem[] items=[];
    private DesktopItem[] filtered=[];
    private string? current;
    private int filter, firstIndex=-1, lastIndex=-1;
    private int message;
    private bool loading,ending=true,scrolling,resettingOffset;
    private double goal, position, tileWidth;
    private TimeSpan lastTick;
    private string? error;
    private readonly RadioButton[] chips;
    internal Rect BoundsPixels {get;private set;}
    internal string? DirectoryPath=>current;
    internal int ItemCount=>items.Length;
    internal int FilteredCount=>filtered.Length;
    internal Grid TileAt(int index)=>visible[index].Element;
    internal bool Ending=>ending;

    public MiniDesktop(Motion dock,Preferences preferences,Action<string?> finish,DesktopIconCache icons,string? root=null)
    {
        this.root=root;
        this.dock=dock;
        this.preferences=preferences;
        this.finish=finish;
        this.icons=icons;
        current=root;
        InitializeComponent();
        InitializeMenu();
        InitializeMove();
        catalog=new DesktopCatalog(()=>{if(!ending) _=Refresh(false);});
        chips=[All,Folders,Apps,Files];
        foreach(var chip in chips)
        {
            chip.MouseEnter+=(_,_)=>{
                if(!ending && !BlockInput && !Scroller.IsMouseCaptureWithin) chip.IsChecked=true;
            };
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
        Explorer.Click+=(_,_)=>finish(current??DesktopCatalog.DesktopPath);
        Back.Click+=(_,_)=>Up();
        PreviewMouseWheel+=(_,e)=>{
            if(!BlockInput || movingItem!=null) ScrollBy(-e.Delta*RowHeight/120d);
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
            else if(e.Key==Key.Back) Up();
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
        if(disposed || !ending || openingRead || items.Length>0 || pool.Count>=Columns*5) return;
        // Give input and painting a chance to run between template builds.
        for(int i=0;i<Columns;i++)
        {
            var tile=BuildCell();
            tile.Measure(new Size(88,RowHeight));
            tile.Arrange(new Rect(0,0,88,RowHeight));
            pool.Push(tile);
        }
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,PrimeCells);
    }

    public void WarmRoot()
    {
        if(disposed || !ending || IsVisible || openingRead) return;
        ResetRoot();
        if(catalog.IsCurrent && rootListing!=null) return;
        _=Refresh(false,0,true);
    }

    internal void PauseIfHidden()
    {
        if(ending && !disposed) {CancelRead();catalog.Pause();}
    }

    private void ResetRoot()
    {
        bool changed=current!=root || history.Count!=0 || filter!=0 || Scroller.VerticalOffset!=0 ||
            (rootListing!=null && rootListing.Items.Length!=items.Length);
        current=root;
        history.Clear();
        loading=true;
        filter=0;
        All.IsChecked=true;
        loading=false;
        Heading.Text="小桌面";
        Back.Visibility=Visibility.Collapsed;
        Brand.Visibility=Visibility.Visible;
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

    internal void OpenAt(Point origin,bool vertical,bool positive,double gap,bool reduced,int palette)
    {
        Prepare();
        session++;
        this.origin=origin;
        this.vertical=vertical;
        this.positive=positive;
        this.gap=gap;
        this.reduced=reduced;
        ending=false;
        IsHitTestVisible=true;
        ResetMenu();
        ResetRoot();
        UpdateBrand(palette);
        double start=IsVisible ? Sheet.Opacity : .12;
        double zoom=IsVisible ? Zoom.ScaleX : .94;
        Sheet.BeginAnimation(OpacityProperty,null);
        Zoom.BeginAnimation(ScaleTransform.ScaleXProperty,null);
        Zoom.BeginAnimation(ScaleTransform.ScaleYProperty,null);
        Position();
        if(!reduced)
        {
            Sheet.BeginAnimation(OpacityProperty,Ease(start,1,115));
            Zoom.BeginAnimation(ScaleTransform.ScaleXProperty,Ease(zoom,1,165));
            Zoom.BeginAnimation(ScaleTransform.ScaleYProperty,Ease(zoom,1,165));
        }
        if(!IsVisible) Show();
        if(!openingRead && (!catalog.IsCurrent || rootListing==null)) _=Refresh(false,0);
    }

    private void Position()
    {
        var screen=Screen.FromPoint(new System.Drawing.Point((int)origin.X,(int)origin.Y)).WorkingArea;
        var hwnd=new WindowInteropHelper(this).Handle;
        BoundsPixels=Placement.PlaceDesktop(hwnd,screen,origin,vertical,positive,gap);
        var b=BoundsPixels;
        Sheet.RenderTransformOrigin=new Point(Math.Clamp((origin.X-b.X)/b.Width,0,1),
            Math.Clamp((origin.Y-b.Y)/b.Height,0,1));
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
    private async Task Refresh(bool navigation,double? restoreOffset=null,bool warm=false,bool force=false)
    {
        if(disposed || (ending && !warm)) return;
        CancelRead();
        openingRead=true;
        read=new CancellationTokenSource();
        var token=read.Token;
        if(navigation)
        {
            Heading.Text=history.Count==0 ? "小桌面" : Path.GetFileName(current);
            Back.Visibility=history.Count==0?Visibility.Collapsed:Visibility.Visible;
            Brand.Visibility=history.Count>0?Visibility.Collapsed:Visibility.Visible;
            StopScroll();
            items=filtered=[];
            ClearTiles();
            Tiles.Height=0;
            Hint.Text="正在读取…";
            Blank.Visibility=Visibility.Visible;
            Count.Text="";
        }
        try
        {
            var listing=await catalog.ReadAsync(current,token);
            if(disposed || token.IsCancellationRequested) return;
            bool initial=current==root && rootListing==null;
            if(current==root) rootListing=listing;
            if(!initial && !force && !navigation && error==listing.Error && items.AsSpan().SequenceEqual(listing.Items))
            {
                // Shortcuts and file associations can change independently of
                // directory metadata. Honor cache expiry without clearing a tile.
                foreach(var (index,cell) in visible)
                    Fill(cell.Element.Icon,filtered[index],cell.Fetch.Token);
                return;
            }
            items=listing.Items;
            error=listing.Error;
            Refilter(restoreOffset??(navigation?0:Scroller.VerticalOffset));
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
        Hint.Text=error??(filter==0?(history.Count==0?"桌面上还没有项目":"这个文件夹为空"):"当前目录中没有此类项目");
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
        if(destination==tile) destination=null;
        tile.DataContext=null;
        tile.Icon.Source=null;
        if(!disposed && pool.Count<Columns*7) pool.Push(tile);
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

    private void Enter(DesktopItem item)
    {
        if(!item.IsFolder){finish(item.Path);return;}
        history.Push((current,filter,Scroller.VerticalOffset));
        Navigate(item.Path,0,0);
    }
    private void Up()
    {
        if(history.TryPop(out var previous)) Navigate(previous.Folder,previous.Filter,previous.Offset);
    }
    private void Navigate(string? directory,int category,double offset)
    {
        current=directory;
        filter=category;
        loading=true;
        chips[filter].IsChecked=true;
        loading=false;
        SlidePill(true);
        _=Refresh(true,offset);
    }

    private async void Fill(Image target,DesktopItem item,CancellationToken token)
    {
        var image=await icons.GetAsync(item.Path,token,item.Modified,item.IsFolder);
        if(!disposed && !token.IsCancellationRequested && !ReferenceEquals(image,target.Source)) target.Source=image;
    }

    private void Bind(Cell cell,DesktopItem item,CancellationToken token)
    {
        cell.DataContext=item;
        cell.Label.Text=item.Label;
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
        var tile=new Cell{Margin=new Thickness(2,2,2,2),Background=Brushes.Transparent};
        var scale=(ScaleTransform)tile.Icon.RenderTransform;
        RenderOptions.SetBitmapScalingMode(tile.Icon,BitmapScalingMode.Linear);
        var stack=new StackPanel();
        stack.Children.Add(tile.Icon);
        stack.Children.Add(tile.Label);
        var open=tile.Open;
        WireMove(tile);
        open.Style=(Style)FindResource("Item");
        open.Content=stack;
        ToolTipService.SetInitialShowDelay(open,670);
        open.Click+=(_,_)=>{if(!ending && tile.DataContext is DesktopItem target) Enter(target);};
        tile.Children.Add(open);
        var plus=tile.Plus;
        plus.Style=(Style)FindResource("Circle");
        plus.Width=plus.Height=19;
        plus.FontSize=14;
        plus.HorizontalAlignment=HorizontalAlignment.Right;
        plus.VerticalAlignment=VerticalAlignment.Top;
        plus.Foreground=Brushes.White;
        plus.Background=(Brush)FindResource("Active");
        plus.Margin=new Thickness(0,1,1,0);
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
        int ticket=++session;
        ending=true;
        CancelMove();
        CloseMenu();
        StopScroll();
        CancelRead();
        catalog.Pause();
        void Park()
        {
            if(disposed || ticket!=session || !ending) return;
            if(IsVisible) Hide();
            ResetRoot();
        }
        if(instant || reduced || !IsVisible){Park();return;}
        IsHitTestVisible=false;
        var fade=Ease(Sheet.Opacity,0,115);
        fade.Completed+=(_,_)=>Park();
        Sheet.BeginAnimation(OpacityProperty,fade);
        Zoom.BeginAnimation(ScaleTransform.ScaleXProperty,Ease(Zoom.ScaleX,.94,135));
        Zoom.BeginAnimation(ScaleTransform.ScaleYProperty,Ease(Zoom.ScaleY,.94,135));
    }
}
