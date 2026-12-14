import AVFoundation
import Combine

/// Plays a channel with automatic best quality:
///  - tries the best version first (the one that worked last time if remembered), then the next best…
///  - versions that failed recently go to the back of the line;
///  - if a playing stream drops, it reconnects, and after repeated drops moves to the next version.
/// ONE connection only: the old stream is always stopped before another is opened, and nothing else
/// in the app ever opens a stream.
/// The iPhone's player opens HLS (.m3u8) links, so that's the format used here.
@MainActor
final class PlayerController: ObservableObject {
    static let shared = PlayerController()

    let player = AVPlayer()
    @Published private(set) var current: ChannelGroup?
    @Published private(set) var currentVariant: Variant?
    @Published private(set) var status = ""          // "Connecting…", "" = playing / idle
    @Published private(set) var failure: String?     // shown when no version of the channel works
    @Published private(set) var paused = false
    /// Paused by the viewer with Apple's controls (Apple keeps its controls on screen meanwhile).
    @Published private(set) var viewerPaused = false
    private var timeControlObs: NSKeyValueObservation?

    var api: XtreamAPI?
    var onStarted: ((ChannelGroup) -> Void)?

    private let store = Store.shared
    private var job: Task<Void, Never>?
    private var watchdog: Task<Void, Never>?
    private var playing = false
    private var currentIndex = 0
    private var recentDrops: [Date] = []
    private var observers: [NSObjectProtocol] = []

    private init() {
        player.automaticallyWaitsToMinimizeStalling = true
        let nc = NotificationCenter.default
        observers.append(nc.addObserver(forName: .AVPlayerItemFailedToPlayToEndTime, object: nil, queue: .main) { [weak self] n in
            Task { @MainActor in self?.itemProblem(n.object as? AVPlayerItem, "failed") }
        })
        observers.append(nc.addObserver(forName: .AVPlayerItemDidPlayToEndTime, object: nil, queue: .main) { [weak self] n in
            Task { @MainActor in self?.itemProblem(n.object as? AVPlayerItem, "ended") }
        })
        timeControlObs = player.observe(\.timeControlStatus, options: [.new]) { [weak self] p, _ in
            let isPaused = p.timeControlStatus == .paused && p.currentItem != nil
            Task { @MainActor in
                guard let self else { return }
                if self.viewerPaused != isPaused { self.viewerPaused = isPaused }
            }
        }
        startWatchdog()
    }

    func play(_ group: ChannelGroup, startIndex: Int? = nil, reconnecting: Bool = false) {
        paused = false
        failure = nil
        job?.cancel()
        let start = startIndex ?? resolveStart(group)
        job = Task { await run(group, start, reconnecting) }
    }

    func stop() {
        job?.cancel()
        playing = false
        player.replaceCurrentItem(with: nil)   // closes the stream connection
        current = nil
        currentVariant = nil
        status = ""
    }

    func togglePause() {
        guard playing else { return }
        paused.toggle()
        if paused { player.pause() } else { player.play() }
    }

    private func resolveStart(_ g: ChannelGroup) -> Int {
        guard let id = store.working(g.key), let i = g.variants.firstIndex(where: { $0.stream.id == id }), !store.isBad(id) else { return 0 }
        return i
    }

    private func run(_ g: ChannelGroup, _ start0: Int, _ reconnecting: Bool) async {
        guard let api, !g.variants.isEmpty else { return }
        current = g
        playing = false
        let start = min(max(0, start0), g.variants.count - 1)
        let range = Array(start..<g.variants.count)
        let order = range.filter { !store.isBad(g.variants[$0].stream.id) } + range.filter { store.isBad(g.variants[$0].stream.id) }
        let first = order.first!

        for i in order {
            let v = g.variants[i]
            let tries = (i == first && reconnecting) ? 2 : 1
            for t in 0..<tries {
                if t > 0 { try? await Task.sleep(nanoseconds: UInt64(2_000_000_000 * t)) }
                if Task.isCancelled { return }
                status = (reconnecting || t > 0) ? "Reconnecting…" : "Connecting…"
                let ok = await tryStart(api.streamUrl(v.stream.id, "m3u8"))
                if Task.isCancelled { return }
                if ok {
                    currentIndex = i
                    currentVariant = v
                    playing = true
                    store.setWorking(g.key, v.stream.id)
                    status = ""
                    onStarted?(g)
                    return
                }
            }
            if !reconnecting || i != first { store.markBad(v.stream.id) }
        }

        player.replaceCurrentItem(with: nil)
        store.forgetWorking(g.key)
        status = ""
        failure = "This channel isn't working right now. Try again later or pick another channel."
    }

    /// Open one stream and wait until it really plays, fails, or 15 seconds pass.
    private func tryStart(_ url: URL) async -> Bool {
        player.replaceCurrentItem(with: nil)   // single connection: the old stream is closed first
        let item = AVPlayerItem(asset: AVURLAsset(url: url, options: ["AVURLAssetHTTPHeaderFieldsKey": ["User-Agent": "XtreamLive-iOS/1.0"]]))
        item.preferredForwardBufferDuration = 8
        player.replaceCurrentItem(with: item)
        player.play()
        let deadline = Date().addingTimeInterval(15)
        while Date() < deadline {
            if Task.isCancelled { return false }
            if item.status == .failed { return false }
            if item.status == .readyToPlay && player.timeControlStatus == .playing { return true }
            try? await Task.sleep(nanoseconds: 250_000_000)
        }
        return false
    }

    private func itemProblem(_ item: AVPlayerItem?, _ why: String) {
        guard playing, let item, item === player.currentItem else { return }
        // Paused: don't reconnect now. If the stream is dead when play is pressed, the watchdog sees the
        // failed item then and reconnects.
        if player.timeControlStatus == .paused { return }
        dropped(why)
    }

    /// A playing stream stopped: reconnect; after 3 drops in 2 minutes, move to the next version.
    private func dropped(_ why: String) {
        guard let g = current else { return }
        playing = false
        let now = Date()
        recentDrops.removeAll { now.timeIntervalSince($0) > 120 }
        recentDrops.append(now)
        if recentDrops.count >= 3 && currentIndex + 1 < g.variants.count {
            recentDrops.removeAll()
            if let v = currentVariant { store.markBad(v.stream.id) }
            play(g, startIndex: currentIndex + 1, reconnecting: true)
        } else {
            play(g, startIndex: currentIndex, reconnecting: true)
        }
    }

    /// Watchdog, same timing as the Windows app (checked every 2 s):
    ///  - picture frozen (playing, but the video time stopped moving) for 8 s → reconnect;
    ///  - stuck buffering for 12 s → reconnect;
    ///  - 4 buffering stalls within 90 s → the stream is unstable: move to the next version.
    /// A pause by the viewer (Apple's button or picture-in-picture) is left alone.
    private func startWatchdog() {
        watchdog = Task { [weak self] in
            var waitingSince: Date?
            var wasWaiting = false
            var lastTime = -1.0
            var lastProgress = Date()
            var stalls: [Date] = []
            while !Task.isCancelled {
                try? await Task.sleep(nanoseconds: 2_000_000_000)
                guard let self else { return }
                let now = Date()
                let tcs = self.player.timeControlStatus
                guard self.playing && !self.paused && tcs != .paused else {
                    waitingSince = nil; wasWaiting = false; lastTime = -1; lastProgress = now
                    continue
                }
                if self.player.currentItem?.status == .failed { waitingSince = nil; wasWaiting = false; lastTime = -1; lastProgress = now; self.dropped("failed"); continue }

                // Buffering
                if tcs == .waitingToPlayAtSpecifiedRate {
                    if !wasWaiting {
                        wasWaiting = true
                        stalls.removeAll { now.timeIntervalSince($0) > 90 }
                        stalls.append(now)
                        if stalls.count >= 4 {
                            stalls.removeAll(); waitingSince = nil; wasWaiting = false; lastTime = -1; lastProgress = now; self.unstable(); continue
                        }
                    }
                    if let s = waitingSince {
                        if now.timeIntervalSince(s) > 12 { waitingSince = nil; wasWaiting = false; lastTime = -1; lastProgress = now; self.dropped("stuck buffering"); continue }
                    } else { waitingSince = now }
                } else { waitingSince = nil; wasWaiting = false }

                // Frozen picture while "playing"
                if tcs == .playing {
                    let t = self.player.currentTime().seconds
                    if t.isFinite && abs(t - lastTime) > 0.01 { lastTime = t; lastProgress = now }
                    if now.timeIntervalSince(lastProgress) > 8 { waitingSince = nil; wasWaiting = false; lastTime = -1; lastProgress = now; self.dropped("frozen") ; continue }
                } else { lastProgress = now }
            }
        }
    }

    /// Too many stalls on this version: try the next one (like Windows).
    private func unstable() {
        guard let g = current else { return }
        if currentIndex + 1 < g.variants.count {
            playing = false
            recentDrops.removeAll()
            if let v = currentVariant { store.markBad(v.stream.id) }
            play(g, startIndex: currentIndex + 1, reconnecting: true)
        }
    }
}
