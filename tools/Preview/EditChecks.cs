using System;
using System.Linq;
using System.Text.Json;
using System.Windows;
using DotDock;

internal static partial class Preview
{
    private static void EditChecks()
    {
        void Test(bool valid,string part) { if(!valid) throw new Exception(part); }
        var defaults=DockEntry.Defaults();
        Test(defaults.Length==7 && DockEntry.Restore([defaults[0],new("desktop",null),..defaults.Skip(1)]).SequenceEqual(defaults),"remove legacy desktop switch");
        var s=new Motion([..defaults,new(null,@"C:\Demo\extra.lnk")]) {Pinned=true};
        var p=new Point(0,0);
        void Run(int n) { for(int i=0;i<n;i++) s.Step(.016,p); }
        Run(50);
        var paths=DockEntry.FromPaths([@"C:\Demo\Editor.lnk",@"C:\Demo\work\",@"C:\Demo\readme.md",@"C:\DEMO\WORK", "bad"]);
        Test(paths.Length==3,"dedup");
        var temporary=new Motion([]);
        DockEntry[]? persisted=null;
        temporary.Changed+=entries=>persisted=entries;
        temporary.SetRunning(paths);
        Test(temporary.Slot(0)>0 && persisted==null,"running only on right");
        temporary.BeginSort(0,p);
        Test(!temporary.Sorting,"cannot reorder temporary apps");
        temporary.BeginReceive([paths[1]],new Point(260,0));
        Test(temporary.DropFiles() && temporary.FixedCount==1 && temporary.Items.Count==3 &&
            persisted?.Length==1 && persisted[0]==paths[1],"drop pins without duplicate");
        temporary.Remove(0);
        temporary.SetRunning(paths);
        temporary.Undo();
        Test(temporary.FixedCount==1 && temporary.Items.Count==3 && temporary.Items[0].Entry==paths[1],"undo with temporary icons");
        temporary.SetRunning([]);
        Test(temporary.Items.Count==1 && temporary.Items[0].Entry==paths[1],"pinned stays after exit");
        s.BeginReceive(paths,p);
        Run(16);
        Test(s.Gap==4 && s.Items.Count==8,"preview gap");
        s.CancelEdit();
        Test(s.Items.Count==8 && !s.Editing,"cancel incoming");
        s.BeginReceive(paths,p);
        Run(10);
        Test(s.DropFiles() && s.Items.Count==11 && s.Items[4].Entry.Label=="Editor","drop order");
        s.BeginReceive(paths,p);
        Test(!s.DropFiles() && s.Items.Count==11,"duplicate drop");
        Run(35);
        var dest=new Point(s.Slot(10),0);
        s.BeginSort(4,dest);
        Run(6);
        s.DropSort(dest);
        Test(s.Items[10].Entry==paths[0],"move to end");
        Run(22);
        s.BeginSort(10,new Point(-240,0));
        s.CancelEdit();
        Test(s.Items[10].Entry==paths[0],"cancel reorder");
        s.BeginSort(10,p);
        s.DropSort(new Point(0,-117));
        Test(s.Items.Count==10 && s.CanUndo,"drag out");
        s.Undo();
        Test(s.Items.Count==11 && s.Items[10].Entry==paths[0],"undo");
        s.BeginReceive(DockEntry.FromPaths(Enumerable.Range(0,40).Select(i=>@"C:\Demo\file"+i)),p);
        s.DropFiles();
        Run(32);
        Test(s.Overflow && s.MoreRight,"overflow");
        var first=s.Items[0];
        s.BeginSort(0,new Point(s.Width/2-4,1));
        Run(125);
        Test(s.First>0,"edge scroll");
        s.Scroll(100);
        s.DropSort(new Point(s.Width/2-6,1));
        Test(!s.MoreRight && s.Items[^1]==first,"drag past viewport");
        s.Scroll(-100);
        Run(40);
        Test(s.First==0 && s.Hit(new Point(s.Slot(0),0))==0,"scroll back");
        var prefs=new Preferences { Entries=s.Items.Select(t=>t.Entry).ToArray() };
        var restored=new Motion(JsonSerializer.Deserialize<Preferences>(JsonSerializer.Serialize(prefs))!.Entries);
        Test(restored.Items.Select(t=>t.Entry).SequenceEqual(prefs.Entries),"persistence");
        while(s.Items.Count>0) s.Remove(0);
        Run(40);
        Test(s.Items.Count==0 && !s.Overflow && s.Hit(p)==Motion.Core,"empty");
        s.BeginReceive(paths,p);
        s.DropFiles();
        s.AdoptLayout([..s.Items.Select(t=>t.Entry),..DockEntry.Defaults()]);
        Run(40);
        Test(s.Items.Count==10 && s.Items[0].Entry==paths[0],"refill");
        foreach (int n in Enumerable.Range(0,19))
        {
            var entries=DockEntry.FromPaths(Enumerable.Range(0,n).Select(i=>@"D:\folder\"+i));
            foreach(int anchor in new[]{-405,0,405})
            {
                s=new Motion(entries) { Pinned=true, Flip=true, Anchor=new Point(anchor,-10) };
                if(anchor==0) s.AvailableHalf=310;
                Run(52);
                Test(Math.Abs(s.TrayX)+s.Width/2<=s.AvailableHalf+.01,"screen edge");
                for(int i=0;i<s.VisibleCount;i++)
                    Test(s.Hit(new Point(s.X+s.Slot(i),s.Y))==i,$"slot {i} of {n}");
            }
        }
        Console.WriteLine("Drop, reorder, removal, undo, scroll, persistence and adaptive layout passed.");
    }
}
