using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DotDock;

internal static class CustomIcon
{
    private const int MaxBytes = 16 * 1024 * 1024;
    private const int MaxPixels = 4096 * 4096;
    private const int MaxSide = 8192, OutputSide = 256;
    private static readonly SemaphoreSlim Decoders = new(2);
    private static readonly char[] Invalid = [.. Path.GetInvalidPathChars(), ':', '*', '?', '"', '<', '>', '|'];

    // Preferences and drag handlers can validate syntax without touching a drive.
    public static bool IsSupported(string path) =>
        path is { Length: >= 7 and < 32767 } && char.IsAsciiLetter(path[0]) && path[1] == ':' &&
        path[2] is '\\' or '/' && path[3] is not ('\\' or '/') && path.AsSpan(2).IndexOfAny(Invalid) < 0 &&
        Path.GetExtension(path).ToLowerInvariant() is ".png" or ".ico" or ".jpg" or ".jpeg";

    public static async Task<ImageSource?> LoadAsync(string path)
    {
        if (!IsSupported(path)) return null;
        await Decoders.WaitAsync().ConfigureAwait(false);
        try
        {
            return await Task.Run(() => Load(path)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Missing files, inaccessible drives and malformed images use the original icon.
            return null;
        }
        finally { Decoders.Release(); }
    }

    private static bool SafeSize(int width, int height) =>
        width is > 0 and <= MaxSide && height is > 0 and <= MaxSide && width * height <= MaxPixels;

    private static BitmapSource? Load(string path)
    {
        path = Path.GetFullPath(path);
        if (ShellIcons.LocalAttributes(path) is not FileAttributes attrs ||
            (attrs & FileAttributes.Directory) != 0) return null;

        byte[] data;
        using (var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            long length = file.Length;
            if (length is < 22 or > MaxBytes) return null;
            data = new byte[(int)length];
            file.ReadExactly(data);
        }

        // Inspect dimensions before decoding pixels. Limit ICO directory counts
        // before WIC attempts to construct a frame for every entry.
        using var stream = new MemoryStream(data, writable: false);
        const BitmapCreateOptions options = BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile;
        const BitmapCacheOption cache = BitmapCacheOption.None;
        BitmapDecoder? decoder = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".png" when data.Length >= 24 && BinaryPrimitives.ReadUInt64BigEndian(data) == 0x89504E470D0A1A0A &&
                SafeSize(BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(16)), BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(20)))
                => new PngBitmapDecoder(stream, options, cache),
            ".jpg" or ".jpeg" when data[0] == 0xff && data[1] == 0xd8 && data[2] == 0xff
                => new JpegBitmapDecoder(stream, options, cache),
            ".ico" when BinaryPrimitives.ReadUInt32LittleEndian(data) == 0x00010000 &&
                BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(4)) is > 0 and <= 64
                => new IconBitmapDecoder(stream, options, cache),
            _ => null
        };
        if (decoder == null) return null;

        BitmapFrame? best = null;
        foreach (var frame in decoder.Frames)
        {
            if (!SafeSize(frame.PixelWidth, frame.PixelHeight)) return null;
            if (best == null || frame.PixelWidth * frame.PixelHeight > best.PixelWidth * best.PixelHeight)
                best = frame;
        }
        if (best == null) return null;

        // Scale premultiplied colors so transparent edges stay clean. Copy only
        // the final pixels to leave the decoder and its stream on this thread.
        BitmapSource source = new FormatConvertedBitmap(best, PixelFormats.Pbgra32, null, 0);
        int longest = Math.Max(source.PixelWidth, source.PixelHeight);
        if (longest > OutputSide)
        {
            double scale = (double)OutputSide / longest;
            source = new TransformedBitmap(source, new ScaleTransform(scale, scale));
        }
        int width = source.PixelWidth, height = source.PixelHeight;
        if (width is <= 0 or > OutputSide || height is <= 0 or > OutputSide) return null;
        var pixels = new int[width * height];
        source.CopyPixels(pixels, width * 4, 0);
        var icon = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, pixels, width * 4);
        icon.Freeze();
        return icon;
    }
}
