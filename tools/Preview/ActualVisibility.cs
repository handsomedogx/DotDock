using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using DotDock;
using Rectangle = System.Drawing.Rectangle;
using Screen = System.Windows.Forms.Screen;

// Explicit integration check only. The normal preview/check commands never
// display this foreground window or exercise a live foreground transition.
internal static class ActualVisibility
{
    private const string ChildFlag = "DOTDOCK_VISIBILITY_TEST_CHILD";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(12);

    public static void Run()
    {
        if (Environment.GetEnvironmentVariable(ChildFlag) == "1")
        {
            if (Console.IsInputRedirected) RunForeground();
            else Environment.ExitCode = 2;
            return;
        }

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var options = new DockOptions
        {
            FullscreenHide = true, MaximizeHide = false, HoverDesktop = false, OpenWithDock = false
        };
        using var shell = new DesktopShell();
        FullscreenDetector? detector = null;
        var dock = new DockWindow(shell, new Preferences { Options = options, Refraction = false, Entries = [] })
        {
            // Existing maximized apps on this desktop must not affect the probe.
            DetectFullscreen = (point, maximize) => detector?.ShouldHide(point, maximize) == true,
            ReadCursor = () => new Point(-99999, -99999),
            DesktopRoot = Path.Combine(Path.GetTempPath(), "DotDock-Probe-" + Guid.NewGuid().ToString("N"))
        };
        dock.Show();
        app.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(async () =>
        {
            try
            {
                using var deadline = new CancellationTokenSource(Timeout);
                await Verify(dock, options, pid => detector = new FullscreenDetector(pid), deadline.Token);
                Console.WriteLine("跨进程全屏隐藏与恢复测试通过。");
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("全屏测试未完成，" + (e is OperationCanceledException ? "超时" : e.Message));
                Environment.ExitCode = 1;
            }
            finally
            {
                dock.Close();
                app.Shutdown(Environment.ExitCode);
            }
        }));
        app.Run();
    }

    private static async Task Verify(DockWindow dock, DockOptions options, Action<uint> selectProbe, CancellationToken token)
    {
        var monitor = Screen.PrimaryScreen ?? throw new InvalidOperationException("未找到主屏幕");
        var screen = monitor.Bounds;
        var work = monitor.WorkingArea;
        nint dockHandle = new WindowInteropHelper(dock).Handle;
        string exe = Environment.ProcessPath ?? throw new InvalidOperationException("找不到测试程序");
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true
        };
        if (string.Equals(Path.GetFileNameWithoutExtension(exe), "dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(ActualVisibility).Assembly.Location);
        start.ArgumentList.Add("actual-visibility");
        start.Environment[ChildFlag] = "1";
        using var child = Process.Start(start) ?? throw new InvalidOperationException("无法启动测试窗口");
        nint probe = 0;
        try
        {
            // The only process receiving foreground permission is this child.
            AllowSetForegroundWindow((uint)child.Id);
            selectProbe((uint)child.Id);
            await Expect("普通最大化", true, false, null);
            await Expect("普通最大化", false, true, null);
            if (Math.Max(screen.Width - work.Width, screen.Height - work.Height) > 6)
            {
                child.StandardInput.WriteLine("work");
                await Expect("无边框工作区", true, false, work);
                await Expect("无边框工作区", false, true, work);
            }
            else Console.WriteLine("工作区与屏幕边界重合，跳过独立工作区检查。");
            child.StandardInput.WriteLine("full");
            await Expect("无边框全屏", false, false, screen);
            child.StandardInput.WriteLine("overlay");
            await Expect("全屏窗口上有独立小窗", false, false, screen, overlay: true);
            child.StandardInput.WriteLine("small");
            await Expect("后方窗口还原为小窗", true, true, Rectangle.Empty, overlay: true);
            child.StandardInput.WriteLine("maximize");
            await Expect("最大化窗口上有独立小窗", false, true, null, overlay: true);
            await Expect("最大化窗口上有独立小窗", true, false, null, overlay: true);
            child.StandardInput.WriteLine("minimize");
            await Expect("后方最大化窗口最小化", true, true, null, overlay: true, minimized: true);
        }
        finally
        {
            // EOF closes the child, including on failure. Never close or focus
            // the user's previous window. Windows restores focus on its own.
            child.StandardInput.Close();
            try { await child.WaitForExitAsync().WaitAsync(TimeSpan.FromMilliseconds(650)); }
            catch (TimeoutException) { if (!child.HasExited) child.Kill(); }
        }

        async Task Expect(string phase, bool includeMaximized, bool visible, Rectangle? bounds,
            bool overlay = false, bool minimized = false)
        {
            dock.ApplyAppearance(options with { MaximizeHide = includeMaximized }, false);
            var clock = Stopwatch.StartNew();
            long stable = -1;
            int limit = probe == 0 ? 3200 : 1500;
            bool geometry = false;
            while (clock.ElapsedMilliseconds < limit)
            {
                await Task.Delay(25, token);
                if (child.HasExited) throw new InvalidOperationException("测试窗口已关闭");
                nint foreground = GetForegroundWindow();
                GetWindowThreadProcessId(foreground, out uint pid);
                if (pid != child.Id)
                {
                    if (probe != 0) throw new InvalidOperationException("已切换前台窗口，测试停止");
                    continue;
                }
                if (probe == 0) probe = foreground;
                geometry = (minimized ? IsIconic(probe) : Matches(probe, bounds, work)) && (overlay
                    ? foreground != probe && Matches(foreground, Rectangle.Empty, work)
                    : foreground == probe);
                if (!geometry || dock.IsVisible != visible || IsWindowVisible(dockHandle) != visible)
                {
                    stable = -1;
                    continue;
                }
                if (stable < 0) stable = clock.ElapsedMilliseconds;
                // Require agreement for longer than a visibility polling cycle.
                if (clock.ElapsedMilliseconds - stable < 240) continue;
                Console.WriteLine($"{phase}，MaximizeHide={includeMaximized}，Dock {(visible ? "可见" : "隐藏")}。");
                return;
            }
            if (probe == 0) throw new InvalidOperationException("测试窗口未获得前台焦点");
            if (!geometry) throw new InvalidOperationException(phase + "未达到预期尺寸或样式");
            throw new InvalidOperationException($"{phase}，MaximizeHide={includeMaximized}，Dock 未能{(visible ? "恢复" : "隐藏")}");
        }
    }

    private static bool Matches(nint hwnd, Rectangle? expected, Rectangle work)
    {
        if (!IsWindowVisible(hwnd) || !GetWindowRect(hwnd, out var r)) return false;
        bool caption = (GetWindowLongW(hwnd, -16) & 0x00C00000) == 0x00C00000;
        if (expected == null) return IsZoomed(hwnd) && caption;
        if (IsZoomed(hwnd)) return false;
        var bounds = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
        if (!expected.Value.IsEmpty) return !caption && bounds == expected.Value;
        return caption && work.Contains(bounds) && bounds.Width < work.Width && bounds.Height < work.Height;
    }

    private static void RunForeground()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        var monitor = Screen.PrimaryScreen!;
        var work = monitor.WorkingArea;
        var stage = new TextBlock { Text = "普通最大化", FontSize = 17, HorizontalAlignment = HorizontalAlignment.Center };
        var window = new Window
        {
            Title = "DotDock 正在测试窗口", Width = 480, Height = 230, Left = work.Left, Top = work.Top,
            WindowStyle = WindowStyle.SingleBorderWindow, WindowState = WindowState.Maximized,
            Background = new SolidColorBrush(Color.FromRgb(24, 36, 58)), Foreground = Brushes.White,
            FontFamily = new FontFamily("Microsoft YaHei UI"), ShowActivated = true,
            Content = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock { Text = "DotDock 正在测试窗口", FontSize = 23, FontWeight = FontWeights.SemiBold,
                        HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 12) },
                    stage,
                    new TextBlock { Text = "几秒后自动关闭，按 Esc 可提前结束", Opacity = .78, FontSize = 13,
                        HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 0) }
                }
            }
        };
        var watchdog = new DispatcherTimer { Interval = Timeout };
        watchdog.Tick += (_, _) => window.Close();
        window.Closed += (_, _) => watchdog.Stop();
        window.KeyDown += (_, e) => { if (e.Key == Key.Escape) window.Close(); };
        window.Loaded += async (_, _) =>
        {
            watchdog.Start();
            nint hwnd = new WindowInteropHelper(window).Handle;
            Window? overlay = null;
            if (!window.IsActive) window.Activate();
            while (window.IsVisible)
            {
                string? command = await Task.Run(() => Console.ReadLine());
                if (!window.IsVisible) return;
                if (GetForegroundWindow() != (overlay == null ? hwnd : new WindowInteropHelper(overlay).Handle)) break;
                if (command == "overlay")
                {
                    // Deliberately leave Owner unset. Following GA_ROOTOWNER cannot find the backdrop.
                    var area = SystemParameters.WorkArea;
                    overlay = new Window
                    {
                        Title = "独立小窗 · 按 Esc 结束测试", Width = 300, Height = 120,
                        Left = area.Left + (area.Width - 300) / 2, Top = area.Top + (area.Height - 120) / 2,
                        Topmost = true
                    };
                    overlay.KeyDown += (_, e) => { if (e.Key == Key.Escape) window.Close(); };
                    overlay.Show();
                    continue;
                }
                if (command == "maximize" && overlay != null)
                {
                    window.WindowState = WindowState.Maximized;
                    overlay.Activate();
                    continue;
                }
                if (command == "minimize")
                {
                    ShowWindow(hwnd, 7); // SW_SHOWMINNOACTIVE keeps the overlay focused.
                    continue;
                }
                if (command is not ("work" or "full" or "small")) break;
                bool small = command == "small";
                window.WindowState = WindowState.Normal;
                window.WindowStyle = small ? WindowStyle.SingleBorderWindow : WindowStyle.None;
                window.ResizeMode = small ? ResizeMode.CanResize : ResizeMode.NoResize;
                var bounds = command == "full" ? monitor.Bounds : work;
                if (small)
                {
                    double dpi = VisualTreeHelper.GetDpi(window).DpiScaleX;
                    int w = Math.Min(work.Width * 3 / 4, (int)(480 * dpi));
                    int h = Math.Min(work.Height * 3 / 4, (int)(230 * dpi));
                    bounds = new Rectangle(work.Left + (work.Width - w) / 2, work.Top + (work.Height - h) / 2, w, h);
                }
                stage.Text = small ? "居中小窗" : command == "work" ? "无边框工作区" : "无边框全屏";
                if (!SetWindowPos(hwnd, 0, bounds.X, bounds.Y, bounds.Width, bounds.Height, 0x14)) break;
            }
            if (window.IsVisible) window.Close();
        };
        app.Run(window);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(uint pid);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out NativeRect rect);
    [DllImport("user32.dll")] private static extern uint GetWindowLongW(nint hwnd, int index);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hwnd, int command);
    [DllImport("user32.dll")] private static extern bool IsZoomed(nint hwnd);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
}
