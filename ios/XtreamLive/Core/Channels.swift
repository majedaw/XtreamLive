import Foundation

/// One quality version of a channel (e.g. "ESPN FHD").
struct Variant: Hashable {
    let stream: LiveStream
    let label: String
    let score: Int
}

/// A channel as shown in the list. All quality versions of the same channel (SD/HD/FHD/4K/HEVC…)
/// are merged into one entry; the player starts with the best one and falls back by itself.
final class ChannelGroup: Identifiable, Hashable {
    let key: String
    let rawName: String
    let cleanName: String
    let categoryId: String
    let categoryName: String
    let country: String
    var variants: [Variant]          // best first
    let initials: String
    let searchText: String

    var id: String { key }
    var icon: String? { variants.lazy.compactMap { $0.stream.icon }.first }
    var bestLabel: String { variants.first?.label ?? "" }

    init(key: String, rawName: String, cleanName: String, categoryId: String, categoryName: String, country: String,
         variants: [Variant], initials: String, searchText: String) {
        self.key = key; self.rawName = rawName; self.cleanName = cleanName; self.categoryId = categoryId
        self.categoryName = categoryName; self.country = country; self.variants = variants
        self.initials = initials; self.searchText = searchText
    }

    static func == (a: ChannelGroup, b: ChannelGroup) -> Bool { a.key == b.key }
    func hash(into h: inout Hasher) { h.combine(key) }
}

/// Same rules as the Windows app (ChannelGrouper.cs) and the TV app.
enum ChannelGrouper {
    private static func tok(_ inner: String) -> Rx { Rx("(?<![\\p{L}\\p{N}])(?:\(inner))(?![\\p{L}\\p{N}])", ignoreCase: true) }

    private static let qualityTokens: [(Rx, String, Int)] = [
        (tok("8K|4320P"), "8K", 500),
        (tok("4K|UHD|2160P|ᵁᴴᴰ|⁴ᴷ"), "4K", 400),
        (tok("FHD|FULL\\s*HD|1080[PI]?|ᶠᴴᴰ"), "FHD", 300),
        (tok("HD|720P|ᴴᴰ|HQ"), "HD", 200),
        (tok("SD|576[PI]?|480P|ˢᴰ|LQ"), "SD", 100),
    ]
    private static let bonuses: [(Rx, Int)] = [
        (tok("HEVC|H\\.?265|X265"), 10),
        (tok("50\\s*FPS|60\\s*FPS|50P|60P"), 20),
        (tok("RAW|ᴿᴬᵂ"), 5),
    ]
    private static let noise = Rx("\\((?:backup|bk|alt|multi|mux)\\)|\\[(?:backup|bk|alt|multi)\\]|\\b(?:backup|BK)\\b|[◉●★☆✪•]", ignoreCase: true)
    private static let spaces = Rx("\\s{2,}")
    private static let decorations = Rx("[#◉●○★☆✪•▎┃│|*~=_]+|[\\u2580-\\u259F\\u25A0-\\u25FF\\u2600-\\u27BF]+|\\p{So}+|"
                                        + "[\\u02B0-\\u02FF\\u1D00-\\u1DBF\\u2070-\\u209F\\uA700-\\uA71F]+|\\uFE0F")
    private static let trimSet = " -|:_.()[]"

    static func group(_ streams: [LiveStream], _ categories: [Category]) -> [ChannelGroup] {
        var catNames: [String: String] = [:], catCountry: [String: String] = [:]
        for c in categories { catNames[c.id] = c.name; catCountry[c.id] = CountryDetector.detect(c.name) }

        var order: [String] = []
        var buckets: [String: (name: String, cat: String, v: [Variant])] = [:]
        for s in streams {
            let (base0, label, score) = analyze(s.name)
            let base = base0.isEmpty ? s.name : base0
            let key = s.categoryId + "|" + normalizeKey(base)
            if buckets[key] == nil { buckets[key] = (base, s.categoryId, []); order.append(key) }
            buckets[key]!.v.append(Variant(stream: s, label: label, score: score))
        }

        let groups: [ChannelGroup] = order.map { key in
            let b = buckets[key]!
            let cc = catCountry[b.cat] ?? ""
            return ChannelGroup(
                key: key, rawName: b.name, cleanName: clean(b.name), categoryId: b.cat,
                categoryName: catNames[b.cat] ?? "",
                country: cc.isEmpty ? CountryDetector.detect(b.name) : cc,
                variants: b.v.sorted { $0.score > $1.score },
                initials: initials(b.name),
                searchText: (b.name + " " + b.v.map { $0.stream.name }.joined(separator: " ")).withoutDiacritics.lowercased())
        }
        addCrossCategoryVersions(groups)
        return groups
    }

    /// The same channel listed in several categories: each copy gets the others as extra versions,
    /// so automatic quality can fall back to them.
    private static func addCrossCategoryVersions(_ groups: [ChannelGroup]) {
        var sets: [String: [ChannelGroup]] = [:]
        for g in groups where !g.country.isEmpty { sets[g.country + "|" + normalizeKey(g.rawName), default: []].append(g) }
        for set in sets.values where set.count > 1 {
            var seen = Set<String>(); var all: [Variant] = []
            for v in set.flatMap({ $0.variants }) where seen.insert(v.stream.id).inserted { all.append(v) }
            for g in set {
                let own = Set(g.variants.map { $0.stream.id })
                g.variants = (g.variants + all.filter { !own.contains($0.stream.id) }).sorted { $0.score > $1.score }
            }
        }
    }

    static func analyze(_ name: String) -> (String, String, Int) {
        var n = name, label = "", score = 0
        for (re, lbl, sc) in qualityTokens where re.matches(n) {
            if sc > score { score = sc; label = lbl }
            n = re.replace(n)
        }
        if score == 0 { score = 150 }   // unknown quality: between SD and HD
        for (re, bonus) in bonuses where re.matches(n) { score += bonus; n = re.replace(n) }
        n = noise.replace(n)
        n = spaces.replace(n).trimmingChars(trimSet)
        return (n, label, score)
    }

    /// "US: FOX SPORTS 1" -> "FOX SPORTS 1", "##### FOX 7 #####" -> "FOX 7".
    static func clean(_ name: String) -> String {
        var n = CountryDetector.stripPrefix(name)
        n = decorations.replace(n)
        n = CountryDetector.stripPrefix(n.trimmingCharacters(in: .whitespaces))
        n = spaces.replace(n).trimmingChars(" -–:.,/\\")
        return n.count >= 2 ? n : name
    }

    static func normalizeKey(_ s: String) -> String {
        String(s.withoutDiacritics.lowercased().unicodeScalars.filter { CharacterSet.alphanumerics.contains($0) }.map(Character.init))
    }

    private static let initialsPrefix = Rx("^\\s*[|\\[]?[A-Za-z]{2,3}[|\\]:]\\s*")
    private static func initials(_ name: String) -> String {
        let c = initialsPrefix.replaceFirst(name)
        let parts = c.split(whereSeparator: { ch in " -_|:".contains(ch) })
        let r = parts.filter { part in
            guard let f = part.first else { return false }
            return f.isLetter || f.isNumber
        }.prefix(3).map { part in String(part.first!).uppercased() }.joined()
        return r.isEmpty ? "TV" : r
    }
}

/// Country / language tags in front of names: "US| NEWS", "|UK| SKY", "FR: TF1", "[DE] ARD", "AR - MBC".
enum CountryDetector {
    private static let prefix = Rx("^[\\s|\\[(▎┃│]*([A-Za-z]{2,12}(?:-[A-Za-z]{2,4})?)\\s*[|\\]):\\-–▎┃│]")
    private static let notCountries: Set<String> = ["HD", "FHD", "UHD", "SD", "RAW", "VIP", "PPV", "NEW", "ALL", "TOP", "THE", "TV", "HEVC", "LIVE", "VOD", "EPG"]
    private static let words: [String: String] = [
        "ARABIC": "AR", "ARAB": "AR", "FRANCE": "FR", "FRENCH": "FR", "ITALY": "IT", "ITALIA": "IT",
        "GERMANY": "DE", "GERMAN": "DE", "SPAIN": "ES", "ESPANA": "ES", "PORTUGAL": "PT", "ENGLISH": "EN",
        "CANADA": "CA", "USA": "US", "TURKEY": "TR", "TURKISH": "TR", "INDIA": "IN", "LATINO": "LAT",
        "LATIN": "LAT", "AFRICA": "AFR", "POLAND": "PL", "GREECE": "GR", "BRAZIL": "BR", "MEXICO": "MX",
        "NETHERLANDS": "NL", "DUTCH": "NL", "SWEDEN": "SE", "RUSSIA": "RU", "KURDISH": "KU", "PERSIAN": "IR",
    ]
    static let names: [String: String] = [
        "US": "United States", "UK": "United Kingdom", "GB": "United Kingdom", "CA": "Canada", "AU": "Australia",
        "NZ": "New Zealand", "IE": "Ireland", "EN": "English", "FR": "France", "IT": "Italy", "DE": "Germany",
        "ES": "Spain", "PT": "Portugal", "NL": "Netherlands", "BE": "Belgium", "CH": "Switzerland", "AT": "Austria",
        "PL": "Poland", "SE": "Sweden", "NO": "Norway", "DK": "Denmark", "FI": "Finland", "GR": "Greece",
        "TR": "Turkey", "RU": "Russia", "UA": "Ukraine", "RO": "Romania", "BG": "Bulgaria", "HU": "Hungary",
        "CZ": "Czechia", "SK": "Slovakia", "HR": "Croatia", "RS": "Serbia", "BA": "Bosnia", "AL": "Albania",
        "MK": "North Macedonia", "SI": "Slovenia", "EX-YU": "Ex-Yugoslavia", "AR": "Arabic", "MA": "Morocco",
        "DZ": "Algeria", "TN": "Tunisia", "EG": "Egypt", "SA": "Saudi Arabia", "KSA": "Saudi Arabia",
        "AE": "UAE", "UAE": "UAE", "QA": "Qatar", "KW": "Kuwait", "LB": "Lebanon", "IQ": "Iraq", "SY": "Syria",
        "JO": "Jordan", "IR": "Iran", "KU": "Kurdish", "AF": "Afghanistan", "PK": "Pakistan", "IN": "India",
        "BD": "Bangladesh", "LK": "Sri Lanka", "CN": "China", "HK": "Hong Kong", "TW": "Taiwan", "JP": "Japan",
        "KR": "Korea", "PH": "Philippines", "TH": "Thailand", "VN": "Vietnam", "MY": "Malaysia", "ID": "Indonesia",
        "MX": "Mexico", "BR": "Brazil", "LAT": "Latin America", "LATAM": "Latin America", "AFR": "Africa",
        "NG": "Nigeria", "ZA": "South Africa", "KE": "Kenya", "CAR": "Caribbean", "IL": "Israel", "SO": "Somalia",
        "ET": "Ethiopia", "AM": "Armenia", "AZ": "Azerbaijan", "GE": "Georgia", "KZ": "Kazakhstan",
        "LA": "Latin America", "YP": "YuppTV (South Asian)", "BAN": "Bangla", "PB": "Punjabi", "TM": "Tamil",
        "TE": "Telugu", "ML": "Malayalam", "KN": "Kannada", "MR": "Marathi", "GU": "Gujarati", "UR": "Urdu",
        "HI": "Hindi", "PUN": "Punjabi", "TAM": "Tamil", "TEL": "Telugu", "EXYU": "Ex-Yugoslavia",
    ]

    static func detect(_ name: String?) -> String {
        guard let name, !name.trimmingCharacters(in: .whitespaces).isEmpty, let g = prefix.groups(name) else { return "" }
        let tag = g[1].uppercased()
        if let w = words[tag] { return w }
        if notCountries.contains(tag) { return "" }
        if tag.count > 3 && !tag.contains("-") && names[tag] == nil { return "" }
        return tag
    }

    static func stripPrefix(_ name: String) -> String {
        if detect(name).isEmpty { return name }
        let s = prefix.replaceFirst(name).trimmingCharacters(in: .whitespaces)
        return s.isEmpty ? name : s
    }

    static func label(_ code: String) -> String {
        if code.isEmpty { return "No country tag" }
        if let n = names[code] { return "\(code) · \(n)" }
        if code.contains("-"), let base = code.split(separator: "-").first, let n = names[String(base)] {
            return "\(code) · \(n)" + (code.split(separator: "-").last?.hasPrefix("PREM") == true ? " (premium)" : "")
        }
        return code
    }
}
