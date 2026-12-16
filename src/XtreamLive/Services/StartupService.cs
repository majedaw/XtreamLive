using System.IO;
using Microsoft.Win32;

namespace XtreamLive.Services;

/// <summary>"Start with Windows" via the current user's Run key (no admin rights needed).</summary>
public static class StartupService
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "XtreamLive";

    private static string Command => $"\"{LaunchPath}\" --autostart";

    /// <summary>
    /// The exe to start. When installed by the setup the app lives in "...\XtreamLive\current\" and a launcher
    /// "...\XtreamLive\XtreamLive.exe" always starts the newest version, so point at the launcher.
    /// </summary>
    private static string LaunchPath
    {
        get
        {
            var exe = Environment.ProcessPath ?? "";
            var dir = Path.GetDirectoryName(exe);
            if (dir is not null && string.Equals(Path.GetFileName(dir), "current", StringComparison.OrdinalIgnoreCase))
            {
                var root = Path.GetDirectoryName(dir);
                var launcher = root is null ? null : Path.Combine(root, Path.GetFileName(exe));
                if (launcher is not null && File.Exists(launcher)) return launcher;
            }
            return exe;
        }
    }

    public static bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string s && s.Length > 0;
        }
    }

    public static void SetEnabled(bool on)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
        if (on) key.SetValue(ValueName, Command);
        else key.DeleteValue(ValueName, throwOnMissingValue: false);
    }

    /// <summary>If enabled, make sure it points at this exe (the app may have been moved).</summary>
    public static void RefreshPath()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key?.GetValue(ValueName) is string s && s.Length > 0 && s != Command) key.SetValue(ValueName, Command);
        }
        catch { }
    }
}
