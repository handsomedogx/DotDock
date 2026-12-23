using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using Int32Rect = System.Windows.Int32Rect;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using V = System.Numerics.Vector<float>;
using static System.MathF;

namespace DotDock;

// The sphere is shaded in horizontal SIMD blocks. Each block keeps its optical
// geometry for the lifetime of the texture; only the moving lights are evaluated.
internal sealed class Pearl
{
    private readonly WriteableBitmap texture;
    private readonly int[] pixels;
    private readonly int stride;
    private readonly Block[] blocks;
    private readonly int count;
    private double lastTime = double.NegativeInfinity;
    private Vector2 lastPointer;
    private int lastPalette;

    private readonly struct Block
    {
        public readonly int Offset;
        public readonly float Y;
        public readonly Vector<int> Alpha;
        public readonly V X, Z, RefractedX, RefractedY, Lens, Rim, Caustic, Blend, Edge, Glint, Specular;

        public Block(int offset, V x, float y, V r2, V r, Vector<int> alpha)
        {
            Offset = offset;
            X = x;
            Y = y;
            Alpha = alpha;
            Z = Vector.SquareRoot(Vector.Max(V.Zero, V.One - r2));
            V refraction = new V(1.46f) - .53f * Z;
            RefractedX = x * refraction;
            RefractedY = y * refraction;
            Lens = .92f * Sat((new V(.94f) - r) * 6);
            Rim = Falloff(r - new V(.845f), .083f);
            Caustic = r - new V(.80f);
            Blend = .92f * Falloff(r - new V(.91f), .044f);
            Edge = Falloff(r - new V(.98f), .042f);
            Glint = Falloff(r - new V(.978f), .016f);
            Specular = .65f * Falloff(r - new V(.782f), .024f);
        }
    }

    public Pearl(int size)
    {
        texture = new WriteableBitmap(size, size, 96, 96, PixelFormats.Pbgra32, null);
        // Pad each row to whole vectors. The texture upload ignores the padding.
        stride = (size + V.Count - 1) / V.Count * V.Count;
        pixels = new int[size * stride];
        blocks = new Block[pixels.Length / V.Count];
        float scale = 2f / (size - 2), center = (size - 1) * .5f;
        Span<float> lane = stackalloc float[V.Count];
        for (int i = 0; i < lane.Length; i++) lane[i] = i;
        var lanes = new V(lane);
        for (int row = 0; row < size; row++)
        {
            float y = (row - center) * scale;
            for (int col = 0; col < size; col += V.Count)
            {
                V x = (new V(col - center) + lanes) * scale;
                V r2 = x*x + new V(y*y);
                V r = Vector.SquareRoot(r2);
                V coverage = Sat((V.One - r) / scale + new V(.5f));
                var alpha = Vector.ConvertToInt32(coverage * 255 + new V(.5f));
                alpha &= Vector.LessThanOrEqual(r2, new V(1.04f));
                if (alpha == Vector<int>.Zero) continue;
                blocks[count++] = new Block(row * stride + col, x, y, r2, r, alpha);
            }
        }
    }

    public BitmapSource Render(double time, Vector2 pointer, double fps = 1000, int palette = 0)
    {
        if (palette == lastPalette && pointer == lastPointer && Math.Abs(time - lastTime) < 1 / fps)
            return texture;
        lastTime = time;
        lastPointer = pointer;
        lastPalette = palette;
        float t = (float)(time % 10000);
        float phase = t * .57f;
        var (sin, cos) = SinCos(phase);
        var light = Vector2.Normalize(new Vector2(-.54f + .11f * sin, -.83f) + pointer * .14f);
        float wave = Sin(t * .83f), drift = Cos(t * .67f);

        for (int i = 0; i < count; i++)
        {
            ref readonly var b = ref blocks[i];
            // Curved glass over three moving folds of light.
            V u = b.RefractedX - pointer.X * .12f * b.Z;
            V v = b.RefractedY - pointer.Y * .12f * b.Z;
            V s = u*cos + v*sin;
            V h = v*cos - u*sin;
            V warp = Vector.Sin(3.4f*s + 1.8f*h + new V(phase));
            V f = v + .34f * Vector.Sin(3.6f*u + new V(.89f) + new V(phase)) + .19f*u + .11f*warp;
            V g = u - .35f * Vector.Sin(3.5f*v - new V(.7f*phase)) - .34f*v - .17f*warp;
            V m = .55f*s + .83f*h + .23f * Vector.Sin(5.4f*h - 1.8f*s + new V(phase)) + new V(.20f*drift);

            V blueLight = Sat(new V(.7f) - .69f*u - .35f*v + new V(.14f*drift));
            V pink = Sat(new V(.57f) + .65f*u + .29f*v + new V(.13f*wave));
            V cyanMix = Sat(new V(.54f) - .61f*u - .47f*v);
            V roseMix = Sat(new V(.65f) + u - .5f*v);
            V goldMix = Sat(new V(.4f) + .6f*u + .9f*v);
            V baseLight = Falloff(m, .45f);
            V cyan = blueLight * (Fold(f + new V(.17f), .24f) + .36f * Fold(f + new V(.09f), .052f));
            V rose = pink * (Fold(new V(.23f) - g, .29f) + .29f * Fold(new V(.16f) - g, .06f));
            V gold = (new V(.32f) + .48f*Sat(v + new V(.47f))) * Fold(m + new V(.27f), .22f);
            V cool = Falloff(f + new V(.16f), .033f) * blueLight;
            V warm = Falloff(g - new V(.23f), .026f) * pink;
            V red = new V(.034f) + .035f*b.Z + .12f*baseLight + b.Lens *
                (Mix(.07f,.03f,cyanMix)*cyan + Mix(.43f,1,roseMix)*rose + Mix(.08f,1,goldMix)*gold
                 + .40f*cool + warm);
            V green = new V(.041f) + .066f*b.Z + .035f*baseLight + b.Lens *
                (Mix(.28f,1,cyanMix)*cyan + Mix(.09f,.12f,roseMix)*rose + Mix(.36f,.61f,goldMix)*gold
                 + .76f*cool + .7f*warm);
            V blue = new V(.158f) + .20f*b.Z + .28f*baseLight + b.Lens *
                (Mix(1,.81f,cyanMix)*cyan + Mix(1,.42f,roseMix)*rose + Mix(1,.23f,goldMix)*gold
                 + cool + .91f*warm);

            // Lower caustic and reflected studio lights along the glass rim.
            V d = b.X * light.X + new V(b.Y * light.Y);
            V q = b.X * light.Y - new V(b.Y * light.X);
            V rim = new V(.5f) + .5f * Vector.Cos(7.3f*d + 3.9f*q + new V(.45f*wave));
            V edge = Sat(new V(.48f) + b.X*.72f + new V(.22f*wave));
            V shine = (new V(.42f) + .62f*Vector.Abs(d)) * b.Glint
                    + b.Specular * Sat((d - new V(.43f))*4)
                    + .24f * Falloff(d - new V(.68f), .156f) * Falloff(q, .49f)
                    + .87f * Falloff(d - new V(.72f), .069f) * Falloff(q - new V(.19f), .18f)
                    + .73f * Falloff(d - new V(.60f), .067f) * Falloff(q - new V(.405f), .053f)
                    + .52f * Falloff(d + new V(.68f), .076f) * Falloff(q + new V(.25f), .37f);
            V reflection = (new V(.15f) + .62f*rim) * b.Rim;
            V caustic = Sat(-d) * Falloff(b.Caustic - .06f*q, .048f);
            V border = new V(.18f) + .47f*rim;
            V accent = (new V(.21f) + .46f*rim) * b.Edge;
            V er = Mix(.19f,1,edge), eg = Mix(.83f,.44f,edge), eb = Mix(1,.89f,edge);
            red = Vector.Lerp(red + er*reflection + .5f*caustic, er*border, b.Blend) + er*accent;
            green = Vector.Lerp(green + eg*reflection + .78f*caustic, eg*border, b.Blend) + eg*accent;
            blue = Vector.Lerp(blue + eb*reflection + caustic, eb*border, b.Blend) + eb*accent;

            // Tint the folds and rim together, then restore the neutral specular lights.
            switch (palette)
            {
                case 1: // Mint
                    (red, green, blue) = (.38f*red + .42f*green - .14f*blue,
                        .19f*red + .82f*green + .24f*blue, .76f*red + .03f*green + .42f*blue);
                    break;
                case 2: // Sunset
                    (red, green, blue) = (.63f*red + .64f*green + .16f*blue,
                        .04f*red + .72f*green - .05f*blue, .32f*red - .50f*green + .395f*blue);
                    break;
                case 3: // Moonlight
                    V silver = .24f*red + .35f*green + .19f*blue;
                    red = silver;
                    green = silver + .105f*blue + .045f*green;
                    blue = silver + .265f*blue;
                    break;
            }
            red += shine;
            green += shine;
            blue += shine;

            V alpha = Vector.ConvertToSingle(b.Alpha);
            var color = (b.Alpha << 24) | (Vector.ConvertToInt32Native(Sat(red)*alpha) << 16)
                        | (Vector.ConvertToInt32Native(Sat(green)*alpha) << 8)
                        | Vector.ConvertToInt32Native(Sat(blue)*alpha);
            color.CopyTo(pixels, b.Offset);
        }
        texture.WritePixels(new Int32Rect(0, 0, texture.PixelWidth, texture.PixelHeight), pixels, stride * 4, 0);
        return texture;
    }

    private static V Sat(V v) => Vector.ClampNative(v, V.Zero, V.One);
    private static V Mix(float a, float b, V t) => new V(a) + (b-a)*t;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static V Falloff(V d, float width) => Curve(d * (1 / width));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static V Curve(V x) => V.One / (V.One + x*x * (V.One + .36f*x*x));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static V Fold(V d, float width)
    {
        V slope = Vector.ConditionalSelect(Vector.LessThan(d, V.Zero), new V(1 / width), new V(1 / (width * .21f)));
        return .95f * Curve(d*slope) + .22f * Falloff(d, width * 1.7f);
    }
}
