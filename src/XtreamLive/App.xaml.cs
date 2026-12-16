using System.Windows;
using System.Windows.Threading;
using XtreamLive.Services;
using XtreamLive.Views;

namespace XtreamLive;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += OnUnhandled;
        SettingsStore.Load();
        ThemeService.Apply();

        var s = SettingsStore.Current;
        if (s.RememberLogin && s.Accounts.Count == 0 && s.ProtectedPassword is not null)
        {
            SettingsStore.RememberAccount(); // from before multiple accounts existed
            SettingsStore.Save();
        }

        if (!TryOpenSaved()) ShowLogin();
    }

    /// <summary>Opens the main window with the active saved login, if there is one.</summary>
    public static bool TryOpenSaved()
    {
        var s = SettingsStore.Current;
        var password = SettingsStore.GetPassword();
        if (!s.RememberLogin || string.IsNullOrEmpty(s.Server) || string.IsNullOrEmpty(s.Username) || password is null) return false;
        // Saved login: open straight into the channel list (cache first, refresh in background).
        ShowMain(new XtreamClient(s.Server, s.Username, password), account: null);
        return true;
    }

    public static void ShowLogin(string? message = null, bool blank = false, bool reopenOnCancel = false)
    {
        var login = new LoginWindow(message, blank);
        login.Closed += (_, _) =>
        {
            if (reopenOnCancel && !login.SignedIn && TryOpenSaved()) return;
            ShutdownIfNoWindows();
        };
        login.Show();
    }

    public static void ShowMain(XtreamClient client, Models.AccountInfo? account)
    {
        var main = new MainWindow(client, account);
        main.Closed += (_, _) => ShutdownIfNoWindows();
        main.Show();
    }

    private static void ShutdownIfNoWindows()
    {
        // Delay so a window that opens another one before closing doesn't end the app.
        Current.Dispatcher.BeginInvoke(() =>
        {
            if (Current.Windows.Count == 0) Current.Shutdown();
        }, DispatcherPriority.ApplicationIdle);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // "Later": a downloaded update installs quietly now that the app is closing.
        UpdateService.ApplyOnExit();
        base.OnExit(e);
    }

    public static void LogError(Exception ex)
    {
        try
        {
            System.IO.Directory.CreateDirectory(SettingsStore.Folder);
            System.IO.File.AppendAllText(System.IO.Path.Combine(SettingsStore.Folder, "error.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\n\n");
        }
        catch { }
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        LogError(e.Exception);
        MessageBox.Show("Something went wrong:\n\n" + e.Exception.Message, "XtreamLive",
            MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
