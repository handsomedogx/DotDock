using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;

namespace DotDock;

internal static class ShellActions
{
    private static readonly Guid ShellUiObject = new("3981E225-F559-11D3-8E3A-00C04F6837D5");
    private const uint FirstCommand = 1, LastCommand = 0x7fff;
    private const int DrawItem = 0x002b, MeasureItem = 0x002c, InitMenuPopup = 0x0117, MenuChar = 0x0120;

    // OpenProjectInCodex is the Directory verb registered by the ChatGPT MSIX.
    private static readonly Guid ChatGptProjectCommand = new("D28D30E7-17F3-41D9-93F0-9BAE6DC4884B");
    private static readonly Guid ShellItemArray = new("B63EA76D-1F85-456F-A19C-48159EFA858B");

    public static bool OpenInChatGPT(string folder) => InShell(folder, () =>
    {
        if (!Directory.Exists(folder)) return false;
        IShellItem? item = null;
        nint selection = 0;
        IExplorerCommand? command = null;
        try
        {
            if (SHCreateItemFromParsingName(folder, 0, typeof(IShellItem).GUID, out item) < 0 || item == null ||
                SHCreateShellItemArrayFromShellItem(item, ShellItemArray, out selection) < 0 || selection == 0)
                return false;
            command = (IExplorerCommand?)Activator.CreateInstance(Type.GetTypeFromCLSID(ChatGptProjectCommand)!);
            return command?.Invoke(selection, 0) == 0;
        }
        finally
        {
            if (command != null) Marshal.ReleaseComObject(command);
            if (selection != 0) Marshal.Release(selection);
            if (item != null) Marshal.ReleaseComObject(item);
        }
    });

    public static bool Reveal(string path) => InShell(path, () =>
    {
        nint pidl = 0;
        try
        {
            // A zero selection count asks Explorer to select this absolute
            // PIDL in its parent, including when the item itself is a folder.
            return SHParseDisplayName(path, 0, out pidl, 0, out _) >= 0 && pidl != 0 &&
                   SHOpenFolderAndSelectItems(pidl, 0, 0, 0) >= 0;
        }
        finally { Marshal.FreeCoTaskMem(pidl); }
    });

    public static bool Properties(nint owner, string path) =>
        InShell(path, () => SHObjectProperties(owner, 2 /* SHOP_FILEPATH */, path, null));

    // Called on the WPF owner thread after the custom popup has released capture.
    public static bool ShowClassicMenu(nint owner, string path, Point physicalPoint, bool queryOnly=false) => InShell(path, () =>
    {
        if (owner == 0 || Thread.CurrentThread.GetApartmentState() != ApartmentState.STA ||
            HwndSource.FromHwnd(owner) is not { IsDisposed: false } source ||
            !source.CheckAccess() || !IsWindowVisible(owner)) return false;

        int x = checked((int)Math.Round(physicalPoint.X)), y = checked((int)Math.Round(physicalPoint.Y));
        IShellItem? item = null;
        IContextMenu? menu = null;
        nint popup = 0;
        try
        {
            // BHID_SFUIObject obtains the item's own shortcut menu, including
            // installed shell extensions. No verb is chosen during this step.
            if (SHCreateItemFromParsingName(path, 0, typeof(IShellItem).GUID, out item) < 0 || item == null ||
                item.BindToHandler(0, ShellUiObject, typeof(IContextMenu).GUID, out menu) < 0 || menu == null)
                return false;
            popup = CreatePopupMenu();
            if (popup == 0) return false;
            const uint extendedVerbs = 0x100;
            uint flags = GetKeyState(0x10) < 0 ? extendedVerbs : 0;
            int result = menu.QueryContextMenu(popup, 0, FirstCommand, LastCommand, flags);
            if (result < 0 || GetMenuItemCount(popup) <= 0) return false;
            if (queryOnly) return true;

            uint command = Track(source, owner, popup, menu, x, y);
            if (command == 0) return true; // dismissed without selecting anything
            if (source.IsDisposed || command < FirstCommand || command > LastCommand ||
                command - FirstCommand >= (uint)(result & 0xffff)) return false;

            // InvokeCommand takes a zero-based verb offset, not the menu ID.
            const uint unicode = 0x4000, point = 0x20000000, shift = 0x10000000, control = 0x40000000;
            string? directory = Path.GetDirectoryName(path);
            var info = new InvokeInfo
            {
                Size = (uint)Marshal.SizeOf<InvokeInfo>(),
                Mask = unicode | point | (GetKeyState(0x10) < 0 ? shift : 0) | (GetKeyState(0x11) < 0 ? control : 0),
                Owner = owner,
                Verb = (nint)(command - FirstCommand),
                VerbW = (nint)(command - FirstCommand),
                Directory = directory,
                DirectoryW = directory,
                Show = 1,
                X = x, Y = y
            };
            int status = menu.InvokeCommand(ref info);
            return status >= 0 || status == unchecked((int)0x800704C7); // ERROR_CANCELLED
        }
        finally
        {
            if (popup != 0) DestroyMenu(popup);
            if (menu != null) Marshal.ReleaseComObject(menu);
            if (item != null) Marshal.ReleaseComObject(item);
        }
    });

    private static uint Track(HwndSource source, nint owner, nint popup, IContextMenu menu, int x, int y)
    {
        // Both optional interfaces are views of the same RCW. Only the original
        // reference returned by BindToHandler is ours to release.
        var menu3 = menu as IContextMenu3;
        var menu2 = menu3 == null ? menu as IContextMenu2 : null;
        bool opened = false, failed = false;
        nint Forward(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
        {
            if (message is not (InitMenuPopup or DrawItem or MeasureItem or MenuChar)) return 0;
            if ((message is DrawItem or MeasureItem) && wParam != 0) return 0;
            if (message == InitMenuPopup && wParam == popup) opened = true;
            try
            {
                if (menu3 != null)
                {
                    if (menu3.HandleMenuMsg2((uint)message, wParam, lParam, out var result) == 0)
                    {
                        handled = true;
                        return result;
                    }
                }
                else if (menu2 != null && message != MenuChar &&
                         menu2.HandleMenuMsg((uint)message, wParam, lParam) == 0)
                {
                    handled = true;
                    return message == InitMenuPopup ? 0 : 1;
                }
            }
            catch (Exception) { failed = true; } // Never unwind through a native window procedure.
            return 0;
        }

        const uint returnCommand = 0x100, rightButton = 0x2;
        SetForegroundWindow(owner);
        HwndSourceHook hook = Forward;
        source.AddHook(hook);
        try
        {
            uint command = TrackPopupMenuEx(popup, returnCommand | rightButton, x, y, owner, 0);
            // A zero result means either cancel or failure to open the menu.
            if (failed || (command == 0 && !opened)) return uint.MaxValue;
            return command;
        }
        finally
        {
            if (!source.IsDisposed)
            {
                source.RemoveHook(hook);
                PostMessageW(owner, 0, 0, 0);
            }
        }
    }

    private static bool InShell(string path, Func<bool> action)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || !Path.Exists(path)) return false;
            uint mode = Thread.CurrentThread.GetApartmentState() == ApartmentState.STA ? 2u : 0u;
            if (CoInitializeEx(0, mode) < 0) return false;
            try { return action(); }
            finally { CoUninitialize(); }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct InvokeInfo
    {
        public uint Size, Mask;
        public nint Owner, Verb, Parameters;
        [MarshalAs(UnmanagedType.LPStr)] public string? Directory;
        public int Show;
        public uint HotKey;
        public nint Icon, Title, VerbW, ParametersW;
        [MarshalAs(UnmanagedType.LPWStr)] public string? DirectoryW;
        public nint TitleW;
        public int X, Y;
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        [PreserveSig] int BindToHandler(nint context, in Guid handler, in Guid iid,
            [MarshalAs(UnmanagedType.Interface)] out IContextMenu? menu);
    }

    // COM interop requires all preceding vtable slots in each declaration.
    [ComImport, Guid("A08CE4D0-FA25-44AB-B57C-C7B1C323E0B9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IExplorerCommand
    {
        [PreserveSig] int GetTitle(nint selection, out nint title);
        [PreserveSig] int GetIcon(nint selection, out nint icon);
        [PreserveSig] int GetToolTip(nint selection, out nint tip);
        [PreserveSig] int GetCanonicalName(out Guid name);
        [PreserveSig] int GetState(nint selection, int slow, out uint state);
        [PreserveSig] int Invoke(nint selection, nint context);
    }

    [DllImport("shell32.dll")]
    private static extern int SHCreateShellItemArrayFromShellItem(IShellItem item, in Guid iid, out nint selection);

    [ComImport, Guid("000214E4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu
    {
        [PreserveSig] int QueryContextMenu(nint menu, uint index, uint first, uint last, uint flags);
        [PreserveSig] int InvokeCommand([In] ref InvokeInfo info);
    }

    [ComImport, Guid("000214F4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu2
    {
        [PreserveSig] int QueryContextMenu(nint menu, uint index, uint first, uint last, uint flags);
        [PreserveSig] int InvokeCommand([In] ref InvokeInfo info);
        [PreserveSig] int GetCommandString(nuint id, uint flags, nint reserved, nint name, uint size);
        [PreserveSig] int HandleMenuMsg(uint message, nint wParam, nint lParam);
    }

    [ComImport, Guid("BCFCE0A0-EC17-11D0-8D10-00A0C90F2719"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu3
    {
        [PreserveSig] int QueryContextMenu(nint menu, uint index, uint first, uint last, uint flags);
        [PreserveSig] int InvokeCommand([In] ref InvokeInfo info);
        [PreserveSig] int GetCommandString(nuint id, uint flags, nint reserved, nint name, uint size);
        [PreserveSig] int HandleMenuMsg(uint message, nint wParam, nint lParam);
        [PreserveSig] int HandleMenuMsg2(uint message, nint wParam, nint lParam, out nint result);
    }

    [DllImport("ole32.dll")] private static extern int CoInitializeEx(nint reserved, uint mode);
    [DllImport("ole32.dll")] private static extern void CoUninitialize();
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHParseDisplayName(string path, nint context, out nint pidl, uint mask, out uint attributes);
    [DllImport("shell32.dll")] private static extern int SHOpenFolderAndSelectItems(nint folder, uint count, nint items, uint flags);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool SHObjectProperties(nint owner, uint type, string path, string? page);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHCreateItemFromParsingName(string path, nint context, in Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItem? item);
    [DllImport("user32.dll")] private static extern nint CreatePopupMenu();
    [DllImport("user32.dll")] private static extern bool DestroyMenu(nint menu);
    [DllImport("user32.dll")] private static extern int GetMenuItemCount(nint menu);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern short GetKeyState(int key);
    [DllImport("user32.dll")] private static extern bool PostMessageW(nint hwnd, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern uint TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint hwnd, nint parameters);
}
