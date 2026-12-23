using System;
using System.Windows;
using static System.Math;

namespace DotDock;

internal sealed partial class Motion
{
    // X/Y signs always point into the monitor. Positions are physical-axis
    // offsets from the resting orb. Never mirror the actual icons or labels.
    public const double FanHalf=440;
    private const double FanPitch=66;
    private Vector cornerSign;
    public bool Fan=>cornerSign.X!=0;
    public Vector CornerSign
    {
        get=>cornerSign;
        set
        {
            if(cornerSign==value) return;
            bool switchMode=Fan!=(value.X!=0);
            cornerSign=value;
            if(!switchMode) return;
            for(int i=0;i<Items.Count;i++) Items[i].X=double.NaN;
            RefreshLayout();
            width=GoalWidth;
            offset=GoalOffset;
            AdvanceFan(1);
        }
    }

    public double FanRadius {get;private set;}
    private double angularStep, firstAngle;
    public double TargetRadius=>Max(106,40*VisibleCount-9);
    public Point FanSample=>new(cornerSign.X*154,cornerSign.Y*154);
    private void AdvanceFan(double ease)
    {
        FanRadius+=(TargetRadius-FanRadius)*ease;
        double step=VisibleCount<=1 ? 0 : PI*.5/(VisibleCount-1);
        angularStep+=(step-angularStep)*ease;
        firstAngle+=((VisibleCount<=1 ? PI*.25 : 0)-firstAngle)*ease;
    }

    public Point Polar(double radians,double distance)
    {
        var (sin,cos)=SinCos(radians);
        return new Point(cornerSign.X*cos*distance,cornerSign.Y*sin*distance);
    }
    public double FanAngle(double position)=>firstAngle+position/FanPitch*angularStep;
    private Point FanPoint(double position)=>Polar(FanAngle(position),FanRadius);
    public Point FanSlot(int i)=>FanPoint(Slot(i));
    public Point FanArrow(int id)=>Polar(id==Prev?.14:PI*.5-.14,FanRadius-71);

    // Only the curved track and actual controls receive clicks. The empty
    // sector keeps the fan open for diagonal travel, but passes clicks through.
    private bool FanContains(Point p,double margin)
    {
        double dx=p.X*cornerSign.X,dy=p.Y*cornerSign.Y, r=Sqrt(dx*dx+dy*dy);
        if(r<=Max(27,OrbDiameter*.5*(1-Open))+margin) return true;
        if(dx< -43-margin || dy< -43-margin || r>FanRadius+72+margin) return false;
        if(margin>0 || Receiving) return true;
        if(Overflow && FanScroll(p)!=0) return true;
        if(Open>.2 && Abs(r-FanRadius)<39 && Min(dx,dy)>=-37) return true;
        for(int i=First;i<Min(Items.Count,First+VisibleCount);i++)
            if(IconRect(i).Contains(p) && FanPhase(i)>.36) return true;
        return false;
    }

    private int FanHit(Point p)
    {
        if(Open<=.12 || (p-new Point()).LengthSquared<27*27) return Core;
        if(Overflow && Open>.8)
        {
            var arrow=FanScroll(p);
            if(arrow!=0) return arrow<0?Prev:Next;
        }
        int hit=None;
        double best=double.PositiveInfinity;
        for(int i=First;i<Min(Items.Count,First+VisibleCount);i++)
        {
            if(FanPhase(i)<.61) continue;
            var rect=FanRect(i);
            var basePos=FanPoint(Items[i].X);
            double d=(p-basePos).Length;
            // Magnification moves the icon outward. Retain its resting bounds
            // too, so a stationary pointer cannot repeatedly lose focus.
            double half=IconSize*Items[i].Entry.Size*.005;
            bool resting=Open==1 && Abs(p.X-basePos.X)<=half && Abs(p.Y-basePos.Y)<=half;
            if(d<best && (rect.Contains(p) || d<=31 || resting)) { best=d;hit=i; }
        }
        return hit;
    }

    private int FanScroll(Point p)
    {
        if((p-FanArrow(Prev)).Length<20) return -1;
        if((p-FanArrow(Next)).Length<20) return 1;
        return 0;
    }

    private double FanIndex(Point p)
    {
        double x=Max(0,p.X*cornerSign.X),y=Max(0,p.Y*cornerSign.Y);
        return Atan2(y,x)*(2/PI)*Max(0,VisibleCount-1);
    }

    private bool OutsideFan(Point p,double extra) =>
        Min(p.X*cornerSign.X,p.Y*cornerSign.Y)<-extra || (p-new Point()).Length>FanRadius+extra;
    private void FanTarget(Point p,bool force)
    {
        Removing=Options.AllowRemoval && Sorting && OutsideFan(p,Removing?64:82);
        if((p-new Point()).Length<32)
        {
            Gap=Sorting?Clamp(From,First,First+VisibleCount-1):First+VisibleCount-1;
            return;
        }
        double index=First+FanIndex(p);
        if(force || Gap<First || Gap>=First+VisibleCount || Abs(index-Gap)>.58)
            Gap=(int)Round(index,MidpointRounding.AwayFromZero);
    }

    // Use one reversible timeline. A pointer that returns during collapse
    // picks up the same radii, tangents and stagger without snapping.
    public double FanPhase(int i)
    {
        if(Open is 0 or 1) return Open;
        double count=Max(0,VisibleCount-1);
        double lag=Min(.42,.10*count);
        double delay=lag*Clamp(i-First,0,count)/Max(1,count);
        return Clamp((Open-delay)/(1-lag),0,1);
    }
    public static double Flight(double t) =>
        Smooth(0,.79,t)+.044*Sin(PI*Smooth(.38,1,t));
    public Point Flow(double position,double t)
    {
        double angle=FanAngle(position);
        double arc=(PI*.25-angle)*.44*Pow(1-t,2);
        return Polar(angle+arc,FanRadius*Flight(t));
    }

    private Rect FanRect(int i)
    {
        var tile=Items[i];
        double t=FanPhase(i), focus=tile.Focus*Options.Magnification/35d;
        double arrive=Arrival(i);
        Point pos=Flow(tile.X,t);
        double angle=FanAngle(tile.X);
        var shift=Polar(angle,13*focus+14*tile.Bounce+16*Pow(1-arrive,3));
        double size=IconSize*tile.Entry.Size*.01*(.12+.88*Smooth(.04,.70,t))*
            (1+.35*focus+.09*Sin(PI*t)+.04*tile.Bounce);
        if(arrive<1) size*=.7+.30*Smooth(0,.36,arrive)+.22*Sin(arrive*PI*2)*Pow(1-arrive,1.15);
        if(Pressed==i) size*=.91;
        return new Rect(pos.X+shift.X-size*.5,pos.Y+shift.Y-size*.5,size,size);
    }
}
