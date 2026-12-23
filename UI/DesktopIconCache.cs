using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;

namespace DotDock;

internal sealed class DesktopIconCache
{
    private const int Capacity = 128;
    private readonly object gate = new();
    private readonly Dictionary<string, Entry> entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<Entry> queue = new();
    private readonly LinkedList<Entry> recent = new();
    private bool draining;
    private long revision;

    // Each entry moves from the waiting queue, through one in-flight Shell
    // request, to the LRU. A completed task is also the allocation-free hit path.
    private sealed class Entry
    {
        public readonly string Path;
        public readonly long? Modified;
        public readonly bool? Folder;
        public readonly LinkedListNode<Entry> Node;
        public readonly TaskCompletionSource<ImageSource?> Result =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Waiters;
        public long Expires;

        public Entry(string path, long? modified, bool? folder)
        {
            Path = path;
            Modified = modified;
            Folder = folder;
            Node = new(this);
        }
    }

    public Task<ImageSource?> GetAsync(string path, CancellationToken token) =>
        GetCore(path, token, null, null);

    public Task<ImageSource?> GetAsync(string path, CancellationToken token, long modified) =>
        GetCore(path, token, modified, null);

    public Task<ImageSource?> GetAsync(string path, CancellationToken token, long modified, bool isFolder) =>
        GetCore(path, token, modified, isFolder);

    private Task<ImageSource?> GetCore(string path, CancellationToken token, long? modified, bool? folder)
    {
        if (token.IsCancellationRequested || string.IsNullOrWhiteSpace(path))
            return Task.FromResult<ImageSource?>(null);

        Entry? entry;
        lock (gate)
        {
            if (entries.TryGetValue(path, out entry) &&
                ((modified.HasValue && modified != entry.Modified) ||
                 (folder.HasValue && folder != entry.Folder) ||
                 (entry.Node.List == recent && Environment.TickCount64 >= entry.Expires)))
            {
                Remove(entry);
                entry = null;
            }
            if (entry == null)
            {
                entry = new Entry(path, modified, folder);
                entries.Add(path, entry);
                queue.AddLast(entry.Node);
                if (!draining)
                {
                    draining = true;
                    _ = Task.Run(DrainAsync);
                }
            }
            else if (entry.Node.List == recent)
            {
                recent.Remove(entry.Node);
                recent.AddFirst(entry.Node);
                return entry.Result.Task;
            }
            entry.Waiters++;
        }
        return token.CanBeCanceled ? WaitAsync(entry, token) : entry.Result.Task;
    }

    private async Task<ImageSource?> WaitAsync(Entry entry, CancellationToken token)
    {
        // Cancel this caller only. Switching a large category should not throw
        // an exception on the UI thread for every item that just left the view.
        var wait = entry.Result.Task.WaitAsync(token);
        await ((Task)wait).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (!wait.IsCanceled) return await wait.ConfigureAwait(false);
        lock (gate)
        {
            if (--entry.Waiters == 0 && entry.Node.List == queue)
            {
                queue.Remove(entry.Node);
                entries.Remove(entry.Path);
            }
        }
        return null;
    }

    private async Task DrainAsync()
    {
        // ShellIcons already serializes on its STA. Hand it one item at a time
        // so abandoned work can still be removed in O(1) before reaching Shell.
        ShellIcons.Batch? batch = null;
        long batchRevision = 0, batchExpires = 0;
        while (true)
        {
            Entry entry;
            lock (gate)
            {
                if (queue.First == null)
                {
                    draining = false;
                    return;
                }
                entry = queue.First.Value;
                queue.RemoveFirst();
                if (batch == null || revision != batchRevision || Environment.TickCount64 >= batchExpires)
                {
                    batch = new ShellIcons.Batch();
                    batchRevision = revision;
                    batchExpires = Environment.TickCount64 + 2000;
                }
            }

            ImageSource? image = null;
            try { image = await ShellIcons.LoadAsync(entry.Path, entry.Folder, batch).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { }

            lock (gate)
            {
                // An invalidation may already have replaced this path's request.
                if (!entries.TryGetValue(entry.Path, out var current) || current != entry) continue;
                if (image == null) entries.Remove(entry.Path);
                else
                {
                    // A link's target and a file's registered app can change
                    // without touching the file itself. Avoid permanent staleness.
                    bool shortLived = !entry.Modified.HasValue ||
                        entry.Path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase);
                    entry.Expires = Environment.TickCount64 + (image is DrawingImage ? 3000 : shortLived ? 15000 : 90000);
                    recent.AddFirst(entry.Node);
                    if (recent.Count > Capacity)
                    {
                        entries.Remove(recent.Last!.Value.Path);
                        recent.RemoveLast();
                    }
                }
                entry.Result.TrySetResult(image);
            }
        }
    }

    public void Invalidate(string path)
    {
        lock (gate)
        {
            revision++;
            if (entries.TryGetValue(path, out var entry)) Remove(entry);
        }
    }

    private void Remove(Entry entry)
    {
        entries.Remove(entry.Path);
        entry.Node.List?.Remove(entry.Node);
        entry.Result.TrySetResult(null);
    }

    public void Clear()
    {
        lock (gate)
        {
            revision++;
            foreach (var entry in entries.Values) entry.Result.TrySetResult(null);
            entries.Clear();
            queue.Clear();
            recent.Clear();
        }
    }
}
