using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using XtreamLive.Services;

namespace XtreamLive.Views;

/// <summary>Phase 2 "comfort" features: favorites, recent, groups, hidden categories, numbers, guide, sleep timer, settings.</summary>
public partial class MainWindow
{
    // =============================================================== resume + recent

    /// <summary>Re-open the channel that was playing when the app was closed.</summary>
    private void TryResume(bool final)
    {
        if (_resumeDone) return;
        var s = SettingsStore.Current;
        if (!s.ResumeOnStart || s.LastChannelKey is null) { _resumeDone = true; return; }

        if (_byKey.TryGetValue(s.LastChannelKey, out var g))
        {
            Watch(g);
            if (_shown.Contains(g)) { ChannelList.SelectedItem = g; ChannelList.ScrollIntoView(g); }
        }
        else if (final) _resumeDone = true; // channel no longer exists
    }

    private void AddRecent(ChannelGroup g)
    {
        var recent = SettingsStore.Current.Recent;
        if (recent.Count > 0 && recent[0] == g.Key) return;
        recent.Remove(g.Key);
        recent.Insert(0, g.Key);
        if (recent.Count > MaxRecent) recent.RemoveRange(MaxRecent, recent.Count - MaxRecent);
        SettingsStore.Save();
        // Update the count only; don't reshuffle the list under the user while they browse it.
        RebuildCategories(refreshList: false);
    }

    // =============================================================== favorites

    private void ToggleFavorite(ChannelGroup g)
    {
        var favs = SettingsStore.Current.Favorites;
        if (!favs.Remove(g.Key)) favs.Add(g.Key);
        g.IsFavorite = favs.Contains(g.Key);
        SettingsStore.Save();
        UpdateFavButton();
        RebuildCategories(refreshList: _selectedCategoryId == FavId);
        ShowToast(g.IsFavorite ? $"Added {g.DisplayName} to favorites" : $"Removed {g.DisplayName} from favorites",
                  g.IsFavorite ? 0xE735 : 0xE734);
    }

    private void UpdateFavButton()
    {
        if (_playing is null) { FavButton.Visibility = Visibility.Collapsed; return; }
        bool fav = _playing.IsFavorite;
        FavButton.Visibility = Visibility.Visible;
        foreach (var b in new[] { FavButton, FsFavButton })
        {
            b.Content = fav ? IconStarFilled : IconStar;
            b.ToolTip = fav ? "Remove from favorites (Ctrl+D)" : "Add to favorites (Ctrl+D)";
            if (fav) b.Foreground = StarBrush; else b.ClearValue(ForegroundProperty);
        }
    }

    private void FavPlaying_Click(object sender, RoutedEventArgs e)
    {
        if (_playing is not null) ToggleFavorite(_playing);
    }

    // =============================================================== right-click menus

    private static MenuItem Item(string header, Action onClick, string? gesture = null, bool isChecked = false, bool enabled = true)
    {
        var mi = new MenuItem { Header = header, InputGestureText = gesture ?? "", IsChecked = isChecked, IsEnabled = enabled };
        mi.Click += (_, _) => onClick();
        return mi;
    }

    private static object? ItemUnder(ListBox list, RoutedEventArgs e) =>
        e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(list, d) is ListBoxItem item ? item.DataContext : null;

    private void ChannelList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (ItemUnder(ChannelList, e) is not ChannelGroup g) { e.Handled = true; return; }
        ChannelList.SelectedItem = g;

        var menu = ChannelList.ContextMenu!;
        menu.Items.Clear();
        menu.Items.Add(Item("Watch", () => Watch(g), "Enter"));
        menu.Items.Add(Item(g.IsFavorite ? "Remove from favorites" : "Add to favorites", () => ToggleFavorite(g), "Ctrl+D"));
        if (_selectedCategoryId == RecentId && SearchBox.Text.Length == 0)
            menu.Items.Add(Item("Remove from recently watched", () => RemoveRecent(g)));

        menu.Items.Add(new Separator());
        foreach (var cg in SettingsStore.Current.CustomGroups)
        {
            var group = cg;
            menu.Items.Add(Item($"In group: {group.Name}", () => ToggleInGroup(group, g), isChecked: group.Keys.Contains(g.Key)));
        }
        menu.Items.Add(Item("New group with this channel…", () => NewGroup(g)));
    }

    private void CategoryList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (ItemUnder(CategoryList, e) is not CategoryItem c) { e.Handled = true; return; }

        var menu = CategoryList.ContextMenu!;
        menu.Items.Clear();
        if (c.Id == RecentId)
            menu.Items.Add(Item("Clear recently watched", ClearRecent));
        else if (GroupFor(c.Id) is { } cg)
        {
            menu.Items.Add(Item("Rename group…", () => RenameGroup(cg)));
            menu.Items.Add(Item("Delete group", () => DeleteGroup(cg)));
        }
        else if (!IsPseudo(c.Id))
        {
            menu.Items.Add(Item("Hide this category", () => HideCategory(c)));
            AddCategoryLockItems(menu, c);
        }

        if (menu.Items.Count > 0) menu.Items.Add(new Separator());
        menu.Items.Add(Item("New group…", () => NewGroup(null)));
    }

    private void RemoveRecent(ChannelGroup g)
    {
        SettingsStore.Current.Recent.Remove(g.Key);
        SettingsStore.Save();
        RebuildCategories(refreshList: true);
    }

    private void ClearRecent()
    {
        SettingsStore.Current.Recent.Clear();
        SettingsStore.Save();
        RebuildCategories(refreshList: true);
    }

    // =============================================================== custom groups

    private string? GroupNameError(string name, CustomGroup? except = null) =>
        SettingsStore.Current.CustomGroups.Any(x => x != except && x.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            ? "You already have a group with that name" : null;

    private void NewGroup(ChannelGroup? first)
    {
        var name = InputDialog.Ask(this, "New group",
            first is null ? "Name your group, e.g. \"My Sports\". Add channels by right-clicking them."
                          : $"Name your group, e.g. \"My Sports\". {first.DisplayName} will be added to it.",
            okText: "Create", validate: n => GroupNameError(n));
        if (name is null) return;

        var cg = new CustomGroup { Name = name };
        if (first is not null) cg.Keys.Add(first.Key);
        SettingsStore.Current.CustomGroups.Add(cg);
        SettingsStore.Save();
        RebuildCategories(refreshList: false);
        ShowToast($"Group \"{name}\" created", 0xE8B7);
    }

    private void ToggleInGroup(CustomGroup cg, ChannelGroup g)
    {
        bool added = !cg.Keys.Remove(g.Key);
        if (added) cg.Keys.Add(g.Key);
        SettingsStore.Save();
        RebuildCategories(refreshList: _selectedCategoryId == GroupPrefix + cg.Id);
        ShowToast(added ? $"Added to \"{cg.Name}\"" : $"Removed from \"{cg.Name}\"", 0xE8B7);
    }

    private void RenameGroup(CustomGroup cg)
    {
        var name = InputDialog.Ask(this, "Rename group", "", cg.Name, "Rename", n => GroupNameError(n, cg));
        if (name is null) return;
        cg.Name = name;
        SettingsStore.Save();
        RebuildCategories(refreshList: false);
    }

    private void DeleteGroup(CustomGroup cg)
    {
        if (MessageBox.Show(this, $"Delete the group \"{cg.Name}\"? The channels themselves are not affected.", "Delete group",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        SettingsStore.Current.CustomGroups.Remove(cg);
        SettingsStore.Save();
        if (_selectedCategoryId == GroupPrefix + cg.Id) _selectedCategoryId = AllId;
        RebuildCategories(refreshList: true);
    }

    // =============================================================== hidden categories

    private void HideCategory(CategoryItem c)
    {
        var hidden = SettingsStore.Current.HiddenCategories;
        if (!hidden.Contains(c.Id)) hidden.Add(c.Id);
        SettingsStore.Save();
        if (_selectedCategoryId == c.Id) _selectedCategoryId = AllId;
        RebuildFiltered();
        ShowToast($"Hid \"{c.Name}\". Use the button under the categories to show it again.", 0xED1A);
    }

    private List<HiddenItem> HiddenItems()
    {
        var hidden = SettingsStore.Current.HiddenCategories.ToHashSet();
        return _lastCategories.Where(c => hidden.Contains(c.Id)).Select(c => new HiddenItem(c.Id, c.Name)).ToList();
    }

    private void UpdateHiddenButton()
    {
        int n = HiddenItems().Count;
        HiddenButton.Content = n == 1 ? "1 hidden category" : $"{n} hidden categories";
        HiddenButton.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (n == 0) HiddenPopup.IsOpen = false;
    }

    private void OpenHiddenPopup()
    {
        HiddenList.ItemsSource = HiddenItems();
        HiddenPopup.IsOpen = HiddenButton.Visibility == Visibility.Visible;
    }

    private void HiddenButton_Click(object sender, RoutedEventArgs e) => OpenHiddenPopup();
    private void HiddenDone_Click(object sender, RoutedEventArgs e) => HiddenPopup.IsOpen = false;

    private void Unhide_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string id }) return;
        SettingsStore.Current.HiddenCategories.Remove(id);
        SettingsStore.Save();
        RebuildFiltered();
        HiddenList.ItemsSource = HiddenItems();
    }

    private void UnhideAll_Click(object sender, RoutedEventArgs e)
    {
        SettingsStore.Current.HiddenCategories.Clear();
        SettingsStore.Save();
        RebuildFiltered();
        HiddenPopup.IsOpen = false;
    }

    // =============================================================== channel numbers

    private List<ChannelGroup> NumberList =>
        _tvMode && _tvList.Count > 0 ? _tvList
        : _fullscreen && _playContext.Count > 0 ? _playContext : _shown;

    private bool AddDigit(Key key)
    {
        int d = key is >= Key.D0 and <= Key.D9 ? key - Key.D0
              : key is >= Key.NumPad0 and <= Key.NumPad9 ? key - Key.NumPad0 : -1;
        if (d < 0) return false;
        if (_digits.Length >= 4) _digits = "";
        if (_digits.Length == 0 && d == 0) return true; // leading zero means nothing
        _digits += d;

        var list = NumberList;
        int n = int.Parse(_digits);
        NumberText.Text = _digits;
        NumberName.Text = n >= 1 && n <= list.Count ? list[n - 1].DisplayName : "No channel with that number";
        NumberBox.Visibility = Visibility.Visible;
        _digitTimer.Stop();
        _digitTimer.Start();
        return true;
    }

    private void CommitDigits()
    {
        _digitTimer.Stop();
        NumberBox.Visibility = Visibility.Collapsed;
        if (_digits.Length == 0) return;
        int n = int.Parse(_digits);
        _digits = "";

        var list = NumberList;
        if (n < 1 || n > list.Count) { ShowToast($"No channel {n} in this list", 0xE783); return; }
        var g = list[n - 1];
        Watch(g);
        if (_shown.Contains(g)) { ChannelList.SelectedItem = g; ChannelList.ScrollIntoView(g); }
    }

    // =============================================================== TV guide (now / next)

    private void ClearGuide()
    {
        _nowProgram = null;
        GuidePanel.Visibility = Visibility.Collapsed;
        FsNow.Visibility = Visibility.Collapsed;
    }

    private async Task UpdateGuideAsync()
    {
        var g = _playing;
        if (g is null) return;
        var (now, next) = await _epg.GetNowNextAsync(g, _player.CurrentVariant);
        if (g != _playing) return; // switched meanwhile

        _nowProgram = now;
        if (now is null && next is null) { ClearGuide(); return; }

        NowTitle.Text = now?.Title ?? "No program information";
        NowTitle.ToolTip = string.IsNullOrWhiteSpace(now?.Description) ? null : now!.Description;
        NowTime.Text = now?.TimeText ?? "";
        NowProgress.Value = now?.Progress(DateTime.UtcNow) ?? 0;
        NowProgress.Visibility = now is null ? Visibility.Collapsed : Visibility.Visible;

        NextRow.Visibility = next is null ? Visibility.Collapsed : Visibility.Visible;
        if (next is not null)
        {
            NextTitle.Text = next.Title;
            NextTitle.ToolTip = string.IsNullOrWhiteSpace(next.Description) ? null : next.Description;
            NextTime.Text = next.StartUtc.ToLocalTime().ToString("t");
        }
        GuidePanel.Visibility = Visibility.Visible;

        FsNow.Text = now is not null ? $"{now.Title}{Dot}until {now.EndUtc.ToLocalTime():t}" : "";
        FsNow.Visibility = now is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private async Task UpdateSelectedGuideAsync()
    {
        if (ChannelList.SelectedItem is not ChannelGroup g || g == _playing) return;
        var (now, _) = await _epg.GetNowNextAsync(g);
        if (ChannelList.SelectedItem != g || now is null) return;
        SelectedNow.Text = $"Now: {now.Title}{Dot}until {now.EndUtc.ToLocalTime():t}";
        SelectedNow.Visibility = Visibility.Visible;
    }

    // =============================================================== sleep timer

    private void Sleep_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = (UIElement)sender, Placement = PlacementMode.Top };
        menu.Items.Add(Item("Off", () => SetSleep(null), isChecked: _sleepAt is null));
        foreach (var min in new[] { 15, 30, 45, 60, 90, 120 })
        {
            var m = min;
            menu.Items.Add(Item(m < 60 ? $"{m} minutes" : m == 60 ? "1 hour" : $"{m / 60.0:0.#} hours",
                                () => SetSleep(DateTime.Now.AddMinutes(m))));
        }
        if (_nowProgram is { } p && p.EndUtc > DateTime.UtcNow && !_player.IsStopped)
            menu.Items.Add(Item($"When this program ends ({p.EndUtc.ToLocalTime():t})", () => SetSleep(p.EndUtc.ToLocalTime())));
        menu.IsOpen = true;
    }

    private void SetSleep(DateTime? at)
    {
        _sleepAt = at;
        _sleepWarned = false;
        if (at is null) _sleepTimer.Stop(); else _sleepTimer.Start();
        UpdateSleepUi();
        ShowToast(at is null ? "Sleep timer off" : $"Sleep timer: playback stops at {at:t}", 0xE708);
    }

    private void UpdateSleepUi()
    {
        var buttons = new[] { SleepButton, FsSleepButton };
        if (_sleepAt is not { } at)
        {
            SleepText.Visibility = Visibility.Collapsed;
            foreach (var b in buttons) { b.ClearValue(ForegroundProperty); b.ToolTip = "Sleep timer"; }
            return;
        }
        var left = at - DateTime.Now;
        int minutes = Math.Max(1, (int)Math.Ceiling(left.TotalMinutes));
        SleepText.Text = minutes >= 60 ? $"{minutes / 60}h {minutes % 60:00}m" : $"{minutes}m";
        SleepText.Visibility = Visibility.Visible;
        foreach (var b in buttons)
        {
            b.Foreground = (System.Windows.Media.Brush)FindResource("AccentBrush");
            b.ToolTip = $"Sleep timer: stops at {at:t} (click to change)";
        }
    }

    private async Task SleepTickAsync()
    {
        if (_sleepAt is not { } at) { _sleepTimer.Stop(); return; }
        var left = at - DateTime.Now;
        if (left <= TimeSpan.Zero)
        {
            _sleepAt = null;
            _sleepTimer.Stop();
            UpdateSleepUi();
            if (!_player.IsStopped)
                await StopPlaybackAsync($"Sleep timer ended{Dot}press Space to watch again");
            return;
        }
        if (left <= TimeSpan.FromMinutes(1) && !_sleepWarned)
        {
            _sleepWarned = true;
            ShowToast("Sleep timer: stopping in 1 minute", 0xE708);
        }
        UpdateSleepUi();
    }

    // =============================================================== settings menu

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        var s = SettingsStore.Current;
        bool startup = false;
        try { startup = StartupService.IsEnabled; } catch { }
        int hidden = HiddenItems().Count;

        var menu = new ContextMenu { PlacementTarget = SettingsButton, Placement = PlacementMode.Bottom };
        menu.Items.Add(Item("Start with Windows", ToggleStartup, isChecked: startup));
        menu.Items.Add(Item("Resume last channel when the app opens", () =>
        {
            s.ResumeOnStart = !s.ResumeOnStart;
            SettingsStore.Save();
        }, isChecked: s.ResumeOnStart));
        menu.Items.Add(Item("Clean channel names", ToggleCleanNames, isChecked: s.CleanNames));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(hidden > 0 ? $"Hidden categories ({hidden})…" : "Hidden categories (none)", OpenHiddenPopup, enabled: hidden > 0));
        menu.Items.Add(Item("Open screenshots folder", OpenScreenshotsFolder));
        AddPowerSettings(menu);
        menu.IsOpen = true;
    }

    private void ToggleStartup()
    {
        try
        {
            bool on = !StartupService.IsEnabled;
            StartupService.SetEnabled(on);
            ShowToast(on ? "XtreamLive will start with Windows" : "XtreamLive won't start with Windows", 0xE7E8);
        }
        catch (Exception ex)
        {
            App.LogError(ex);
            ShowToast("Couldn't change the Windows startup setting", 0xE783);
        }
    }

    private void ToggleCleanNames()
    {
        var s = SettingsStore.Current;
        s.CleanNames = !s.CleanNames;
        SettingsStore.Save();
        ChannelGroup.UseCleanNames = s.CleanNames;
        foreach (var g in _groupsAll) g.RefreshName();
        RefreshPlayingTexts();
        if (ChannelList.SelectedItem is ChannelGroup sel) SelectedName.Text = sel.DisplayName;
    }

    private static void OpenScreenshotsFolder()
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "XtreamLive");
        Directory.CreateDirectory(folder);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
    }
}
