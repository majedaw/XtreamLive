using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using XtreamLive.Models;
using XtreamLive.Services;

namespace XtreamLive.Views;

public partial class MainWindow : Window, INotifyPropertyChanged
{
    private sealed record CategoryItem(string Id, string Name, int Count)
    {
        public string Icon { get; init; } = "";
        public System.Windows.Media.Brush IconBrush { get; init; } = MutedIconBrush;
    }
    private sealed record HiddenItem(string Id, string Name);

    private const string AllId = "__all";
    private const string FavId = "__fav";
    private const string RecentId = "__recent";
    private const string GroupPrefix = "__grp:";
    private static bool IsPseudo(string id) => id.StartsWith("__", StringComparison.Ordinal);

    private static readonly System.Windows.Media.Brush MutedIconBrush = Frozen(0x8A, 0x91, 0x9A, 0xFF);
    private static readonly System.Windows.Media.Brush StarBrush = Frozen(0xFA, 0xCC, 0x15, 0xFF);
    private static readonly string IconStar = Glyph(0xE734);
    private static readonly string IconStarFilled = Glyph(0xE735);
    private const int MaxRecent = 30;

    // Segoe Fluent / MDL2 icon glyphs (built from code points so file encoding can never break them)
    private static readonly string IconPlay = Glyph(0xE768);
    private static readonly string IconPause = Glyph(0xE769);
    private static readonly string IconVolume = Glyph(0xE767);
    private static readonly string IconMute = Glyph(0xE74F);
    private static readonly string IconFullscreen = Glyph(0xE740);
    private static readonly string IconExitFullscreen = Glyph(0xE73F);
    private static string Glyph(int codePoint) => ((char)codePoint).ToString();

    private const string Dot = " · ";      // " · "
    private const string Ellipsis = "…";   // "…"

    private readonly XtreamClient _client;
    private readonly PlayerService _player;
    private AccountInfo? _account;

    private List<ChannelGroup> _groupsAll = new();      // every channel from the provider
    private List<LiveCategory> _lastCategories = new();
    private List<CategoryItem> _categoryItems = new();
    private string _selectedCategoryId = SettingsStore.Current.LastCategoryId ?? AllId;
    private bool _suppressCategoryEvents;
    private List<CountryItem> _countryItems = new();
    private bool _suppressCountryEvents;

    private List<ChannelGroup> _all = new();            // after the country filter
    private List<ChannelGroup> _shown = new();
    private List<ChannelGroup> _playContext = new();   // list used for channel up/down
    private ChannelGroup? _playing;
    private ChannelGroup? _previous;

    private Dictionary<string, ChannelGroup> _byKey = new(StringComparer.Ordinal);
    private readonly EpgService _epg;
    private readonly DispatcherTimer _guideTimer, _selectedGuideTimer, _digitTimer, _sleepTimer, _uiTimer, _tvHideTimer;
    private EpgItem? _nowProgram;
    private string _digits = "";
    private DateTime? _sleepAt;
    private bool _sleepWarned;
    private bool _resumeDone;

    private readonly DispatcherTimer _searchTimer;
    private bool _loading;
    private bool _syncingVolume;

    // Our own audio state. VLC rebuilds its audio output on every channel switch and forgets
    // mute, so we keep the truth here and re-apply it each time a stream starts.
    private bool _muted;
    private int _volume = 80;

    // fullscreen state
    private bool _fullscreen;
    private WindowState _stateBeforeFullscreen;
    private GridLength _catWidth, _chanWidth;
    private readonly DispatcherTimer _fsHideTimer;
    private Point _lastMouse;

    public event PropertyChangedEventHandler? PropertyChanged;

    private bool _showCategoryInList;
    /// <summary>Show each channel's category under its name (search results and "All channels").</summary>
    public bool ShowCategoryInList
    {
        get => _showCategoryInList;
        set { if (_showCategoryInList != value) { _showCategoryInList = value; OnChanged(); } }
    }

    private void OnChanged([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public MainWindow(XtreamClient client, AccountInfo? account)
    {
        InitializeComponent();
        DataContext = this;

        _client = client;
        _account = account;
        _player = new PlayerService(client, account?.AllowedFormats);
        _player.Status += s => Ui(() => ShowStatus(s));
        _player.Started += (g, v) => Ui(() => OnStarted(g, v));
        _player.InfoChanged += info => Ui(() => SetQualityText(info));
        _player.Failed += msg => Ui(() => OnFailed(msg));
        _player.ReplayEnded += () => Ui(OnReplayEnded);
        _player.RecordingStopped += path => Ui(() => OnRecordingSaved(path));

        _searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
        _searchTimer.Tick += (_, _) => { _searchTimer.Stop(); UpdateChannelList(); };

        _fsHideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _fsHideTimer.Tick += (_, _) => HideFullscreenControlsIfIdle();

        ChannelGroup.UseCleanNames = SettingsStore.Current.CleanNames;
        StartupService.RefreshPath();

        _epg = new EpgService(client);
        _guideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _guideTimer.Tick += (_, _) => _ = UpdateGuideAsync();
        _guideTimer.Start();
        _selectedGuideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _selectedGuideTimer.Tick += (_, _) => { _selectedGuideTimer.Stop(); _ = UpdateSelectedGuideAsync(); };
        _digitTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.6) };
        _digitTimer.Tick += (_, _) => CommitDigits();
        _sleepTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        _sleepTimer.Tick += async (_, _) => await SleepTickAsync();
        _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _uiTimer.Tick += (_, _) => UpdatePlaybackUi();
        _uiTimer.Start();
        _tvHideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        _tvHideTimer.Tick += (_, _) => HideTvPanel();

        Loaded += OnLoaded;
        Closing += OnClosing;
        Loaded += (_, _) => StartSportsAlerts();
        Loaded += (_, _) => StartUpdateChecks();
    }

    private void Ui(Action a)
    {
        if (Dispatcher.CheckAccess()) a();
        else Dispatcher.BeginInvoke(a);
    }

    // =============================================================== loading

    // VLC's video window is a basic Windows control that paints itself light gray when no video is drawn,
    // and it ignores background colors. So while nothing is playing we cover it with our own navy layer
    // (the overlay sits on top of the video); once video starts the layer turns clear again.
    private static readonly System.Windows.Media.Brush VideoCover = Frozen(0x0E, 0x1A, 0x2E, 0xFF);
    private static readonly System.Windows.Media.Brush VideoClear = Frozen(0, 0, 0, 0x01); // near-transparent: still catches clicks

    private static System.Windows.Media.Brush Frozen(byte r, byte g, byte b, byte a)
    {
        var br = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(a, r, g, b));
        br.Freeze();
        return br;
    }

    private void SetVideoCovered(bool covered) => Overlay.Background = covered ? VideoCover : VideoClear;

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        SetVideoCovered(true); // nothing playing yet
        Overlay.MouseWheel += Overlay_MouseWheel;

        _volume = Math.Clamp(SettingsStore.Current.Volume, 0, 100);
        ApplyAudio();
        SyncVolumeUi(_volume);

        if (_account is not null) ShowAccount();

        // Fast startup: show the saved list immediately, then refresh in the background.
        var cache = SettingsStore.LoadCache(_client.BaseUrl, _client.Username);
        if (cache is not null)
        {
            ApplyData(cache);
            ConnText.Text = $"Saved list from {cache.SavedUtc.ToLocalTime():g}{Dot}updating{Ellipsis}";
            TryResume(final: false);
        }
        else
        {
            ShowListMessage("Loading channels" + Ellipsis);
        }

        ChannelList.Focus();
        await RefreshAsync();
    }

    /// <summary>The video overlay lives in its own little window; make keys work there too.</summary>
    private void Overlay_Loaded(object sender, RoutedEventArgs e)
    {
        var w = Window.GetWindow(Overlay);
        if (w is not null && w != this)
        {
            w.PreviewKeyDown -= Window_PreviewKeyDown;
            w.PreviewKeyDown += Window_PreviewKeyDown;

            // Clicking the on-video controls must not pull focus away from the main window
            // (that focus ping-pong made clicks feel slow / get lost).
            var hwnd = new System.Windows.Interop.WindowInteropHelper(w).Handle;
            if (hwnd != IntPtr.Zero)
            {
                const int GWL_EXSTYLE = -20, WS_EX_NOACTIVATE = 0x08000000;
                var style = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
                SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(style | WS_EX_NOACTIVATE));
            }
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    private async Task RefreshAsync()
    {
        if (_loading) return;
        _loading = true;
        RefreshButton.IsEnabled = false;
        ConnText.Text = _all.Count > 0 ? "Updating channel list" + Ellipsis : "Connecting" + Ellipsis;

        try
        {
            _account = await _client.LoginAsync();
            ShowAccount();
            _player.SetAllowedFormats(_account.AllowedFormats);

            var catsTask = _client.GetLiveCategoriesAsync();
            var streamsTask = _client.GetLiveStreamsAsync();
            await Task.WhenAll(catsTask, streamsTask);

            var data = new ChannelCacheData { SavedUtc = DateTime.UtcNow, Categories = catsTask.Result, Streams = streamsTask.Result };
            ApplyData(data);
            _ = Task.Run(() => SettingsStore.SaveCache(_client.BaseUrl, _client.Username, data));
            ConnText.Text = $"Connected{Dot}updated {DateTime.Now:t}";
            TryResume(final: true);
        }
        catch (XtreamException ex) when (ex.IsAccountProblem)
        {
            // Saved login no longer works (password changed, expired...). Back to sign-in.
            App.ShowLogin(ex.Message);
            Close();
        }
        catch (XtreamException ex)
        {
            if (_all.Count == 0)
            {
                ShowListMessage(ex.Message + "\n\nPress Refresh (top right) to try again.");
                ConnText.Text = "Not connected";
            }
            else
            {
                ConnText.Text = $"Offline{Dot}showing your saved channel list";
            }
            if (_account is null) AccountText.Text = "Not connected";
        }
        finally
        {
            _loading = false;
            RefreshButton.IsEnabled = true;
        }
    }

    private void ShowAccount()
    {
        if (_account is null) return;
        AccountText.Text = $"{_account.Status}{Dot}expires {_account.ExpiryText}";
        AccountText.Foreground = (System.Windows.Media.Brush)FindResource("SuccessBrush");
        AccountPill.Background = (System.Windows.Media.Brush)FindResource("SuccessSoftBrush");
    }

    private void ApplyData(ChannelCacheData data)
    {
        _lastCategories = data.Categories.GroupBy(c => c.Id).Select(g => g.First()).ToList();
        var names = _lastCategories.ToDictionary(c => c.Id, c => c.Name);

        _groupsAll = ChannelGrouper.Group(data.Streams, names); // also sets each channel's country tag

        BuildCountryItems();
        RebuildFiltered();
    }

    /// <summary>Applies the country filter and hidden categories, then rebuilds categories and the channel list.</summary>
    private void RebuildFiltered()
    {
        var s = SettingsStore.Current;
        var allowed = s.AllowedCountries?.ToHashSet();
        var hidden = s.HiddenCategories.ToHashSet();
        // Parental lock: locked categories vanish everywhere (lists, search, favorites, recent, guide, resume).
        var locked = ParentalService.Active
            ? _lastCategories.Where(c => ParentalService.IsLockedCategory(c.Id, c.Name)).Select(c => c.Id).ToHashSet()
            : new HashSet<string>();
        _all = allowed is null && hidden.Count == 0 && locked.Count == 0
            ? _groupsAll
            : _groupsAll.Where(g => (allowed is null || allowed.Contains(g.Country)) && !hidden.Contains(g.CategoryId)
                                    && !locked.Contains(g.CategoryId)).ToList();

        _byKey = new Dictionary<string, ChannelGroup>(StringComparer.Ordinal);
        foreach (var g in _groupsAll)
            if (!locked.Contains(g.CategoryId)) _byKey.TryAdd(g.Key, g);
        if (_previous is not null && locked.Contains(_previous.CategoryId)) _previous = null;
        if (_playing is not null && locked.Contains(_playing.CategoryId))
        {
            _playing.IsPlaying = false;
            _playing = null;
            _playContext = new();
            PlayingTitle.Text = "Nothing playing";
            PlayingSub.Text = "";
            ClearGuide();
            _ = StopPlaybackAsync("Locked channel closed");
        }
        var favs = s.Favorites.ToHashSet();
        foreach (var g in _groupsAll) g.IsFavorite = favs.Contains(g.Key);

        // Keep the playing channel marked (and its object current) after a refresh.
        if (_playing is not null)
        {
            var match = _groupsAll.FirstOrDefault(g => g.Key == _playing.Key);
            if (match is not null)
            {
                match.IsPlaying = true;
                _playing = match;
                _playContext = _all.Where(g => g.CategoryId == match.CategoryId).ToList();
            }
        }
        if (_previous is not null) _previous = _byKey.GetValueOrDefault(_previous.Key) ?? _previous;

        RebuildCategories(refreshList: false);
        UpdateChannelList();
        UpdateFavButton();
    }

    /// <summary>Rebuilds the category column: All, Favorites, Recent, your groups, then the provider's categories.</summary>
    private void RebuildCategories(bool refreshList)
    {
        var s = SettingsStore.Current;
        var counts = _all.GroupBy(g => g.CategoryId).ToDictionary(g => g.Key, g => g.Count());

        var items = new List<CategoryItem>
        {
            new(AllId, "All channels", _all.Count) { Icon = Glyph(0xE8FD) },
            new(FavId, "Favorites", Resolve(s.Favorites).Count) { Icon = IconStarFilled, IconBrush = StarBrush },
        };
        int recent = Resolve(s.Recent).Count;
        if (recent > 0) items.Add(new(RecentId, "Recently watched", recent) { Icon = Glyph(0xE81C) });
        foreach (var cg in s.CustomGroups)
            items.Add(new(GroupPrefix + cg.Id, cg.Name, Resolve(cg.Keys).Count) { Icon = Glyph(0xE8B7) });
        items.AddRange(_lastCategories
            .Where(c => counts.ContainsKey(c.Id))
            .Select(c => new CategoryItem(c.Id, c.Name, counts[c.Id])));

        _categoryItems = items;
        if (!items.Any(c => c.Id == _selectedCategoryId)) _selectedCategoryId = AllId;
        ApplyCategorySearch();
        UpdateHiddenButton();
        if (refreshList) UpdateChannelList();
    }

    /// <summary>Channel keys → channels that still exist (the provider may have removed some).</summary>
    private List<ChannelGroup> Resolve(IEnumerable<string> keys) =>
        keys.Select(k => _byKey.GetValueOrDefault(k)).OfType<ChannelGroup>().Distinct().ToList();

    private CustomGroup? GroupFor(string categoryId) =>
        categoryId.StartsWith(GroupPrefix, StringComparison.Ordinal)
            ? SettingsStore.Current.CustomGroups.FirstOrDefault(g => GroupPrefix + g.Id == categoryId)
            : null;

    // =============================================================== country filter

    public sealed partial class CountryItem : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
    {
        public required string Code { get; init; }
        public required string Label { get; init; }
        public required int Count { get; init; }
        public string CountText => Count.ToString("N0");
        public Action? Changed { get; set; }

        [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
        private bool _isChecked;

        partial void OnIsCheckedChanged(bool value) => Changed?.Invoke();
    }

    private void BuildCountryItems()
    {
        var allowed = SettingsStore.Current.AllowedCountries?.ToHashSet();
        _countryItems = _groupsAll
            .GroupBy(g => g.Country)
            .Select(g => new CountryItem
            {
                Code = g.Key,
                Label = CountryDetector.Label(g.Key,
                    g.Select(x => x.CategoryName).Distinct().Take(6).Concat(g.Select(x => x.RawName).Take(3))),
                Count = g.Count(),
                IsChecked = allowed is null || allowed.Contains(g.Key),
            })
            .OrderBy(c => c.Code.Length == 0)          // "No country tag" last
            .ThenByDescending(c => c.Count)
            .ToList();
        foreach (var c in _countryItems) c.Changed = OnCountryToggled;
        ApplyCountrySearch();
        UpdateCountryButtonText();
    }

    private void OnCountryToggled()
    {
        if (_suppressCountryEvents) return;
        var checkedCodes = _countryItems.Where(c => c.IsChecked).Select(c => c.Code).ToList();
        // Everything ticked = no filter (new countries the provider adds later will show too).
        SettingsStore.Current.AllowedCountries = checkedCodes.Count == _countryItems.Count ? null : checkedCodes;
        SettingsStore.Save();
        CountryError.Visibility = checkedCodes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateCountryButtonText();
        RebuildFiltered();
    }

    private void SetAllCountries(bool value)
    {
        _suppressCountryEvents = true;
        foreach (var c in _countryItems) c.IsChecked = value;
        _suppressCountryEvents = false;
        OnCountryToggled();
    }

    private void UpdateCountryButtonText()
    {
        var allowed = SettingsStore.Current.AllowedCountries;
        if (allowed is null) { CountryButtonText.Text = "Countries: all"; return; }
        if (allowed.Count == 0) { CountryButtonText.Text = "Countries: none"; return; }
        var codes = allowed.Select(c => c.Length == 0 ? "Other" : c).ToList();
        CountryButtonText.Text = "Countries: " + string.Join(", ", codes.Take(3)) + (codes.Count > 3 ? $" +{codes.Count - 3}" : "");
    }

    private void ApplyCountrySearch()
    {
        var q = CountrySearchBox.Text.Trim().ToLowerInvariant();
        CountryList.ItemsSource = q.Length == 0 ? _countryItems : _countryItems.Where(c => c.Label.ToLowerInvariant().Contains(q)).ToList();
    }

    private void CountryButton_Click(object sender, RoutedEventArgs e)
    {
        CountrySearchBox.Text = "";
        ApplyCountrySearch();
        CountryPopup.IsOpen = true;
        CountrySearchBox.Focus();
    }

    private void CountrySearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyCountrySearch();
    private void CountryAll_Click(object sender, RoutedEventArgs e) => SetAllCountries(true);
    private void CountryNone_Click(object sender, RoutedEventArgs e) => SetAllCountries(false);

    private void CountryDone_Click(object sender, RoutedEventArgs e)
    {
        if (!_countryItems.Any(c => c.IsChecked)) { CountryError.Visibility = Visibility.Visible; return; }
        CountryPopup.IsOpen = false;
    }

    private void CountryPopup_Closed(object? sender, EventArgs e)
    {
        // Never leave the user with an empty app.
        if (_countryItems.Count > 0 && !_countryItems.Any(c => c.IsChecked)) SetAllCountries(true);
        CountryError.Visibility = Visibility.Collapsed;
    }

    // =============================================================== category search

    private void CategorySearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyCategorySearch();

    private void ApplyCategorySearch()
    {
        var q = CategorySearchBox.Text.Trim().ToLowerInvariant();
        var items = q.Length == 0
            ? _categoryItems
            : _categoryItems.Where(c => c.Id == AllId || c.Name.ToLowerInvariant().Contains(q)).ToList();

        _suppressCategoryEvents = true;
        CategoryList.ItemsSource = items;
        CategoryList.SelectedItem = items.FirstOrDefault(c => c.Id == _selectedCategoryId);
        _suppressCategoryEvents = false;
    }

    // =============================================================== lists

    private void CategoryList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressCategoryEvents || CategoryList.SelectedItem is not CategoryItem c) return;
        _selectedCategoryId = c.Id;
        SettingsStore.Current.LastCategoryId = c.Id;
        bool userPicked = CategoryList.IsKeyboardFocusWithin || CategoryList.IsMouseOver;
        if (userPicked && SearchBox.Text.Length > 0)
        {
            // Picking a category ends the search.
            SearchBox.Text = "";
            _searchTimer.Stop();
        }
        UpdateChannelList();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _searchTimer.Stop();
        _searchTimer.Start();
    }

    private void UpdateChannelList()
    {
        var query = SearchBox.Text.Trim().ToLowerInvariant();
        IEnumerable<ChannelGroup> source;

        if (query.Length > 0)
        {
            // Search always covers ALL categories.
            var terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            source = _all.Where(g => terms.All(t => g.SearchText.Contains(t)));
            ShowCategoryInList = true;
        }
        else
        {
            source = ChannelsFor(_selectedCategoryId);
            ShowCategoryInList = IsPseudo(_selectedCategoryId);
        }

        var selected = ChannelList.SelectedItem as ChannelGroup;
        _shown = source.ToList();
        for (int i = 0; i < _shown.Count; i++) _shown[i].Number = i + 1;
        ChannelList.ItemsSource = _shown;
        if (selected is not null && _shown.Contains(selected)) ChannelList.SelectedItem = selected;

        if (_shown.Count == 0 && (_all.Count > 0 || _groupsAll.Count > 0))
            ShowListMessage(query.Length > 0 ? $"No channels match \"{SearchBox.Text.Trim()}\"" : EmptyCategoryMessage());
        else if (_all.Count > 0)
            ListMessage.Visibility = Visibility.Collapsed;

        var text = query.Length > 0 || _shown.Count != _all.Count
            ? $"{_all.Count:N0} channels{Dot}{_shown.Count:N0} shown"
            : $"{_all.Count:N0} channels";
        int hidden = _groupsAll.Count - _all.Count;
        if (hidden > 0) text += $"{Dot}{hidden:N0} hidden by country filter";
        CountText.Text = text;
        UpdateSelectedBar();
    }

    /// <summary>The channels of one entry in the category column (real category, Favorites, Recent or a group).</summary>
    private List<ChannelGroup> ChannelsFor(string catId)
    {
        var s = SettingsStore.Current;
        return catId switch
        {
            AllId => _all,
            FavId => Resolve(s.Favorites),
            RecentId => Resolve(s.Recent),
            _ when GroupFor(catId) is { } cg => Resolve(cg.Keys),
            _ => _all.Where(g => g.CategoryId == catId).ToList(),
        };
    }

    private string EmptyCategoryMessage() => _selectedCategoryId switch
    {
        FavId => "No favorites yet.\n\nRight-click a channel and choose \"Add to favorites\", or press Ctrl+D while watching.",
        RecentId => "Channels you watch will show up here.",
        _ when GroupFor(_selectedCategoryId) is { } cg =>
            $"\"{cg.Name}\" is empty.\n\nRight-click any channel and choose \"In group: {cg.Name}\" to add it.",
        _ => "No channels in this category",
    };

    private void ShowListMessage(string text)
    {
        ListMessage.Text = text;
        ListMessage.Visibility = Visibility.Visible;
    }

    private void ChannelList_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateSelectedBar();

    private void UpdateSelectedBar()
    {
        if (ChannelList.SelectedItem is ChannelGroup g && g != _playing)
        {
            if (SelectedName.Text != g.DisplayName || SelectedBar.Visibility != Visibility.Visible)
            {
                SelectedName.Text = g.DisplayName;
                SelectedNow.Visibility = Visibility.Collapsed;
                _selectedGuideTimer.Stop();
                _selectedGuideTimer.Start(); // fetch "now on" once the selection settles
            }
            SelectedBar.Visibility = Visibility.Visible;
        }
        else SelectedBar.Visibility = Visibility.Collapsed;
    }

    private void ChannelList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // Only react when the double-click is on an item (not the scrollbar).
        if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(ChannelList, d) is ListBoxItem { DataContext: ChannelGroup g })
            Watch(g);
    }

    private void Watch_Click(object sender, RoutedEventArgs e)
    {
        if (ChannelList.SelectedItem is ChannelGroup g) Watch(g);
    }

    private void NowPlaying_Click(object sender, MouseButtonEventArgs e)
    {
        if (_playing is null) return;
        SearchBox.Text = "";
        _searchTimer.Stop();
        CategorySearchBox.Text = "";
        _selectedCategoryId = _categoryItems.Any(c => c.Id == _playing.CategoryId) ? _playing.CategoryId : AllId;
        ApplyCategorySearch();
        UpdateChannelList();
        SelectAndFocus(_playing);
    }

    private void SelectAndFocus(ChannelGroup g)
    {
        ChannelList.SelectedItem = g;
        ChannelList.ScrollIntoView(g);
        ChannelList.UpdateLayout();
        (ChannelList.ItemContainerGenerator.ContainerFromItem(g) as ListBoxItem)?.Focus();
    }

    // =============================================================== playback

    /// <summary>Switch to a channel. Browsing/searching never calls this - only Watch/Enter/double-click/keys.</summary>
    private async void Watch(ChannelGroup group, EpgItem? replay = null)
    {
        _resumeDone = true; // the user (or resume) picked something: don't auto-resume later
        if (replay is null && group == _playing && !_player.IsStopped && !_player.IsReplay) return;

        if (_playing is not null && _playing != group)
        {
            _previous = _playing;
            _playing.IsPlaying = false;
        }
        _playing = group;
        group.IsPlaying = true;
        _playContext = _shown.Contains(group) ? _shown.ToList() : _all.Where(g => g.CategoryId == group.CategoryId).ToList();
        SettingsStore.Current.LastChannelKey = group.Key;

        RefreshPlayingTexts();
        PlayingSub.Text = group.CategoryName;
        NowPlayingBox.Visibility = Visibility.Visible;
        UpdateFavButton();
        ClearGuide();
        IdlePanel.Visibility = Visibility.Collapsed;
        SetQualityText("");
        SetPlayIcon(playing: true);
        SetVideoCovered(true); // navy while connecting, clear once video starts
        UpdateSelectedBar();
        if (_fullscreen) ShowFullscreenControls();

        if (replay is null) await _player.PlayAsync(group);
        else await _player.PlayReplayAsync(group, replay);
    }

    private void OnStarted(ChannelGroup g, ChannelVariant v)
    {
        if (_playing is null || g.Key != _playing.Key) return; // stale event
        StatusOverlay.Visibility = Visibility.Collapsed;
        SetQualityText(v.QualityLabel);
        SetPlayIcon(playing: true);
        SetVideoCovered(false);
        UpdatePlaybackUi();
        if (_player.IsReplay)
        {
            PlayingSub.Text = $"Replay{Dot}{_player.ReplayItem?.Title}{Dot}{_player.ReplayItem?.StartUtc.ToLocalTime():ddd t}";
            ClearGuide();
            return;
        }
        PlayingSub.Text = g.CategoryName;
        AddRecent(g);
        _ = UpdateGuideAsync();
    }

    private void RefreshPlayingTexts()
    {
        if (_playing is null) return;
        PlayingTitle.Text = _playing.DisplayName;
        FsTitle.Text = _playing.DisplayName;
        NowPlayingName.Text = _playing.DisplayName;
    }

    /// <summary>Hands the wanted volume/mute to the player; applied in the background so the UI never waits.</summary>
    private void ApplyAudio() => _player.SetAudio(_volume, _muted);

    private void OnFailed(string message)
    {
        SetQualityText("");
        SetPlayIcon(playing: false);
        SetVideoCovered(true);
        ShowStatus(message);
    }

    private void ShowStatus(string text)
    {
        StatusOverlayText.Text = text;
        StatusOverlay.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        // Any message (connecting, reconnecting, stopped, error) means no live picture: keep it navy behind the text.
        if (!string.IsNullOrEmpty(text)) SetVideoCovered(true);
    }

    private void SetQualityText(string text)
    {
        QualityBadge.Text = text;
        FsQuality.Text = text;
    }

    private void SetPlayIcon(bool playing)
    {
        var icon = playing ? IconPause : IconPlay;
        PlayPauseButton.Content = icon;
        FsPlayPauseButton.Content = icon;
        PipPlayButton.Content = icon;
    }

    private void Step(int delta)
    {
        var list = _playContext.Count > 0 ? _playContext : _shown;
        if (list.Count == 0) return;
        if (_playing is null)
        {
            Watch(ChannelList.SelectedItem as ChannelGroup ?? list[0]);
            return;
        }
        int idx = list.IndexOf(_playing);
        if (idx < 0) idx = 0;
        var next = list[((idx + delta) % list.Count + list.Count) % list.Count];
        Watch(next);
        if (_shown.Contains(next)) { ChannelList.SelectedItem = next; ChannelList.ScrollIntoView(next); }
    }

    /// <summary>Space: pause / resume. Live TV keeps downloading while paused, so it continues where you left it.</summary>
    private async Task TogglePlayPause()
    {
        if (_player.IsStopped || _player.CurrentVariant is null)
        {
            if (_playing is not null)
            {
                IdlePanel.Visibility = Visibility.Collapsed;
                SetPlayIcon(playing: true);
                await _player.PlayAsync(_playing); // stopped: start live again
            }
            else if (ChannelList.SelectedItem is ChannelGroup g) Watch(g);
            return;
        }
        bool pause = !_player.IsPaused;
        _player.SetPaused(pause);
        SetPlayIcon(playing: !pause);
        UpdatePlaybackUi();
        if (_fullscreen) ShowFullscreenControls();
    }

    /// <summary>Stop completely (closes the provider connection).</summary>
    private async Task StopPlaybackAsync(string message)
    {
        await _player.StopAsync();
        SetPlayIcon(playing: false);
        SetVideoCovered(true);
        ShowStatus(message);
        UpdatePlaybackUi();
        if (_fullscreen) ShowFullscreenControls();
    }

    private void ToggleMute()
    {
        _muted = !_muted;
        ApplyAudio();
        UpdateMuteIcon();
    }

    private void UpdateMuteIcon()
    {
        var icon = _muted ? IconMute : IconVolume;
        MuteButton.Content = icon;
        FsMuteButton.Content = icon;
        PipMuteButton.Content = icon;
    }

    private void GoLastChannel()
    {
        if (_previous is not null) Watch(_previous);
    }

    private void Prev_Click(object sender, RoutedEventArgs e) => Step(-1);
    private void Next_Click(object sender, RoutedEventArgs e) => Step(1);
    private async void PlayPause_Click(object sender, RoutedEventArgs e) => await TogglePlayPause();
    private void Mute_Click(object sender, RoutedEventArgs e) => ToggleMute();
    private void LastChannel_Click(object sender, RoutedEventArgs e) => GoLastChannel();
    private void Fullscreen_Click(object sender, RoutedEventArgs e) => SetFullscreen(!_fullscreen);

    private void Volume_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded || _syncingVolume) return;
        int v = (int)Math.Round(e.NewValue);
        _volume = v;
        SettingsStore.Current.Volume = v;
        if (_muted && v > 0) { _muted = false; UpdateMuteIcon(); } // moving the slider unmutes
        ApplyAudio();
        SyncVolumeUi(v);
    }

    /// <summary>Keep both volume sliders (window + fullscreen) showing the same value.</summary>
    private void SyncVolumeUi(int v)
    {
        _syncingVolume = true;
        VolumeSlider.Value = v;
        FsVolumeSlider.Value = v;
        _syncingVolume = false;
        VolumeText.Text = $"{v}%";
    }

    private void Video_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_pip)
        {
            // Mini player: double-click goes back to the full window, otherwise drag it around.
            if (e.ClickCount == 2) { SetPip(false); return; }
            try { DragMove(); } catch { }
            return;
        }
        if (e.ClickCount == 2) SetFullscreen(!_fullscreen);
    }

    private void Overlay_PreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        // Safety net: if the overlay somehow got focus, give it back so keyboard shortcuts keep working.
        if (!IsActive) Dispatcher.BeginInvoke(() => { if (!IsActive) Activate(); }, DispatcherPriority.Background);
    }

    // =============================================================== fullscreen

    private void SetFullscreen(bool on)
    {
        if (on == _fullscreen) return;
        _fullscreen = on;
        var vis = on ? Visibility.Collapsed : Visibility.Visible;

        TopBar.Visibility = StatusBar.Visibility = vis;
        CategoryPanel.Visibility = ChannelPanel.Visibility = vis;
        Split1.Visibility = Split2.Visibility = vis;
        InfoPanel.Visibility = ControlsBar.Visibility = vis;

        if (on)
        {
            _catWidth = CatCol.Width; _chanWidth = ChanCol.Width;
            CatCol.MinWidth = ChanCol.MinWidth = 0;
            CatCol.Width = ChanCol.Width = new GridLength(0);
            VideoFrame.Margin = new Thickness(0);
            VideoFrame.CornerRadius = new CornerRadius(0);

            _stateBeforeFullscreen = WindowState;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Normal;   // needed so Maximized covers the taskbar
            WindowState = WindowState.Maximized;
            ShowFullscreenControls();
        }
        else
        {
            CatCol.Width = _catWidth; ChanCol.Width = _chanWidth;
            CatCol.MinWidth = 140; ChanCol.MinWidth = 220;
            VideoFrame.Margin = new Thickness(12, 12, 12, 8);
            VideoFrame.CornerRadius = new CornerRadius(6);

            WindowStyle = WindowStyle.SingleBorderWindow;
            ResizeMode = ResizeMode.CanResize;
            WindowState = _stateBeforeFullscreen;

            _fsHideTimer.Stop();
            FsTopBar.Visibility = FsControls.Visibility = Visibility.Collapsed;
            Overlay.Cursor = null;
        }

        var icon = on ? IconExitFullscreen : IconFullscreen;
        FullscreenButton.Content = icon;
        FsFullscreenButton.Content = icon;
    }

    /// <summary>Show the fullscreen controls; they hide again after 3 seconds without mouse movement.</summary>
    private void ShowFullscreenControls()
    {
        if (!_fullscreen) return;
        FsTopBar.Visibility = FsControls.Visibility = Visibility.Visible;
        Overlay.Cursor = null;
        _fsHideTimer.Stop();
        _fsHideTimer.Start();
    }

    private void HideFullscreenControlsIfIdle()
    {
        _fsHideTimer.Stop();
        if (!_fullscreen) return;
        // Keep them up while the mouse is on the controls, while stopped, or while one of their menus is open.
        if (FsControls.IsMouseOver || _player.IsStopped || _fsMenu is not null) { _fsHideTimer.Start(); return; }
        FsTopBar.Visibility = FsControls.Visibility = Visibility.Collapsed;
        Overlay.Cursor = Cursors.None;
    }

    private void Overlay_MouseMove(object sender, MouseEventArgs e)
    {
        if (_pip) { ShowPipBar(); return; }
        if (!_fullscreen) return;
        var p = e.GetPosition(Overlay);
        if (Math.Abs(p.X - _lastMouse.X) < 2 && Math.Abs(p.Y - _lastMouse.Y) < 2) return; // ignore jitter
        _lastMouse = p;
        ShowFullscreenControls();
    }

    // =============================================================== keyboard

    private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        bool inSearch = SearchBox.IsKeyboardFocusWithin;
        bool inChannels = ChannelList.IsKeyboardFocusWithin;
        bool inCategories = CategoryList.IsKeyboardFocusWithin;
        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;

        // TV mode and the mini player have their own remote-style keys.
        if (_tvMode && HandleTvKey(e)) { e.Handled = true; return; }
        if (_pip && e.Key == Key.Escape) { SetPip(false); e.Handled = true; return; }

        if (_fullscreen) ShowFullscreenControls();

        // Keys that work everywhere
        switch (e.Key)
        {
            case Key.F when ctrl:
                if (_fullscreen) SetFullscreen(false);
                Activate();
                SearchBox.Focus(); SearchBox.SelectAll();
                e.Handled = true; return;
            case Key.Escape:
                if (_fullscreen) SetFullscreen(false);
                else if (Keyboard.FocusedElement is TextBox box && box.Text.Length > 0) box.Text = "";
                e.Handled = true; return;
            case Key.PageUp: Step(-1); e.Handled = true; return;
            case Key.PageDown: Step(1); e.Handled = true; return;
            case Key.D when ctrl:
                // In the channel list: the selected channel; anywhere else: the one playing.
                var target = ChannelList.IsKeyboardFocusWithin && !_fullscreen ? ChannelList.SelectedItem as ChannelGroup ?? _playing : _playing;
                if (target is not null) ToggleFavorite(target);
                e.Handled = true; return;
        }

        // Typing in the category / country search boxes: don't treat letters as shortcuts.
        if (!inSearch && Keyboard.FocusedElement is TextBox otherBox && !_fullscreen)
        {
            if (otherBox == CategorySearchBox && (e.Key == Key.Down || e.Key == Key.Enter))
            {
                // Jump into the filtered category list (first real category).
                var first = (CategoryList.ItemsSource as IEnumerable<CategoryItem>)?.FirstOrDefault(c => c.Id != AllId);
                if (first is not null) { CategoryList.SelectedItem = first; CategoryList.UpdateLayout(); (CategoryList.ItemContainerGenerator.ContainerFromItem(first) as ListBoxItem)?.Focus(); }
                e.Handled = true;
            }
            else if (otherBox == CategorySearchBox && e.Key == Key.Escape) { CategorySearchBox.Text = ""; e.Handled = true; }
            return;
        }

        if (inSearch && !_fullscreen)
        {
            if (e.Key == Key.Down && _shown.Count > 0)
            {
                _searchTimer.Stop(); UpdateChannelList();
                if (_shown.Count > 0) SelectAndFocus(ChannelList.SelectedItem as ChannelGroup ?? _shown[0]);
                e.Handled = true;
            }
            else if (e.Key == Key.Enter)
            {
                _searchTimer.Stop(); UpdateChannelList();
                var g = ChannelList.SelectedItem as ChannelGroup ?? _shown.FirstOrDefault();
                if (g is not null) Watch(g);
                e.Handled = true;
            }
            return; // let the search box get all other keys
        }

        // Typing a channel number (0-9), Enter to jump right away.
        if (Keyboard.Modifiers == ModifierKeys.None && AddDigit(e.Key)) { e.Handled = true; return; }
        if (e.Key == Key.Enter && _digits.Length > 0) { CommitDigits(); e.Handled = true; return; }

        switch (e.Key)
        {
            case Key.Enter when inChannels && !_fullscreen && ChannelList.SelectedItem is ChannelGroup g:
                Watch(g); e.Handled = true; break;
            case Key.F:
            case Key.F11:
                SetFullscreen(!_fullscreen); e.Handled = true; break;
            case Key.Space:
                e.Handled = true; await TogglePlayPause(); break;
            case Key.M:
                ToggleMute(); e.Handled = true; break;
            case Key.S when !ctrl:
                e.Handled = true; await TakeScreenshotAsync(); break;
            case Key.X:
                e.Handled = true; await StopPlaybackAsync($"Stopped{Dot}press Space to go back to live"); break;
            case Key.Left when !inCategories:
                SeekBy(Keyboard.Modifiers == ModifierKeys.Shift ? -60 : -10); e.Handled = true; break;
            case Key.Right when !inCategories:
                SeekBy(Keyboard.Modifiers == ModifierKeys.Shift ? 60 : 10); e.Handled = true; break;
            case Key.L:
                GoLive(); e.Handled = true; break;
            case Key.R when !ctrl:
                ToggleRecording(); e.Handled = true; break;
            case Key.C when !ctrl:
                e.Handled = true; await SaveClipAsync(); break;
            case Key.A when !ctrl:
                ShowTracksMenu(_fullscreen ? FsTracksButton : TracksButton); e.Handled = true; break;
            case Key.G:
                OpenGuide(); e.Handled = true; break;
            case Key.E when !ctrl:
                OpenSports(); e.Handled = true; break;
            case Key.P:
                SetPip(!_pip); e.Handled = true; break;
            case Key.T:
                SetTvMode(!_tvMode); e.Handled = true; break;
            case Key.Back:
                GoLastChannel(); e.Handled = true; break;
            case Key.Up when _fullscreen || (!inChannels && !inCategories):
                Step(-1); e.Handled = true; break;
            case Key.Down when _fullscreen || (!inChannels && !inCategories):
                Step(1); e.Handled = true; break;
        }
    }

    // =============================================================== account

    private void Refresh_Click(object sender, RoutedEventArgs e) => _ = RefreshAsync();

    private void SignOut_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Sign out of this account? Your saved password and channel list will be removed from this PC.",
                "Sign out", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        SettingsStore.ClearLogin();
        App.ShowLogin();
        Close();
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        StopSportsAlerts();
        StopUpdateChecks();
        _fsHideTimer.Stop();
        _guideTimer.Stop();
        _sleepTimer.Stop();
        SettingsStore.Save();
        _player.Dispose();
    }

    // =============================================================== video engine + screenshots

    private void Video_HandleReady(IntPtr hwnd)
    {
        try
        {
            _player.Initialize(hwnd);
        }
        catch (Exception ex)
        {
            App.LogError(ex);
            ShowStatus("The video engine could not start: " + ex.Message);
        }
    }

    private DispatcherTimer? _toastTimer;

    private void ShowToast(string text, int icon = 0xE722)
    {
        ToastIcon.Text = Glyph(icon);
        ToastText.Text = text;
        ToastBox.Visibility = Visibility.Visible;
        _toastTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        _toastTimer.Stop();
        _toastTimer.Tick -= ToastTimer_Tick;
        _toastTimer.Tick += ToastTimer_Tick;
        _toastTimer.Start();
    }

    private void ToastTimer_Tick(object? sender, EventArgs e)
    {
        _toastTimer?.Stop();
        ToastBox.Visibility = Visibility.Collapsed;
    }

    private async Task TakeScreenshotAsync()
    {
        if (_player.IsStopped || _player.CurrentVariant is null)
        {
            ShowToast("Nothing playing to screenshot");
            return;
        }
        try
        {
            var path = await _player.TakeScreenshotAsync();
            ShowToast(path is not null ? "Screenshot saved to Pictures\\XtreamLive" : "Screenshot failed");
        }
        catch (Exception ex)
        {
            App.LogError(ex);
            ShowToast("Screenshot failed");
        }
    }

    private async void Screenshot_Click(object sender, RoutedEventArgs e) => await TakeScreenshotAsync();
}
