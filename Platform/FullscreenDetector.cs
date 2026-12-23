using System;
using System.Runtime.InteropServices;
using Rectangle = System.Drawing.Rectangle;
using PixelPoint = System.Drawing.Point;
using Point = System.Windows.Point;

namespace DotDock;

internal sealed class FullscreenDetector
{
    private const int Style = -16, ExStyle = -20;
    private const uint Child = 0x40000000, Caption = 0x00C00000;
    private const uint ToolWindow = 0x80, NoActivate = 0x08000000, Transparent = 0x20;
    private const uint ExtendedFrameBounds = 9, Cloaked = 14;
    private readonly char[] className = new char[256];

    // Placement, the PMv2 UI thread and DWM all use physical screen pixels.
    // A foreground dialog can belong to a fullscreen window. Follow only the
    // same application's owner, never arbitrary covered windows lower in Z order.
    public bool ShouldHide(Point screenAnchor, bool includeMaximized = false)
    {
        nint window = GetForegroundWindow();
        if(window==0 || GetWindowThreadProcessId(window,out uint pid)==0 || pid==Environment.ProcessId) return false;
        if (Eligible(window) && CoversMonitor(window,screenAnchor,includeMaximized)) return true;
        nint owner=GetAncestor(window,3); // GA_ROOTOWNER
        return owner!=0 && owner!=window && GetWindowThreadProcessId(owner,out uint parentPid)!=0 &&
            parentPid==pid && Eligible(owner) && CoversMonitor(owner,screenAnchor,includeMaximized);
    }

    private bool Eligible(nint window)
    {
        if (!IsWindow(window) || !IsWindowVisible(window) || IsIconic(window) ||
            window == GetDesktopWindow() || window == GetShellWindow()) return false;
        uint style = GetWindowLongW(window, Style);
        if ((style & Child) != 0 || (GetWindowLongW(window, ExStyle) & (ToolWindow | NoActivate | Transparent)) != 0)
            return false;

        int count = GetClassNameW(window, className, className.Length);
        if (count == 0) return false;
        ReadOnlySpan<char> name = className.AsSpan(0, count);
        if (name is "Progman" or "WorkerW" or "SHELLDLL_DefView" or "Shell_TrayWnd" or
            "Shell_SecondaryTrayWnd" or "NotifyIconOverflowWindow" or "MultitaskingViewFrame" or
            "TaskSwitcherWnd" or "XamlExplorerHostIslandWindow" or "#32768" or "tooltips_class32")
            return false;

        if (DwmGetWindowAttribute(window, Cloaked, out uint cloak, sizeof(uint)) >= 0 && cloak != 0)
            return false;

        return true;
    }

    internal static bool CoversMonitor(nint window,Point screenAnchor,bool includeMaximized)
    {
        uint style=GetWindowLongW(window,Style);
        if (!double.IsFinite(screenAnchor.X) || !double.IsFinite(screenAnchor.Y)) return false;
        var anchor = new PixelPoint((int)Math.Floor(screenAnchor.X), (int)Math.Floor(screenAnchor.Y));
        nint monitor = MonitorFromPoint(anchor, 0); // MONITOR_DEFAULTTONULL during display changes
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor == 0 || !GetMonitorInfoW(monitor, ref info)) return false;

        // GetWindowRect includes the invisible resize borders on modern Windows.
        if (DwmGetWindowAttribute(window, ExtendedFrameBounds, out NativeRect frame, Marshal.SizeOf<NativeRect>()) < 0
            || frame.Right <= frame.Left || frame.Bottom <= frame.Top)
        {
            if (!GetWindowRect(window, out frame)) return false;
        }

        bool zoomed=IsZoomed(window), caption=(style & Caption)==Caption;
        int dpi=(int)GetDpiForWindow(window);
        if(CoversDisplay(frame.Rect,info.Screen.Rect,info.Work.Rect,zoomed,includeMaximized,dpi,caption)) return true;
        // A maximized app with custom chrome may inset its visible DWM frame.
        // Only consult resize borders in the explicit maximized-window mode.
        return includeMaximized && zoomed && GetWindowRect(window,out NativeRect outer) &&
            CoversDisplay(outer.Rect,info.Screen.Rect,info.Work.Rect,true,true,dpi,caption);
    }

    internal static bool CoversDisplay(Rectangle frame, Rectangle screen, Rectangle workArea,
        bool maximized, bool includeMaximized = false, int dpi = 96, bool hasCaption = true)
    {
        if (frame.Width <= 0 || frame.Height <= 0 || screen.Width <= 0 || screen.Height <= 0)
            return false;
        if (workArea.Width <= 0 || workArea.Height <= 0 || !screen.Contains(workArea))
            workArea = screen;

        int tolerance = Math.Clamp((int)Math.Round(dpi / 48d), 2, 6);
        bool Covers(Rectangle outer, Rectangle inner) =>
            outer.Left <= inner.Left + tolerance && outer.Top <= inner.Top + tolerance &&
            outer.Right >= inner.Right - tolerance && outer.Bottom >= inner.Bottom - tolerance;

        if (includeMaximized && (maximized || !hasCaption) && Covers(frame, workArea)) return true;
        // Test coverage of this display directly. A game can span two monitors,
        // in which case MonitorFromWindow would identify only one of them.
        if (!Covers(frame, screen)) return false;

        // On a secondary display without a taskbar, or when it auto-hides,
        // ordinary captioned maximization can have the same bounds as fullscreen.
        return !(maximized && hasCaption && Covers(workArea, screen));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
        public readonly Rectangle Rect => Rectangle.FromLTRB(Left, Top, Right, Bottom);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Screen, Work;
        public uint Flags;
    }

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint hwnd, uint flags);
    [DllImport("user32.dll")] private static extern nint GetDesktopWindow();
    [DllImport("user32.dll")] private static extern nint GetShellWindow();
    [DllImport("user32.dll")] private static extern bool IsWindow(nint window);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] private static extern bool IsZoomed(nint window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
    [DllImport("user32.dll")] private static extern uint GetWindowLongW(nint window, int index);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out NativeRect rect);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll")] private static extern nint MonitorFromPoint(PixelPoint point, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetClassNameW(nint window, [Out] char[] name, int capacity);
    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint window, uint attribute, out NativeRect value, int size);
    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint window, uint attribute, out uint value, int size);
}
