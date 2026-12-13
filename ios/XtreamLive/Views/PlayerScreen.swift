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
            SystemPlayer(player: player.player)
                .ignoresSafeArea()
                .onTapGesture { showBar() }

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
            else {
                // Apple's player keeps taps for its own controls: a tap along the top brings the bar back.
                VStack { Color.clear.frame(height: 90).contentShape(Rectangle()).onTapGesture { showBar() }; Spacer() }
            }
        }
        .statusBarHidden(!barVisible)
        .onAppear { showBar() }
        .onChange(of: model.watching) { _ in showBar(); loadEpg() }
        .task { loadEpg() }
    }

    private var topBar: some View {
        VStack {
            HStack(alignment: .top, spacing: 12) {
                Button { model.closePlayer() } label: { roundIcon("xmark") }
                VStack(alignment: .leading, spacing: 2) {
                    Text(model.watching?.cleanName ?? "").font(.headline).foregroundStyle(.white).lineLimit(1)
                    if let now = epg.first(where: { $0.start <= Date() && $0.end > Date() }) {
                        Text("Now: \(now.title)").font(.caption).foregroundStyle(.white.opacity(0.8)).lineLimit(1)
                    }
                    if let v = player.currentVariant, !v.label.isEmpty {
                        Text(v.label).font(.caption2.bold()).foregroundStyle(.white.opacity(0.7))
                    }
                }
                Spacer()
                if let g = model.watching {
                    Button { model.toggleFavorite(g) } label: { roundIcon(model.isFavorite(g) ? "star.fill" : "star") }
                }
            }
            .padding(.horizontal).padding(.top, 8)
            Spacer()
            if model.playContext.count > 1 {
                HStack {
                    Spacer()
                    VStack(spacing: 14) {
                        Button { model.zap(-1); showBar() } label: { roundIcon("chevron.up") }
                        Button { model.zap(1); showBar() } label: { roundIcon("chevron.down") }
                    }
                    .padding(.trailing)
                }
                Spacer()
            }
        }
    }

    private func roundIcon(_ name: String) -> some View {
        Image(systemName: name).font(.system(size: 17, weight: .semibold)).foregroundStyle(.white)
            .frame(width: 42, height: 42).background(.black.opacity(0.5), in: Circle())
    }

    private func showBar() {
        withAnimation { barVisible = true }
        hideTask?.cancel()
        hideTask = Task {
            try? await Task.sleep(nanoseconds: 5_000_000_000)
            if !Task.isCancelled { withAnimation { barVisible = false } }
        }
    }

    private func loadEpg() {
        epg = []
        guard let g = model.watching, let id = g.variants.first?.stream.id, let api = model.api else { return }
        Task { let items = await api.shortEpg(id, limit: 2); if model.watching == g { epg = items } }
    }
}

/// Apple's player view: native controls, picture-in-picture, AirPlay.
struct SystemPlayer: UIViewControllerRepresentable {
    let player: AVPlayer

    func makeUIViewController(context: Context) -> AVPlayerViewController {
        let vc = AVPlayerViewController()
        vc.player = player
        vc.allowsPictureInPicturePlayback = true
        vc.canStartPictureInPictureAutomaticallyFromInline = true
        vc.videoGravity = Store.shared.pictureFill ? .resizeAspectFill : .resizeAspect
        vc.view.backgroundColor = UIColor(red: 0.055, green: 0.10, blue: 0.18, alpha: 1)
        return vc
    }

    func updateUIViewController(_ vc: AVPlayerViewController, context: Context) {
        if vc.player !== player { vc.player = player }
    }
}
