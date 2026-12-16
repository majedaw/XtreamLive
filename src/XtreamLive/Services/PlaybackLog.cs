using System.IO;

namespace XtreamLive.Services;

/// <summary>
/// Small rolling log of playback health (%AppData%\XtreamLive\playback.log),
/// so stutters and freezes can be diagnosed from facts instead of guesses.
/// Never contains the server address, username or password.
/// </summary>
public static class PlaybackLog
{
    private static readonly object Gate = new();
    private static string PathName => System.IO.Path.Combine(SettingsStore.Folder, "playback.log");
    private const long MaxBytes = 1_000_000;

    public static void Write(string line)
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(SettingsStore.Folder);
                var fi = new FileInfo(PathName);
                if (fi.Exists && fi.Length > MaxBytes)
                {
                    var old = PathName + ".old";
                    File.Move(PathName, old, overwrite: true);
                }
                File.AppendAllText(PathName, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {line}\n");
            }
            catch { /* logging must never break playback */ }
        }
    }
}
