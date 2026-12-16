namespace XtreamLive.Models;

/// <summary>Account details returned by player_api.php on login.</summary>
public sealed class AccountInfo
{
    public bool Authenticated { get; init; }
    public string Status { get; init; } = "";
    public DateTime? ExpiresUtc { get; init; }
    public DateTime? CreatedUtc { get; init; }
    public int MaxConnections { get; init; }
    public int ActiveConnections { get; init; }
    public bool IsTrial { get; init; }
    public string Message { get; init; } = "";
    public List<string> AllowedFormats { get; init; } = new();
    public string ServerTimezone { get; init; } = "";
    public string ServerTimeNow { get; init; } = "";

    public bool IsActive => Status.Equals("Active", StringComparison.OrdinalIgnoreCase);

    public string ExpiryText => ExpiresUtc is { } d ? d.ToLocalTime().ToString("yyyy-MM-dd") : "never";

    public int? DaysLeft => ExpiresUtc is { } d ? (int)Math.Floor((d - DateTime.UtcNow).TotalDays) : null;
}

public sealed class LiveCategory
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
}

/// <summary>One raw stream from the provider (one quality version of a channel).</summary>
public sealed class LiveStream
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string CategoryId { get; init; } = "";
    public string? Icon { get; init; }
    public string? EpgChannelId { get; init; }
    public int Num { get; init; }
    /// <summary>The provider keeps past programs of this channel (catch-up / replay).</summary>
    public bool TvArchive { get; init; }
    /// <summary>How many days back catch-up goes.</summary>
    public int TvArchiveDays { get; init; }
}

/// <summary>Cached snapshot of everything we need to show the channel list instantly at startup.</summary>
public sealed class ChannelCacheData
{
    public DateTime SavedUtc { get; set; }
    public List<LiveCategory> Categories { get; set; } = new();
    public List<LiveStream> Streams { get; set; } = new();
}
