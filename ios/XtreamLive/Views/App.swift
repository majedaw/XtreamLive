import SwiftUI
import AVFoundation

@main
struct XtreamLiveApp: App {
    @StateObject private var model = AppModel()

    init() {
        // Sound plays with the silent switch on, and picture-in-picture / background audio work.
        try? AVAudioSession.sharedInstance().setCategory(.playback, mode: .moviePlayback)
        URLCache.shared = URLCache(memoryCapacity: 32 << 20, diskCapacity: 200 << 20)   // channel logos
    }

    var body: some Scene {
        WindowGroup {
            RootView()
                .environmentObject(model)
                .preferredColorScheme(.dark)
                .tint(Theme.accent)
        }
    }
}

enum Theme {
    static let accent = Color(red: 0.31, green: 0.55, blue: 1.0)
    static let navy = Color(red: 0.055, green: 0.10, blue: 0.18)
    static let live = Color(red: 1.0, green: 0.35, blue: 0.35)
}

struct RootView: View {
    @EnvironmentObject var model: AppModel
    @ObservedObject private var updates = Updates.shared

    var body: some View {
        Group {
            if model.loggedIn { MainTabs() } else { LoginView() }
        }
        .task { await model.start() }
        .task { await updates.check(manual: false) }
        .alert("New version available", isPresented: $updates.showAlert) {
            Button("Open AltStore") { updates.openAltStore() }
            Button("Later", role: .cancel) {}
        } message: {
            Text("XtreamLive \(updates.available ?? "") is out. In AltStore, go to My Apps and tap Update. Your login and favorites stay.")
        }
        .fullScreenCover(item: $model.watching) { _ in PlayerScreen().environmentObject(model) }
        .sheet(isPresented: $model.askCountries) { CountriesView(firstTime: true).environmentObject(model) }
    }
}

struct MainTabs: View {
    var body: some View {
        TabView {
            ChannelsTab().tabItem { Label("Channels", systemImage: "tv") }
            FavoritesTab().tabItem { Label("Favorites", systemImage: "star.fill") }
            SportsTab().tabItem { Label("Sports", systemImage: "trophy.fill") }
            SettingsTab().tabItem { Label("Settings", systemImage: "gearshape.fill") }
        }
    }
}

struct LoginView: View {
    @EnvironmentObject var model: AppModel
    @State private var server = Store.shared.server
    @State private var username = Store.shared.username
    @State private var password = ""
    @State private var busy = false
    @State private var error: String?

    var body: some View {
        NavigationStack {
            Form {
                Section {
                    TextField("Server (http://example.com:8080)", text: $server)
                        .keyboardType(.URL).textInputAutocapitalization(.never).autocorrectionDisabled()
                    TextField("Username", text: $username)
                        .textInputAutocapitalization(.never).autocorrectionDisabled()
                    SecureField("Password", text: $password)
                } footer: {
                    Text("Use the details from your IPTV provider. Your password is kept in the iPhone's Keychain and sent only to your own server.")
                }
                if let error { Section { Text(error).foregroundStyle(Theme.live) } }
                Section {
                    Button {
                        Task {
                            busy = true; error = nil
                            do { try await model.signIn(server: server, username: username, password: password) }
                            catch { self.error = error.localizedDescription }
                            busy = false
                        }
                    } label: {
                        HStack { Spacer(); if busy { ProgressView() } else { Text("Sign in").bold() }; Spacer() }
                    }
                    .disabled(busy || server.isEmpty || username.isEmpty || password.isEmpty)
                }
            }
            .navigationTitle("XtreamLive")
        }
    }
}
