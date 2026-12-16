using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using XtreamLive.Models;

namespace XtreamLive.Services;

/// <summary>Remembers which quality version of a channel actually worked.</summary>
public sealed class VariantMemory
{
    public string StreamId { get; set; } = "";
    public string Format { get; set; } = "ts";
    public DateTime SavedUtc { get; set; }
}

public sealed class AppSettings
{
    public string? Server { get; set; }
    public string? Username { get; set; }
    public string? ProtectedPassword { get; set; }   // DPAPI-encrypted, base64
    public bool RememberLogin { get; set; } = true;

    public int Volume { get; set; } = 80;
    public string? LastCategoryId { get; set; }

    /// <summary>Country tags to show. null = show everything.</summary>
    public List<string>? AllowedCountries { get; set; }

    /// <summary>Stream format that worked last on this server ("ts" or "m3u8").</summary>
    public string? PreferredFormat { get; set; }

    /// <summary>Per channel group key: the best version that played well.</summary>
    public Dictionary<string, VariantMemory> WorkingVariants { get; set; } = new();

    /// <summary>Stream ids found broken (e.g. claim 60 fps but deliver ~30) and when; skipped for a few days.</summary>
    public Dictionary<string, DateTime> BadStreams { get; set; } = new();

    // ---- Comfort (phase 2) ----

    /// <summary>Channel group keys, in the order they were added.</summary>
    public List<string> Favorites { get; set; } = new();

    /// <summary>Recently watched channel group keys, newest first.</summary>
    public List<string> Recent { get; set; } = new();

    /// <summary>Provider category ids the user hid.</summary>
    public List<string> HiddenCategories { get; set; } = new();

    /// <summary>The user's own channel groups ("My Sports").</summary>
    public List<CustomGroup> CustomGroups { get; set; } = new();

    public bool CleanNames { get; set; } = true;
    public bool ResumeOnStart { get; set; } = true;
    public string? LastChannelKey { get; set; }

    // ---- Power (phase 3) ----

    /// <summary>Every account signed in to with "remember me" (passwords DPAPI-encrypted).</summary>
    public List<SavedAccount> Accounts { get; set; } = new();

    public string? Theme { get; set; }
    public string? Accent { get; set; }

    /// <summary>Parental PIN: salted SHA-256 (hex), null = no PIN.</summary>
    public string? PinHash { get; set; }
    public string? PinSalt { get; set; }

    /// <summary>Category ids (provider ids) that need the PIN.</summary>
    public List<string> LockedCategories { get; set; } = new();

    /// <summary>Also lock every category that looks adult (XXX, 18+, adult…).</summary>
    public bool LockAdult { get; set; } = true;

    // ---- Sports Center (phase 4) ----

    /// <summary>League ids shown in the Sports Center. null = the defaults.</summary>
    public List<string>? SportsLeagues { get; set; }

    public List<FollowedTeam> FollowedTeams { get; set; } = new();

    public List<SportsReminder> SportsReminders { get; set; } = new();

    /// <summary>Pop up score changes and results for followed teams.</summary>
    public bool SportsScoreAlerts { get; set; } = true;

    /// <summary>Minutes before kick-off that reminders pop up.</summary>
    public int ReminderMinutes { get; set; } = 5;

    // Phase 5: updates. UpdateUrl = GitHub repo URL (https://github.com/owner/repo), a web folder URL or a local folder.
    public string? UpdateUrl { get; set; }
    public bool AutoUpdate { get; set; } = true;
}

public sealed class FollowedTeam
{
    public string LeagueId { get; set; } = "";
    public string TeamId { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Logo { get; set; }
}

public sealed class SportsReminder
{
    public string LeagueId { get; set; } = "";
    public string EventId { get; set; } = "";
    public string Title { get; set; } = "";
    public DateTime StartUtc { get; set; }
    /// <summary>Made automatically for a followed team (the user can still remove it).</summary>
    public bool Auto { get; set; }
    public bool Notified { get; set; }
    /// <summary>The user turned off an automatic reminder: don't add it again.</summary>
    public bool Dismissed { get; set; }
    public string Key => $"{LeagueId}:{EventId}";
}

public sealed class SavedAccount
{
    public string Server { get; set; } = "";
    public string Username { get; set; } = "";
    public string? ProtectedPassword { get; set; }

    public string Display => $"{Username} @ {(Uri.TryCreate(Server, UriKind.Absolute, out var u) ? u.Host : Server)}";

    public bool Matches(string? server, string? user) =>
        string.Equals(Server, server, StringComparison.OrdinalIgnoreCase) && Username == user;
}

public sealed class CustomGroup
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "";
    public List<string> Keys { get; set; } = new();
}

/// <summary>Stores settings and the channel cache under %AppData%\XtreamLive.</summary>
public static class SettingsStore
{
    public static string Folder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "XtreamLive");

    private static string SettingsPath => Path.Combine(Folder, "settings.json");
    private static string CachePath => Path.Combine(Folder, "channels-cache.json");

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("XtreamLive.v1");
    private static readonly object Gate = new();

    public static AppSettings Current { get; private set; } = new();

    public static void Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
                Current = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath)) ?? new();
        }
        catch
        {
            Current = new(); // corrupt file: start fresh rather than crash
        }
    }

    public static void Save()
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(Folder);
                var tmp = SettingsPath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(Current, JsonOpts));
                File.Move(tmp, SettingsPath, overwrite: true);
            }
            catch (Exception ex)
            {
                // Settings are best-effort, but leave a trace so problems can be found.
                try { File.AppendAllText(Path.Combine(Folder, "error.log"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] Saving settings failed: {ex}\n\n"); }
                catch { }
            }
        }
    }

    public static void SetPassword(string password) =>
        Current.ProtectedPassword = Convert.ToBase64String(
            ProtectedData.Protect(Encoding.UTF8.GetBytes(password), Entropy, DataProtectionScope.CurrentUser));

    public static string? GetPassword()
    {
        if (string.IsNullOrEmpty(Current.ProtectedPassword)) return null;
        try
        {
            return Encoding.UTF8.GetString(
                ProtectedData.Unprotect(Convert.FromBase64String(Current.ProtectedPassword), Entropy, DataProtectionScope.CurrentUser));
        }
        catch
        {
            return null; // e.g. copied from another Windows user
        }
    }

    /// <summary>Adds or updates the active login in the saved accounts list.</summary>
    public static void RememberAccount()
    {
        var c = Current;
        if (string.IsNullOrEmpty(c.Server) || string.IsNullOrEmpty(c.Username) || c.ProtectedPassword is null) return;
        var existing = c.Accounts.FirstOrDefault(a => a.Matches(c.Server, c.Username));
        if (existing is null) c.Accounts.Add(new SavedAccount { Server = c.Server, Username = c.Username, ProtectedPassword = c.ProtectedPassword });
        else existing.ProtectedPassword = c.ProtectedPassword;
    }

    /// <summary>Makes a saved account the active one. Per-server stream memory is reset.</summary>
    public static void ActivateAccount(SavedAccount a)
    {
        var c = Current;
        c.Server = a.Server;
        c.Username = a.Username;
        c.ProtectedPassword = a.ProtectedPassword;
        c.RememberLogin = true;
        c.WorkingVariants.Clear();
        c.BadStreams.Clear();
        c.PreferredFormat = null;
        c.LastCategoryId = null;
        c.LastChannelKey = null;
        Save();
        try { File.Delete(CachePath); } catch { }
    }

    public static void ForgetAccount(SavedAccount a)
    {
        Current.Accounts.RemoveAll(x => x.Matches(a.Server, a.Username));
        Save();
    }

    public static void ClearLogin()
    {
        Current.Accounts.RemoveAll(x => x.Matches(Current.Server, Current.Username));
        Current.ProtectedPassword = null;
        Current.WorkingVariants.Clear();
        Current.PreferredFormat = null;
        Save();
        try { File.Delete(CachePath); } catch { }
    }

    // ---- Channel cache (fast startup) ----

    private static string CacheKey(string server, string user) => server.ToLowerInvariant() + "|" + user;

    private sealed class CacheFile
    {
        public string Account { get; set; } = "";
        public ChannelCacheData Data { get; set; } = new();
    }

    public static ChannelCacheData? LoadCache(string server, string user)
    {
        try
        {
            if (!File.Exists(CachePath)) return null;
            var f = JsonSerializer.Deserialize<CacheFile>(File.ReadAllText(CachePath));
            return f is not null && f.Account == CacheKey(server, user) ? f.Data : null;
        }
        catch { return null; }
    }

    public static void SaveCache(string server, string user, ChannelCacheData data)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var tmp = CachePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(new CacheFile { Account = CacheKey(server, user), Data = data }));
            File.Move(tmp, CachePath, overwrite: true);
        }
        catch { }
    }
}
