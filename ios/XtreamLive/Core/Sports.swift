import Foundation

struct League: Hashable, Codable {
    let id: String, name: String, sport: String, espn: Bool, path: String, shortName: String, words: [String]
}

enum EventState: String, Codable { case scheduled, live, final, postponed }

struct Team: Hashable, Codable {
    let id: String, name: String, shortName: String, abbrev: String, logo: String?, score: String?
    var person = false

    func matchWords() -> [String] {
        var w = [name, shortName]
        if !person {
            let parts = name.split(separator: " ")
            if parts.count > 1, !shortName.isEmpty, name.lowercased().hasSuffix(shortName.lowercased()) {
                w.append(String(name.dropLast(shortName.count)).trimmingCharacters(in: .whitespaces))
            }
        }
        var seen = Set<String>()
        return w.filter { $0.count >= 3 && seen.insert($0.lowercased()).inserted }
    }
}

struct SportEvent: Hashable, Codable, Identifiable {
    let eventId: String, league: League, title: String, start: Date, state: EventState, statusText: String
    let home: Team?, away: Team?, broadcasts: [String], venue: String?
    var id: String { "\(league.id):\(eventId)" }
    var isMatch: Bool { home != nil && away != nil }
}

struct ChannelMatch: Identifiable {
    let channel: ChannelGroup, score: Int, reason: String
    var id: String { channel.key }
}

/// Sports Center, same sources and rules as the Windows and TV apps: ESPN's public JSON for the big leagues,
/// TheSportsDB (free tier) for fighting, motorsport, rugby, cricket, AFL.
/// Only public sports data is requested; nothing about you or your provider is ever sent.
enum Sports {
    private static func espn(_ id: String, _ name: String, _ sport: String, _ path: String, _ short: String, _ w: String...) -> League {
        League(id: id, name: name, sport: sport, espn: true, path: path, shortName: short, words: w)
    }
    private static func sdb(_ id: String, _ name: String, _ sport: String, _ lid: String, _ short: String, _ w: String...) -> League {
        League(id: id, name: name, sport: sport, espn: false, path: lid, shortName: short, words: w)
    }

    static let catalog: [League] = [
        espn("nfl", "NFL", "American football", "football/nfl", "NFL", "NFL"),
        espn("ncaaf", "College football", "American football", "football/college-football", "NCAAF", "NCAAF", "College Football"),
        espn("nba", "NBA", "Basketball", "basketball/nba", "NBA", "NBA"),
        espn("wnba", "WNBA", "Basketball", "basketball/wnba", "WNBA", "WNBA"),
        espn("ncaab", "College basketball", "Basketball", "basketball/mens-college-basketball", "NCAAB", "NCAAB", "NCAA", "College Basketball", "College Hoops"),
        espn("nhl", "NHL", "Hockey", "hockey/nhl", "NHL", "NHL"),
        espn("mlb", "MLB", "Baseball", "baseball/mlb", "MLB", "MLB"),
        espn("ncaasb", "Women's college softball", "Softball", "baseball/college-softball", "NCAA SB", "Softball", "College Softball", "NCAA", "SEC Network", "ACC Network", "Big Ten"),
        espn("atp", "Tennis - Men (ATP)", "Tennis", "tennis/atp", "ATP", "Tennis", "ATP"),
        espn("wta", "Tennis - Women (WTA)", "Tennis", "tennis/wta", "WTA", "Tennis", "WTA"),
        espn("eng.1", "Premier League", "Soccer", "soccer/eng.1", "EPL", "Premier League", "EPL"),
        espn("eng.2", "EFL Championship", "Soccer", "soccer/eng.2", "EFL", "EFL", "Championship"),
        espn("esp.1", "LaLiga", "Soccer", "soccer/esp.1", "LaLiga", "LaLiga", "La Liga"),
        espn("ita.1", "Serie A", "Soccer", "soccer/ita.1", "Serie A", "Serie A"),
        espn("ger.1", "Bundesliga", "Soccer", "soccer/ger.1", "BL", "Bundesliga"),
        espn("fra.1", "Ligue 1", "Soccer", "soccer/fra.1", "L1", "Ligue 1"),
        espn("ned.1", "Eredivisie", "Soccer", "soccer/ned.1", "ERE", "Eredivisie"),
        espn("por.1", "Primeira Liga", "Soccer", "soccer/por.1", "POR", "Liga Portugal", "Primeira"),
        espn("uefa.champions", "Champions League", "Soccer", "soccer/uefa.champions", "UCL", "Champions League", "UCL"),
        espn("uefa.europa", "Europa League", "Soccer", "soccer/uefa.europa", "UEL", "Europa League", "UEL"),
        espn("usa.1", "MLS", "Soccer", "soccer/usa.1", "MLS", "MLS"),
        espn("mex.1", "Liga MX", "Soccer", "soccer/mex.1", "LMX", "Liga MX"),
        espn("ksa.1", "Saudi Pro League", "Soccer", "soccer/ksa.1", "SPL", "Saudi", "Roshn"),
        espn("fifa.world", "FIFA World Cup", "Soccer", "soccer/fifa.world", "WC", "World Cup", "FIFA"),
        sdb("ufc", "UFC", "Fighting", "4443", "UFC", "UFC"),
        sdb("boxing", "Boxing", "Fighting", "4445", "Boxing", "Boxing", "DAZN", "PPV"),
        sdb("f1", "Formula 1", "Motorsport", "4370", "F1", "F1", "Formula 1", "Sky Sports F1"),
        sdb("motogp", "MotoGP", "Motorsport", "4407", "MotoGP", "MotoGP"),
        sdb("nascar", "NASCAR Cup", "Motorsport", "4393", "NASCAR", "NASCAR"),
        sdb("urc", "United Rugby Championship", "Rugby", "4446", "URC", "URC", "Rugby"),
        sdb("sixnations", "Six Nations", "Rugby", "4714", "6N", "Six Nations", "Rugby"),
        sdb("ipl", "Indian Premier League", "Cricket", "4460", "IPL", "IPL", "Cricket"),
        sdb("afl", "AFL", "Australian football", "4456", "AFL", "AFL"),
    ]
    static let defaultLeagues = ["nfl", "nba", "nhl", "eng.1", "uefa.champions"]

    // ------------------------------------------------------------------ loading

    private static func get(_ url: String) async throws -> (Data, Int) {
        let (data, resp) = try await XtreamAPI.session.data(from: URL(string: url)!)
        return (data, (resp as? HTTPURLResponse)?.statusCode ?? 200)
    }

    /// Live games and those starting within the next 24 hours, live first then by start time. Finished games are left out.
    /// A league that couldn't be fully loaded keeps its games from `previous`; if nothing could be loaded (offline), this throws.
    static func liveAndUpcoming(_ leagues: [League], previous: [SportEvent]) async throws -> [SportEvent] {
        let now = Date()
        let days = [now.addingTimeInterval(-86400), now, now.addingTimeInterval(86400)]
        let results = await withTaskGroup(of: ([SportEvent], Bool).self) { group in
            for lg in leagues {
                group.addTask {
                    var failed = 0
                    var fresh: [SportEvent] = []
                    for d in days {
                        do {
                            if lg.espn { fresh += try await Sports.fetchEspn(lg, d) }
                            else { fresh += try await Sports.sdb.fetch(lg, d) }
                        }
                        catch { failed += 1 }
                    }
                    let games = failed > 0 ? fresh + previous.filter { $0.league.id == lg.id } : fresh
                    return (games, failed == days.count)
                }
            }
            var all: [([SportEvent], Bool)] = []
            for await r in group { all.append(r) }
            return all
        }
        if !results.isEmpty && results.allSatisfy({ $0.1 }) { throw URLError(.notConnectedToInternet) }
        var seen = Set<String>()
        return results.flatMap { $0.0 }
            .filter { seen.insert($0.id).inserted }
            .filter { Sports.stillRelevant($0, now: now) }
            .sorted { a, b in
                let la = a.state == .live ? 0 : 1, lb = b.state == .live ? 0 : 1
                return la != lb ? la < lb : (a.start != b.start ? a.start < b.start : a.title < b.title)
            }
    }

    static func stillRelevant(_ e: SportEvent, now: Date = Date()) -> Bool {
        e.state == .live || (e.state == .scheduled && e.start >= now.addingTimeInterval(-3600) && e.start <= now.addingTimeInterval(86400))
    }

    private static func ymd(_ d: Date, _ pattern: String) -> String {
        let f = DateFormatter(); f.locale = Locale(identifier: "en_US_POSIX"); f.dateFormat = pattern
        return f.string(from: d)
    }

    private static let isoFormats = ["yyyy-MM-dd'T'HH:mm'Z'", "yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm:ssXXX", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss"]
    static func parseTime(_ s: String?) -> Date? {
        guard let s, !s.trimmingCharacters(in: .whitespaces).isEmpty else { return nil }
        for p in isoFormats {
            let f = DateFormatter(); f.locale = Locale(identifier: "en_US_POSIX"); f.timeZone = TimeZone(identifier: "UTC"); f.dateFormat = p
            if let d = f.date(from: s) { return d }
        }
        return nil
    }

    private static func broadcasts(_ c: [String: Any]) -> [String] {
        var out: [String] = []; var seen = Set<String>()
        for b in jarr(c, "broadcasts") {
            for n in (b["names"] as? [Any]) ?? [] {
                if let s = n as? String, !s.isEmpty, seen.insert(s.lowercased()).inserted { out.append(s) }
            }
        }
        return out
    }

    private static func espnStatus(_ e: [String: Any]) -> (EventState, String) {
        guard let type = jobj(jobj(e, "status"), "type") else { return (.scheduled, "") }
        let state = jstr(type, "state") ?? "pre"
        let name = jstr(type, "name") ?? ""
        let detail = jstr(type, "shortDetail") ?? jstr(type, "detail") ?? ""
        if name.contains("POSTPONED") || name.contains("CANCELED") || name.contains("SUSPENDED") { return (.postponed, jstr(type, "description") ?? "Postponed") }
        switch state { case "in": return (.live, detail); case "post": return (.final, detail); default: return (.scheduled, "") }
    }

    private static func espnTeam(_ c: [String: Any]) -> Team? {
        let score = jstr(c, "score")
        if let t = jobj(c, "team") {
            let name = jstr(t, "displayName") ?? jstr(t, "name") ?? ""
            return Team(id: jstr(t, "id") ?? name, name: name, shortName: jstr(t, "shortDisplayName") ?? name,
                        abbrev: jstr(t, "abbreviation") ?? "", logo: jstr(t, "logo"), score: score)
        }
        if let a = jobj(c, "athlete") {
            let name = jstr(a, "displayName") ?? ""
            return Team(id: jstr(a, "id") ?? name, name: name, shortName: jstr(a, "shortName") ?? name, abbrev: "", logo: nil, score: score)
        }
        return nil
    }

    private static func fetchEspn(_ lg: League, _ day: Date) async throws -> [SportEvent] {
        let (data, code) = try await get("https://site.api.espn.com/apis/site/v2/sports/\(lg.path)/scoreboard?dates=\(ymd(day, "yyyyMMdd"))&limit=300")
        guard code == 200, let root = parseJSON(data) as? [String: Any] else { throw URLError(.badServerResponse) }
        let events = jarr(root, "events")
        if lg.sport == "Tennis" { return parseTennis(lg, events) }
        return events.compactMap { e in
            guard let start = parseTime(jstr(e, "date")) else { return nil }
            let (state, text) = espnStatus(e)
            var home: Team?, away: Team?, bcs: [String] = [], venue: String?
            if let c = jarr(e, "competitions").first {
                let comps = jarr(c, "competitors")
                if comps.count == 2 && lg.sport != "Fighting" {
                    for t in comps { if let team = espnTeam(t) { if jstr(t, "homeAway") == "home" { home = team } else { away = team } } }
                }
                bcs = broadcasts(c)
                venue = jstr(jobj(c, "venue"), "fullName")
            }
            return SportEvent(eventId: jstr(e, "id") ?? "\(start.timeIntervalSince1970)", league: lg,
                              title: jstr(e, "name") ?? jstr(e, "shortName") ?? "Event", start: start, state: state,
                              statusText: text, home: home, away: away, broadcasts: bcs, venue: venue)
        }
    }

    private static func parseTennis(_ lg: League, _ events: [[String: Any]]) -> [SportEvent] {
        let tour = lg.id == "wta" ? "women's singles" : "men's singles"
        var list: [SportEvent] = []
        for e in events {
            let tournament = jstr(e, "name") ?? "Tennis"
            for gr in jarr(e, "groupings") where jstr(jobj(gr, "grouping"), "displayName")?.lowercased() == tour {
                for c in jarr(gr, "competitions") {
                    guard let start = parseTime(jstr(c, "date") ?? jstr(c, "startDate")) else { continue }
                    var home: Team?, away: Team?
                    for t in jarr(c, "competitors") {
                        if let p = tennisPlayer(t) { if jstr(t, "homeAway") == "home" { home = p } else { away = p } }
                    }
                    guard let h = home, let a = away else { continue }
                    let (state, text) = espnStatus(c)
                    let parts = [tournament, jstr(jobj(c, "round"), "displayName") ?? "", jstr(jobj(c, "venue"), "court") ?? ""].filter { !$0.isEmpty }
                    list.append(SportEvent(eventId: jstr(c, "id") ?? "\(start.timeIntervalSince1970)", league: lg, title: "\(a.name) vs \(h.name)",
                                           start: start, state: state, statusText: text, home: h, away: a,
                                           broadcasts: broadcasts(c), venue: parts.joined(separator: " · ")))
                }
            }
        }
        return list
    }

    private static func tennisPlayer(_ c: [String: Any]) -> Team? {
        guard let a = jobj(c, "athlete") else { return nil }
        let name = jstr(a, "displayName") ?? ""
        if name.isEmpty || name.lowercased() == "tbd" { return nil }
        let ls = jarr(c, "linescores")
        let score = ls.isEmpty ? nil : ls.map { x in (x["value"] as? NSNumber).map { String($0.intValue) } ?? "-" }.joined(separator: " ")
        var t = Team(id: jstr(c, "id") ?? name, name: name, shortName: String(name.split(separator: " ").last ?? Substring(name)),
                     abbrev: "", logo: jstr(jobj(a, "flag"), "href"), score: score)
        t.person = true
        return t
    }

    /// TheSportsDB free tier: at most 3 events a day per league and 30 requests a minute (shared with
    /// your other devices on the same internet line). Each league's day is kept for 5 minutes, and after a
    /// "too many requests" answer nothing is asked for 90 seconds; the last copy is used meanwhile.
    private static let sdb = SdbClient()

    actor SdbClient {
        private var cache: [String: (Date, [SportEvent])] = [:]
        private var last = Date.distantPast
        private var blockedUntil = Date.distantPast

        func fetch(_ lg: League, _ day: Date) async throws -> [SportEvent] {
            let key = "\(lg.id)|\(Sports.ymd(day, "yyyy-MM-dd"))"
            let cached = cache[key]
            if let c = cached, Date().timeIntervalSince(c.0) < 300 { return c.1 }
            do {
                let list = try await fetchNow(lg, day)
                cache[key] = (Date(), list)
                return list
            } catch {
                if let c = cached { return c.1 }
                throw error
            }
        }

        private func fetchNow(_ lg: League, _ day: Date) async throws -> [SportEvent] {
            if Date() < blockedUntil { throw URLError(.cannotLoadFromNetwork) }
            let wait = last.addingTimeInterval(2.2).timeIntervalSinceNow
            last = Date().addingTimeInterval(max(0, wait))   // reserve the slot before waiting (actor re-entrancy)
            if wait > 0 { try await Task.sleep(nanoseconds: UInt64(wait * 1e9)) }
            let (data, code) = try await Sports.get("https://www.thesportsdb.com/api/v1/json/123/eventsday.php?d=\(Sports.ymd(day, "yyyy-MM-dd"))&l=\(lg.path)")
            if code == 429 { blockedUntil = Date().addingTimeInterval(90); throw URLError(.cannotLoadFromNetwork) }
            guard code == 200 else { throw URLError(.badServerResponse) }
            let root = parseJSON(data) as? [String: Any]
            return jarr(root, "events").compactMap { e in
                guard let start = Sports.parseTime(jstr(e, "strTimestamp")) ?? Sports.parseTime("\(jstr(e, "dateEvent") ?? "") \(jstr(e, "strTime") ?? "00:00:00")")
                else { return nil }
                let hn = jstr(e, "strHomeTeam")?.trimmingCharacters(in: .whitespaces).nilIfEmpty
                let an = jstr(e, "strAwayTeam")?.trimmingCharacters(in: .whitespaces).nilIfEmpty
                let home = hn.map { Team(id: jstr(e, "idHomeTeam") ?? $0, name: $0, shortName: $0, abbrev: "", logo: jstr(e, "strHomeTeamBadge"), score: jstr(e, "intHomeScore")) }
                let away = an.map { Team(id: jstr(e, "idAwayTeam") ?? $0, name: $0, shortName: $0, abbrev: "", logo: jstr(e, "strAwayTeamBadge"), score: jstr(e, "intAwayScore")) }
                let (state, text) = Sports.sdbStatus(jstr(e, "strStatus"), start, home?.score != nil)
                let tv = (jstr(e, "strTVStation") ?? "").split(separator: ",").map { $0.trimmingCharacters(in: .whitespaces) }.filter { !$0.isEmpty }
                return SportEvent(eventId: jstr(e, "idEvent") ?? "\(start.timeIntervalSince1970)", league: lg,
                                  title: jstr(e, "strEvent") ?? "\(hn ?? "") vs \(an ?? "")", start: start, state: state,
                                  statusText: text, home: home, away: away, broadcasts: tv, venue: jstr(e, "strVenue"))
            }
        }
    }

    static func sdbStatus(_ status: String?, _ start: Date, _ hasScore: Bool) -> (EventState, String) {
        let s = (status ?? "").trimmingCharacters(in: .whitespaces)
        if ["FT", "AET", "PEN", "AOT", "Match Finished", "Finished", "FT_PEN", "AP"].contains(s) { return (.final, s.count <= 4 ? s : "Final") }
        if ["PST", "CANC", "ABD", "Postponed", "Cancelled"].contains(s) { return (.postponed, "Postponed") }
        if ["1H", "2H", "HT", "ET", "LIVE", "BT", "P", "INT"].contains(s) || s.hasPrefix("Q") || s.hasPrefix("OT") { return (.live, s) }
        if ["", "NS", "TBD"].contains(s) && start <= Date() {
            return start.addingTimeInterval(4 * 3600) < Date() ? (.final, hasScore ? "Final" : "Ended") : (.live, "Live")
        }
        return (.scheduled, "")
    }

    // ------------------------------------------------------------------ which channels show a game

    private static let nonWord = Rx("[^a-z0-9+]+")
    static func norm(_ s: String) -> String { " " + nonWord.replace(s.withoutDiacritics.lowercased()).trimmingCharacters(in: .whitespaces) + " " }

    /// Channel names cleaned up once per channel list (tens of thousands of channels: doing it per game is too slow).
    final class Index {
        let src: [ChannelGroup]
        let name: [String], clean: [String], replay: [Bool]
        let cat: [String: String]
        init(_ src: [ChannelGroup]) {
            self.src = src
            var n: [String] = [], c: [String] = [], r: [Bool] = [], cats: [String: String] = [:]
            n.reserveCapacity(src.count); c.reserveCapacity(src.count); r.reserveCapacity(src.count)
            for g in src {
                let cl = Sports.norm(g.cleanName)
                let nm = g.rawName == g.cleanName ? cl : Sports.norm(g.rawName + " " + g.cleanName)
                c.append(cl); n.append(nm)
                r.append(nm.contains(" replay ") || nm.contains(" highlights "))
                if cats[g.categoryId] == nil { cats[g.categoryId] = Sports.norm(g.categoryName) }
            }
            name = n; clean = c; replay = r; cat = cats
        }
    }

    private struct TeamWords {
        let words: [String], abbrev: String?, nick: [String]
        init(_ t: Team) {
            words = t.matchWords().map { Sports.norm($0) }.filter { !$0.trimmingCharacters(in: .whitespaces).isEmpty }
            let ab = (2...4).contains(t.abbrev.count) ? Sports.norm(t.abbrev) : ""
            abbrev = ab.trimmingCharacters(in: .whitespaces).isEmpty ? nil : ab
            let nk = t.shortName.count >= 3 && t.shortName.lowercased() != t.name.lowercased() ? [t.shortName, t.name] : [t.name]
            nick = nk.map { Sports.norm($0) }.filter { !$0.trimmingCharacters(in: .whitespaces).isEmpty }
        }
        func has(_ text: String) -> Bool { words.contains { text.contains($0) } || (abbrev.map { text.contains($0) && text.count < 60 } ?? false) }
        func hasNick(_ text: String) -> Bool { nick.contains { text.contains($0) } }
    }

    private static let vsRx = Rx("([\\p{L}'.-]{3,})\\s+(?:vs\\.?|v)\\s+([\\p{L}'.-]{3,})", ignoreCase: true)
    private static let vsTail = Rx("\\b(vs\\.?|v)\\b.*$", ignoreCase: true)

    /// Event channels naming both sides, the listed broadcasters, then the league's own channels.
    static func findChannels(_ ev: SportEvent, _ ix: Index) -> [ChannelMatch] {
        let channels = ix.src
        var results: [String: ChannelMatch] = [:]
        func add(_ g: ChannelGroup, _ score: Int, _ reason: String) {
            if let m = results[g.key], m.score >= score { return }
            results[g.key] = ChannelMatch(channel: g, score: score, reason: reason)
        }
        let bcs = ev.broadcasts.map { ($0, norm($0)) }.filter { $0.1.trimmingCharacters(in: .whitespaces).count >= 2 }
        let league = ev.league.words.map { norm($0) }.filter { !$0.trimmingCharacters(in: .whitespaces).isEmpty }
        let h = ev.home.map(TeamWords.init), a = ev.away.map(TeamWords.init)
        let vs = vsRx.groups(ev.title)
        let vs1 = vs.map { norm($0[1]) }, vs2 = vs.map { norm($0[2]) }
        let core = vsTail.replace(ev.title, with: "").trimmingCharacters(in: .whitespaces)
        let coreN = core.count >= 6 ? norm(core).trimmingCharacters(in: .whitespaces) : nil

        for i in channels.indices {
            let g = channels[i], name = ix.name[i], clean = ix.clean[i], replay = ix.replay[i]
            let catN = ix.cat[g.categoryId] ?? ""
            if let h, let a {
                if h.has(name) && a.has(name) {
                    if h.hasNick(name) || a.hasNick(name) { add(g, replay ? 70 : 100, "Event channel"); continue }
                    if league.contains(where: { name.contains($0) || catN.contains($0) }) { add(g, replay ? 60 : 85, "Event channel (by city)"); continue }
                }
            } else if !ev.title.isEmpty {
                if let coreN, name.contains(coreN) { add(g, 95, "Event channel"); continue }
                if let vs1, let vs2 {
                    let n1 = name.contains(vs1), n2 = name.contains(vs2)
                    if n1 && n2 { add(g, replay ? 70 : 100, "Event channel"); continue }
                    if (n1 || n2) && league.contains(where: { name.contains($0) }) { add(g, replay ? 65 : 90, "Event channel"); continue }
                }
            }
            for (label, b) in bcs {
                let bt = String(b.reversed().drop(while: { $0 == " " }).reversed())
                let digitAfter: Bool = {
                    guard clean.hasPrefix(bt), clean.count > bt.count else { return false }
                    return clean[clean.index(clean.startIndex, offsetBy: bt.count)].isNumber
                }()
                if clean.hasPrefix(b) || digitAfter { add(g, replay ? 30 : 60, "Broadcaster: \(label)"); break }
            }
            if !league.isEmpty && results[g.key] == nil {
                if league.contains(where: { clean.contains($0) }) { add(g, replay ? 10 : 25, "\(ev.league.shortName) channel") }
                else if league.contains(where: { catN.contains($0) }) { add(g, replay ? 5 : 15, "\(ev.league.shortName) category") }
            }
        }
        return results.values.sorted { $0.score != $1.score ? $0.score > $1.score : $0.channel.cleanName.lowercased() < $1.channel.cleanName.lowercased() }
            .prefix(60).map { $0 }
    }
}
