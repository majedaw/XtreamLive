using Velopack;
using XtreamLive.Services;

namespace XtreamLive;

/// <summary>
/// Entry point. Velopack must run first: during install, update and uninstall the setup starts this exe
/// with special arguments, the hooks below run, and the process exits before any window opens.
/// </summary>
public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        VelopackApp.Build()
            // Keep "Start with Windows" pointing at the installed launcher after an update.
            .OnAfterUpdateFastCallback(_ => StartupService.RefreshPath())
            // Leave nothing behind in the Run key when uninstalled. Settings in %AppData% are kept.
            .OnBeforeUninstallFastCallback(_ => { try { StartupService.SetEnabled(false); } catch { } })
            .Run();

        var app = new App();
        app.InitializeComponent();
        app.Run();
    }
}
