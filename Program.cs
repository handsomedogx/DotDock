using System;
using System.Threading;
using System.Windows;

namespace DotDock;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // Use Windows pointer input. The legacy WISP provider can wait on a
        // terminated pen worker while a popup relinquishes capture on exit.
        AppContext.SetSwitch("Switch.System.Windows.Input.Stylus.EnablePointerSupport",true);
        using var wake = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\DotDock.Show.1", out bool first);
        bool customize=Array.IndexOf(args,"--settings")>=0;
        using var preferences = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\DotDock.Settings.1");
        if (!first) { (customize ? preferences : wake).Set(); return; }

        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        using var shell = new DesktopShell();
        var window = new DockWindow(shell,Preferences.Load());
        if (customize) window.OpenSettings();
        var registration = ThreadPool.RegisterWaitForSingleObject(wake,
            (_,_) => app.Dispatcher.BeginInvoke(window.Recenter), null, Timeout.Infinite, false);
        var openPanel = ThreadPool.RegisterWaitForSingleObject(preferences,
            (_,_) => app.Dispatcher.BeginInvoke(window.OpenSettings), null, Timeout.Infinite, false);
        app.SessionEnding += (_,_) => shell.Dispose();
        try { app.Run(window); }
        finally { registration.Unregister(null); openPanel.Unregister(null); }
    }
}
