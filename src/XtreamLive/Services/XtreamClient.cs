using System.Net.Http;
using System.Text.Json;
using XtreamLive.Models;

namespace XtreamLive.Services;

public sealed class XtreamException(string message, Exception? inner = null, bool isAccountProblem = false) : Exception(message, inner)
{
    /// <summary>True when the login itself is bad (wrong password, expired, banned) rather than a network problem.</summary>
    public bool IsAccountProblem { get; } = isAccountProblem;
}

/// <summary>
/// Talks to an Xtream Codes panel. Only the LIVE endpoints are used —
/// VOD (movies) and series endpoints are intentionally never called.
/// </summary>
public sealed class XtreamClient
{
    private static readonly HttpClient Http = CreateHttp();

    public string BaseUrl { get; }
    public string Username { get; }
    private readonly string _password;

    public XtreamClient(string server, string username, string password)
    {
        BaseUrl = NormalizeServer(server);
        Username = username.Trim();
        _password = password;
    }

    private static HttpClient CreateHttp()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        };
        var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(45) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("XtreamLive/1.0");
        return http;
    }

    /// <summary>Accepts "host:port", "http://host:port/", or a pasted player_api/get.php URL.</summary>
    public static string NormalizeServer(string server)
    {
        var s = server.Trim();
        if (s.Length == 0) throw new XtreamException("Enter your server address.");
        if (!s.Contains("://")) s = "http://" + s;
        if (!Uri.TryCreate(s, UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https"))
            throw new XtreamException("That server address doesn't look right. Example: http://example.com:8080");
        return uri.GetLeftPart(UriPartial.Authority);
    }

    private string ApiUrl(string? action = null) =>
        $"{BaseUrl}/player_api.php?username={Uri.EscapeDataString(Username)}&password={Uri.EscapeDataString(_password)}"
        + (action is null ? "" : $"&action={action}");

    /// <summary>Stream URL for a live channel. ext is "ts" or "m3u8".</summary>
    public string StreamUrl(string streamId, string ext) =>
        $"{BaseUrl}/live/{Uri.EscapeDataString(Username)}/{Uri.EscapeDataString(_password)}/{streamId}.{ext}";

    private async Task<JsonDocument> GetJsonAsync(string url, CancellationToken ct)
    {
        HttpResponseMessage resp;
        try
        {
            resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        }
        catch (TaskCanceledException e) when (!ct.IsCancellationRequested)
        {
            throw new XtreamException("The server took too long to answer. Try again.", e);
        }
        catch (HttpRequestException e)
        {
            throw new XtreamException("Can't reach the server. Check the address and your internet connection.", e);
        }

        using (resp)
        {
            if ((int)resp.StatusCode is 401 or 403)
                throw new XtreamException("The server refused the login. Check your username and password.", isAccountProblem: true);
            if (!resp.IsSuccessStatusCode)
                throw new XtreamException($"The server answered with an error ({(int)resp.StatusCode}).");

            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            try
            {
                return await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            }
            catch (JsonException e)
            {
                throw new XtreamException("The server's reply wasn't understood. Is this an Xtream Codes server?", e);
            }
        }
    }

    public async Task<AccountInfo> LoginAsync(CancellationToken ct = default)
    {
        using var doc = await GetJsonAsync(ApiUrl(), ct);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("user_info", out var ui) || ui.ValueKind != JsonValueKind.Object)
            throw new XtreamException("Wrong username or password.", isAccountProblem: true);

        root.TryGetProperty("server_info", out var si);
        var info = new AccountInfo
        {
            Authenticated = Str(ui, "auth") == "1",
            Status = Str(ui, "status") ?? "",
            ExpiresUtc = long.TryParse(Str(ui, "exp_date"), out var exp) && exp > 0
                ? DateTimeOffset.FromUnixTimeSeconds(exp).UtcDateTime : null,
            CreatedUtc = long.TryParse(Str(ui, "created_at"), out var cr) && cr > 0
                ? DateTimeOffset.FromUnixTimeSeconds(cr).UtcDateTime : null,
            MaxConnections = int.TryParse(Str(ui, "max_connections"), out var mc) ? mc : 1,
            ActiveConnections = int.TryParse(Str(ui, "active_cons"), out var ac) ? ac : 0,
            IsTrial = Str(ui, "is_trial") == "1",
            Message = Str(ui, "message") ?? "",
            AllowedFormats = ui.TryGetProperty("allowed_output_formats", out var f) && f.ValueKind == JsonValueKind.Array
                ? f.EnumerateArray().Select(x => x.ToString().ToLowerInvariant()).ToList()
                : new List<string>(),
            ServerTimezone = si.ValueKind == JsonValueKind.Object ? Str(si, "timezone") ?? "" : "",
            ServerTimeNow = si.ValueKind == JsonValueKind.Object ? Str(si, "time_now") ?? "" : "",
        };

        if (!info.Authenticated) throw new XtreamException("Wrong username or password.", isAccountProblem: true);
        if (!info.IsActive)
            throw new XtreamException(info.Status.ToLowerInvariant() switch
            {
                "expired" => $"Your subscription expired on {info.ExpiryText}.",
                "banned" => "This account has been banned by the provider.",
                "disabled" => "This account is disabled by the provider.",
                _ => $"Your account status is \"{info.Status}\".",
            }, isAccountProblem: true);
        return info;
    }

    public async Task<List<LiveCategory>> GetLiveCategoriesAsync(CancellationToken ct = default)
    {
        using var doc = await GetJsonAsync(ApiUrl("get_live_categories"), ct);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return new();
        return doc.RootElement.EnumerateArray()
            .Select(e => new LiveCategory { Id = Str(e, "category_id") ?? "", Name = (Str(e, "category_name") ?? "").Trim() })
            .Where(c => c.Id.Length > 0)
            .ToList();
    }

    public async Task<List<LiveStream>> GetLiveStreamsAsync(CancellationToken ct = default)
    {
        using var doc = await GetJsonAsync(ApiUrl("get_live_streams"), ct);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return new();
        var list = new List<LiveStream>();
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            // Some panels mix other types into this list; keep live only.
            var type = Str(e, "stream_type");
            if (type is not null && type != "live" && type != "created_live") continue;

            var id = Str(e, "stream_id");
            if (string.IsNullOrEmpty(id)) continue;
            list.Add(new LiveStream
            {
                Id = id,
                Name = (Str(e, "name") ?? "").Trim(),
                CategoryId = Str(e, "category_id") ?? "",
                Icon = NullIfEmpty(Str(e, "stream_icon")),
                EpgChannelId = NullIfEmpty(Str(e, "epg_channel_id")),
                Num = int.TryParse(Str(e, "num"), out var n) ? n : 0,
                TvArchive = Str(e, "tv_archive") == "1",
                TvArchiveDays = int.TryParse(Str(e, "tv_archive_duration"), out var days) ? days : 0,
            });
        }
        return list;
    }

    /// <summary>Upcoming programs for one channel (now, next, ...). Empty when the provider has no guide for it.</summary>
    public async Task<List<EpgItem>> GetShortEpgAsync(string streamId, int limit = 4, CancellationToken ct = default)
    {
        using var doc = await GetJsonAsync(ApiUrl("get_short_epg") + $"&stream_id={Uri.EscapeDataString(streamId)}&limit={limit}", ct);
        var list = new List<EpgItem>();
        if (doc.RootElement.ValueKind != JsonValueKind.Object ||
            !doc.RootElement.TryGetProperty("epg_listings", out var items) || items.ValueKind != JsonValueKind.Array)
            return list;

        foreach (var e in items.EnumerateArray())
            if (ParseEpg(e) is { } item) list.Add(item);
        return list.OrderBy(i => i.StartUtc).ToList();
    }

    /// <summary>The whole guide the panel has for one channel (past days with catch-up info, and upcoming).</summary>
    public async Task<(List<EpgItem> Items, EpgItem? NowPlaying)> GetFullEpgAsync(string streamId, CancellationToken ct = default)
    {
        using var doc = await GetJsonAsync(ApiUrl("get_simple_data_table") + $"&stream_id={Uri.EscapeDataString(streamId)}", ct);
        var list = new List<EpgItem>();
        EpgItem? nowPlaying = null;
        if (doc.RootElement.ValueKind != JsonValueKind.Object ||
            !doc.RootElement.TryGetProperty("epg_listings", out var items) || items.ValueKind != JsonValueKind.Array)
            return (list, null);

        foreach (var e in items.EnumerateArray())
        {
            if (ParseEpg(e) is not { } item) continue;
            list.Add(item);
            if (Str(e, "now_playing") == "1") nowPlaying = item;
        }
        // Some panels list the same program twice; keep one per start time.
        list = list.GroupBy(i => i.StartUtc).Select(x => x.First()).OrderBy(i => i.StartUtc).ToList();
        return (list, nowPlaying);
    }

    private static EpgItem? ParseEpg(JsonElement e)
    {
        if (!long.TryParse(Str(e, "start_timestamp"), out var start) || !long.TryParse(Str(e, "stop_timestamp"), out var stop)) return null;
        var title = Decode(Str(e, "title"));
        if (string.IsNullOrWhiteSpace(title) || stop <= start) return null;
        return new EpgItem(title.Trim(), Decode(Str(e, "description"))?.Trim(),
            DateTimeOffset.FromUnixTimeSeconds(start).UtcDateTime, DateTimeOffset.FromUnixTimeSeconds(stop).UtcDateTime,
            EpgService.ParseServerTime(Str(e, "start")), Str(e, "has_archive") == "1");
    }

    /// <summary>Catch-up link: a past program, by its start in the provider's clock and length in minutes.</summary>
    public string TimeshiftUrl(string streamId, DateTime serverStart, int minutes) =>
        $"{BaseUrl}/timeshift/{Uri.EscapeDataString(Username)}/{Uri.EscapeDataString(_password)}/{minutes}/" +
        $"{serverStart:yyyy-MM-dd:HH-mm}/{streamId}.ts";

    // ---- speed test (API only: the stream connection is never touched) ----

    /// <summary>Round-trip time of a small request to the panel, in ms.</summary>
    public async Task<double> PingAsync(CancellationToken ct = default)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        using var resp = await Http.GetAsync(ApiUrl(), HttpCompletionOption.ResponseHeadersRead, ct);
        sw.Stop();
        return sw.Elapsed.TotalMilliseconds;
    }

    /// <summary>Downloads the full channel list once and returns (bytes, seconds).</summary>
    public async Task<(long Bytes, double Seconds)> MeasureDownloadAsync(CancellationToken ct = default)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        using var resp = await Http.GetAsync(ApiUrl("get_live_streams"), HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        await using var s = await resp.Content.ReadAsStreamAsync(ct);
        var buffer = new byte[81920];
        long total = 0;
        int read;
        var firstByte = TimeSpan.Zero;
        while ((read = await s.ReadAsync(buffer, ct)) > 0)
        {
            if (total == 0) firstByte = sw.Elapsed; // ignore the server's "thinking" time
            total += read;
        }
        sw.Stop();
        return (total, Math.Max(0.001, (sw.Elapsed - firstByte).TotalSeconds));
    }

    /// <summary>Guide text is usually base64; some panels send plain text.</summary>
    private static string? Decode(string? s)
    {
        if (string.IsNullOrEmpty(s)) return s;
        if (s.Length % 4 == 0 && System.Text.RegularExpressions.Regex.IsMatch(s, @"^[A-Za-z0-9+/]+={0,2}$"))
        {
            try { return System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(s)); } catch { }
        }
        return s;
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    /// <summary>Xtream panels return numbers as strings or ints inconsistently; read either.</summary>
    private static string? Str(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var v)) return null;
        return v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Number => v.GetRawText(),
            JsonValueKind.True => "1",
            JsonValueKind.False => "0",
            _ => null,
        };
    }
}
