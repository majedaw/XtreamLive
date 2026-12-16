namespace XtreamLive.Services.Sports;

public enum SportsSource { Espn, SportsDb }

/// <summary>A league the Sports Center can show. Path = ESPN "sport/league" or TheSportsDB league id.</summary>
public sealed record League(string Id, string Name, string Sport, SportsSource Source, string Path, string ShortName)
{
    /// <summary>Words that identify the league in channel names ("NHL", "Premier League"…).</summary>
    public string[] ChannelWords { get; init; } = Array.Empty<string>();
}

public enum EventState { Scheduled, Live, Final, Postponed }

public sealed record Team(string Id, string Name, string ShortName, string Abbrev, string? Logo, string? Score)
{
    /// <summary>The words channel names usually use for this team (e.g. "Red Wings", "Detroit", "DET").</summary>
    /// <summary>A player (tennis): ShortName is the surname, no "city" part.</summary>
    public bool Person { get; init; }

    public IEnumerable<string> MatchWords()
    {
        var words = new List<string> { Name, ShortName };
        if (Person) return words.Where(w => w.Length >= 3).Distinct(StringComparer.OrdinalIgnoreCase);
        // "Detroit Red Wings" -> "Detroit"; "Manchester United" stays whole.
        var parts = Name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length > 1 && ShortName.Length > 0 && Name.EndsWith(ShortName, StringComparison.OrdinalIgnoreCase))
            words.Add(Name[..^ShortName.Length].Trim());
        return words.Where(w => w.Length >= 3).Distinct(StringComparer.OrdinalIgnoreCase);
    }
}

public sealed record SportEvent
{
    public required string Id { get; init; }
    public required League League { get; init; }
    public required string Title { get; init; }           // "Detroit Red Wings at Boston Bruins" / "UFC Fight Night 295"
    public required DateTime StartUtc { get; init; }
    public EventState State { get; init; }
    public string StatusText { get; init; } = "";         // "2nd 12:31", "FT", "Postponed"
    public Team? Home { get; init; }
    public Team? Away { get; init; }
    public List<string> Broadcasts { get; init; } = new(); // "ESPN+", "NESN", "Peacock"…
    public string? Venue { get; init; }
    public string? Image { get; init; }

    public bool IsMatch => Home is not null && Away is not null;
    public string Key => $"{League.Id}:{Id}";
    public string LocalTime => StartUtc.ToLocalTime().ToString("t");
}
