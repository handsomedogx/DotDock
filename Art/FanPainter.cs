using System;
using System.Windows;
using System.Windows.Media;
using static System.Math;
using static DotDock.Motion;

namespace DotDock;

internal sealed partial class DockPainter
{
    private static readonly Pen FanShadow=Stroke(Ink(0x12091338),15);
    private static readonly Pen FanShade=Stroke(Ink(0x28061335),6);
    private static readonly Pen FanLine=Stroke(Gradient(.58,(0,0xc7ffacf6),(.30,0xfcffffff),
        (.55,0x92d1daff),(.77,0xf6ffffff),(1,0xc282f8ff)),1.3);
    private static readonly Pen FanBevel=Stroke(Gradient(.9,(0,0x68effeff),(.5,0x26abdcff),(1,0x7bffffff)),2.2);
    private static readonly Pen Trail=Stroke(Ink(0xbfe8faff),1.4);
    private static readonly Pen Echo=Stroke(Ink(0x73adceff),1);
    private static readonly Brush TrailLight=Glow(0xde7ce8ff);
    private static readonly Brush TrailPink=Glow(0xecf6b2ff);
    private Geometry? cachedBand,cachedLip;
    private (double radius,double sweep,Vector sign) bandKey;

    private static StreamGeometry Band(Motion s,double r,double sweep,double half)
    {
        var shape=new StreamGeometry();
        var forward=s.CornerSign.X*s.CornerSign.Y>0?SweepDirection.Clockwise:SweepDirection.Counterclockwise;
        var back=forward==SweepDirection.Clockwise?SweepDirection.Counterclockwise:SweepDirection.Clockwise;
        using(var g=shape.Open())
        {
            double outer=r+half, inner=r-half;
            var cap=new Size(half,half);
            g.BeginFigure(s.Polar(0,outer),true,true);
            g.ArcTo(s.Polar(sweep,outer),new Size(outer,outer),0,false,forward,true,true);
            g.ArcTo(s.Polar(sweep,inner),cap,0,false,forward,true,true);
            g.ArcTo(s.Polar(0,inner),new Size(inner,inner),0,false,back,true,true);
            g.ArcTo(s.Polar(0,outer),cap,0,false,forward,true,true);
        }
        return Frozen(shape);
    }

    private void DrawFan(DrawingContext dc,Motion s,Glass glass)
    {
        if(s.Receiving)
        {
            // Bridge the transparent gap during an external file drag only.
            double side=s.FanRadius;
            var sign=s.CornerSign;
            dc.DrawRectangle(HitLayer,null,new Rect(new Point(-25*sign.X,-25*sign.Y),
                new Point(side*sign.X,side*sign.Y)));
        }
        if(s.VisibleCount==0) return;
        double open=Smooth(.08,.67,s.Open);
        if(open>.001)
        {
            // Grow away from the orb and sweep the arc behind the flying icons.
            double r=s.FanRadius*(.38+.62*Smooth(.06,.72,s.Open));
            double sweep=PI*.5*(.025+.975*Smooth(.09,.84,s.Open));
            double half=39*(.50+.50*open);
            Geometry band,lip;
            if(s.VisibleCount==1)
            {
                var c=s.Polar(PI*.25,r);
                band=new EllipseGeometry(c,half,half);
                lip=new EllipseGeometry(c,half-3,half-3);
            }
            else
            {
                var key=(Round(r,2),sweep,s.CornerSign);
                if(key!=bandKey || cachedBand==null)
                {
                    cachedBand=Band(s,r,sweep,half);
                    cachedLip=Band(s,r,sweep,half-3);
                    bandKey=key;
                }
                band=cachedBand;
                lip=cachedLip!;
            }
            if(s.Options.GlassOpacity==0) dc.DrawGeometry(HitLayer,null,band);
            else
            {
            dc.PushOpacity(open*s.Options.GlassOpacity*.01);
            dc.PushTransform(new TranslateTransform(0,5));
            dc.DrawGeometry(null,FanShadow,band);
            dc.DrawGeometry(null,FanShade,band);
            dc.Pop();
            dc.PushClip(band);
            var origin=s.FanSample;
            var bounds=new Rect(origin.X-Glass.FanSpan*.5,origin.Y-Glass.FanSpan*.5,Glass.FanSpan,Glass.FanSpan);
            if(glass.Image?.PixelWidth==Glass.FanSize)
            {
                dc.PushOpacity(.90);
                dc.DrawImage(glass.Image,bounds);
                dc.Pop();
            }
            else dc.DrawRectangle(Frost,null,bounds);
            dc.DrawGeometry(Body,null,band);
            dc.DrawEllipse(Halo,null,s.Polar(.09,r+half),88,95);
            dc.DrawEllipse(Rose,null,s.Polar(sweep-.07,r+half),90,92);
            for(int i=0;i<s.VisibleCount;i++)
            {
                var angle=s.FanAngle(i*66);
                dc.PushOpacity(.44);
                dc.DrawEllipse(IconGlows[i%IconGlows.Length],null,s.Polar(angle,r+half-4),38,33);
                dc.Pop();
            }
            dc.DrawEllipse(White,null,s.Polar(sweep*(.5+.47*Sin(s.Time*.98)),r-half),56,40);
            if(s.Hover>=0)
            {
                dc.PushOpacity(.5);
                dc.DrawEllipse(White,null,s.Pointer,74,74);
                dc.Pop();
            }
            dc.Pop();
            dc.DrawGeometry(null,FanBevel,lip);
            dc.DrawGeometry(null,FanLine,band);
            dc.Pop();
            }
        }
        if(s.Open<1 && !s.Reduced)
        {
            for(int i=s.First;i<Min(s.First+s.VisibleCount,s.Items.Count);i++)
            {
                double t=s.FanPhase(i);
                if(t<=0 || t>=1 || !s.OnStage(i)) continue;
                var slot=s.Items[i].X;
                var head=s.Flow(slot,t);
                var tail=s.Flow(slot,Max(0,t-.28));
                var mid=s.Flow(slot,Max(0,t-.14));
                dc.PushOpacity(.90*Sin(PI*t));
                dc.DrawLine(Echo,tail,mid);
                dc.DrawLine(Trail,mid,head);
                dc.DrawEllipse(i%2==0?TrailLight:TrailPink,null,mid,15,15);
                dc.DrawEllipse(Brushes.White,null,mid,1.6,1.6);
                var dust=s.Flow(slot,Max(0,t-.22));
                dc.DrawEllipse(White,null,dust,5,5);
                dc.DrawEllipse(Brushes.White,null,dust,.95,.95);
                dc.Pop();
            }
        }
    }
}
