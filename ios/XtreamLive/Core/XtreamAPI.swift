import Foundation

struct XtreamError: LocalizedError {
    let message: String
    var isAccountProblem = false
    var errorDescription: String? { message }
}

struct Account {
    let status: String
    let expires: Date?
    let maxConnections: Int
    let activeConnections: Int
    let allowedFormats: [String]
    var isActive: Bool { status.caseInsensitiveCompare("Active") == .orderedSame }
}

struct Category: Hashable { let id: String; let name: String }

struct LiveStream: Hashable, Codable {
    let id: String
    let name: String
    let categoryId: String
    let icon: String?
    let epgChannelId: String?
    let num: Int
}

struct EpgItem: Hashable {
    let title: String
    let description: String?
    let start: Date
    let end: Date
}

/// Talks to an Xtream Codes panel. Only the LIVE endpoints are used; movies and series are never requested.
/// The stream itself is opened by the player; everything here is the small API, never the stream connection.
final class XtreamAPI {
    let baseUrl: String
    let username: String
    private let password: String

    static let session: URLSession = {
        let c = URLSessionConfiguration.default
        c.timeoutIntervalForRequest = 45
        c.httpAdditionalHeaders = ["User-Agent": "XtreamLive-iOS/1.0"]
        c.urlCache = nil
        return URLSession(configuration: c)
    }()

    init(server: String, username: String, password: String) throws {
        baseUrl = try XtreamAPI.normalizeServer(server)
        self.username = username.trimmingCharacters(in: .whitespaces)
        self.password = password
    }

    /// Accepts "host:port", "http://host:port/" or a pasted player_api / get.php link.
    static func normalizeServer(_ server: String) throws -> String {
        var s = server.trimmingCharacters(in: .whitespacesAndNewlines)
        if s.isEmpty { throw XtreamError(message: "Enter your server address.") }
        if !s.contains("://") { s = "http://" + s }
        guard let u = URLComponents(string: s), let host = u.host, !host.isEmpty,
              u.scheme == "http" || u.scheme == "https" else {
            throw XtreamError(message: "That server address doesn't look right. Example: http://example.com:8080")
        }
        return "\(u.scheme!)://\(host)" + (u.port.map { ":\($0)" } ?? "")
    }

    private static func enc(_ s: String) -> String {
        var allowed = CharacterSet.alphanumerics; allowed.insert(charactersIn: "-._~")
        return s.addingPercentEncoding(withAllowedCharacters: allowed) ?? s
    }

    private func apiUrl(_ action: String? = nil) -> URL {
        URL(string: "\(baseUrl)/player_api.php?username=\(Self.enc(username))&password=\(Self.enc(password))"
            + (action.map { "&action=\($0)" } ?? ""))!
    }

    /// Stream link for a live channel; ext is "m3u8" (what the iPhone's player can open) or "ts".
    func streamUrl(_ streamId: String, _ ext: String) -> URL {
        URL(string: "\(baseUrl)/live/\(Self.enc(username))/\(Self.enc(password))/\(streamId).\(ext)")!
    }

    private func get(_ url: URL) async throws -> Data {
        do {
            let (data, resp) = try await Self.session.data(from: url)
            let code = (resp as? HTTPURLResponse)?.statusCode ?? 200
            if code == 401 || code == 403 { throw XtreamError(message: "The server refused the login. Check your username and password.", isAccountProblem: true) }
            if !(200...299).contains(code) { throw XtreamError(message: "The server answered with an error (\(code)).") }
            return data
        } catch let e as XtreamError { throw e }
        catch let e as URLError where e.code == .timedOut { throw XtreamError(message: "The server took too long to answer. Try again.") }
        catch is CancellationError { throw CancellationError() }
        catch { throw XtreamError(message: "Can't reach the server. Check the address and your internet connection.") }
    }

    func login() async throws -> Account {
        let data = try await get(apiUrl())
        guard let root = parseJSON(data) as? [String: Any] else {
            throw XtreamError(message: "The server's reply wasn't understood. Is this an Xtream Codes server?")
        }
        guard let ui = jobj(root, "user_info"), jstr(ui, "auth") == "1" else {
            throw XtreamError(message: "Wrong username or password.", isAccountProblem: true)
        }
        let formats = (ui["allowed_output_formats"] as? [Any])?.compactMap { ($0 as? String)?.lowercased() } ?? []
        let exp = jstr(ui, "exp_date").flatMap { Double($0) }.flatMap { $0 > 0 ? Date(timeIntervalSince1970: $0) : nil }
        let acc = Account(status: jstr(ui, "status") ?? "", expires: exp,
                          maxConnections: jstr(ui, "max_connections").flatMap { Int($0) } ?? 1,
                          activeConnections: jstr(ui, "active_cons").flatMap { Int($0) } ?? 0,
                          allowedFormats: formats)
        if !acc.isActive {
            let msg: String
            switch acc.status.lowercased() {
            case "expired": msg = "Your subscription has expired."
            case "banned": msg = "This account has been banned by the provider."
            case "disabled": msg = "This account is disabled by the provider."
            default: msg = "Your account status is \"\(acc.status)\"."
            }
            throw XtreamError(message: msg, isAccountProblem: true)
        }
        return acc
    }

    func categoriesData() async throws -> Data { try await get(apiUrl("get_live_categories")) }
    func streamsData() async throws -> Data { try await get(apiUrl("get_live_streams")) }

    func shortEpg(_ streamId: String, limit: Int = 3) async -> [EpgItem] {
        let url = URL(string: apiUrl("get_short_epg").absoluteString + "&stream_id=\(Self.enc(streamId))&limit=\(limit)")!
        guard let data = try? await get(url), let root = parseJSON(data) as? [String: Any] else { return [] }
        return jarr(root, "epg_listings").compactMap { e in
            guard let s = jstr(e, "start_timestamp").flatMap(Double.init), let t = jstr(e, "stop_timestamp").flatMap(Double.init), t > s,
                  let title = Self.decode(jstr(e, "title"))?.trimmingCharacters(in: .whitespacesAndNewlines), !title.isEmpty else { return nil }
            return EpgItem(title: title, description: Self.decode(jstr(e, "description")),
                           start: Date(timeIntervalSince1970: s), end: Date(timeIntervalSince1970: t))
        }.sorted { $0.start < $1.start }
    }

    /// Speed test: round trip of a small request to the panel, in ms (best of 3). The stream is never touched.
    func ping() async -> Double? {
        var best = Double.greatestFiniteMagnitude
        for _ in 0..<3 {
            let t0 = Date()
            guard (try? await Self.session.data(from: apiUrl())) != nil else { return nil }
            best = min(best, Date().timeIntervalSince(t0) * 1000)
        }
        return best
    }

    /// Downloads the channel list once: (bytes, seconds).
    func measureDownload() async -> (Int, Double)? {
        let t0 = Date()
        guard let r = try? await Self.session.data(from: apiUrl("get_live_streams")) else { return nil }
        return (r.0.count, max(0.001, Date().timeIntervalSince(t0)))
    }

    private static func decode(_ s: String?) -> String? {
        guard let s, !s.isEmpty else { return s }
        if s.count % 4 == 0, Rx("^[A-Za-z0-9+/]+={0,2}$").matches(s),
           let d = Data(base64Encoded: s), let t = String(data: d, encoding: .utf8) { return t }
        return s
    }
}

enum Parse {
    static func categories(_ data: Data) -> [Category] {
        ((parseJSON(data) as? [Any]) ?? []).compactMap { o in
            guard let o = o as? [String: Any], let id = jstr(o, "category_id") else { return nil }
            return Category(id: id, name: (jstr(o, "category_name") ?? "").trimmingCharacters(in: .whitespaces))
        }
    }

    static func streams(_ data: Data) -> [LiveStream] {
        ((parseJSON(data) as? [Any]) ?? []).compactMap { o in
            guard let o = o as? [String: Any] else { return nil }
            if let t = jstr(o, "stream_type"), t != "live", t != "created_live" { return nil }
            guard let id = jstr(o, "stream_id"), !id.isEmpty else { return nil }
            func opt(_ k: String) -> String? { jstr(o, k)?.trimmingCharacters(in: .whitespaces).nilIfEmpty }
            return LiveStream(id: id, name: (jstr(o, "name") ?? "").trimmingCharacters(in: .whitespaces),
                              categoryId: jstr(o, "category_id") ?? "", icon: opt("stream_icon"),
                              epgChannelId: opt("epg_channel_id"), num: jstr(o, "num").flatMap { Int($0) } ?? 0)
        }
    }
}

extension String {
    var nilIfEmpty: String? { isEmpty ? nil : self }
}
