import SwiftUI
import AVKit
import AVFoundation

/// Full-screen player with its own controls, so everything shows and hides together on one tap:
/// close, picture-in-picture, AirPlay, mute, back / forward 10 s, play / pause, LIVE, audio and subtitles,
/// favorite star, and the channel above / below in the list.
struct PlayerScreen: View {
    @EnvironmentObject var model: AppModel
    @ObservedObject private var player = PlayerController.shared
    @StateObject private var pip = PipBox()
    @State private var controlsVisible = true
    @State private var hideTask: Task<Void, Never>?
    @State private var muted = false
    @State private var canSkip = false        // the stream keeps enough past video to rewind
    @State private var behindLive = false
    @State private var audioGroup: AVMediaSelectionGroup?
    @State private var subtitleGroup: AVMediaSelectionGroup?
    @State private var loadedItem: AVPlayerItem?
    private let tick = Timer.publish(every: 1, on: .main, in: .common).autoconnect()

    var body: some View {
        ZStack {
            Theme.navy.ignoresSafeArea()
            VideoSurface(player: player.player, pip: pip).ignoresSafeArea()

            // Tap anywhere: show / hide all controls. Swipe down: close.
            Color.clear.contentShape(Rectangle()).ignoresSafeArea()
                .onTapGesture { controlsVisible ? hideControls() : showControls() }
                .simultaneousGesture(DragGesture(minimumDistance: 40).onEnded { g in
                    if g.translation.height > 120 && abs(g.translation.width) < 80 { model.closePlayer() }
                })

            if controlsVisible { controls.transition(.opacity) }

            if !player.status.isEmpty {
                VStack(spacing: 10) {
                    ProgressView().tint(.white)
                    Text(player.status).foregroundStyle(.white)
                }
                .padding(18).background(.black.opacity(0.6), in: RoundedRectangle(cornerRadius: 12))
                .allowsHitTesting(false)
            }

            if let f = player.failure {
                VStack(spacing: 14) {
                    Text(f).multilineTextAlignment(.center).foregroundStyle(.white)
                    HStack {
                        Button("Try again") { if let g = model.watching { player.play(g, startIndex: 0) } }
                            .buttonStyle(.borderedProminent)
                        Button("Close") { model.closePlayer() }.buttonStyle(.bordered)
                    }
                }
                .padding(20).background(.black.opacity(0.7), in: RoundedRectangle(cornerRadius: 14)).padding()
            }
        }
        .statusBarHidden(!controlsVisible)
        .onAppear { showControls() }
        .onChange(of: model.watching) { _ in showControls(); audioGroup = nil; subtitleGroup = nil; loadedItem = nil }
        // Paused: controls stay up. Playing again: they hide after a few seconds.
        .onChange(of: player.viewerPaused) { _ in if controlsVisible { showControls() } }
        .onReceive(tick) { _ in refreshState() }
    }

    // MARK: Controls

    private var controls: some View {
        ZStack {
            LinearGradient(colors: [.black.opacity(0.55), .clear, .clear, .black.opacity(0.55)], startPoint: .top, endPoint: .bottom)
                .ignoresSafeArea().allowsHitTesting(false)

            VStack {
                // Top row
                HStack(spacing: 14) {
                    icon("xmark") { model.closePlayer() }
                    if pip.supported { icon(pip.active ? "pip.exit" : "pip.enter") { pip.toggle() } }
                    AirPlayButton().frame(width: 44, height: 44)
                    Spacer()
                    icon(muted ? "speaker.slash.fill" : "speaker.wave.2.fill") {
                        muted.toggle(); player.player.isMuted = muted; showControls()
                    }
                }
                Spacer()
                // Bottom row
                HStack {
                    Button { goLive() } label: {
                        Text("LIVE").font(.caption.bold()).foregroundStyle(.white)
                            .padding(.horizontal, 9).padding(.vertical, 4)
                            .background(behindLive ? Color.gray.opacity(0.7) : Theme.live, in: Capsule())
                    }
                    Spacer()
                    if audioOptions.count > 1 || !subtitleOptions.isEmpty { tracksMenu }
                }
            }
            .padding(.horizontal, 18).padding(.vertical, 8)

            // Center: back 10 / play-pause / forward 10
            if player.status.isEmpty {
                HStack(spacing: 48) {
                    if canSkip { icon("gobackward.10", size: 30) { skip(-10) } }
                    icon(player.viewerPaused ? "play.fill" : "pause.fill", size: 42) { togglePlay() }
                    if canSkip {
                        icon("goforward.10", size: 30) { skip(10) }
                            .disabled(!behindLive).opacity(behindLive ? 1 : 0.35)
                    }
                }
            }

            // Right side: favorite, channel above / below
            HStack {
                Spacer()
                VStack(spacing: 12) {
                    if let g = model.watching {
                        roundButton(model.isFavorite(g) ? "star.fill" : "star") { model.toggleFavorite(g); showControls() }
                    }
                    if model.playContext.count > 1 {
                        roundButton("chevron.up") { model.zap(-1); showControls() }
                        roundButton("chevron.down") { model.zap(1); showControls() }
                    }
                }
                .padding(.trailing, 18)
            }
        }
    }

    private var audioOptions: [AVMediaSelectionOption] { audioGroup?.options ?? [] }
    private var subtitleOptions: [AVMediaSelectionOption] { subtitleGroup?.options ?? [] }

    private var tracksMenu: some View {
        let item = player.player.currentItem
        return Menu {
            if audioOptions.count > 1, let g = audioGroup {
                Section("Audio") {
                    ForEach(audioOptions, id: \.self) { o in
                        Button { item?.select(o, in: g) } label: {
                            if item?.currentMediaSelection.selectedMediaOption(in: g) == o { Label(o.displayName, systemImage: "checkmark") }
                            else { Text(o.displayName) }
                        }
                    }
                }
            }
            if !subtitleOptions.isEmpty, let g = subtitleGroup {
                Section("Subtitles") {
                    Button { item?.select(nil, in: g) } label: {
                        if item?.currentMediaSelection.selectedMediaOption(in: g) == nil { Label("Off", systemImage: "checkmark") }
                        else { Text("Off") }
                    }
                    ForEach(subtitleOptions, id: \.self) { o in
                        Button { item?.select(o, in: g) } label: {
                            if item?.currentMediaSelection.selectedMediaOption(in: g) == o { Label(o.displayName, systemImage: "checkmark") }
                            else { Text(o.displayName) }
                        }
                    }
                }
            }
        } label: {
            Image(systemName: "captions.bubble").font(.system(size: 20, weight: .semibold)).foregroundStyle(.white)
                .frame(width: 44, height: 44).contentShape(Rectangle())
        }
    }

    private func icon(_ name: String, size: CGFloat = 20, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Image(systemName: name).font(.system(size: size, weight: .semibold)).foregroundStyle(.white)
                .shadow(color: .black.opacity(0.4), radius: 3)
                .frame(width: size + 26, height: size + 26).contentShape(Rectangle())
        }
    }

    private func roundButton(_ name: String, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Image(systemName: name).font(.system(size: 17, weight: .semibold)).foregroundStyle(.white)
                .frame(width: 40, height: 40).background(.black.opacity(0.5), in: Circle())
        }
    }

    // MARK: Actions

    private func showControls() {
        withAnimation(.easeOut(duration: 0.2)) { controlsVisible = true }
        hideTask?.cancel()
        if player.viewerPaused { return }   // stay up while paused
        hideTask = Task {
            try? await Task.sleep(nanoseconds: 4_000_000_000)
            if !Task.isCancelled { withAnimation(.easeIn(duration: 0.25)) { controlsVisible = false } }
        }
    }

    private func hideControls() {
        hideTask?.cancel()
        withAnimation(.easeIn(duration: 0.2)) { controlsVisible = false }
    }

    private func togglePlay() {
        let p = player.player
        if p.timeControlStatus == .paused { p.play() } else { p.pause() }
        showControls()
    }

    private func liveRange() -> CMTimeRange? {
        guard let r = player.player.currentItem?.seekableTimeRanges.last?.timeRangeValue,
              r.duration.seconds.isFinite, r.duration.seconds > 0 else { return nil }
        return r
    }

    private func skip(_ secs: Double) {
        guard let r = liveRange() else { return }
        let cur = player.player.currentTime().seconds
        let t = min(max(cur + secs, r.start.seconds + 1), r.end.seconds - 2)
        player.player.seek(to: CMTime(seconds: t, preferredTimescale: 600))
        showControls()
    }

    private func goLive() {
        if let r = liveRange() {
            player.player.seek(to: CMTime(seconds: r.end.seconds - 2, preferredTimescale: 600))
        }
        player.player.play()
        showControls()
    }

    /// Once a second: can this stream rewind, are we behind live, which audio / subtitle tracks exist.
    private func refreshState() {
        guard let item = player.player.currentItem else { canSkip = false; behindLive = false; return }
        if let r = liveRange(), r.duration.seconds > 20 {
            canSkip = true
            behindLive = r.end.seconds - player.player.currentTime().seconds > 15
        } else { canSkip = false; behindLive = false }
        if muted != player.player.isMuted { muted = player.player.isMuted }
        if loadedItem !== item && item.status == .readyToPlay {
            loadedItem = item
            let asset = item.asset
            Task {
                let a = try? await asset.loadMediaSelectionGroup(for: .audible)
                let s = try? await asset.loadMediaSelectionGroup(for: .legible)
                if player.player.currentItem === item { audioGroup = a ?? nil; subtitleGroup = s ?? nil }
            }
        }
    }
}

// MARK: - Video, picture-in-picture, AirPlay

final class PlayerLayerView: UIView {
    override class var layerClass: AnyClass { AVPlayerLayer.self }
    var playerLayer: AVPlayerLayer { layer as! AVPlayerLayer }
}

/// Just the picture (no built-in controls).
struct VideoSurface: UIViewRepresentable {
    let player: AVPlayer
    let pip: PipBox

    func makeUIView(context: Context) -> PlayerLayerView {
        let v = PlayerLayerView()
        v.backgroundColor = UIColor(red: 0.055, green: 0.10, blue: 0.18, alpha: 1)
        v.playerLayer.player = player
        v.playerLayer.videoGravity = Store.shared.pictureFill ? .resizeAspectFill : .resizeAspect
        pip.attach(v.playerLayer)
        return v
    }

    func updateUIView(_ v: PlayerLayerView, context: Context) {
        if v.playerLayer.player !== player { v.playerLayer.player = player }
    }
}

/// Picture-in-picture: the button, and automatic when you swipe home while watching.
final class PipBox: NSObject, ObservableObject, AVPictureInPictureControllerDelegate {
    @Published var active = false
    private var controller: AVPictureInPictureController?
    var supported: Bool { AVPictureInPictureController.isPictureInPictureSupported() }

    func attach(_ layer: AVPlayerLayer) {
        guard controller == nil, supported else { return }
        let made: AVPictureInPictureController? = AVPictureInPictureController(playerLayer: layer)
        guard let c = made else { return }
        c.canStartPictureInPictureAutomaticallyFromInline = true
        c.delegate = self
        controller = c
    }

    func toggle() {
        guard let c = controller else { return }
        if c.isPictureInPictureActive { c.stopPictureInPicture() } else { c.startPictureInPicture() }
    }

    func pictureInPictureControllerDidStartPictureInPicture(_ c: AVPictureInPictureController) { active = true }
    func pictureInPictureControllerDidStopPictureInPicture(_ c: AVPictureInPictureController) { active = false }
    func pictureInPictureController(_ c: AVPictureInPictureController,
                                    restoreUserInterfaceForPictureInPictureStopWithCompletionHandler done: @escaping (Bool) -> Void) {
        done(true)
    }
}

/// Apple's AirPlay picker.
struct AirPlayButton: UIViewRepresentable {
    func makeUIView(context: Context) -> AVRoutePickerView {
        let v = AVRoutePickerView()
        v.tintColor = .white
        v.activeTintColor = UIColor(Theme.accent)
        v.prioritizesVideoDevices = true
        return v
    }
    func updateUIView(_ v: AVRoutePickerView, context: Context) {}
}
