using System;
using System.Numerics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static System.Math;
using static DotDock.Glass;

namespace DotDock;

// The glass is sampled at a fixed resolution independent of window DPI.
// The edge bends the scene inward more strongly than the centre.
internal sealed class Glass
{
    public const int Width = 592, Height = 86, Radius = 37;
    public const int FanSpan = 396, FanSize = 264;
    private readonly WriteableBitmap bitmap = new(Width, Height, 96, 96, PixelFormats.Bgr32, null);
    private WriteableBitmap? fan;
    public BitmapSource? Image { get; private set; }
    public void Clear() => Image = null;

    public void Present(int[] output)
    {
        var target = output.Length switch
        {
            Width * Height => bitmap,
            FanSize * FanSize => fan ??= new WriteableBitmap(FanSize, FanSize, 96, 96, PixelFormats.Bgr32, null),
            _ => throw new ArgumentException("Unexpected glass texture dimensions.", nameof(output))
        };
        target.WritePixels(new Int32Rect(0, 0, target.PixelWidth, target.PixelHeight), output, target.PixelWidth * 4, 0);
        Image = target;
    }
}

// Numeric buffers belong to a single worker. Only Present touches WPF.
internal sealed class GlassFilter
{
    private static readonly int Capacity = Max(Width * Height, FanSize * FanSize);
    private readonly Vector3[] field = new Vector3[Capacity];
    private readonly Vector3[] scratch = new Vector3[Capacity];
    private readonly int[] output = new int[Width * Height];
    private int[]? fanOutput;

    private static Vector3 Rgb(int pixel) => new((pixel >> 16) & 255, (pixel >> 8) & 255, pixel & 255);

    public int[] Develop(int[] source, int w, int h)
    {
        for (int y = 0, i = 0; y < Height; y++)
        for (int x = 0; x < Width; x++, i++)
            field[i] = Rgb(source[(y * h / Height) * w + x * w / Width]);
        Frost(Width, Height);
        for (int y = 0, i = 0; y < Height; y++)
        for (int x = 0; x < Width; x++, i++)
        {
            float dx = x - Clamp(x, Radius, Width - Radius - 1);
            float dy = y - Clamp(y, Radius, Height - Radius - 1);
            float r = MathF.Sqrt(dx*dx + dy*dy) / Radius;
            float edge = r*r*r;
            float amount = .72f * edge;
            float u = x - dx * amount + (Width*.5f - x)*.016f;
            float v = y - dy * amount + (Height*.5f - y)*.07f;
            var col = Sample(u, v);
            col.X = Sample(u + dx*edge*.08f, v + dy*edge*.08f).X;
            col.Z = Sample(u - dx*edge*.08f, v - dy*edge*.08f).Z;
            output[i] = Tint(col, edge);
        }
        return output;
    }

    public int[] DevelopFan(int[] source, int side)
    {
        // Area average before blurring, so fractional DPI and striped backgrounds
        // do not introduce aliasing. In this integer grid each source pixel spans
        // FanSize units, and each output pixel spans side units.
        float weight = 1f / (side * side);
        for (int y = 0, i = 0; y < FanSize; y++)
        {
            int top = y * side, bottom = top + side;
            for (int x = 0; x < FanSize; x++, i++)
            {
                int left = x * side, right = left + side;
                var sum = Vector3.Zero;
                for (int sy = top / FanSize; sy * FanSize < bottom; sy++)
                {
                    int dy = Min(bottom, (sy + 1) * FanSize) - Max(top, sy * FanSize);
                    for (int sx = left / FanSize; sx * FanSize < right; sx++)
                    {
                        int dx = Min(right, (sx + 1) * FanSize) - Max(left, sx * FanSize);
                        sum += Rgb(source[sy * side + sx]) * (dx * dy);
                    }
                }
                field[i] = sum * weight;
            }
        }

        Frost(FanSize, FanSize);
        fanOutput ??= new int[FanSize * FanSize];
        for (int i = 0; i < fanOutput.Length; i++)
            fanOutput[i] = Tint(field[i], 0);
        return fanOutput;
    }

    private void Frost(int width, int height)
    {
        for (int pass = 0; pass < 3; pass++)
        {
            Blur(field, scratch, width, height, 1, width);
            Blur(scratch, field, height, width, width, 1);
        }
    }

    private static int Tint(Vector3 col, float edge)
    {
        float luma = Vector3.Dot(col, new Vector3(.299f, .587f, .114f));
        col = (col * 1.3f - new Vector3(luma * .3f)) * .81f + new Vector3(25, 29, 37);
        col *= 1 - .13f * edge;
        col = Vector3.Clamp(col, Vector3.Zero, new Vector3(255));
        return ((int)col.X << 16) | ((int)col.Y << 8) | (int)col.Z;
    }

    private Vector3 Sample(float u, float v)
    {
        u = Clamp(u, 0, Width - 1.01f);
        v = Clamp(v, 0, Height - 1.01f);
        int i = (int)v * Width + (int)u;
        return Vector3.Lerp(Vector3.Lerp(field[i], field[i+1], u-(int)u),
            Vector3.Lerp(field[i+Width], field[i+Width+1], u-(int)u), v-(int)v);
    }

    private static void Blur(Vector3[] input, Vector3[] result, int length, int lines, int step, int stride)
    {
        const int radius = 6;
        for (int line = 0; line < lines; line++)
        {
            int start = line * stride;
            var sum = input[start] * (radius + 1);
            for (int i = 1; i <= radius; i++)
                sum += input[start + i*step];
            for (int k = 0; k < length; k++)
            {
                result[start + k*step] = sum / (radius*2 + 1);
                sum += input[start + Min(length-1, k+radius+1)*step]
                     - input[start + Max(0, k-radius)*step];
            }
        }
    }
}
