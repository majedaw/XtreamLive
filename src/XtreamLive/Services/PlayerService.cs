using System.Globalization;
using System.IO;
using XtreamLive.Services.Mpv;

namespace XtreamLive.Services;

/// <summary>
/// Wraps the mpv engine and decides automatically which version/format of a channel to play.
///
/// Rules (built for a 1-connection subscription):
///  * Only ONE stream is ever open. The old stream is always closed before the next one opens.
///  * Versions are tried best-first (4K → FHD → HD → SD), one at a time. The first that plays wins.
///  * Formats: direct MPEG-TS first (lowest delay), HLS (.m3u8) as fallback.
///  * The version that worked is remembered per channel so next time it starts instantly.
///  * Drops/freezes reconnect automatically; repeated buffering or dropped frames step down one level;
///    copies that fake their frame rate (claim 60, deliver 30) are skipped.
/// </summary>
public sealed class PlayerService : IDisposable
{
    private const int StartTimeoutMs = 15000;
    private static readonly TimeSpan MemoryLifetime = TimeSpan.FromHours(12);

    private readonly XtreamClient _client;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly System.Threading.Timer _watchdog;
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private List<string> _allowedFormats;
    private MpvPlayer? _mpv;

    private CancellationTokenSource? _session;        // one per "watch this channel" request
    private TaskCompletionSource<bool>? _attempt;      // the start attempt currently waiting
    private volatile bool _live;                       // stream is up and being monitored
    private int _currentIndex;
    private string _currentFormat = "ts";

    // Stall tracking for automatic quality step-down
    private readonly object _stallLock = new();
    private readonly List<DateTime> _stalls = new();
    private DateTime? _stalledSince;

    public ChannelGroup? Current { get; private set; }
    public ChannelVariant? CurrentVariant { get; private set; }
    public bool IsStopped { get; private set; } = true;

    /// <summary>Short status for the video overlay ("Connecting…"). Empty string clears it.</summary>
    public event Action<string>? Status;
    /// <summary>A channel started playing (group, the version chosen).</summary>
    public event Action<ChannelGroup, ChannelVariant>? Started;
    /// <summary>Technical details once known, e.g. "1080p · 60 fps · H.264 · 5.1 audio".</summary>
    public event Action<string>? InfoChanged;
    /// <summary>Nothing could be played.</summary>
    public event Action<string>? Failed;

    public PlayerService(XtreamClient client, IEnumerable<string>? allowedFormats)
    {
        _client = client;
        _allowedFormats = allowedFormats?.ToList() ?? new();
        _watchdog = new System.Threading.Timer(_ => Watchdog(), null, 2000, 2000);
    }

    /// <summary>Start the engine, drawing into the given native window.</summary>
    public void Initialize(IntPtr videoWindow)
    {
        if (_mpv is not null) return;
        var m = new MpvPlayer();

        m.SetOption("wid", videoWindow.ToInt64().ToString(CultureInfo.InvariantCulture));
        // Picture: modern GPU renderer, GPU decoding when safe, and frame timing locked to the
        // monitor's refresh (display-resample) for smooth 50/60 fps sports.
        m.SetOption("vo", "gpu-next");
        m.SetOption("hwdec", "auto-safe");
        m.SetOption("video-sync", "display-resample");
        m.SetOption("deinterlace", "auto");          // interlaced broadcasts → full-motion output
        m.SetOption("keepaspect", "yes");
        // Network/cache. The cache lives on disk so live TV can be paused and rewound (timeshift):
        // while paused the stream keeps downloading; up to ~1.5 GB (about 30 min of HD) is kept.
        var cacheDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "XtreamLive", "cache");
        try { Directory.CreateDirectory(cacheDir); CleanCacheDir(cacheDir); } catch { }
        m.SetOption("cache", "yes");
        m.SetOption("cache-on-disk", "yes");
        m.SetOption("cache-dir", cacheDir);
        m.SetOption("demuxer-seekable-cache", "yes");
        m.SetOption("demuxer-readahead-secs", "7200");
        m.SetOption("demuxer-max-bytes", "1500MiB");
        m.SetOption("demuxer-max-back-bytes", "1500MiB");
        m.SetOption("cache-pause-wait", "2");
        m.SetOption("network-timeout", "15");
        m.SetOption("stream-lavf-o", "reconnect=1,reconnect_streamed=1,reconnect_delay_max=5");
        // Audio
        m.SetOption("volume-max", "100");
        // No subtitles/closed captions unless asked for (broadcast CC often shows program titles mid-screen).
        m.SetOption("sid", "no");
        m.SetOption("sub-auto", "no");
        // Screenshots
        m.SetOption("screenshot-format", "jpg");
        m.SetOption("screenshot-jpeg-quality", "95");
        // Embedded mode: no mpv UI, keys, scripts or config files of its own.
        m.SetOption("idle", "yes");
        m.SetOption("force-window", "no");
        m.SetOption("keep-open", "no");
        m.SetOption("osc", "no");
        m.SetOption("osd-level", "0");
        m.SetOption("input-default-bindings", "no");
        m.SetOption("input-vo-keyboard", "no");
        m.SetOption("input-cursor", "no");
        m.SetOption("cursor-autohide", "no");
        m.SetOption("config", "no");
        m.SetOption("load-scripts", "no");
        m.SetOption("ytdl", "no");
        m.SetOption("terminal", "no");

        m.PlaybackRestart += () => _attempt?.TrySetResult(true);
        m.EndFile += OnEndFile;
        m.PropertyChanged += name => { if (name == "paused-for-cache") OnBufferingChanged(); };

        m.Initialize();
        m.Observe("paused-for-cache", MpvNative.FORMAT_FLAG);

        _mpv = m;
        ApplyAudio();
        _ready.TrySetResult();
    }

    /// <summary>mpv deletes its cache file on exit; remove leftovers from a crash.</summary>
    private static void CleanCacheDir(string dir)
    {
        foreach (var f in Directory.EnumerateFiles(dir))
            try { File.Delete(f); } catch { }
    }

    // ------------------------------------------------------------------ pause live / rewind (timeshift)

    /// <summary>Paused by the user (the stream keeps downloading meanwhile).</summary>
    public bool IsPaused { get; private set; }
    /// <summary>Watching behind live (after pausing or rewinding).</summary>
    public bool IsTimeshifted { get; private set; }
    /// <summary>Playing a past program from the provider's catch-up, not live.</summary>
    public bool IsReplay { get; private set; }
    public EpgItem? ReplayItem { get; private set; }

    public void SetPaused(bool paused)
    {
        if (_mpv is not { } m || CurrentVariant is null) return;
        m.CommandAsync("set", "pause", paused ? "yes" : "no");
        IsPaused = paused;
        if (paused && !IsReplay) IsTimeshifted = true;
        lock (_stallLock) { _lastProgressAt = DateTime.UtcNow; _stalledSince = null; }
        _lastShiftPos = double.NaN;
        _lastShiftMove = DateTime.UtcNow;
    }

    /// <summary>Jump back/forward within what has been received (e.g. -10 / +10 seconds).</summary>
    public void Seek(double seconds)
    {
        if (_mpv is not { } m || CurrentVariant is null) return;
        if (!IsReplay && seconds > 0 && SecondsBehindLive() < seconds + 2) { GoLive(); return; }
        m.CommandAsync("seek", seconds.ToString(CultureInfo.InvariantCulture), "relative");
        if (!IsReplay && seconds < 0) IsTimeshifted = true;
        lock (_stallLock) { _lastProgressAt = DateTime.UtcNow; }
        _lastShiftPos = double.NaN;
        _lastShiftMove = DateTime.UtcNow;
    }

    /// <summary>Back to the live picture.</summary>
    public void GoLive()
    {
        if (_mpv is not { } m || CurrentVariant is null || IsReplay) return;
        if (m.GetDouble("demuxer-cache-time") is { } end && end > 0)
            m.CommandAsync("seek", (end - 1).ToString(CultureInfo.InvariantCulture), "absolute");
        m.CommandAsync("set", "pause", "no");
        IsPaused = false;
        IsTimeshifted = false;
        lock (_stallLock) { _lastProgressAt = DateTime.UtcNow; }
    }

    /// <summary>How far behind the newest received picture we are, in seconds.</summary>
    public double SecondsBehindLive()
    {
        if (_mpv is not { } m || CurrentVariant is null) return 0;
        var end = m.GetDouble("demuxer-cache-time");
        var pos = m.GetDouble("time-pos");
        return end is { } e && pos is { } p ? Math.Max(0, e - p) : 0;
    }

    /// <summary>Replay position and length (catch-up), for the progress line.</summary>
    public (double Position, double Duration) ReplayProgress()
    {
        if (_mpv is not { } m || !IsReplay) return (0, 0);
        return (m.GetDouble("time-pos") ?? 0, m.GetDouble("duration") ?? (ReplayItem?.DurationMinutes * 60.0 ?? 0));
    }

    // ------------------------------------------------------------------ recording + clips

    public bool IsRecording => RecordingPath is not null;
    public string? RecordingPath { get; private set; }
    public DateTime RecordingStartedUtc { get; private set; }

    private static string VideosFolder()
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "XtreamLive");
        Directory.CreateDirectory(folder);
        return folder;
    }

    private string FileNameFor(string suffix, string ext)
    {
        var name = Current?.DisplayName ?? "Channel";
        var safe = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim();
        return Path.Combine(VideosFolder(), $"{(safe.Length > 0 ? safe : "Channel")} {DateTime.Now:yyyy-MM-dd HH-mm-ss}{suffix}.{ext}");
    }

    /// <summary>Records the channel as it arrives (no quality loss, same single connection).</summary>
    public string? StartRecording()
    {
        if (_mpv is not { } m || CurrentVariant is null || IsRecording) return null;
        var path = FileNameFor("", "ts");
        m.SetProperty("stream-record", path);
        RecordingPath = path;
        RecordingStartedUtc = DateTime.UtcNow;
        PlaybackLog.Write($"{Current?.DisplayName} | recording started");
        return path;
    }

    /// <summary>Stops recording. Returns the file (null if nothing was recording).</summary>
    public string? StopRecording()
    {
        var path = RecordingPath;
        if (path is null) return null;
        _mpv?.SetProperty("stream-record", "");
        RecordingPath = null;
        PlaybackLog.Write($"{Current?.DisplayName} | recording stopped ({(DateTime.UtcNow - RecordingStartedUtc).TotalMinutes:F1} min)");
        return path;
    }

    /// <summary>Saves the last N seconds already watched (from the cache) as a video file.</summary>
    public async Task<string?> SaveClipAsync(int seconds = 30)
    {
        if (_mpv is not { } m || CurrentVariant is null) return null;
        var pos = m.GetDouble("time-pos");
        if (pos is not { } end) return null;
        var start = Math.Max(m.GetDouble("demuxer-start-time") ?? 0, end - seconds);
        var path = FileNameFor(" clip", "ts");
        int r = await Task.Run(() => m.Command("dump-cache",
            start.ToString(CultureInfo.InvariantCulture), end.ToString(CultureInfo.InvariantCulture), path));
        return r >= 0 && File.Exists(path) && new FileInfo(path).Length > 0 ? path : null;
    }

    // ------------------------------------------------------------------ audio / subtitle tracks

    public sealed record Track(string Type, long Id, string Label, bool Selected);

    public List<Track> GetTracks()
    {
        var list = new List<Track>();
        if (_mpv is not { } m || CurrentVariant is null) return list;
        long count = m.GetLong("track-list/count") ?? 0;
        for (int i = 0; i < count; i++)
        {
            var type = m.GetString($"track-list/{i}/type");
            if (type is not ("audio" or "sub")) continue;
            var id = m.GetLong($"track-list/{i}/id") ?? 0;
            var lang = m.GetString($"track-list/{i}/lang");
            var title = m.GetString($"track-list/{i}/title");
            var codec = m.GetString($"track-list/{i}/codec");
            var parts = new List<string>();
            parts.Add(LanguageName(lang) ?? (type == "audio" ? $"Audio {id}" : $"Subtitles {id}"));
            if (!string.IsNullOrWhiteSpace(title) && !title.Equals(lang, StringComparison.OrdinalIgnoreCase)) parts.Add(title.Trim());
            if (type == "audio")
            {
                var ch = m.GetLong($"track-list/{i}/demux-channel-count") ?? 0;
                if (ch >= 6) parts.Add("5.1"); else if (ch == 2) parts.Add("stereo"); else if (ch == 1) parts.Add("mono");
                if (!string.IsNullOrEmpty(codec)) parts.Add(codec.ToUpperInvariant());
            }
            else if (codec is "eia_608" or "eia_708" || (title ?? "").Contains("CC", StringComparison.OrdinalIgnoreCase))
                parts.Add("closed captions");
            list.Add(new Track(type, id, string.Join(" · ", parts), m.GetFlag($"track-list/{i}/selected") == true));
        }
        return list;
    }

    public void SelectAudio(long id) => _mpv?.CommandAsync("set", "aid", id.ToString(CultureInfo.InvariantCulture));
    public void SelectSubtitle(long? id) => _mpv?.CommandAsync("set", "sid", id?.ToString(CultureInfo.InvariantCulture) ?? "no");

    private static string? LanguageName(string? code)
    {
        if (string.IsNullOrWhiteSpace(code) || code is "und" or "unk") return null;
        try
        {
            var name = CultureInfo.GetCultureInfo(code).EnglishName;
            if (!name.StartsWith("Unknown", StringComparison.OrdinalIgnoreCase)) return name;
        }
        catch { }
        return code.ToLowerInvariant() switch
        {
            "eng" => "English", "spa" => "Spanish", "fre" or "fra" => "French", "ger" or "deu" => "German",
            "ara" => "Arabic", "por" => "Portuguese", "ita" => "Italian", "qaa" => "Original", "mul" => "Multiple",
            _ => code.ToUpperInvariant(),
        };
    }

    // ------------------------------------------------------------------ audio (non-blocking)

    private int _wantVolume = 80;
    private bool _wantMute;

    /// <summary>Queued to mpv without waiting, so the UI never blocks. mpv keeps it across channels.</summary>
    public void SetAudio(int volume, bool mute)
    {
        _wantVolume = volume;
        _wantMute = mute;
        ApplyAudio();
    }

    private void ApplyAudio()
    {
        if (_mpv is not { } m) return;
        m.CommandAsync("set", "volume", _wantVolume.ToString(CultureInfo.InvariantCulture));
        m.CommandAsync("set", "mute", _wantMute ? "yes" : "no");
    }

    public void SetAllowedFormats(IEnumerable<string>? formats)
    {
        if (formats is not null) _allowedFormats = formats.ToList();
    }

    // ------------------------------------------------------------------ screenshots

    /// <summary>Saves the current picture (video only, full resolution) to Pictures\XtreamLive. Returns the file path.</summary>
    public async Task<string?> TakeScreenshotAsync()
    {
        if (_mpv is not { } m || CurrentVariant is null || Current is not { } g) return null;
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "XtreamLive");
        Directory.CreateDirectory(folder);
        var safe = string.Concat(g.DisplayName.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim();
        if (safe.Length == 0) safe = "Channel";
        var path = Path.Combine(folder, $"{safe} {DateTime.Now:yyyy-MM-dd HH-mm-ss}.jpg");
        int r = await Task.Run(() => m.Command("screenshot-to-file", path, "video"));
        return r >= 0 && File.Exists(path) ? path : null;
    }

    // ------------------------------------------------------------------ public API

    /// <summary>Watch a channel. Cancels whatever was starting/playing before.</summary>
    public Task PlayAsync(ChannelGroup group) => StartSessionAsync(group, ResolveStartIndex(group), retriesOnFirst: 0, reconnecting: false);

    /// <summary>Stop playback (closes the provider connection). Current channel is kept for resume.</summary>
    public async Task StopAsync()
    {
        _session?.Cancel();
        await _gate.WaitAsync();
        try
        {
            await CloseStreamAsync();
            IsStopped = true;
            Status?.Invoke("");
        }
        finally { _gate.Release(); }
    }

    // ------------------------------------------------------------------ core logic

    private async Task StartSessionAsync(ChannelGroup group, int startIndex, int retriesOnFirst, bool reconnecting)
    {
        _session?.Cancel();
        var session = _session = new CancellationTokenSource();
        var ct = session.Token;

        await _ready.Task;
        await _gate.WaitAsync();
        try
        {
            if (ct.IsCancellationRequested) return;
            Current = group;
            IsStopped = false;
            await RunAsync(group, startIndex, retriesOnFirst, reconnecting, ct);
        }
        catch (OperationCanceledException) { /* user picked something else */ }
        finally { _gate.Release(); }
    }

    private async Task RunAsync(ChannelGroup g, int startIndex, int retriesOnFirst, bool reconnecting, CancellationToken ct)
    {
        startIndex = Math.Clamp(startIndex, 0, g.Variants.Count - 1);
        // Versions known to be broken go to the back of the line (still used if nothing else works).
        var range = Enumerable.Range(startIndex, g.Variants.Count - startIndex).ToList();
        var order = range.Where(i => !IsBad(g.Variants[i])).Concat(range.Where(i => IsBad(g.Variants[i]))).ToList();
        int firstTried = order[0];

        foreach (int i in order)
        {
            var variant = g.Variants[i];
            int tries = i == firstTried ? 1 + retriesOnFirst : 1;

            for (int t = 0; t < tries; t++)
            {
                if (t > 0) await Task.Delay(TimeSpan.FromSeconds(2 * t), ct);

                foreach (var fmt in FormatOrder(g, variant))
                {
                    ct.ThrowIfCancellationRequested();
                    Status?.Invoke(reconnecting || t > 0 ? "Reconnecting…" : "Connecting…");

                    var (ok, why) = await TryStartAsync(_client.StreamUrl(variant.Stream.Id, fmt), ct);
                    PlaybackLog.Write($"{g.DisplayName} | {(ok ? "started" : "failed ")} version {i + 1}/{g.Variants.Count} " +
                                      $"[{variant.QualityLabel}] \"{variant.Stream.Name}\" .{fmt}{(reconnecting ? " (reconnect)" : "")}" +
                                      (ok ? "" : $" - {why}"));
                    if (ok)
                    {
                        _currentIndex = i;
                        _currentFormat = fmt;
                        CurrentVariant = variant;
                        Remember(g, variant, fmt);
                        ResetStalls();
                        _live = true;
                        Status?.Invoke("");
                        Started?.Invoke(g, variant);
                        ApplyAudio();
                        _ = ReportInfoAsync(ct);
                        return;
                    }
                }
            }
        }

        await CloseStreamAsync();
        IsStopped = true;
        SettingsStore.Current.WorkingVariants.Remove(g.Key);
        Status?.Invoke("");
        Failed?.Invoke("This channel isn't working right now. Try again later or pick another channel.");
    }

    private string? _attemptError;

    /// <summary>Watch a past program from the provider's catch-up archive.</summary>
    public async Task PlayReplayAsync(ChannelGroup group, EpgItem item)
    {
        _session?.Cancel();
        var session = _session = new CancellationTokenSource();
        var ct = session.Token;
        await _ready.Task;
        await _gate.WaitAsync();
        try
        {
            if (ct.IsCancellationRequested) return;
            Current = group;
            IsStopped = false;
            var variant = group.Variants.FirstOrDefault(v => v.Stream.TvArchive) ?? group.Variants[0];
            if (item.ServerStart is not { } start)
            {
                Failed?.Invoke("This program can't be replayed (the provider gave no start time).");
                IsStopped = true;
                return;
            }
            // A couple of minutes of margin: providers' guide times are rarely exact.
            int minutes = item.DurationMinutes + 2;
            Status?.Invoke("Opening replay…");
            var (ok, why) = await TryStartAsync(_client.TimeshiftUrl(variant.Stream.Id, start, minutes), ct);
            PlaybackLog.Write($"{group.DisplayName} | replay \"{item.Title}\" {item.TimeText} {(ok ? "started" : "failed - " + why)}");
            if (!ok)
            {
                IsStopped = true;
                Status?.Invoke("");
                Failed?.Invoke("This program isn't available for replay. The provider may not keep recordings for this channel.");
                return;
            }
            IsReplay = true;
            ReplayItem = item;
            CurrentVariant = variant;
            Status?.Invoke("");
            Started?.Invoke(group, variant);
            ApplyAudio();
        }
        catch (OperationCanceledException) { }
        finally { _gate.Release(); }
    }

    /// <summary>Raised when a replay reaches its end.</summary>
    public event Action? ReplayEnded;

    /// <summary>Open one stream and wait until it actually plays (or it fails / times out).</summary>
    private async Task<(bool Ok, string Why)> TryStartAsync(string url, CancellationToken ct)
    {
        await CloseStreamAsync(); // single connection: always close the old stream first
        if (_mpv is not { } m) return (false, "player not ready");

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _attemptError = null;
        _attempt = tcs;
        try
        {
            m.SetProperty("pause", "no");
            int r = await Task.Run(() => m.Command("loadfile", url, "replace"));
            if (r < 0) return (false, MpvPlayer.ErrorText(r));

            using (ct.Register(() => tcs.TrySetCanceled(ct)))
            {
                var finished = await Task.WhenAny(tcs.Task, Task.Delay(StartTimeoutMs, CancellationToken.None));
                ct.ThrowIfCancellationRequested();
                if (finished != tcs.Task) return (false, "timed out");
                return tcs.Task.Result ? (true, "") : (false, _attemptError ?? "stream ended");
            }
        }
        finally
        {
            _attempt = null;
        }
    }

    /// <summary>Raised when a recording stops because the stream closed (channel change, stop...). Gives the file.</summary>
    public event Action<string>? RecordingStopped;

    private async Task CloseStreamAsync()
    {
        if (StopRecording() is { } rec) RecordingStopped?.Invoke(rec);
        _live = false;
        CurrentVariant = null;
        IsPaused = IsTimeshifted = IsReplay = false;
        ReplayItem = null;
        if (_mpv is { } m) await Task.Run(() => m.Command("stop"));
    }

    private IEnumerable<string> FormatOrder(ChannelGroup g, ChannelVariant v)
    {
        var order = new List<string>();
        if (SettingsStore.Current.WorkingVariants.TryGetValue(g.Key, out var mem) && mem.StreamId == v.Stream.Id)
            order.Add(mem.Format);
        if (SettingsStore.Current.PreferredFormat is { } pref) order.Add(pref);
        order.Add("ts");
        order.Add("m3u8");

        bool restrict = _allowedFormats.Count > 0;
        return order.Distinct().Where(f => !restrict || _allowedFormats.Contains(f)).DefaultIfEmpty("ts");
    }

    private int ResolveStartIndex(ChannelGroup g)
    {
        if (SettingsStore.Current.WorkingVariants.TryGetValue(g.Key, out var mem)
            && DateTime.UtcNow - mem.SavedUtc < MemoryLifetime)
        {
            var idx = g.Variants.FindIndex(x => x.Stream.Id == mem.StreamId);
            if (idx >= 0 && !IsBad(g.Variants[idx])) return idx;
        }
        return 0; // nothing remembered (or memory expired): try the very best again
    }

    private static readonly TimeSpan BadStreamLifetime = TimeSpan.FromDays(3);

    private static bool IsBad(ChannelVariant v) =>
        SettingsStore.Current.BadStreams.TryGetValue(v.Stream.Id, out var when) && DateTime.UtcNow - when < BadStreamLifetime;

    private static void MarkBad(ChannelVariant v)
    {
        var bad = SettingsStore.Current.BadStreams;
        foreach (var old in bad.Where(kv => DateTime.UtcNow - kv.Value >= BadStreamLifetime).Select(kv => kv.Key).ToList())
            bad.Remove(old);
        bad[v.Stream.Id] = DateTime.UtcNow;
        SettingsStore.Save();
    }

    private static void Remember(ChannelGroup g, ChannelVariant v, string fmt)
    {
        var s = SettingsStore.Current;
        s.WorkingVariants[g.Key] = new VariantMemory { StreamId = v.Stream.Id, Format = fmt, SavedUtc = DateTime.UtcNow };
        s.PreferredFormat = fmt;
        SettingsStore.Save();
    }

    // ------------------------------------------------------------------ health monitoring

    private void OnEndFile(MpvEndReason reason, string? error)
    {
        // "Stop" = we closed it ourselves (switching channel / stopping): not a failure.
        if (reason is MpvEndReason.Stop or MpvEndReason.Quit or MpvEndReason.Redirect) return;

        if (_attempt is { } a && !a.Task.IsCompleted)
        {
            _attemptError = error ?? (reason == MpvEndReason.Eof ? "server closed the stream" : "error");
            a.TrySetResult(false);
            return;
        }
        if (IsReplay && CurrentVariant is not null)
        {
            // Replay finished (or the provider ended it).
            CurrentVariant = null;
            IsReplay = false;
            IsStopped = true;
            if (StopRecording() is { } rec) RecordingStopped?.Invoke(rec);
            ReplayEnded?.Invoke();
            return;
        }
        if (!_live) return;
        PlaybackLog.Write($"{Current?.DisplayName} | stream ended ({error ?? reason.ToString()}) -> reconnecting");
        OnDropped();
    }

    private void OnDropped()
    {
        if (!_live || Current is not { } g) return;
        _live = false;
        int idx = _currentIndex;
        // Retry the same version up to 3 times, then fall back to lower versions.
        _ = Task.Run(() => StartSessionAsync(g, idx, retriesOnFirst: 2, reconnecting: true));
    }

    private void OnBufferingChanged()
    {
        if (!_live || _mpv is not { } m) return;
        bool waiting = m.GetFlag("paused-for-cache") == true;
        lock (_stallLock)
        {
            if (waiting)
            {
                if (_stalledSince is null)
                {
                    _stalledSince = DateTime.UtcNow;
                    _stalls.Add(DateTime.UtcNow);
                }
            }
            else _stalledSince = null;
        }
    }

    private void ResetStalls()
    {
        lock (_stallLock)
        {
            _stalls.Clear();
            _stalledSince = null;
            _lastTime = double.NaN;
            _lastProgressAt = DateTime.UtcNow;
            _prevDrops = -1;
            _windowDrops = 0;
            _windowFpsSum = 0;
            _windowSamples = 0;
            _badWindows = 0;
            _tick = 0;
            _declaredFps = 0;
            _smoothSum = 0;
            _smoothSamples = 0;
            _smoothChecked = false;
        }
    }

    // Smoothness check: some provider copies claim 60 fps but only deliver ~30, which looks like
    // constant stop-go stutter in ANY player. We measure the real rate shortly after start.
    private double _declaredFps;
    private double _smoothSum;
    private int _smoothSamples;
    private bool _smoothChecked;
    private const int SmoothWarmupTicks = 2;   // ignore the first ~4 s (start-up)
    private const int SmoothMeasureTicks = 3;  // then measure ~6 s
    private const double SmoothMinRatio = 0.75;

    // Frozen-picture detection: the server can stop sending but keep the connection open.
    private double _lastTime = double.NaN;
    private DateTime _lastProgressAt = DateTime.UtcNow;
    private static readonly TimeSpan FrozenAfter = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan StuckBufferingAfter = TimeSpan.FromSeconds(12);

    // Dropped-frame tracking (10-second windows)
    private long _prevDrops = -1;
    private long _windowDrops;
    private double _windowFpsSum;
    private int _windowSamples, _badWindows, _tick;

    private void Watchdog()
    {
        if (!_live || Current is not { } g || _mpv is not { } m) return;
        // Paused or watching behind live: the picture is supposed to stand still / the
        // timeline jumps, so freeze, smoothness and step-down checks don't apply.
        if (IsPaused || IsTimeshifted)
        {
            lock (_stallLock) { _lastProgressAt = DateTime.UtcNow; _stalledSince = null; _prevDrops = -1; }
            if (!IsPaused) KeepAliveWhileTimeshifted(g, m);
            return;
        }

        double? time = m.GetDouble("playback-time");
        double? realFps = m.GetDouble("estimated-vf-fps");
        long drops = (m.GetLong("frame-drop-count") ?? 0) + (m.GetLong("decoder-frame-drop-count") ?? 0);
        bool stuck, unstable, frozen, dropping = false, choppy = false;
        string? logLine = null, choppyText = null;

        lock (_stallLock)
        {
            var now = DateTime.UtcNow;
            if (time is { } t && (double.IsNaN(_lastTime) || Math.Abs(t - _lastTime) > 0.01))
            {
                _lastTime = t;
                _lastProgressAt = now;
            }
            frozen = now - _lastProgressAt > FrozenAfter;

            _stalls.RemoveAll(x => now - x > TimeSpan.FromSeconds(90));
            stuck = _stalledSince is { } since && now - since > StuckBufferingAfter;
            unstable = _stalls.Count >= 4;

            if (_prevDrops >= 0) _windowDrops += Math.Max(0, drops - _prevDrops);
            _prevDrops = drops;
            if (realFps is > 0) { _windowFpsSum += realFps.Value; _windowSamples++; }

            // Real frame rate vs. what the stream claims (only after start-up).
            if (!_smoothChecked && _tick >= SmoothWarmupTicks && _declaredFps >= 20)
            {
                if (realFps is > 0) { _smoothSum += realFps.Value; _smoothSamples++; }
                if (_tick >= SmoothWarmupTicks + SmoothMeasureTicks - 1)
                {
                    _smoothChecked = true;
                    if (_smoothSamples > 0)
                    {
                        double avg = _smoothSum / _smoothSamples;
                        if (avg < _declaredFps * SmoothMinRatio)
                        {
                            choppy = true;
                            choppyText = $"real {avg:F0} fps vs claimed {_declaredFps:F0} fps";
                        }
                    }
                }
            }

            if (++_tick % 5 == 0) // every ~10 s
            {
                double avgFps = _windowSamples > 0 ? _windowFpsSum / _windowSamples : 0;
                double shown = avgFps * 10;
                double lostPct = shown + _windowDrops > 0 ? 100.0 * _windowDrops / (shown + _windowDrops) : 0;
                // More than 5% of frames dropped twice in a row = this version is too heavy right now.
                _badWindows = lostPct > 5 ? _badWindows + 1 : 0;
                dropping = _badWindows >= 2;

                double vbr = (m.GetDouble("video-bitrate") ?? 0) / 1000;
                double abr = (m.GetDouble("audio-bitrate") ?? 0) / 1000;
                double cache = m.GetDouble("demuxer-cache-duration") ?? 0;
                logLine = $"{g.DisplayName} | {CurrentVariant?.QualityLabel} {CurrentVariant?.Stream.Name} .{_currentFormat} | " +
                          $"video {vbr:F0} kb/s, audio {abr:F0} kb/s, buffer {cache:F1}s | " +
                          $"fps {avgFps:F1}, dropped {_windowDrops} ({lostPct:F1}%) | stalls(90s) {_stalls.Count}";
                _windowDrops = 0;
                _windowFpsSum = 0;
                _windowSamples = 0;
            }
        }

        if (logLine is not null) PlaybackLog.Write(logLine);

        if (choppy && CurrentVariant is { } cv)
        {
            // Broken copy (fake frame rate). Remember it and move on if there's anything else to try.
            MarkBad(cv);
            bool hasAlternative = g.Variants.Any(v => v != cv && !IsBad(v));
            PlaybackLog.Write($"{g.DisplayName} | \"{cv.Stream.Name}\" is choppy ({choppyText}) -> " +
                              (hasAlternative ? "switching to another version" : "no other version to try, keeping it"));
            if (hasAlternative)
            {
                _live = false;
                _ = Task.Run(() => StartSessionAsync(g, 0, retriesOnFirst: 0, reconnecting: true));
                return;
            }
        }

        if (frozen || stuck)
        {
            PlaybackLog.Write($"{g.DisplayName} | {(frozen ? "picture frozen" : "stuck buffering")} -> reconnecting");
            OnDropped();
        }
        else if ((unstable || dropping) && _currentIndex + 1 < g.Variants.Count)
        {
            PlaybackLog.Write($"{g.DisplayName} | {(dropping ? "dropping frames" : "keeps buffering")} -> stepping down one quality level");
            _live = false;
            int next = _currentIndex + 1;
            _ = Task.Run(() => StartSessionAsync(g, next, retriesOnFirst: 0, reconnecting: true));
        }
    }

    private double _lastShiftPos = double.NaN;
    private DateTime _lastShiftMove = DateTime.UtcNow;

    /// <summary>Behind live: still reconnect if playback stops moving for a long time.</summary>
    private void KeepAliveWhileTimeshifted(ChannelGroup g, MpvPlayer m)
    {
        var pos = m.GetDouble("time-pos");
        var now = DateTime.UtcNow;
        if (pos is { } p && (double.IsNaN(_lastShiftPos) || Math.Abs(p - _lastShiftPos) > 0.01)) { _lastShiftPos = p; _lastShiftMove = now; }
        if (now - _lastShiftMove > TimeSpan.FromSeconds(20))
        {
            PlaybackLog.Write($"{g.DisplayName} | stuck while behind live -> reconnecting");
            _lastShiftMove = now;
            OnDropped();
        }
    }

    // ------------------------------------------------------------------ info + best audio

    private async Task ReportInfoAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(1500, ct);
            if (!_live || _mpv is not { } m) return;
            var parts = new List<string>();

            if (m.GetLong("video-params/h") is { } h and > 0) parts.Add(h >= 2000 ? "4K" : $"{h}p");
            if (m.GetDouble("container-fps") is { } fps && fps >= 10 && fps <= 240)
            {
                parts.Add($"{Math.Round(fps)} fps");
                _declaredFps = fps; // used by the smoothness check
            }
            if (m.GetString("video-format") is { Length: > 0 } codec) parts.Add(CodecName(codec));

            // Prefer the richest audio (5.1 over stereo) but never change the language.
            int channels = PickBestAudio(m);
            if (channels >= 6) parts.Add("5.1 audio");

            if (parts.Count > 0)
            {
                InfoChanged?.Invoke(string.Join(" · ", parts));
                var hw = m.GetString("hwdec-current");
                PlaybackLog.Write($"{Current?.DisplayName} | stream is {string.Join(", ", parts)} | " +
                                  $"decoder {(string.IsNullOrEmpty(hw) || hw == "no" ? "software" : hw)}");
            }
        }
        catch (OperationCanceledException) { }
        catch { /* info is cosmetic */ }
    }

    /// <summary>Switches to a richer audio track in the same language if there is one. Returns the channel count in use.</summary>
    private static int PickBestAudio(MpvPlayer m)
    {
        long count = m.GetLong("track-list/count") ?? 0;
        var audio = new List<(long Id, string Lang, long Ch, bool Selected)>();
        for (int i = 0; i < count; i++)
        {
            if (m.GetString($"track-list/{i}/type") != "audio") continue;
            audio.Add((m.GetLong($"track-list/{i}/id") ?? 0,
                       m.GetString($"track-list/{i}/lang") ?? "",
                       m.GetLong($"track-list/{i}/demux-channel-count") ?? 0,
                       m.GetFlag($"track-list/{i}/selected") == true));
        }
        if (audio.Count == 0) return 0;
        var current = audio.FirstOrDefault(a => a.Selected);
        if (!current.Selected) return 0;
        var best = audio.Where(a => a.Lang == current.Lang).OrderByDescending(a => a.Ch).First();
        if (best.Id != current.Id && best.Ch > current.Ch)
        {
            m.CommandAsync("set", "aid", best.Id.ToString(CultureInfo.InvariantCulture));
            return (int)best.Ch;
        }
        return (int)current.Ch;
    }

    private static string CodecName(string s) => s.ToLowerInvariant() switch
    {
        "h264" => "H.264",
        "hevc" or "h265" => "H.265",
        "mpeg2video" => "MPEG-2",
        "av1" => "AV1",
        "vp9" => "VP9",
        var x => x.ToUpperInvariant(),
    };

    public void Dispose()
    {
        _session?.Cancel();
        _watchdog.Dispose();
        _live = false;
        var m = _mpv;
        _mpv = null;
        m?.Dispose();
    }
}
