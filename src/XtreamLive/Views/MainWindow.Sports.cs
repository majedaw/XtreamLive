using System.Windows;
using XtreamLive.Services;
using XtreamLive.Services.Sports;

namespace XtreamLive.Views;

/// <summary>Phase 4: Sports Center window, reminders and score alerts.</summary>
public partial class MainWindow
{
    private SportsWindow? _sports;

    private void Sports_Click(object sender, RoutedEventArgs e) => OpenSports();

    private string CategoryName(string id) => _lastCategories.FirstOrDefault(c => c.Id == id)?.Name ?? "";

    private void OpenSports(SportEvent? focus = null)
    {
        if (_pip) SetPip(false);
        if (_tvMode) SetTvMode(false);
        if (_fullscreen) SetFullscreen(false);
        if (_sports is not { IsVisible: true })
        {
            // _all already respects the country filter and the parental lock.
            _sports = new SportsWindow(_epg, () => _all, CategoryName, WatchFromSports) { Owner = this };
            _sports.Closed += (_, _) => _sports = null;
            _sports.Show();
        }
        else
        {
            if (_sports.WindowState == WindowState.Minimized) _sports.WindowState = WindowState.Normal;
            _sports.Activate();
        }
        if (focus is not null) _sports.FocusEvent(focus);
    }

    private void WatchFromSports(ChannelGroup g)
    {
        _playContext = _all.Where(x => x.CategoryId == g.CategoryId).ToList();
        Watch(g);
        if (_shown.Contains(g)) { ChannelList.SelectedItem = g; ChannelList.ScrollIntoView(g); }
    }

    // --------------------------------------------------------------- alerts

    private void StartSportsAlerts()
    {
        SportsAlertService.Instance.Alert -= OnSportsAlert;
        SportsAlertService.Instance.Alert += OnSportsAlert;
        SportsAlertService.Instance.Start();
    }

    private void StopSportsAlerts()
    {
        SportsAlertService.Instance.Alert -= OnSportsAlert;
        SportsAlertService.Instance.Stop();
    }

    private void OnSportsAlert(SportsAlert alert) =>
        AlertWindow.Show(alert, WatchAlert, a => { if (a.Event is { } ev) OpenSports(ev); else OpenSports(); });

    /// <summary>"Watch" on an alert: play the obvious channel, or open the Sports Center on the game to choose one.</summary>
    private void WatchAlert(SportsAlert alert)
    {
        if (alert.Event is not { } ev) { OpenSports(); return; }
        var matches = ChannelMatcher.Find(ev, _all, CategoryName);
        var best = matches.FirstOrDefault();
        if (best is { Score: >= 90 } && (matches.Count == 1 || matches[1].Score < best.Score))
        {
            Activate();
            WatchFromSports(best.Channel);
            ShowToast($"{SportsAlertService.Describe(ev)} on {best.Channel.DisplayName}", 0xE7FC);
        }
        else
        {
            OpenSports(ev);
        }
    }
}
