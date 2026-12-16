using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.IO;

namespace XtreamLive.Services.Sports;

/// <summary>
/// Fixtures, live scores and TV listings. ESPN's public JSON for the big leagues (it includes broadcasters),
/// TheSportsDB (free tier) for fighting, motorsport, rugby, cricket and AFL.
/// Only public sports data is requested; nothing about the user or their provider is ever sent.
/// </summary>
public sealed class SportsService
{
    private static SportsService? _instance;
    public static SportsService Instance => _instance ??= new SportsService();

    private static League Espn(string id, string name, string sport, string path, string shortName, params string[] words) =>
        new(id, name, sport, SportsSource.Espn, path, shortName) { ChannelWords = words };
    private static League Sdb(string id, string name, string sport, string leagueId, string shortName, params string[] words) =>
        new(id, name, sport, SportsSource.SportsDb, leagueId, shortName) { ChannelWords = words };

    public static readonly League[] Catalog =
    {
        Espn("nfl", "NFL", "American football", "football/nfl", "NFL", "NFL"),
        Espn("ncaaf", "College football", "American football", "football/college-football", "NCAAF", "NCAAF", "College Football"),
        Espn("nba", "NBA", "Basketball", "basketball/nba", "NBA", "NBA"),
        Espn("wnba", "WNBA", "Basketball", "basketball/wnba", "WNBA", "WNBA"),
        Espn("ncaab", "College basketball", "Basketball", "basketball/mens-college-basketball", "NCAAB", "NCAAB", "NCAA", "College Basketball", "College Hoops"),
        Espn("nhl", "NHL", "Hockey", "hockey/nhl", "NHL", "NHL"),
        Espn("mlb", "MLB", "Baseball", "baseball/mlb", "MLB", "MLB"),
        Espn("ncaasb", "Women's college softball", "Softball", "baseball/college-softball", "NCAA SB", "Softball", "College Softball", "NCAA", "SEC Network", "ACC Network", "Big Ten"),
        Espn("atp", "Tennis - Men (ATP)", "Tennis", "tennis/atp", "ATP", "Tennis", "ATP"),
        Espn("wta", "Tennis - Women (WTA)", "Tennis", "tennis/wta", "WTA", "Tennis", "WTA"),
        Espn("eng.1", "Premier League", "Soccer", "soccer/eng.1", "EPL", "Premier League", "EPL"),
        Espn("eng.2", "EFL Championship", "Soccer", "soccer/eng.2", "EFL", "EFL", "Championship"),
        Espn("esp.1", "LaLiga", "Soccer", "soccer/esp.1", "LaLiga", "LaLiga", "La Liga"),
        Espn("ita.1", "Serie A", "Soccer", "soccer/ita.1", "Serie A", "Serie A"),
        Espn("ger.1", "Bundesliga", "Soccer", "soccer/ger.1", "BL", "Bundesliga"),
        Espn("fra.1", "Ligue 1", "Soccer", "soccer/fra.1", "L1", "Ligue 1"),
        Espn("ned.1", "Eredivisie", "Soccer", "soccer/ned.1", "ERE", "Eredivisie"),
        Espn("por.1", "Primeira Liga", "Soccer", "soccer/por.1", "POR", "Liga Portugal", "Primeira"),
        Espn("uefa.champions", "Champions League", "Soccer", "soccer/uefa.champions", "UCL", "Champions League", "UCL"),
        Espn("uefa.europa", "Europa League", "Soccer", "soccer/uefa.europa", "UEL", "Europa League", "UEL"),
        Espn("usa.1", "MLS", "Soccer", "soccer/usa.1", "MLS", "MLS"),
        Espn("mex.1", "Liga MX", "Soccer", "soccer/mex.1", "LMX", "Liga MX"),
        Espn("ksa.1", "Saudi Pro League", "Soccer", "soccer/ksa.1", "SPL", "Saudi", "Roshn"),
        Espn("fifa.world", "FIFA World Cup", "Soccer", "soccer/fifa.world", "WC", "World Cup", "FIFA"),
        Sdb("ufc", "UFC", "Fighting", "4443", "UFC", "UFC"),
        Sdb("boxing", "Boxing", "Fighting", "4445", "Boxing", "Boxing", "DAZN", "PPV"),
        Sdb("f1", "Formula 1", "Motorsport", "4370", "F1", "F1", "Formula 1", "Sky Sports F1"),
        Sdb("motogp", "MotoGP", "Motorsport", "4407", "MotoGP", "MotoGP"),
        Sdb("nascar", "NASCAR Cup", "Motorsport", "4393", "NASCAR", "NASCAR"),
        Sdb("urc", "United Rugby Championship", "Rugby", "4446", "URC", "URC", "Rugby"),
        Sdb("sixnations", "Six Nations", "Rugby", "4714", "6N", "Six Nations", "Rugby"),
        Sdb("ipl", "Indian Premier League", "Cricket", "4460", "IPL", "IPL", "Cricket"),
        Sdb("afl", "AFL", "Australian football", "4456", "AFL", "AFL"),
    };

    public static readonly string[] DefaultLeagues = { "nfl", "nba", "nhl", "eng.1", "uefa.champions" };

    public static League? Find(string id) => Catalog.FirstOrDefault(l => l.Id == id);

    private static readonly HttpClient Http = CreateHttp();
    private static HttpClient CreateHttp()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("XtreamLive/1.0");
        return h;
    }

    private readonly Dictionary<string, (DateTime Fetched, List<SportEvent> Events)> _cache = new();
    private readonly object _lock = new();
    private readonly SemaphoreSlim _sdbGate = new(1, 1);
    private DateTime _sdbLast = DateTime.MinValue;

    /// <summary>Events of one league on a local calendar day, by start time.</summary>
    public async Task<List<SportEvent>> GetDayAsync(League league, DateTime localDay, bool fresh = false, CancellationToken ct = default)
    {
        var day = localDay.Date;
        string key = $"{league.Id}|{day:yyyyMMdd}";
        // Today refreshes every minute (live scores); other days every 15 minutes.
        var life = day == DateTime.Today ? TimeSpan.FromSeconds(55) : TimeSpan.FromMinutes(15);
        // TheSportsDB's free tier allows 30 requests a minute (shared with the TV app on the same internet line),
        // so its leagues refresh at most every 5 minutes, even when asked for fresh scores.
        var minAge = league.Source == SportsSource.SportsDb ? TimeSpan.FromMinutes(5) : TimeSpan.Zero;
        if (minAge > life) life = minAge;
        List<SportEvent>? previous = null;
        lock (_lock)
        {
            if (_cache.TryGetValue(key, out var c))
            {
                previous = c.Events;
                var age = DateTime.UtcNow - c.Fetched;
                if ((!fresh && age < life) || age < minAge) return c.Events;
            }
        }

        // A local day can span two or three provider days, depending on the time zone.
        var startUtc = day.ToUniversalTime();
        var endUtc = day.AddDays(1).ToUniversalTime();
        var queryDays = new SortedSet<DateTime> { day };
        var offset = TimeZoneInfo.Local.GetUtcOffset(day);
        if (league.Source == SportsSource.Espn) { queryDays.Add(day.AddDays(-1)); queryDays.Add(day.AddDays(1)); }
        else queryDays.Add(offset > TimeSpan.Zero ? day.AddDays(-1) : day.AddDays(1));

        var all = new List<SportEvent>();
        int failed = 0;
        Exception? lastError = null;
        foreach (var d in queryDays)
        {
            try
            {
                all.AddRange(league.Source == SportsSource.Espn
                    ? await FetchEspnAsync(league, d, ct)
                    : await FetchSdbAsync(league, d, ct));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { failed++; lastError = ex; /* one bad day shouldn't hide the others */ }
        }
        // Nothing reached (offline): don't replace the saved games with an empty list.
        if (failed == queryDays.Count && lastError is not null) throw lastError;
        // Some provider days failed: keep the games we had from them rather than dropping them (fresh copies win).
        if (failed > 0 && previous is not null) all.AddRange(previous);

        var list = all.GroupBy(e => e.Id).Select(g => g.First())
                      .Where(e => e.StartUtc >= startUtc && e.StartUtc < endUtc)
                      .OrderBy(e => e.StartUtc).ThenBy(e => e.Title).ToList();
        lock (_lock) { _cache[key] = (DateTime.UtcNow, list); }
        ScheduleSave();
        return list;
    }

    /// <summary>
    /// The last games fetched for this league and day, however old (also from earlier runs of the app),
    /// so Sports Center can show them at once while fresh scores load.
    /// </summary>
    public List<SportEvent>? Saved(League league, DateTime localDay)
    {
        lock (_lock) return _cache.TryGetValue($"{league.Id}|{localDay.Date:yyyyMMdd}", out var c) ? c.Events : null;
    }

    // ------------------------------------------------------------------ saved between runs

    private sealed record SavedEvent(string Id, string League, string Title, DateTime StartUtc, EventState State, string StatusText,
                                     Team? Home, Team? Away, List<string> Broadcasts, string? Venue, string? Image);
    private sealed record SavedDay(DateTime Fetched, List<SavedEvent> Events);

    private static string SavePath => Path.Combine(SettingsStore.Folder, "sports-cache.json");
    private int _saveQueued;

    private SportsService()
    {
        try
        {
            if (!File.Exists(SavePath)) return;
            var saved = JsonSerializer.Deserialize<Dictionary<string, SavedDay>>(File.ReadAllText(SavePath));
            if (saved is null) return;
            var today = DateTime.Today.ToString("yyyyMMdd");
            foreach (var (key, day) in saved)
            {
                if (string.CompareOrdinal(key[(key.IndexOf('|') + 1)..], today) < 0) continue;   // past days: not needed
                var events = day.Events.Select(e => Find(e.League) is { } lg ? new SportEvent
                {
                    Id = e.Id, League = lg, Title = e.Title, StartUtc = e.StartUtc, State = e.State, StatusText = e.StatusText,
                    Home = e.Home, Away = e.Away, Broadcasts = e.Broadcasts, Venue = e.Venue, Image = e.Image,
                } : null).OfType<SportEvent>().ToList();
                _cache[key] = (day.Fetched, events);
            }
        }
        catch { /* a broken file just means a normal first load */ }
    }

    /// <summary>Writes the cache a couple of seconds after the last fetch, once, instead of after every league.</summary>
    private void ScheduleSave()
    {
        if (Interlocked.Exchange(ref _saveQueued, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            await Task.Delay(2000);
            Interlocked.Exchange(ref _saveQueued, 0);
            try
            {
                var today = DateTime.Today.ToString("yyyyMMdd");
                Dictionary<string, SavedDay> data;
                lock (_lock)
                    data = _cache.Where(kv => string.CompareOrdinal(kv.Key[(kv.Key.IndexOf('|') + 1)..], today) >= 0)
                        .ToDictionary(kv => kv.Key, kv => new SavedDay(kv.Value.Fetched, kv.Value.Events.Select(e =>
                            new SavedEvent(e.Id, e.League.Id, e.Title, e.StartUtc, e.State, e.StatusText, e.Home, e.Away,
                                           e.Broadcasts, e.Venue, e.Image)).ToList()));
                Directory.CreateDirectory(SettingsStore.Folder);
                var tmp = SavePath + ".tmp";
                await File.WriteAllTextAsync(tmp, JsonSerializer.Serialize(data));
                File.Move(tmp, SavePath, overwrite: true);
            }
            catch { }
        });
    }

    // ------------------------------------------------------------------ ESPN

    private static async Task<List<SportEvent>> FetchEspnAsync(League league, DateTime day, CancellationToken ct)
    {
        var url = $"https://site.api.espn.com/apis/site/v2/sports/{league.Path}/scoreboard?dates={day:yyyyMMdd}&limit=300";
        using var doc = JsonDocument.Parse(await Http.GetStringAsync(url, ct));
        var list = new List<SportEvent>();
        if (!doc.RootElement.TryGetProperty("events", out var events)) return list;
        if (league.Sport == "Tennis") return ParseTennis(league, events);

        foreach (var e in events.EnumerateArray())
        {
            if (!DateTime.TryParse(Str(e, "date"), CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var start)) continue;

            var (state, statusText) = EspnStatus(e);
            Team? home = null, away = null;
            var broadcasts = new List<string>();
            string? venue = null;
            if (e.TryGetProperty("competitions", out var comps) && comps.GetArrayLength() > 0)
            {
                var c = comps[0];
                if (c.TryGetProperty("competitors", out var competitors) && competitors.GetArrayLength() == 2 && league.Sport != "Fighting")
                {
                    foreach (var t in competitors.EnumerateArray())
                    {
                        var team = EspnTeam(t);
                        if (team is null) continue;
                        if (Str(t, "homeAway") == "home") home = team; else away = team;
                    }
                }
                if (c.TryGetProperty("broadcasts", out var bc))
                    foreach (var b in bc.EnumerateArray())
                        if (b.TryGetProperty("names", out var names))
                            foreach (var n in names.EnumerateArray())
                                if (n.GetString() is { Length: > 0 } s) broadcasts.Add(s);
                if (c.TryGetProperty("venue", out var v)) venue = Str(v, "fullName");
            }

            list.Add(new SportEvent
            {
                Id = Str(e, "id") ?? Guid.NewGuid().ToString("N"),
                League = league,
                Title = Str(e, "name") ?? Str(e, "shortName") ?? "Event",
                StartUtc = start,
                State = state,
                StatusText = statusText,
                Home = home,
                Away = away,
                Broadcasts = broadcasts.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                Venue = venue,
            });
        }
        return list;
    }

    /// <summary>
    /// ESPN tennis: each event is a tournament holding every match ("groupings" = Men's Singles, Women's Singles…).
    /// Only singles of the league's tour; the day filter in GetDayAsync keeps the right matches.
    /// </summary>
    private static List<SportEvent> ParseTennis(League league, JsonElement events)
    {
        var list = new List<SportEvent>();
        string tour = league.Id == "wta" ? "Women's Singles" : "Men's Singles";
        foreach (var e in events.EnumerateArray())
        {
            string tournament = Str(e, "name") ?? "Tennis";
            if (!e.TryGetProperty("groupings", out var groupings)) continue;
            foreach (var g in groupings.EnumerateArray())
            {
                string gName = g.TryGetProperty("grouping", out var gi) ? Str(gi, "displayName") ?? "" : "";
                if (!string.Equals(gName, tour, StringComparison.OrdinalIgnoreCase)) continue;
                if (!g.TryGetProperty("competitions", out var comps)) continue;
                foreach (var c in comps.EnumerateArray())
                {
                    if (!DateTime.TryParse(Str(c, "date") ?? Str(c, "startDate"), CultureInfo.InvariantCulture,
                            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var start)) continue;
                    Team? home = null, away = null;
                    if (c.TryGetProperty("competitors", out var competitors))
                        foreach (var t in competitors.EnumerateArray())
                        {
                            var p = TennisPlayer(t);
                            if (p is null) continue;
                            if (Str(t, "homeAway") == "home") home = p; else away = p;
                        }
                    if (home is null || away is null) continue; // draw slot not decided yet

                    var (state, statusText) = EspnStatus(c);
                    string round = c.TryGetProperty("round", out var r) ? Str(r, "displayName") ?? "" : "";
                    string court = c.TryGetProperty("venue", out var v) ? Str(v, "court") ?? "" : "";
                    var broadcasts = new List<string>();
                    if (c.TryGetProperty("broadcasts", out var bc) && bc.ValueKind == JsonValueKind.Array)
                        foreach (var b in bc.EnumerateArray())
                            if (b.TryGetProperty("names", out var names))
                                foreach (var n in names.EnumerateArray())
                                    if (n.GetString() is { Length: > 0 } s) broadcasts.Add(s);

                    list.Add(new SportEvent
                    {
                        Id = Str(c, "id") ?? Guid.NewGuid().ToString("N"),
                        League = league,
                        Title = $"{away.Name} vs {home.Name}",
                        StartUtc = start,
                        State = state,
                        StatusText = statusText,
                        Home = home,
                        Away = away,
                        Broadcasts = broadcasts.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                        Venue = string.Join(" · ", new[] { tournament, round, court }.Where(x => x.Length > 0)),
                    });
                }
            }
        }
        return list;
    }

    private static Team? TennisPlayer(JsonElement competitor)
    {
        if (!competitor.TryGetProperty("athlete", out var a)) return null;
        var name = Str(a, "displayName") ?? "";
        if (name.Length == 0 || name.Equals("TBD", StringComparison.OrdinalIgnoreCase)) return null;
        // Score = games per set ("6 3 7"), the way tennis scores read.
        string? score = null;
        if (competitor.TryGetProperty("linescores", out var ls) && ls.ValueKind == JsonValueKind.Array && ls.GetArrayLength() > 0)
            score = string.Join(" ", ls.EnumerateArray().Select(x =>
                x.TryGetProperty("value", out var val) && val.ValueKind == JsonValueKind.Number ? ((int)val.GetDouble()).ToString() : "-"));
        string surname = name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Last();
        string? flag = a.TryGetProperty("flag", out var f) ? Str(f, "href") : null;
        return new Team(Str(competitor, "id") ?? name, name, surname, "", flag, score) { Person = true };
    }

    private static (EventState, string) EspnStatus(JsonElement e)
    {
        if (!e.TryGetProperty("status", out var st) || !st.TryGetProperty("type", out var type)) return (EventState.Scheduled, "");
        string state = Str(type, "state") ?? "pre";
        string name = Str(type, "name") ?? "";
        string detail = Str(type, "shortDetail") ?? Str(type, "detail") ?? "";
        if (name.Contains("POSTPONED") || name.Contains("CANCELED") || name.Contains("SUSPENDED"))
            return (EventState.Postponed, Str(type, "description") ?? "Postponed");
        return state switch
        {
            "in" => (EventState.Live, detail),
            "post" => (EventState.Final, detail),
            _ => (EventState.Scheduled, ""),
        };
    }

    private static Team? EspnTeam(JsonElement competitor)
    {
        string? score = Str(competitor, "score");
        if (competitor.TryGetProperty("team", out var t))
        {
            var name = Str(t, "displayName") ?? Str(t, "name") ?? "";
            return new Team(Str(t, "id") ?? name, name, Str(t, "shortDisplayName") ?? name,
                Str(t, "abbreviation") ?? "", Str(t, "logo"), score);
        }
        if (competitor.TryGetProperty("athlete", out var a))
        {
            var name = Str(a, "displayName") ?? "";
            return new Team(Str(a, "id") ?? name, name, Str(a, "shortName") ?? name, "", null, score);
        }
        return null;
    }

    // ------------------------------------------------------------------ TheSportsDB

    private DateTime _sdbBlockedUntil = DateTime.MinValue;

    private async Task<List<SportEvent>> FetchSdbAsync(League league, DateTime day, CancellationToken ct)
    {
        // Free tier: 30 requests a minute (and at most 3 events per day per league). Space requests out, and after
        // a "too many requests" answer stop asking for a while (asking again only extends the block).
        if (DateTime.UtcNow < _sdbBlockedUntil) throw new HttpRequestException("TheSportsDB rate limit");
        await _sdbGate.WaitAsync(ct);
        string json;
        try
        {
            var wait = _sdbLast + TimeSpan.FromSeconds(2.2) - DateTime.UtcNow;
            if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
            using var r = await Http.GetAsync($"https://www.thesportsdb.com/api/v1/json/123/eventsday.php?d={day:yyyy-MM-dd}&l={league.Path}", ct);
            _sdbLast = DateTime.UtcNow;
            if ((int)r.StatusCode == 429) { _sdbBlockedUntil = DateTime.UtcNow.AddSeconds(90); throw new HttpRequestException("TheSportsDB rate limit"); }
            r.EnsureSuccessStatusCode();
            json = await r.Content.ReadAsStringAsync(ct);
        }
        finally { _sdbGate.Release(); }

        using var doc = JsonDocument.Parse(json);
        var list = new List<SportEvent>();
        if (!doc.RootElement.TryGetProperty("events", out var events) || events.ValueKind != JsonValueKind.Array) return list;

        foreach (var e in events.EnumerateArray())
        {
            if (e.ValueKind != JsonValueKind.Object) continue;
            DateTime start;
            if (Str(e, "strTimestamp") is { } ts && DateTime.TryParse(ts, CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t1)) start = t1;
            else if (DateTime.TryParse($"{Str(e, "dateEvent")} {Str(e, "strTime") ?? "00:00:00"}", CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t2)) start = t2;
            else continue;

            string? homeName = Str(e, "strHomeTeam"), awayName = Str(e, "strAwayTeam");
            Team? home = string.IsNullOrWhiteSpace(homeName) ? null
                : new Team(Str(e, "idHomeTeam") ?? homeName, homeName, homeName, "", Str(e, "strHomeTeamBadge"), Str(e, "intHomeScore"));
            Team? away = string.IsNullOrWhiteSpace(awayName) ? null
                : new Team(Str(e, "idAwayTeam") ?? awayName, awayName, awayName, "", Str(e, "strAwayTeamBadge"), Str(e, "intAwayScore"));

            var (state, statusText) = SdbStatus(Str(e, "strStatus"), start, home?.Score is not null);
            var tv = new List<string>();
            if (Str(e, "strTVStation") is { Length: > 0 } station) tv.AddRange(station.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));

            list.Add(new SportEvent
            {
                Id = Str(e, "idEvent") ?? Guid.NewGuid().ToString("N"),
                League = league,
                Title = Str(e, "strEvent") ?? $"{homeName} vs {awayName}",
                StartUtc = start,
                State = state,
                StatusText = statusText,
                Home = home,
                Away = away,
                Broadcasts = tv,
                Venue = Str(e, "strVenue"),
                Image = Str(e, "strThumb"),
            });
        }
        return list;
    }

    private static (EventState, string) SdbStatus(string? status, DateTime start, bool hasScore)
    {
        var s = (status ?? "").Trim();
        if (s is "FT" or "AET" or "PEN" or "AOT" or "Match Finished" or "Finished" or "FT_PEN" or "AP")
            return (EventState.Final, s.Length <= 4 ? s : "Final");
        if (s is "PST" or "CANC" or "ABD" or "Postponed" or "Cancelled")
            return (EventState.Postponed, "Postponed");
        if (s is "1H" or "2H" or "HT" or "ET" or "LIVE" or "BT" or "P" or "INT" || s.StartsWith("Q") || s.StartsWith("OT"))
            return (EventState.Live, s);
        var now = DateTime.UtcNow;
        if (s is "" or "NS" or "TBD" && start <= now)
            return start.AddHours(4) < now ? (EventState.Final, hasScore ? "Final" : "Ended") : (EventState.Live, "Live");
        return (EventState.Scheduled, "");
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v)
            ? v.ValueKind switch
            {
                JsonValueKind.String => v.GetString(),
                JsonValueKind.Number => v.GetRawText(),
                _ => null,
            }
            : null;
}
