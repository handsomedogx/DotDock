using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using Screen = System.Windows.Forms.Screen;
using static System.Math;

namespace DotDock;

internal sealed class Preferences
{
    private string? filePath;

    public int? X { get; set; }
    public int? Y { get; set; }
    public bool Refraction { get; set; } = true;
    public bool LastVertical { get; set; }
    public int DesktopSort {get;set;}
    public DockEntry[]? Entries { get; set; }
    public DockOptions Options { get; set; } = new();

    public static Preferences Load()
    {
        string path = Path.Combine(Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData), "DotDock", "preferences.json");
        Preferences value;
        try { value = Parse(File.ReadAllText(path)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        { value = new(); }
        value.filePath = path;
        return value;
    }

    internal static Preferences Parse(string text)
    {
        using var json=JsonDocument.Parse(text);
        var value=json.Deserialize<Preferences>() ?? new();
        value.Options=value.Options?.Normalized() ?? new();
        // Only migrate the old preset. A deliberately saved nonzero delay,
        // including 450 ms on newer versions, must survive subsequent starts.
        if(value.Options.DesktopDelay==450 && json.RootElement.TryGetProperty("Options",out var options)
            && !options.TryGetProperty("OpenWithDock",out _))
            value.Options=value.Options with {DesktopDelay=0};
        return value;
    }

    public bool Save()
    {
        if (filePath == null) return true;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
            File.WriteAllText(filePath+".tmp", JsonSerializer.Serialize(this));
            File.Move(filePath+".tmp",filePath,true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}

internal static class Placement
{
    private const int Style = -20, ToolWindow = 0x80, NoActivate = 0x08000000;
    public static void Configure(nint handle) =>
        SetWindowLongW(handle,Style,GetWindowLongW(handle,Style) | ToolWindow | NoActivate);

    public static Point Cursor()
    {
        GetCursorPos(out var p);
        return new Point(p.X,p.Y);
    }

    public static Point MousePoint(nint handle, nint lParam)
    {
        var p = new System.Drawing.Point((short)lParam.ToInt64(),(short)(lParam.ToInt64()>>16));
        ClientToScreen(handle, ref p);
        return new Point(p.X,p.Y);
    }

    [DllImport("user32.dll")] public static extern nint SetCapture(nint hwnd);
    [DllImport("user32.dll")] public static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    public static bool PrimaryHeld() => GetAsyncKeyState(GetSystemMetrics(23) == 0 ? 1 : 2) < 0;
    public static bool CancelHeld() => GetAsyncKeyState(0x1b)<0 || GetAsyncKeyState(GetSystemMetrics(23)==0 ? 2 : 1)<0;
    public static bool EscapeHeld() => GetAsyncKeyState(0x1b)<0;
    [DllImport("user32.dll")] private static extern bool ClientToScreen(nint hwnd, ref System.Drawing.Point point);

    public static Point? Restore(Preferences settings)
    {
        if (settings.X is not int x || settings.Y is not int y) return null;
        var p = new System.Drawing.Point(x,y);
        return Screen.FromPoint(p).Bounds.Contains(p) ? new Point(x,y) : null;
    }

    public static void CenterPanel(nint hwnd,System.Drawing.Rectangle work,double width,double height)
    {
        double scale=Min(GetDpiForWindow(hwnd)/96d,Min(work.Width/width,work.Height/height));
        int w=(int)Round(width*scale), h=(int)Round(height*scale);
        SetWindowPos(hwnd,-1,work.Left+(work.Width-w)/2,work.Top+(work.Height-h)/2,w,h,0x10);
    }

    public static (Rect Frame,Rect Bounds,Point WindowOrigin) PlaceDesktop(nint hwnd,System.Drawing.Rectangle work,
        Point origin,Point anchor,Motion state,double pixelScale,double dpi)
    {
        bool sideways=state.Vertical || state.Fan;
        bool positive=state.Fan ? state.CornerSign.X>0 : state.Flip;
        double gap=(state.Fan?state.TargetRadius+53:53)*pixelScale;
        double scale=Min(dpi,Min(work.Width/512d,work.Height/435d));
        double front=sideways?work.Right-origin.X:work.Bottom-origin.Y;
        double back=sideways?origin.X-work.Left:origin.Y-work.Top;
        double length=sideways?512:435;
        if ((positive?front:back)<length*scale+gap-16*scale) positive=front>=back;
        double room=positive?front:back;
        gap=Max(44*scale,Min(gap,room-length*scale+14*scale));
        scale=Min(scale,Max(.1,(room-gap)/(length-12)));
        int width=(int)Round(scale*512), height=(int)Round(scale*435);
        double x=sideways ? (positive?origin.X+gap-18*scale:origin.X-gap-width+18*scale) : origin.X-width/2d;
        double y=sideways ? origin.Y-height/2d : (positive?origin.Y+gap-14*scale:origin.Y-gap-height+22*scale);
        int left=(int)Round(Clamp(x,work.Left,work.Right-width));
        int top=(int)Round(Clamp(y,work.Top,work.Bottom-height));
        // The panel keeps its own hit area. The transparent window also covers
        // the path of the pearl, including its shift near a screen edge.
        var frame=new Rect(left,top,width,height);
        var bounds=new Rect(left+15*scale,top+11*scale,width-30*scale,height-30*scale);
        var host=Rect.Union(Rect.Union(frame,origin),anchor);
        int x0=(int)Floor(host.Left),y0=(int)Floor(host.Top);
        SetWindowPos(hwnd,-1,x0,y0,(int)Ceiling(host.Right)-x0,(int)Ceiling(host.Bottom)-y0,0x10);
        return (frame,bounds,new Point(x0,y0));
    }

    // Compare the raw pointer-derived position before the orb's safety margins
    // turn both distances into the same value at a corner. Thresholds are in DIP.
    internal static bool PreferVertical(System.Drawing.Rectangle area,Point desired,double dpi,bool wasVertical)
    {
        double side=Min(desired.X-area.Left,area.Right-desired.X);
        double end=Min(desired.Y-area.Top,area.Bottom-desired.Y);
        if (side>(wasVertical ? 130 : 105)*dpi) return false;
        if (Abs(side-end)<14*dpi) return wasVertical;
        return side<end;
    }

    internal static bool PreferFan(System.Drawing.Rectangle area,Point desired,double dpi,bool wasFan)
    {
        double limit=(wasFan ? 135 : 114)*dpi;
        return Min(desired.X-area.Left,area.Right-desired.X)<=limit &&
               Min(desired.Y-area.Top,area.Bottom-desired.Y)<=limit;
    }

    private static (Point anchor,Point center,double scale) PlaceFan(nint handle, Motion state,
        System.Drawing.Rectangle area, Point desired, double dpi)
    {
        const double reach=393;
        double orbPad=Max(50,48d*state.Options.OrbSize/state.Options.DockScale);
        double x=Round(desired.X), y=Round(desired.Y);
        double room=Min(Max(x-area.Left,area.Right-x),Max(y-area.Top,area.Bottom-y));
        // Only the inward quadrant needs to fit. Leave one physical pixel for
        // rounding the orb's minimum edge clearance up to the next whole pixel.
        double side=Min(area.Width,area.Height);
        double scale=Min(dpi*state.Options.DockScale/100d,Min(room/reach,(side-1)/(reach+orbPad)));
        double pad=Ceiling(orbPad*scale);
        var center=new Point(Clamp(x,area.Left+pad,area.Right-pad),Clamp(y,area.Top+pad,area.Bottom-pad));
        var sign=new Vector(center.X<area.Left+area.Width*.5 ? 1 : -1,
                            center.Y<area.Top+area.Height*.5 ? 1 : -1);
        state.Vertical=false;
        state.Anchor=default;
        state.Flip=sign.Y>0;
        if (state.CornerSign!=sign) state.CornerSign=sign;
        int half=(int)Round(Motion.FanHalf*scale);
        SetWindowPos(handle,-1,(int)center.X-half,(int)center.Y-half,half*2,half*2,0x10);
        return (center,center,scale);
    }

    public static (Point anchor,Point center,double scale) Move(nint handle, Motion state, Point? desired)
    {
        var display = desired is Point point ?
            Screen.FromPoint(new System.Drawing.Point((int)point.X,(int)point.Y)) : Screen.PrimaryScreen!;
        var area = display.WorkingArea;
        if (area.Width<2 || area.Height<2) area=display.Bounds;
        double dpi = GetDpiForWindow(handle)/96d;
        if (dpi<=0) dpi = 1;
        if (state.Options.Direction==0 && state.Options.CornerFan &&
            desired is Point corner && PreferFan(area,corner,dpi,state.Fan))
            return PlaceFan(handle,state,area,corner,dpi);
        if (state.CornerSign!=default) state.CornerSign=default;
        bool vertical=state.Options.Direction switch
        {
            1 => false,
            2 => true,
            _ => desired is Point target && PreferVertical(area,target,dpi,state.Vertical)
        };
        double length=vertical ? area.Height : area.Width;
        double depth=vertical ? area.Width : area.Height;
        double scale=Min(dpi*state.Options.DockScale/100d,Min(length/640,depth/260));
        double orbPad=Max(45,48d*state.Options.OrbSize/state.Options.DockScale);
        double x=desired?.X ?? area.Left+area.Width*.5;
        if (vertical)
        {
            // Labels extend into the more spacious half of the screen. Account
            // for the clamped centre too, including on narrow portrait monitors.
            double room=Max(x-area.Left,area.Right-x);
            scale=Min(scale,Min(room/Motion.VerticalHalf,depth/(Motion.VerticalHalf+Max(67,orbPad))));
        }
        double padding=orbPad*scale;
        var anchor = new Point(
            Round(Clamp(x,area.Left+padding,area.Right-padding)),
            Round(Clamp(desired?.Y ?? area.Bottom-78*scale,area.Top+padding,area.Bottom-padding)));
        state.Vertical=vertical;
        // The spring can overshoot a full vertical strip by ~10 DIP per end.
        double gutter=vertical ? 12 : 8;
        state.AvailableHalf=Min(460,length/(2*scale)-gutter-2);
        double along=(state.AvailableHalf+gutter)*scale, across=67*scale;
        double padX=vertical ? across : along, padY=vertical ? along : across;
        var center = new Point(
            Round(Clamp(anchor.X,area.Left+padX,area.Right-padX)),
            Round(Clamp(anchor.Y,area.Top+padY,area.Bottom-padY)));
        var local=(anchor-center)/scale;
        state.Anchor=state.Axes(new Point(local.X,local.Y));
        state.Flip=vertical ? center.X<area.Left+area.Width*.5 : center.Y-area.Top<115*scale;
        int halfWidth=(int)Round((vertical ? Motion.VerticalHalf : Motion.Cx)*scale);
        int halfHeight=(int)Round((vertical ? Motion.Cx : Motion.Cy)*scale);
        SetWindowPos(handle,-1,(int)center.X-halfWidth,(int)center.Y-halfHeight,halfWidth*2,halfHeight*2,0x10);
        return (anchor,center,scale);
    }

    [DllImport("user32.dll")] private static extern int GetWindowLongW(nint hwnd,int index);
    [DllImport("user32.dll")] private static extern int SetWindowLongW(nint hwnd,int index,int style);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd,nint after,int x,int y,int w,int h,uint flags);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out System.Drawing.Point p);
}
