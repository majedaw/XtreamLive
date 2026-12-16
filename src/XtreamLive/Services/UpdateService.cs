using System.IO;
using System.Reflection;
using Velopack;
using Velopack.Sources;

namespace XtreamLive.Services;

/// <summary>
/// Auto-update through Velopack. Checks the release feed (GitHub Releases by default), downloads the new version
/// in the background (only the changed parts when a delta package exists), and installs it either right away
/// ("Restart now") or silently when the app is closed ("Later"). Never restarts by itself.
/// Only works for the installed app (from XtreamLive-Setup.exe); a loose exe just reports its version.
/// </summary>
public static class UpdateService
{
    /// <summary>Where releases are published unless the user sets another source in settings.</summary>
    public const string DefaultUrl = "https://github.com/majedaw/XtreamLive";

    private static UpdateManager? _manager;
    private static string? _managerUrl;
    private static bool _busy;

    /// <summary>The downloaded update waiting to be installed, if any.</summary>
    public static UpdateInfo? Pending { get; private set; }

    /// <summary>Raised (on a background thread) when an update has been downloaded and is ready.</summary>
    public static event Action<string>? Ready;

    public static string SourceUrl =>
        string.IsNullOrWhiteSpace(SettingsStore.Current.UpdateUrl) ? DefaultUrl : SettingsStore.Current.UpdateUrl!.Trim();

    public static string Version
    {
        get
        {
            try { if (Manager() is { IsInstalled: true } m && m.CurrentVersion is { } v) return v.ToString(); } catch { }
            var v2 = Assembly.GetExecutingAssembly().GetName().Version;
            return v2 is null ? "?" : $"{v2.Major}.{v2.Minor}.{v2.Build}";
        }
    }

    public static bool IsInstalled
    {
        get { try { return Manager()?.IsInstalled == true; } catch { return false; } }
    }

    public static string? PendingVersion => Pending?.TargetFullRelease.Version.ToString();

    private static UpdateManager? Manager()
    {
        var url = SourceUrl;
        if (url.Length == 0)
        {
            // No feed: still useful to know whether we're installed, using a feed that never answers.
            url = Path.Combine(Path.GetTempPath(), "XtreamLive-no-feed");
        }
        if (_manager is not null && _managerUrl == url) return _manager;
        IUpdateSource source = url.Contains("github.com", StringComparison.OrdinalIgnoreCase)
            ? new GithubSource(url, null, false)
            : url.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                ? new SimpleWebSource(url)
                : new SimpleFileSource(new DirectoryInfo(url));
        _manager = new UpdateManager(source);
        _managerUrl = url;
        return _manager;
    }

    /// <summary>
    /// Checks for an update and downloads it. Returns a short message for the user.
    /// Release information and packages are the only things requested; nothing about the user is sent.
    /// </summary>
    public static async Task<string> CheckAsync(CancellationToken ct = default)
    {
        if (_busy) return "Already checking for updates…";
        if (Pending is not null) return $"Version {PendingVersion} is ready to install.";
        var m = Manager();
        if (m is null || !m.IsInstalled) return $"You're running XtreamLive {Version} outside the installer, so it can't update itself. Install it with XtreamLive-Setup.exe.";
        if (SourceUrl.Length == 0) return "No update source is set. Add it under Settings → Updates → Update source.";

        _busy = true;
        try
        {
            var info = await m.CheckForUpdatesAsync();
            if (info is null) return $"You have the latest version ({Version}).";
            await m.DownloadUpdatesAsync(info, cancelToken: ct);
            Pending = info;
            Ready?.Invoke(PendingVersion ?? "");
            return $"Version {PendingVersion} is ready to install.";
        }
        catch (OperationCanceledException) { return "Update check cancelled."; }
        catch (Exception ex)
        {
            App.LogError(ex);
            return "Couldn't check for updates: " + ex.Message;
        }
        finally { _busy = false; }
    }

    /// <summary>Installs the downloaded update and restarts the app now.</summary>
    public static void ApplyAndRestart()
    {
        if (Pending is null || Manager() is not { } m) return;
        m.ApplyUpdatesAndRestart(Pending.TargetFullRelease);
    }

    /// <summary>"Later": the update installs silently once the app has exited (no restart).</summary>
    public static void ApplyOnExit()
    {
        try
        {
            if (Pending is null || Manager() is not { } m) return;
            m.WaitExitThenApplyUpdates(Pending.TargetFullRelease, silent: true, restart: false);
        }
        catch (Exception ex) { App.LogError(ex); }
    }
}
