using System.Windows;
using XtreamLive.Services;

namespace XtreamLive.Views;

public partial class LoginWindow : Window
{
    /// <summary>True once a sign-in succeeded and the main window was opened.</summary>
    public bool SignedIn { get; private set; }

    public LoginWindow(string? message = null, bool blank = false)
    {
        InitializeComponent();

        var s = SettingsStore.Current;
        ServerBox.Text = blank ? "" : s.Server ?? "";
        UserBox.Text = blank ? "" : s.Username ?? "";
        if (blank) Title = "Add account - XtreamLive";
        RememberBox.IsChecked = s.RememberLogin;
        if (message is not null) ShowError(message);

        Loaded += (_, _) =>
        {
            if (ServerBox.Text.Length == 0) ServerBox.Focus();
            else if (UserBox.Text.Length == 0) UserBox.Focus();
            else PassBox.Focus();
        };
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorBox.Visibility = Visibility.Visible;
    }

    private async void SignIn_Click(object sender, RoutedEventArgs e)
    {
        ErrorBox.Visibility = Visibility.Collapsed;

        if (ServerBox.Text.Trim().Length == 0) { ShowError("Enter your server address."); ServerBox.Focus(); return; }
        if (UserBox.Text.Trim().Length == 0) { ShowError("Enter your username."); UserBox.Focus(); return; }
        if (PassBox.Password.Length == 0) { ShowError("Enter your password."); PassBox.Focus(); return; }

        SetBusy(true);
        try
        {
            var client = new XtreamClient(ServerBox.Text, UserBox.Text, PassBox.Password);
            var account = await client.LoginAsync();

            var s = SettingsStore.Current;
            bool accountChanged = !string.Equals(s.Server, client.BaseUrl, StringComparison.OrdinalIgnoreCase) || s.Username != client.Username;
            if (accountChanged)
            {
                s.WorkingVariants.Clear();
                s.PreferredFormat = null;
                s.BadStreams.Clear();
                s.LastCategoryId = null;
                s.LastChannelKey = null;
            }
            s.Server = client.BaseUrl;
            s.Username = client.Username;
            s.RememberLogin = RememberBox.IsChecked == true;
            if (s.RememberLogin) { SettingsStore.SetPassword(PassBox.Password); SettingsStore.RememberAccount(); }
            else s.ProtectedPassword = null;
            SettingsStore.Save();

            SignedIn = true;
            App.ShowMain(client, account);
            Close();
        }
        catch (XtreamException ex)
        {
            ShowError(ex.Message);
            SetBusy(false);
        }
    }

    private void SetBusy(bool busy)
    {
        SignInButton.IsEnabled = !busy;
        ServerBox.IsEnabled = UserBox.IsEnabled = PassBox.IsEnabled = !busy;
        BusyText.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }
}
