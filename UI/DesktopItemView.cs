using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace DotDock;

// The panel and the settings sample share the same icon, text and row metrics.
internal readonly record struct DesktopLayout(int Columns,int RowHeight,int IconSize)
{
    public bool IsList=>Columns==1;

    public static DesktopLayout From(DockOptions options)=>options.DesktopList
        ? options.DesktopListSize switch
        {
            0=>new(1,31,20),
            2=>new(1,46,30),
            _=>new(1,40,24)
        }
        : options.DesktopCardSize switch
        {
            0=>new(6,70,32),
            2=>new(4,138,60),
            _=>new(5,92,40)
        };
}

internal sealed class DesktopItemView : DockPanel
{
    public readonly Image Icon;
    private readonly TextBlock label=new(){TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center};
    private readonly TextBlock? date;

    public DesktopItemView(DesktopLayout layout)
    {
        VerticalAlignment=VerticalAlignment.Center;
        Icon=new Image{Width=layout.IconSize,Height=layout.IconSize,Stretch=Stretch.Uniform,
            RenderTransformOrigin=new Point(.5,.8),RenderTransform=new ScaleTransform()};
        RenderOptions.SetBitmapScalingMode(Icon,BitmapScalingMode.Linear);
        Children.Add(Icon);
        if(layout.IsList)
        {
            Margin=new Thickness(10,0,36,0);
            label.Margin=new Thickness(10,0,12,0);
            label.FontSize=13;
            date=new TextBlock{FontSize=12,VerticalAlignment=VerticalAlignment.Center,ToolTip="修改时间"};
            date.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
            SetDock(date,Dock.Right);
            Children.Add(date);
        }
        else
        {
            SetDock(Icon,Dock.Top);
            label.Margin=new Thickness(3,5,3,0);
            label.FontSize=12;
            label.TextAlignment=TextAlignment.Center;
        }
        Children.Add(label);
    }

    public void SetText(string name,long modified)
    {
        label.Text=name;
        if(date!=null) date.Text=modified==0?"":new DateTime(modified,DateTimeKind.Utc)
            .ToLocalTime().ToString("yyyy-MM-dd HH:mm",CultureInfo.InvariantCulture);
    }
}
