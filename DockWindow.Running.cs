using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;

namespace DotDock;

internal sealed partial class DockWindow
{
    private int runningRequest;
    internal Func<DockEntry[]>? ReadRunningApps {get;init;}
    private DockEntry[] lastApps=[], shortcutLayout=[];
    private System.Collections.Generic.HashSet<string> shortcutTargets=new(StringComparer.OrdinalIgnoreCase);
    private double nextRunning, nextShortcuts;
    private bool scanning;
    private bool BusyWithItems=>tracking || State.Editing || flyout.IsOpen;

    private async void UpdateRunning(double now)
    {
        if(scanning || BusyWithItems) return;
        if(!State.Options.ShowRunningApps)
        {
            State.SetRunning([]);
            lastApps=[];
            return;
        }
        scanning=true;
        try
        {
            var entries=State.FixedEntries();
            var previous=lastApps;
            var apps=await Task.Run(()=>ReadRunningApps?.Invoke()??RunningApps.Read(previous));
            if(now>=nextShortcuts || !entries.SequenceEqual(shortcutLayout))
            {
                shortcutTargets=await ShellIcons.ShortcutTargetsAsync(entries);
                shortcutLayout=entries;
                nextShortcuts=now+30;
            }
            if(finished || suspended || BusyWithItems || !State.Options.ShowRunningApps ||
                !entries.SequenceEqual(State.FixedEntries())) return;
            lastApps=apps;
            State.SetRunning(apps.Where(app=>!RunningApps.Pinned(app,entries,shortcutTargets)).ToArray());
            DockPainter.PrepareVisible(State);
            nextRunning=now+1.5;
        }
        catch(Exception e) when(e is not OutOfMemoryException)
        {
            nextRunning=now+5;
            System.Diagnostics.Debug.WriteLine(e);
        }
        finally { scanning=false; }
    }

    private void OpenTile(int index)
    {
        var tile=State.Items[index];
        if(!tile.Temporary) Launch(tile.Entry);
        else if(!RunningApps.Activate(tile.Entry))
        {
            State.Notify("无法切换到该窗口");
            nextRunning=0;
        }
    }

    private async Task ShowRunningApps()
    {
        int request=++runningRequest;
        var menu=flyout.Running;
        var status=new MenuItem{Header="正在读取…",IsEnabled=false};
        // Keep a child in the menu throughout the refresh so WPF retains its submenu role.
        menu.Items.Insert(0,status);
        while(menu.Items.Count>1) menu.Items.RemoveAt(1);
        try
        {
            var entries=State.FixedEntries();
            var scan=Task.Run(ReadRunningApps??RunningApps.Read);
            var shortcuts=await ShellIcons.ShortcutTargetsAsync(entries);
            var apps=await scan;
            if(request!=runningRequest || !menu.IsSubmenuOpen) return;
            if(apps.Length==0) { status.Header="没有可添加的窗口应用"; return; }

            var rows=apps.Select(app=>{
                var icon=new Image{Width=24,Height=24};
                var row=new MenuItem{Header=app.Label,Icon=icon,ToolTip=app.Path,StaysOpenOnClick=true};
                void Update(bool pinned)
                {
                    row.InputGestureText=pinned?"已固定":"＋ 添加";
                    row.IsEnabled=!pinned;
                    AutomationProperties.SetName(row,app.Label+" "+row.InputGestureText);
                }
                Update(RunningApps.Pinned(app,entries,shortcuts));
                row.Click+=(_,_)=>{
                    if(State.PinEntry(app) || State.DesktopIndex(app.Path!)>=0) Update(true);
                };
                menu.Items.Add(row);
                return (icon,app);
            }).ToArray();
            menu.Items.Remove(status);
            foreach(var (icon,app) in rows)
            {
                if(request!=runningRequest) break;
                icon.Source=await DockPainter.GetImageAsync(new Tile(app));
            }
        }
        catch(Exception ex) when(ex is not OutOfMemoryException)
        {
            status.Header="读取失败，请重新打开";
        }
    }
}
