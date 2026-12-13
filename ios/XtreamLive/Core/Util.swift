import Foundation

/// Small wrapper over NSRegularExpression (ICU syntax, same patterns as the TV and Windows apps).
struct Rx {
    let re: NSRegularExpression

    init(_ pattern: String, ignoreCase: Bool = false) {
        // Patterns are fixed in code; a bad one is a programming error.
        re = try! NSRegularExpression(pattern: pattern, options: ignoreCase ? [.caseInsensitive] : [])
    }

    private func full(_ s: String) -> NSRange { NSRange(s.startIndex..<s.endIndex, in: s) }

    func matches(_ s: String) -> Bool { re.firstMatch(in: s, range: full(s)) != nil }

    func replace(_ s: String, with t: String = " ") -> String {
        re.stringByReplacingMatches(in: s, range: full(s), withTemplate: NSRegularExpression.escapedTemplate(for: t))
    }

    func replaceFirst(_ s: String, with t: String = "") -> String {
        guard let m = re.firstMatch(in: s, range: full(s)), let r = Range(m.range, in: s) else { return s }
        return s.replacingCharacters(in: r, with: t)
    }

    /// Capture groups of the first match (index 0 = whole match); nil if no match.
    func groups(_ s: String) -> [String]? {
        guard let m = re.firstMatch(in: s, range: full(s)) else { return nil }
        return (0..<m.numberOfRanges).map { i in
            Range(m.range(at: i), in: s).map { String(s[$0]) } ?? ""
        }
    }
}

extension String {
    var withoutDiacritics: String { folding(options: [.diacriticInsensitive], locale: nil) }

    func trimmingChars(_ chars: String) -> String { trimmingCharacters(in: CharacterSet(charactersIn: chars)) }
}

/// Panels send numbers as strings or ints and booleans as true/1: read any of them as text.
func jstr(_ o: [String: Any]?, _ key: String) -> String? {
    guard let v = o?[key], !(v is NSNull) else { return nil }
    if let s = v as? String { return s }
    if let n = v as? NSNumber {
        if CFGetTypeID(n) == CFBooleanGetTypeID() { return n.boolValue ? "1" : "0" }
        let d = n.doubleValue
        return d.rounded() == d && abs(d) < 1e15 ? String(Int64(d)) : n.stringValue
    }
    return nil
}

func jobj(_ o: [String: Any]?, _ key: String) -> [String: Any]? { o?[key] as? [String: Any] }
func jarr(_ o: [String: Any]?, _ key: String) -> [[String: Any]] { (o?[key] as? [Any])?.compactMap { $0 as? [String: Any] } ?? [] }

func parseJSON(_ data: Data) -> Any? { try? JSONSerialization.jsonObject(with: data, options: [.fragmentsAllowed]) }

let nowMs: () -> Int64 = { Int64(Date().timeIntervalSince1970 * 1000) }
