using System;
using System.Runtime.InteropServices;
using Rectangle = System.Drawing.Rectangle;
using PixelPoint = System.Drawing.Point;
using Point = System.Windows.Point;

namespace DotDock;

internal sealed class FullscreenDetector(uint? onlyProcessId = null)
{
    private const int Style = -16, ExStyle = -20;
    private const uint Child = 0x40000000, Caption = 0x00C00000;
    private const uint ToolWindow = 0x80, NoActivate = 0x08000000, Transparent = 0x20;
    private const uint ExtendedFrameBounds = 9, Cloaked = 14;
    private readonly char[] className = new char[256];
    private nint lastCovering;

    public bool ShouldHide(Point screenAnchor, bool includeMaximized = false)
    {
        // Keep the live preview available while interacting with DotDock settings.
        nint foreground = GetForegroundWindow();
        if (foreground != 0 && GetWindowThreadProcessId(foreground, out uint pid) != 0 &&
            pid == Environment.ProcessId) return false;
        if (!TryGetMonitor(screenAnchor, out var info)) return false;

        // A small foreground window can sit over an unrelated maximized app.
        // Recheck the last match on every tick to avoid rescanning while hidden.
        if (lastCovering != 0 && IsCovering(lastCovering, info, includeMaximized)) return true;
        lastCovering = 0;
        EnumWindows((window, _) =>
        {
            if (!IsCovering(window, info, includeMaximized)) return true;
            lastCovering = window;
            return false;
        }, 0);
        return lastCovering != 0;
    }

    private bool IsCovering(nint window, in MonitorInfo info, bool includeMaximized)
    {
        if (!IsWindowVisible(window) || IsIconic(window) ||
            GetWindowThreadProcessId(window, out uint pid) == 0 || pid == Environment.ProcessId ||
            (onlyProcessId.HasValue && pid != onlyProcessId.Value) ||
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

        if (!CoversMonitor(window, info, includeMaximized, style)) return false;
        // Windows on other virtual desktops can still have WS_VISIBLE.
        return DwmGetWindowAttribute(window, Cloaked, out uint cloak, sizeof(uint)) < 0 || cloak == 0;
    }

    // Placement, the PMv2 UI thread and DWM all use physical screen pixels.
    private static bool TryGetMonitor(Point screenAnchor, out MonitorInfo info)
    {
        info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!double.IsFinite(screenAnchor.X) || !double.IsFinite(screenAnchor.Y)) return false;
        var anchor = new PixelPoint((int)Math.Floor(screenAnchor.X), (int)Math.Floor(screenAnchor.Y));
        nint monitor = MonitorFromPoint(anchor, 0); // MONITOR_DEFAULTTONULL during display changes
        return monitor != 0 && GetMonitorInfoW(monitor, ref info);
    }

    internal static bool CoversMonitor(nint window, Point screenAnchor, bool includeMaximized) =>
        TryGetMonitor(screenAnchor, out var info) && CoversMonitor(window, info, includeMaximized, GetWindowLongW(window, Style));

    private static bool CoversMonitor(nint window, in MonitorInfo info, bool includeMaximized, uint style)
    {
        // Reject small windows and other displays before querying DWM. The outer
        // bounds include resize borders, which are valid for maximized apps only.
        if (!GetWindowRect(window, out NativeRect outer)) return false;
        bool zoomed = IsZoomed(window), caption = (style & Caption) == Caption;
        int dpi = (int)GetDpiForWindow(window);
        if (!CoversDisplay(outer.Rect, info.Screen.Rect, info.Work.Rect, zoomed, includeMaximized, dpi, caption))
            return false;
        if (includeMaximized && zoomed) return true;
        if (DwmGetWindowAttribute(window, ExtendedFrameBounds, out NativeRect frame, Marshal.SizeOf<NativeRect>()) < 0
            || frame.Right <= frame.Left || frame.Bottom <= frame.Top) return true;
        return CoversDisplay(frame.Rect, info.Screen.Rect, info.Work.Rect, zoomed, includeMaximized, dpi, caption);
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

    private delegate bool WindowCallback(nint window, nint data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, nint data);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint GetDesktopWindow();
    [DllImport("user32.dll")] private static extern nint GetShellWindow();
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
