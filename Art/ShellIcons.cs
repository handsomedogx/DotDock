using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace DotDock;

internal static class ShellIcons
{
    private static readonly Lazy<Task<Dispatcher>> Worker = new(StartWorker);
    private static StringBuilder? spareLinkBuffer;

    // Live only while one batch of visible desktop items is being drained.
    // Never key a shortcut by ".lnk": resolve its own metadata first, then
    // share only the exact resource, including the index and file revision.
    internal sealed class Batch
    {
        private readonly Dictionary<string, BitmapSource> types = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<(string Path, int Index, long Modified, long Size), BitmapSource> resources = new();

        public BitmapSource? CachedType(string ext, bool folder) =>
            types.GetValueOrDefault(folder ? "\\" : ext);

        public BitmapSource? TypeIcon(string ext, bool folder)
        {
            string key = folder ? "\\" : ext;
            if (types.TryGetValue(key, out var image)) return image;
            image = ByType(ext, folder);
            if (image != null && types.Count < 32) types[key] = image;
            return image;
        }

        public BitmapSource? ResourceIcon(string path, int index)
        {
            var file = new FileInfo(path);
            var key = (file.FullName, index, file.LastWriteTimeUtc.Ticks, file.Length);
            if (resources.TryGetValue(key, out var image)) return image;
            image = Resource(path, index);
            if (image != null && resources.Count < 32) resources[key] = image;
            return image;
        }
    }

    // Used only when Shell cannot supply an icon. Leave the canvas transparent.
    public static ImageSource Placeholder(string path)
    {
        bool link = Path.GetExtension(path).ToLowerInvariant() is ".lnk" or ".url";
        var lines = new Pen(Brushes.White, 3)
        {
            LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round
        };
        var sheet = new DrawingGroup();
        using (var dc = sheet.Open())
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 64, 64));
            dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(85, 38, 58, 97)), lines,
                Geometry.Parse("M17 6 H36 L52 22 V53 Q52 58 47 58 H17 Q12 58 12 53 V11 Q12 6 17 6 Z"));
            dc.DrawGeometry(null, lines, Geometry.Parse("M36 6 V18 Q36 22 40 22 H52"));
            dc.DrawGeometry(null, lines, Geometry.Parse(link
                ? "M24 44 L39 29 M27 29 H39 V41"
                : "M22 33 H42 M22 42 H36"));
        }
        var icon = new DrawingImage(sheet);
        icon.Freeze();
        return icon;
    }

    // Shell calls share a single STA with a message pump. Keep both COM objects
    // and native icons there, passing only frozen WPF images back to the UI.
    private static Task<Dispatcher> StartWorker()
    {
        var ready = new TaskCompletionSource<Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            int hr = CoInitializeEx(0, 2); // COINIT_APARTMENTTHREADED
            if (hr < 0)
            {
                ready.SetException(Marshal.GetExceptionForHR(hr)!);
                return;
            }
            try
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                if (Application.Current is { } app)
                    app.Dispatcher.ShutdownStarted += (_, _) => dispatcher.BeginInvokeShutdown(DispatcherPriority.Send);
                ready.SetResult(dispatcher);
                Dispatcher.Run();
            }
            finally { CoUninitialize(); }
        }) { IsBackground = true, Name = "DotDock shell icons" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return ready.Task;
    }

    public static Task<ImageSource> LoadAsync(string path, string? appId = null) => LoadAsync(path, null, null, appId);

    internal static async Task<ImageSource> LoadAsync(string path, bool? folder, Batch? batch, string? appId = null)
    {
        try
        {
            var dispatcher = await Worker.Value.ConfigureAwait(false);
            // DesktopCatalog already knows these types. Reuse the frozen result
            // without another STA round trip or a stat on an offline item.
            if (folder is bool directory && batch != null)
            {
                string ext = directory ? "" : Path.GetExtension(path).ToLowerInvariant();
                if (directory || ext is not (".exe" or ".ico" or ".dll" or ".lnk"))
                {
                    var shared = batch.CachedType(ext, directory) ??
                        await dispatcher.InvokeAsync(() => batch.TypeIcon(ext, directory)).Task.ConfigureAwait(false);
                    return shared ?? Placeholder(path);
                }
            }
            var icon = await dispatcher.InvokeAsync(() =>
                (appId == null ? null : RegisteredIcon(appId, path)) ?? Load(path, batch)).Task.ConfigureAwait(false);
            if (icon != null) return icon;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Missing files, invalid associations and damaged resources use local art.
        }
        return Placeholder(path);
    }

    private static BitmapSource? Load(string path, Batch? batch, bool allowLink = true)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (LocalAttributes(path) is FileAttributes attributes)
        {
            if (attributes.HasFlag(FileAttributes.Directory))
                return batch == null ? ByType("", true) : batch.TypeIcon("", true);
            if (ext == ".lnk" && allowLink)
                return Shortcut(path, batch);
            if (ext is ".exe" or ".ico" or ".dll")
            {
                var icon = batch == null ? Resource(path, 0) : batch.ResourceIcon(path, 0);
                if (icon != null) return icon;
            }
        }
        return batch == null ? ByType(ext, false) : batch.TypeIcon(ext, false);
    }

    internal static FileAttributes? LocalAttributes(string path)
    {
        // Check each parent before descending. A local-looking shortcut may point to a
        // mapped drive, a directory junction, or an online-only placeholder.
        const FileAttributes recall = (FileAttributes)(0x40000 | 0x400000);
        if (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' ||
            !Path.IsPathFullyQualified(path) || path.AsSpan(2).Contains(':')) return null;
        path = Path.GetFullPath(path);
        if (new DriveInfo(path[..3]).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram))
            return null;
        for (int i = 3; ; )
        {
            int end = path.IndexOf('\\', i);
            var attributes = File.GetAttributes(end < 0 ? path : path[..end]);
            if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline | recall)) != 0) return null;
            if (end < 0) return attributes;
            i = end + 1;
        }
    }

    internal static async Task<HashSet<string>> ShortcutTargetsAsync(IEnumerable<DockEntry> entries)
    {
        var targets=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var dispatcher=await Worker.Value.ConfigureAwait(false);
        await dispatcher.InvokeAsync(()=>{
            var buffer=new StringBuilder(32768);
            foreach(var entry in entries)
            {
                if(entry.Path is not string path || !path.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    if(LocalAttributes(path)==null) continue;
                    var link=(IShellLinkW)new ShellLink();
                    try
                    {
                        ((IPersistFile)link).Load(path,0x40);
                        if(link.GetPath(buffer.Clear(),buffer.Capacity,0,4)==0)
                            targets.Add(Environment.ExpandEnvironmentVariables(buffer.ToString()));
                    }
                    finally { Marshal.ReleaseComObject(link); }
                }
                catch(Exception e) when(e is not OutOfMemoryException) { /* Ignore broken shortcuts. */ }
            }
        },DispatcherPriority.Background).Task.ConfigureAwait(false);
        return targets;
    }

    private static BitmapSource? Shortcut(string path, Batch? batch)
    {
        // Read only the shell's stored metadata. Never Resolve a link or ask its
        // icon handler to follow a target (which could contact a remote share).
        var link = (IShellLinkW)new ShellLink();
        // Borrow the long-path buffer on the Shell STA. A reentrant call gets
        // its own buffer while this one is checked out.
        var value = spareLinkBuffer ?? new StringBuilder(32768);
        spareLinkBuffer = null;
        try
        {
            ((IPersistFile)link).Load(path, 0x40); // STGM_READ | STGM_SHARE_DENY_NONE
            if (link.GetIconLocation(value, value.Capacity, out int index) == 0 && value.Length > 0)
            {
                string source = Environment.ExpandEnvironmentVariables(value.ToString().Trim('"'));
                try
                {
                    if (LocalAttributes(source) is FileAttributes attr && !attr.HasFlag(FileAttributes.Directory))
                    {
                        var image = batch == null ? Resource(source, index) : batch.ResourceIcon(source, index);
                        if (image != null) return image;
                    }
                }
                catch (IOException) { } // The custom icon may be gone while the target still exists.
            }
            value.Clear();
            if (link.GetPath(value, value.Capacity, 0, 4) == 0 && value.Length > 0) // SLGP_RAWPATH
                return Load(Environment.ExpandEnvironmentVariables(value.ToString()), batch, false);
            return null;
        }
        finally
        {
            spareLinkBuffer = value.Clear();
            Marshal.ReleaseComObject(link);
        }
    }

    private static BitmapSource? Resource(string path, int index)
    {
        if (Path.GetExtension(path).ToLowerInvariant() is not (".ico" or ".exe" or ".dll" or ".icl" or ".cpl" or ".mun"))
            return null;
        using var icon = System.Drawing.Icon.ExtractIcon(path, index, 256);
        if (icon == null) return null;
        var source = FromIcon(icon.Handle);
        if (HasLargeGlyph(source)) return source;
        using var small = System.Drawing.Icon.ExtractIcon(path, index, 48);
        return small == null ? source : FromIcon(small.Handle);
    }

    // Store app versions live in different directories. Use the same stable
    // AppsFolder identity as Launch, even when the old executable is gone.
    private static BitmapSource? RegisteredIcon(string appId, string path)
    {
        nint pidl = 0;
        try
        {
            if (SHParseDisplayName(@"shell:AppsFolder\" + appId, 0, out pidl, 0, out _) < 0 || pidl == 0)
                return null;
            // Prefer the executable's full-colour icon over the theme-dependent
            // Start glyph, which can be white on the light app menu.
            if (PackageResource(pidl, path) is { } image) return image;
            const uint flags = 0x4000 | 0x8; // SHGFI_SYSICONINDEX | SHGFI_PIDL
            return SHGetFileInfoW(pidl, 0, out var info, Marshal.SizeOf<ShellFileInfo>(), flags) == 0
                ? null : SystemIcon(info.Index);
        }
        finally { Marshal.FreeCoTaskMem(pidl); }
    }

    private static BitmapSource? PackageResource(nint pidl, string path)
    {
        const string parent = @"\WindowsApps\";
        int start = path.IndexOf(parent, StringComparison.OrdinalIgnoreCase);
        if (start < 0 || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
        int end = path.IndexOf('\\', start + parent.Length);
        if (end < 0 || PSGetPropertyKeyFromName("System.AppUserModel.PackageInstallPath", out var key) < 0 ||
            SHCreateItemFromIDList(pidl, typeof(IShellItem2).GUID, out var item) < 0 || item == null) return null;
        try
        {
            if (item.GetString(key, out var root) < 0 || string.IsNullOrEmpty(root)) return null;
            string current = Path.Join(root, path.AsSpan(end + 1));
            return LocalAttributes(current) == null ? null : Resource(current, 0);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The package may also have moved the executable within its directory.
            return null;
        }
        finally { Marshal.ReleaseComObject(item); }
    }

    private static BitmapSource? ByType(string extension, bool folder)
    {
        // Supply a fictitious filename with SHGFI_USEFILEATTRIBUTES. Shell thumbnails,
        // .url icon locations and per-folder desktop.ini files are never requested.
        const uint flags = 0x4000 | 0x10; // SHGFI_SYSICONINDEX | SHGFI_USEFILEATTRIBUTES
        if (SHGetFileInfoW("item" + extension, folder ? FileAttributes.Directory : FileAttributes.Normal,
                out var info, Marshal.SizeOf<ShellFileInfo>(), flags) == 0) return null;
        return SystemIcon(info.Index);
    }

    private static BitmapSource? SystemIcon(int index)
    {
        foreach (int size in new[] { 4, 2, 0 }) // SHIL_JUMBO, SHIL_EXTRALARGE, SHIL_LARGE
        {
            if (SHGetImageList(size, typeof(IImageList).GUID, out var list) < 0) continue;
            nint handle = 0;
            try
            {
                if (list.GetIcon(index, 1, out handle) < 0 || handle == 0) continue;
                var source = FromIcon(handle);
                // Older icon providers sometimes return a tiny glyph in one corner
                // of a 256 px transparent tile. Ask for its native small size instead.
                if (size != 4 || HasLargeGlyph(source)) return source;
            }
            finally
            {
                if (handle != 0) DestroyIcon(handle);
                Marshal.ReleaseComObject(list);
            }
        }
        return null;
    }

    private static BitmapSource FromIcon(nint handle)
    {
        var source = Imaging.CreateBitmapSourceFromHIcon(handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        source.Freeze();
        return source;
    }

    private static bool HasLargeGlyph(BitmapSource source)
    {
        int width = source.PixelWidth, height = source.PixelHeight;
        if (source.Format.BitsPerPixel != 32) return false;
        var pixels = ArrayPool<int>.Shared.Rent(width * height);
        try
        {
            source.CopyPixels(pixels, width * 4, 0);
            // Both small corner glyphs and nearest-neighbor upscales of old 32/48 px
            // resources have very few distinct scanlines in a supposed 256 px icon.
            int rows = 0;
            for (int y = 1; y < height; y++)
            {
                if (!pixels.AsSpan(y * width, width).SequenceEqual(pixels.AsSpan((y - 1) * width, width))
                    && ++rows > 56) return true;
            }
            return false;
        }
        finally { ArrayPool<int>.Shared.Return(pixels); }
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink { }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey { public Guid Format; public uint Id; }

    [ComImport, Guid("7E9FB0D3-919F-4307-AB2E-9B1860310C93"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem2
    {
        // IShellItem, followed by IShellItem2 through GetString.
        void BindToHandler();
        void GetParent();
        void GetDisplayName();
        void GetAttributes();
        void Compare();
        void GetPropertyStore();
        void GetPropertyStoreWithCreateObject();
        void GetPropertyStoreForKeys();
        void GetPropertyDescriptionList();
        void Update();
        void GetProperty();
        void GetCLSID();
        void GetFileTime();
        void GetInt32();
        [PreserveSig] int GetString(in PropertyKey key, [MarshalAs(UnmanagedType.LPWStr)] out string? value);
    }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        [PreserveSig] int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int length, nint data, int flags);
        void GetIDList();
        void SetIDList();
        void GetDescription();
        void SetDescription();
        void GetWorkingDirectory();
        void SetWorkingDirectory();
        void GetArguments();
        void SetArguments();
        void GetHotkey();
        void SetHotkey();
        void GetShowCmd();
        void SetShowCmd();
        [PreserveSig] int GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int length, out int index);
    }

    [ComImport, Guid("46EB5926-582E-4017-9FDF-E8998DAA0950"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IImageList
    {
        void Add();
        void ReplaceIcon();
        void SetOverlayImage();
        void Replace();
        void AddMasked();
        void Draw();
        void Remove();
        [PreserveSig] int GetIcon(int index, int flags, out nint handle);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellFileInfo
    {
        public nint Icon;
        public int Index;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint SHGetFileInfoW(string path, FileAttributes attributes, out ShellFileInfo info, int size, uint flags);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint SHGetFileInfoW(nint pidl, FileAttributes attributes, out ShellFileInfo info, int size, uint flags);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHParseDisplayName(string name, nint context, out nint pidl, uint flags, out uint attributes);
    [DllImport("shell32.dll")]
    private static extern int SHCreateItemFromIDList(nint pidl, in Guid iid, out IShellItem2? item);
    [DllImport("propsys.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int PSGetPropertyKeyFromName(string name, out PropertyKey key);
    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetImageList(int size, in Guid iid, out IImageList list);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint handle);
    [DllImport("ole32.dll")] private static extern int CoInitializeEx(nint reserved, int flags);
    [DllImport("ole32.dll")] private static extern void CoUninitialize();
}
