using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;

namespace DotDock;

internal static class DockIcons
{
    private static readonly Geometry Tile = Geometry.Parse(
        "M23 0 H41 C49.4 0 54.3 .9 58.55 5.45 S64 14.6 64 23 V41 " +
        "C64 49.4 63.1 54.3 58.55 58.55 S49.4 64 41 64 H23 " +
        "C14.6 64 9.7 63.1 5.45 58.55 S0 49.4 0 41 V23 " +
        "C0 14.6 .9 9.7 5.45 5.45 S14.6 0 23 0 Z");

    // Record the vector art once. The same drawings are used at every magnification and DPI.
    private static readonly Dictionary<string, DrawingImage> Icons = new(StringComparer.Ordinal)
    {
        ["files"] = Paint(Files),
        ["web"] = Paint(Web),
        ["photos"] = Paint(Photos),
        ["music"] = Paint(Music),
        ["notes"] = Paint(Notes),
        ["terminal"] = Paint(Terminal),
        ["settings"] = Paint(Settings),
        ["desktop"] = Paint(dc => Desktop(dc, false)),
        ["hidden"] = Paint(dc => Desktop(dc, true))
    };

    private static readonly Dictionary<string, BitmapSource> Tiles = new(StringComparer.Ordinal);
    private static int cachedSize;

    // Rasterize the paths once per display scale. Reusing a premultiplied texture
    // avoids tessellating all the small curves as the magnification changes.
    public static void Prepare(double scale)
    {
        int size=Math.Clamp((int)Math.Ceiling(104*scale),104,256);
        if (size==cachedSize) return;
        foreach(var (key,art) in Icons)
        {
            var v=new DrawingVisual();
            using(var dc=v.RenderOpen()) dc.DrawImage(art,new Rect(0,0,size,size));
            var texture=new RenderTargetBitmap(size,size,96,96,PixelFormats.Pbgra32);
            texture.Render(v);
            texture.Freeze();
            Tiles[key]=texture;
        }
        cachedSize=size;
    }

    public static ImageSource Get(string key) => Tiles.TryGetValue(key,out var bitmap) ? bitmap : Icons[key];

    private static DrawingImage Paint(Action<DrawingContext> draw)
    {
        var layers = new DrawingGroup();
        using (var dc = layers.Open())
        {
            dc.PushClip(Tile);
            draw(dc);
            // An inset bevel catches light along the top edge and darkens underneath.
            dc.DrawGeometry(null, Stroke(Gradient(32, 0, 32, 64, "#3FFFFFFF", "#00FFFFFF", "#14102646"), 4), Tile);
            dc.DrawGeometry(null, Stroke(Gradient(22, 0, 44, 64, "#CDFFFFFF", "#44FFFFFF",
                "#24FFFFFF", "#40101A39"), 1.7), Tile);
            dc.Pop();
        }
        var image = new DrawingImage(layers);
        image.Freeze();
        return image;
    }

    private static void Files(DrawingContext dc)
    {
        dc.DrawGeometry(Gradient(20, 0, 42, 64, "#FFE077", "#FFBC27", "#FF8D09"), null, Tile);
        var back = Geometry.Parse("M10 46 V18 Q10 13 15 13 H24 Q26 13 28 15 L31 18 H49 Q54 18 54 23 V46 Z");
        dc.DrawGeometry(Gradient(0, 13, 0, 40, "#FF9011", "#DD5D04"), Stroke(Solid("#80A45300"), .7), back);
        dc.DrawRoundedRectangle(Solid("#FFE9AD"), null, new Rect(13, 20.5, 38, 22), 2.5, 2.5);
        dc.DrawRoundedRectangle(Gradient(26, 23, 26, 30, "#FFFFFF", "#FFEDBD"), null,
            new Rect(11.5, 23, 41, 22), 2.5, 2.5);
        var flap = Geometry.Parse("M8 32 Q7.6 28 11.5 28 H27 C31 28 31.7 25.5 35 25.5 H52.5 " +
            "Q56.4 25.5 56 29.5 L53.7 46 Q53 51 48 51 H16 Q11 51 10.3 46 Z");
        Shadow(dc, flap, "#3AB24B00", 1.2);
        dc.DrawGeometry(Gradient(32, 26, 32, 51, "#FFF8AD", "#FFE674", "#FFCE39"),
            Stroke(Gradient(32, 26, 32, 51, "#EFFFFFFF", "#80FFF99F"), 1), flap);
    }

    private static void Web(DrawingContext dc)
    {
        dc.DrawGeometry(Gradient(22, 0, 41, 64, "#45E5FF", "#0F9DFF", "#204CF5"), null, Tile);
        var center = new Point(32, 32);
        dc.DrawEllipse(Gradient(32, 6, 32, 57, "#0AA9F2", "#1678FF", "#3254E4"),
            Stroke(Solid("#310632B3"), 3.4), new Point(32, 33), 24, 24);
        dc.DrawEllipse(Glow(22, 10, 41, "#7B5AF8FF", "#005AF8FF"),
            Stroke(Solid("#F4FFFFFF"), 2), center, 24.5, 24.5);
        var major = Stroke(Solid("#FAFFFFFF"), 1.6);
        var minor = Stroke(Solid("#ACFFFFFF"), 1.2);
        for (int i = 0; i < 24; i++)
        {
            bool cardinal = i % 6 == 0;
            dc.PushTransform(new RotateTransform(i * 15, 32, 32));
            dc.DrawLine(cardinal ? major : minor, new Point(32, 10.8), new Point(32, cardinal ? 14.3 : 12.4));
            dc.Pop();
        }
        dc.PushTransform(new RotateTransform(40, 32, 32));
        Shadow(dc, Geometry.Parse("M32 11 L37 32 32 53 27 32 Z"), "#58203AA1", 1.2);
        dc.DrawGeometry(Gradient(27, 32, 37, 32, "#FFFFFF", "#D7ECFF"), null,
            Geometry.Parse("M27 32 L32 53 37 32 Z"));
        dc.DrawGeometry(Gradient(27, 21, 37, 21, "#FF7958", "#FF1F42"), null,
            Geometry.Parse("M27 32 L32 11 37 32 Z"));
        dc.DrawGeometry(Solid("#45FFFFFF"), null, Geometry.Parse("M27 32 L32 11 V53 Z"));
        dc.DrawEllipse(Solid("#F3FAFF"), Stroke(Solid("#37072A80"), .8), center, 2.25, 2.25);
        dc.Pop();
    }

    private static void Photos(DrawingContext dc)
    {
        dc.DrawGeometry(Gradient(32, 0, 32, 64, "#FFFFFF", "#F6F7FC"), null, Tile);
        (string tip, string baseColor)[] colors =
        [
            ("#FFFF40", "#FF9300"), ("#BDFA35", "#55C827"),
            ("#31ECA4", "#03B4B3"), ("#4DE1FF", "#126AFF"),
            ("#7386FF", "#7624E9"), ("#ED77FF", "#E21190"),
            ("#FF6587", "#FE1446"), ("#FF9858", "#FF4C00")
        ];
        var petal = Geometry.Parse("M32 31 C26 27 24 20.5 24 15.4 C24 4.4 40 4.4 40 15.4 C40 22 36.5 27 32 31 Z");
        for (int i = 0; i < colors.Length; i++)
        {
            dc.PushTransform(new RotateTransform(i * 45, 32, 32));
            var color = Gradient(29, 7, 34, 30, colors[i].tip, colors[i].baseColor);
            color.Opacity = .84;
            dc.DrawGeometry(color, null, petal);
            dc.Pop();
        }
    }

    private static void Music(DrawingContext dc)
    {
        dc.DrawGeometry(Gradient(21, 0, 43, 64, "#FF7869", "#FF375C", "#ED115A"), null, Tile);
        var note = Geometry.Parse("M22 22 Q22 18.7 25 18 L45 13.2 Q48 12.5 48 15.7 V40.7 " +
            "C48 48.6 34 50.4 34 43.3 Q34 38.5 42.8 37.4 Q44 37.2 44 36.1 V23.5 " +
            "L26 27.8 V45.2 C26 53.6 12 55.3 12 48 Q12 43.1 20.9 41.9 Q22 41.7 22 40.6 Z");
        dc.PushTransform(new TranslateTransform(1.4, -1));
        Shadow(dc, note, "#43A80D40", 1.4);
        dc.DrawGeometry(Gradient(29, 18, 38, 53, "#FFFFFF", "#FFF6FE"), null, note);
        dc.Pop();
    }

    private static void Notes(DrawingContext dc)
    {
        dc.DrawGeometry(Gradient(32, 18, 32, 64, "#FFFEFA", "#F4F6FB"), null, Tile);
        dc.DrawRectangle(Gradient(32, 0, 32, 18, "#FFE873", "#FFC32D"), null, new Rect(0, 0, 64, 18));
        dc.DrawRectangle(Gradient(32, 18, 32, 21, "#29AF7223", "#00AF7223"), null, new Rect(0, 18, 64, 3));
        var holes = Stroke(Solid("#B3A8B1C0"), 1.2);
        for (int x = 1; x < 64; x += 5)
            dc.DrawLine(holes, new Point(x, 21), new Point(x + 2, 21));
        var rule = Stroke(Solid("#C8CED9"), 1.4);
        for (int y = 31; y < 64; y += 11)
            dc.DrawLine(rule, new Point(0, y), new Point(64, y));
    }

    private static void Terminal(DrawingContext dc)
    {
        dc.DrawGeometry(Gradient(26, 0, 40, 64, "#3E4C61", "#1C2638", "#0D1222"), null, Tile);
        var prompt = Geometry.Parse("M15 20.5 L27 32 15 43.5");
        dc.DrawGeometry(null, Stroke(Solid("#F6FCFF"), 4.9), prompt);
        dc.DrawLine(Stroke(Gradient(32, 41, 49, 47, "#87FFE7", "#4EE2FE"), 4.5),
            new Point(33, 44), new Point(49, 44));
    }

    private static void Settings(DrawingContext dc)
    {
        var center = new Point(32, 32);
        dc.DrawGeometry(Gradient(29, 0, 40, 64, "#FAFBFF", "#CDD5E2", "#9DA7B7"), null, Tile);
        var rim = Gradient(28, 5, 37, 58, "#747F90", "#C9D1DE", "#FFFFFF");
        dc.DrawEllipse(Gradient(32, 6, 32, 58, "#303845", "#677283"), Stroke(rim, 1.8), center, 25.6, 25.6);
        var gear = new StreamGeometry();
        using (var path = gear.Open())
        {
            // Filleted tooth shoulders remain legible when the launcher is scaled down.
            static Point At(double angle, double radius)
            {
                double a = Math.PI * angle / 180;
                return new Point(32 + Math.Sin(a) * radius, 32 - Math.Cos(a) * radius);
            }
            path.BeginFigure(At(-18, 17.3), true, true);
            for (int i = 0; i < 360; i += 36)
            {
                path.LineTo(At(i - 13, 17.3), true, false);
                path.QuadraticBezierTo(At(i - 10, 17.3), At(i - 9, 18.5), true, false);
                path.LineTo(At(i - 7, 21.7), true, false);
                path.QuadraticBezierTo(At(i - 6, 22.9), At(i - 4, 22.9), true, false);
                path.LineTo(At(i + 4, 22.9), true, false);
                path.QuadraticBezierTo(At(i + 6, 22.9), At(i + 7, 21.7), true, false);
                path.LineTo(At(i + 9, 18.5), true, false);
                path.QuadraticBezierTo(At(i + 10, 17.3), At(i + 13, 17.3), true, false);
                path.LineTo(At(i + 18, 17.3), true, false);
            }
        }
        Shadow(dc, gear, "#55090F22", 1.2);
        var metal = Gradient(18, 12, 42, 55, "#FFFFFF", "#DBE2ED", "#F3F7FF", "#A5ADBC");
        dc.DrawGeometry(metal, Stroke(Solid("#95FFFFFF"), .8), gear);
        dc.DrawEllipse(Gradient(32, 20, 32, 44, "#8893A1", "#FDFEFF"), null, center, 12.4, 12.4);
        dc.DrawEllipse(metal, null, center, 10.9, 10.9);
        dc.DrawEllipse(Gradient(32, 22, 32, 43, "#282F3F", "#657185"), Stroke(rim, 1.2), center, 8.7, 8.7);
    }

    private static void Desktop(DrawingContext dc, bool hidden)
    {
        dc.DrawGeometry(Gradient(16, 0, 46, 64, "#6ACFFF", "#616BFF", "#6942E8"), null, Tile);
        dc.DrawGeometry(Glow(4, 58, 45, "#AEA15EFF", "#00BA50FF"), null, Tile);
        var frame = new RectangleGeometry(new Rect(10, 14, 44, 31), 5, 5);
        var stand = Geometry.Parse("M28 44 H36 L37.4 49 H40 Q42.5 49 42.5 51.5 H21.5 Q21.5 49 24 49 H26.6 Z");
        Shadow(dc, stand, "#43162796", 1);
        dc.DrawGeometry(Gradient(32, 44, 32, 51, "#C3CFF3", "#FBFCFF"), null, stand);
        Shadow(dc, frame, "#43162796", 1.2);
        dc.DrawGeometry(Gradient(32, 14, 32, 45, "#FFFFFF", "#E3ECFF"), null, frame);
        var screen = new RectangleGeometry(new Rect(13, 17, 38, 24.5), 2.4, 2.4);
        dc.DrawGeometry(Gradient(22, 16, 40, 42, "#131F77", "#4738BE"), null, screen);
        if (hidden)
        {
            var eyelid = Geometry.Parse("M21 26 C25 33.5 39 33.5 43 26 M32 31.6 V35 M25 30 L23 33 M39 30 L41 33");
            dc.DrawGeometry(null, Stroke(Solid("#F7FAFF"), 2.5), eyelid);
        }
        else
        {
            dc.PushClip(screen);
            dc.DrawGeometry(Glow(32, 30, 18, "#B863DEFF", "#0073E1FF"), null, screen);
            dc.DrawGeometry(Gradient(16, 38, 48, 32, "#669679F8", "#AD4BF3FF"), null,
                Geometry.Parse("M12 34 C28 41 31 24 52 23 V43 H12 Z"));
            dc.DrawGeometry(Gradient(16, 27, 48, 41, "#BDE1B1FF", "#8C373BFF"), null,
                Geometry.Parse("M12 28 C27 27 32 40 52 35 V43 H12 Z"));
            dc.DrawEllipse(Glow(30, 26, 8, "#FFFFFF", "#ADE9FF"), Stroke(Solid("#DDFFFFFF"), .8),
                new Point(32, 29), 4.7, 4.7);
            dc.Pop();
        }
    }

    private static void Shadow(DrawingContext dc, Geometry shape, string color, double shift)
    {
        var shade = Solid(color);
        dc.PushTransform(new TranslateTransform(0, shift));
        dc.DrawGeometry(shade, Stroke(shade, 1.5), shape);
        dc.Pop();
    }

    private static Color Hex(string value) => (Color)System.Windows.Media.ColorConverter.ConvertFromString(value);
    private static SolidColorBrush Solid(string color) => new(Hex(color));
    private static Pen Stroke(Brush brush, double width) => new(brush, width)
    {
        StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round
    };

    private static LinearGradientBrush Gradient(double x1, double y1, double x2, double y2, params string[] colors)
    {
        var brush = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = new Point(x1, y1), EndPoint = new Point(x2, y2)
        };
        for (int i = 0; i < colors.Length; i++)
            brush.GradientStops.Add(new GradientStop(Hex(colors[i]), (double)i / (colors.Length - 1)));
        return brush;
    }

    private static RadialGradientBrush Glow(double x, double y, double r, string center, string edge) =>
        new(Hex(center), Hex(edge))
        {
            MappingMode = BrushMappingMode.Absolute, Center = new Point(x, y), GradientOrigin = new Point(x, y),
            RadiusX = r, RadiusY = r
        };
}
