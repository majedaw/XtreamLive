using System.Globalization;

namespace XtreamLive.Services;

/// <summary>One program in the TV guide.</summary>
/// <param name="ServerStart">Start in the provider's own clock (needed for catch-up links).</param>
/// <param name="HasArchive">The provider says a recording of this program exists.</param>
public sealed record EpgItem(string Title, string? Description, DateTime StartUtc, DateTime EndUtc,
                             DateTime? ServerStart = null, bool HasArchive = false)
{
    public string TimeText => $"{StartUtc.ToLocalTime():t} – {EndUtc.ToLocalTime():t}";
    public double Progress(DateTime nowUtc) =>
        Math.Clamp((nowUtc - StartUtc).TotalSeconds / Math.Max(1, (EndUtc - StartUtc).TotalSeconds), 0, 1);
    public bool IsNow(DateTime nowUtc) => StartUtc <= nowUtc && EndUtc > nowUtc;
    public int DurationMinutes => Math.Max(1, (int)Math.Ceiling((EndUtc - StartUtc).TotalMinutes));

    internal EpgItem Shifted(TimeSpan by) => this with
    {
        StartUtc = StartUtc - by,
        EndUtc = EndUtc - by,
        ServerStart = ServerStart - by,
    };
}

/// <summary>TV guide data, fetched on demand and cached per channel.</summary>
public sealed class EpgService
{
    private static readonly TimeSpan CacheLife = TimeSpan.FromMinutes(15);
    private readonly XtreamClient _client;
    private readonly Dictionary<string, (DateTime Fetched, List<EpgItem> Items)> _cache = new();
    private readonly Dictionary<string, (DateTime Fetched, List<EpgItem> Items)> _dayCache = new();
    private readonly object _lock = new();
    private readonly SemaphoreSlim _dayLimiter = new(4, 4); // the full guide loads many channels: max 4 at once

    /// <summary>Learned correction for providers whose guide runs late (e.g. +1 hour). Zero until detected.</summary>
    public TimeSpan Shift { get; private set; }

    public EpgService(XtreamClient client) => _client = client;

    /// <summary>Which stream to ask the guide for: one that has a guide id, preferring the version playing.</summary>
    public static string? StreamFor(ChannelGroup g, ChannelVariant? playing = null)
    {
        if (playing is not null && HasGuideId(playing)) return playing.Stream.Id;
        return (g.Variants.FirstOrDefault(HasGuideId) ?? playing ?? g.Variants.FirstOrDefault())?.Stream.Id;
    }

    private static bool HasGuideId(ChannelVariant v) => !string.IsNullOrWhiteSpace(v.Stream.EpgChannelId);

    /// <summary>False when the provider gives no guide id for any version (the panel then never has guide data).</summary>
    public static bool MayHaveGuide(ChannelGroup g) => g.Variants.Any(HasGuideId);

    public async Task<(EpgItem? Now, EpgItem? Next)> GetNowNextAsync(ChannelGroup g, ChannelVariant? playing = null)
    {
        var id = StreamFor(g, playing);
        if (id is null) return (null, null);
        var now = DateTime.UtcNow;

        List<EpgItem>? items = null;
        lock (_lock)
        {
            // Reuse while fresh and it still knows both "now" and "next".
            if (_cache.TryGetValue(id, out var c) && now - c.Fetched < CacheLife &&
                (c.Items.Count == 0 || c.Items.Count(i => i.EndUtc > now) >= 2))
                items = c.Items;
        }
        if (items is null)
        {
            try { items = await _client.GetShortEpgAsync(id, 4); }
            catch { items = new(); }

            // The panel's short guide always starts with the program on air now. When its first program
            // starts in the future instead, the provider's guide times are shifted (typically +1 hour):
            // move everything back by whole hours so the first program covers "now".
            if (items.Count > 0 && !items.Any(i => i.IsNow(now)))
            {
                var ahead = items[0].StartUtc - now;
                if (ahead > TimeSpan.Zero && ahead <= TimeSpan.FromHours(3))
                {
                    var shift = TimeSpan.FromHours(Math.Ceiling(ahead.TotalHours));
                    if (Shift != shift) PlaybackLog.Write($"guide: provider times run {shift.TotalHours:0}h late, correcting");
                    Shift = shift;
                }
            }
            if (Shift > TimeSpan.Zero && !items.Any(i => i.IsNow(now))) items = items.Select(i => i.Shifted(Shift)).ToList();
            lock (_lock) { _cache[id] = (DateTime.UtcNow, items); }
        }

        var current = items.FirstOrDefault(i => i.IsNow(now));
        var next = items.FirstOrDefault(i => i.StartUtc >= (current?.EndUtc ?? now));
        return (current, next);
    }

    /// <summary>All programs the provider knows for this channel (past days for catch-up, and upcoming).</summary>
    public async Task<List<EpgItem>> GetFullAsync(ChannelGroup g, CancellationToken ct = default)
    {
        var id = StreamFor(g);
        if (id is null) return new();
        lock (_lock)
        {
            if (_dayCache.TryGetValue(id, out var c) && DateTime.UtcNow - c.Fetched < CacheLife) return c.Items;
        }

        await _dayLimiter.WaitAsync(ct);
        List<EpgItem> items;
        try
        {
            var (list, nowPlaying) = await _client.GetFullEpgAsync(id, ct);
            items = list;
            // The panel marks which program it thinks is on now: if that one starts in the future, its times run late.
            var now = DateTime.UtcNow;
            if (nowPlaying is { } np && np.StartUtc > now && np.StartUtc - now <= TimeSpan.FromHours(3))
                Shift = TimeSpan.FromHours(Math.Ceiling((np.StartUtc - now).TotalHours));
            if (Shift > TimeSpan.Zero) items = items.Select(i => i.Shifted(Shift)).ToList();
        }
        catch (OperationCanceledException) { throw; }
        catch { items = new(); }
        finally { _dayLimiter.Release(); }

        lock (_lock) { _dayCache[id] = (DateTime.UtcNow, items); }
        return items;
    }

    /// <summary>Parses the panel's "yyyy-MM-dd HH:mm:ss" (provider clock).</summary>
    internal static DateTime? ParseServerTime(string? s) =>
        DateTime.TryParseExact(s, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
}
