import Foundation
import Security

/// Everything the app remembers on the iPhone: login (password in the iOS Keychain), favorites,
/// chosen countries, recent channels, which version of each channel works.
/// Nothing is ever sent anywhere except to your own IPTV server.
final class Store {
    static let shared = Store()
    private let d = UserDefaults.standard
    private let dayMs: Int64 = 24 * 3600 * 1000

    var server: String { get { d.string(forKey: "server") ?? "" } set { d.set(newValue, forKey: "server") } }
    var username: String { get { d.string(forKey: "username") ?? "" } set { d.set(newValue, forKey: "username") } }
    var password: String? { get { Keychain.read("password") } set { Keychain.write("password", newValue) } }

    var hasLogin: Bool { !server.isEmpty && !username.isEmpty && password != nil }

    func signOut() {
        password = nil
        for k in ["lastChannel", "working", "bad", "format"] { d.removeObject(forKey: k) }
        try? FileManager.default.removeItem(at: cacheURL("cats"))
        try? FileManager.default.removeItem(at: cacheURL("streams"))
    }

    /// Country tags to show. Empty = all countries. nil = never chosen yet.
    var countries: Set<String>? {
        get { (d.array(forKey: "countries") as? [String]).map(Set.init) }
        set { if let v = newValue { d.set(Array(v), forKey: "countries") } else { d.removeObject(forKey: "countries") } }
    }

    /// Favorites in your own order.
    var favorites: [String] { get { d.stringArray(forKey: "favorites") ?? [] } set { d.set(newValue, forKey: "favorites") } }

    func toggleFavorite(_ key: String) {
        if favorites.contains(key) { favorites.removeAll { $0 == key } } else { favorites.append(key) }
    }

    /// Channels you watched, newest first (max 20).
    var recent: [String] { get { d.stringArray(forKey: "recent") ?? [] } set { d.set(Array(newValue.prefix(20)), forKey: "recent") } }
    func addRecent(_ key: String) { recent = [key] + recent.filter { $0 != key } }

    var sportsLeagues: [String] {
        get { d.stringArray(forKey: "sportsLeagues") ?? Sports.defaultLeagues }
        set { d.set(newValue, forKey: "sportsLeagues") }
    }

    var lastChannel: String? { get { d.string(forKey: "lastChannel") } set { d.set(newValue, forKey: "lastChannel") } }

    /// Picture size: 0 = Fit, 1 = Fill (crop edges).
    var pictureFill: Bool { get { d.bool(forKey: "pictureFill") } set { d.set(newValue, forKey: "pictureFill") } }

    // ---- which version of a channel works (so the next start is instant), and broken streams to skip

    private func dict(_ key: String) -> [String: Any] { d.dictionary(forKey: key) ?? [:] }

    func working(_ groupKey: String) -> String? {
        guard let o = dict("working")[groupKey] as? [String: Any], let t = o["t"] as? Int64,
              nowMs() - t < 3 * dayMs else { return nil }
        return o["id"] as? String
    }

    func setWorking(_ groupKey: String, _ streamId: String) {
        var all = dict("working")
        all[groupKey] = ["id": streamId, "t": nowMs()] as [String: Any]
        if all.count > 400 {
            let oldest = all.sorted { (($0.value as? [String: Any])?["t"] as? Int64 ?? 0) < (($1.value as? [String: Any])?["t"] as? Int64 ?? 0) }
            for (k, _) in oldest.prefix(all.count - 400) { all.removeValue(forKey: k) }
        }
        d.set(all, forKey: "working")
    }

    func forgetWorking(_ groupKey: String) { var all = dict("working"); all.removeValue(forKey: groupKey); d.set(all, forKey: "working") }

    func isBad(_ streamId: String) -> Bool {
        guard let t = dict("bad")[streamId] as? Int64 else { return false }
        return nowMs() - t < 3 * dayMs
    }

    func markBad(_ streamId: String) {
        let now = nowMs()
        var all = dict("bad").filter { now - (($0.value as? Int64) ?? 0) < 3 * dayMs }
        all[streamId] = now
        d.set(all, forKey: "bad")
    }

    // ---- channel list cache: the list shows instantly at start, then refreshes in the background

    private func cacheURL(_ name: String) -> URL {
        let dir = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        return dir.appendingPathComponent("\(name).json")
    }

    func saveCache(cats: Data, streams: Data) {
        try? cats.write(to: cacheURL("cats"), options: .atomic)
        try? streams.write(to: cacheURL("streams"), options: .atomic)
        d.set(Date(), forKey: "cacheTime")
    }

    func loadCache() -> (Data, Data)? {
        guard let c = try? Data(contentsOf: cacheURL("cats")), let s = try? Data(contentsOf: cacheURL("streams")) else { return nil }
        return (c, s)
    }

    var cacheAge: TimeInterval { Date().timeIntervalSince(d.object(forKey: "cacheTime") as? Date ?? .distantPast) }

    // ---- Sports Center games, kept so reopening shows them at once while they refresh

    func saveSports(_ data: Data) { try? data.write(to: cacheURL("sports-games"), options: .atomic) }
    func loadSports() -> Data? { try? Data(contentsOf: cacheURL("sports-games")) }
}

/// The password lives in the iOS Keychain, readable only by this app on this iPhone.
enum Keychain {
    private static let service = "com.xtreamlive.ios"

    static func read(_ account: String) -> String? {
        let q: [String: Any] = [kSecClass as String: kSecClassGenericPassword, kSecAttrService as String: service,
                                kSecAttrAccount as String: account, kSecReturnData as String: true,
                                kSecMatchLimit as String: kSecMatchLimitOne]
        var out: AnyObject?
        guard SecItemCopyMatching(q as CFDictionary, &out) == errSecSuccess, let data = out as? Data else { return nil }
        return String(data: data, encoding: .utf8)
    }

    static func write(_ account: String, _ value: String?) {
        let q: [String: Any] = [kSecClass as String: kSecClassGenericPassword, kSecAttrService as String: service,
                                kSecAttrAccount as String: account]
        SecItemDelete(q as CFDictionary)
        guard let value else { return }
        var add = q
        add[kSecValueData as String] = Data(value.utf8)
        add[kSecAttrAccessible as String] = kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly
        SecItemAdd(add as CFDictionary, nil)
    }
}
