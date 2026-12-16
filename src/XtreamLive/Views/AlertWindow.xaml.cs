using System.Windows;
using System.Windows.Threading;
using XtreamLive.Services.Sports;

namespace XtreamLive.Views;

/// <summary>Small always-on-top sports alert in the bottom-right corner. Never takes keyboard focus.</summary>
public partial class AlertWindow : Window
{
    private static AlertWindow? _current;
    private readonly DispatcherTimer _close = new();
    private readonly SportsAlert _alert;
    private readonly Action<SportsAlert> _watch;
    private readonly Action<SportsAlert> _open;

    private AlertWindow(SportsAlert alert, Action<SportsAlert> watch, Action<SportsAlert> open)
    {
        InitializeComponent();
        _alert = alert;
        _watch = watch;
        _open = open;
        Kind.Text = alert.Kind switch
        {
            AlertKind.Reminder => "REMINDER",
            AlertKind.Score => "SCORE UPDATE",
            _ => "FINAL RESULT",
        };
        KindIcon.Text = alert.Kind switch
        {
            AlertKind.Reminder => "",
            AlertKind.Score => "",
            _ => "",
        };
        TitleText.Text = alert.Title;
        BodyText.Text = alert.Text;
        WatchButton.Visibility = alert.Kind == AlertKind.Final ? Visibility.Collapsed : Visibility.Visible;

        _close.Interval = TimeSpan.FromSeconds(alert.Kind == AlertKind.Reminder ? 60 : 15);
        _close.Tick += (_, _) => Close();
        Loaded += (_, _) =>
        {
            var area = SystemParameters.WorkArea;
            Left = area.Right - ActualWidth - 8;
            Top = area.Bottom - ActualHeight - 8;
            _close.Start();
        };
        MouseEnter += (_, _) => _close.Stop();
        MouseLeave += (_, _) => _close.Start();
        Closed += (_, _) => { _close.Stop(); if (_current == this) _current = null; };
    }

    /// <summary>Shows an alert (replacing one already showing).</summary>
    public static void Show(SportsAlert alert, Action<SportsAlert> watch, Action<SportsAlert> open)
    {
        _current?.Close();
        _current = new AlertWindow(alert, watch, open);
        _current.Show();
        if (alert.Kind == AlertKind.Reminder) System.Media.SystemSounds.Asterisk.Play();
    }

    private void Watch_Click(object sender, RoutedEventArgs e) { Close(); _watch(_alert); }
    private void Open_Click(object sender, RoutedEventArgs e) { Close(); _open(_alert); }
    private void Dismiss_Click(object sender, RoutedEventArgs e) => Close();
}
