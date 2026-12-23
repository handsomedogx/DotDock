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
    internal Func<DockEntry[]> ReadRunningApps {get;init;}=RunningApps.Read;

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
            var entries=State.Items.Select(t=>t.Entry).ToArray();
            var scan=Task.Run(ReadRunningApps);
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
