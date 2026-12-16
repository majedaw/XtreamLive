package com.xtreamlive.tv

import java.text.Normalizer

/** One quality version of a channel (e.g. "ESPN FHD"). */
class Variant(val stream: LiveStream, val label: String, val score: Int)

/**
 * A channel as shown in the list. All quality versions of the same channel (SD/HD/FHD/4K/HEVC…)
 * are merged into one entry; the player always starts with the best one and falls back by itself.
 */
class ChannelGroup(
    val key: String,
    val rawName: String,
    val cleanName: String,
    val categoryId: String,
    val categoryName: String,
    val country: String,
    val variants: MutableList<Variant>,   // best first
    val initials: String,
    val searchText: String,
) {
    val icon: String? get() = variants.firstNotNullOfOrNull { it.stream.icon }
    val bestLabel: String get() = variants.firstOrNull()?.label ?: ""
    var isFavorite = false
}

/** Same rules as the Windows app (ChannelGrouper.cs). */
object ChannelGrouper {
    private fun tok(inner: String) = Regex(
        "(?<![\\p{L}\\p{N}])(?:$inner)(?![\\p{L}\\p{N}])",
        setOf(RegexOption.IGNORE_CASE)
    )

    private val qualityTokens = listOf(
        Triple(tok("8K|4320P"), "8K", 500),
        Triple(tok("4K|UHD|2160P|ᵁᴴᴰ|⁴ᴷ"), "4K", 400),
        Triple(tok("FHD|FULL\\s*HD|1080[PI]?|ᶠᴴᴰ"), "FHD", 300),
        Triple(tok("HD|720P|ᴴᴰ|HQ"), "HD", 200),
        Triple(tok("SD|576[PI]?|480P|ˢᴰ|LQ"), "SD", 100),
    )
    private val bonuses = listOf(
        tok("HEVC|H\\.?265|X265") to 10,
        tok("50\\s*FPS|60\\s*FPS|50P|60P") to 20,
        tok("RAW|ᴿᴬᵂ") to 5,
    )
    private val noise = Regex(
        "\\((?:backup|bk|alt|multi|mux)\\)|\\[(?:backup|bk|alt|multi)\\]|\\b(?:backup|BK)\\b|[◉●★☆✪•]",
        RegexOption.IGNORE_CASE
    )
    private val spaces = Regex("\\s{2,}")
    private val decorations = Regex(
        "[#◉●○★☆✪•▎┃│|*~=_]+|[\\u2580-\\u259F\\u25A0-\\u25FF\\u2600-\\u27BF]+|\\p{So}+|" +
            "[\\u02B0-\\u02FF\\u1D00-\\u1DBF\\u2070-\\u209F\\uA700-\\uA71F]+|\\uFE0F"
    )
    private const val TRIM = " -|:_.()[]"

    fun group(streams: List<LiveStream>, categories: List<Category>): List<ChannelGroup> {
        val catNames = categories.associate { it.id to it.name }
        val catCountry = categories.associate { it.id to CountryDetector.detect(it.name) }

        data class Bucket(val name: String, val cat: String, val v: MutableList<Variant>)
        val buckets = LinkedHashMap<String, Bucket>()
        for (s in streams) {
            val (base0, label, score) = analyze(s.name)
            val base = base0.ifEmpty { s.name }
            val key = s.categoryId + "|" + normalizeKey(base)
            buckets.getOrPut(key) { Bucket(base, s.categoryId, ArrayList()) }.v += Variant(s, label, score)
        }

        val groups = buckets.map { (key, b) ->
            b.v.sortByDescending { it.score }
            val cc = catCountry[b.cat].orEmpty()
            ChannelGroup(
                key = key,
                rawName = b.name,
                cleanName = clean(b.name),
                categoryId = b.cat,
                categoryName = catNames[b.cat].orEmpty(),
                country = cc.ifEmpty { CountryDetector.detect(b.name) },
                variants = b.v,
                initials = initials(b.name),
                searchText = removeDiacritics(b.name + " " + b.v.joinToString(" ") { it.stream.name }).lowercase(),
            )
        }
        addCrossCategoryVersions(groups)
        return groups
    }

    /**
     * The same channel listed in several categories ("US: FOX SPORTS 1" in "US| FOX" and "US| SPORT"):
     * each copy gets the others as extra versions, so automatic quality can fall back to them.
     */
    private fun addCrossCategoryVersions(groups: List<ChannelGroup>) {
        groups.filter { it.country.isNotEmpty() }
            .groupBy { it.country + "|" + normalizeKey(it.rawName) }
            .values.filter { it.size > 1 }
            .forEach { set ->
                val all = set.flatMap { it.variants }.distinctBy { it.stream.id }
                for (g in set) {
                    val own = g.variants.map { it.stream.id }.toHashSet()
                    val merged = (g.variants + all.filter { it.stream.id !in own }).sortedByDescending { it.score }
                    g.variants.clear()
                    g.variants.addAll(merged)
                }
            }
    }

    fun analyze(name: String): Triple<String, String, Int> {
        var n = name
        var label = ""
        var score = 0
        for ((re, lbl, sc) in qualityTokens) {
            if (re.containsMatchIn(n)) {
                if (sc > score) { score = sc; label = lbl }
                n = re.replace(n, " ")
            }
        }
        if (score == 0) score = 150 // unknown quality: between SD and HD
        for ((re, bonus) in bonuses) {
            if (re.containsMatchIn(n)) { score += bonus; n = re.replace(n, " ") }
        }
        n = noise.replace(n, " ")
        n = spaces.replace(n, " ").trim { it in TRIM }
        return Triple(n, label, score)
    }

    /** "US: FOX SPORTS 1" -> "FOX SPORTS 1", "##### FOX 7 #####" -> "FOX 7". */
    fun clean(name: String): String {
        var n = CountryDetector.stripPrefix(name)
        n = decorations.replace(n, " ")
        n = CountryDetector.stripPrefix(n.trim())
        n = spaces.replace(n, " ").trim { it in " -–:.,/\\" }
        return if (n.length >= 2) n else name
    }

    private fun normalizeKey(s: String): String =
        removeDiacritics(s).lowercase().filter { it.isLetterOrDigit() }

    private fun initials(name: String): String {
        val c = name.replace(Regex("^\\s*[|\\[]?[A-Za-z]{2,3}[|\\]:]\\s*"), "")
        val r = c.split(' ', '-', '_', '|', ':').filter { it.isNotEmpty() && it[0].isLetterOrDigit() }
            .take(3).map { it[0].uppercaseChar() }.joinToString("")
        return r.ifEmpty { "TV" }
    }

    fun removeDiacritics(s: String): String =
        Normalizer.normalize(s, Normalizer.Form.NFD).replace(Regex("\\p{Mn}+"), "")
}

/** Country / language tags in front of names: "US| NEWS", "|UK| SKY", "FR: TF1", "[DE] ARD", "AR - MBC". */
object CountryDetector {
    private val prefix = Regex("^[\\s|\\[(▎┃│]*([A-Za-z]{2,12}(?:-[A-Za-z]{2,4})?)\\s*[|\\]):\\-–▎┃│]")

    private val notCountries = setOf(
        "HD", "FHD", "UHD", "SD", "RAW", "VIP", "PPV", "NEW", "ALL", "TOP", "THE", "TV", "HEVC", "LIVE", "VOD", "EPG"
    )
    private val words = mapOf(
        "ARABIC" to "AR", "ARAB" to "AR", "FRANCE" to "FR", "FRENCH" to "FR", "ITALY" to "IT", "ITALIA" to "IT",
        "GERMANY" to "DE", "GERMAN" to "DE", "SPAIN" to "ES", "ESPANA" to "ES", "PORTUGAL" to "PT", "ENGLISH" to "EN",
        "CANADA" to "CA", "USA" to "US", "TURKEY" to "TR", "TURKISH" to "TR", "INDIA" to "IN", "LATINO" to "LAT",
        "LATIN" to "LAT", "AFRICA" to "AFR", "POLAND" to "PL", "GREECE" to "GR", "BRAZIL" to "BR", "MEXICO" to "MX",
        "NETHERLANDS" to "NL", "DUTCH" to "NL", "SWEDEN" to "SE", "RUSSIA" to "RU", "KURDISH" to "KU", "PERSIAN" to "IR",
    )
    val names = mapOf(
        "US" to "United States", "UK" to "United Kingdom", "GB" to "United Kingdom", "CA" to "Canada", "AU" to "Australia",
        "NZ" to "New Zealand", "IE" to "Ireland", "EN" to "English", "FR" to "France", "IT" to "Italy", "DE" to "Germany",
        "ES" to "Spain", "PT" to "Portugal", "NL" to "Netherlands", "BE" to "Belgium", "CH" to "Switzerland", "AT" to "Austria",
        "PL" to "Poland", "SE" to "Sweden", "NO" to "Norway", "DK" to "Denmark", "FI" to "Finland", "GR" to "Greece",
        "TR" to "Turkey", "RU" to "Russia", "UA" to "Ukraine", "RO" to "Romania", "BG" to "Bulgaria", "HU" to "Hungary",
        "CZ" to "Czechia", "SK" to "Slovakia", "HR" to "Croatia", "RS" to "Serbia", "BA" to "Bosnia", "AL" to "Albania",
        "MK" to "North Macedonia", "SI" to "Slovenia", "EX-YU" to "Ex-Yugoslavia", "AR" to "Arabic", "MA" to "Morocco",
        "DZ" to "Algeria", "TN" to "Tunisia", "EG" to "Egypt", "SA" to "Saudi Arabia", "KSA" to "Saudi Arabia",
        "AE" to "UAE", "UAE" to "UAE", "QA" to "Qatar", "KW" to "Kuwait", "LB" to "Lebanon", "IQ" to "Iraq", "SY" to "Syria",
        "JO" to "Jordan", "IR" to "Iran", "KU" to "Kurdish", "AF" to "Afghanistan", "PK" to "Pakistan", "IN" to "India",
        "BD" to "Bangladesh", "LK" to "Sri Lanka", "CN" to "China", "HK" to "Hong Kong", "TW" to "Taiwan", "JP" to "Japan",
        "KR" to "Korea", "PH" to "Philippines", "TH" to "Thailand", "VN" to "Vietnam", "MY" to "Malaysia", "ID" to "Indonesia",
        "MX" to "Mexico", "BR" to "Brazil", "LAT" to "Latin America", "LATAM" to "Latin America", "AFR" to "Africa",
        "NG" to "Nigeria", "ZA" to "South Africa", "KE" to "Kenya", "CAR" to "Caribbean", "IL" to "Israel", "SO" to "Somalia",
        "ET" to "Ethiopia", "AM" to "Armenia", "AZ" to "Azerbaijan", "GE" to "Georgia", "KZ" to "Kazakhstan",
        "LA" to "Latin America", "YP" to "YuppTV (South Asian)", "BAN" to "Bangla", "PB" to "Punjabi", "TM" to "Tamil",
        "TE" to "Telugu", "ML" to "Malayalam", "KN" to "Kannada", "MR" to "Marathi", "GU" to "Gujarati", "UR" to "Urdu",
        "HI" to "Hindi", "PUN" to "Punjabi", "TAM" to "Tamil", "TEL" to "Telugu", "EXYU" to "Ex-Yugoslavia",
    )

    fun detect(name: String?): String {
        if (name.isNullOrBlank()) return ""
        val m = prefix.find(name) ?: return ""
        val tag = m.groupValues[1].uppercase()
        words[tag]?.let { return it }
        if (tag in notCountries) return ""
        if (tag.length > 3 && !tag.contains('-') && tag !in names) return ""
        return tag
    }

    fun stripPrefix(name: String): String {
        if (detect(name).isEmpty()) return name
        val s = prefix.replaceFirst(name, "").trim()
        return s.ifEmpty { name }
    }

    fun label(code: String): String = when {
        code.isEmpty() -> "No country tag"
        names.containsKey(code) -> "$code · ${names[code]}"
        code.contains('-') && names.containsKey(code.substringBefore('-')) ->
            "$code · ${names[code.substringBefore('-')]}" + if (code.substringAfter('-').startsWith("PREM")) " (premium)" else ""
        else -> code
    }
}
