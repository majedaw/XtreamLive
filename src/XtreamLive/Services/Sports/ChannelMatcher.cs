using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace XtreamLive.Services.Sports;

/// <summary>A channel that probably shows an event, with why we think so.</summary>
public sealed record ChannelMatch(ChannelGroup Channel, int Score, string Reason);

/// <summary>
/// Finds the provider's channels showing a game:
///  1. event channels whose name has both teams ("NHL 01: Red Wings @ Bruins"),
///  2. the broadcasters ESPN/TheSportsDB list (ESPN+, NESN, Peacock…),
///  3. the channels' own guide (now/next titles mentioning the teams),
///  4. the league's channels (NHL Network, "NHL" categories) as a fallback.
/// </summary>
public static class ChannelMatcher
{
    private static readonly Regex NonWord = new(@"[^a-z0-9+]+", RegexOptions.Compiled);

    public static string Norm(string s)
    {
        var d = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        foreach (var ch in d)
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark) sb.Append(ch);
        return " " + NonWord.Replace(sb.ToString().ToLowerInvariant(), " ").Trim() + " ";
    }

    private static bool HasWord(string normText, string word)
    {
        var w = Norm(word);
        return w.Trim().Length > 0 && normText.Contains(w, StringComparison.Ordinal);
    }

    private static bool HasTeam(string normText, Team t) =>
        t.MatchWords().Any(w => HasWord(normText, w)) ||
        (t.Abbrev.Length >= 2 && HasWord(normText, t.Abbrev) && t.Abbrev.Length <= 4 && normText.Length < 60);

    /// <summary>The team's own name ("Red Wings"), not just its city ("Detroit", shared with other sports).</summary>
    private static bool HasNickname(string normText, Team t)
    {
        if (t.ShortName.Length >= 3 && !string.Equals(t.ShortName, t.Name, StringComparison.OrdinalIgnoreCase))
            return HasWord(normText, t.ShortName) || HasWord(normText, t.Name);
        return HasWord(normText, t.Name); // soccer clubs etc.: the full name is the identity
    }

    /// <summary>Fast, name-based matching (no network).</summary>
    public static List<ChannelMatch> Find(SportEvent ev, IEnumerable<ChannelGroup> channels, Func<string, string> categoryName)
    {
        var results = new Dictionary<ChannelGroup, ChannelMatch>();
        void Add(ChannelGroup g, int score, string reason)
        {
            if (!results.TryGetValue(g, out var m) || m.Score < score) results[g] = new ChannelMatch(g, score, reason);
        }

        var broadcasts = ev.Broadcasts.Select(b => (Name: b, Norm: Norm(b))).Where(b => b.Norm.Trim().Length >= 2).ToList();
        var leagueWords = ev.League.ChannelWords;

        foreach (var g in channels)
        {
            string name = Norm(g.RawName + " " + g.CleanName);
            bool replay = name.Contains(" replay ", StringComparison.Ordinal) || name.Contains(" highlights ", StringComparison.Ordinal);

            // 1. Event channel naming both sides.
            if (ev.Home is { } h && ev.Away is { } a)
            {
                bool hh = HasTeam(name, h), aa = HasTeam(name, a);
                if (hh && aa)
                {
                    if (HasNickname(name, h) || HasNickname(name, a)) { Add(g, replay ? 70 : 100, "Event channel"); continue; }
                    // Only the cities ("Detroit vs Boston"): could be another sport, so the league must show somewhere.
                    string where = name + Norm(categoryName(g.CategoryId));
                    if (leagueWords.Any(w => HasWord(where, w))) { Add(g, replay ? 60 : 85, "Event channel (by city)"); continue; }
                }
            }
            else if (!ev.IsMatch && ev.Title.Length > 0)
            {
                // Fights, races: the event name in the channel ("UFC Fight Night 295").
                var core = Regex.Replace(ev.Title, @"\b(vs\.?|v)\b.*$", "", RegexOptions.IgnoreCase).Trim();
                if (core.Length >= 6 && name.Contains(Norm(core).Trim(), StringComparison.Ordinal)) { Add(g, 95, "Event channel"); continue; }
                // Headliners: "... Adesanya vs Kopylov" -> the two names.
                var vs = Regex.Match(ev.Title, @"([\p{L}'.-]{3,})\s+(?:vs\.?|v)\s+([\p{L}'.-]{3,})", RegexOptions.IgnoreCase);
                if (vs.Success)
                {
                    bool n1 = HasWord(name, vs.Groups[1].Value), n2 = HasWord(name, vs.Groups[2].Value);
                    if (n1 && n2) { Add(g, replay ? 70 : 100, "Event channel"); continue; }
                    if ((n1 || n2) && leagueWords.Any(w => HasWord(name, w))) { Add(g, replay ? 65 : 90, "Event channel"); continue; }
                }
            }

            // 2. Broadcaster from the listings.
            string clean = Norm(g.CleanName);
            foreach (var b in broadcasts)
            {
                if (clean.StartsWith(b.Norm, StringComparison.Ordinal) ||
                    (clean.StartsWith(b.Norm.TrimEnd(), StringComparison.Ordinal) && clean.Length > b.Norm.Length &&
                     char.IsDigit(clean[b.Norm.TrimEnd().Length])))
                {
                    Add(g, replay ? 30 : 60, $"Broadcaster: {b.Name}");
                    break;
                }
            }

            // 4. League channels / categories.
            if (leagueWords.Length > 0 && !results.ContainsKey(g))
            {
                if (leagueWords.Any(w => HasWord(clean, w)))
                    Add(g, replay ? 10 : 25, $"{ev.League.ShortName} channel");
                else if (leagueWords.Any(w => HasWord(Norm(categoryName(g.CategoryId)), w)))
                    Add(g, replay ? 5 : 15, $"{ev.League.ShortName} category");
            }
        }

        return results.Values
            .OrderByDescending(m => m.Score)
            .ThenBy(m => m.Channel.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Take(80)
            .ToList();
    }

    /// <summary>
    /// 3. Checks the guide of the most likely channels for a program mentioning the teams around the event time.
    /// Returns improved matches (same list, re-ranked). Uses only the API, never the stream connection.
    /// </summary>
    public static async Task<List<ChannelMatch>> CheckGuidesAsync(SportEvent ev, List<ChannelMatch> matches, EpgService epg,
                                                                  CancellationToken ct)
    {
        if (ev.Home is null && ev.Away is null) return matches;
        var near = DateTime.UtcNow;
        // Guides only reach a few hours ahead; only useful for events about to start or running.
        if (ev.StartUtc - near > TimeSpan.FromHours(6) || near - ev.StartUtc > TimeSpan.FromHours(4)) return matches;

        var candidates = matches.Where(m => m.Score < 100).Take(30).ToList();
        var improved = matches.ToDictionary(m => m.Channel);
        var tasks = candidates.Select(async m =>
        {
            try
            {
                var (now, next) = await epg.GetNowNextAsync(m.Channel);
                foreach (var item in new[] { now, next })
                {
                    if (item is null) continue;
                    if (item.EndUtc < ev.StartUtc || item.StartUtc > ev.StartUtc.AddHours(3)) continue;
                    var text = Norm(item.Title + " " + item.Description);
                    bool hh = ev.Home is { } h && HasTeam(text, h), aa = ev.Away is { } a && HasTeam(text, a);
                    if (hh && aa || (hh || aa) && m.Score >= 25)
                    {
                        lock (improved) improved[m.Channel] = m with { Score = hh && aa ? 90 : 75, Reason = $"Guide: {item.Title}" };
                        break;
                    }
                }
            }
            catch { }
        });
        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(25), ct).ContinueWith(_ => { }, TaskScheduler.Default);
        lock (improved)
            return improved.Values.OrderByDescending(m => m.Score)
                .ThenBy(m => m.Channel.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
