import SwiftUI

struct SettingsTab: View {
    @EnvironmentObject var model: AppModel
    @State private var showCountries = false
    @State private var fill = Store.shared.pictureFill
    @State private var speed: String?
    @State private var testing = false
    @State private var confirmSignOut = false
    @ObservedObject private var updates = Updates.shared

    var body: some View {
        NavigationStack {
            Form {
                Section("Channels") {
                    Button("Countries…") { showCountries = true }
                    Button {
                        Task { await model.refreshLists(force: true) }
                    } label: { HStack { Text("Reload channel list"); Spacer(); if model.loading { ProgressView() } } }
                    Toggle("Fill the screen (crop edges)", isOn: $fill)
                        .onChange(of: fill) { v in Store.shared.pictureFill = v }
                }
                Section {
                    Button {
                        Task { await runSpeedTest() }
                    } label: { HStack { Text("Speed test"); Spacer(); if testing { ProgressView() } } }
                    .disabled(testing)
                    if let speed { Text(speed).font(.footnote).foregroundStyle(.secondary) }
                } footer: { Text("Uses your server's API only; it never touches a channel you're watching.") }

                Section("Account") {
                    if let a = model.account {
                        LabeledContent("Status", value: a.status)
                        LabeledContent("Expires", value: a.expires.map { $0.formatted(date: .abbreviated, time: .omitted) } ?? "Never")
                        LabeledContent("Connections", value: "\(a.activeConnections) of \(a.maxConnections) in use")
                        if !a.allowedFormats.isEmpty && !a.allowedFormats.contains("m3u8") {
                            Text("Your provider doesn't list HLS (m3u8) for this account. The iPhone's player needs it, so some channels may not play.")
                                .font(.footnote).foregroundStyle(Theme.live)
                        }
                    } else {
                        Text("Loading…").foregroundStyle(.secondary)
                    }
                    LabeledContent("Server", value: URL(string: Store.shared.server)?.host ?? Store.shared.server)
                    LabeledContent("Username", value: Store.shared.username)
                    Button("Sign out", role: .destructive) { confirmSignOut = true }
                }
                Section {
                    LabeledContent("Version", value: updates.current)
                    Button("Check for updates") { Task { await updates.check(manual: true) } }
                    if updates.available != nil {
                        Button("Update in AltStore") { updates.openAltStore() }
                    }
                    if !updates.lastResult.isEmpty {
                        Text(updates.lastResult).font(.footnote).foregroundStyle(.secondary)
                    }
                } footer: {
                    Text("Live channels from your own Xtream Codes account. Best quality is picked automatically, one connection at a time.")
                }
            }
            .navigationTitle("Settings")
            .sheet(isPresented: $showCountries) { CountriesView(firstTime: false).environmentObject(model) }
            .confirmationDialog("Sign out of this account?", isPresented: $confirmSignOut, titleVisibility: .visible) {
                Button("Sign out", role: .destructive) { model.signOut() }
            }
        }
    }

    private func runSpeedTest() async {
        guard let api = model.api else { return }
        testing = true; speed = nil
        defer { testing = false }
        guard let ping = await api.ping(), let dl = await api.measureDownload() else {
            speed = "Couldn't reach the server."; return
        }
        let mbps = Double(dl.0) * 8 / dl.1 / 1_000_000
        let verdict = mbps >= 25 ? "Good for 4K" : mbps >= 10 ? "Good for Full HD" : mbps >= 5 ? "OK for HD" : "Slow: channels may buffer"
        speed = String(format: "Response %.0f ms · download %.1f Mbit/s · %@", ping, mbps, verdict)
    }
}

/// Which countries' channels to show (from the tags in front of channel and category names).
struct CountriesView: View {
    @EnvironmentObject var model: AppModel
    @Environment(\.dismiss) private var dismiss
    let firstTime: Bool
    @State private var chosen: Set<String> = Store.shared.countries ?? []

    var body: some View {
        NavigationStack {
            List {
                Section {
                    Text(firstTime ? "Pick the countries you watch, so the lists only show those channels. You can change this later in Settings."
                                   : "Nothing picked = show every country.")
                        .font(.footnote).foregroundStyle(.secondary)
                }
                ForEach(model.allCountries(), id: \.0) { item in
                    Button {
                        if chosen.contains(item.0) { chosen.remove(item.0) } else { chosen.insert(item.0) }
                    } label: {
                        HStack {
                            Text(CountryDetector.label(item.0)).foregroundStyle(.primary)
                            Spacer()
                            Text("\(item.1)").foregroundStyle(.secondary).monospacedDigit()
                            if chosen.contains(item.0) { Image(systemName: "checkmark").foregroundStyle(Theme.accent) }
                        }
                    }
                }
            }
            .navigationTitle("Countries")
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button(firstTime ? "Show all" : "Cancel") {
                        if firstTime { model.setCountries([]) }
                        dismiss()
                    }
                }
                ToolbarItem(placement: .confirmationAction) {
                    Button("Done") { model.setCountries(chosen); dismiss() }
                }
            }
            .interactiveDismissDisabled(firstTime)
        }
    }
}
