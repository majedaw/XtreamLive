import Foundation
import SwiftUI

/// The app's state: login, the channel list (grouped by quality), favorites, what's playing.
@MainActor
final class AppModel: ObservableObject {
    @Published var loggedIn: Bool
    @Published private(set) var account: Account?
    @Published private(set) var categories: [Category] = []
    @Published private(set) var groups: [ChannelGroup] = []          // after the countries filter
    @Published private(set) var loading = false
    @Published var loadError: String?
    @Published var favorites: [String]
    @Published var recent: [String]
    @Published var watching: ChannelGroup?                          // the full-screen player is open for this
    @Published var askCountries = false

    private(set) var allGroups: [ChannelGroup] = []
    private var byKey: [String: ChannelGroup] = [:]
    private var countByCategory: [String: Int] = [:]
    private(set) var sportsIndex: Sports.Index?
    /// The list the open channel came from: ▲/▼ in the player move through it.
    var playContext: [ChannelGroup] = []

    let store = Store.shared
    let player = PlayerController.shared
    private(set) var api: XtreamAPI?

    init() {
        loggedIn = Store.shared.hasLogin
        favorites = Store.shared.favorites
        recent = Store.shared.recent
        player.onStarted = { [weak self] g in self?.started(g) }
    }

    // ------------------------------------------------------------------ login

    func signIn(server: String, username: String, password: String) async throws {
        let api = try XtreamAPI(server: server, username: username, password: password)
        account = try await api.login()
        store.server = api.baseUrl
        store.username = api.username
        store.password = password
        self.api = api
        player.api = api
        loggedIn = true
        await refreshLists(force: true)
    }

    func signOut() {
        player.stop()
        watching = nil
        store.signOut()
        api = nil; account = nil
        allGroups = []; groups = []; categories = []; byKey = [:]; sportsIndex = nil
        loggedIn = false
    }

    /// At start: show the saved list at once, then refresh it (and the account) in the background.
    func start() async {
        guard loggedIn, api == nil, let pw = store.password,
              let api = try? XtreamAPI(server: store.server, username: store.username, password: pw) else { return }
        self.api = api
        player.api = api
        if let cached = store.loadCache() { await apply(cats: cached.0, streams: cached.1) }
        Task { self.account = try? await api.login() }
        if allGroups.isEmpty || store.cacheAge > 6 * 3600 { await refreshLists(force: false) }
    }

    func refreshLists(force: Bool) async {
        guard let api else { return }
        loading = true
        loadError = nil
        defer { loading = false }
        do {
            async let c = api.categoriesData()
            async let s = api.streamsData()
            let (cats, streams) = try await (c, s)
            store.saveCache(cats: cats, streams: streams)
            await apply(cats: cats, streams: streams)
        } catch {
            if allGroups.isEmpty || force { loadError = error.localizedDescription }
        }
    }

    private func apply(cats: Data, streams: Data) async {
        let (categories, groups) = await Task.detached(priority: .userInitiated) { () -> ([Category], [ChannelGroup]) in
            let c = Parse.categories(cats)
            return (c, ChannelGrouper.group(Parse.streams(streams), c))
        }.value
        allGroups = groups
        byKey = Dictionary(groups.map { ($0.key, $0) }, uniquingKeysWith: { a, _ in a })
        self.categories = categories
        applyCountries()
        if store.countries == nil && !allCountries().isEmpty { askCountries = true }
    }

    // ------------------------------------------------------------------ countries filter

    /// Country tags found in the list, with how many channels each has.
    func allCountries() -> [(String, Int)] {
        var counts: [String: Int] = [:]
        for g in allGroups { counts[g.country, default: 0] += 1 }
        return counts.sorted { $0.value > $1.value }
    }

    func setCountries(_ set: Set<String>) {
        store.countries = set
        applyCountries()
    }

    private func applyCountries() {
        let allowed = store.countries ?? []
        groups = allowed.isEmpty ? allGroups : allGroups.filter { allowed.contains($0.country) }
        var counts: [String: Int] = [:]
        for g in groups { counts[g.categoryId, default: 0] += 1 }
        countByCategory = counts
        let list = groups
        Task.detached(priority: .utility) {
            let ix = Sports.Index(list)
            await MainActor.run { self.sportsIndex = ix }
        }
    }

    // ------------------------------------------------------------------ lists

    var visibleCategories: [(Category, Int)] {
        categories.compactMap { c in countByCategory[c.id].map { (c, $0) } }
    }

    func channels(in categoryId: String) -> [ChannelGroup] { groups.filter { $0.categoryId == categoryId } }

    var favoriteChannels: [ChannelGroup] { favorites.compactMap { byKey[$0] } }
    var recentChannels: [ChannelGroup] { recent.compactMap { byKey[$0] } }

    func search(_ text: String) -> [ChannelGroup] {
        let words = text.withoutDiacritics.lowercased().split(separator: " ").map(String.init)
        if words.isEmpty { return [] }
        return Array(groups.lazy.filter { g in words.allSatisfy { g.searchText.contains($0) } }.prefix(300))
    }

    func isFavorite(_ g: ChannelGroup) -> Bool { favorites.contains(g.key) }

    func toggleFavorite(_ g: ChannelGroup) {
        store.toggleFavorite(g.key)
        favorites = store.favorites
    }

    func moveFavorites(from: IndexSet, to: Int) {
        var f = favorites
        f.move(fromOffsets: from, toOffset: to)
        store.favorites = f
        favorites = f
    }

    // ------------------------------------------------------------------ watching

    func watch(_ g: ChannelGroup, from list: [ChannelGroup]) {
        playContext = list
        watching = g
        player.play(g)
    }

    /// ▲/▼ in the player: the channel above/below in the list it was opened from.
    func zap(_ step: Int) {
        guard let cur = watching, !playContext.isEmpty else { return }
        let i = playContext.firstIndex(of: cur) ?? 0
        let next = playContext[(i + step + playContext.count) % playContext.count]
        watching = next
        player.play(next)
    }

    func closePlayer() {
        player.stop()
        watching = nil
    }

    private func started(_ g: ChannelGroup) {
        store.addRecent(g.key)
        store.lastChannel = g.key
        recent = store.recent
    }

    func channel(_ key: String) -> ChannelGroup? { byKey[key] }
}
