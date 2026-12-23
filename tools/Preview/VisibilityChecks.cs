using System;
using System.Windows;
using DotDock;
using Rectangle = System.Drawing.Rectangle;

// Simulated pointer positions and pixel rectangles only. These checks never
// create a window, read a real cursor position or inspect a foreground app.
internal static class VisibilityChecks
{
    private static readonly DockEntry[] Nine = [.. DockEntry.Defaults(), new(null, @"C:\Demo\extra.lnk"), new(null, @"C:\Demo\other.lnk")];

    public static void Run()
    {
        Strip(new Point(993, 86), new Point(993, 86), false, true);
        Strip(new Point(67, 525), new Point(48, 525), true, true);
        Strip(new Point(1853, 525), new Point(1872, 525), true, false);
        foreach (int x in new[] { -1, 1 })
        foreach (int y in new[] { -1, 1 })
            Fan(x, y);
        Fullscreen();
        Console.WriteLine("Automatic retraction, fan traversal, pin, desktop and fullscreen checks passed.");
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException("Dock visibility check failed on " + message);
    }

    private static void Advance(Motion state, Point mouse, int ms)
    {
        for (int t = 0; t < ms; t += 10) state.Step(.01, mouse);
    }

    private static void Open(Motion state, string scenario)
    {
        Advance(state, state.Anchor, 850);
        Check(state.Open == 1 && !state.Pinned, scenario + " hover");
    }

    private static void Leave(Motion state, Point mouse, string scenario)
    {
        // No Fold() here. A stationary pointer outside the controls should
        // allow a complete close and should never reopen a retreating icon.
        Advance(state, mouse, 150);
        Check(state.Open == 1, scenario + " default close delay");
        for (int i = 0; i < 105; i++)
        {
            double before = state.Open;
            state.Step(.01, mouse);
            Check(state.Open <= before, scenario + " reversed without pointer movement");
        }
        Check(state.Open == 0, scenario + " after 1200 ms");
        for (int i = 0; i < 120; i++)
        {
            state.Step(.01, mouse);
            Check(state.Open == 0, scenario + " reopened without pointer movement");
        }
    }

    private static void Strip(Point center, Point orb, bool vertical, bool flip)
    {
        var state = new Motion(Nine) { Vertical = vertical, Flip = flip };
        Point Local(Point pixel) => state.Axes(new Point(pixel.X - center.X, pixel.Y - center.Y));
        state.Anchor = Local(orb);
        string side = vertical ? (flip ? "left" : "right") : "top";
        Open(state, side);
        var icon = new Point(state.X + state.Slot(4), state.Y);
        Advance(state, icon, 350);
        Check(state.Hover == 4, side + " icon");
        var away = Local(new Point(960, 540));
        Leave(state, away, side);
        if (!vertical)
        {
            Open(state, side);
            // Twelve pixels below the glass, inside the former 14 DIP hold margin.
            Leave(state, Local(new Point(993, 141)), "top edge");
        }
        Holds(state, away, side);
    }

    private static void Fan(int x, int y)
    {
        var state = new Motion(Nine) { CornerSign = new Vector(x, y) };
        string corner = $"corner ({x},{y})";
        var rim = new Point(x * 29, 0);
        Advance(state, rim, 850);
        for (int i = 0; i < 300; i++)
        {
            state.Step(.01, rim);
            Check(state.Open == 1, corner + " stationary on orb rim");
        }
        Open(state, corner);
        var target = state.FanSlot(3);
        // Traversing the transparent gap takes longer than the close delay.
        for (int i = 1; i <= 120; i++)
        {
            state.Step(.01, new Point(target.X * i / 120, target.Y * i / 120));
            Check(state.Open == 1, corner + " closed in transit");
        }
        Advance(state, target, 260);
        Check(state.Hover == 3, corner + " target");
        var edge = state.FanSlot(0) + new Vector(-23*x, 24*y);
        for (int i = 0; i < 200; i++)
        {
            state.Step(.01, edge);
            Check(state.Hover == 0, corner + " unstable magnified icon");
        }
        var hole = new Point(x * 99, y * 99);
        Check(!state.Contains(hole), corner + " empty sector");
        Leave(state, hole, corner + " stationary in empty sector");
        Open(state, corner);
        var away = new Point(x * 500, y * 450);
        Leave(state, away, corner + " outside fan");
        Holds(state, away, corner);
    }

    private static void Holds(Motion state, Point away, string scenario)
    {
        Open(state, scenario);
        state.Pinned = true;
        Advance(state, away, 2000);
        Check(state.Open == 1 && state.Pinned, scenario + " explicit pin");
        state.Fold();
        Advance(state, away, 1200);
        Check(state.Open == 0 && !state.Pinned, scenario + " unpin");
        Open(state, scenario);
        Leave(state, away, scenario + " after unpin");

        Open(state, scenario);
        state.DesktopOpen = true;
        Advance(state, away, 2000);
        Check(state.Open == 1 && !state.Pinned, scenario + " desktop hold");
        state.DesktopOpen = false;
        Advance(state, away, 1200);
        Check(state.Open == 0, scenario + " desktop released");
    }

    private static void Fullscreen()
    {
        var main = new Rectangle(0, 0, 1920, 1080);
        var work = new Rectangle(0, 0, 1920, 1032);
        var left = new Rectangle(-2560, -360, 2560, 1440);
        Check(!FullscreenDetector.CoversDisplay(work, main, work, true), "maximized with taskbar");
        Check(FullscreenDetector.CoversDisplay(work, main, work, true, true), "maximized opt-in");
        Check(!FullscreenDetector.CoversDisplay(work, main, work, false, true), "ordinary work-area window");
        Check(FullscreenDetector.CoversDisplay(work,main,work,false,true,hasCaption:false),"borderless work-area window");
        Check(!FullscreenDetector.CoversDisplay(work,main,work,false,false,hasCaption:false),"work-area override disabled");
        Check(!FullscreenDetector.CoversDisplay(new Rectangle(0,0,960,1032),main,work,true,true),"snapped half");
        Check(new DockOptions() is {FullscreenHide:true,MaximizeHide:true},"maximize hiding by default");
        Check(FullscreenDetector.CoversDisplay(main, main, work, false), "fullscreen over taskbar");
        Check(!FullscreenDetector.CoversDisplay(left, main, work, false), "different monitor");
        Check(FullscreenDetector.CoversDisplay(left, left, left, false), "negative monitor coordinates");
        Check(!FullscreenDetector.CoversDisplay(left, left, left, true), "captioned, no taskbar");
        Check(FullscreenDetector.CoversDisplay(left, left, left, true, hasCaption: false), "borderless, no taskbar");
        var both = Rectangle.Union(left, main);
        Check(FullscreenDetector.CoversDisplay(both, left, left, false) &&
              FullscreenDetector.CoversDisplay(both, main, work, false), "spanning monitors");
        var inset = Rectangle.Inflate(main, -3, -3);
        Check(FullscreenDetector.CoversDisplay(inset, main, work, false, dpi: 144) &&
              !FullscreenDetector.CoversDisplay(inset, main, work, false, dpi: 96), "DPI edge tolerance");
        Check(!FullscreenDetector.CoversDisplay(Rectangle.Empty, main, work, false), "empty frame");
    }
}
