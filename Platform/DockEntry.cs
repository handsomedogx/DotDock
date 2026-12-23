using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;
using FilePath = System.IO.Path;

namespace DotDock;

internal sealed record DockEntry(string? Key, string? Path, string? Alias = null, string? Artwork = null,
    int Size = 100, bool Reflect = true, string? AppId = null)
{
    private static readonly Dictionary<string, string> BuiltIns = new()
    {
        ["files"] = "文件资源管理器",
        ["web"] = "浏览器",
        ["photos"] = "照片",
        ["music"] = "音乐",
        ["notes"] = "记事本",
        ["terminal"] = "终端",
        ["settings"] = "系统设置"
    };

    private static readonly char[] InvalidChars = [.. FilePath.GetInvalidPathChars(), '"', '<', '>', '*', '?'];

    [JsonIgnore]
    public string Label => CleanAlias(Alias) ?? OriginalLabel;

    [JsonIgnore]
    public string OriginalLabel
    {
        get
        {
            if (Key != null) return BuiltIns.GetValueOrDefault(Key, "");
            if (Path == null) return "";
            string name = FilePath.GetFileName(Path);
            if (name.Length == 0) return Path;
            if (FilePath.GetExtension(name).ToLowerInvariant() is ".lnk" or ".url" or ".exe" or ".appref-ms")
            {
                string stem = FilePath.GetFileNameWithoutExtension(name);
                if (stem.Length > 0) return stem;
            }
            return name;
        }
    }

    public static DockEntry[] Defaults() =>
        BuiltIns.Keys.Select(key => new DockEntry(key, null)).ToArray();

    public static DockEntry[] Restore(DockEntry[]? saved) =>
        saved == null ? Defaults() : Collect(saved);

    public static DockEntry[] FromPaths(IEnumerable<string> paths) =>
        Collect(paths.Select(path => new DockEntry(null, path)));

    private static string? CleanAlias(string? alias)
    {
        string? text = alias?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        if (text.Length <= 50) return text;
        // Do not split a supplementary character at the label limit.
        return text[..(char.IsHighSurrogate(text[49]) ? 49 : 50)].TrimEnd();
    }

    private static DockEntry[] Collect(IEnumerable<DockEntry> entries)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var items = new List<DockEntry>();
        foreach (var entry in entries)
        {
            string? path = null;
            if (entry is { Key: string key, Path: null })
            {
                if (!BuiltIns.ContainsKey(key) || !seen.Add(key)) continue;
            }
            else if (entry is { Key: null, Path: string raw })
            {
                path = Normalize(raw);
                if (path == null || !seen.Add(path)) continue;
            }
            else continue;

            items.Add(entry with
            {
                Path = path,
                AppId = path!=null && entry.AppId is {Length:>0 and <=130} id && id.Contains('!') &&
                    id.All(c=>char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or '!') ? id : null,
                Alias = CleanAlias(entry.Alias),
                Artwork = entry.Artwork is string art && CustomIcon.IsSupported(art) ? art : null,
                Size = Math.Clamp(entry.Size, 70, 110)
            });
        }
        return items.ToArray();
    }

    // Drag events and preference loading run on the UI thread. Do not stat
    // files or resolve shortcuts here. A volume may be offline or removable.
    private static string? Normalize(string raw)
    {
        if (!FilePath.IsPathFullyQualified(raw)) return null;
        string path = raw.Replace('/', '\\');
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
            path = @"\\" + path[8..];
        else if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
            path = path[4..];

        if (!FilePath.IsPathFullyQualified(path) || path.IndexOfAny(InvalidChars) >= 0 ||
            path.AsSpan(2).Contains(':')) return null;
        if (path.StartsWith(@"\\", StringComparison.Ordinal))
        {
            int serverEnd = path.IndexOf('\\', 2);
            if (serverEnd < 3 || serverEnd + 1 >= path.Length || path[serverEnd + 1] == '\\' ||
                path.StartsWith(@"\\.\", StringComparison.Ordinal)) return null;
        }
        try
        {
            return FilePath.TrimEndingDirectorySeparator(FilePath.GetFullPath(path));
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    public bool Launch()
    {
        if (Key != null) return Path == null && DesktopShell.Launch(Key);
        if (Path == null || Normalize(Path) is not string target) return false;
        try
        {
            if(AppId!=null)
            {
                var activate=new ProcessStartInfo(FilePath.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"));
                activate.ArgumentList.Add(@"shell:AppsFolder\"+AppId);
                using var request=Process.Start(activate);
                return request!=null;
            }
            if(!FilePath.Exists(target)) return false;
            var start = new ProcessStartInfo
            {
                FileName = target,
                UseShellExecute = true,
                ErrorDialog = false
            };
            if (target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                start.WorkingDirectory = FilePath.GetDirectoryName(target);
            using var process = Process.Start(start);
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException
                                   or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }
}
