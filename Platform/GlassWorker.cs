using System;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace DotDock;

// Construct and control on the window dispatcher. All GDI resources and the
// reusable filter belong to a single background thread for their whole lifetime.
internal sealed class GlassWorker : IDisposable
{
    private enum Layout { Horizontal, Vertical, Fan }

    // Identity is also a generation. A -> B -> A must discard the original A.
    private sealed class Sample(Int32Rect bounds, Layout layout)
    {
        public readonly Int32Rect Bounds = bounds;
        public readonly Layout Layout = layout;
    }

    private readonly object gate = new();
    private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    private readonly Action<int[]?> deliver;
    private volatile Sample? desired;
    private Sample? busy;
    private bool pending;
    private volatile bool closed;

    public GlassWorker(nint hwnd, Action<bool> available, Action<int[]?> frame)
    {
        deliver = frame;
        new Thread(() => Run(hwnd, available))
        {
            IsBackground = true,
            Name = "DotDock glass",
            Priority = ThreadPriority.BelowNormal
        }.Start();
    }

    public bool Active => desired != null;

    public void Request(Point sampleCenter, double scale, double sampleWidth, bool vertical, bool refresh)
    {
        int width = (int)Math.Round(sampleWidth * scale), height = (int)Math.Round(Glass.Height * scale);
        if (vertical) (width, height) = (height, width);
        Queue(sampleCenter, width, height, vertical ? Layout.Vertical : Layout.Horizontal, refresh);
    }

    public void RequestFan(Point center, double scale, bool refresh)
    {
        int side = (int)Math.Round(Glass.FanSpan * scale);
        Queue(center, side, side, Layout.Fan, refresh);
    }

    private void Queue(Point sampleCenter, int width, int height, Layout layout, bool refresh)
    {
        if (width <= 0 || height <= 0 || (long)width * height > int.MaxValue / sizeof(int))
        {
            Clear();
            return;
        }
        var bounds = new Int32Rect((int)Math.Round(sampleCenter.X - width * .5),
            (int)Math.Round(sampleCenter.Y - height * .5), width, height);
        lock (gate)
        {
            if (closed) return;
            if (desired is not { } current || current.Bounds != bounds || current.Layout != layout)
                desired = new Sample(bounds, layout);
            else if (!refresh) return;
            if (busy == desired) return;
            pending = true;
            Monitor.Pulse(gate);
        }
    }

    public void Clear()
    {
        lock (gate)
        {
            if (desired == null) return;
            desired = null;
            pending = true; // Release the DIB and clear captured pixels while idle.
            Monitor.Pulse(gate);
        }
    }

    private void Run(nint hwnd, Action<bool> available)
    {
        if (closed) return;
        using var sampler = new BackdropSampler(hwnd);
        bool supported = sampler.IsAvailable;
        sampler.SetEnabled(false);
        if (closed || dispatcher.HasShutdownStarted) return;
        dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (closed) return;
            if (!supported) Dispose();
            available(supported);
        });
        if (!supported) return;

        GlassFilter? filter = null;
        int[] source = [], previous = [];
        Sample? last = null;
        while (true)
        {
            Sample? job;
            lock (gate)
            {
                while (!closed && (!pending || busy != null)) Monitor.Wait(gate);
                if (closed) return;
                pending = false;
                job = busy = desired;
            }

            if (job == null)
            {
                sampler.SetEnabled(false);
                Array.Clear(previous);
                Array.Clear(source);
                last = null;
                continue;
            }

            var rect = job.Bounds;
            int size = rect.Width * rect.Height;
            if (source.Length < size) source = new int[size];
            int[]? pixels = null;
            if (job == desired && sampler.Capture(rect.X, rect.Y, rect.Width, rect.Height, source))
            {
                if (job != desired || (last == job && source.AsSpan(0, size).SequenceEqual(previous.AsSpan(0, size))))
                {
                    Finish();
                    continue;
                }
                filter ??= new GlassFilter();
                if (job.Layout == Layout.Fan)
                    pixels = filter.DevelopFan(source, rect.Width);
                else if (job.Layout == Layout.Vertical)
                {
                    // The comparison is finished, so reuse the old frame as scratch.
                    // After the swap, previous still holds the unmodified screen pixels.
                    if (previous.Length < size) previous = new int[size];
                    Transpose(source, previous, rect.Width, rect.Height);
                    pixels = filter.Develop(previous, rect.Height, rect.Width);
                }
                else pixels = filter.Develop(source, rect.Width, rect.Height);
                (source, previous) = (previous, source);
                last = job;
            }
            else last = null;

            if (closed || dispatcher.HasShutdownStarted) return;
            if (job == desired) Publish(job, pixels);
            else Finish();
        }
    }

    // The side dock exchanges axes without a flip. Work in short row groups to
    // keep strided reads local even at high display scales.
    private static void Transpose(int[] source, int[] output, int width, int height)
    {
        const int rows = 64;
        for (int start = 0; start < height; start += rows)
        {
            int end = Math.Min(start + rows, height);
            for (int v = 0; v < width; v++)
                for (int u = start; u < end; u++)
                    output[v * height + u] = source[u * width + v];
        }
    }

    // Keep the output untouched until the UI has copied it. No lock is held
    // around Win32 calls, dispatch or the frame callback.
    private void Publish(Sample job, int[]? pixels) =>
        dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            try { if (job == desired) deliver(pixels); }
            finally { Finish(); }
        });

    private void Finish()
    {
        lock (gate)
        {
            busy = null;
            Monitor.Pulse(gate);
        }
    }

    public void Dispose()
    {
        // Never join from the HWND's thread. Windows may be waiting on that
        // thread while the sampler changes display affinity.
        lock (gate)
        {
            closed = true;
            desired = null;
            Monitor.Pulse(gate);
        }
    }
}
