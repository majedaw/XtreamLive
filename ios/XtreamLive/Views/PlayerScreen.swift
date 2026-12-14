import SwiftUI
import AVKit

/// Full-screen player: Apple's own controls (pause, picture-in-picture, AirPlay, audio and subtitles),
/// plus a top bar with the channel and buttons for the channel above / below in the list.
struct PlayerScreen: View {
    @EnvironmentObject var model: AppModel
    @ObservedObject private var player = PlayerController.shared
    @State private var barVisible = true
    @State private var hideTask: Task<Void, Never>?
    @State private var epg: [EpgItem] = []

    var body: some View {
        ZStack {
            Theme.navy.ignoresSafeArea()
            SystemPlayer(player: player.player, onClose: { model.closePlayer() })
                .ignoresSafeArea()
                // Taps still reach Apple's controls; they also bring back the channel name and buttons.
                // A tap shows or hides Apple's controls; ours follow the same tap so they come and go together.
                .simultaneousGesture(TapGesture().onEnded { barVisible ? hideBar() : showBar() })
                // Backup way out: swipe down on the video.
                .simultaneousGesture(DragGesture(minimumDistance: 40).onEnded { g in
                    if g.translation.height > 120 && abs(g.translation.width) < 80 { model.closePlayer() }
                })

            if !player.status.isEmpty {
                VStack(spacing: 10) {
                    ProgressView().tint(.white)
                    Text(player.status).foregroundStyle(.white)
                }
                .padding(18).background(.black.opacity(0.55), in: RoundedRectangle(cornerRadius: 12))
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

            if barVisible { topBar.transition(.opacity) }
        }
        .statusBarHidden(!barVisible)
        .onAppear { showBar() }
        .onChange(of: model.watching) { _ in showBar(); loadEpg() }
        // Pause / play: keep ours up while paused (like Apple's), restart the hide timer on play.
        .onChange(of: player.viewerPaused) { _ in if barVisible { showBar() } }
        .task { loadEpg() }
    }

    // Apple's player has its own top row (X, picture-in-picture, AirPlay, volume), so the channel name sits
    // just below it and the star joins the ▲/▼ buttons on the right.
    private var topBar: some View {
        VStack {
            HStack(alignment: .top, spacing: 12) {
                VStack(alignment: .leading, spacing: 2) {
                    Text(model.watching?.cleanName ?? "").font(.headline).foregroundStyle(.white).lineLimit(1)
                    if let now = epg.first(where: { $0.start <= Date() && $0.end > Date() }) {
                        Text("Now: \(now.title)").font(.caption).foregroundStyle(.white.opacity(0.8)).lineLimit(1)
                    }
                    if let v = player.currentVariant, !v.label.isEmpty {
                        Text(v.label).font(.caption2.bold()).foregroundStyle(.white.opacity(0.7))
                    }
                }
                .padding(.horizontal, 10).padding(.vertical, 6)
                .background(.black.opacity(0.45), in: RoundedRectangle(cornerRadius: 10))
                .allowsHitTesting(false)
                Spacer()
            }
            .padding(.horizontal).padding(.top, 62)
            Spacer(minLength: 8)
            HStack {
                Spacer()
                VStack(spacing: 10) {
                    if let g = model.watching {
                        Button { model.toggleFavorite(g); showBar() } label: { roundIcon(model.isFavorite(g) ? "star.fill" : "star") }
                    }
                    if model.playContext.count > 1 {
                        Button { model.zap(-1); showBar() } label: { roundIcon("chevron.up") }
                        Button { model.zap(1); showBar() } label: { roundIcon("chevron.down") }
                    }
                }
                .padding(.trailing)
            }
            // Keep clear of Apple's bottom row (LIVE, timeline, speed, audio and subtitles).
            Spacer(minLength: 120)
        }
    }

    private func roundIcon(_ name: String) -> some View {
        Image(systemName: name).font(.system(size: 17, weight: .semibold)).foregroundStyle(.white)
            .frame(width: 40, height: 40).background(.black.opacity(0.5), in: Circle())
    }

    private func showBar() {
        withAnimation { barVisible = true }
        hideTask?.cancel()
        // Apple's controls stay up while paused, and hide after about 4 seconds while playing; ours do the same.
        if player.viewerPaused { return }
        hideTask = Task {
            try? await Task.sleep(nanoseconds: 4_000_000_000)
            if !Task.isCancelled { withAnimation { barVisible = false } }
        }
    }

    private func hideBar() {
        hideTask?.cancel()
        withAnimation { barVisible = false }
    }

    private func loadEpg() {
        epg = []
        guard let g = model.watching, let id = g.variants.first?.stream.id, let api = model.api else { return }
        Task { let items = await api.shortEpg(id, limit: 2); if model.watching == g { epg = items } }
    }
}

/// Apple's player view: native controls, picture-in-picture, AirPlay.
/// Its own X button closes the channel.
struct SystemPlayer: UIViewControllerRepresentable {
    let player: AVPlayer
    let onClose: () -> Void

    func makeCoordinator() -> Coordinator { Coordinator(onClose: onClose) }

    final class Coordinator: NSObject, AVPlayerViewControllerDelegate {
        var onClose: () -> Void
        init(onClose: @escaping () -> Void) { self.onClose = onClose }

        // Apple's X ends its "full screen" mode; here that means closing the player.
        func playerViewController(_ playerViewController: AVPlayerViewController,
                                  willEndFullScreenPresentationWithAnimationCoordinator coordinator: UIViewControllerTransitionCoordinator) {
            coordinator.animate(alongsideTransition: nil) { ctx in
                if !ctx.isCancelled { DispatchQueue.main.async { self.onClose() } }
            }
        }
    }

    func makeUIViewController(context: Context) -> AVPlayerViewController {
        let vc = AVPlayerViewController()
        vc.delegate = context.coordinator
        vc.player = player
        vc.allowsPictureInPicturePlayback = true
        vc.canStartPictureInPictureAutomaticallyFromInline = true
        vc.videoGravity = Store.shared.pictureFill ? .resizeAspectFill : .resizeAspect
        vc.view.backgroundColor = UIColor(red: 0.055, green: 0.10, blue: 0.18, alpha: 1)
        return vc
    }

    func updateUIViewController(_ vc: AVPlayerViewController, context: Context) {
        context.coordinator.onClose = onClose
        if vc.player !== player { vc.player = player }
    }
}
