import SwiftUI

/// Categories, with a search box over all channels.
struct ChannelsTab: View {
    @EnvironmentObject var model: AppModel
    @State private var query = ""

    var body: some View {
        NavigationStack {
            Group {
                if !query.isEmpty {
                    let results = model.search(query)
                    if results.isEmpty { emptyText("No channels match “\(query)”") }
                    else { ChannelList(channels: results) }
                } else if model.groups.isEmpty {
                    VStack(spacing: 12) {
                        if model.loading { ProgressView("Loading channels…") }
                        else if let e = model.loadError {
                            Text(e).multilineTextAlignment(.center).foregroundStyle(.secondary)
                            Button("Try again") { Task { await model.refreshLists(force: true) } }
                        } else { ProgressView() }
                    }.padding()
                } else {
                    List {
                        if !model.recentChannels.isEmpty {
                            NavigationLink {
                                ChannelList(channels: model.recentChannels).navigationTitle("Recent")
                            } label: { CategoryRow(name: "🕘 Recent", count: model.recentChannels.count) }
                        }
                        NavigationLink {
                            ChannelList(channels: model.groups).navigationTitle("All channels")
                        } label: { CategoryRow(name: "All channels", count: model.groups.count) }
                        ForEach(model.visibleCategories, id: \.0.id) { item in
                            NavigationLink {
                                ChannelList(channels: model.channels(in: item.0.id)).navigationTitle(item.0.name)
                            } label: { CategoryRow(name: item.0.name, count: item.1) }
                        }
                    }
                    .listStyle(.plain)
                    .refreshable { await model.refreshLists(force: true) }
                }
            }
            .navigationTitle("Channels")
            .searchable(text: $query, prompt: "Search channels")
        }
    }
}

func emptyText(_ s: String) -> some View {
    Text(s).foregroundStyle(.secondary).multilineTextAlignment(.center).padding().frame(maxWidth: .infinity, maxHeight: .infinity)
}

struct CategoryRow: View {
    let name: String, count: Int
    var body: some View {
        HStack { Text(name).lineLimit(1); Spacer(); Text("\(count)").foregroundStyle(.secondary).monospacedDigit() }
    }
}

struct ChannelList: View {
    @EnvironmentObject var model: AppModel
    let channels: [ChannelGroup]

    var body: some View {
        List(channels) { g in
            Button { model.watch(g, from: channels) } label: { ChannelRow(group: g) }
                .swipeActions(edge: .trailing) {
                    Button { model.toggleFavorite(g) } label: {
                        Label(model.isFavorite(g) ? "Unfavorite" : "Favorite", systemImage: model.isFavorite(g) ? "star.slash" : "star")
                    }.tint(.yellow)
                }
                .contextMenu {
                    Button { model.toggleFavorite(g) } label: {
                        Label(model.isFavorite(g) ? "Remove from Favorites" : "Add to Favorites", systemImage: "star")
                    }
                }
        }
        .listStyle(.plain)
    }
}

struct ChannelRow: View {
    @EnvironmentObject var model: AppModel
    @ObservedObject private var player = PlayerController.shared
    let group: ChannelGroup

    var body: some View {
        HStack(spacing: 12) {
            Logo(url: group.icon, initials: group.initials).frame(width: 54, height: 36)
            VStack(alignment: .leading, spacing: 2) {
                Text(group.cleanName).lineLimit(1).foregroundStyle(.primary)
                if !group.bestLabel.isEmpty || group.variants.count > 1 {
                    Text([group.bestLabel, group.variants.count > 1 ? "\(group.variants.count) versions" : ""]
                        .filter { !$0.isEmpty }.joined(separator: " · "))
                        .font(.caption).foregroundStyle(.secondary)
                }
            }
            Spacer()
            if model.isFavorite(group) { Image(systemName: "star.fill").font(.caption).foregroundStyle(.yellow) }
            if player.current == group { Image(systemName: "dot.radiowaves.left.and.right").foregroundStyle(Theme.live) }
        }
        .contentShape(Rectangle())
    }
}

struct Logo: View {
    let url: String?, initials: String
    var body: some View {
        ZStack {
            RoundedRectangle(cornerRadius: 6).fill(Theme.navy)
            if let s = url, let u = URL(string: s) {
                AsyncImage(url: u) { phase in
                    if let img = phase.image { img.resizable().scaledToFit().padding(3) }
                    else { Text(initials).font(.caption.bold()).foregroundStyle(.secondary) }
                }
            } else {
                Text(initials).font(.caption.bold()).foregroundStyle(.secondary)
            }
        }
    }
}

/// Favorites in your own order (Edit to drag them around), then recent channels.
struct FavoritesTab: View {
    @EnvironmentObject var model: AppModel

    var body: some View {
        NavigationStack {
            let favs = model.favoriteChannels
            Group {
                if favs.isEmpty && model.recentChannels.isEmpty {
                    emptyText("No favorites yet.\nSwipe left on a channel (or press and hold it) to add it.")
                } else {
                    List {
                        if !favs.isEmpty {
                            Section("Favorites") {
                                ForEach(favs) { g in
                                    Button { model.watch(g, from: favs) } label: { ChannelRow(group: g) }
                                }
                                .onMove { model.moveFavorites(from: $0, to: $1) }
                                .onDelete { idx in idx.map { favs[$0] }.forEach { model.toggleFavorite($0) } }
                            }
                        }
                        if !model.recentChannels.isEmpty {
                            Section("Recent") {
                                ForEach(model.recentChannels) { g in
                                    Button { model.watch(g, from: model.recentChannels) } label: { ChannelRow(group: g) }
                                }
                            }
                        }
                    }
                    .listStyle(.insetGrouped)
                    .toolbar { if !favs.isEmpty { EditButton() } }
                }
            }
            .navigationTitle("Favorites")
        }
    }
}
