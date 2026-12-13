import SwiftUI

/// Sports Center: live games and the next 24 hours for your leagues, and the channels in your list that show each one.
/// Games are saved, so reopening shows them at once while fresh scores load.
@MainActor
final class SportsModel: ObservableObject {
    @Published private(set) var games: [SportEvent] = []
    @Published private(set) var status = ""
    @Published private(set) var loading = false
    private var loadedAt = Date.distantPast
    private let store = Store.shared

    init() {
        if let data = store.loadSports(), let saved = try? JSONDecoder().decode(Saved.self, from: data),
           Date().timeIntervalSince(saved.at) < 12 * 3600 {
            let ids = Set(store.sportsLeagues)
            games = saved.games.filter { ids.contains($0.league.id) && Sports.stillRelevant($0) }
            loadedAt = saved.at
            if !games.isEmpty { status = summary(at: saved.at) }
        }
    }

    private struct Saved: Codable { let at: Date; let games: [SportEvent] }

    func refreshIfOld() async { if Date().timeIntervalSince(loadedAt) > 60 || games.isEmpty { await load() } }

    func load() async {
        let ids = store.sportsLeagues
        let leagues = Sports.catalog.filter { ids.contains($0.id) }
        if leagues.isEmpty { games = []; status = "No leagues chosen · tap Leagues"; return }
        if loading { return }
        loading = true
        defer { loading = false }
        let had = !games.isEmpty
        if !had { status = "Loading games…" }
        do {
            let list = try await Sports.liveAndUpcoming(leagues, previous: games)
            loadedAt = Date()
            games = list
            status = list.isEmpty ? "No live or upcoming games in your leagues · tap Leagues to add more" : summary(at: loadedAt)
            if let data = try? JSONEncoder().encode(Saved(at: loadedAt, games: list)) { store.saveSports(data) }
        } catch {
            status = had ? "Couldn't update · showing games from \(loadedAt.formatted(date: .omitted, time: .shortened))"
                         : "Couldn't load games. Check the internet connection."
        }
    }

    func leaguesChanged() {
        let ids = Set(store.sportsLeagues)
        games = games.filter { ids.contains($0.league.id) }
        loadedAt = .distantPast
    }

    private func summary(at: Date) -> String {
        let live = games.filter { $0.state == .live }.count
        return "\(live) live · \(games.count - live) upcoming · updated \(at.formatted(date: .omitted, time: .shortened))"
    }
}

struct SportsTab: View {
    @EnvironmentObject var model: AppModel
    @StateObject private var sports = SportsModel()
    @State private var showLeagues = false

    var body: some View {
        NavigationStack {
            List {
                if !sports.status.isEmpty {
                    Text(sports.status).font(.footnote).foregroundStyle(.secondary).listRowSeparator(.hidden)
                }
                ForEach(sports.games) { ev in
                    NavigationLink { GameDetail(event: ev) } label: { GameRow(event: ev) }
                }
            }
            .listStyle(.plain)
            .refreshable { await sports.load() }
            .navigationTitle("Sports")
            .toolbar {
                ToolbarItem(placement: .navigationBarTrailing) { Button("Leagues") { showLeagues = true } }
                ToolbarItem(placement: .navigationBarLeading) { if sports.loading { ProgressView() } }
            }
            .sheet(isPresented: $showLeagues, onDismiss: { sports.leaguesChanged(); Task { await sports.load() } }) { LeaguesView() }
            .task {
                await sports.refreshIfOld()
                while !Task.isCancelled {                       // live scores every minute while open
                    try? await Task.sleep(nanoseconds: 60_000_000_000)
                    await sports.load()
                }
            }
        }
    }
}

struct GameRow: View {
    let event: SportEvent
    var body: some View {
        HStack(spacing: 12) {
            VStack {
                if event.state == .live {
                    Text("● LIVE").font(.caption.bold()).foregroundStyle(Theme.live)
                    Text(event.statusText).font(.caption2).foregroundStyle(Theme.live).lineLimit(1)
                } else if event.state == .postponed {
                    Text("Postponed").font(.caption2).foregroundStyle(.secondary)
                } else {
                    if !Calendar.current.isDateInToday(event.start) { Text("Tomorrow").font(.caption2).foregroundStyle(.secondary) }
                    Text(event.start.formatted(date: .omitted, time: .shortened)).font(.caption.bold())
                }
            }
            .frame(width: 70)
            VStack(alignment: .leading, spacing: 3) {
                Text(title).lineLimit(2)
                Text(([event.league.name] + (event.broadcasts.isEmpty ? [] : ["TV: " + event.broadcasts.joined(separator: ", ")]))
                    .joined(separator: "  ·  ")).font(.caption).foregroundStyle(.secondary).lineLimit(1)
            }
        }
    }

    private var title: String {
        guard let h = event.home, let a = event.away else { return event.title }
        if event.state == .live && (h.score != nil || a.score != nil) {
            return "\(a.shortName)  \(a.score ?? "-")  –  \(h.score ?? "-")  \(h.shortName)"
        }
        return "\(a.shortName)  vs  \(h.shortName)"
    }
}

struct GameDetail: View {
    @EnvironmentObject var model: AppModel
    let event: SportEvent
    @State private var matches: [ChannelMatch]?

    var body: some View {
        List {
            Section {
                VStack(alignment: .leading, spacing: 6) {
                    Text(event.title).font(.headline)
                    Text(info).font(.subheadline).foregroundStyle(.secondary)
                }
            }
            Section(matches.map { $0.isEmpty ? "No matching channels found in your list" : "\($0.count) channels" } ?? "Finding channels…") {
                if let matches {
                    let channels = matches.map { $0.channel }
                    ForEach(matches) { m in
                        Button { model.watch(m.channel, from: channels) } label: {
                            VStack(alignment: .leading, spacing: 2) {
                                Text(m.channel.cleanName).foregroundStyle(.primary)
                                Text(m.reason).font(.caption).foregroundStyle(.secondary)
                            }
                        }
                    }
                } else { ProgressView() }
            }
        }
        .navigationTitle(event.league.shortName)
        .navigationBarTitleDisplayMode(.inline)
        .task {
            var ix = model.sportsIndex
            while ix == nil && !Task.isCancelled { try? await Task.sleep(nanoseconds: 300_000_000); ix = model.sportsIndex }
            guard let ix else { return }
            let ev = event
            matches = await Task.detached(priority: .userInitiated) { Sports.findChannels(ev, ix) }.value
        }
    }

    private var info: String {
        var parts: [String] = []
        parts.append(event.state == .live ? "Live · \(event.statusText)" : "Starts \(event.start.formatted(date: .abbreviated, time: .shortened))")
        if let v = event.venue, !v.isEmpty { parts.append(v) }
        if !event.broadcasts.isEmpty { parts.append("TV: " + event.broadcasts.joined(separator: ", ")) }
        return parts.joined(separator: "  ·  ")
    }
}

struct LeaguesView: View {
    @Environment(\.dismiss) private var dismiss
    @State private var chosen = Set(Store.shared.sportsLeagues)

    var body: some View {
        NavigationStack {
            List {
                ForEach(Array(Dictionary(grouping: Sports.catalog, by: { $0.sport }).keys).sorted(), id: \.self) { sport in
                    Section(sport) {
                        ForEach(Sports.catalog.filter { $0.sport == sport }, id: \.id) { lg in
                            Button {
                                if chosen.contains(lg.id) { chosen.remove(lg.id) } else { chosen.insert(lg.id) }
                            } label: {
                                HStack {
                                    Text(lg.name).foregroundStyle(.primary)
                                    Spacer()
                                    if chosen.contains(lg.id) { Image(systemName: "checkmark").foregroundStyle(Theme.accent) }
                                }
                            }
                        }
                    }
                }
            }
            .navigationTitle("Leagues")
            .toolbar {
                ToolbarItem(placement: .confirmationAction) {
                    Button("Done") {
                        Store.shared.sportsLeagues = Sports.catalog.map { $0.id }.filter { chosen.contains($0) }
                        dismiss()
                    }
                }
            }
        }
    }
}
