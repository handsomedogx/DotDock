using System;
using System.IO;
using System.Security;
using Microsoft.Win32;

namespace DotDock;

internal sealed class StartupRegistration(string keyPath = @"Software\Microsoft\Windows\CurrentVersion\Run")
{
    private const string Name = "DotDock";

    public bool TryRead(out string? command)
    {
        command = null;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(keyPath);
            var value = key?.GetValue(Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (value == null) return true;
            if (key!.GetValueKind(Name) != RegistryValueKind.String) return false;
            command = (string)value;
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException)
        {
            return false;
        }
    }

    public bool TryWrite(string? command)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(keyPath);
            if (command == null) key.DeleteValue(Name, false);
            else key.SetValue(Name, command, RegistryValueKind.String);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException)
        {
            return false;
        }
    }

    public static string? Command
    {
        get
        {
            string? exe = Environment.ProcessPath;
            if (exe == null) return null;
            if (string.Equals(Path.GetFileName(exe), "dotnet.exe", StringComparison.OrdinalIgnoreCase))
                exe = Path.Combine(AppContext.BaseDirectory, "DotDock.exe");
            return File.Exists(exe) ? $"\"{exe}\"" : null;
        }
    }
}
