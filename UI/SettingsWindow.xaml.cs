using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Interop;
using System.Numerics;
using Screen=System.Windows.Forms.Screen;
using Path=System.Windows.Shapes.Path;

namespace DotDock;

internal partial class SettingsWindow : Window
{
    private readonly Dictionary<string,Slider> ranges=new();
    private readonly Dictionary<string,CheckBox> toggles=new();
    private readonly RadioButton[] colors=new RadioButton[4],rates=new RadioButton[3];
    private readonly RadioButton[] directions=new RadioButton[3];
    private readonly RadioButton[] desktopModes=new RadioButton[3];
    private readonly RadioButton[] desktopViews=new RadioButton[2],cardSizes=new RadioButton[3],listSizes=new RadioButton[3];
    private DesktopLayout? sampleLayout;
    internal RadioButton DesktopMode(int index)=>desktopModes[index];
    internal RadioButton DesktopView(int index)=>desktopViews[index];
    internal RadioButton CardSize(int index)=>cardSizes[index];
    internal RadioButton ListSize(int index)=>listSizes[index];
    private bool vertical, flip;
    private System.Windows.Vector corner;
    internal RadioButton DirectionChoice(int index)=>directions[index];
    private readonly TextBlock colorName=new(){VerticalAlignment=VerticalAlignment.Center,Margin=new(0,0,14,0),FontSize=13};
    private static readonly string[] names=["极光","薄荷","落日","月光"];
    private static readonly int[] fps=[30,60,0];
    private bool loading=true;
    private readonly bool supported;
    private readonly Action<DockOptions,bool> preview;
    private readonly Func<DockOptions,bool,DockEntry[],bool> commit;
    private readonly CheckBox quickMirror=new();
    private FrameworkElement? returnPage;
    private readonly DockOptions original;
    private readonly bool originalLens;
    private bool saved;
    internal DockOptions Draft { get; private set; }
    internal Slider Range(string name)=>ranges[name];
    internal CheckBox Toggle(string name)=>toggles[name];
    internal RadioButton ColorChoice(int index)=>colors[index];

    public SettingsWindow(DockOptions options,bool refraction,bool supported,DockEntry[] entries,
        Action<DockOptions,bool> preview,Func<DockOptions,bool,DockEntry[],bool> commit,Point position,
        StartupRegistration? startup=null)
    {
        this.preview=preview;
        this.commit=commit;
        this.supported=supported;
        original=Draft=options;
        originalLens=refraction;
        InitializeComponent();
        Build();
        startup ??= new StartupRegistration();
        var autoStart=new CheckBox {Style=(Style)FindResource("Toggle")};
        AutomationProperties.SetName(autoStart,"开机自启");
        toggles["AutoStart"]=autoStart;
        autoStart.IsEnabled=startup.TryRead(out var previousCommand);
        autoStart.IsChecked=previousCommand!=null;
        Row(DesktopPage,"开机自启",autoStart,autoStart.IsEnabled
            ? "当前用户登录 Windows 后自动启动 DotDock" : "无法读取 Windows 启动项，请检查权限");
        Icons.LayoutEdited+=Demo.Layout;
        Icons.Sync(entries);
        Icons.OpenMirrors+=()=>ShowMirrors(Icons);
        Demo.EntryClicked+=index=>{IconsTab.IsChecked=true;ShowPage(Icons);Icons.Edit(index);};
        LoadOptions(options,refraction);
        Demo.ModeRequested+=SetDemo;
        DockDemo.Checked+=(_,_)=>UpdateDemo();
        OrbDemo.Checked+=(_,_)=>UpdateDemo();
        LookTab.Checked+=(_,_)=>ShowPage(Looks);
        IconsTab.Checked+=(_,_)=>{ShowPage(Icons); SetDemo(true);};
        MotionTab.Checked+=(_,_)=>ShowPage(Motions);
        InputTab.Checked+=(_,_)=>{ShowPage(Inputs);SetDemo(true);};
        DesktopTab.Checked+=(_,_)=>{ShowPage(DesktopPage);SetDemo(true);};
        SourceInitialized+=(_,_)=>Place(position);
        ContentRendered+=(_,_)=>Appear();
        Handle.MouseLeftButtonDown+=(_,e)=>{ if(!CloseButton.IsMouseOver && e.ButtonState==MouseButtonState.Pressed) DragMove(); };
        Reset.Click+=(_,_)=>{LoadOptions(new DockOptions(),true); autoStart.IsChecked=false; Apply();};
        CloseButton.Click+=(_,_)=>Close();
        Discard.Click+=(_,_)=>Close();
        Save.Click+=(_,_)=>{
            bool enable=autoStart.IsChecked==true;
            bool changed=autoStart.IsEnabled && enable!=(previousCommand!=null);
            if (changed)
            {
                var command=enable ? StartupRegistration.Command : null;
                if ((enable && command==null) || !startup.TryWrite(command))
                {
                    ErrorLabel.Text="无法更新 Windows 启动项";
                    ErrorLabel.Visibility=Visibility.Visible;
                    return;
                }
            }
            if (!commit(Draft,ReadLens(),Icons.Entries))
            {
                ErrorLabel.Text=changed && !startup.TryWrite(previousCommand)
                    ? "保存失败，自启项未能还原" : "保存失败，请检查写入权限";
                ErrorLabel.Visibility=Visibility.Visible;
                return;
            }
            saved=true;
            Close();
        };
        PreviewKeyDown+=(_,e)=>{ if(e.Key==Key.Escape) {e.Handled=true;Close();} };
        Closed+=(_,_)=>{if(!saved) preview(original,originalLens);};
    }

    private void Place(Point pos)
    {
        var work=Screen.FromPoint(new System.Drawing.Point((int)pos.X,(int)pos.Y)).WorkingArea;
        var hwnd=new WindowInteropHelper(this).Handle;
        Placement.CenterPanel(hwnd,work,586,718);
    }

    private void Appear()
    {
        if (Draft.ReduceMotion || !SystemParameters.ClientAreaAnimation) return;
        DoubleAnimation Show(double from)=>new(from,1,TimeSpan.FromMilliseconds(210))
            { EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop };
        PanelRoot.BeginAnimation(OpacityProperty,Show(.15));
        Zoom.BeginAnimation(ScaleTransform.ScaleXProperty,Show(.94));
        Zoom.BeginAnimation(ScaleTransform.ScaleYProperty,Show(.94));
    }

    private void ShowPage(FrameworkElement page)
    {
        Looks.Visibility=Motions.Visibility=Inputs.Visibility=Icons.Visibility=Mirrors.Visibility=DesktopPage.Visibility=Visibility.Collapsed;
        page.Visibility=Visibility.Visible;
        DesktopPreview.Visibility=DesktopPage.Visibility;
        DockPreview.Visibility=page==DesktopPage?Visibility.Collapsed:Visibility.Visible;
        UpdateDemo();
        if(!Draft.ReduceMotion && SystemParameters.ClientAreaAnimation)
            page.BeginAnimation(OpacityProperty,new DoubleAnimation(.3,1,TimeSpan.FromMilliseconds(160)));
    }

    internal static BitmapSource Swatch(int i)
    {
        var result=new Pearl(80).Render(3.4,Vector2.Zero,palette:i);
        result.Freeze();
        return result;
    }

    private void Build()
    {
        var palette=new StackPanel{ Orientation=Orientation.Horizontal };
        colorName.Foreground=(Brush)FindResource("Muted");
        palette.Children.Add(colorName);
        for(int i=0;i<4;i++)
        {
            var choice=new RadioButton{ GroupName="colors",Style=(Style)FindResource("Palette"),ToolTip=names[i],
                Content=new Image{ Source=Swatch(i) },Margin=new Thickness(6,0,0,0)};
            AutomationProperties.SetName(choice,names[i]);
            colors[i]=choice;
            palette.Children.Add(choice);
            choice.Checked+=(_,_)=>Change(false);
        }
        Row(Looks,"圆点配色",palette);
        AddRange(Looks,"圆点大小",nameof(DockOptions.OrbSize),70,130,5,v=>v+"%",false);
        AddRange(Looks,"Dock 缩放",nameof(DockOptions.DockScale),75,125,5,v=>v+"%",true);
        AddRange(Looks,"玻璃不透明度",nameof(DockOptions.GlassOpacity),0,100,5,v=>v+"%",true);
        AddToggle(Looks,"实时背景折射","Lens",supported?"在本机采样 Dock 下方画面，模拟光线折射":"当前环境不支持背景采样",true);
        toggles["Lens"].IsEnabled=supported;
        BuildMirrors();

        AddRange(Motions,"悬停放大",nameof(DockOptions.Magnification),0,50,5,v=>$"{1+v/100d:0.00}×",true);
        AddRange(Motions,"开合速度",nameof(DockOptions.Speed),60,160,10,v=>$"{v/100d:0.0}×",null);
        AddToggle(Motions,"环绕星轨",nameof(DockOptions.Orbit),"在圆点周围显示流动的星环",false);
        var rateGrid=new UniformGrid{Rows=1};
        for(int i=0;i<3;i++)
        {
            var button=new RadioButton { Content=i==2?"跟随屏幕":fps[i]+" 帧",GroupName="fps",
                FontSize=12,Style=(Style)FindResource("Part") };
            button.Checked+=(_,_)=>Change(null);
            rates[i]=button;
            rateGrid.Children.Add(button);
        }
        Row(Motions,"待机刷新率",new Border{Child=rateGrid,Width=244,Height=34,CornerRadius=new(17),Padding=new(3),
            Background=(Brush)new BrushConverter().ConvertFromString("#EAF0F8")!});
        AddToggle(Motions,"减少动态效果",nameof(DockOptions.ReduceMotion),
            SystemParameters.ClientAreaAnimation?"停用过渡、呼吸和流光动画":"Windows 已关闭动画效果",null);

        var axis=new UniformGrid{Rows=1};
        string[] modes=["自动","横向","纵向"];
        for(int i=0;i<3;i++)
        {
            var option=new RadioButton{Content=modes[i],GroupName="axis",FontSize=12,Style=(Style)FindResource("Part")};
            option.Checked+=(_,_)=>Change(true);
            directions[i]=option;
            axis.Children.Add(option);
        }
        Row(Inputs,"展开方向",new Border{Child=axis,Width=244,Height=33,CornerRadius=new(17),Padding=new(3),
            Background=new SolidColorBrush(Color.FromRgb(234,240,248)),
            ToolTip="自动模式下，左右边缘纵向展开，顶部和底部横向展开"});
        AddToggle(Inputs,"角落扇形",nameof(DockOptions.CornerFan),"自动模式下，图标从圆点沿 90° 圆弧展开",true);
        AddRange(Inputs,"悬停展开延迟",nameof(DockOptions.OpenDelay),0,600,50,v=>v==0?"即时":v+" ms",false);
        AddRange(Inputs,"移开收起延迟",nameof(DockOptions.CloseDelay),0,1500,10,v=>v==0?"即时":v+" ms",false);
        AddToggle(Inputs,"显示名称",nameof(DockOptions.Labels),"鼠标停在图标上时显示名称",true);
        AddToggle(Inputs,"锁定圆点位置",nameof(DockOptions.LockPosition),"防止误拖圆点，仍可调整图标顺序",null);
        AddToggle(Inputs,"拖出移除",nameof(DockOptions.AllowRemoval),"关闭后仍可从右键菜单移除图标",null);
        AddDesktopChoices(DesktopViews,"小桌面视图",desktopViews,["卡片","列表"],
            ["M2 2H8V8H2Z M12 2H18V8H12Z M2 12H8V18H2Z M12 12H18V18H12Z",
             "M2 3H3 M2 10H3 M2 17H3 M7 3H18 M7 10H18 M7 17H18"]);
        AddDesktopChoices(CardSizes,"卡片大小",cardSizes,["小 · 6 列","中 · 5 列","大 · 4 列"]);
        AddDesktopChoices(ListSizes,"列表行距",listSizes,["紧凑","标准","宽松"]);
        AddDesktopChoices(DesktopPage,"打开小桌面",desktopModes,["悬停圆点","随 Dock 展开","Ctrl + 单击"]);
        AddRange(DesktopPage,"圆点悬停等待",nameof(DockOptions.DesktopDelay),0,1200,50,v=>v==0?"即时":v+" ms",true);
        AddToggle(DesktopPage,"全屏时隐藏 Dock",nameof(DockOptions.FullscreenHide),"游戏、视频或 F11 全屏时隐藏圆点和小桌面",null);
        AddToggle(DesktopPage,"最大化时也隐藏",nameof(DockOptions.MaximizeHide),"同屏有最大化窗口时，切到小窗也保持隐藏",null);
        AddToggle(DesktopPage,"显示运行中的应用",nameof(DockOptions.ShowRunningApps),"未固定的应用显示在 Dock 末尾，右键可固定",null);
    }

    private void AddDesktopChoices(Panel page,string title,RadioButton[] choices,string[] labels,string[]? glyphs=null)
    {
        var parts=new UniformGrid{Rows=1};
        for(int i=0;i<choices.Length;i++)
        {
            var option=new RadioButton{Content=labels[i],GroupName=page.Name,FontSize=12,Style=(Style)FindResource("Part")};
            if(glyphs!=null)
            {
                var caption=new StackPanel{Orientation=Orientation.Horizontal};
                caption.Children.Add(new Path{Style=(Style)FindResource("Glyph"),Data=Geometry.Parse(glyphs[i]),Width=14,Height=14});
                caption.Children.Add(new TextBlock{Text=labels[i],Margin=new(6,0,0,0)});
                option.Content=caption;
            }
            AutomationProperties.SetName(option,labels[i]);
            option.Checked+=(_,_)=>Change(true);
            choices[i]=option;
            parts.Children.Add(option);
        }
        Row(page,title,new Border{Child=parts,Width=296,Height=34,CornerRadius=new(17),Padding=new(3),
            Background=new SolidColorBrush(page==DesktopPage?Color.FromRgb(234,240,248):Color.FromRgb(222,230,245))});
    }

    private void UpdateDesktopPreview()
    {
        var layout=DesktopLayout.From(Draft);
        if(sampleLayout==layout) return;
        sampleLayout=layout;
        CardSizes.Visibility=layout.IsList?Visibility.Collapsed:Visibility.Visible;
        ListSizes.Visibility=layout.IsList?Visibility.Visible:Visibility.Collapsed;
        DesktopSample.Children.Clear();
        DesktopSample.Columns=layout.Columns;
        DesktopSample.Rows=layout.IsList?(Draft.DesktopListSize==0?3:2):1;
        DesktopSample.Height=layout.IsList?DesktopSample.Rows*layout.RowHeight:double.NaN;
        (string Key,string Name)[] samples=[("files","项目资料"),("photos","旅行照片"),("notes","笔记.txt"),
            ("music","音乐"),("web","浏览器"),("terminal","终端")];
        var today=DateTime.Today.AddHours(10);
        for(int i=0;i<DesktopSample.Columns*DesktopSample.Rows;i++)
        {
            var sample=new DesktopItemView(layout);
            sample.Icon.Source=DockIcons.Get(samples[i].Key);
            sample.SetText(samples[i].Name,today.AddDays(-i).AddMinutes(-17*i).ToUniversalTime().Ticks);
            DesktopSample.Children.Add(sample);
        }
    }

    internal void ShowMirrors(FrameworkElement from)
    {
        returnPage=from;
        ShowPage(Mirrors);
        SetDemo(true);
    }

    private void BuildMirrors()
    {
        var group=new StackPanel{ Orientation=Orientation.Horizontal };
        var adjust=new Button{Content="调节倒影  ›",Style=(Style)FindResource("Push"),Height=31,
            Padding=new(12,0,12,0),Margin=new(0,0,10,0),FontSize=12,Background=Brushes.Transparent,Foreground=(Brush)FindResource("Blue")};
        adjust.Click+=(_,_)=>ShowMirrors(Looks);
        quickMirror.Style=(Style)FindResource("Toggle");
        AutomationProperties.SetName(quickMirror,"图标倒影");
        quickMirror.Click+=(_,_)=>toggles["Reflections"].IsChecked=quickMirror.IsChecked;
        group.Children.Add(adjust);
        group.Children.Add(quickMirror);
        Row(Looks,"图标倒影",group);
        var back=new Button{Content="‹  返回",Style=(Style)FindResource("Push"),Height=31,
            Padding=new(12,0,12,0),HorizontalAlignment=HorizontalAlignment.Left,FontSize=13,Foreground=(Brush)FindResource("Blue")};
        back.Click+=(_,_)=>ShowPage(returnPage??Looks);
        var heading=new Grid();
        heading.Children.Add(back);
        heading.Children.Add(new TextBlock{Text="倒影设置",FontWeight=FontWeights.SemiBold,FontSize=15,
            HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center});
        Mirrors.Children.Add(heading);
        AddToggle(Mirrors,"图标倒影",nameof(DockOptions.Reflections),"可在「图标」中单独关闭某个图标的倒影",true);
        AddRange(Mirrors,"倒影强度",nameof(DockOptions.ReflectionOpacity),5,80,1,v=>v+"%",true);
        AddRange(Mirrors,"倒影长度",nameof(DockOptions.ReflectionLength),10,60,1,v=>v+"%",true);
        AddRange(Mirrors,"倒影间距",nameof(DockOptions.ReflectionGap),0,8,1,v=>v+" px",true);
    }

    private void Row(Panel page,string title,FrameworkElement element,string? detail=null)
    {
        var g=new Grid();
        var text=new StackPanel{VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Left};
        text.Children.Add(new TextBlock {Text=title,FontSize=14,FontWeight=FontWeights.Medium});
        if(detail!=null && page==Inputs)
        {
            g.ToolTip=detail;
            if(element is CheckBox) element.ToolTip=detail;
            if(title=="角落扇形")
            {
                text.Orientation=Orientation.Horizontal;
                text.Children.Add(new TextBlock{Text="90°",FontSize=12,Margin=new(7,3,0,0),Foreground=(Brush)FindResource("Blue")});
            }
        }
        else if(detail!=null) text.Children.Add(new TextBlock{Text=detail,FontSize=12,Foreground=(Brush)FindResource("Muted"),Margin=new Thickness(0,2,0,0)});
        g.Children.Add(text);
        element.HorizontalAlignment=HorizontalAlignment.Right;
        element.VerticalAlignment=VerticalAlignment.Center;
        g.Children.Add(element);
        if (page.Children.Count>0) g.Children.Add(new Border{Height=1,Background=new SolidColorBrush(Color.FromArgb(21,38,67,107)),VerticalAlignment=VerticalAlignment.Top});
        if(element is CheckBox box)
        {
            text.Cursor=Cursors.Hand;
            text.MouseLeftButtonUp+=(_,_)=>{ if(box.IsEnabled) box.IsChecked=box.IsChecked!=true; };
        }
        page.Children.Add(g);
    }

    private void AddRange(Panel page,string title,string key,int min,int max,int step,Func<int,string> format,bool? dock)
    {
        var wrap=new StackPanel {Orientation=Orientation.Horizontal};
        var slider=new Slider{Minimum=min,Maximum=max,TickFrequency=step,SmallChange=step,LargeChange=step*2,
            Width=221,Style=(Style)FindResource("Slide")};
        var number=new TextBlock {Width=75,TextAlignment=TextAlignment.Right,FontSize=13,
            VerticalAlignment=VerticalAlignment.Center,Foreground=(Brush)FindResource("Muted"),Text=format(min)};
        Typography.SetNumeralAlignment(number,FontNumeralAlignment.Tabular);
        AutomationProperties.SetName(slider,title);
        ranges[key]=slider;
        slider.ValueChanged+=(_,_)=>{ number.Text=format((int)slider.Value); Change(dock); };
        wrap.Children.Add(slider);
        wrap.Children.Add(number);
        Row(page,title,wrap);
    }

    private void AddToggle(Panel page,string title,string key,string detail,bool? dock)
    {
        var box=new CheckBox {Style=(Style)FindResource("Toggle")};
        AutomationProperties.SetName(box,title);
        toggles[key]=box;
        box.Checked+=(_,_)=>Change(dock);
        box.Unchecked+=(_,_)=>Change(dock);
        Row(page,title,box,detail);
    }

    private void LoadOptions(DockOptions value,bool lens)
    {
        loading=true;
        Draft=value;
        colors[value.Palette].IsChecked=true;
        colorName.Text=names[value.Palette];
        ranges[nameof(value.OrbSize)].Value=value.OrbSize;
        ranges[nameof(value.DockScale)].Value=value.DockScale;
        ranges[nameof(value.GlassOpacity)].Value=value.GlassOpacity;
        ranges[nameof(value.ReflectionOpacity)].Value=value.ReflectionOpacity;
        ranges[nameof(value.ReflectionLength)].Value=value.ReflectionLength;
        ranges[nameof(value.ReflectionGap)].Value=value.ReflectionGap;
        toggles[nameof(value.Reflections)].IsChecked=value.Reflections;
        ranges[nameof(value.Speed)].Value=value.Speed;
        ranges[nameof(value.Magnification)].Value=value.Magnification;
        ranges[nameof(value.OpenDelay)].Value=value.OpenDelay;
        ranges[nameof(value.CloseDelay)].Value=value.CloseDelay;
        toggles["Lens"].IsChecked=lens && supported;
        toggles[nameof(value.Orbit)].IsChecked=value.Orbit;
        toggles[nameof(value.Labels)].IsChecked=value.Labels;
        toggles[nameof(value.LockPosition)].IsChecked=value.LockPosition;
        toggles[nameof(value.AllowRemoval)].IsChecked=value.AllowRemoval;
        toggles[nameof(value.ReduceMotion)].IsChecked=value.ReduceMotion;
        rates[Array.IndexOf(fps,value.IdleFps)].IsChecked=true;
        directions[value.Direction].IsChecked=true;
        toggles["CornerFan"].IsChecked=value.CornerFan;
        desktopModes[value.OpenWithDock?1:value.HoverDesktop?0:2].IsChecked=true;
        desktopViews[value.DesktopList?1:0].IsChecked=true;
        cardSizes[value.DesktopCardSize].IsChecked=true;
        listSizes[value.DesktopListSize].IsChecked=true;
        toggles[nameof(value.ShowRunningApps)].IsChecked=value.ShowRunningApps;
        toggles["FullscreenHide"].IsChecked=value.FullscreenHide;
        toggles["MaximizeHide"].IsChecked=value.MaximizeHide;
        ranges["DesktopDelay"].Value=value.DesktopDelay;
        loading=false;
        UpdateDemo();
    }

    private bool ReadLens()=>supported ? toggles["Lens"].IsChecked==true : originalLens;
    private void SetDemo(bool expanded)
    {
        if(expanded) DockDemo.IsChecked=true;
        else OrbDemo.IsChecked=true;
    }
    internal void SetAxis(bool isVertical,bool inward,System.Windows.Vector quadrant)
    {
        if(vertical==isVertical && flip==inward && corner==quadrant) return;
        corner=quadrant;
        vertical=isVertical;
        flip=inward;
        UpdateDemo();
    }

    private void UpdateDemo()
    {
        quickMirror.IsChecked=Draft.Reflections;
        toggles["CornerFan"].IsEnabled=Draft.Direction==0;
        toggles["MaximizeHide"].IsEnabled=Draft.FullscreenHide;
        ranges["DesktopDelay"].IsEnabled=Draft.HoverDesktop && !Draft.OpenWithDock;
        toggles["Lens"].IsEnabled=supported && Draft.GlassOpacity>0;
        toggles["Lens"].ToolTip=Draft.GlassOpacity==0?"玻璃完全透明时暂停采样":null;
        ranges[nameof(Draft.ReflectionLength)].IsEnabled=Draft.Reflections;
        ranges[nameof(Draft.ReflectionOpacity)].IsEnabled=Draft.Reflections;
        ranges[nameof(Draft.ReflectionGap)].IsEnabled=Draft.Reflections;
        bool reduced=Draft.ReduceMotion || !SystemParameters.ClientAreaAnimation;
        ranges[nameof(Draft.Speed)].IsEnabled=!reduced;
        foreach(var item in rates) item.IsEnabled=!reduced;
        if(DesktopPage.Visibility==Visibility.Visible)
        {
            UpdateDesktopPreview();
            return;
        }
        bool expanded=DockDemo.IsChecked==true;
        bool layout=expanded && Inputs.Visibility==Visibility.Visible;
        Demo.Update(Draft,supported && ReadLens(),expanded,layout && vertical,flip,layout?corner:default);
    }
    private void Change(bool? showDock)
    {
        if(loading) return;
        int Value(string k)=>(int)Math.Round(ranges[k].Value);
        bool Flag(string k)=>toggles[k].IsChecked==true;
        var palette=Array.FindIndex(colors,x=>x.IsChecked==true);
        int rate=Array.FindIndex(rates,x=>x.IsChecked==true);
        int direction=Array.FindIndex(directions,x=>x.IsChecked==true);
        int trigger=Array.FindIndex(desktopModes,x=>x.IsChecked==true);
        int cardSize=Array.FindIndex(cardSizes,x=>x.IsChecked==true);
        int listSize=Array.FindIndex(listSizes,x=>x.IsChecked==true);
        if(palette<0 || rate<0 || direction<0 || trigger<0 || cardSize<0 || listSize<0) return;
        colorName.Text=names[palette];
        Draft=new DockOptions
        {
            Palette=palette, IdleFps=fps[rate],Direction=direction,CornerFan=Flag("CornerFan"),
            HoverDesktop=trigger!=2,OpenWithDock=trigger==1,DesktopDelay=Value("DesktopDelay"),
            DesktopList=desktopViews[1].IsChecked==true,DesktopCardSize=cardSize,DesktopListSize=listSize,
            ShowRunningApps=Flag(nameof(Draft.ShowRunningApps)),
            FullscreenHide=Flag("FullscreenHide"),MaximizeHide=Flag("MaximizeHide"),
            Reflections=Flag(nameof(Draft.Reflections)),
            ReflectionOpacity=Value(nameof(Draft.ReflectionOpacity)),
            ReflectionLength=Value(nameof(Draft.ReflectionLength)),
            ReflectionGap=Value(nameof(Draft.ReflectionGap)),
            OrbSize=Value(nameof(Draft.OrbSize)),DockScale=Value(nameof(Draft.DockScale)),
            GlassOpacity=Value(nameof(Draft.GlassOpacity)),Speed=Value(nameof(Draft.Speed)),
            Magnification=Value(nameof(Draft.Magnification)),OpenDelay=Value(nameof(Draft.OpenDelay)),
            CloseDelay=Value(nameof(Draft.CloseDelay)),ReduceMotion=Flag(nameof(Draft.ReduceMotion)),
            Orbit=Flag(nameof(Draft.Orbit)),Labels=Flag(nameof(Draft.Labels)),
            LockPosition=Flag(nameof(Draft.LockPosition)),AllowRemoval=Flag(nameof(Draft.AllowRemoval))
        };
        if(showDock.HasValue) SetDemo(showDock.Value);
        Apply();
    }
    private void Apply()
    {
        UpdateDemo();
        preview(Draft,ReadLens());
    }
}
