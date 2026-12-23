using System;
using System.Collections.Specialized;
using System.IO;
using System.Runtime.InteropServices;
using Forms = System.Windows.Forms;

namespace DotDock;

// Called from the mini desktop's STA. Windows owns all filesystem operations.
internal static class DesktopClipboard
{
    private const uint FileDrop = 15; // CF_HDROP
    private const string Busy = "剪贴板正忙，请稍后重试";
    private static readonly Guid FolderView = new("3981E226-F559-11D3-8E3A-00C04F6837D5"); // BHID_SFViewObject

    public static bool HasFiles() => IsClipboardFormatAvailable(FileDrop);

    public static string? PutFile(string path, bool cut) => Write(path, cut);
    public static string? PutPath(string path) => Write(path, null);

    private static string? Write(string path, bool? cut)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || path.Contains('\0'))
            return "路径无效";
        try
        {
            var data = new Forms.DataObject();
            if (cut is bool move)
            {
                if (!Path.Exists(path)) return "找不到文件或文件夹";
                data.SetFileDropList(new StringCollection { path });
                // A cut only advertises DROPEFFECT_MOVE. No source is changed here.
                int effect = move ? (int)Forms.DragDropEffects.Move : (int)Forms.DragDropEffects.Copy;
                data.SetData("Preferred DropEffect", false, new MemoryStream(BitConverter.GetBytes(effect)));
            }
            else data.SetText(path, Forms.TextDataFormat.UnicodeText);

            // Flush the OLE data so Explorer can paste even after DotDock exits.
            Forms.Clipboard.SetDataObject(data, true, 3, 25);
            return null;
        }
        catch (ExternalException) { return Busy; }
        catch (Exception e) when (e is not OutOfMemoryException) { return "无法写入剪贴板"; }
    }

    public static string? Paste(nint owner, string destination)
    {
        uint sequence = GetClipboardSequenceNumber();
        if (!HasFiles()) return "剪贴板中没有可粘贴的文件";
        if (string.IsNullOrWhiteSpace(destination) || !Path.IsPathFullyQualified(destination) ||
            !Directory.Exists(destination)) return "目标文件夹不可用";

        IShellItem? folder = null;
        IContextMenu? menu = null;
        try
        {
            SHCreateItemFromParsingName(destination, 0, typeof(IShellItem).GUID, out folder);
            folder.BindToHandler(0, FolderView, typeof(IContextMenu).GUID, out menu);
            if (sequence != GetClipboardSequenceNumber()) return "剪贴板已更改，请重新粘贴";

            // Invoke the folder background's canonical paste command once. The
            // Shell negotiates copy/move, manages cut state and shows conflict UI.
            var command = new CommandInfo
            {
                Size = Marshal.SizeOf<CommandInfo>(),
                Mask = 0x100, // CMIC_MASK_NOASYNC
                Owner = owner,
                Verb = "paste",
                Show = 1
            };
            int result = menu.InvokeCommand(in command);
            return result == 0 ? null : PasteError(result);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return PasteError(e.HResult); }
        finally
        {
            if (menu != null) Marshal.ReleaseComObject(menu);
            if (folder != null) Marshal.ReleaseComObject(folder);
        }
    }

    private static string PasteError(int result) => unchecked((uint)result) switch
    {
        1 or 0x80004004 or 0x800704C7 or 0x800703E3 or 0x80270000 or 0x80270001 => "已取消粘贴",
        >= 0x800401D0 and <= 0x800401D4 => Busy,
        0x80070005 or 0x80270021 or 0x80270022 => "没有权限访问文件或目标位置",
        0x80070002 or 0x80070003 or 0x80270023 or 0x80270024 => "找不到文件或文件夹",
        0x80270003 or 0x8027000A => "源位置和目标位置相同",
        0x80270009 => "不能粘贴到自身的子文件夹",
        _ => "无法粘贴，请检查文件和目标位置"
    };

    [DllImport("user32.dll")]
    private static extern bool IsClipboardFormatAvailable(uint format);

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, nint context, in Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItem item);

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(nint context, in Guid handler, in Guid iid,
            [MarshalAs(UnmanagedType.Interface)] out IContextMenu menu);
    }

    [ComImport, Guid("000214E4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu
    {
        [PreserveSig] int QueryContextMenu(nint menu, uint index, uint first, uint last, uint flags);
        [PreserveSig] int InvokeCommand(in CommandInfo command);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    private struct CommandInfo
    {
        public int Size, Mask;
        public nint Owner;
        [MarshalAs(UnmanagedType.LPStr)] public string Verb;
        public nint Parameters, Directory;
        public int Show, HotKey;
        public nint Icon;
    }
}
