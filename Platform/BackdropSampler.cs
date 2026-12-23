using System;
using System.Runtime.InteropServices;

namespace DotDock;

/// <summary>One owning thread per sampler. Coordinates are in physical screen pixels.</summary>
internal sealed class BackdropSampler : IDisposable
{
    private const uint ExcludeFromCapture = 0x11;
    private const uint SrcCopy = 0x00CC0020;
    private readonly IntPtr _hwnd;
    private uint _previousAffinity;
    private bool _enabled, _disposed;
    private IntPtr _dc, _bitmap, _oldBitmap, _bits;
    private int _width, _height;

    public BackdropSampler(IntPtr hwnd)
    {
        _hwnd = hwnd;
        SetEnabled(true);
    }

    // Recheck before every read so a lost exclusion never feeds the dock back into itself.
    public bool IsAvailable => _enabled &&
        GetWindowDisplayAffinity(_hwnd, out uint affinity) && affinity == ExcludeFromCapture;

    public void SetEnabled(bool enabled)
    {
        if (_disposed || (enabled && IsAvailable))
            return;

        if (!enabled)
        {
            RestoreVisibility();
            ReleaseBuffer();
            return;
        }

        // Older systems treat EXCLUDEFROMCAPTURE as MONITOR, producing a black rectangle.
        if (_hwnd == IntPtr.Zero || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041) ||
            DwmIsCompositionEnabled(out bool composing) != 0 || !composing ||
            !GetWindowDisplayAffinity(_hwnd, out uint original) ||
            !SetWindowDisplayAffinity(_hwnd, ExcludeFromCapture))
            return;

        _previousAffinity = original;
        _enabled = true;
        if (!IsAvailable)
            SetEnabled(false);
    }

    private void RestoreVisibility()
    {
        if (_enabled)
            SetWindowDisplayAffinity(_hwnd, _previousAffinity);
        _enabled = false;
    }

    public bool Capture(int x, int y, int width, int height, int[] pixels)
    {
        // Never leave the expanded dock excluded between samples.
        try
        {
            SetEnabled(true);
            return Read(x, y, width, height, pixels);
        }
        finally { RestoreVisibility(); }
    }

    private bool Read(int x, int y, int width, int height, int[] pixels)
    {
        long count = (long)width * height;
        if (width <= 0 || height <= 0 || pixels is null || count > pixels.Length ||
            count > int.MaxValue / sizeof(int) || !IsAvailable)
            return false;

        IntPtr screen = GetDC(IntPtr.Zero);
        if (screen == IntPtr.Zero)
            return false;

        try
        {
            if (!EnsureBuffer(screen, width, height) ||
                !BitBlt(_dc, 0, 0, width, height, screen, x, y, SrcCopy) || !GdiFlush())
                return false;

            // A 32-bit BI_RGB pixel's high byte is unspecified by GDI.
            Marshal.Copy(_bits, pixels, 0, (int)count);
            for (int i = 0; i < (int)count; i++)
                pixels[i] |= unchecked((int)0xff000000);
            return true;
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    private bool EnsureBuffer(IntPtr screen, int width, int height)
    {
        if (width == _width && height == _height)
            return true;

        ReleaseBuffer();
        _dc = CreateCompatibleDC(screen);
        if (_dc == IntPtr.Zero)
            return false;

        var header = new BitmapInfoHeader
        {
            Size = Marshal.SizeOf<BitmapInfoHeader>(),
            Width = width,
            Height = -height, // top-down, tightly packed BGRA
            Planes = 1,
            BitCount = 32
        };
        _bitmap = CreateDIBSection(_dc, ref header, 0, out _bits, IntPtr.Zero, 0);
        if (_bitmap != IntPtr.Zero && _bits != IntPtr.Zero)
            _oldBitmap = SelectObject(_dc, _bitmap);
        if (_oldBitmap == IntPtr.Zero)
        {
            ReleaseBuffer();
            return false;
        }

        _width = width;
        _height = height;
        return true;
    }

    private void ReleaseBuffer()
    {
        if (_oldBitmap != IntPtr.Zero)
            SelectObject(_dc, _oldBitmap);
        if (_bitmap != IntPtr.Zero)
            DeleteObject(_bitmap);
        if (_dc != IntPtr.Zero)
            DeleteDC(_dc);
        _dc = _bitmap = _oldBitmap = _bits = IntPtr.Zero;
        _width = _height = 0;
    }

    public void Dispose()
    {
        SetEnabled(false);
        _disposed = true;
    }

    // Remaining BITMAPINFOHEADER fields are zero for uncompressed 32-bit RGB.
    [StructLayout(LayoutKind.Sequential, Size = 40)]
    private struct BitmapInfoHeader
    {
        public int Size, Width, Height;
        public ushort Planes, BitCount;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmIsCompositionEnabled(out bool enabled);
    [DllImport("user32.dll")]
    private static extern bool GetWindowDisplayAffinity(IntPtr hwnd, out uint affinity);
    [DllImport("user32.dll")]
    private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);
    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfoHeader info, uint usage,
        out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")]
    private static extern bool BitBlt(IntPtr dest, int dx, int dy, int width, int height,
        IntPtr source, int sx, int sy, uint rop);
    [DllImport("gdi32.dll")]
    private static extern bool GdiFlush();
    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr dc);
}
