using System;
using System.Windows;
using static System.Math;

namespace DotDock;

internal sealed partial class Motion
{
    public const int Core = -2, None = -1;
    public const double CanvasWidth = 1032, CanvasHeight = 320;
    public const double Cx = CanvasWidth / 2, Cy = CanvasHeight / 2;
    public const double VerticalHalf=288;
    public static double Smooth(double a, double b, double x)
    {
        var u = Clamp((x-a)/(b-a), 0, 1);
        return u*u*(3-2*u);
    }
    public DockOptions Options { get; set; } = new();
    public Point Anchor { get; set; } = new(0, 0);
    public Point Pointer { get; private set; } = new(-2000, -2000);
    public bool Pinned { get; set; }
    public bool DesktopOpen { get; set; }
    public double DesktopProgress { get; set; }
    public bool Dragging { get; set; }
    public bool MenuOpen { get; set; }
    public bool Reduced { get; set; }
    public bool Flip { get; set; }
    public bool Vertical { get; set; }
    // One long/short axis convention for hit testing, hover, sorting and drawing.
    public Point Axes(Point p)=>Vertical?new Point(p.Y,p.X):p;
    public bool? IconsVisible { get; set; } = true;
    public int Pressed { get; set; } = None;
    public int Hover { get; private set; } = None;
    public double Open { get; private set; }
    public double Time { get; private set; }
    public double LightX { get; private set; }
    public double Light { get; private set; }
    public double LabelFade { get; private set; }
    public double Stretch => Smooth(0,.69,Open) + .026 * Sin(PI * Smooth(.29,1,Open));
    // Placement already scales this whole window by DockScale.
    private double OrbDiameter => 60d * Options.OrbSize / Options.DockScale;
    public double Width => OrbDiameter + (width-OrbDiameter)*Stretch;
    public double Height => OrbDiameter + (Glass.Height-OrbDiameter)*Smooth(0,.66,Open)
                         + 6 * Sin(PI*Smooth(0,.52,Open));
    public double X => Fan?0:Anchor.X+(RestX-Anchor.X)*Min(1,Stretch);
    public double Y => Fan?0:Anchor.Y*(1-Min(1,Stretch));
    public int LabelIndex { get; private set; } = None;
    public double CoreFocus { get; private set; }
    public double CoreBounce { get; private set; }
    public string? Status { get; private set; }
    public bool Animating => Open is > 0 and < 1 || elapsed < activeUntil || Pressed != None || Dragging || Editing;
    private double elapsed, leaveTime, enterTime, noticeUntil, activeUntil, corePulse=-1;
    private double dwell, lastInside=double.NegativeInfinity;
    private bool wantOpen, suppress;

    public void Notify(string text)
    {
        Status = text;
        noticeUntil = elapsed+1.35;
    }

    public void Fold()
    {
        Pinned = false;
        suppress = true;
        wantOpen = false;
        Hover = None;
        dwell = 0;
        lastInside = double.NegativeInfinity;
        leaveTime = elapsed;
    }

    public void Suspend()
    {
        if(Editing) CancelEdit();
        var pin=Pinned;
        Fold();
        Pinned=pin;
        Pressed=LabelIndex=None;
        Open=Light=LabelFade=CoreFocus=DesktopProgress=0;
        Status=null;
        MenuOpen=DesktopOpen=Dragging=false;
        foreach(var t in Items) t.Focus=0;
    }

    // Start the panel about 200 ms into either unfolding animation at 1x.
    // A pearl passing under the pointer on the way back must not reopen it.
    public bool DesktopReady=>wantOpen && !suppress && Open>=(Fan?.32:.42);

    public bool OverCore(Point p)
    {
        double r=Fan?26:19;
        return DesktopReady && (p-new Point(X,Y)).LengthSquared<=r*r &&
            (p-new Point(ExpandedCoreX,0)).LengthSquared<=r*r;
    }

    public void Pulse(int index)
    {
        if (index==Core) corePulse=elapsed;
        else Items[index].BounceStart=elapsed;
        activeUntil = elapsed+.48;
    }

    public bool Contains(Point p, double margin = 0)
    {
        if (Open==0)
        {
            double r=OrbDiameter*.5+margin;
            return (p-Anchor).LengthSquared<=r*r;
        }
        if(Fan) return FanContains(p,margin);
        double dx=Abs(p.X-TrayX), dy=Abs(p.Y-Y);
        double radius=Min(Glass.Radius,Height/2);
        double qx=Max(0,dx-Width*.5+radius);
        double qy=Max(0,dy-Height*.5+radius);
        if (qx*qx+qy*qy <= Pow(radius+margin,2)) return true;
        if (Open < .52) return false;
        for (int i=First;i<Min(Items.Count,First+VisibleCount);i++)
        {
            var box=IconRect(i);
            box.Inflate(margin,margin);
            if (box.Contains(p)) return true;
        }
        return false;
    }

    public int Hit(Point p)
    {
        if (!Contains(p)) return None;
        if(Fan) return FanHit(p);
        if (Abs(p.X-X)<23 || Open<.1) return Core;
        if (Open<.6) return None;
        if (Overflow && Abs(p.X-TrayX)>Width/2-30)
            return p.X<TrayX ? Prev : Next;
        for (int i=First;i<First+VisibleCount && i<Items.Count;i++)
            if (IconRect(i).Contains(p)) return i;
        if (Abs(p.Y-Y)<=28)
            for (int i=First;i<First+VisibleCount && i<Items.Count;i++)
                if (Abs(p.X-X-Slot(i))<=Pitch*.46) return i;
        return None;
    }

    private double Bounce(double start)
    {
        double t=(elapsed-start)/.44;
        return t>=1 || Reduced ? 0 : Abs(Sin(t*PI*1.8))*Pow(1-t,1.65);
    }

    public void Step(double dt, Point mouse)
    {
        elapsed+=dt;
        if (!Reduced) Time+=dt;
        if (elapsed>noticeUntil) Status=null;
        bool moved=(Pointer-mouse).LengthSquared>.15;
        if (Open>0 && moved && (Contains(mouse,28) || Editing))
            activeUntil=Max(activeUntil,elapsed+.3);
        Pointer=mouse;
        // Invisible margins bridge movement only. A stationary pointer in a
        // fan's empty quadrant must not keep the animation alive indefinitely.
        // Expansion can shrink or shift the orb. Keep its original hover
        // footprint until the pointer leaves, without enlarging click targets.
        bool overOrb=(mouse-Anchor).LengthSquared<=OrbDiameter*OrbDiameter*.25;
        bool surface=Contains(mouse) || (wantOpen && overOrb);
        bool travel=wantOpen && moved && Contains(mouse,12);
        bool inside=surface || travel;
        bool direct=Editing || Pinned || DesktopOpen || Pressed!=None;
        if (suppress && (direct || !surface)) suppress=false;
        // Delay only a fresh hover. A closing dock can reverse immediately,
        // and a short pass over the resting orb never starts the close timer.
        bool over=inside && !suppress && !Dragging;
        dwell=over ? dwell+dt : 0;
        // A retracting icon sweeping under a stationary pointer isn't re-entry.
        bool entered=over && (Open>0 ? wantOpen || moved || overOrb
                                     : dwell>=Options.OpenDelay*.001);
        bool holding=wantOpen && (MenuOpen || elapsed-lastInside<Options.CloseDelay*.001);
        // leaveTime is the separate hold for adding or rearranging entries.
        wantOpen=!Dragging && (direct || (!suppress && (entered || holding || elapsed<leaveTime)));
        if (wantOpen && over) lastInside=elapsed;
        double duration=Fan ? (wantOpen?.64:.51) : (wantOpen?.49:.34);
        double rate=dt*(Options.Speed*.01)/duration;
        Open=Reduced ? (wantOpen?1:0) : Clamp(Open+(wantOpen?rate:-rate),0,1);
        AdvanceStrip(dt);
        bool interact=!MenuOpen && !DesktopOpen && !Dragging && !Editing && !suppress && Open>(Fan?.44:.67);
        var hit=interact ? Hit(mouse) : None;
        if (Hover!=hit) { Hover=hit; enterTime=elapsed; }
        var showLabel=Options.Labels && (hit>=0 || (hit==Core && !Options.HoverDesktop)) && elapsed-enterTime>(hit==Core?.85:.20);
        if (!Options.Labels)
        {
            LabelIndex=None;
            LabelFade=0;
        }
        else if (showLabel)
        {
            if (LabelFade<.99) activeUntil=Max(activeUntil,elapsed+.15);
            LabelIndex=hit;
        }
        double ease=Reduced ? 1 : 1-Exp(-dt*21);
        LabelFade+=((showLabel?1:0)-LabelFade)*ease;
        Light+=((inside && interact ? 1 : 0)-Light)*ease;
        LightX+=(Clamp(mouse.X,TrayX-Width*.5,TrayX+Width*.5)-LightX)*ease;
        CoreFocus+=((hit==Core ? Options.Magnification/35d : 0)-CoreFocus)*ease;
        CoreBounce=Bounce(corePulse);
        for(int i=0;i<Items.Count;i++)
        {
            var tile=Items[i];
            double d=Fan ? (mouse-FanPoint(tile.X)).Length : mouse.X-X-tile.X;
            double target=Options.Magnification>0 && interact && inside && hit>=0 ? Exp(-d*d/(Pitch*Pitch*.83)) : 0;
            tile.Focus+=(target-tile.Focus)*ease;
            tile.Bounce=Bounce(tile.BounceStart);
        }
    }

    public double Reveal(int i)
    {
        if(Fan) return FanPhase(i);
        double rank=Clamp((Abs(Items[i].X)-58)/Pitch,0,3);
        return Smooth(.09+rank*.069,.61+rank*.093,Open);
    }

    public Rect IconRect(int i)
    {
        if(Fan) return FanRect(i);
        var tile=Items[i];
        double gain=Options.Magnification/35d;
        double k=Reveal(i), focus=tile.Focus*gain, bounce=tile.Bounce;
        double distance=X+tile.X-LightX;
        double shift=Clamp(distance/(Pitch*.67),-1,1)*13*gain*Exp(-distance*distance/15300);
        double offset=tile.X*Stretch;
        double push=shift*Light*Smooth(.6,1,Open);
        double size=IconSize*(tile.Entry.Size*.01)*(.38+.62*k)*Min(1,Stretch*1.11)*(1+.17*Sin(k*PI)+.35*focus+.04*bounce);
        double arrival=Arrival(i);
        if(arrival<1) size*=.7+.30*Smooth(0,.36,arrival)+.22*Sin(arrival*PI*2)*Pow(1-arrival,1.15);
        if (Pressed==i) size*=.91;
        // Prevent a magnified neighbour from nudging a large icon into the orb.
        if(offset*push<0) push=CopySign(Min(Abs(push),Max(0,Abs(offset)-size*.5-19)),push);
        double x=X+offset+push;
        double y=Y+(Flip?-1:1)*(8*(1-k)-5*Sin(k*PI)-16*focus-22*bounce-24*Pow(1-arrival,3));
        return new Rect(x-size/2,y-size/2,size,size);
    }

    public string Label(int i)
    {
        if(i!=Core) return Items[i].Entry.Label;
        string action=IconsVisible==false?"单击显示桌面图标":"单击隐藏桌面图标";
        return Options.HoverDesktop || Options.OpenWithDock ? action : action+" · Ctrl+单击打开小桌面";
    }
}
