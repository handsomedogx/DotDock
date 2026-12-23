using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Threading;

namespace DotDock;

internal static class DesktopOperations
{
    private static readonly char[] InvalidNameChars = Path.GetInvalidFileNameChars();
    private const string BadPath = "路径无效，请刷新后重试";
    private const string NoRecycle = "此项目无法安全移入回收站，已停止操作";

    public static string? Rename(string path, string newName, bool folder)
    {
        if (NameError(newName) is string error) return error;
        try
        {
            if (!TryPath(path, false, out string source)) return BadPath;
            var attributes = File.GetAttributes(source);
            if (attributes.HasFlag(FileAttributes.Directory) != folder) return "项目类型已变化，请刷新后重试";
            string target = Path.Combine(Path.GetDirectoryName(source)!, newName);
            if (source == target) return null;
            // The kernel checks collisions during the rename, including a race
            // with another creator. No replace, copy or cross-volume fallback.
            return MoveFileExW(source, target, 0) ? null : Failure(Marshal.GetLastWin32Error());
        }
        catch (Exception ex) when (Expected(ex)) { return Failure(ex.HResult); }
    }

    public static string? MoveInto(DesktopItem item, string folder)
    {
        try
        {
            if (!TryPath(item.Path, false, out var source) || !TryPath(folder, true, out var directory))
                return BadPath;
            if (directory.Equals(source, StringComparison.OrdinalIgnoreCase) ||
                directory.StartsWith(source + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                return "不能将文件夹移入自身或其子文件夹";
            if (!Directory.Exists(directory)) return "目标文件夹不可用，请刷新后重试";
            if (File.GetAttributes(source).HasFlag(FileAttributes.Directory) != item.IsFolder)
                return "项目类型已变化，请刷新后重试";
            string target = Path.Combine(directory, Path.GetFileName(source));
            // No replacement or copy/delete fallback if the destination changes during the drag.
            if (MoveFileExW(source, target, 0)) return null;
            int code = Marshal.GetLastWin32Error();
            if (code == 17) return "跨磁盘移动请使用资源管理器";
            if (File.Exists(target) || Directory.Exists(target)) return "目标文件夹中已有同名项目，未移动";
            return Failure(code);
        }
        catch (Exception ex) when (Expected(ex)) { return Failure(ex.HResult); }
    }

    public static string? CreateFolder(string parent, string newName) => Create(parent, newName, true);
    public static string? CreateTextFile(string parent, string newName) => Create(parent, newName, false);

    private static string? Create(string parent, string newName, bool folder)
    {
        if (NameError(newName) is string error) return error;
        try
        {
            if (!TryPath(parent, true, out string directory)) return BadPath;
            string target = Path.Combine(directory, newName);
            // Create only this leaf. Directory.CreateDirectory would also create
            // missing parents and report success for an already existing folder.
            if (folder) return CreateDirectoryW(target, 0) ? null : Failure(Marshal.GetLastWin32Error());
            using var file = File.Open(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            return null;
        }
        catch (Exception ex) when (Expected(ex)) { return Failure(ex.HResult); }
    }

    private static string? NameError(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "请输入名称";
        if (name.Length > 255) return "名称过长，请缩短后重试";
        if (name[^1] is '.' or ' ') return "名称不能以点或空格结尾";
        if (name.IndexOfAny(InvalidNameChars) >= 0) return "名称不能包含路径分隔符或其他无效字符";

        int dot = name.IndexOf('.');
        string stem = (dot < 0 ? name : name[..dot]).TrimEnd(' ').ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" or "CLOCK$" ||
            (stem.Length == 4 && (stem[..3] is "COM" or "LPT") && "0123456789¹²³".Contains(stem[3])))
            return "这是 Windows 保留名称，请换一个";
        return null;
    }

    private static bool TryPath(string path, bool parent, out string full)
    {
        full = "";
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return false;
        path = Path.TrimEndingDirectorySeparator(path.Replace('/', '\\'));
        bool unc = path.StartsWith(@"\\", StringComparison.Ordinal);
        if (!unc && (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\'))
            return false;
        // Validate before normalization: never let GetFullPath consume "..",
        // a device prefix, a wildcard, or a named data stream.
        string components = path[(unc ? 2 : 3)..];
        if (components.Length != 0)
        {
            var parts = components.Split('\\');
            if (unc && parts.Length < 2) return false;
            foreach (var part in parts)
                if (NameError(part) != null) return false;
        }
        else if (unc) return false;

        full = Path.GetFullPath(path);
        if (!string.Equals(path, full, StringComparison.OrdinalIgnoreCase)) return false;
        if (!parent && Path.GetDirectoryName(full) == null) return false;
        return true;
    }

    public static string? Recycle(nint owner, string path)
    {
        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
            return "请在窗口线程上移入回收站";
        try
        {
            if (!TryPath(path, false, out string source)) return BadPath;
            if (!CanRecycle(source)) return NoRecycle;
            return RecycleOne(owner, source);
        }
        catch (Exception ex) when (Expected(ex)) { return Failure(ex.HResult); }
    }

    private static bool CanRecycle(string source)
    {
        // A mapped drive, UNC target or redirected directory may not have a
        // local Recycle Bin. Never descend through a junction to find out.
        if (source[0] == '\\' || new DriveInfo(source[..3]).DriveType != DriveType.Fixed) return false;
        for (int start = 3; ; )
        {
            int end = source.IndexOf('\\', start);
            string item = end < 0 ? source : source[..end];
            if (Path.GetFileName(item).Equals("$Recycle.Bin", StringComparison.OrdinalIgnoreCase) ||
                File.GetAttributes(item).HasFlag(FileAttributes.ReparsePoint)) return false;
            if (end < 0) return true;
            start = end + 1;
        }
    }

    private static string? RecycleOne(nint owner, string path)
    {
        const uint recycleOnDelete = 0x00080000, addUndoRecord = 0x20000000;
        const uint wantNukeWarning = 0x4000, noConnectedElements = 0x2000, noRecursion = 0x1000;
        var guard = new RecycleGuard();
        var operation = (IFileOperation)new FileOperation();
        IShellItem? item = null;
        try
        {
            SHCreateItemFromParsingName(path, 0, typeof(IShellItem).GUID, out item);
            item.GetDisplayName(0x80058000, out string resolved); // SIGDN_FILESYSPATH
            if (!string.Equals(path, resolved, StringComparison.OrdinalIgnoreCase)) return NoRecycle;
            if (owner != 0) operation.SetOwnerWindow(owner);
            // Preserve Shell warnings and error UI. Never answer a prompt on
            // the user's behalf, retry as a hard delete, or operate on siblings.
            operation.SetOperationFlags(recycleOnDelete | addUndoRecord | wantNukeWarning |
                noConnectedElements | noRecursion);
            operation.DeleteItem(item, guard);
            int hr = operation.PerformOperations();
            operation.GetAnyOperationsAborted(out bool aborted);
            if (guard.Refused) return NoRecycle;
            if (hr < 0) return Failure(hr);
            if (guard.Status < 0) return Failure(guard.Status);
            if (aborted || guard.Status == 0x00270005) return "移入回收站已取消"; // COPYENGINE_S_USER_IGNORED
            return guard.Recycled ? null : "系统未确认项目已移入回收站，请检查原位置";
        }
        finally
        {
            if (item != null) Marshal.ReleaseComObject(item);
            Marshal.ReleaseComObject(operation);
        }
    }

    private static bool Expected(Exception ex) => ex is IOException or UnauthorizedAccessException
        or ArgumentException or NotSupportedException or SecurityException or COMException or InvalidCastException;

    private static string Failure(int code) => (uint)code switch
    {
        0x80270000 or 0x80270001 or 0x80004004 => "操作已取消",
        0x80270037 => "项目超出回收站容量，已停止操作",
        0x80270035 or 0x80270036 or 0x80270038 or 0x8027003A => NoRecycle,
        _ => (code & 0xffff) switch
        {
            2 or 3 => "项目或所在文件夹已移动，请刷新后重试",
            5 or 19 or 1314 => "没有权限修改此项目",
            32 or 33 => "项目正在使用，请关闭后重试",
            80 or 183 => "同名项目已存在，请换一个名称",
            112 => "磁盘空间不足",
            123 or 161 or 267 => BadPath,
            206 => "路径过长，请缩短名称",
            1223 => "操作已取消",
            _ => "操作未完成，请检查权限和项目状态"
        }
    };

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool MoveFileExW(string source, string target, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool CreateDirectoryW(string path, nint security);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, nint context, in Guid iid, out IShellItem item);

    [ComImport, Guid("3AD05575-8857-4850-9277-11B85BDB8E09")]
    private class FileOperation { }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler();
        void GetParent();
        void GetDisplayName(uint format, [MarshalAs(UnmanagedType.LPWStr)] out string name);
    }

    [ComImport, Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        void Advise();
        void Unadvise();
        void SetOperationFlags(uint flags);
        void SetProgressMessage();
        void SetProgressDialog();
        void SetProperties();
        void SetOwnerWindow(nint owner);
        void ApplyPropertiesToItem();
        void ApplyPropertiesToItems();
        void RenameItem();
        void RenameItems();
        void MoveItem();
        void MoveItems();
        void CopyItem();
        void CopyItems();
        void DeleteItem(IShellItem item, IFileOperationProgressSink sink);
        void DeleteItems();
        void NewItem();
        [PreserveSig] int PerformOperations();
        void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }

    [ComImport, Guid("04B0F1A7-9490-44BC-96E1-4296A31252E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperationProgressSink
    {
        [PreserveSig] int StartOperations();
        [PreserveSig] int FinishOperations(int hr);
        [PreserveSig] int PreRenameItem(uint flags, nint item, nint name);
        [PreserveSig] int PostRenameItem(uint flags, nint item, nint name, int hr, nint result);
        [PreserveSig] int PreMoveItem(uint flags, nint item, nint target, nint name);
        [PreserveSig] int PostMoveItem(uint flags, nint item, nint target, nint name, int hr, nint result);
        [PreserveSig] int PreCopyItem(uint flags, nint item, nint target, nint name);
        [PreserveSig] int PostCopyItem(uint flags, nint item, nint target, nint name, int hr, nint result);
        [PreserveSig] int PreDeleteItem(uint flags, nint item);
        [PreserveSig] int PostDeleteItem(uint flags, nint item, int hr, nint result);
        [PreserveSig] int PreNewItem(uint flags, nint folder, nint name);
        [PreserveSig] int PostNewItem(uint flags, nint folder, nint name, nint template, uint attrs, int hr, nint result);
        [PreserveSig] int UpdateProgress(uint total, uint done);
        [PreserveSig] int ResetTimer();
        [PreserveSig] int PauseTimer();
        [PreserveSig] int ResumeTimer();
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class RecycleGuard : IFileOperationProgressSink
    {
        private const int Abort = unchecked((int)0x80004004);
        private bool started;
        public bool Refused { get; private set; }
        public bool Recycled { get; private set; }
        public int Status { get; private set; }

        public int PreDeleteItem(uint flags, nint item)
        {
            const uint recycle = 0x80; // TSF_DELETE_RECYCLE_IF_POSSIBLE
            if (Refused || started || item == 0 || (flags & recycle) == 0)
            {
                Refused = true;
                return Abort;
            }
            started = true;
            return 0;
        }

        public int PostDeleteItem(uint flags, nint item, int hr, nint result)
        {
            Status = hr;
            // The Shell returns the new Recycle Bin item only for a real recycle.
            Recycled = started && hr >= 0 && result != 0;
            return 0;
        }

        public int StartOperations() => 0;
        public int FinishOperations(int hr) => 0;
        public int PreRenameItem(uint flags, nint item, nint name) => Abort;
        public int PostRenameItem(uint flags, nint item, nint name, int hr, nint result) => 0;
        public int PreMoveItem(uint flags, nint item, nint target, nint name) => Abort;
        public int PostMoveItem(uint flags, nint item, nint target, nint name, int hr, nint result) => 0;
        public int PreCopyItem(uint flags, nint item, nint target, nint name) => Abort;
        public int PostCopyItem(uint flags, nint item, nint target, nint name, int hr, nint result) => 0;
        public int PreNewItem(uint flags, nint folder, nint name) => Abort;
        public int PostNewItem(uint flags, nint folder, nint name, nint template, uint attrs, int hr, nint result) => 0;
        public int UpdateProgress(uint total, uint done) => 0;
        public int ResetTimer() => 0;
        public int PauseTimer() => 0;
        public int ResumeTimer() => 0;
    }
}
