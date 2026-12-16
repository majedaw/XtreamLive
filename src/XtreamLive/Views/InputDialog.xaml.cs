using System.Windows;

namespace XtreamLive.Views;

/// <summary>Small dark dialog asking for one line of text (e.g. a group name) or a hidden PIN.</summary>
public partial class InputDialog : Window
{
    private readonly Func<string, string?>? _validate;
    private readonly bool _secret;

    public string Value => _secret ? Secret.Password : Input.Text.Trim();

    private InputDialog(string title, string prompt, string initial, string okText, Func<string, string?>? validate, bool secret)
    {
        InitializeComponent();
        _secret = secret;
        TitleText.Text = title;
        PromptText.Text = prompt;
        PromptText.Visibility = string.IsNullOrEmpty(prompt) ? Visibility.Collapsed : Visibility.Visible;
        Input.Text = initial;
        OkButton.Content = okText;
        _validate = validate;
        if (secret)
        {
            Input.Visibility = Visibility.Collapsed;
            Secret.Visibility = Visibility.Visible;
        }
        Loaded += (_, _) =>
        {
            if (secret) Secret.Focus();
            else { Input.Focus(); Input.SelectAll(); }
        };
        MouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource is not System.Windows.Controls.TextBox && e.OriginalSource is not System.Windows.Controls.PasswordBox) DragMove();
        };
    }

    /// <summary>Returns the text entered, or null if cancelled. validate returns an error message or null.</summary>
    public static string? Ask(Window owner, string title, string prompt, string initial = "", string okText = "Save",
                              Func<string, string?>? validate = null)
    {
        var d = new InputDialog(title, prompt, initial, okText, validate, secret: false) { Owner = owner };
        return d.ShowDialog() == true ? d.Value : null;
    }

    /// <summary>Asks for a PIN (hidden digits). Returns null if cancelled.</summary>
    public static string? AskPin(Window owner, string title, string prompt, string okText = "OK", Func<string, string?>? validate = null)
    {
        var d = new InputDialog(title, prompt, "", okText, validate, secret: true) { Owner = owner };
        return d.ShowDialog() == true ? d.Value : null;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        var error = Value.Length == 0 ? (_secret ? "Enter the PIN" : "Type a name") : _validate?.Invoke(Value);
        if (error is not null)
        {
            ErrorText.Text = error;
            ErrorText.Visibility = Visibility.Visible;
            if (_secret) { Secret.Clear(); Secret.Focus(); }
            return;
        }
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
