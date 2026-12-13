import Foundation
import UIKit

/// New versions of the iPhone app. Apple doesn't let a sideloaded app install itself, so updates go through
/// AltStore: the GitHub build keeps a small "source" file (altstore.json) up to date, AltStore reads it and
/// shows an Update button. This checks the same file so XtreamLive can say when a new version is out.
@MainActor
final class Updates: ObservableObject {
    static let shared = Updates()
    static let sourceURL = "https://raw.githubusercontent.com/majedaw/XtreamLive/main/altstore.json"

    /// Newer version on GitHub, e.g. "1.0.2 (build 7)"; nil = up to date or not checked.
    @Published private(set) var available: String?
    @Published private(set) var lastResult = ""
    /// Shown once per new version at start.
    @Published var showAlert = false

    private let d = UserDefaults.standard

    var current: String {
        let v = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "0"
        let b = Bundle.main.object(forInfoDictionaryKey: "CFBundleVersion") as? String ?? "0"
        return "\(v) (build \(b))"
    }

    func check(manual: Bool) async {
        if manual { lastResult = "Checking…" }
        // Cache-busting query: GitHub's raw files are cached for a few minutes.
        guard let url = URL(string: Self.sourceURL + "?t=\(Int(Date().timeIntervalSince1970))"),
              let resp = try? await XtreamAPI.session.data(from: url),
              let root = parseJSON(resp.0) as? [String: Any],
              let app = jarr(root, "apps").first(where: { jstr($0, "bundleIdentifier") == Bundle.main.bundleIdentifier }) ?? jarr(root, "apps").first
        else {
            if manual { lastResult = "Couldn't check for updates. Check the internet connection." }
            return
        }
        let latest = jarr(app, "versions").first
        let ver = jstr(latest, "version") ?? jstr(app, "version") ?? "0"
        let build = Int(jstr(latest, "buildVersion") ?? "0") ?? 0
        let myVer = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "0"
        let myBuild = Int(Bundle.main.object(forInfoDictionaryKey: "CFBundleVersion") as? String ?? "0") ?? 0

        let order = ver.compare(myVer, options: .numeric)
        let newer = order == .orderedDescending || (order == .orderedSame && build > myBuild)
        if newer {
            let label = "\(ver) (build \(build))"
            available = label
            lastResult = "Version \(label) is available."
            if !manual && d.string(forKey: "announcedUpdate") != label {
                d.set(label, forKey: "announcedUpdate")
                showAlert = true
            }
        } else {
            available = nil
            lastResult = "You have the newest version."
        }
    }

    /// Opens AltStore (My Apps shows the Update button).
    func openAltStore() {
        if let u = URL(string: "altstore://") { UIApplication.shared.open(u) }
    }
}
