using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using XtreamLive.Services;

namespace XtreamLive.Views;

/// <summary>Phase 3 "power" features: pause live / rewind, recording, clips, tracks, replays, mini player, TV mode.</summary>
public partial class MainWindow
{
    private static readonly Brush RecordRed = Frozen(0xEF, 0x44, 0x44, 0xFF);

    // =============================================================== live / paused / behind indicator

    private static string Clock(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
    }

    /// <summary>Refreshes the LIVE/PAUSED badge, the "go live" button, REC timer and replay progress (every second).</summary>
    private void UpdatePlaybackUi()
    {
        bool active = _player.CurrentVariant is not null && !_player.IsStopped;

        // "Go live" button
        foreach (var b in new[] { LiveButton, FsLiveButton })
        {
            if (!active || _player.IsReplay) { b.Visibility = Visibility.Collapsed; continue; }
            b.Visibility = Visibility.Visible;
            if (_player.IsTimeshifted)
            {
                b.Content = $"-{Clock(_player.SecondsBehindLive())}   GO LIVE";
                b.Background = (Brush)FindResource("AccentBrush");
                b.Foreground = Brushes.White;
                b.ToolTip = "You're watching behind live. Click (or press L) to jump back to live.";
            }
            else
            {
                b.Content = "● LIVE";
                b.Background = (Brush)FindResource("LiveSoftBrush");
                b.Foreground = (Brush)FindResource("LiveBrush");
                b.ToolTip = "You're watching live. Space pauses, Left arrow rewinds.";
            }
        }

        // Recording
        bool rec = _player.IsRecording;
        RecBadge.Visibility = rec ? Visibility.Visible : Visibility.Collapsed;
        if (rec) RecText.Text = "REC " + Clock((DateTime.UtcNow - _player.RecordingStartedUtc).TotalSeconds);
        foreach (var b in new[] { RecordButton, FsRecordButton })
        {
            if (rec) { b.Foreground = RecordRed; b.ToolTip = "Stop recording (R)"; }
            else { b.ClearValue(ForegroundProperty); b.ToolTip = "Record this channel (R)"; }
        }

        // Replay progress (uses the guide line)
        if (active && _player.IsReplay && _player.ReplayItem is { } item)
        {
            var (pos, dur) = _player.ReplayProgress();
            NowTitle.Text = item.Title;
            NowTime.Text = dur > 0 ? $"{Clock(pos)} / {Clock(dur)}" : Clock(pos);
            NowProgress.Value = dur > 0 ? Math.Clamp(pos / dur, 0, 1) : 0;
            NowProgress.Visibility = Visibility.Visible;
            NextRow.Visibility = Visibility.Collapsed;
            GuidePanel.Visibility = Visibility.Visible;
            FsNow.Text = $"Replay{Dot}{item.Title}";
            FsNow.Visibility = Visibility.Visible;
        }
    }

    private void SeekBy(double seconds)
    {
        if (_player.CurrentVariant is null) return;
        _player.Seek(seconds);
        if (seconds < 0) SetPlayIcon(playing: !_player.IsPaused);
        UpdatePlaybackUi();
        ShowToast(seconds < 0 ? $"Back {Math.Abs(seconds):0} seconds" : $"Forward {seconds:0} seconds", seconds < 0 ? 0xEB9E : 0xEB9D);
    }

    private void GoLive()
    {
        if (_player.CurrentVariant is null || _player.IsReplay) return;
        bool wasBehind = _player.IsTimeshifted;
        _player.GoLive();
        SetPlayIcon(playing: true);
        UpdatePlaybackUi();
        if (wasBehind) ShowToast("Back to live", 0xE768);
    }

    private void Back10_Click(object sender, RoutedEventArgs e) => SeekBy(-10);
    private void Fwd10_Click(object sender, RoutedEventArgs e) => SeekBy(10);
    private void GoLive_Click(object sender, RoutedEventArgs e) => GoLive();
    private async void Stop_Click(object sender, RoutedEventArgs e) =>
        await StopPlaybackAsync($"Stopped{Dot}press Space to go back to live");

    private void Overlay_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_pip)
        {
            // Mini player: the wheel makes it bigger / smaller (keeps 16:9).
            double w = Math.Clamp(Width + (e.Delta > 0 ? 48 : -48), 256, 1280);
            double right = Left + Width, bottom = Top + Height;
            Width = w;
            Height = Math.Round(w * 9 / 16);
            Left = right - Width;
            Top = bottom - Height;
        }
        else
        {
            // Over the video: the wheel changes the volume.
            int v = Math.Clamp(_volume + (e.Delta > 0 ? 5 : -5), 0, 100);
            VolumeSlider.Value = v;
            ShowToast($"Volume {v}%", v == 0 ? 0xE74F : 0xE767);
        }
        e.Handled = true;
    }

    private void OnReplayEnded()
    {
        SetPlayIcon(playing: false);
        SetVideoCovered(true);
        ShowStatus($"Replay finished{Dot}press Space to watch live");
        UpdatePlaybackUi();
    }

    // =============================================================== recording + clips

    private void ToggleRecording()
    {
        if (_player.IsRecording)
        {
            if (_player.StopRecording() is { } path) OnRecordingSaved(path);
            return;
        }
        if (_player.CurrentVariant is null) { ShowToast("Start a channel first, then press R to record", 0xE7C8); return; }
        if (_player.StartRecording() is null) { ShowToast("Recording couldn't start", 0xE783); return; }
        ShowToast("Recording started. Press R again to stop.", 0xE7C8);
        UpdatePlaybackUi();
    }

    private void OnRecordingSaved(string path)
    {
        UpdatePlaybackUi();
        var size = System.IO.File.Exists(path) ? new System.IO.FileInfo(path).Length / 1024.0 / 1024.0 : 0;
        ShowToast(size > 0.1 ? $"Recording saved to Videos\\XtreamLive ({size:0} MB)" : "Recording stopped (nothing was saved)", 0xE7C8);
    }

    private async Task SaveClipAsync()
    {
        if (_player.CurrentVariant is null) { ShowToast("Nothing playing to clip", 0xE714); return; }
        ShowToast("Saving the last 30 seconds…", 0xE714);
        try
        {
            var path = await _player.SaveClipAsync(30);
            ShowToast(path is not null ? "Clip saved to Videos\\XtreamLive" : "Clip failed (not enough video received yet)", 0xE714);
        }
        catch (Exception ex)
        {
            App.LogError(ex);
            ShowToast("Clip failed", 0xE783);
        }
    }

    private void Record_Click(object sender, RoutedEventArgs e) => ToggleRecording();
    private async void Clip_Click(object sender, RoutedEventArgs e) => await SaveClipAsync();

    // =============================================================== audio + subtitle tracks

    private void Tracks_Click(object sender, RoutedEventArgs e) => ShowTracksMenu((UIElement)sender);

    /// <summary>The control-bar menu open from the fullscreen controls; keeps them from auto-hiding.</summary>
    private ContextMenu? _fsMenu;

    /// <summary>
    /// Opens a control-bar menu above <paramref name="anchor"/>. The fullscreen controls live in the
    /// overlay window, which never activates (WS_EX_NOACTIVATE); a menu owned by that window can't take
    /// focus and closes at once. So for those buttons the menu is owned by this window and only placed
    /// over the button.
    /// </summary>
    private void OpenBarMenu(ContextMenu menu, UIElement anchor)
    {
        if (Window.GetWindow(anchor) is { } owner && owner != this && PresentationSource.FromVisual(anchor) is not null)
        {
            anchor.UpdateLayout();
            var topLeft = PointFromScreen(anchor.PointToScreen(new Point(0, 0)));
            var bottomRight = PointFromScreen(anchor.PointToScreen(new Point(anchor.RenderSize.Width, anchor.RenderSize.Height)));
            menu.PlacementTarget = this;
            menu.PlacementRectangle = new Rect(topLeft, bottomRight);

            _fsMenu = menu;
            menu.Closed += (_, _) =>
            {
                if (_fsMenu != menu) return;
                _fsMenu = null;
                ShowFullscreenControls();
            };
            if (!IsActive) Activate();
        }
        else
        {
            menu.PlacementTarget = anchor;
        }
        menu.IsOpen = true;
    }

    private void ShowTracksMenu(UIElement target)
    {
        var menu = new ContextMenu { Placement = PlacementMode.Top };
        var tracks = _player.GetTracks();
        if (tracks.Count == 0)
        {
            menu.Items.Add(Item(_player.CurrentVariant is null ? "Start a channel first" : "This channel has no other audio or subtitles",
                                () => { }, enabled: false));
            OpenBarMenu(menu, target);
            return;
        }

        menu.Items.Add(Item("AUDIO", () => { }, enabled: false));
        foreach (var t in tracks.Where(t => t.Type == "audio"))
        {
            var id = t.Id;
            menu.Items.Add(Item(t.Label, () => { _player.SelectAudio(id); ShowToast("Audio: " + t.Label, 0xE767); }, isChecked: t.Selected));
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("SUBTITLES", () => { }, enabled: false));
        var subs = tracks.Where(t => t.Type == "sub").ToList();
        menu.Items.Add(Item("Off", () => _player.SelectSubtitle(null), isChecked: !subs.Any(s => s.Selected)));
        foreach (var t in subs)
        {
            var id = t.Id;
            menu.Items.Add(Item(t.Label, () => { _player.SelectSubtitle(id); ShowToast("Subtitles: " + t.Label, 0xE7F0); }, isChecked: t.Selected));
        }
        if (subs.Count == 0) menu.Items.Add(Item("(none in this channel)", () => { }, enabled: false));
        OpenBarMenu(menu, target);
    }

    // =============================================================== mini player (picture-in-picture)

    private bool _pip;
    private Rect _pipRestore;
    private WindowState _pipRestoreState;
    private DispatcherTimer? _pipBarTimer;

    private void Pip_Click(object sender, RoutedEventArgs e) => SetPip(!_pip);

    /// <summary>Small always-on-top video window (same stream: works with a 1-connection plan).</summary>
    private void SetPip(bool on)
    {
        if (on == _pip) return;
        if (on)
        {
            if (_tvMode) SetTvMode(false);
            if (_fullscreen) SetFullscreen(false);
            _pipRestoreState = WindowState;
            _pipRestore = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
            _pip = true;

            SetChromeVisible(false);
            _catWidth = CatCol.Width; _chanWidth = ChanCol.Width;
            CatCol.MinWidth = ChanCol.MinWidth = 0;
            CatCol.Width = ChanCol.Width = new GridLength(0);
            VideoFrame.Margin = new Thickness(0);
            VideoFrame.CornerRadius = new CornerRadius(0);

            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            MinWidth = 256; MinHeight = 144;
            Topmost = true;
            var area = SystemParameters.WorkArea;
            Width = 480; Height = 270;
            Left = area.Right - Width - 24;
            Top = area.Bottom - Height - 24;
            ShowToast("Mini player: drag to move, scroll to resize, double-click to go back", 0xE8A7);
        }
        else
        {
            _pip = false;
            PipBar.Visibility = Visibility.Collapsed;
            Topmost = false;
            WindowStyle = WindowStyle.SingleBorderWindow;
            ResizeMode = ResizeMode.CanResize;
            MinWidth = 900; MinHeight = 520;
            Left = _pipRestore.Left; Top = _pipRestore.Top; Width = _pipRestore.Width; Height = _pipRestore.Height;
            WindowState = _pipRestoreState;

            CatCol.Width = _catWidth; ChanCol.Width = _chanWidth;
            CatCol.MinWidth = 140; ChanCol.MinWidth = 220;
            VideoFrame.Margin = new Thickness(12, 12, 12, 8);
            VideoFrame.CornerRadius = new CornerRadius(6);
            SetChromeVisible(true);
            Activate();
        }
    }

    private void SetChromeVisible(bool visible)
    {
        var vis = visible ? Visibility.Visible : Visibility.Collapsed;
        TopBar.Visibility = StatusBar.Visibility = vis;
        CategoryPanel.Visibility = ChannelPanel.Visibility = vis;
        Split1.Visibility = Split2.Visibility = vis;
        InfoPanel.Visibility = ControlsBar.Visibility = vis;
    }

    private void ShowPipBar()
    {
        PipBar.Visibility = Visibility.Visible;
        _pipBarTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        _pipBarTimer.Tick -= PipBarTimer_Tick;
        _pipBarTimer.Tick += PipBarTimer_Tick;
        _pipBarTimer.Stop();
        _pipBarTimer.Start();
    }

    private void PipBarTimer_Tick(object? sender, EventArgs e)
    {
        _pipBarTimer?.Stop();
        if (!PipBar.IsMouseOver) PipBar.Visibility = Visibility.Collapsed;
        else _pipBarTimer?.Start();
    }

    // =============================================================== TV mode

    private bool _tvMode;
    private List<ChannelGroup> _tvList = new();
    private int _tvCategoryIndex;

    private void TvMode_Click(object sender, RoutedEventArgs e) => SetTvMode(!_tvMode);

    /// <summary>Big-screen mode: fullscreen with a large channel browser driven by arrow keys / a remote.</summary>
    private void SetTvMode(bool on)
    {
        if (on == _tvMode) return;
        if (on)
        {
            if (_pip) SetPip(false);
            _tvMode = true;
            SetFullscreen(true);
            int idx = _categoryItems.FindIndex(c => c.Id == (_playing is not null && _categoryItems.Any(x => x.Id == _playing.CategoryId)
                                                                ? _playing.CategoryId : _selectedCategoryId));
            LoadTvCategory(Math.Max(0, idx));
            ShowTvPanel();
        }
        else
        {
            HideTvPanel();
            _tvMode = false;
            SetFullscreen(false);
            UpdateChannelList(); // restore the list's own channel numbers
        }
    }

    private void LoadTvCategory(int index)
    {
        if (_categoryItems.Count == 0) return;
        _tvCategoryIndex = (index % _categoryItems.Count + _categoryItems.Count) % _categoryItems.Count;
        var cat = _categoryItems[_tvCategoryIndex];
        _tvList = ChannelsFor(cat.Id).ToList();
        for (int i = 0; i < _tvList.Count; i++) _tvList[i].Number = i + 1;
        TvCategory.Text = cat.Name;
        TvList.ItemsSource = _tvList;
        var sel = _playing is not null && _tvList.Contains(_playing) ? _playing : _tvList.FirstOrDefault();
        TvList.SelectedItem = sel;
        if (sel is not null) TvList.ScrollIntoView(sel);
        _ = UpdateTvDetailAsync();
    }

    private void ShowTvPanel()
    {
        TvPanel.Visibility = Visibility.Visible;
        FsControls.Visibility = Visibility.Collapsed;
        if (_playing is not null && _tvList.Contains(_playing)) { TvList.SelectedItem = _playing; TvList.ScrollIntoView(_playing); }
        _tvHideTimer.Stop();
        _tvHideTimer.Start();
        _ = UpdateTvDetailAsync();
    }

    private void HideTvPanel()
    {
        _tvHideTimer.Stop();
        TvPanel.Visibility = Visibility.Collapsed;
    }

    private void MoveTvSelection(int delta)
    {
        if (_tvList.Count == 0) return;
        int i = TvList.SelectedIndex < 0 ? 0 : TvList.SelectedIndex;
        i = Math.Clamp(i + delta, 0, _tvList.Count - 1);
        TvList.SelectedIndex = i;
        TvList.ScrollIntoView(TvList.SelectedItem);
        _ = UpdateTvDetailAsync();
    }

    private async Task UpdateTvDetailAsync()
    {
        if (TvList.SelectedItem is not ChannelGroup g) { TvNow.Text = TvNext.Text = ""; return; }
        TvNow.Text = g.DisplayName;
        TvNext.Text = "";
        var (now, next) = await _epg.GetNowNextAsync(g);
        if (TvList.SelectedItem != g) return;
        TvNow.Text = now is not null ? $"Now: {now.Title}  ({now.StartUtc.ToLocalTime():t} – {now.EndUtc.ToLocalTime():t})" : g.DisplayName;
        TvNext.Text = next is not null ? $"Next: {next.Title} at {next.StartUtc.ToLocalTime():t}" : "";
    }

    /// <summary>Remote-style keys in TV mode. Returns true when the key was used.</summary>
    private bool HandleTvKey(KeyEventArgs e)
    {
        bool panel = TvPanel.Visibility == Visibility.Visible;
        if (panel)
        {
            _tvHideTimer.Stop();
            _tvHideTimer.Start();
            switch (e.Key)
            {
                case Key.Up: MoveTvSelection(-1); return true;
                case Key.Down: MoveTvSelection(1); return true;
                case Key.PageUp: MoveTvSelection(-8); return true;
                case Key.PageDown: MoveTvSelection(8); return true;
                case Key.Left: LoadTvCategory(_tvCategoryIndex - 1); return true;
                case Key.Right: LoadTvCategory(_tvCategoryIndex + 1); return true;
                case Key.Enter when _digits.Length == 0:
                    if (TvList.SelectedItem is ChannelGroup g)
                    {
                        _playContext = _tvList.ToList();
                        Watch(g);
                    }
                    HideTvPanel();
                    return true;
                case Key.Escape:
                case Key.Back:
                    HideTvPanel();
                    return true;
            }
            return false;
        }

        switch (e.Key)
        {
            case Key.Enter when _digits.Length == 0: ShowTvPanel(); return true;
            case Key.Escape: SetTvMode(false); return true;
            case Key.Up: Step(-1); return true;
            case Key.Down: Step(1); return true;
        }
        return false;
    }

    private void TvList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (TvList.SelectedItem is ChannelGroup g)
        {
            _playContext = _tvList.ToList();
            Watch(g);
            HideTvPanel();
        }
    }

    // =============================================================== guide + account windows

    private void Guide_Click(object sender, RoutedEventArgs e) => OpenGuide();

    private GuideWindow? _guide;

    private void OpenGuide()
    {
        if (_pip) SetPip(false);
        if (_fullscreen) SetFullscreen(false);
        if (_guide is { IsVisible: true }) { _guide.Activate(); return; }

        var channels = _shown.Count > 0 ? _shown.ToList() : _all.Take(300).ToList();
        var title = SearchBox.Text.Trim().Length > 0 ? $"Search: {SearchBox.Text.Trim()}"
                  : _categoryItems.FirstOrDefault(c => c.Id == _selectedCategoryId)?.Name ?? "Channels";
        _guide = new GuideWindow(_epg, channels, title, _playing,
            watch: g => { _playContext = channels; Watch(g); },
            replay: (g, item) => Watch(g, item)) { Owner = this };
        _guide.Show();
    }

    private void AccountPill_Click(object sender, MouseButtonEventArgs e)
    {
        if (_account is null) return;
        var w = new AccountWindow(_client, _account, _groupsAll.Count, _lastCategories.Count, isPlaying: !_player.IsStopped) { Owner = this };
        w.ShowDialog();
        if (w.UpdatedAccount is { } a) { _account = a; ShowAccount(); }
    }
}
