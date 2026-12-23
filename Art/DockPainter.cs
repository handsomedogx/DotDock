using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static System.Math;
using static DotDock.Motion;

namespace DotDock;

internal sealed partial class DockPainter
{
    public double LabelDistance { get; set; } = 84;
    private static readonly MatrixTransform SwapAxes=Frozen(new MatrixTransform(0,1,1,0,0,0));
    private static Color Tint(uint argb) => Color.FromArgb((byte)(argb>>24), (byte)(argb>>16), (byte)(argb>>8), (byte)argb);
    private static T Frozen<T>(T value) where T: Freezable { value.Freeze(); return value; }
    private static SolidColorBrush Ink(uint color) => Frozen(new SolidColorBrush(Tint(color)));
    private static Pen Stroke(Brush brush, double width) => Frozen(new Pen(brush, width));
    private static LinearGradientBrush Gradient(double angle, params (double, uint)[] stops)
    {
        var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(Cos(angle),Sin(angle)) };
        foreach (var (offset,color) in stops) g.GradientStops.Add(new GradientStop(Tint(color),offset));
        return Frozen(g);
    }
    private static RadialGradientBrush Glow(uint color)
    {
        var g = new RadialGradientBrush();
        g.GradientStops.Add(new(Tint(color),0));
        g.GradientStops.Add(new(Tint((color & 0xffffff) | ((color >> 25) << 24)),.51));
        g.GradientStops.Add(new(Tint(color & 0xffffff),1));
        return Frozen(g);
    }

    private readonly Pearl large = new(132);
    private readonly Pearl small = new(76);
    private static readonly Brush RunningDot=Ink(0xff187ae8);
    private static readonly Brush Aura = Glow(0x985542ff), Halo = Glow(0x823adfff), Rose = Glow(0x8dff59ad);
    private static readonly (Brush Glow,Brush Left,Brush Right)[] LightSets = [
        (Aura,Halo,Rose),
        (Glow(0x962fcaa9),Glow(0x8812d6ff),Glow(0x8e48ffa5)),
        (Glow(0x98ec4888),Glow(0x88ffc05d),Glow(0x94ff7071)),
        (Glow(0x87909ec9),Glow(0x95b5ebff),Glow(0x8db5c5f5))
    ];
    private static readonly Brush Dark = Glow(0x85070b2d), White = Glow(0xadffffff), Sky = Glow(0x5dc8faff);
    private static readonly Brush Orbit = Gradient(0,(0,0xffdbfcff),(.3,0x5431eaff),(.45,0x00a286ff),
        (.64,0x12ffb6fc),(.89,0xd4ffbded),(1,0x87fbfdff));
    private static readonly Pen OrbitPen = Stroke(Orbit,.9);
    private static readonly Brush Body = Gradient(PI/2,(0,0x61ffffff),(.11,0x3cf6faff),
        (.46,0x1ad7eaff),(.8,0x28bed3ff),(1,0x55f7fcff));
    private static readonly Brush Frost = Gradient(PI/2,(0,0x73c4d8fa),(.47,0x72536089),(1,0x7c606493));
    private static readonly Pen Rim = Stroke(Gradient(PI/2,(0,0xf1ffffff),(.09,0x94fcffff),
        (.41,0x42e2efff),(.7,0x539db5ec),(.92,0xb4ffffff),(1,0xd2fcffff)),1.3);
    private static readonly Pen Spectral = Stroke(Gradient(0,(0,0x9be4fcff),(.07,0x442bd2ff),
        (.23,0x00ffffff),(.76,0x00ffffff),(.93,0x32ff7dcd),(1,0xa7fff1ff)),2.8);
    private static readonly Pen Bevel = Stroke(Gradient(PI/2,(0,0x51ffffff),(.13,0x00ffffff),
        (.75,0x007785bc),(.94,0x407380b3),(1,0x91edfaff)),2.4);
    private static readonly Pen Hairline = Stroke(Ink(0x33101c3c),.9);
    private static readonly Pen LabelEdge = Stroke(Ink(0x79ffffff),1);
    private static readonly Brush LabelBody = Gradient(PI/2,(0,0xf040475d),(1,0xf51e2333));
    private static readonly Brush HitLayer = Ink(0x01ffffff);
    private static readonly Brush[] IconGlows = [
        Glow(0x83ffc351), Glow(0x831690ff), Glow(0x78ff8eb8), Glow(0x8fff3a69),
        Glow(0x78ffdc70), Glow(0x92031232), Glow(0x9699bdff), Glow(0x978580ff)
    ];
    private static readonly BitmapSource IconShadow = MakeShadow(52,52,14,4,12,.40);
    private static readonly BitmapSource TrayShadow = MakeShadow(Glass.Width,Glass.Height,Glass.Radius,10,30,.34);
    private static readonly Typeface Face = new(new FontFamily("Microsoft YaHei UI"),FontStyles.Normal,FontWeights.Medium,FontStretches.Normal);
    private readonly Dictionary<(string,double),FormattedText> labels = new();

    private static BitmapSource MakeShadow(int width, int height, int radius, int sigma, int border, double opacity)
    {
        int w = width + border*2, h = height + border*2;
        var pixels = new int[w*h];
        for (int y=0; y<h; y++)
        for (int x=0; x<w; x++)
        {
            double dx = Max(0,Abs(x+.5-w*.5)-width*.5+radius);
            double dy = Max(0,Abs(y+.5-h*.5)-height*.5+radius);
            double d = Sqrt(dx*dx+dy*dy)-radius;
            int alpha = (int)(255*opacity/(1+Exp(1.75*d/sigma)));
            pixels[y*w+x] = (alpha<<24) | 0x020921;
        }
        return Frozen(BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,pixels,w*4));
    }

    public void Paint(DrawingContext dc, Motion state, Glass glass, double dpi)
    {
        dc.PushTransform(new TranslateTransform(Cx,Cy));
        if(state.Vertical) dc.PushTransform(SwapAxes);
        if (state.Open > 0)
        {
            if(state.Fan) DrawFan(dc,state,glass);
            else PaintGlass(dc,state,glass);
            if(state.Editing) DrawWell(dc,state);
            for (int i=0;i<state.Items.Count;i++)
            {
                if(!state.OnStage(i)) continue;
                var tile=state.Items[i];
                double k = state.Reveal(i);
                if (k < .002) continue;
                Rect area = state.IconRect(i);
                var alpha = Smooth(.04,.65,k)*tile.Fade;
                if(!state.Fan && (state.Overflow || tile.Fade<.99))
                    alpha*=Smooth(0,38,state.Width*.5-Abs(area.X+area.Width*.5-state.TrayX));
                if(state.Fan) alpha*=1-Smooth(.06,.68,Max(-tile.X,tile.X-66*(state.VisibleCount-1))/66);
                dc.PushOpacity(alpha);
                double a = Sign(tile.X)*9*(1-k)+Clamp(tile.Velocity*.006,-5,5);
                if(state.Fan) a=state.CornerSign.X*state.CornerSign.Y*(k-1)*22+Clamp(tile.Velocity*.004,-4,4);
                if (state.Arrival(i)<1) DrawImpact(dc,area,state.Arrival(i),false);
                DrawTile(dc,tile,area,a,state.Options,state.Vertical,
                    state.Vertical ? ReflectionRoom(state,i,area) : state.Fan?FanReflectionRoom(state,i,area):double.PositiveInfinity);
                if(tile.Temporary)
                    dc.DrawEllipse(RunningDot,null,new Point(area.X+area.Width*.5,area.Bottom+3),2.6,2.6);
                dc.Pop();
            }
            if(state.Overflow) DrawArrows(dc,state);
        }
        PaintCore(dc,state);
        if(state.RemovedTile!=null) DrawRemoval(dc,state);
        if (state.Editing) DrawEdit(dc,state,dpi);
        else if (state.Status is string status)
            PaintLabel(dc,state,status,dpi,0,1);
        else if (state.Items.Count==0 && state.Open>.7)
            PaintLabel(dc,state,"拖入应用、文件或文件夹",dpi,0,1);
        else if (state.LabelFade > .02 && state.LabelIndex != None && state.Open > .6)
        {
            int index=state.LabelIndex;
            double distance=LabelDistance;
            if(!state.Vertical && !state.Fan && state.Flip && index>=0 && state.Options.Reflections && state.Items[index].Entry.Reflect)
            {
                var icon=state.IconRect(index);
                double bottom=icon.Bottom-state.Y+state.Options.ReflectionGap+icon.Height*state.Options.ReflectionLength*.01;
                distance=Clamp(bottom+17,distance,Cy-18);
            }
            string text=state.Label(index);
            PaintLabel(dc,state,text,dpi,index==Core ? 0 : state.Slot(index),state.LabelFade,distance);
        }
        if(state.Vertical) dc.Pop();
        dc.Pop();
    }

    private static void PaintGlass(DrawingContext dc, Motion s, Glass glass)
    {
        double w = s.Width, h = s.Height;
        double radius = Min(h*.5,Glass.Radius);
        Rect rect = new(s.TrayX-w*.5,s.Y-h*.5,w,h);
        if(s.Options.GlassOpacity==0)
        {
            // Alpha zero would make the gaps in the layered window ignore OLE drops.
            dc.DrawRoundedRectangle(HitLayer,null,rect,radius,radius);
            return;
        }
        double open = Smooth(0,.35,s.Open);
        dc.PushOpacity(open*s.Options.GlassOpacity*.01);
        dc.DrawImage(TrayShadow,new Rect(rect.Left-30,rect.Top-21,w+60,h+60));
        dc.DrawRoundedRectangle(null,Hairline,Rect.Inflate(rect,.85,.85),radius+1,radius+1);
        dc.PushClip(new RectangleGeometry(rect,radius,radius));
        if (glass.Image != null)
        {
            dc.PushOpacity(.93);
            dc.DrawImage(glass.Image,rect);
            dc.Pop();
        }
        else dc.DrawRectangle(Frost,null,rect);

        dc.DrawRectangle(Body,null,rect);
        dc.DrawEllipse(Halo,null,new Point(s.X-w*.32,s.Y+h*.53),w*.43,h*.57);
        dc.DrawEllipse(Rose,null,new Point(s.X+w*.28,s.Y+h*.67),w*.46,h*.55);
        for (int i=0;i<s.Items.Count;i++)
        {
            if(!s.OnStage(i)) continue;
            var area = s.IconRect(i);
            double x = area.X+area.Width*.5;
            double strength=s.Options.Reflections && s.Items[i].Entry.Reflect ? .4 : 1;
            dc.PushOpacity(strength*(.34+.60*s.Items[i].Focus));
            dc.DrawEllipse(IconGlows[i%IconGlows.Length],null,new Point(x,s.Y+h*.41),40,20);
            dc.Pop();
        }

        dc.PushOpacity(.23+.36*s.Light);
        dc.DrawEllipse(White,null,new Point(s.LightX*s.Light,rect.Top-9),113,44);
        dc.Pop();
        dc.DrawEllipse(Sky,null,new Point(s.X+Sin(s.Time*.64)*w*.32,rect.Top-11),w*.32,24);
        if (s.Open < 1)
        {
            double x = s.Width * s.Open * .64;
            dc.PushOpacity(.78*Sin(PI*s.Open));
            dc.DrawEllipse(White,null,new Point(s.X-x,s.Y),60,90);
            dc.DrawEllipse(White,null,new Point(s.X+x,s.Y),60,90);
            dc.Pop();
        }
        dc.Pop();
        dc.DrawRoundedRectangle(null,Bevel,Rect.Inflate(rect,-3,-3),radius-3,radius-3);
        dc.DrawRoundedRectangle(null,Spectral,Rect.Inflate(rect,-1.7,-1.7),radius-1.7,radius-1.7);
        dc.DrawRoundedRectangle(null,Rim,rect,radius,radius);
        dc.Pop();
    }

    private void PaintCore(DrawingContext dc, Motion s)
    {
        double t = s.Time, k = Smooth(.04,.84,s.Open);
        double idle = 1-k;
        double r = (31.5+1.1*Sin(t*1.72))*idle*s.Options.OrbSize/s.Options.DockScale
                   +14.5*k+3.1*s.CoreFocus+4.8*s.CoreBounce;
        if(s.Fan)
        {
            r+=k*(7+3.1*Sin(PI*s.Open*2));
            idle=1-.62*k;
        }
        if (s.Pressed == Core) r *= .91;
        if (s.Dragging) r *= .88;
        if(s.Vertical) dc.PushTransform(SwapAxes);
        var center = s.Axes(new Point(s.X,s.Y));
        var d = s.Axes(s.Pointer)-center;
        double influence = 1-Smooth(30,148,d.Length);
        var point = new Vector2((float)(influence*Clamp(d.X/52,-1,1)), (float)(influence*Clamp(d.Y/52,-1,1)));
        dc.PushTransform(new TranslateTransform(center.X+point.X*2*idle, center.Y+point.Y*2*idle));
        double shine = 1.6+.22*Sin(t*1.72);
        dc.DrawEllipse(Dark,null,new Point(0,r*.39),1.67*r,1.41*r);
        var lights=LightSets[s.Options.Palette];
        dc.DrawEllipse(lights.Glow,null,new Point(0,0),shine*r*1.18,shine*r*1.18);
        dc.DrawEllipse(lights.Left,null,new Point(-r*.55,-r*.19),1.12*r,1.14*r);
        dc.DrawEllipse(lights.Right,null,new Point(r*.58,r*.11),1.14*r,1.1*r);
        if (idle > .01 && s.Options.Orbit) DrawOrbit(dc,r,t,idle,false);
        if (s.Pinned && k>.95)
            dc.DrawEllipse(null,LabelEdge,new Point(0,0),r+2.4,r+2.4);
        var pearl = r>21 ? large : small;
        dc.DrawImage(pearl.Render(t,point,palette:s.Options.Palette),new Rect(-r,-r,r*2,r*2));
        if(s.DesktopProgress>.015 && !s.Reduced)
        {
            double progress=Min(.9999,s.DesktopProgress), radius=r+4.3;
            var arc=new StreamGeometry();
            using(var context=arc.Open())
            {
                context.BeginFigure(new Point(0,-radius),false,false);
                context.ArcTo(new Point(radius*Sin(progress*Tau),-radius*Cos(progress*Tau)),
                    new Size(radius,radius),0,progress>.5,SweepDirection.Clockwise,true,false);
            }
            dc.DrawGeometry(null,Trail,arc);
        }
        if (idle > .01 && s.Options.Orbit) DrawOrbit(dc,r,t,idle,true);
        dc.Pop();
        if(s.Vertical) dc.Pop();
    }

    private static void DrawOrbit(DrawingContext dc, double r, double time, double opacity, bool front)
    {
        dc.PushTransform(new RotateTransform(-32+13*Sin(time*.61)));
        dc.PushOpacity(opacity);
        dc.PushClip(new RectangleGeometry(new Rect(-r*2,front ? 0 : -r*2,r*4,r*2)));
        double a = r*1.35, b = r*(.56+.12*Cos(time*.82));
        dc.DrawEllipse(null,OrbitPen,new Point(0,0),a,b);
        var angle = time*1.55+.6;
        var p = new Point(a*Cos(angle),b*Sin(angle));
        dc.DrawEllipse(White,null,p,6.5,6.5);
        dc.DrawEllipse(Brushes.White,null,p,1.42,1.42);
        var other = new Point(-p.X,-p.Y);
        dc.DrawEllipse(White,null,other,3,3);
        dc.DrawEllipse(Brushes.White,null,other,.94,.94);
        dc.Pop();
        dc.Pop();
        dc.Pop();
    }

    private void PaintLabel(DrawingContext dc, Motion s, string text, double dpi, double x, double opacity,
        double distance=84,Brush? fill=null)
    {
        if (text.Length>42) text=text[..19]+"…"+text[^17..];
        var key=(text,s.Vertical?-dpi:s.Fan?dpi+100:dpi);
        if (!labels.TryGetValue(key,out var label))
        {
            if(labels.Count>96) labels.Clear();
            label = new FormattedText(text, CultureInfo.CurrentCulture,FlowDirection.LeftToRight,Face,13,
                Brushes.White,dpi);
            if(s.Vertical || s.Fan)
            {
                label.MaxTextWidth=s.Fan?284:VerticalHalf-111;
                label.MaxLineCount=1;
                label.Trimming=TextTrimming.CharacterEllipsis;
            }
            labels[key] = label;
        }
        double y = (s.Flip?1:-1) * ((s.Open > .5 ? distance : 66) - (1-opacity)*7);
        double w = Ceiling(label.Width)+26;
        double cx = Clamp(x+s.X,-s.AvailableHalf+w/2,s.AvailableHalf-w/2), cy = y+s.Y;
        if(s.Fan)
        {
            double radius=s.FanRadius;
            // Nest the label inside the quarter circle where possible. Keep
            // long filenames clear of the orb and both end caps.
            double v=Max(50,radius*.32);
            double maxU=Sqrt(Max(0,Pow(radius-44,2)-Pow(v+15,2)))-w*.5;
            double u=Min(radius*.36,maxU);
            if(u<w*.5-36 || radius<136)
            {
                u=Max(radius*.52,w*.5-24);
                v=radius+68;
            }
            cx=u*s.CornerSign.X;
            cy=(v-5*(1-opacity))*s.CornerSign.Y;
        }
        if(s.Vertical)
        {
            dc.PushTransform(SwapAxes);
            cx=Clamp(s.Y+(s.Flip?1:-1)*((s.Open>.5?72:52)+w/2-7*(1-opacity)),-VerticalHalf+6+w/2,VerticalHalf-6-w/2);
            cy=Clamp(x+s.X,-s.AvailableHalf+18,s.AvailableHalf-18);
        }
        Rect box = new(Round(cx-w/2),Round(cy-15),w,30);
        dc.PushOpacity(opacity);
        dc.DrawImage(IconShadow,new Rect(box.Left-10,box.Top-5,w+20,46));
        dc.DrawRoundedRectangle(fill??LabelBody,LabelEdge,box,15,15);
        dc.DrawText(label, new Point(Round(cx-label.Width*.5),Round(cy-label.Height*.5)));
        dc.Pop();
        if(s.Vertical) dc.Pop();
    }
}
