using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using XtreamLive.Services;

namespace XtreamLive.Views;

/// <summary>One program block in the guide grid.</summary>
public sealed class GuideBlock
{
    public required EpgItem Item { get; init; }
    public required GuideRow Row { get; init; }
    public double Left { get; init; }
    public double Width { get; init; }
    public string Title => Item.Title;
    public string Time { get; init; } = "";
    public string Tip { get; init; } = "";
    public bool CanReplay { get; init; }
    public Brush Background { get; init; } = Brushes.Transparent;
    public Brush Border { get; init; } = Brushes.Transparent;
    public Brush TitleBrush { get; init; } = Brushes.White;
}

/// <summary>One channel row in the guide.</summary>
public sealed partial class GuideRow : ObservableObject
{
    public required ChannelGroup Group { get; init; }
    public bool HasArchive => Group.Variants.Any(v => v.Stream.TvArchive);
    public int ArchiveDays => Group.Variants.Where(v => v.Stream.TvArchive).Select(v => v.Stream.TvArchiveDays).DefaultIfEmpty(0).Max();
    public ObservableCollection<GuideBlock> Blocks { get; } = new();
    public List<EpgItem>? Items { get; set; }
    public bool Loading { get; set; }

    [ObservableProperty] private string _status = "";
}

/// <summary>
/// Full TV guide for the current channel list: channels down, time across (3 hours at a time).
/// Past programs on channels with catch-up can be replayed; the current one can be watched live or from the start.
/// </summary>
public partial class GuideWindow : Window
{
    private static readonly TimeSpan Span = TimeSpan.FromHours(3);
    private readonly EpgService _epg;
    private readonly Action<ChannelGroup> _watch;
    private readonly Action<ChannelGroup, EpgItem> _replay;
    private readonly List<GuideRow> _rows;
    private readonly DispatcherTimer _clock;
    private DateTime _startUtc;
    private GuideBlock? _selected;

    private static Brush Res(string key) => (Brush)Application.Current.FindResource(key);

    public GuideWindow(EpgService epg, List<ChannelGroup> channels, string listTitle, ChannelGroup? playing,
                       Action<ChannelGroup> watch, Action<ChannelGroup, EpgItem> replay)
    {
        InitializeComponent();
        _epg = epg;
        _watch = watch;
        _replay = replay;
        // Channels the provider has no guide for go to the bottom, already marked (no request needed).
        _rows = channels
            .Select(c => EpgService.MayHaveGuide(c)
                ? new GuideRow { Group = c }
                : new GuideRow { Group = c, Items = new(), Status = "No guide for this channel" })
            .OrderBy(r => r.Items is not null)
            .ToList();
        ListTitle.Text = $"{listTitle}{(channels.Count > 0 ? $" · {channels.Count} channels" : "")}";
        Rows.ItemsSource = _rows;
        EmptyText.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        GoToNow();
        _clock = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _clock.Tick += (_, _) => { PositionNowLine(); };
        _clock.Start();
        Closed += (_, _) => _clock.Stop();

        Loaded += (_, _) =>
        {
            if (playing is not null && _rows.FirstOrDefault(r => r.Group == playing) is { } row) Rows.ScrollIntoView(row);
        };
    }

    // ------------------------------------------------------------- time window

    private void GoToNow()
    {
        var now = DateTime.UtcNow;
        // Start on the previous half hour, 30 minutes back, so what just started is visible.
        var half = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute >= 30 ? 30 : 0, 0, DateTimeKind.Utc);
        SetStart(half.AddMinutes(-30));
    }

    private void SetStart(DateTime startUtc)
    {
        _startUtc = startUtc;
        var end = _startUtc + Span;
        var s = _startUtc.ToLocalTime();
        var e = end.ToLocalTime();
        string day = s.Date == DateTime.Today ? "Today" : s.Date == DateTime.Today.AddDays(-1) ? "Yesterday"
                   : s.Date == DateTime.Today.AddDays(1) ? "Tomorrow" : s.ToString("ddd d MMM");
        RangeText.Text = $"{day}  {s:t} – {e:t}";
        DrawHeader();
        foreach (var r in _rows.Where(r => r.Items is not null)) BuildBlocks(r);
        PositionNowLine();
    }

    private double CanvasWidth => Math.Max(100, Header.ActualWidth);
    private double PxPerMinute => CanvasWidth / Span.TotalMinutes;

    private void DrawHeader()
    {
        Header.Children.Clear();
        var first = _startUtc;
        for (var t = first; t < _startUtc + Span; t = t.AddMinutes(30))
        {
            double x = (t - _startUtc).TotalMinutes * PxPerMinute;
            Header.Children.Add(new Rectangle { Width = 1, Height = 30, Fill = Res("BorderBrush") });
            Canvas.SetLeft(Header.Children[^1], x);
            var label = new TextBlock { Text = t.ToLocalTime().ToString("t"), FontSize = 11, Foreground = Res("Text2Brush") };
            Canvas.SetLeft(label, x + 6);
            Canvas.SetTop(label, 7);
            Header.Children.Add(label);
        }
    }

    private void PositionNowLine()
    {
        var now = DateTime.UtcNow;
        double x = (now - _startUtc).TotalMinutes * PxPerMinute;
        bool visible = x >= 0 && x <= CanvasWidth;
        NowLine.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        NowLine.Height = Math.Max(0, NowLayer.ActualHeight);
        Canvas.SetLeft(NowLine, x - 1);
    }

    private void Header_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        DrawHeader();
        foreach (var r in _rows.Where(r => r.Items is not null)) BuildBlocks(r);
        PositionNowLine();
    }

    private void Earlier_Click(object sender, RoutedEventArgs e) => SetStart(_startUtc - TimeSpan.FromHours(2));
    private void Later_Click(object sender, RoutedEventArgs e) => SetStart(_startUtc + TimeSpan.FromHours(2));
    private void Now_Click(object sender, RoutedEventArgs e) => GoToNow();

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (Details.Visibility == Visibility.Visible) Details.Visibility = Visibility.Collapsed;
            else Close();
            e.Handled = true;
        }
        else if (e.Key == Key.Left && Keyboard.Modifiers == ModifierKeys.Control) { SetStart(_startUtc - TimeSpan.FromHours(2)); e.Handled = true; }
        else if (e.Key == Key.Right && Keyboard.Modifiers == ModifierKeys.Control) { SetStart(_startUtc + TimeSpan.FromHours(2)); e.Handled = true; }
    }

    // ------------------------------------------------------------- loading rows (only the visible ones)

    private async void Row_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: GuideRow row } || row.Items is not null || row.Loading) return;
        row.Loading = true;
        row.Status = "Loading guide…";
        try
        {
            row.Items = await _epg.GetFullAsync(row.Group);
            row.Status = row.Items.Count == 0 ? "No guide for this channel" : "";
            BuildBlocks(row);
            PositionNowLine();
        }
        catch
        {
            row.Status = "Guide unavailable";
        }
        finally { row.Loading = false; }
    }

    private void BuildBlocks(GuideRow row)
    {
        row.Blocks.Clear();
        if (row.Items is null) return;
        var now = DateTime.UtcNow;
        var end = _startUtc + Span;
        double ppm = PxPerMinute, width = CanvasWidth;

        foreach (var item in row.Items)
        {
            if (item.EndUtc <= _startUtc || item.StartUtc >= end) continue;
            double left = Math.Max(0, (item.StartUtc - _startUtc).TotalMinutes * ppm);
            double right = Math.Min(width, (item.EndUtc - _startUtc).TotalMinutes * ppm);
            if (right - left < 6) continue;

            bool isNow = item.IsNow(now), past = item.EndUtc <= now;
            bool canReplay = CanReplay(row, item, now);
            row.Blocks.Add(new GuideBlock
            {
                Item = item,
                Row = row,
                Left = left + 1,
                Width = Math.Max(4, right - left - 3),
                Time = item.TimeText,
                Tip = $"{item.Title}\n{item.TimeText}" + (canReplay ? "\nReplay available" : "") +
                      (string.IsNullOrWhiteSpace(item.Description) ? "" : "\n\n" + Shorten(item.Description, 300)),
                CanReplay = canReplay,
                Background = isNow ? Res("AccentSoftBrush") : Res("Panel2Brush"),
                Border = isNow ? Res("AccentBrush") : Res("BorderBrush"),
                TitleBrush = past && !canReplay ? Res("MutedBrush") : Res("TextBrush"),
            });
        }
    }

    private static string Shorten(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    private static bool CanReplay(GuideRow row, EpgItem item, DateTime now)
    {
        if (!row.HasArchive || item.ServerStart is null || item.StartUtc > now) return false;
        int days = Math.Max(1, row.ArchiveDays);
        return item.StartUtc >= now.AddDays(-days);
    }

    // ------------------------------------------------------------- clicking

    private void Channel_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: GuideRow row })
        {
            _watch(row.Group);
            Close();
        }
    }

    private void Block_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: GuideBlock b }) return;
        _selected = b;
        var now = DateTime.UtcNow;
        var item = b.Item;
        bool isNow = item.IsNow(now), future = item.StartUtc > now;

        DetailTitle.Text = item.Title;
        string when = item.StartUtc.ToLocalTime().Date == DateTime.Today ? "Today" : item.StartUtc.ToLocalTime().ToString("ddd d MMM");
        DetailSub.Text = $"{b.Row.Group.DisplayName}  ·  {when} {item.TimeText}" +
                         (isNow ? "  ·  on now" : future ? $"  ·  starts in {Until(item.StartUtc - now)}" : "");
        DetailDesc.Text = item.Description ?? "";
        DetailDesc.Visibility = string.IsNullOrWhiteSpace(item.Description) ? Visibility.Collapsed : Visibility.Visible;

        LiveButton.Visibility = isNow ? Visibility.Visible : Visibility.Collapsed;
        ReplayButton.Visibility = b.CanReplay ? Visibility.Visible : Visibility.Collapsed;
        ReplayButton.Content = isNow ? "Watch from the start" : "Watch replay";
        if (!b.CanReplay && !isNow)
            DetailSub.Text += future ? "" : "  ·  no replay for this program";
        if (future) LiveButton.Visibility = Visibility.Collapsed;
        Details.Visibility = Visibility.Visible;
    }

    private static string Until(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes} min" : $"{Math.Max(1, (int)Math.Ceiling(t.TotalMinutes))} min";

    private void Live_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is null) return;
        _watch(_selected.Row.Group);
        Close();
    }

    private void Replay_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is null) return;
        _replay(_selected.Row.Group, _selected.Item);
        Close();
    }

    private void CloseDetails_Click(object sender, RoutedEventArgs e) => Details.Visibility = Visibility.Collapsed;
}
