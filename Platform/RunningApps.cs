using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DotDock;

internal static class RunningApps
{
    // EnumWindows lists the frontmost window first, including minimized apps.
    private static Dictionary<uint,nint> Windows()
    {
        var processes=new Dictionary<uint,nint>();
        EnumWindows((window,_)=>{
            if(!IsWindowVisible(window) || GetWindowTextLengthW(window)==0) return true;
            uint style=GetWindowLongW(window,-20);
            const uint tool=0x80, noActivate=0x08000000, appWindow=0x40000;
            if((style&(tool|noActivate))!=0 || ((style&appWindow)==0 && GetWindow(window,4)!=0)) return true;
            if(DwmGetWindowAttribute(window,14,out int cloaked,4)>=0 && cloaked!=0) return true;
            GetWindowThreadProcessId(window,out uint pid);
            if(pid!=0 && pid!=Environment.ProcessId) processes.TryAdd(pid,window);
            return true;
        },0);

        return processes;
    }

    internal static bool Activate(DockEntry entry)
    {
        var buffer=new StringBuilder(32768);
        foreach(var (pid,window) in Windows())
        {
            using var process=OpenProcess(0x1000,false,pid);
            int length=buffer.Capacity;
            if(process.IsInvalid || !QueryFullProcessImageNameW(process,0,buffer.Clear(),ref length) ||
                !string.Equals(entry.Path,buffer.ToString(),StringComparison.OrdinalIgnoreCase)) continue;
            if(IsIconic(window)) ShowWindowAsync(window,9); // SW_RESTORE
            return SetForegroundWindow(window);
        }
        return false;
    }

    internal static DockEntry[] Read()=>Read([]);
    internal static DockEntry[] Read(DockEntry[] previous)
    {
        var apps=new List<DockEntry>();
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var buffer=new StringBuilder(32768);
        foreach(uint pid in Windows().Keys)
        {
            using var process=OpenProcess(0x1000,false,pid); // PROCESS_QUERY_LIMITED_INFORMATION
            if(process.IsInvalid) continue;
            int length=buffer.Capacity;
            if(!QueryFullProcessImageNameW(process,0,buffer.Clear(),ref length)) continue;
            string path=buffer.ToString();
            if(!path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)) continue;
            string name=Path.GetFileNameWithoutExtension(path);
            if(name.ToLowerInvariant() is "applicationframehost" or "shellexperiencehost" or
                "startmenuexperiencehost" or "searchhost" or "textinputhost" or "systemsettingsbroker" or
                "dllhost" or "rundll32" or "conhost" or "msedgewebview2") continue;

            // Store apps must be activated by their application ID, even after a version update.
            length=buffer.Capacity;
            string? appId=GetApplicationUserModelId(process,ref length,buffer.Clear())==0 ? buffer.ToString() : null;
            if(appId==null && path.Contains(@"\WindowsApps\",StringComparison.OrdinalIgnoreCase)) continue;
            if(!seen.Add(appId??path)) continue;
            var cached=Array.Find(previous,e=>e.Path==path && e.AppId==appId);
            if(cached!=null) { apps.Add(cached); continue; }
            string? label=null;
            try
            {
                if(ShellIcons.LocalAttributes(path)!=null)
                    label=FileVersionInfo.GetVersionInfo(path).FileDescription;
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { }
            apps.Add(new DockEntry(null,path,label,AppId:appId));
        }
        return DockEntry.Restore(apps.ToArray()).OrderBy(e=>e.Label,StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    internal static bool Pinned(DockEntry app,IEnumerable<DockEntry> entries,HashSet<string> shortcuts)
    {
        string? key=Path.GetFileName(app.Path)?.ToLowerInvariant() switch
        {
            "explorer.exe"=>"files", "notepad.exe"=>"notes", "windowsterminal.exe"=>"terminal",
            "systemsettings.exe"=>"settings", _=>null
        };
        return shortcuts.Contains(app.Path!) || entries.Any(e=>
            (key!=null && e.Key==key) ||
            (app.AppId!=null && string.Equals(e.AppId,app.AppId,StringComparison.OrdinalIgnoreCase)) ||
            string.Equals(e.Path,app.Path,StringComparison.OrdinalIgnoreCase));
    }

    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(nint window,int command);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
    private delegate bool WindowCallback(nint window,nint data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback,nint data);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern int GetWindowTextLengthW(nint window);
    [DllImport("user32.dll")] private static extern uint GetWindowLongW(nint window,int index);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint window,uint relation);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window,out uint pid);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint window,int attribute,out int value,int size);
    [DllImport("kernel32.dll")] private static extern SafeProcessHandle OpenProcess(uint access,bool inherit,uint pid);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process,uint flags,StringBuilder path,ref int length);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern int GetApplicationUserModelId(SafeProcessHandle process,ref int length,StringBuilder id);
}
