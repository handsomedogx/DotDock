using System;
namespace DotDock;

// Immutable snapshots allow a live preview without writing changes to the
// saved preferences when other actions (e.g. reordering) trigger a save.
internal sealed record DockOptions
{
    public int Palette { get; init; }
    public int OrbSize { get; init; } = 100;
    public int DockScale { get; init; } = 100;
    public int GlassOpacity { get; init; } = 100;
    public bool Reflections { get; init; }
    public int ReflectionOpacity { get; init; } = 38;
    public int ReflectionLength { get; init; } = 36;
    public int ReflectionGap { get; init; } = 2;
    public int Speed { get; init; } = 100;
    public int Magnification { get; init; } = 35;
    public int OpenDelay { get; init; }
    public int CloseDelay { get; init; } = 230;
    public int IdleFps { get; init; } = 60;
    public int Direction { get; init; }
    public bool CornerFan { get; init; } = true;
    public bool ShowRunningApps { get; init; }
    public bool HoverDesktop { get; init; } = true;
    public bool OpenWithDock { get; init; }
    public int DesktopDelay { get; init; }
    public bool DesktopList { get; init; }
    public int DesktopCardSize { get; init; } = 1;
    public int DesktopListSize { get; init; } = 1;
    public bool FullscreenHide { get; init; } = true;
    public bool MaximizeHide { get; init; } = true;
    public bool Orbit { get; init; } = true;
    public bool ReduceMotion { get; init; }
    public bool Labels { get; init; } = true;
    public bool LockPosition { get; init; }
    public bool AllowRemoval { get; init; } = true;

    public DockOptions Normalized() => this with
    {
        Palette = Math.Clamp(Palette,0,3),
        Direction = Direction is >=0 and <=2 ? Direction : 0,
        DesktopDelay = Math.Clamp(DesktopDelay,0,1200),
        DesktopCardSize = DesktopCardSize is >=0 and <=2 ? DesktopCardSize : 1,
        DesktopListSize = DesktopListSize is >=0 and <=2 ? DesktopListSize : 1,
        OrbSize = Math.Clamp(OrbSize,70,130),
        DockScale = Math.Clamp(DockScale,75,125),
        GlassOpacity = Math.Clamp(GlassOpacity,0,100),
        ReflectionOpacity = Math.Clamp(ReflectionOpacity,5,80),
        ReflectionLength = Math.Clamp(ReflectionLength,10,60),
        ReflectionGap = Math.Clamp(ReflectionGap,0,8),
        Speed = Math.Clamp(Speed,60,160),
        Magnification = Math.Clamp(Magnification,0,50),
        OpenDelay = Math.Clamp(OpenDelay,0,600),
        CloseDelay = Math.Clamp(CloseDelay,0,1500),
        IdleFps = IdleFps is 30 or 60 or 0 ? IdleFps : 60
    };
}
