using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using static System.Environment;

namespace DotDock;

internal sealed class DesktopShell : IDisposable
{
    private const int SwHide = 0, SwShowNoActivate = 8;
    private const int GwlStyle = -16, WsVisible = 0x10000000;

    private nint _list;
    private bool _initiallyVisible;
    private bool _restoreOnExit;
    private bool? _pending;
    private long _pendingUntil;
    private bool _disposed;

    // Look up the view again on each query. Explorer can recreate it or
    // reparent it between Progman and WorkerW during wallpaper changes.
    public bool? IconsVisible
    {
        get
        {
            if (_disposed) return null;
            nint list = FindIconList();
            if (list == 0) return null;
            int style = GetWindowLongW(list, GwlStyle);
            if (style == 0) return null;
            bool visible = (style & WsVisible) != 0;
            if (list != _list)
            {
                _list = list;
                _initiallyVisible = visible;
                _restoreOnExit = false;
                _pending = null;
            }

            // The shell processes ShowWindowAsync on its own thread. Keep
            // the icon and quick successive clicks in sync until it catches up.
            if (_pending.HasValue && visible != _pending && TickCount64 < _pendingUntil)
                return _pending;

            _pending = null;
            if (visible) _restoreOnExit = false;
            return visible;
        }
    }

    public bool ToggleIcons()
    {
        if (IconsVisible is not bool visible) return false;
        // Only affect this live icon list. Leave the user's Explorer
        // preference, desktop files, wallpaper and taskbar untouched.
        if (!ShowWindowAsync(_list, visible ? SwHide : SwShowNoActivate)) return false;
        _pending = !visible;
        _pendingUntil = TickCount64 + 500;
        _restoreOnExit = visible && _initiallyVisible;
        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        if (IconsVisible == false && _restoreOnExit)
            ShowWindowAsync(_list, SwShowNoActivate);
        _disposed = true;
    }

    private static nint FindIconList()
    {
        nint shell = GetShellWindow();
        if (shell == 0 || GetWindowThreadProcessId(shell, out uint explorer) == 0)
            return 0;

        nint ListUnder(nint host)
        {
            nint view = FindWindowExW(host, 0, "SHELLDLL_DefView", null);
            if (view == 0) return 0;
            nint list = FindWindowExW(view, 0, "SysListView32", null);
            return list != 0 && GetWindowThreadProcessId(list, out uint pid) != 0 && pid == explorer
                ? list : 0;
        }

        nint list = ListUnder(shell);
        if (list != 0) return list;
        nint worker = 0;
        while ((worker = FindWindowExW(0, worker, "WorkerW", null)) != 0)
        {
            list = ListUnder(worker);
            if (list != 0) return list;
        }
        return 0;
    }

    // Can run on a worker thread. Success means Windows accepted the launch.
    public static bool Launch(string key) => key switch
    {
        "files"    => Start(Path.Combine(GetFolderPath(SpecialFolder.Windows), "explorer.exe")),
        "recyclebin" => Start(Path.Combine(GetFolderPath(SpecialFolder.Windows), "explorer.exe"), "shell:RecycleBinFolder"),
        "web"      => OpenBrowser(),
        "photos"   => OpenProtocol("ms-photos") || Start(GetFolderPath(SpecialFolder.MyPictures)),
        "music"    => OpenProtocol("ms-media-player") || OpenProtocol("mswindowsmusic")
                      || Start(GetFolderPath(SpecialFolder.MyMusic)),
        "notes"    => Start(Path.Combine(SystemDirectory, "notepad.exe")),
        "terminal" => Start(Path.Combine(GetFolderPath(SpecialFolder.LocalApplicationData),
                          "Microsoft", "WindowsApps", "wt.exe"))
                      || Start(Path.Combine(SystemDirectory, "cmd.exe")),
        "settings" => OpenProtocol("ms-settings"),
        _          => false
    };

    private static bool OpenBrowser()
    {
        const uint executable = 2;
        string? path = Association("https", executable);
        if (path == null || !Path.IsPathFullyQualified(path)) return false;
        string args = Path.GetFileNameWithoutExtension(path).ToLowerInvariant() switch
        {
            "firefox" => "-new-window about:blank",
            "chrome" or "msedge" or "brave" or "vivaldi" or "opera" => "--new-window about:blank",
            _ => "about:blank"
        };
        return Start(path, args);
    }

    private static bool OpenProtocol(string scheme)
    {
        const uint progId = 20;
        return Association(scheme, progId) != null && Start(scheme + ":");
    }

    private static string? Association(string scheme, uint kind)
    {
        const uint isProtocol = 0x1000;
        var value = new StringBuilder(1024);
        uint length = (uint)value.Capacity;
        return AssocQueryStringW(isProtocol, kind, scheme, null, value, ref length) == 0
            && value.Length > 0 ? value.ToString() : null;
    }

    private static bool Start(string path, string arguments = "")
    {
        if (string.IsNullOrEmpty(path)) return false;
        try
        {
            // Shell activations, including UWP protocols, can succeed without
            // creating a new process handle.
            using var process = Process.Start(new ProcessStartInfo(path, arguments)
            {
                UseShellExecute = true,
                ErrorDialog = false,
                WorkingDirectory = GetFolderPath(SpecialFolder.UserProfile)
            });
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            return false;
        }
    }

    [DllImport("user32.dll")]
    private static extern nint GetShellWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint FindWindowExW(nint parent, nint after, string className, string? title);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    [DllImport("user32.dll")]
    private static extern int GetWindowLongW(nint window, int index);

    [DllImport("user32.dll")]
    private static extern bool ShowWindowAsync(nint window, int command);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int AssocQueryStringW(uint flags, uint kind, string association,
        string? extra, [Out] StringBuilder output, ref uint length);
}
