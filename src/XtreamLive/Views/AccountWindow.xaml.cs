using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using XtreamLive.Models;
using XtreamLive.Services;

namespace XtreamLive.Views;

/// <summary>Account dashboard: subscription details plus a speed test that never uses the stream connection.</summary>
public partial class AccountWindow : Window
{
    private readonly XtreamClient _client;
    private readonly int _channels, _categories;
    private readonly bool _isPlaying;
    private AccountInfo _account;

    /// <summary>Set when Refresh fetched newer account details.</summary>
    public AccountInfo? UpdatedAccount { get; private set; }

    public AccountWindow(XtreamClient client, AccountInfo account, int channels, int categories, bool isPlaying)
    {
        InitializeComponent();
        _client = client;
        _account = account;
        _channels = channels;
        _categories = categories;
        _isPlaying = isPlaying;
        Show(account);
    }

    private void Show(AccountInfo a)
    {
        UserText.Text = _client.Username;
        ServerText.Text = Uri.TryCreate(_client.BaseUrl, UriKind.Absolute, out var u) ? u.Host : "";

        bool ok = a.IsActive;
        StatusText.Text = string.IsNullOrEmpty(a.Status) ? "Unknown" : a.Status + (a.IsTrial ? " (trial)" : "");
        StatusText.Foreground = ok ? new SolidColorBrush(Color.FromRgb(0x22, 0xC5, 0x5E)) : new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44));
        StatusDot.Background = StatusText.Foreground;

        ExpiryText.Text = a.ExpiresUtc is { } exp ? exp.ToLocalTime().ToString("d MMM yyyy") : "Never";
        if (a.DaysLeft is { } d)
        {
            DaysText.Text = d < 0 ? "expired" : d == 0 ? "expires today" : $"{d} day{(d == 1 ? "" : "s")} left";
            DaysText.Foreground = d <= 7 ? new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B)) : (Brush)FindResource("Text2Brush");
        }
        else DaysText.Text = "no expiry date";

        // The app itself holds one connection while playing.
        ConnText.Text = $"{a.ActiveConnections} / {a.MaxConnections}";
        ConnSub.Text = _isPlaying ? "in use (includes this app)" : a.ActiveConnections > 0 ? "in use elsewhere" : "none in use";

        CreatedText.Text = a.CreatedUtc is { } c ? c.ToLocalTime().ToString("d MMM yyyy") : "–";
        ChannelsText.Text = _channels.ToString("N0");
        CategoriesText.Text = $"{_categories:N0} categories";
        ServerTimeText.Text = string.IsNullOrEmpty(a.ServerTimeNow) ? "–"
            : DateTime.TryParse(a.ServerTimeNow, out var st) ? st.ToString("t") : a.ServerTimeNow;
        TimezoneText.Text = a.ServerTimezone;

        MessageText.Text = a.Message;
        MessageText.Visibility = string.IsNullOrWhiteSpace(a.Message) ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        RefreshButton.IsEnabled = false;
        try
        {
            _account = await _client.LoginAsync();
            UpdatedAccount = _account;
            Show(_account);
        }
        catch (Exception ex)
        {
            MessageText.Text = "Couldn't refresh: " + ex.Message;
            MessageText.Visibility = Visibility.Visible;
        }
        finally { RefreshButton.IsEnabled = true; }
    }

    private async void Speed_Click(object sender, RoutedEventArgs e)
    {
        SpeedButton.IsEnabled = false;
        SpeedResults.Visibility = Visibility.Visible;
        PingText.Text = DownText.Text = VerdictText.Text = "…";
        VerdictText.Foreground = (Brush)FindResource("TextBrush");
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            // Best of 3 pings
            double best = double.MaxValue;
            for (int i = 0; i < 3; i++) best = Math.Min(best, await _client.PingAsync(cts.Token));
            PingText.Text = $"{best:0} ms";

            SpeedButton.Content = "Downloading…";
            var (bytes, secs) = await _client.MeasureDownloadAsync(cts.Token);
            double mbps = bytes * 8 / secs / 1_000_000;
            DownText.Text = bytes < 200_000 ? "too small" : $"{mbps:0.0} Mbps";

            // HD streams need ~5-8 Mbps, FHD ~10-15. The API download is a rough proxy.
            (string verdict, Color col) = (best, mbps) switch
            {
                (> 1500, _) => ("Slow", Color.FromRgb(0xEF, 0x44, 0x44)),
                (_, < 5) when bytes >= 200_000 => ("Weak", Color.FromRgb(0xF5, 0x9E, 0x0B)),
                (> 600, _) => ("OK", Color.FromRgb(0xF5, 0x9E, 0x0B)),
                (_, < 15) when bytes >= 200_000 => ("Good", Color.FromRgb(0x22, 0xC5, 0x5E)),
                _ => ("Great", Color.FromRgb(0x22, 0xC5, 0x5E)),
            };
            VerdictText.Text = verdict;
            VerdictText.Foreground = new SolidColorBrush(col);
        }
        catch (Exception ex)
        {
            VerdictText.Text = ex is OperationCanceledException ? "Timed out" : "Failed";
            VerdictText.Foreground = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44));
        }
        finally
        {
            SpeedButton.Content = "Run again";
            SpeedButton.IsEnabled = true;
        }
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
    }
}
