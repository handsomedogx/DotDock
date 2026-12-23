using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using DotDock;
using ComData = System.Runtime.InteropServices.ComTypes.IDataObject;

internal static class DropProbe
{
    private const DragDropEffects Allowed = DragDropEffects.Copy | DragDropEffects.Link;
    private const uint LeftButton = 1;

    public static async Task<bool> DropAsync(Point screenPixel, string[] testFiles)
    {
        if (Application.Current is not { } app || !app.Dispatcher.CheckAccess() ||
            testFiles is not { Length: > 0 } || Array.Exists(testFiles, string.IsNullOrWhiteSpace) ||
            screenPixel.X is not (>= int.MinValue and <= int.MaxValue) ||
            screenPixel.Y is not (>= int.MinValue and <= int.MaxValue))
            return false;

        // A separate COM data source exercises WPF's external IDataObject conversion.
        var files = new System.Windows.Forms.DataObject(DataFormats.FileDrop, testFiles.Clone());
        await Dispatcher.Yield(DispatcherPriority.Input);
        if (app.MainWindow is not DockWindow dock) return false;
        nint hwnd = new WindowInteropHelper(dock).Handle;
        long point = ((long)Math.Round(screenPixel.Y) << 32) | (uint)(int)Math.Round(screenPixel.X);
        bool IsTarget() => hwnd != 0 && dock.IsVisible && dock.Title == "DotDock" &&
            app.MainWindow == dock && new WindowInteropHelper(dock).Handle == hwnd &&
            GetWindowThreadProcessId(hwnd, out uint pid) != 0 && pid == Environment.ProcessId &&
            WindowFromPhysicalPoint(point) == hwnd;
        if (!IsTarget()) return false;

        // Windows' OLE registration property is process-local and undocumented. Fail
        // closed if unavailable. Never start a global drag loop or move the cursor.
        nint registration = GetPropW(hwnd, "OleDropTargetInterface");
        Guid iid = new("00000122-0000-0000-C000-000000000046"); // IDropTarget
        if (registration == 0 || Marshal.QueryInterface(registration, in iid, out nint target) != 0)
            return false;

        bool entered = false;
        nint data = 0;
        try
        {
            data = Marshal.GetComInterfaceForObject<System.Windows.Forms.DataObject, ComData>(files);
            var enter = Method<Transfer>(target, 3);
            var over = Method<Over>(target, 4);
            var drop = Method<Transfer>(target, 6);
            var effect = Allowed;
            if (enter(target, data, LeftButton, point, ref effect) != 0) return false;
            entered = true;
            effect = Allowed;
            if (!IsTarget() || over(target, LeftButton, point, ref effect) != 0 ||
                (effect & Allowed) == 0 || !IsTarget()) return false;

            effect = Allowed;
            entered = false; // Drop itself ends the drag, regardless of the resulting effect.
            return drop(target, data, 0, point, ref effect) == 0 &&
                effect is DragDropEffects.Copy or DragDropEffects.Link;
        }
        finally
        {
            if (entered) Method<Leave>(target, 5)(target);
            if (data != 0) Marshal.Release(data);
            Marshal.Release(target);
        }
    }

    // Calling the COM slots directly also works when a managed WPF drop target
    // would otherwise unwrap to its private managed interface in the same STA.
    private static T Method<T>(nint target, int slot) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(target), slot * IntPtr.Size));

    private delegate int Transfer(nint target, nint data, uint keys, long point, ref DragDropEffects effect);
    private delegate int Over(nint target, uint keys, long point, ref DragDropEffects effect);
    private delegate int Leave(nint target);

    [DllImport("user32.dll")] private static extern nint WindowFromPhysicalPoint(long point);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern nint GetPropW(nint hwnd, string name);
}
