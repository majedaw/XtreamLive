using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using XtreamLive.Services;
using XtreamLive.Services.Sports;

namespace XtreamLive.Views;

/// <summary>One game/event row in the Sports Center list.</summary>
public sealed class EventRow : ObservableObject
{
    private static readonly Brush LiveBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44)));
    private static Brush Freeze(SolidColorBrush b) { b.Freeze(); return b; }
    private static Brush Res(string key) => (Brush)Application.Current.FindResource(key);

    public SportEvent Event { get; private set; }
    public EventRow(SportEvent ev) => Event = ev;

    public void Update(SportEvent ev)
    {
        bool stateChanged = ev.State != Event.State;
        Event = ev;
        OnPropertyChanged(string.Empty);
        if (stateChanged) OnPropertyChanged(nameof(State)); // live filtering: a game that just ended leaves the list
    }

    public EventState State => Event.State;
    public void RefreshMarks() { OnPropertyChanged(nameof(MarkIcon)); OnPropertyChanged(nameof(MarkTip)); OnPropertyChanged(nameof(AwayWeight)); OnPropertyChanged(nameof(HomeWeight)); }

    public string LeagueName => Event.League.Name;
    public int LeagueOrder => Array.IndexOf(SportsService.Catalog, Event.League);
    public DateTime StartUtc => Event.StartUtc;
    public string Title => Event.Title;

    public string TimeText => Event.State switch
    {
        EventState.Live => "LIVE",
        EventState.Final => "Final",
        EventState.Postponed => "Off",
        _ => Event.LocalTime,
    };
    public string StatusText => Event.State switch
    {
        EventState.Live or EventState.Final => Event.StatusText is "Final" or "FT" ? Event.LocalTime : Event.StatusText,
        EventState.Postponed => Event.StatusText,
        _ => Until(Event.StartUtc),
    };
    public Brush TimeBrush => Event.State == EventState.Live ? LiveBrush : Event.State == EventState.Final ? Res("MutedBrush") : Res("TextBrush");
    public Brush StatusBrush => Event.State == EventState.Live ? LiveBrush : Res("MutedBrush");

    private static string Until(DateTime start)
    {
        var t = start - DateTime.UtcNow;
        if (t <= TimeSpan.Zero) return "starting";
        if (t.TotalMinutes < 60) return $"in {(int)Math.Ceiling(t.TotalMinutes)} min";
        if (t.TotalHours < 12) return $"in {(int)t.TotalHours} h {t.Minutes:00}";
        return "";
    }

    public Visibility MatchVis => Event.IsMatch ? Visibility.Visible : Visibility.Collapsed;
    public Visibility SingleVis => Event.IsMatch ? Visibility.Collapsed : Visibility.Visible;
    public string? AwayName => Event.Away?.Name;
    public string? HomeName => Event.Home?.Name;
    public string? AwayLogo => Event.Away?.Logo;
    public string? HomeLogo => Event.Home?.Logo;
    public string? AwayScore => Event.State == EventState.Scheduled ? "" : Event.Away?.Score;
    public string? HomeScore => Event.State == EventState.Scheduled ? "" : Event.Home?.Score;
    public FontWeight AwayWeight => SportsAlertService.IsFollowed(Event.League, Event.Away) ? FontWeights.Bold : FontWeights.Normal;
    public FontWeight HomeWeight => SportsAlertService.IsFollowed(Event.League, Event.Home) ? FontWeights.Bold : FontWeights.Normal;
    public string TvText => string.Join(", ", Event.Broadcasts);
    public Visibility TvVis => Event.Broadcasts.Count > 0 ? Visibility.Visible : Visibility.Hidden;

    public string MarkIcon => SportsAlertService.HasReminder(Event) ? "" : SportsAlertService.InvolvesFollowed(Event) ? "" : "";
    public string? MarkTip => SportsAlertService.HasReminder(Event) ? "Reminder set" : SportsAlertService.InvolvesFollowed(Event) ? "A team you follow" : null;
}

/// <summary>
/// Sports Center: today's games for the leagues you pick, live scores, where to watch each one in your
/// channel list, reminders, followed teams.
/// </summary>
public partial class SportsWindow : Window
{
    private readonly EpgService _epg;
    private readonly Func<IReadOnlyList<ChannelGroup>> _channels;
    private readonly Func<string, string> _categoryName;
    private readonly Action<ChannelGroup> _watch;
    private readonly ObservableCollection<EventRow> _rows = new();
    private readonly ListCollectionView _view;
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromSeconds(60) };
    private DateTime _day = DateTime.Today;
    private string _filter = "all";
    private CancellationTokenSource? _loadCts, _matchCts;
    private EventRow? _selected;
    private string? _focusKey;

    public SportsWindow(EpgService epg, Func<IReadOnlyList<ChannelGroup>> channels, Func<string, string> categoryName,
                        Action<ChannelGroup> watch)
    {
        InitializeComponent();
        _epg = epg;
        _channels = channels;
        _categoryName = categoryName;
        _watch = watch;

        _view = (ListCollectionView)CollectionViewSource.GetDefaultView(_rows);
        _view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(EventRow.LeagueName)));
        _view.SortDescriptions.Add(new SortDescription(nameof(EventRow.LeagueOrder), ListSortDirection.Ascending));
        _view.SortDescriptions.Add(new SortDescription(nameof(EventRow.StartUtc), ListSortDirection.Ascending));
        _view.Filter = o => o is EventRow r && PassesFilter(r);
        _view.IsLiveFiltering = true;
        _view.LiveFilteringProperties.Add(nameof(EventRow.State));
        Events.ItemsSource = _view;

        _refresh.Tick += async (_, _) => { if (_day == DateTime.Today) await LoadAsync(quiet: true); };
        SportsAlertService.Instance.Changed += OnMarksChanged;
        Closed += (_, _) =>
        {
            _refresh.Stop();
            _loadCts?.Cancel();
            _matchCts?.Cancel();
            SportsAlertService.Instance.Changed -= OnMarksChanged;
        };
        Loaded += async (_, _) => { UpdateFilterButtons(); _refresh.Start(); await LoadAsync(); };
    }

    /// <summary>Opens on a given day and selects an event (from an alert).</summary>
    public void FocusEvent(SportEvent ev)
    {
        _focusKey = ev.Key;
        var day = ev.StartUtc.ToLocalTime().Date;
        if (day < DateTime.Today) day = DateTime.Today;
        if (day != _day || _rows.Count == 0) { _day = day; _ = LoadAsync(); }
        else SelectFocus();
    }

    private void SelectFocus()
    {
        if (_focusKey is null) return;
        var row = _rows.FirstOrDefault(r => r.Event.Key == _focusKey);
        if (row is null) return;
        _focusKey = null;
        if (!PassesFilter(row)) { _filter = "all"; UpdateFilterButtons(); _view.Refresh(); }
        Events.SelectedItem = row;
        Events.ScrollIntoView(row);
    }

    private static List<League> SelectedLeagues() =>
        (SettingsStore.Current.SportsLeagues ?? SportsService.DefaultLeagues.ToList())
        .Select(SportsService.Find).OfType<League>().ToList();

    // ------------------------------------------------------------------ loading

    private async Task LoadAsync(bool quiet = false)
    {
        _loadCts?.Cancel();
        var cts = _loadCts = new CancellationTokenSource();
        var day = _day;
        UpdateDayText();

        var leagues = SelectedLeagues();
        if (!quiet)
        {
            _rows.Clear();
            ShowDetails(null);
        }
        if (leagues.Count == 0)
        {
            ShowEmpty("Pick the sports and leagues you want to see.", showLeaguesButton: true);
            SubText.Text = "No leagues chosen";
            return;
        }

        // Show the games saved last time straight away (even from an earlier run), then update them in place.
        bool shownSaved = false;
        if (!quiet)
        {
            foreach (var league in leagues)
                foreach (var ev in SportsService.Instance.Saved(league, day) ?? new())
                    if (_rows.All(r => r.Event.Key != ev.Key)) { _rows.Add(new EventRow(ev)); shownSaved = true; }
            if (shownSaved) { UpdateEmpty(); SelectFocus(); }
        }

        int done = 0;
        bool updating = quiet || shownSaved;
        SubText.Text = updating ? Summary() + " · updating…" : $"Loading {leagues.Count} league{(leagues.Count == 1 ? "" : "s")}…";
        var seen = new HashSet<string>();
        var tasks = leagues.Select(async league =>
        {
            List<SportEvent> list;
            try { list = await SportsService.Instance.GetDayAsync(league, day, fresh: quiet && day == DateTime.Today, cts.Token); }
            catch (OperationCanceledException) { return; }
            catch { list = SportsService.Instance.Saved(league, day) ?? new(); }   // offline: keep what was saved
            if (cts.IsCancellationRequested) return;

            // Merge on the UI thread: update rows in place so selection and scroll stay put.
            foreach (var ev in list)
            {
                seen.Add(ev.Key);
                var row = _rows.FirstOrDefault(r => r.Event.Key == ev.Key);
                if (row is null) _rows.Add(new EventRow(ev));
                else row.Update(ev);
            }
            done++;
            SubText.Text = done >= leagues.Count ? Summary()
                : updating ? Summary() + " · updating…" : $"Loading… {done} of {leagues.Count}";
            if (!quiet) UpdateEmpty();
            SelectFocus();
        });
        await Task.WhenAll(tasks);
        if (cts.IsCancellationRequested) return;

        // Drop rows that disappeared (or belong to leagues no longer chosen).
        foreach (var gone in _rows.Where(r => !seen.Contains(r.Event.Key)).ToList()) _rows.Remove(gone);
        SubText.Text = Summary();
        UpdateEmpty();
        if (_selected is not null && _rows.Contains(_selected)) UpdateDetailsHeader(_selected.Event);
    }

    private string Summary()
    {
        int live = _rows.Count(r => r.Event.State == EventState.Live);
        int count = _rows.Count(r => Watchable(r.Event));
        return $"{count} game{(count == 1 ? "" : "s")} live or upcoming" + (live > 0 ? $" · {live} live now" : "") +
               (_day == DateTime.Today ? " · scores update every minute" : "");
    }

    /// <summary>Only games still to watch: running or upcoming. Finished and called-off games are hidden.</summary>
    private static bool Watchable(SportEvent ev) => ev.State is EventState.Live or EventState.Scheduled;

    private bool PassesFilter(EventRow r) => Watchable(r.Event) && _filter switch
    {
        "live" => r.Event.State == EventState.Live,
        "mine" => SportsAlertService.HasReminder(r.Event) || SportsAlertService.InvolvesFollowed(r.Event),
        _ => true,
    };

    private void UpdateEmpty()
    {
        if (_view.Count > 0) { EmptyPanel.Visibility = Visibility.Collapsed; return; }
        if (!_rows.Any(r => Watchable(r.Event)))
            ShowEmpty(SubText.Text.StartsWith("Loading") ? "Loading…"
                : _rows.Count > 0 ? "All of this day's games in your leagues have finished.\nTry tomorrow (Ctrl+→)."
                : "No games on this day in your leagues.", false);
        else
            ShowEmpty(_filter == "live" ? "Nothing live right now." : "No games with your teams or reminders on this day.\nFollow a team with the ☆ next to its name.", false);
    }

    private void ShowEmpty(string text, bool showLeaguesButton)
    {
        EmptyText.Text = text;
        EmptyButton.Visibility = showLeaguesButton ? Visibility.Visible : Visibility.Collapsed;
        EmptyPanel.Visibility = Visibility.Visible;
    }

    private void UpdateDayText()
    {
        string name = _day == DateTime.Today ? "Today" : _day == DateTime.Today.AddDays(-1) ? "Yesterday"
                    : _day == DateTime.Today.AddDays(1) ? "Tomorrow" : _day.ToString("dddd");
        DayText.Text = $"{name}, {_day:d MMM}";
        TodayButton.Visibility = _day == DateTime.Today ? Visibility.Collapsed : Visibility.Visible;
        PrevDayButton.IsEnabled = _day > DateTime.Today;
    }

    private void OnMarksChanged()
    {
        foreach (var r in _rows) r.RefreshMarks();
        if (_filter == "mine") { _view.Refresh(); UpdateEmpty(); }
        if (_selected is not null) UpdateDetailsHeader(_selected.Event);
    }

    // ------------------------------------------------------------------ top bar

    // Past days only hold finished games, so the list starts at today.
    private void PrevDay_Click(object sender, RoutedEventArgs e) { if (_day <= DateTime.Today) return; _day = _day.AddDays(-1); _ = LoadAsync(); }
    private void NextDay_Click(object sender, RoutedEventArgs e) { _day = _day.AddDays(1); _ = LoadAsync(); }
    private void Today_Click(object sender, RoutedEventArgs e) { _day = DateTime.Today; _ = LoadAsync(); }
    private void Refresh_Click(object sender, RoutedEventArgs e) => _ = LoadAsync(quiet: true);

    private void Filter_Click(object sender, RoutedEventArgs e)
    {
        _filter = (string)((Button)sender).Tag;
        UpdateFilterButtons();
        _view.Refresh();
        UpdateEmpty();
    }

    private void UpdateFilterButtons()
    {
        foreach (var b in new[] { AllButton, LiveButton, MineButton })
        {
            bool on = (string)b.Tag == _filter;
            if (on) { b.SetResourceReference(BackgroundProperty, "AccentSoftBrush"); b.SetResourceReference(BorderBrushProperty, "AccentBrush"); }
            else { b.ClearValue(BackgroundProperty); b.ClearValue(BorderBrushProperty); }
        }
    }

    private void Leagues_Click(object sender, RoutedEventArgs e)
    {
        var s = SettingsStore.Current;
        var chosen = (s.SportsLeagues ?? SportsService.DefaultLeagues.ToList()).ToHashSet();
        bool changed = false;
        var menu = new ContextMenu { PlacementTarget = LeaguesButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };

        foreach (var sport in SportsService.Catalog.GroupBy(l => l.Sport))
        {
            var sub = new MenuItem { Header = sport.Key };
            foreach (var league in sport)
            {
                var mi = new MenuItem { Header = league.Name, IsCheckable = true, IsChecked = chosen.Contains(league.Id), StaysOpenOnClick = true };
                mi.Click += (_, _) =>
                {
                    if (mi.IsChecked) chosen.Add(league.Id); else chosen.Remove(league.Id);
                    changed = true;
                };
                sub.Items.Add(mi);
            }
            menu.Items.Add(sub);
        }

        if (s.FollowedTeams.Count > 0)
        {
            menu.Items.Add(new Separator());
            var follows = new MenuItem { Header = $"Teams you follow ({s.FollowedTeams.Count})" };
            foreach (var f in s.FollowedTeams.ToList())
            {
                var mi = new MenuItem { Header = $"Unfollow {f.Name}" };
                mi.Click += (_, _) =>
                {
                    var league = SportsService.Find(f.LeagueId);
                    if (league is not null) SportsAlertService.Instance.ToggleFollow(league, new Team(f.TeamId, f.Name, f.Name, "", f.Logo, null));
                };
                follows.Items.Add(mi);
            }
            menu.Items.Add(follows);
        }

        menu.Items.Add(new Separator());
        var alerts = new MenuItem { Header = "Score alerts for teams I follow", IsCheckable = true, IsChecked = s.SportsScoreAlerts };
        alerts.Click += (_, _) => { s.SportsScoreAlerts = alerts.IsChecked; SettingsStore.Save(); };
        menu.Items.Add(alerts);
        var remind = new MenuItem { Header = "Remind me" };
        foreach (int m in new[] { 0, 5, 10, 15, 30 })
        {
            var mi = new MenuItem { Header = m == 0 ? "At start time" : $"{m} minutes before", IsCheckable = true, IsChecked = s.ReminderMinutes == m };
            mi.Click += (_, _) => { s.ReminderMinutes = m; SettingsStore.Save(); };
            remind.Items.Add(mi);
        }
        menu.Items.Add(remind);

        menu.Closed += (_, _) =>
        {
            if (!changed) return;
            s.SportsLeagues = SportsService.Catalog.Where(l => chosen.Contains(l.Id)).Select(l => l.Id).ToList();
            SettingsStore.Save();
            _ = LoadAsync();
        };
        menu.IsOpen = true;
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Close(); e.Handled = true; }
        else if (e.Key == Key.F5) { _ = LoadAsync(quiet: true); e.Handled = true; }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Left) { PrevDay_Click(this, e); e.Handled = true; }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Right) { NextDay_Click(this, e); e.Handled = true; }
    }

    // ------------------------------------------------------------------ details

    private void Events_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Events.SelectedItem is EventRow row) ShowDetails(row);
    }

    private void ShowDetails(EventRow? row)
    {
        _selected = row;
        _matchCts?.Cancel();
        if (row is null)
        {
            Details.Visibility = Visibility.Collapsed;
            PickText.Visibility = Visibility.Visible;
            return;
        }
        PickText.Visibility = Visibility.Collapsed;
        Details.Visibility = Visibility.Visible;
        UpdateDetailsHeader(row.Event);
        _ = FindChannelsAsync(row.Event);
    }

    private static readonly LogoConverter LogoConv = new();
    private static ImageSource? Logo(string? url) => LogoConv.Convert(url, typeof(ImageSource), null, System.Globalization.CultureInfo.CurrentCulture) as ImageSource;

    private void UpdateDetailsHeader(SportEvent ev)
    {
        DLeague.Text = ev.League.Name.ToUpperInvariant();
        string day = ev.StartUtc.ToLocalTime().Date == DateTime.Today ? "Today" : ev.StartUtc.ToLocalTime().ToString("ddd d MMM");
        DWhen.Text = ev.State switch
        {
            EventState.Live => $"LIVE · {ev.StatusText}",
            EventState.Final => $"Final · {day} {ev.LocalTime}",
            EventState.Postponed => ev.StatusText,
            _ => $"{day} at {ev.LocalTime}",
        };
        DWhen.Foreground = ev.State == EventState.Live ? new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44)) : (Brush)FindResource("Text2Brush");

        if (ev.IsMatch)
        {
            DBoard.Visibility = Visibility.Visible;
            DTitle.Visibility = Visibility.Collapsed;
            bool scores = ev.State != EventState.Scheduled;
            DAwayLogo.Source = Logo(ev.Away!.Logo);
            DHomeLogo.Source = Logo(ev.Home!.Logo);
            DAwayName.Text = ev.Away.Name;
            DHomeName.Text = ev.Home.Name;
            DAwayScore.Text = scores ? ev.Away.Score : "";
            DHomeScore.Text = scores ? ev.Home.Score : "";
            SetFollowButton(DAwayFollow, ev.League, ev.Away);
            SetFollowButton(DHomeFollow, ev.League, ev.Home);
        }
        else
        {
            DBoard.Visibility = Visibility.Collapsed;
            DTitle.Visibility = Visibility.Visible;
            DTitle.Text = ev.Title;
        }

        DVenue.Text = ev.Venue ?? "";
        DVenue.Visibility = string.IsNullOrEmpty(ev.Venue) ? Visibility.Collapsed : Visibility.Visible;
        DTv.Text = ev.Broadcasts.Count > 0 ? "TV: " + string.Join(", ", ev.Broadcasts) : "";
        DTv.Visibility = ev.Broadcasts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        bool canRemind = ev.State == EventState.Scheduled && ev.StartUtc > DateTime.UtcNow;
        RemindButton.Visibility = canRemind ? Visibility.Visible : Visibility.Collapsed;
        bool on = SportsAlertService.HasReminder(ev);
        RemindText.Text = on ? "Reminder on" : "Remind me";
        RemindIcon.Text = on ? "" : "";
        if (on) RemindButton.SetResourceReference(BorderBrushProperty, "AccentBrush"); else RemindButton.ClearValue(BorderBrushProperty);
    }

    private static void SetFollowButton(Button b, League league, Team t)
    {
        bool f = SportsAlertService.IsFollowed(league, t);
        b.Content = f ? "" : "";
        b.ToolTip = f ? $"Unfollow {t.Name}" : $"Follow {t.Name}: reminders for every game, score alerts";
        if (f) b.Foreground = new SolidColorBrush(Color.FromRgb(0xFA, 0xCC, 0x15)); else b.ClearValue(ForegroundProperty);
    }

    private void FollowAway_Click(object sender, RoutedEventArgs e)
    {
        if (_selected?.Event is { Away: { } t } ev) SportsAlertService.Instance.ToggleFollow(ev.League, t);
    }

    private void FollowHome_Click(object sender, RoutedEventArgs e)
    {
        if (_selected?.Event is { Home: { } t } ev) SportsAlertService.Instance.ToggleFollow(ev.League, t);
    }

    private void Remind_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is null) return;
        SportsAlertService.Instance.ToggleReminder(_selected.Event);
    }

    private async Task FindChannelsAsync(SportEvent ev)
    {
        _matchCts?.Cancel();
        var cts = _matchCts = new CancellationTokenSource();
        var channels = _channels();
        var matches = await Task.Run(() => ChannelMatcher.Find(ev, channels, _categoryName), cts.Token);
        if (cts.IsCancellationRequested) return;
        ShowMatches(matches);

        if (ev.State == EventState.Final) { ChannelsStatus.Text = ""; return; }
        ChannelsStatus.Text = "Checking channel guides…";
        try
        {
            var better = await ChannelMatcher.CheckGuidesAsync(ev, matches, _epg, cts.Token);
            if (cts.IsCancellationRequested) return;
            ShowMatches(better);
        }
        catch (OperationCanceledException) { return; }
        ChannelsStatus.Text = "";
    }

    private void ShowMatches(List<ChannelMatch> matches)
    {
        Channels.ItemsSource = matches;
        NoChannels.Visibility = matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ChannelsStatus.Text = matches.Count > 0 ? $"{matches.Count} found" : "";
    }

    private void WatchChannel_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ChannelMatch m }) _watch(m.Channel);
    }

    private void Channels_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (Channels.SelectedItem is ChannelMatch m) _watch(m.Channel);
    }
}
