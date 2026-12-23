using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using static System.Math;

namespace DotDock;

internal sealed partial class DockPainter
{
    private static readonly DrawingImage UseBuiltIn = Frozen(new DrawingImage());
    private static readonly Dictionary<Tile, Task> IconLoads = new();
    private static readonly Brush Well = Gradient(PI/2,(0,0x70132353),(1,0x555bd6ff));
    private static readonly Brush Add = Gradient(1,(0,0xff33dac6),(1,0xff0083ab));
    private static readonly Brush Danger = Gradient(1,(0,0xfffc697a),(1,0xffcb144d));
    private static readonly Brush Coral = Glow(0xd7ff4c69);
    private static readonly Brush Aqua = Glow(0xbd3bf6fe);
    private static readonly Pen Outline = Stroke(Ink(0xe0bcffff),1.35);
    private static readonly Pen Warning = Stroke(Ink(0xfffdc1b9),1.4);
    private static readonly Pen FineWhite = Frozen(new Pen(Brushes.White,2.2)
        { StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round });
    private static readonly Brush AddLabel = Gradient(PI/2,(0,0xf3315b72),(1,0xfa132942));
    private static readonly Brush RemoveLabel = Gradient(PI/2,(0,0xf3ad3556),(1,0xf9731734));
    private static readonly Brush FanButton = Gradient(PI/2,(0,0xb2465772),(.52,0xc321334d),(1,0xd20c172e));
    private static readonly Pen FanEdge = Stroke(Gradient(PI/2,(0,0xd5ffffff),(.56,0x689ad4ff),(1,0x88ccdfff)),1);
    private static readonly Pen WellLine = Frozen(new Pen(Ink(0xe1d7ffff),1.6)
        { DashStyle = new DashStyle([2.9,2.55],0),DashCap=PenLineCap.Round });

    private static bool BuiltIn(Tile tile) => tile.Entry.Key != null &&
        (string.IsNullOrWhiteSpace(tile.Entry.Artwork) || ReferenceEquals(tile.Icon,UseBuiltIn));

    private static async Task LoadTile(Tile tile)
    {
        var entry=tile.Entry;
        try
        {
            ImageSource? image=null;
            if(!string.IsNullOrWhiteSpace(entry.Artwork)) image=await CustomIcon.LoadAsync(entry.Artwork);
            if(image==null && entry.Path is string path) image=await ShellIcons.LoadAsync(path);
            if(ReferenceEquals(tile.Entry,entry)) tile.Icon=image ?? UseBuiltIn;
        }
        finally { lock(IconLoads) IconLoads.Remove(tile); }
    }

    // A menu and the dock can request the same tile before the first load finishes.
    private static Task RequestImage(Tile tile)
    {
        if(tile.Icon!=null || BuiltIn(tile)) return Task.CompletedTask;
        lock(IconLoads)
        {
            if(IconLoads.TryGetValue(tile,out var pending)) return pending;
            var task=LoadTile(tile);
            if(!task.IsCompleted) IconLoads.Add(tile,task);
            return task;
        }
    }

    public static ImageSource? GetImage(Tile tile,bool? visible)
    {
        if(tile.Icon==null && !BuiltIn(tile)) _=RequestImage(tile);
        if(!BuiltIn(tile)) return tile.Icon;
        string key=tile.Entry.Key!;
        return DockIcons.Get(key=="desktop" && visible==false ? "hidden" : key);
    }

    public static async Task<ImageSource> GetImageAsync(Tile tile,bool? visible)
    {
        await RequestImage(tile);
        return GetImage(tile,visible) ?? ShellIcons.Placeholder(tile.Entry.Path??"");
    }

    public static void PrepareVisible(Motion state)
    {
        int end=Min(state.Items.Count,state.First+state.VisibleCount);
        for(int i=state.First;i<end;i++) _=RequestImage(state.Items[i]);
    }

    private void DrawTile(DrawingContext dc,Tile t,Rect area,bool? visible,double degrees,DockOptions? options=null,
                          bool vertical=false,double reflectionRoom=double.PositiveInfinity)
    {
        var image=GetImage(t,visible);
        if(image==null) return;
        if(vertical)
        {
            // Swap the center and cancel the rail transform with one shared matrix.
            // Images, shadow offsets and angles are then all in screen coordinates.
            dc.PushTransform(SwapAxes);
            area=new Rect(area.Y,area.X,area.Height,area.Width);
        }
        double bottom=area.Bottom;
        double ratio=image.Width/image.Height;
        if(ratio>1) area.Inflate(0,area.Height*(1/ratio-1)*.5);
        else if(ratio<1) area.Inflate(area.Width*(ratio-1)*.5,0);
        if(t.Entry.Reflect && options is { Reflections:true })
            DrawReflection(dc,image,area,degrees,options,vertical,reflectionRoom+bottom-area.Bottom);
        if(Abs(degrees)>.01) dc.PushTransform(new RotateTransform(degrees,area.X+area.Width*.5,area.Y+area.Height*.5));
        if(BuiltIn(t))
        {
            double pad=area.Width*.23;
            dc.DrawImage(IconShadow,new Rect(area.X-pad,area.Y-pad+4,area.Width+pad*2,area.Height+pad*2));
        }
        dc.DrawImage(image,area);
        if(Abs(degrees)>.01) dc.Pop();
        if(vertical) dc.Pop();
    }

    private static void DrawWell(DrawingContext dc,Motion s)
    {
        if(s.Gap<0) return;
        var center=s.Fan ? s.FanSlot(s.Gap) : new Point(s.GapX,s.Y);
        double t=s.Time, cx=center.X, cy=center.Y;
        var accent=s.Removing?Coral:Aqua;
        var line=s.Removing?Warning:Outline;
        double size=s.IconSize*(.94+.06*s.Lift);
        var bounds=new Rect(cx-size*.5,cy-size*.5,size,size);
        dc.PushOpacity(s.Lift*Motion.Smooth(0,.5,s.Open));
        dc.DrawEllipse(accent,null,new Point(cx,cy+3),size*(s.Fan ? 1.05 : 1.39),size*(s.Fan ? 1.05 : 1.18));
        dc.DrawRoundedRectangle(Well,s.Removing?Warning:WellLine,bounds,size*.26,size*.26);
        dc.PushOpacity(.72+.28*Sin(t*5));
        if(!s.Removing || !s.Vertical) dc.DrawLine(FineWhite,new Point(cx-6,cy),new Point(cx+6,cy));
        if(!s.Removing || s.Vertical) dc.DrawLine(FineWhite,new Point(cx,cy-6),new Point(cx,cy+6));
        dc.Pop();
        dc.DrawRoundedRectangle(null,line,Rect.Inflate(bounds,3,3),size*.29,size*.29);
        dc.DrawEllipse(White,null,new Point(cx+size*.32*Sin(t*4),bounds.Top-2),13,5);
        if(s.Fan) dc.DrawEllipse(accent,null,new Point(cx,bounds.Bottom+3),size*.54,4);
        else dc.DrawEllipse(accent,null,new Point(cx,cy+s.Height*.5-1),57,7);
        dc.Pop();
    }

    private static void DrawImpact(DrawingContext dc,Rect area,double progress,bool removal)
    {
        var c=new Point(area.X+area.Width/2,area.Y+area.Height/2);
        double p=1-Pow(1-progress,2);
        dc.PushOpacity(1-progress);
        double r=area.Width*(.36+.56*p);
        dc.DrawEllipse(removal?Coral:Aqua,null,c,r+15,r+15);
        dc.DrawEllipse(null,removal?Warning:Outline,c,r,r);
        for(int i=0;i<10;i++)
        {
            double a=(i*.2+.03)*PI+.23*p;
            var dir=new Vector(Cos(a),Sin(a));
            var point=c+dir*(r+4+10*Sin(i*13.34));
            dc.DrawEllipse(White,null,point,5,5);
            dc.DrawLine(FineWhite,point,point+dir*(1+5*(1-progress)));
        }
        dc.Pop();
    }

    private void DrawRemoval(DrawingContext dc,Motion s)
    {
        double p=s.Dissolve;
        var c=s.RemovedPos;
        double r=s.Fan ? s.IconSize*s.RemovedTile!.Entry.Size/200d : 25;
        var area=new Rect(c.X-r,c.Y-r,r*2,r*2);
        DrawImpact(dc,area,p,true);
        double k=Motion.Smooth(0,.84,p);
        area.Inflate((1-r)*k,(1-r)*k);
        dc.PushOpacity(1-k);
        DrawTile(dc,s.RemovedTile!,area,s.IconsVisible,15*k,vertical:s.Vertical);
        dc.Pop();
    }

    private void DrawEdit(DrawingContext dc,Motion s,double dpi)
    {
        double alpha=s.Lift*Motion.Smooth(0,.4,s.Open);
        bool compact=s.Vertical || s.Fan;
        if(s.Receiving)
        {
            string text=s.AddedCount switch
            {
                0 => compact ? "已添加" : "已在 Dock 中",
                1 => compact ? "松开添加" : "松开添加到 Dock",
                _ => $"松开添加 {s.AddedCount} 项"
            };
            double x=s.Gap<0 ? 0 : s.Fan ? s.FanSlot(s.Gap).X : s.GapX-s.X;
            PaintLabel(dc,s,text,dpi,x,alpha,88,AddLabel);
            return;
        }

        if(!s.Sorting) return;
        // Keep the entire dragged item and its badge in the same upright frame.
        if(s.Vertical) dc.PushTransform(SwapAxes);
        var p=s.Fan ? s.Floating : s.Axes(s.Floating);
        var tile=s.Items[s.From];
        double d=s.IconSize*(tile.Entry.Size/100d)*(1+.28*s.Lift)*(s.Removing?.87:1);
        var box=new Rect(p.X-d*.5,p.Y-d*.5,d,d);
        bool builtIn=BuiltIn(tile);
        if(builtIn) dc.DrawEllipse(Dark,null,new Point(p.X,p.Y+13),d*.89,d*.78);
        dc.DrawEllipse(s.Removing?Coral:Aqua,null,p,d*.96,d*.9);
        dc.PushTransform(new RotateTransform(s.Tilt,p.X,p.Y));
        if(builtIn) dc.DrawRoundedRectangle(null,s.Removing?Warning:Outline,Rect.Inflate(box,1.7,1.7),d*.27,d*.27);
        DrawTile(dc,tile,box,s.IconsVisible,0);
        var badge=new Point(box.Right-3,box.Top+3);
        dc.DrawEllipse(s.Removing?Danger:Add,LabelEdge,badge,10,10);
        dc.DrawLine(FineWhite,badge-new Vector(4,0),badge+new Vector(4,0));
        if(!s.Removing)
        {
            dc.DrawLine(FineWhite,badge-new Vector(4,0),badge-new Vector(1,3));
            dc.DrawLine(FineWhite,badge+new Vector(4,0),badge+new Vector(1,3));
        }
        dc.Pop();
        if(s.Vertical) dc.Pop();
        var warning=s.Removing;
        double labelX=s.Fan ? p.X : s.Floating.X-s.X;
        if(!s.Fan && Abs(s.Floating.Y)>48) labelX+=(s.Floating.X>0 ? -1 : 1)*(s.Vertical ? 68 : 133);
        string hint=warning ? (compact ? "松开移除" : "松开从 Dock 移除")
            : s.Options.AllowRemoval && !compact ? "拖动排序  ·  拖出移除" : "拖动排序";
        PaintLabel(dc,s,hint,dpi,labelX,alpha,103,warning?RemoveLabel:LabelBody);
    }

    private static void DrawArrows(DrawingContext dc,Motion s)
    {
        if(s.Fan)
        {
            var prev=s.FanArrow(Motion.Prev);
            var next=s.FanArrow(Motion.Next);
            DrawFanArrow(dc,s,prev,next,Motion.Prev,s.MoreLeft);
            DrawFanArrow(dc,s,next,prev,Motion.Next,s.MoreRight);
            return;
        }
        for(int side=-1;side<=1;side+=2)
        {
            bool active=side<0?s.MoreLeft:s.MoreRight;
            var c=new Point(s.TrayX+side*(s.Width/2-16),s.Y);
            dc.PushOpacity((active?1:.24)*Motion.Smooth(.6,1,s.Open));
            if(active && Abs(s.Pointer.X-c.X)<20) dc.DrawEllipse(Aqua,null,c,17,19);
            dc.DrawLine(FineWhite,c-new Vector(side*2,4),c+new Vector(side*2,0));
            dc.DrawLine(FineWhite,c+new Vector(side*2,0),c-new Vector(side*2,-4));
            dc.Pop();
        }
    }

    private static void DrawFanArrow(DrawingContext dc,Motion s,Point c,Point opposite,int id,bool active)
    {
        double show=Motion.Smooth(.58,.94,s.Open);
        if(show<=0) return;
        // Point along the tangent away from the opposite end of the quarter arc.
        // This automatically reverses in mirrored corners without flipping the art.
        var direction=new Vector(-c.Y,c.X);
        if(direction.LengthSquared<1) return;
        direction.Normalize();
        if(direction*(opposite-c)>0) direction=-direction;
        var side=new Vector(-direction.Y,direction.X);
        bool hover=active && (s.Pointer-c).LengthSquared<20*20;
        double radius=(s.Pressed==id ? 12 : hover ? 15 : 13.5)*(.82+.18*show);
        dc.PushOpacity(show*(active ? 1 : .45));
        dc.DrawEllipse(Dark,null,c+new Vector(0,2),radius+7,radius+6);
        if(hover) dc.DrawEllipse(Aqua,null,c,radius+9,radius+9);
        dc.DrawEllipse(FanButton,hover ? Outline : FanEdge,c,radius,radius);
        var tip=c+direction*2.5;
        var basePoint=c-direction*1.8;
        dc.DrawLine(FineWhite,basePoint-side*4,tip);
        dc.DrawLine(FineWhite,basePoint+side*4,tip);
        dc.Pop();
    }
}
