using System.Text;
using System.Text.RegularExpressions;
using XtreamLive.Models;

namespace XtreamLive.Services;

/// <summary>One quality version of a channel (e.g. "ESPN FHD").</summary>
public sealed class ChannelVariant
{
    public required LiveStream Stream { get; init; }
    public required string QualityLabel { get; init; }   // "4K", "FHD", "HD", "SD" or ""
    public required int Score { get; init; }             // higher = better
}

/// <summary>
/// A channel as shown in the list. All quality versions of the same channel
/// (SD/HD/FHD/4K/HEVC...) inside one category are merged into one entry.
/// </summary>
public sealed partial class ChannelGroup : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
{
    /// <summary>True while this channel is the one on screen (shows the LIVE tag in lists).</summary>
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    private bool _isPlaying;

    /// <summary>In the user's favorites (shows a star).</summary>
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    private bool _isFavorite;

    /// <summary>Position in the list currently shown (for typing a channel number).</summary>
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    private int _number;

    /// <summary>Show cleaned names ("FOX SPORTS 1") instead of the provider's ("US: FOX SPORTS 1 ᴴᴰ").</summary>
    public static bool UseCleanNames { get; set; } = true;

    public required string Key { get; init; }
    /// <summary>Name with quality tags removed, otherwise as the provider wrote it.</summary>
    public required string RawName { get; init; }
    /// <summary>Name without country prefix and decorations.</summary>
    public required string CleanName { get; init; }
    public string DisplayName => UseCleanNames ? CleanName : RawName;
    public void RefreshName() => OnPropertyChanged(nameof(DisplayName));
    public required string CategoryId { get; init; }
    public required string CategoryName { get; init; }
    /// <summary>Country/language tag (from the category name, else the channel name). "" = none.</summary>
    public string Country { get; set; } = "";
    public required List<ChannelVariant> Variants { get; init; }  // best first
    public string? Icon => Variants.Select(v => v.Stream.Icon).FirstOrDefault(i => i is not null);
    public string Initials { get; init; } = "";
    public string BestLabel => Variants[0].QualityLabel;
    public string VersionsText => Variants.Count > 1 ? $"{Variants.Count} versions" : "";
    public string SearchText { get; init; } = "";
}

public static class ChannelGrouper
{
    // Quality tokens we strip from names to find the "base" channel name.
    private static readonly (Regex Re, string Label, int Score)[] QualityTokens =
    {
        (Tok(@"8K|4320P"), "8K", 500),
        (Tok(@"4K|UHD|2160P|ᵁᴴᴰ|⁴ᴷ"), "4K", 400),
        (Tok(@"FHD|FULL\s*HD|1080[PI]?|ᶠᴴᴰ"), "FHD", 300),
        (Tok(@"HD|720P|ᴴᴰ|HQ"), "HD", 200),
        (Tok(@"SD|576[PI]?|480P|ˢᴰ|LQ"), "SD", 100),
    };

    private static readonly (Regex Re, int Bonus)[] Bonuses =
    {
        (Tok(@"HEVC|H\.?265|X265"), 10),
        (Tok(@"50\s*FPS|60\s*FPS|50P|60P"), 20),
        (Tok(@"RAW|ᴿᴬᵂ|ᴿᴬᵂ"), 5),
    };

    // Noise removed for the base name only (doesn't affect score).
    private static readonly Regex Noise = new(
        @"\((?:backup|bk|alt|multi|mux)\)|\[(?:backup|bk|alt|multi)\]|\b(?:backup|BK)\b|[◉●★☆✪•]",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex Spaces = new(@"\s{2,}", RegexOptions.Compiled);

    private static Regex Tok(string inner) =>
        new($@"(?<![\p{{L}}\p{{N}}])(?:{inner})(?![\p{{L}}\p{{N}}])", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static List<ChannelGroup> Group(IEnumerable<LiveStream> streams, IReadOnlyDictionary<string, string> categoryNames)
    {
        var buckets = new Dictionary<string, (string Name, string Cat, List<ChannelVariant> V, int Order)>(StringComparer.Ordinal);
        int order = 0;

        foreach (var s in streams)
        {
            var (baseName, label, score) = Analyze(s.Name);
            if (baseName.Length == 0) baseName = s.Name;
            var key = s.CategoryId + "|" + NormalizeKey(baseName);

            if (!buckets.TryGetValue(key, out var b))
            {
                b = (baseName, s.CategoryId, new List<ChannelVariant>(), order++);
                buckets[key] = b;
            }
            b.V.Add(new ChannelVariant { Stream = s, QualityLabel = label, Score = score });
        }

        var catCountry = categoryNames.ToDictionary(kv => kv.Key, kv => CountryDetector.Detect(kv.Value));

        var groups = buckets
            .OrderBy(kv => kv.Value.Order)
            .Select(kv =>
            {
                var (name, cat, variants, _) = kv.Value;
                variants.Sort((a, b) => b.Score.CompareTo(a.Score));
                var catName = categoryNames.TryGetValue(cat, out var cn) ? cn : "";
                return new ChannelGroup
                {
                    Key = kv.Key,
                    RawName = name,
                    CleanName = Clean(name),
                    CategoryId = cat,
                    CategoryName = catName,
                    Variants = variants,
                    Initials = MakeInitials(name),
                    SearchText = RemoveDiacritics(name + " " + string.Join(" ", variants.Select(v => v.Stream.Name))).ToLowerInvariant(),
                    // Country tag: from the category name ("US| SPORT"), else the channel name ("UK: SKY ONE").
                    Country = catCountry.TryGetValue(cat, out var cc) && cc.Length > 0 ? cc : CountryDetector.Detect(name),
                };
            })
            .ToList();

        AddCrossCategoryVersions(groups);
        return groups;
    }

    /// <summary>
    /// Providers often list the same channel in several categories (e.g. "US: FOX SPORTS 1" in both
    /// "US| FOX" and "US| SPORT"), and sometimes only ONE of those copies is a good stream.
    /// Each group gets the other copies as extra versions, so auto-quality can fall back to them.
    /// Only merged when the country tag matches, so e.g. Arabic and French "BEIN SPORTS 1" stay separate.
    /// </summary>
    private static void AddCrossCategoryVersions(List<ChannelGroup> groups)
    {
        foreach (var set in groups.Where(g => g.Country.Length > 0)
                                  .GroupBy(g => g.Country + "|" + NormalizeKey(g.RawName))
                                  .Where(s => s.Count() > 1))
        {
            var all = set.SelectMany(g => g.Variants)
                         .GroupBy(v => v.Stream.Id).Select(x => x.First())
                         .ToList();
            foreach (var g in set)
            {
                var own = g.Variants.Select(v => v.Stream.Id).ToHashSet();
                // Stable sort: on equal quality, this category's own copy is tried first.
                var merged = g.Variants.Concat(all.Where(v => !own.Contains(v.Stream.Id)))
                                       .OrderByDescending(v => v.Score)
                                       .ToList();
                g.Variants.Clear();
                g.Variants.AddRange(merged);
            }
        }
    }

    /// <summary>Returns base name (quality tokens removed), best quality label and score.</summary>
    public static (string BaseName, string Label, int Score) Analyze(string name)
    {
        var n = name;
        string label = "";
        int score = 0;

        foreach (var (re, lbl, sc) in QualityTokens)
        {
            if (re.IsMatch(n))
            {
                if (sc > score) { score = sc; label = lbl; }
                n = re.Replace(n, " ");
            }
        }
        if (score == 0) score = 150; // unknown quality: rank between SD and HD

        foreach (var (re, bonus) in Bonuses)
        {
            if (re.IsMatch(n)) { score += bonus; n = re.Replace(n, " "); }
        }

        n = Noise.Replace(n, " ");
        n = Spaces.Replace(n, " ").Trim(' ', '-', '|', ':', '_', '.', '(', ')', '[', ']');
        return (n, label, score);
    }

    // Decorations providers put in names: symbols, emoji/flags, superscript letters.
    private static readonly Regex Decorations = new(
        @"[#◉●○★☆✪•▎┃│|*~=_▀-▟■-◿☀-➿]+|\p{Cs}+|[ʰ-˿ᴀ-ᶿ⁰-₟꜀-ꜟ]+|️",
        RegexOptions.Compiled);

    /// <summary>"US: FOX SPORTS 1" → "FOX SPORTS 1", "##### FOX 7 #####" → "FOX 7". Falls back to the original.</summary>
    public static string Clean(string name)
    {
        var n = CountryDetector.StripPrefix(name);
        n = Decorations.Replace(n, " ");
        n = CountryDetector.StripPrefix(n.Trim()); // prefix hidden behind decorations
        n = Spaces.Replace(n, " ").Trim(' ', '-', '–', ':', '.', ',', '/', '\\');
        return n.Length >= 2 ? n : name;
    }

    private static string NormalizeKey(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var ch in RemoveDiacritics(s).ToLowerInvariant())
            if (char.IsLetterOrDigit(ch)) sb.Append(ch);
        return sb.ToString();
    }

    private static string MakeInitials(string name)
    {
        // Drop a leading "US:" / "|AR|" style country prefix for the logo placeholder.
        var clean = Regex.Replace(name, @"^\s*[\|\[]?[A-Za-z]{2,3}[\|\]:]\s*", "");
        var words = clean.Split(new[] { ' ', '-', '_', '|', ':' }, StringSplitOptions.RemoveEmptyEntries);
        var letters = words.Where(w => char.IsLetterOrDigit(w[0])).Take(3).Select(w => char.ToUpperInvariant(w[0]));
        var result = new string(letters.ToArray());
        return result.Length > 0 ? result : "TV";
    }

    private static string RemoveDiacritics(string s)
    {
        var normalized = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(normalized.Length);
        foreach (var c in normalized)
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark)
                sb.Append(c);
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }
}
