using System.Text.RegularExpressions;

namespace XtreamLive.Services;

/// <summary>
/// Finds the country / language tag providers put in front of names,
/// e.g. "US| NEWS", "|UK| SKY", "FR: TF1", "[DE] ARD", "AR - MBC", "ARABIC | ...".
/// </summary>
public static class CountryDetector
{
    public const string None = "";   // no tag found

    // tag, then a separator ( | : - [ ] ( ) ▎ ┃ │ )
    private static readonly Regex Prefix = new(
        @"^[\s\|\[\(▎┃│]*([A-Za-z]{2,12}(?:-[A-Za-z]{2,4})?)\s*[\|\]\):\-–▎┃│]",
        RegexOptions.Compiled);

    // Things that look like a tag but aren't a country/language.
    private static readonly HashSet<string> NotCountries = new(StringComparer.OrdinalIgnoreCase)
    {
        "HD", "FHD", "UHD", "SD", "RAW", "VIP", "PPV", "NEW", "ALL", "TOP", "THE", "TV", "HEVC", "LIVE", "VOD", "EPG",
    };

    // Long words some providers use instead of codes.
    private static readonly Dictionary<string, string> Words = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ARABIC"] = "AR", ["ARAB"] = "AR", ["FRANCE"] = "FR", ["FRENCH"] = "FR", ["ITALY"] = "IT", ["ITALIA"] = "IT",
        ["GERMANY"] = "DE", ["GERMAN"] = "DE", ["SPAIN"] = "ES", ["ESPANA"] = "ES", ["PORTUGAL"] = "PT", ["ENGLISH"] = "EN",
        ["CANADA"] = "CA", ["USA"] = "US", ["TURKEY"] = "TR", ["TURKISH"] = "TR", ["INDIA"] = "IN", ["LATINO"] = "LAT",
        ["LATIN"] = "LAT", ["AFRICA"] = "AFR", ["POLAND"] = "PL", ["GREECE"] = "GR", ["BRAZIL"] = "BR", ["MEXICO"] = "MX",
        ["NETHERLANDS"] = "NL", ["DUTCH"] = "NL", ["SWEDEN"] = "SE", ["RUSSIA"] = "RU", ["KURDISH"] = "KU", ["PERSIAN"] = "IR",
    };

    private static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["US"] = "United States", ["UK"] = "United Kingdom", ["GB"] = "United Kingdom", ["CA"] = "Canada", ["AU"] = "Australia",
        ["NZ"] = "New Zealand", ["IE"] = "Ireland", ["EN"] = "English", ["FR"] = "France", ["IT"] = "Italy", ["DE"] = "Germany",
        ["ES"] = "Spain", ["PT"] = "Portugal", ["NL"] = "Netherlands", ["BE"] = "Belgium", ["CH"] = "Switzerland", ["AT"] = "Austria",
        ["PL"] = "Poland", ["SE"] = "Sweden", ["NO"] = "Norway", ["DK"] = "Denmark", ["FI"] = "Finland", ["GR"] = "Greece",
        ["TR"] = "Turkey", ["RU"] = "Russia", ["UA"] = "Ukraine", ["RO"] = "Romania", ["BG"] = "Bulgaria", ["HU"] = "Hungary",
        ["CZ"] = "Czechia", ["SK"] = "Slovakia", ["HR"] = "Croatia", ["RS"] = "Serbia", ["BA"] = "Bosnia", ["AL"] = "Albania",
        ["MK"] = "North Macedonia", ["SI"] = "Slovenia", ["EX-YU"] = "Ex-Yugoslavia", ["AR"] = "Arabic", ["MA"] = "Morocco",
        ["DZ"] = "Algeria", ["TN"] = "Tunisia", ["EG"] = "Egypt", ["SA"] = "Saudi Arabia", ["KSA"] = "Saudi Arabia",
        ["AE"] = "UAE", ["UAE"] = "UAE", ["QA"] = "Qatar", ["KW"] = "Kuwait", ["LB"] = "Lebanon", ["IQ"] = "Iraq", ["SY"] = "Syria",
        ["JO"] = "Jordan", ["IR"] = "Iran", ["KU"] = "Kurdish", ["AF"] = "Afghanistan", ["PK"] = "Pakistan", ["IN"] = "India",
        ["BD"] = "Bangladesh", ["LK"] = "Sri Lanka", ["CN"] = "China", ["HK"] = "Hong Kong", ["TW"] = "Taiwan", ["JP"] = "Japan",
        ["KR"] = "Korea", ["PH"] = "Philippines", ["TH"] = "Thailand", ["VN"] = "Vietnam", ["MY"] = "Malaysia", ["ID"] = "Indonesia",
        ["MX"] = "Mexico", ["BR"] = "Brazil", ["LAT"] = "Latin America", ["LATAM"] = "Latin America", ["AFR"] = "Africa",
        ["NG"] = "Nigeria", ["ZA"] = "South Africa", ["KE"] = "Kenya", ["CAR"] = "Caribbean", ["IL"] = "Israel", ["SO"] = "Somalia",
        ["ET"] = "Ethiopia", ["AM"] = "Armenia", ["AZ"] = "Azerbaijan", ["GE"] = "Georgia", ["KZ"] = "Kazakhstan",
        // Provider-specific tags
        ["LA"] = "Latin America", ["YP"] = "YuppTV (South Asian)", ["BAN"] = "Bangla", ["PB"] = "Punjabi", ["TM"] = "Tamil",
        ["TE"] = "Telugu", ["ML"] = "Malayalam", ["KN"] = "Kannada", ["MR"] = "Marathi", ["GU"] = "Gujarati", ["UR"] = "Urdu",
        ["HI"] = "Hindi", ["PUN"] = "Punjabi", ["TAM"] = "Tamil", ["TEL"] = "Telugu", ["EXYU"] = "Ex-Yugoslavia",
    };

    // Same code means something else at some providers; checked before Names when the
    // provider's own names make it clear (e.g. "CR| HAITI" is Caribbean, not Costa Rica).
    private static readonly Dictionary<string, (string Hint, string Name)> ContextNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["CR"] = ("HAITI|CARIBBEAN|JAMAICA|TRINIDAD|BARBADOS", "Caribbean"),
    };

    /// <summary>Returns the country/language code at the start of a name, or "" if none.</summary>
    public static string Detect(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return None;
        var m = Prefix.Match(name);
        if (!m.Success) return None;

        var tag = m.Groups[1].Value.ToUpperInvariant();
        if (Words.TryGetValue(tag, out var mapped)) return mapped;
        if (NotCountries.Contains(tag)) return None;
        if (tag.Length > 3 && !tag.Contains('-') && !Names.ContainsKey(tag)) return None; // long word, not a known tag
        return tag;
    }

    /// <summary>Removes a recognized country/language prefix ("US: ", "|UK| ") from a name.</summary>
    public static string StripPrefix(string name)
    {
        if (Detect(name) == None) return name;
        var stripped = Prefix.Replace(name, "", 1).Trim();
        return stripped.Length > 0 ? stripped : name;
    }

    /// <param name="examples">A few category/channel names carrying this tag, used to explain unknown tags.</param>
    public static string Label(string code, IEnumerable<string>? examples = null)
    {
        if (code == None) return "No country tag";
        var sample = examples?.ToList() ?? new List<string>();

        if (ContextNames.TryGetValue(code, out var ctx) &&
            sample.Any(s => Regex.IsMatch(s, ctx.Hint, RegexOptions.IgnoreCase)))
            return $"{code}  ·  {ctx.Name}";

        if (Names.TryGetValue(code, out var n)) return $"{code}  ·  {n}";

        // "IN-PREM" -> India (premium), "PB-PREM" -> Punjabi (premium)
        var dash = code.IndexOf('-');
        if (dash > 0)
        {
            var head = code[..dash];
            var tail = code[(dash + 1)..];
            if (Names.TryGetValue(head, out var hn))
                return $"{code}  ·  {hn}" + (tail.StartsWith("PREM", StringComparison.OrdinalIgnoreCase) ? " (premium)" : $" ({tail})");
        }

        // Unknown tag: show an example so the user can tell what it is.
        var example = sample.FirstOrDefault();
        if (example is null) return code;
        example = Prefix.Replace(example, "").Trim();
        if (example.Length > 22) example = example[..22] + "…";
        return $"{code}  ·  e.g. {example}";
    }
}
