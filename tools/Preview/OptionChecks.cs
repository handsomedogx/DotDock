using System;
using System.Linq;
using System.Text.Json;
using System.Windows;
using DotDock;

internal static class OptionChecks
{
    private static readonly Point Centre = new();
    private static readonly Point Away = new(-800, 500);

    public static void Run()
    {
        Persistence();
        Timing();
        Hover();
        Layout();
        Console.WriteLine("Settings compatibility, timing, hover and layout checks passed.");
    }

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("Settings check failed: " + detail);
    }

    // Simulated time only. No dispatcher, application window or preferences file.
    private static void Advance(Motion motion, Point point, int milliseconds)
    {
        for (int t = 0; t < milliseconds; t += 10) motion.Step(.01, point);
    }

    private static void Persistence()
    {
        const string legacy = """
            {"X":-120,"Y":93,"Refraction":false,"Entries":[{"Key":"music"},{"Path":"C:\\Demo\\音乐.lnk"}]}
            """;
        var old = JsonSerializer.Deserialize<Preferences>(legacy)!;
        DockEntry[] entries = [new("music", null), new(null, @"C:\Demo\音乐.lnk")];
        var defaults = new DockOptions();
        Check(old.Options == defaults && old.X == -120 && old.Y == 93 && !old.Refraction &&
              old.Entries!.SequenceEqual(entries), "legacy preferences");
        Check(defaults is { OrbSize: 100, Magnification: 35, Speed: 100, OpenDelay: 0, CloseDelay: 230,
            Palette: 0, DockScale: 100, GlassOpacity: 100, Labels: true, Orbit: true, ReduceMotion: false,
            AllowRemoval: true, LockPosition: false, IdleFps: 60,
            DesktopList: false, DesktopCardSize: 1, DesktopListSize: 1 }, "default values");
        var partial = JsonSerializer.Deserialize<Preferences>("""{"Options":{"DockScale":75}}""")!;
        Check(partial.Options == (defaults with { DockScale = 75 }), "missing options use defaults");

        var custom = new DockOptions
        {
            OrbSize = 130, Magnification = 0, Speed = 160, OpenDelay = 600, CloseDelay = 1500,
            Palette = 3, DockScale = 125, GlassOpacity = 30, Labels = false, Orbit = false,
            ReduceMotion = true, AllowRemoval = false, LockPosition = true, IdleFps = 0,
            DesktopList = true, DesktopCardSize = 0, DesktopListSize = 2
        };
        old.Options = custom;
        var copy = JsonSerializer.Deserialize<Preferences>(JsonSerializer.Serialize(old))!;
        Check(copy.Options == custom && copy.X == old.X && copy.Y == old.Y && !copy.Refraction &&
              copy.Entries!.SequenceEqual(entries), "JSON round trip");
        Check(custom.Normalized() == custom && (custom with { IdleFps = 30 }).Normalized().IdleFps == 30,
            "valid limits and frame rates");
        var invalid = new DockOptions
        {
            OrbSize = 200, Magnification = -1, Speed = 0, OpenDelay = 800, CloseDelay = -8,
            Palette = 4, DockScale = 300, GlassOpacity = -1, IdleFps = 72,
            DesktopCardSize = -1, DesktopListSize = 3
        };
        Check(invalid.Normalized() is { OrbSize: >= 70 and <= 130, Magnification: >= 0 and <= 50,
            Speed: >= 60 and <= 160, OpenDelay: >= 0 and <= 600, CloseDelay: >= 0 and <= 1500,
            Palette: >= 0 and <= 3, DockScale: >= 75 and <= 125, GlassOpacity: 0,
            IdleFps: 60, DesktopCardSize: 1, DesktopListSize: 1 }, "out-of-range values");
    }

    private static void Timing()
    {
        static int Duration(Motion s, Point p, int goal)
        {
            for (int ms = 5; ms <= 2000; ms += 5)
            {
                s.Step(.005, p);
                if (s.Open == goal) return ms;
            }
            throw new InvalidOperationException($"Transition did not reach {goal} at {s.Options.Speed}%");
        }
        var reference = new Motion { Options = new() { CloseDelay = 0 } };
        int opening = Duration(reference, Centre, 1), closing = Duration(reference, Away, 0);
        foreach (int speed in new[] { 60, 160 })
        {
            var m = new Motion { Options = new() { Speed = speed, CloseDelay = 0 } };
            Check(Math.Abs(Duration(m, Centre, 1) * speed / 100d - opening) < 15, $"open at {speed}%");
            Check(Math.Abs(Duration(m, Away, 0) * speed / 100d - closing) < 15, $"close at {speed}%");
        }

        var s = new Motion { Options = new() { OpenDelay = 600, CloseDelay = 1500 } };
        Advance(s, Centre, 540);
        Advance(s, Away, 100);
        Advance(s, Centre, 540);
        Check(s.Open == 0, "brief hovers must not accumulate");
        Advance(s, Centre, 120);
        Check(s.Open is > 0 and < 1, "hover opens after 600 ms");
        Advance(s, Centre, 900);
        Advance(s, Away, 1400);
        Check(s.Open == 1, "close delay holds the dock");
        Advance(s, Away, 160);
        double closingProgress = s.Open;
        Advance(s, Centre, 30);
        Check(closingProgress is > 0 and < 1 && s.Open > closingProgress, "immediate reversal during close");

        var reduced = new Motion { Options = new() { ReduceMotion = true, CloseDelay = 0 } };
        reduced.Reduced = reduced.Options.ReduceMotion;
        reduced.Step(.01, Centre);
        Check(reduced.Open == 1, "reduced motion opens immediately");
        reduced.Step(.01, Away);
        Check(reduced.Open == 0, "reduced motion closes immediately");
    }

    private static void Hover()
    {
        var s = new Motion { Pinned = true };
        Advance(s, Away, 900);
        const int i = 2;
        Rect neutral = s.IconRect(i);
        var pointer = new Point(s.X + s.Slot(i), s.Y);
        Advance(s, pointer, 600);
        Check(s.Hover == i && s.LabelIndex == i && s.LabelFade > .95, "labels enabled");
        foreach (int zoom in new[] { 0, 50, 35 })
        {
            s.Options = s.Options with { Magnification = zoom, Labels = zoom != 0 };
            Advance(s, pointer, 600);
            Check(s.Hit(pointer) == i && s.Hover == i, $"hover after editing zoom to {zoom}%");
            Check(Math.Abs(s.IconRect(i).Width / neutral.Width - 1 - zoom / 100d) < .01, $"zoom {zoom}%");
            Check(zoom == 0 ? s.LabelFade < .01 && s.LabelIndex == Motion.None : s.LabelFade > .95,
                "live label toggle");
        }

        var original = s.Items.ToArray();
        s.Options = s.Options with { AllowRemoval = false };
        s.BeginSort(i, pointer);
        s.DropSort(Away);
        Check(!s.Editing && !s.CanUndo && s.Items.SequenceEqual(original), "protected drag-out");
        s.Options = s.Options with { AllowRemoval = true };
        s.BeginSort(i, pointer);
        s.DropSort(Away);
        Check(s.CanUndo && !s.Items.Contains(original[i]), "drag-out after enabling removal");
    }

    private static void Layout()
    {
        var s = new Motion();
        double baseSize = s.Width;
        foreach (int size in new[] { 70, 130 })
        {
            s.Options = s.Options with { OrbSize = size };
            Advance(s, Away, 800);
            double radius = baseSize * size / 200d;
            Check(Math.Abs(s.Width - 2 * radius) < .01 && Math.Abs(s.Height - s.Width) < .01 &&
                  s.Hit(new Point(radius - 1, 0)) == Motion.Core && !s.Contains(new Point(radius + 1, 0)),
                  $"orb size and hit bounds at {size}%");
            Advance(s, Centre, 900);
            Check(s.Open == 1 && Math.Abs(s.Width - s.SampleWidth) < .01, "orb size leaves open tray intact");
        }

        var entries = DockEntry.FromPaths(Enumerable.Range(0, 24).Select(i => $@"C:\Demo\item{i}.lnk"));
        foreach (int scale in new[] { 75, 125 })
        {
            var strip = new Motion(entries) { Pinned = true, Options = new() { DockScale = scale, Magnification = 50 } };
            // Logical bounds of an 800 px work area at the chosen scale.
            strip.AvailableHalf = Math.Min(460, 40000d / strip.Options.DockScale - 10);
            strip.Anchor = new Point(strip.AvailableHalf - 40, 0);
            foreach (int page in new[] { 0, entries.Length })
            {
                strip.Scroll(page);
                Advance(strip, Away, 1000);
                Check(strip.Overflow && Math.Abs(strip.TrayX) + strip.Width / 2 <= strip.AvailableHalf + .1,
                    $"tray bounds at {scale}%");
                for (int i = strip.First; i < strip.First + strip.VisibleCount; i++)
                {
                    var slot = new Point(strip.X + strip.Slot(i), strip.Y);
                    Advance(strip, slot, 500);
                    var box = strip.IconRect(i);
                    var centre = new Point(box.Left + box.Width / 2, box.Top + box.Height / 2);
                    Check(strip.Hover == i && strip.Hit(centre) == i, $"magnified icon {i} at {scale}%");
                }
            }
        }
    }
}
