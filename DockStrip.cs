using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Windows;
using System.Windows.Media;
using static System.Math;

namespace DotDock;

// The item owns its spring and cached art. Rearranging the list never transfers
// a running animation (or an unfinished shell icon request) to a different file.
internal sealed class Tile(DockEntry entry)
{
    public DockEntry Entry { get; set; } = entry;
    public double X = double.NaN, Velocity, Focus, Bounce, BounceStart = -1, Arrived = -1;
    public ImageSource? Icon;
    public bool Temporary {get;init;}
    public double Fade = 1;
}

internal sealed partial class Motion
{
    public const int Prev = -3, Next = -4;
    private double availableHalf=460;
    public double AvailableHalf
    {
        get=>availableHalf;
        set
        {
            if (availableHalf==value) return;
            availableHalf=value;
            width=GoalWidth;
            offset=GoalOffset;
            First=Clamp(First,0,Max(0,Total-Capacity));
            if(Editing) SetTarget(DragPoint,true);
        }
    }
    public readonly List<Tile> Items = new();
    // The temporary suffix participates in layout and hit testing only.
    private int temporaryCount;
    internal int FixedCount=>Items.Count-temporaryCount;
    internal DockEntry[] FixedEntries()=>Items.Take(FixedCount).Select(t=>t.Entry).ToArray();

    internal void SetRunning(DockEntry[] apps)
    {
        if(Editing) return;
        int start=FixedCount;
        var prior=Items.GetRange(start,temporaryCount);
        if(prior.Select(t=>t.Entry).SequenceEqual(apps)) return;
        Items.RemoveRange(start,temporaryCount);
        foreach(var app in apps)
            Items.Add(prior.Find(t=>t.Entry==app) ?? new Tile(app){Temporary=true,Arrived=elapsed});
        temporaryCount=apps.Length;
        RefreshLayout();
    }

    private void RemoveTemporary(DockEntry entry)
    {
        int index=Items.FindIndex(FixedCount,t=>string.Equals(t.Entry.Path,entry.Path,StringComparison.OrdinalIgnoreCase));
        if(index<0) return;
        Items.RemoveAt(index);
        temporaryCount--;
    }

    public event Action<DockEntry[]>? Changed;
    public int First { get; private set; }
    public int From { get; private set; } = None;
    public int Gap { get; private set; } = None;
    public bool Receiving => incoming != null;
    public bool Sorting => From >= 0;
    public bool Editing => Receiving || Sorting;
    public int AddedCount => incoming?.Length ?? 0;
    public Point DragPoint { get; private set; }
    public Point Floating { get; private set; }
    public double Tilt { get; private set; }
    public bool Removing { get; private set; }
    public double Lift { get; private set; }
    public double Dissolve => Reduced ? 1 : Clamp((elapsed-removedAt)/.32,0,1);
    public Tile? RemovedTile { get; private set; }
    public Point RemovedPos { get; private set; }
    public bool CanUndo => undo.Count > 0;
    private readonly Stack<(DockEntry Entry,int Index)> undo = new();
    private DockEntry[]? incoming;
    private double nextScroll,removedAt = -2;
    private int edge, firstBeforeDrag;
    private double width,offset;
    private double MaxWidth => Min(836,AvailableHalf*2-68);
    private int Capacity => Fan?8:Max(4,Min(14,(int)((MaxWidth-118)/48)));
    private int Total => Items.Count + (AddedCount>0 ? 1 : 0);
    public bool Overflow => Total > Capacity;
    public int VisibleCount => Min(Total,Capacity);
    public bool MoreLeft => First>0;
    public bool MoreRight => First+VisibleCount<Total;
    public double Pitch => Min(66,(MaxWidth-64-(Overflow?54:0))/Max(1,VisibleCount));
    public double IconSize => Min(51,Pitch*.78);
    private double GoalWidth => Max(144,64+Pitch*VisibleCount+(Overflow?54:0));
    private int LeftCount=>Min(VisibleCount/2,Max(0,FixedCount+(AddedCount>0?1:0)-First));
    private double GoalOffset => (VisibleCount*.5-LeftCount)*Pitch;
    public double TrayX => Fan ? 0 : X+offset*Min(1,Stretch);
    public double SampleWidth => GoalWidth;
    public double SampleX => RestX+GoalOffset;
    public double ExpandedCoreX=>Fan?0:RestX;
    private double RestX => Clamp(Anchor.X,-AvailableHalf+width*.5-offset,AvailableHalf-width*.5-offset);
    public double GapX => X+Slot(Gap)*Stretch;
    public double Slot(int index)
    {
        if(Fan) return (index-First)*FanPitch;
        int relative = index-First-LeftCount;
        return relative < 0 ? -58+(relative+1)*Pitch : 58+relative*Pitch;
    }

    public Motion(DockEntry[]? saved = null)
    {
        foreach (var entry in DockEntry.Restore(saved)) Items.Add(new Tile(entry));
        width = GoalWidth;
        offset = GoalOffset;
        AdvanceStrip(0);
    }

    public bool OnStage(int i) => i!=From && Items[i].Fade>.005;
    private int Destination(int i)
    {
        if (Gap<0) return i;
        int natural = i - (From>=0 && i>From ? 1 : 0);
        return natural + (natural>=Gap ? 1 : 0);
    }

    private void RefreshLayout()
    {
        First = Clamp(First,0,Max(0,Total-Capacity));
        for (int i=0;i<Items.Count;i++)
            if (double.IsNaN(Items[i].X))
            {
                Items[i].X=Slot(i);
                Items[i].Fade=i>=First && i<First+VisibleCount ? 1 : 0;
            }
        Hover = LabelIndex = None;
        LabelFade = 0;
        activeUntil = elapsed+.62;
    }

    private void Commit()
    {
        RefreshLayout();
        leaveTime = elapsed+.86;
        Changed?.Invoke(FixedEntries());
    }

    public void Scroll(int direction)
    {
        var before = First;
        First = Clamp(First+direction,0,Max(0,Total-Capacity));
        if (before==First) return;
        RefreshLayout();
        if (Editing) SetTarget(DragPoint,true);
    }

    private void ShowIndex(int index)
    {
        First = Clamp(First,Max(0,index-Capacity+1),Max(index,0));
        RefreshLayout();
    }

    private bool Exists(DockEntry entry) => Items.Exists(t=>!t.Temporary && (entry.Key!=null ? t.Entry.Key==entry.Key :
        string.Equals(t.Entry.Path,entry.Path,StringComparison.OrdinalIgnoreCase)));

    internal bool AddDesktopItem(string path)=>
        DockEntry.FromPaths([path]).FirstOrDefault() is DockEntry entry && PinEntry(entry);

    internal bool PinEntry(DockEntry entry)
    {
        if(Editing || Exists(entry)) return false;
        RemoveTemporary(entry);
        Items.Insert(FixedCount,new Tile(entry){Arrived=elapsed});
        ShowIndex(FixedCount-1);
        Commit();
        return true;
    }

    internal int DesktopIndex(string path)=>Items.FindIndex(t=>!t.Temporary &&
        string.Equals(t.Entry.Path,path,StringComparison.OrdinalIgnoreCase));

    internal void DesktopRenamed(string before,string after,bool folder)
    {
        string? Map(string? path)
        {
            if(path==null) return null;
            if(string.Equals(path,before,StringComparison.OrdinalIgnoreCase)) return after;
            if(folder && path.StartsWith(before+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                return after+path[before.Length..];
            return path;
        }
        DockEntry MapEntry(DockEntry e)=>e with { Path=Map(e.Path), Artwork=Map(e.Artwork) };
        var updated=DockEntry.Restore(FixedEntries().Select(MapEntry).ToArray());
        var oldUndo=undo.Reverse().ToArray();
        undo.Clear();
        foreach(var item in oldUndo) undo.Push((MapEntry(item.Entry),item.Index));
        if(FixedEntries().SequenceEqual(updated)) return;
        AdoptLayout(updated);
        Commit();
    }

    public bool BeginReceive(DockEntry[] paths,Point p)
    {
        if (paths.Length==0 || Sorting) return false;
        firstBeforeDrag = First;
        incoming = paths.Where(t=>!Exists(t)).ToArray();
        BeginEdit(p);
        return true;
    }

    public void BeginSort(int index,Point p)
    {
        if (Editing || index<0 || index>=FixedCount) return;
        firstBeforeDrag = First;
        From = index;
        var r = IconRect(index);
        Floating = new Point(r.X+r.Width/2,r.Y+r.Height/2);
        BeginEdit(p);
    }

    private void BeginEdit(Point p)
    {
        suppress = false;
        Status = null;
        Lift = 0;
        edge = 0;
        RefreshLayout();
        SetTarget(p,true);
    }

    public void SetTarget(Point p,bool force = false)
    {
        DragPoint = p;
        if (!Editing || (Receiving && AddedCount==0)) return;
        int last=FixedCount-(Sorting?1:0);
        if(Fan) { FanTarget(p,force); Gap=Min(Gap,last); return; }
        double limit = Removing ? 65 : 83;
        Removing = Options.AllowRemoval && Sorting && (Abs(p.Y-Y)>limit || Abs(p.X-TrayX)>Width*.5+(Removing?30:48));
        int nearest = First;
        double best = double.MaxValue;
        for (int i=First;i<First+VisibleCount;i++)
        {
            double d = Abs(p.X-RestX-Slot(i));
            if (d<=best) { nearest=i; best=d; }
        }
        if (force || Gap<First || Gap>=First+VisibleCount || Abs(p.X-RestX-Slot(Gap))>best+7)
            Gap = nearest;
        Gap=Min(Gap,last);
    }

    public void CancelEdit()
    {
        if (!Editing) return;
        if (Sorting) Land(Items[From],Floating);
        First = firstBeforeDrag;
        FinishEdit();
        RefreshLayout();
    }

    private void FinishEdit()
    {
        From = Gap = None;
        Removing = false;
        incoming = null;
        Pressed = None;
        edge = 0;
    }

    public bool DropFiles()
    {
        if (incoming == null) return false;
        var paths = incoming;
        int index = Gap;
        FinishEdit();
        if (paths.Length==0)
        {
            Notify("已在 Dock 中");
            RefreshLayout();
            return false;
        }
        var additions = paths.Select(e=>new Tile(e)).ToArray();
        foreach(var entry in paths) RemoveTemporary(entry);
        Items.InsertRange(index,additions);
        ShowIndex(index);
        for(int i=0;i<additions.Length;i++)
        {
            var tile = additions[i];
            tile.X = Slot(index+i);
            tile.Arrived = elapsed + Min(i,6)*.045;
        }
        Notify(paths.Length==1 ? "已添加  ·  "+paths[0].Label : $"已添加 {paths.Length} 项");
        Commit();
        return true;
    }

    public void DropSort(Point p)
    {
        if (!Sorting) return;
        SetTarget(p);
        if (!Options.AllowRemoval && (Fan?OutsideFan(p,80):(Abs(p.Y-Y)>83 || Abs(p.X-TrayX)>Width*.5+48)))
        {
            CancelEdit();
            return;
        }
        int source=From, target=Gap;
        bool remove=Removing;
        FinishEdit();
        if (remove) { Remove(source,Floating); return; }
        var tile=Items[source];
        Items.RemoveAt(source);
        Items.Insert(target,tile);
        Land(tile,Floating);
        ShowIndex(target);
        Commit();
    }

    private void Land(Tile tile,Point from)
    {
        tile.X = Fan ? FanIndex(from)*FanPitch : from.X-X;
        tile.Velocity = 0;
        tile.Arrived = elapsed;
    }

    public void Remove(int i,Point? from = null)
    {
        if (i<0 || i>=FixedCount || Editing) return;
        var tile=Items[i];
        undo.Push((tile.Entry,i));
        var area=IconRect(i);
        RemovedTile=tile;
        RemovedPos=from ?? new Point(area.X+area.Width*.5,area.Y+area.Height*.5);
        removedAt=elapsed;
        Items.RemoveAt(i);
        Notify("已从 Dock 移除");
        Commit();
    }

    public void Undo()
    {
        while (undo.TryPop(out var item))
        {
            if (Exists(item.Entry)) continue;
            RemoveTemporary(item.Entry);
            int i=Min(FixedCount,item.Index);
            Items.Insert(i,new Tile(item.Entry){Arrived=elapsed});
            ShowIndex(i);
            Notify("已恢复  ·  "+item.Entry.Label);
            Commit();
            return;
        }
        Notify("该项目已在 Dock 中");
    }

    // Also used by the settings preview. Do not Commit here: applying a
    // validated layout must never trigger another preferences save.
    public void AdoptLayout(DockEntry[] entries)
    {
        if (FixedEntries().SequenceEqual(entries)) return;
        if (Editing) CancelEdit();
        Pressed=None;
        RemovedTile=null;
        static string Target(DockEntry e) => e.Key ?? e.Path!;
        SetRunning([]);
        var previous=Items.ToDictionary(t=>Target(t.Entry),StringComparer.OrdinalIgnoreCase);
        if (undo.Count>0)
        {
            // Undo identifies the target, regardless of a custom label or icon.
            // Preserve earlier manual removals absent from both layouts in LIFO order.
            var managed=previous.Keys.Concat(entries.Select(Target)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var keep=undo.Where(item=>!managed.Contains(Target(item.Entry))).Reverse().ToArray();
            undo.Clear();
            foreach (var item in keep) undo.Push(item);
        }

        Items.Clear();
        int added=0;
        foreach (var entry in entries)
        {
            if (!previous.TryGetValue(Target(entry),out var tile) || tile.Entry.Artwork!=entry.Artwork)
                tile=new Tile(entry) { Arrived=elapsed+Min(added++,5)*.035 };
            else if(tile.Entry!=entry) tile.Entry=entry;
            Items.Add(tile);
        }
        RefreshLayout();
    }

    public double Arrival(int i) => Reduced ? 1 : Clamp((elapsed-Items[i].Arrived)/.44,0,1);

    private void AdvanceStrip(double dt)
    {
        double ease = Reduced || Open<=0 ? 1 : 1-Exp(-dt*20);
        width += (GoalWidth-width)*ease;
        offset += (GoalOffset-offset)*ease;
        if(Fan) AdvanceFan(ease);
        if(Editing)
        {
            Lift += (1-Lift)*ease;
            if(Sorting)
            {
                var x=Clamp(DragPoint.X,-Cx+44,Cx-44);
                var y=Clamp(DragPoint.Y+(Flip?1:-1)*22,-Cy+42,Cy-42);
                if(Fan)
                {
                    x=Clamp(DragPoint.X+CornerSign.X*7,-FanHalf+45,FanHalf-45);
                    y=Clamp(DragPoint.Y+CornerSign.Y*11,-FanHalf+45,FanHalf-45);
                }
                Tilt+=(Clamp((x-Floating.X)*.25,-12,12)-Tilt)*ease;
                Floating += (new Point(x,y)-Floating)*(Reduced?1:1-Exp(-dt*39));
            }
            int side = !Removing && Open>.85 && Abs(DragPoint.X-TrayX)>Width*.5-32
                       ? Sign(DragPoint.X-TrayX) : 0;
            if(Fan) side=Overflow && !Removing && Open>.85 ? FanScroll(DragPoint) : 0;
            if(side!=edge) { edge=side; nextScroll=elapsed+.38; }
            else if(side!=0 && elapsed>=nextScroll) { Scroll(side); nextScroll=elapsed+.24; }
        }
        if (Dissolve>=1) RemovedTile=null;

        // Analytic critically damped spring, independent of monitor refresh rate.
        const double omega=29;
        double decay=Exp(-omega*dt);
        for (int i=0;i<Items.Count;i++)
        {
            var tile=Items[i];
            int target=Destination(i);
            bool visible=target>=First && target<First+VisibleCount;
            double dest=Slot(Clamp(target,First-1,First+VisibleCount));
            if(double.IsNaN(tile.X) || Reduced || Open<=0 || (!visible && tile.Fade<.005))
            {
                tile.X=dest;
                tile.Velocity=0;
                tile.Fade=visible ? 1 : 0;
            }
            else
            {
                double error=tile.X-dest, impulse=tile.Velocity+omega*error;
                tile.X=dest+(error+impulse*dt)*decay;
                tile.Velocity=(tile.Velocity-omega*impulse*dt)*decay;
                tile.Fade+=((visible?1:0)-tile.Fade)*ease;
            }
        }
    }
}
