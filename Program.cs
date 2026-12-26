using System;
using System.Diagnostics;
using System.Threading;
using System.Windows;

namespace DotDock;

internal static class Program
{
    public static bool StartReplacement()
    {
        if (Environment.ProcessPath is not string executable) return false;
        try
        {
            using var next = Process.Start(new ProcessStartInfo(executable)
            {
                ArgumentList = { "--restart-after", Environment.ProcessId.ToString() }
            });
            return next != null;
        }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }

    [STAThread]
    public static void Main(string[] args)
    {
        // Use Windows pointer input. The legacy WISP provider can wait on a
        // terminated pen worker while a popup relinquishes capture on exit.
        AppContext.SetSwitch("Switch.System.Windows.Input.Stylus.EnablePointerSupport",true);
        // Wait for the previous instance to release its named events before claiming them.
        if (args is ["--restart-after", var value] && int.TryParse(value, out int pid) && pid > 0)
        {
            try
            {
                using var previous = Process.GetProcessById(pid);
                if (!previous.WaitForExit(15000)) return;
            }
            catch (ArgumentException) { } // Already exited.
        }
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
