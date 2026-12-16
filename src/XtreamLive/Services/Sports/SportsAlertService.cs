using System.Windows.Threading;

namespace XtreamLive.Services.Sports;

public enum AlertKind { Reminder, Score, Final }

public sealed record SportsAlert(AlertKind Kind, string Title, string Text, SportEvent? Event, SportsReminder? Reminder);

/// <summary>
/// Runs in the background while the app is open:
///  - pops reminders a few minutes before kick-off,
///  - adds reminders for followed teams' games automatically,
///  - pops score changes and final results for followed teams.
/// Sports data only; never touches the stream connection.
/// </summary>
public sealed class SportsAlertService
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(30) };
    private readonly Dictionary<string, (string? Home, string? Away, EventState State)> _lastScores = new();
    private DateTime _lastFollowCheck = DateTime.MinValue;
    private bool _busy;

    public event Action<SportsAlert>? Alert;
    /// <summary>Reminders or follows changed (the Sports Center refreshes its bells).</summary>
    public event Action? Changed;

    public static SportsAlertService Instance { get; } = new();

    private SportsAlertService() => _timer.Tick += async (_, _) => await TickAsync();

    public void Start() { _timer.Start(); _ = TickAsync(); }
    public void Stop() => _timer.Stop();

    // ------------------------------------------------------------------ reminders + follows (UI calls)

    public static bool HasReminder(SportEvent ev) =>
        SettingsStore.Current.SportsReminders.Any(r => r.Key == ev.Key && !r.Dismissed);

    public void ToggleReminder(SportEvent ev)
    {
        var list = SettingsStore.Current.SportsReminders;
        var r = list.FirstOrDefault(x => x.Key == ev.Key);
        if (r is null)
            list.Add(new SportsReminder { LeagueId = ev.League.Id, EventId = ev.Id, Title = Describe(ev), StartUtc = ev.StartUtc });
        else if (r.Dismissed) { r.Dismissed = false; r.Notified = false; }
        else if (r.Auto) r.Dismissed = true;       // keep it so it isn't re-added automatically
        else list.Remove(r);
        SettingsStore.Save();
        Changed?.Invoke();
    }

    public static bool IsFollowed(League league, Team? t) =>
        t is not null && SettingsStore.Current.FollowedTeams.Any(f => f.LeagueId == league.Id && f.TeamId == t.Id);

    public static bool InvolvesFollowed(SportEvent ev) => IsFollowed(ev.League, ev.Home) || IsFollowed(ev.League, ev.Away);

    public void ToggleFollow(League league, Team t)
    {
        var list = SettingsStore.Current.FollowedTeams;
        var f = list.FirstOrDefault(x => x.LeagueId == league.Id && x.TeamId == t.Id);
        if (f is null) list.Add(new FollowedTeam { LeagueId = league.Id, TeamId = t.Id, Name = t.Name, Logo = t.Logo });
        else
        {
            list.Remove(f);
            // Remove its automatic reminders that haven't fired.
            SettingsStore.Current.SportsReminders.RemoveAll(r => r.Auto && !r.Notified && r.LeagueId == league.Id &&
                r.Title.Contains(t.Name, StringComparison.OrdinalIgnoreCase));
        }
        SettingsStore.Save();
        _lastFollowCheck = DateTime.MinValue; // pick up new games soon
        Changed?.Invoke();
    }

    public static string Describe(SportEvent ev) =>
        ev.IsMatch ? $"{ev.Away!.ShortName} @ {ev.Home!.ShortName}" : ev.Title;

    private static string ScoreLine(SportEvent ev) =>
        ev.IsMatch ? $"{ev.Away!.ShortName} {ev.Away.Score ?? "0"} – {ev.Home!.Score ?? "0"} {ev.Home.ShortName}" : ev.Title;

    // ------------------------------------------------------------------ background work

    private async Task TickAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var s = SettingsStore.Current;
            var now = DateTime.UtcNow;
            bool changed = false;

            // 1. Due reminders.
            foreach (var r in s.SportsReminders.Where(r => !r.Notified && !r.Dismissed).ToList())
            {
                var due = r.StartUtc - TimeSpan.FromMinutes(Math.Max(0, s.ReminderMinutes));
                if (now < due) continue;
                r.Notified = true;
                changed = true;
                if (now - r.StartUtc > TimeSpan.FromHours(2)) continue; // app was closed through it
                var ev = await FindEventAsync(r);
                int mins = (int)Math.Round((r.StartUtc - now).TotalMinutes);
                string when = mins > 0 ? $"Starts in {mins} min" : "Starting now";
                Alert?.Invoke(new SportsAlert(AlertKind.Reminder, r.Title, $"{when} · {Find(r.LeagueId)?.Name}", ev, r));
            }
            // Forget old reminders.
            changed |= s.SportsReminders.RemoveAll(r => now - r.StartUtc > TimeSpan.FromDays(2)) > 0;

            // 2. Followed teams: auto reminders + scores (every 2 minutes, every minute while one is live).
            bool anyLive = _lastScores.Values.Any(v => v.State == EventState.Live);
            if (s.FollowedTeams.Count > 0 && now - _lastFollowCheck > TimeSpan.FromSeconds(anyLive ? 55 : 115))
            {
                _lastFollowCheck = now;
                changed |= await CheckFollowedAsync(s);
            }

            if (changed) { SettingsStore.Save(); Changed?.Invoke(); }
        }
        catch (Exception ex) { App.LogError(ex); }
        finally { _busy = false; }
    }

    private static League? Find(string id) => SportsService.Find(id);

    private static async Task<SportEvent?> FindEventAsync(SportsReminder r)
    {
        if (Find(r.LeagueId) is not { } league) return null;
        try
        {
            var day = r.StartUtc.ToLocalTime().Date;
            var list = await SportsService.Instance.GetDayAsync(league, day);
            return list.FirstOrDefault(e => e.Id == r.EventId);
        }
        catch { return null; }
    }

    private async Task<bool> CheckFollowedAsync(AppSettings s)
    {
        bool changed = false;
        var now = DateTime.UtcNow;
        foreach (var leagueId in s.FollowedTeams.Select(f => f.LeagueId).Distinct().ToList())
        {
            if (Find(leagueId) is not { } league) continue;
            var events = new List<SportEvent>();
            foreach (var day in new[] { DateTime.Today, DateTime.Today.AddDays(1) })
            {
                try { events.AddRange(await SportsService.Instance.GetDayAsync(league, day)); } catch { }
            }

            foreach (var ev in events.Where(InvolvesFollowed))
            {
                // Automatic reminder for upcoming games.
                if (ev.State == EventState.Scheduled && ev.StartUtc > now &&
                    !s.SportsReminders.Any(r => r.Key == ev.Key))
                {
                    s.SportsReminders.Add(new SportsReminder
                    {
                        LeagueId = league.Id, EventId = ev.Id, Title = Describe(ev), StartUtc = ev.StartUtc, Auto = true,
                    });
                    changed = true;
                }

                // Score changes and results.
                if (!s.SportsScoreAlerts || !ev.IsMatch) continue;
                var cur = (ev.Home!.Score, ev.Away!.Score, ev.State);
                if (_lastScores.TryGetValue(ev.Key, out var prev))
                {
                    if (ev.State == EventState.Live && (prev.Home != cur.Item1 || prev.Away != cur.Item2) && prev.State == EventState.Live)
                        Alert?.Invoke(new SportsAlert(AlertKind.Score, ScoreLine(ev), $"{ev.StatusText} · {league.Name}", ev, null));
                    else if (ev.State == EventState.Final && prev.State == EventState.Live)
                        Alert?.Invoke(new SportsAlert(AlertKind.Final, ScoreLine(ev), $"Final · {league.Name}", ev, null));
                }
                _lastScores[ev.Key] = cur;
            }
        }
        return changed;
    }
}
