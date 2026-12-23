using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace DotDock;

internal sealed record DesktopItem(string Path, string Label, bool IsFolder,long Modified=0);
internal sealed record DesktopListing(DesktopItem[] Items, string? Error);

internal sealed class DesktopCatalog : IDisposable
{
    private const int DebounceMs = 180;
    private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    private readonly Action changed;
    private readonly object gate = new();
    private readonly Timer timer;
    private List<FileSystemWatcher> watchers = [];
    private bool disposed, listening, current;
    private int generation, revision;
    private long due;

    public static string DesktopPath => KnownFolder(Environment.SpecialFolder.DesktopDirectory);

    // Invalidated at the first filesystem event, before the debounced UI callback.
    // A missing or inaccessible watcher also makes reuse of the last listing unsafe.
    public bool IsCurrent { get { lock (gate) return current; } }

    private static string KnownFolder(Environment.SpecialFolder folder) =>
        Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);

    public DesktopCatalog(Action changed)
    {
        this.changed = changed;
        timer = new Timer(Dispatch);
    }

    public Task<DesktopListing> ReadAsync(string? directory, CancellationToken cancellation)
    {
        if (cancellation.IsCancellationRequested) return Task.FromCanceled<DesktopListing>(cancellation);
        int request, started;
        lock (gate)
        {
            if (disposed) return Task.FromCanceled<DesktopListing>(new CancellationToken(true));
            request = ++generation;
            ResetNotifications();
            started = revision;
        }
        return Task.Run(() => Read(directory, request, started, cancellation), cancellation);
    }

    private DesktopListing Read(string? directory, int request, int started, CancellationToken cancellation)
    {
        void Check()
        {
            cancellation.ThrowIfCancellationRequested();
            if (Volatile.Read(ref generation) != request)
                throw new OperationCanceledException(new CancellationToken(true));
        }

        Check();
        var items = new List<DesktopItem>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? error = null;
        var folders = new List<DirectoryInfo>(2);
        AddFolder(directory ?? DesktopPath);
        if (directory == null)
        {
            string common = KnownFolder(Environment.SpecialFolder.CommonDesktopDirectory);
            if (common.Length > 0) AddFolder(common);
        }
        Check();
        Reconcile(folders, request);
        bool covered = folders.Count > 0;
        foreach (var folder in folders)
        {
            Check();
            covered &= Watch(folder.FullName, request);
            Enumerate(folder);
        }
        Check();
        items.Sort(Compare);
        var listing = new DesktopListing(items.ToArray(), items.Count == 0 ? error : null);
        lock (gate)
        {
            Check();
            current = covered && error == null && started == revision;
        }
        return listing;

        void AddFolder(string path)
        {
            try
            {
                if (!Path.IsPathFullyQualified(path)) throw new ArgumentException();
                string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
                if (!folders.Exists(f => string.Equals(f.FullName, full, StringComparison.OrdinalIgnoreCase)))
                    folders.Add(new DirectoryInfo(full));
            }
            catch (Exception e) when (IsDirectoryError(e)) { error ??= "文件夹路径无效"; }
        }

        void Enumerate(DirectoryInfo folder)
        {
            Check();
            try
            {
                var options = new EnumerationOptions
                {
                    RecurseSubdirectories = false,
                    IgnoreInaccessible = false,
                    AttributesToSkip = FileAttributes.Hidden | FileAttributes.System
                };
                foreach (var entry in folder.EnumerateFileSystemInfos("*", options))
                {
                    Check();
                    string name = entry.Name;
                    if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith("~$", StringComparison.Ordinal) || !names.Add(name)) continue;

                    bool isFolder = entry is DirectoryInfo;
                    if (!isFolder && entry.Extension.ToLowerInvariant() is ".lnk" or ".url" or ".appref-ms" or ".website")
                    {
                        var stem = Path.GetFileNameWithoutExtension(name);
                        if (stem.Length > 0) name = stem;
                    }
                    items.Add(new DesktopItem(entry.FullName, name, isFolder,entry.LastWriteTimeUtc.Ticks));
                }
            }
            catch (Exception e) when (IsDirectoryError(e))
            {
                error ??= e switch
                {
                    UnauthorizedAccessException or SecurityException => "没有权限查看此文件夹",
                    DirectoryNotFoundException or FileNotFoundException => "文件夹已移动或删除",
                    ArgumentException or NotSupportedException => "文件夹路径无效",
                    _ => "暂时无法读取此文件夹"
                };
            }
        }
    }

    private static bool IsDirectoryError(Exception e) => e is IOException or UnauthorizedAccessException
        or SecurityException or ArgumentException or NotSupportedException or Win32Exception;

    private static readonly CompareInfo Chinese = CultureInfo.GetCultureInfo("zh-CN").CompareInfo;

    private static int Compare(DesktopItem left, DesktopItem right)
    {
        if (left.IsFolder != right.IsFolder) return left.IsFolder ? -1 : 1;
        int order = Chinese.Compare(left.Label, right.Label, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);
        return order != 0 ? order : StringComparer.OrdinalIgnoreCase.Compare(left.Path, right.Path);
    }

    // Keep live handles when refreshing the same paths. A redirected desktop
    // can change one root independently of the other.
    private void Reconcile(List<DirectoryInfo> folders, int request)
    {
        List<FileSystemWatcher>? removed = null;
        lock (gate)
        {
            if (request != generation) return;
            for (int i = watchers.Count - 1; i >= 0; --i)
            {
                var watcher = watchers[i];
                if (watcher.EnableRaisingEvents &&
                    folders.Exists(f => string.Equals(f.FullName, watcher.Path, StringComparison.OrdinalIgnoreCase)))
                    continue;
                watchers.RemoveAt(i);
                (removed ??= []).Add(watcher);
            }
            listening = true;
        }
        if (removed != null) Release(removed);
    }

    private bool Watch(string path, int request)
    {
        lock (gate)
        {
            if (request != generation) return false;
            if (watchers.Exists(w => string.Equals(w.Path, path, StringComparison.OrdinalIgnoreCase)))
                return true;
        }
        FileSystemWatcher? watcher = null;
        try
        {
            watcher = new FileSystemWatcher(path);
            watcher.IncludeSubdirectories = false;
            // The menu can sort by the latest modification date, including
            // edits that leave the file size unchanged.
            watcher.NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName |
                                   NotifyFilters.Attributes | NotifyFilters.Size | NotifyFilters.LastWrite;
            watcher.Created += Schedule;
            watcher.Deleted += Schedule;
            watcher.Changed += Schedule;
            watcher.Renamed += Schedule;
            watcher.Error += Schedule;
            watcher.EnableRaisingEvents = true;
            lock (gate)
            {
                if (request != generation) return false;
                watchers.Add(watcher);
                watcher = null;
                return true;
            }
        }
        catch (Exception e) when (IsDirectoryError(e))
        {
            // Some redirected folders permit enumeration but not change notifications.
            return false;
        }
        finally { watcher?.Dispose(); }
    }

    private void Schedule(object sender, EventArgs e)
    {
        lock (gate)
        {
            if (!listening || sender is not FileSystemWatcher watcher || !watchers.Contains(watcher)) return;
            current = false;
            revision++;
            due = Environment.TickCount64 + DebounceMs;
            timer.Change(DebounceMs, Timeout.Infinite);
        }
    }

    private void Dispatch(object? state)
    {
        int stamp;
        lock (gate)
        {
            if (disposed || due == 0) return;
            long remaining = due - Environment.TickCount64;
            if (remaining > 0)
            {
                timer.Change((int)remaining, Timeout.Infinite);
                return;
            }
            due = 0;
            stamp = revision;
        }
        if (dispatcher.HasShutdownStarted) return;
        dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            lock (gate) { if (disposed || stamp != revision) return; }
            changed();
        });
    }

    private void ResetNotifications()
    {
        listening = current = false;
        revision++;
        due = 0;
        timer.Change(Timeout.Infinite, Timeout.Infinite);
    }

    private static void Release(List<FileSystemWatcher> handles)
    {
        foreach (var watcher in handles) watcher.Dispose();
    }

    // Hidden root panels can retain their listeners and just check IsCurrent
    // on return. Pause releases all handles until the next explicit ReadAsync.
    public void Pause() => Stop(false);
    public void Dispose() => Stop(true);

    private void Stop(bool permanent)
    {
        List<FileSystemWatcher> previous;
        lock (gate)
        {
            if (disposed) return;
            disposed = permanent;
            generation++;
            ResetNotifications();
            previous = watchers;
            watchers = [];
            if (permanent) timer.Dispose();
        }
        if (previous.Count > 0) _ = Task.Run(() => Release(previous));
    }
}
