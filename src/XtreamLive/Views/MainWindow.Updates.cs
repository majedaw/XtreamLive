using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using XtreamLive.Services;

namespace XtreamLive.Views;

/// <summary>Phase 5: background update checks and the Updates settings menu.</summary>
public partial class MainWindow
{
    private DispatcherTimer? _updateTimer;
    private static bool _updateAnnounced;

    private void StartUpdateChecks()
    {
        UpdateService.Ready -= OnUpdateReady;
        UpdateService.Ready += OnUpdateReady;
        if (_updateTimer is not null) return;
        // First check a minute after start (playback gets the bandwidth first), then every 6 hours.
        _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _updateTimer.Tick += async (_, _) =>
        {
            _updateTimer.Interval = TimeSpan.FromHours(6);
            if (SettingsStore.Current.AutoUpdate && UpdateService.IsInstalled && UpdateService.Pending is null)
                await UpdateService.CheckAsync();
        };
        _updateTimer.Start();
        if (UpdateService.Pending is not null) OnUpdateReady(UpdateService.PendingVersion ?? "");
    }

    private void StopUpdateChecks()
    {
        _updateTimer?.Stop();
        _updateTimer = null;
        UpdateService.Ready -= OnUpdateReady;
    }

    /// <summary>A quiet note only: the app never restarts on its own while you watch.</summary>
    private void OnUpdateReady(string version) => Ui(() =>
    {
        if (_updateAnnounced) return;
        _updateAnnounced = true;
        ShowToast($"XtreamLive {version} is ready. Restart from Settings → Updates, or it installs when you close the app.", 0xE896);
    });

    private MenuItem UpdatesMenu()
    {
        var s = SettingsStore.Current;
        string header = UpdateService.Pending is not null ? $"Updates ({UpdateService.PendingVersion} ready)" : "Updates";
        var m = new MenuItem { Header = header };
        m.Items.Add(new MenuItem { Header = $"XtreamLive {UpdateService.Version}", IsEnabled = false });
        m.Items.Add(new Separator());
        if (UpdateService.Pending is not null)
            m.Items.Add(Item($"Restart and install {UpdateService.PendingVersion}", RestartToUpdate));
        m.Items.Add(Item("Check for updates now", () => _ = CheckUpdatesNowAsync()));
        m.Items.Add(Item("Update automatically", () => { s.AutoUpdate = !s.AutoUpdate; SettingsStore.Save(); }, isChecked: s.AutoUpdate));
        m.Items.Add(Item("Update source…", SetUpdateSource));
        return m;
    }

    private async Task CheckUpdatesNowAsync()
    {
        ShowToast("Checking for updates…", 0xE895);
        var msg = await UpdateService.CheckAsync();
        _updateAnnounced = true; // the message below already says it
        if (UpdateService.Pending is not null)
        {
            if (MessageBox.Show(this, $"XtreamLive {UpdateService.PendingVersion} is ready.\n\nRestart now to install it?\n(Otherwise it installs when you close the app.)",
                    "Update ready", MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
                RestartToUpdate();
        }
        else MessageBox.Show(this, msg, "Updates", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void RestartToUpdate()
    {
        try
        {
            SettingsStore.Save();
            _player.Dispose(); // free the one stream connection before the restart
            UpdateService.ApplyAndRestart();
        }
        catch (Exception ex)
        {
            App.LogError(ex);
            MessageBox.Show(this, "Couldn't install the update: " + ex.Message, "Updates", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void SetUpdateSource()
    {
        var s = SettingsStore.Current;
        var url = InputDialog.Ask(this, "Update source",
            "Where new versions are published: a GitHub repository (https://github.com/owner/repo), a web folder URL, or a local folder.",
            s.UpdateUrl ?? UpdateService.DefaultUrl, "Save");
        if (url is null) return;
        s.UpdateUrl = string.IsNullOrWhiteSpace(url) ? null : url.Trim();
        SettingsStore.Save();
        ShowToast("Update source saved", 0xE73E);
    }
}
