package com.xtreamlive.tv

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import org.json.JSONArray
import org.json.JSONObject
import java.net.HttpURLConnection
import java.net.URL
import java.text.Normalizer
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import java.util.TimeZone

/**
 * Sports Center for the TV, same sources and rules as the Windows app (SportsService.cs, ChannelMatcher.cs):
 * ESPN's public JSON for the big leagues, TheSportsDB (free tier) for fighting, motorsport, rugby, cricket, AFL.
 * Only public sports data is requested; nothing about you or your provider is ever sent.
 */
data class League(val id: String, val name: String, val sport: String, val espn: Boolean, val path: String,
                  val shortName: String, val words: List<String>)

enum class EventState { Scheduled, Live, Final, Postponed }

data class Team(val id: String, val name: String, val shortName: String, val abbrev: String, val logo: String?,
                val score: String?, val person: Boolean = false) {
    fun matchWords(): List<String> {
        val w = mutableListOf(name, shortName)
        if (!person) {
            val parts = name.split(' ').filter { it.isNotEmpty() }
            if (parts.size > 1 && shortName.isNotEmpty() && name.endsWith(shortName, true))
                w += name.dropLast(shortName.length).trim()
        }
        return w.filter { it.length >= 3 }.distinctBy { it.lowercase() }
    }
}

data class SportEvent(
    val id: String, val league: League, val title: String, val startMs: Long, val state: EventState,
    val statusText: String, val home: Team?, val away: Team?, val broadcasts: List<String>, val venue: String?,
) {
    val isMatch get() = home != null && away != null
}

data class ChannelMatch(val channel: ChannelGroup, val score: Int, val reason: String)

object Sports {
    private fun espn(id: String, name: String, sport: String, path: String, short: String, vararg w: String) =
        League(id, name, sport, true, path, short, w.toList())
    private fun sdb(id: String, name: String, sport: String, lid: String, short: String, vararg w: String) =
        League(id, name, sport, false, lid, short, w.toList())

    val catalog = listOf(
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
    )
    val defaultLeagues = listOf("nfl", "nba", "nhl", "eng.1", "uefa.champions")

    // ------------------------------------------------------------------ saving (so Sports Center opens instantly)

    private fun teamJson(t: Team?) = t?.let {
        JSONObject().put("id", it.id).put("name", it.name).put("short", it.shortName).put("abbr", it.abbrev)
            .put("logo", it.logo ?: "").put("score", it.score ?: JSONObject.NULL).put("person", it.person)
    }
    private fun teamFrom(o: JSONObject?) = o?.let {
        Team(it.getString("id"), it.getString("name"), it.getString("short"), it.optString("abbr"),
            it.optString("logo").ifEmpty { null }, if (it.isNull("score")) null else it.optString("score"), it.optBoolean("person"))
    }

    fun toJson(e: SportEvent): JSONObject = JSONObject().put("id", e.id).put("league", e.league.id).put("title", e.title)
        .put("start", e.startMs).put("state", e.state.name).put("status", e.statusText)
        .put("home", teamJson(e.home) ?: JSONObject.NULL).put("away", teamJson(e.away) ?: JSONObject.NULL)
        .put("tv", JSONArray(e.broadcasts)).put("venue", e.venue ?: JSONObject.NULL)

    fun fromJson(o: JSONObject): SportEvent? = try {
        val lg = catalog.first { it.id == o.getString("league") }
        val tv = o.optJSONArray("tv")
        SportEvent(o.getString("id"), lg, o.getString("title"), o.getLong("start"), EventState.valueOf(o.getString("state")),
            o.optString("status"), teamFrom(o.optJSONObject("home")), teamFrom(o.optJSONObject("away")),
            List(tv?.length() ?: 0) { tv!!.getString(it) }, if (o.isNull("venue")) null else o.optString("venue"))
    } catch (_: Exception) { null }

    /** Saved games still worth showing: in the chosen leagues, and not a scheduled game that started over an hour ago. */
    fun stillRelevant(list: List<SportEvent>, leagueIds: Collection<String>): List<SportEvent> {
        val now = System.currentTimeMillis()
        return list.filter { it.league.id in leagueIds && (it.state == EventState.Live ||
            (it.state == EventState.Scheduled && it.startMs in (now - 3_600_000)..(now + 86_400_000L))) }
    }

    // ------------------------------------------------------------------ loading

    private val sdbGate = Mutex()
    private var sdbLast = 0L

    /**
     * TheSportsDB's free tier lists at most 3 events a day per league and allows 30 requests a minute,
     * shared with the PC on the same internet line. So each league's day is kept for 5 minutes, and after
     * a "too many requests" answer nothing is asked for 90 seconds.
     */
    private val sdbCache = HashMap<String, Pair<Long, List<SportEvent>>>()
    @Volatile private var sdbBlockedUntil = 0L

    private class RateLimited : Exception()

    private fun get(url: String): String {
        val c = (URL(url).openConnection() as HttpURLConnection).apply {
            connectTimeout = 15_000; readTimeout = 20_000; setRequestProperty("User-Agent", "XtreamLive-TV/1.0")
        }
        try { return c.inputStream.bufferedReader().use { it.readText() } } finally { c.disconnect() }
    }

    /**
     * Live games and those starting within the next 24 hours, live first then by start time. Finished games are left out.
     * A league that couldn't be fully loaded keeps its games from [previous]; if nothing could be loaded (offline), this throws.
     */
    suspend fun liveAndUpcoming(leagues: List<League>, previous: List<SportEvent> = emptyList()): List<SportEvent> = withContext(Dispatchers.IO) {
        val now = System.currentTimeMillis()
        val dayMs = 86_400_000L
        val days = listOf(now - dayMs, now, now + dayMs)
        val results = coroutineScope {
            leagues.map { lg ->
                async {
                    var failed = 0
                    val fresh = days.flatMap { d ->
                        try { if (lg.espn) fetchEspn(lg, d) else fetchSdb(lg, d) }
                        catch (e: kotlinx.coroutines.CancellationException) { throw e }
                        catch (_: Exception) { failed++; emptyList() }
                    }
                    // Fresh games come first, so they win over the older copies below.
                    val games = if (failed > 0) fresh + previous.filter { it.league.id == lg.id } else fresh
                    games to (failed == days.size)
                }
            }.awaitAll()
        }
        if (results.isNotEmpty() && results.all { it.second }) throw java.io.IOException("No sports data could be loaded")
        val all = results.flatMap { it.first }
        all.distinctBy { "${it.league.id}:${it.id}" }
            .filter { it.state == EventState.Live || (it.state == EventState.Scheduled && it.startMs in (now - 3_600_000)..(now + dayMs)) }
            .sortedWith(compareBy<SportEvent>({ if (it.state == EventState.Live) 0 else 1 }, { it.startMs }, { it.title }))
    }

    private fun ymd(ms: Long, pattern: String) = SimpleDateFormat(pattern, Locale.US).format(Date(ms))

    private val isoFormats = listOf("yyyy-MM-dd'T'HH:mm'Z'", "yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm:ssXXX", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss")
    private fun parseTime(s: String?): Long? {
        if (s.isNullOrBlank()) return null
        for (f in isoFormats) try {
            return SimpleDateFormat(f, Locale.US).apply { timeZone = TimeZone.getTimeZone("UTC") }.parse(s)?.time
        } catch (_: Exception) { }
        return null
    }

    private fun broadcasts(c: JSONObject): List<String> {
        val out = ArrayList<String>()
        val bc = c.optJSONArray("broadcasts") ?: return out
        for (i in 0 until bc.length()) {
            val names = bc.optJSONObject(i)?.optJSONArray("names") ?: continue
            for (j in 0 until names.length()) names.optString(j).takeIf { it.isNotEmpty() }?.let { out += it }
        }
        return out.distinctBy { it.lowercase() }
    }

    private fun espnStatus(e: JSONObject): Pair<EventState, String> {
        val type = e.optJSONObject("status")?.optJSONObject("type") ?: return EventState.Scheduled to ""
        val state = type.optString("state", "pre")
        val name = type.optString("name")
        val detail = type.str("shortDetail") ?: type.str("detail") ?: ""
        if ("POSTPONED" in name || "CANCELED" in name || "SUSPENDED" in name) return EventState.Postponed to (type.str("description") ?: "Postponed")
        return when (state) { "in" -> EventState.Live to detail; "post" -> EventState.Final to detail; else -> EventState.Scheduled to "" }
    }

    private fun espnTeam(c: JSONObject): Team? {
        val score = c.str("score")
        c.optJSONObject("team")?.let { t ->
            val name = t.str("displayName") ?: t.str("name") ?: ""
            return Team(t.str("id") ?: name, name, t.str("shortDisplayName") ?: name, t.str("abbreviation") ?: "", t.str("logo"), score)
        }
        c.optJSONObject("athlete")?.let { a ->
            val name = a.str("displayName") ?: ""
            return Team(a.str("id") ?: name, name, a.str("shortName") ?: name, "", null, score)
        }
        return null
    }

    private fun fetchEspn(lg: League, dayMs: Long): List<SportEvent> {
        val root = JSONObject(get("https://site.api.espn.com/apis/site/v2/sports/${lg.path}/scoreboard?dates=${ymd(dayMs, "yyyyMMdd")}&limit=300"))
        val events = root.optJSONArray("events") ?: return emptyList()
        if (lg.sport == "Tennis") return parseTennis(lg, events)
        val list = ArrayList<SportEvent>()
        for (i in 0 until events.length()) {
            val e = events.getJSONObject(i)
            val start = parseTime(e.str("date")) ?: continue
            val (state, text) = espnStatus(e)
            var home: Team? = null; var away: Team? = null
            var bcs: List<String> = emptyList(); var venue: String? = null
            e.optJSONArray("competitions")?.optJSONObject(0)?.let { c ->
                val comps = c.optJSONArray("competitors")
                if (comps != null && comps.length() == 2 && lg.sport != "Fighting") for (j in 0 until 2) {
                    val t = comps.getJSONObject(j); val team = espnTeam(t) ?: continue
                    if (t.optString("homeAway") == "home") home = team else away = team
                }
                bcs = broadcasts(c)
                venue = c.optJSONObject("venue")?.str("fullName")
            }
            list += SportEvent(e.str("id") ?: "$start", lg, e.str("name") ?: e.str("shortName") ?: "Event", start, state, text, home, away, bcs, venue)
        }
        return list
    }

    private fun parseTennis(lg: League, events: JSONArray): List<SportEvent> {
        val tour = if (lg.id == "wta") "Women's Singles" else "Men's Singles"
        val list = ArrayList<SportEvent>()
        for (i in 0 until events.length()) {
            val e = events.getJSONObject(i)
            val tournament = e.str("name") ?: "Tennis"
            val groupings = e.optJSONArray("groupings") ?: continue
            for (g in 0 until groupings.length()) {
                val gr = groupings.getJSONObject(g)
                if (!gr.optJSONObject("grouping")?.str("displayName").equals(tour, true)) continue
                val comps = gr.optJSONArray("competitions") ?: continue
                for (k in 0 until comps.length()) {
                    val c = comps.getJSONObject(k)
                    val start = parseTime(c.str("date") ?: c.str("startDate")) ?: continue
                    var home: Team? = null; var away: Team? = null
                    c.optJSONArray("competitors")?.let { cs ->
                        for (j in 0 until cs.length()) {
                            val t = cs.getJSONObject(j); val p = tennisPlayer(t) ?: continue
                            if (t.optString("homeAway") == "home") home = p else away = p
                        }
                    }
                    val h = home ?: continue; val a = away ?: continue
                    val (state, text) = espnStatus(c)
                    val round = c.optJSONObject("round")?.str("displayName") ?: ""
                    val court = c.optJSONObject("venue")?.str("court") ?: ""
                    list += SportEvent(c.str("id") ?: "$start", lg, "${a.name} vs ${h.name}", start, state, text, h, a, broadcasts(c),
                        listOf(tournament, round, court).filter { it.isNotEmpty() }.joinToString(" · "))
                }
            }
        }
        return list
    }

    private fun tennisPlayer(c: JSONObject): Team? {
        val a = c.optJSONObject("athlete") ?: return null
        val name = a.str("displayName") ?: ""
        if (name.isEmpty() || name.equals("TBD", true)) return null
        val ls = c.optJSONArray("linescores")
        val score = if (ls != null && ls.length() > 0) (0 until ls.length()).joinToString(" ") { i ->
            ls.optJSONObject(i)?.opt("value")?.let { v -> (v as? Number)?.toInt()?.toString() } ?: "-"
        } else null
        return Team(c.str("id") ?: name, name, name.split(' ').last(), "", a.optJSONObject("flag")?.str("href"), score, person = true)
    }

    /** One league's day from TheSportsDB, asked for at most every 5 minutes; the last copy is used meanwhile or on errors. */
    private suspend fun fetchSdb(lg: League, dayMs: Long): List<SportEvent> {
        val cacheKey = "${lg.id}|${ymd(dayMs, "yyyy-MM-dd")}"
        val cached = synchronized(sdbCache) { sdbCache[cacheKey] }
        val now = System.currentTimeMillis()
        if (cached != null && now - cached.first < 300_000L) return cached.second
        return try {
            fetchSdbNow(lg, dayMs).also { list -> synchronized(sdbCache) { sdbCache[cacheKey] = System.currentTimeMillis() to list } }
        } catch (e: kotlinx.coroutines.CancellationException) { throw e }
        catch (e: Exception) { cached?.second ?: throw e }
    }

    private suspend fun fetchSdbNow(lg: League, dayMs: Long): List<SportEvent> {
        if (System.currentTimeMillis() < sdbBlockedUntil) throw RateLimited()
        // Free tier: 30 requests a minute, so requests are spaced out.
        val json = sdbGate.withLock {
            val wait = sdbLast + 2200 - System.currentTimeMillis()
            if (wait > 0) delay(wait)
            try {
                val c = (URL("https://www.thesportsdb.com/api/v1/json/123/eventsday.php?d=${ymd(dayMs, "yyyy-MM-dd")}&l=${lg.path}")
                    .openConnection() as HttpURLConnection).apply {
                    connectTimeout = 15_000; readTimeout = 20_000; setRequestProperty("User-Agent", "XtreamLive-TV/1.0")
                }
                try {
                    if (c.responseCode == 429) { sdbBlockedUntil = System.currentTimeMillis() + 90_000; throw RateLimited() }
                    if (c.responseCode != 200) throw java.io.IOException("TheSportsDB answered ${c.responseCode}")
                    c.inputStream.bufferedReader().use { it.readText() }
                } finally { c.disconnect() }
            } finally { sdbLast = System.currentTimeMillis() }
        }
        val events = JSONObject(json).optJSONArray("events") ?: return emptyList()
        val list = ArrayList<SportEvent>()
        for (i in 0 until events.length()) {
            val e = events.optJSONObject(i) ?: continue
            val start = parseTime(e.str("strTimestamp")) ?: parseTime("${e.str("dateEvent")} ${e.str("strTime") ?: "00:00:00"}") ?: continue
            val hn = e.str("strHomeTeam"); val an = e.str("strAwayTeam")
            val home = hn?.takeIf { it.isNotBlank() }?.let { Team(e.str("idHomeTeam") ?: it, it, it, "", e.str("strHomeTeamBadge"), e.str("intHomeScore")) }
            val away = an?.takeIf { it.isNotBlank() }?.let { Team(e.str("idAwayTeam") ?: it, it, it, "", e.str("strAwayTeamBadge"), e.str("intAwayScore")) }
            val (state, text) = sdbStatus(e.str("strStatus"), start, home?.score != null)
            val tv = e.str("strTVStation")?.split(',')?.map { it.trim() }?.filter { it.isNotEmpty() } ?: emptyList()
            list += SportEvent(e.str("idEvent") ?: "$start", lg, e.str("strEvent") ?: "$hn vs $an", start, state, text, home, away, tv, e.str("strVenue"))
        }
        return list
    }

    private fun sdbStatus(status: String?, start: Long, hasScore: Boolean): Pair<EventState, String> {
        val s = (status ?: "").trim()
        if (s in setOf("FT", "AET", "PEN", "AOT", "Match Finished", "Finished", "FT_PEN", "AP")) return EventState.Final to (if (s.length <= 4) s else "Final")
        if (s in setOf("PST", "CANC", "ABD", "Postponed", "Cancelled")) return EventState.Postponed to "Postponed"
        if (s in setOf("1H", "2H", "HT", "ET", "LIVE", "BT", "P", "INT") || s.startsWith("Q") || s.startsWith("OT")) return EventState.Live to s
        val now = System.currentTimeMillis()
        if ((s == "" || s == "NS" || s == "TBD") && start <= now)
            return if (start + 4 * 3_600_000 < now) EventState.Final to (if (hasScore) "Final" else "Ended") else EventState.Live to "Live"
        return EventState.Scheduled to ""
    }

    // ------------------------------------------------------------------ which channels show a game

    private val nonWord = Regex("[^a-z0-9+]+")
    private val marks = Regex("\\p{Mn}+")
    fun norm(s: String): String {
        val d = marks.replace(Normalizer.normalize(s, Normalizer.Form.NFD), "")
        return " " + nonWord.replace(d.lowercase(), " ").trim() + " "
    }

    /** Channel names cleaned up once per channel list (19,000+ channels: doing this per game is far too slow on a TV). */
    private class Index(val src: List<ChannelGroup>) {
        val name = arrayOfNulls<String>(src.size)
        val clean = arrayOfNulls<String>(src.size)
        val replay = BooleanArray(src.size)
        val cat = HashMap<String, String>()
        init {
            for (i in src.indices) {
                val g = src[i]
                val c = norm(g.cleanName)
                clean[i] = c
                name[i] = if (g.rawName == g.cleanName) c else norm(g.rawName + " " + g.cleanName)
                replay[i] = " replay " in name[i]!! || " highlights " in name[i]!!
                cat.getOrPut(g.categoryId) { norm(g.categoryName) }
            }
        }
    }
    @Volatile private var index: Index? = null
    private fun indexFor(channels: List<ChannelGroup>): Index =
        index?.takeIf { it.src === channels } ?: Index(channels).also { index = it }

    /** Prepares the channel names in the background so the first game's channels show quickly. */
    fun warmUp(channels: List<ChannelGroup>) { indexFor(channels) }

    /** A team's words, cleaned up once per game. */
    private class TeamWords(t: Team) {
        val words = t.matchWords().map { norm(it) }.filter { it.isNotBlank() }
        val abbrev = if (t.abbrev.length in 2..4) norm(t.abbrev).takeIf { it.isNotBlank() } else null
        val nick = (if (t.shortName.length >= 3 && !t.shortName.equals(t.name, true)) listOf(t.shortName, t.name) else listOf(t.name))
            .map { norm(it) }.filter { it.isNotBlank() }
        fun has(text: String) = words.any { text.contains(it) } || (abbrev != null && text.contains(abbrev) && text.length < 60)
        fun hasNick(text: String) = nick.any { text.contains(it) }
    }

    /** Event channels naming both sides, the listed broadcasters, then the league's own channels. */
    fun findChannels(ev: SportEvent, channels: List<ChannelGroup>): List<ChannelMatch> {
        val ix = indexFor(channels)
        val results = HashMap<String, ChannelMatch>()
        fun add(g: ChannelGroup, score: Int, reason: String) {
            val m = results[g.key]; if (m == null || m.score < score) results[g.key] = ChannelMatch(g, score, reason)
        }
        val bcs = ev.broadcasts.map { it to norm(it) }.filter { it.second.trim().length >= 2 }
        val league = ev.league.words.map { norm(it) }.filter { it.isNotBlank() }
        val h = ev.home?.let { TeamWords(it) }; val a = ev.away?.let { TeamWords(it) }
        val vs = Regex("([\\p{L}'.-]{3,})\\s+(?:vs\\.?|v)\\s+([\\p{L}'.-]{3,})", RegexOption.IGNORE_CASE).find(ev.title)
        val vs1 = vs?.let { norm(it.groupValues[1]) }; val vs2 = vs?.let { norm(it.groupValues[2]) }
        val core = ev.title.replace(Regex("\\b(vs\\.?|v)\\b.*$", RegexOption.IGNORE_CASE), "").trim()
        val coreN = if (core.length >= 6) norm(core).trim() else null

        for (i in channels.indices) {
            val g = channels[i]
            val name = ix.name[i]!!; val clean = ix.clean[i]!!; val replay = ix.replay[i]
            val catN = ix.cat[g.categoryId] ?: ""
            if (h != null && a != null) {
                if (h.has(name) && a.has(name)) {
                    if (h.hasNick(name) || a.hasNick(name)) { add(g, if (replay) 70 else 100, "Event channel"); continue }
                    if (league.any { name.contains(it) || catN.contains(it) }) { add(g, if (replay) 60 else 85, "Event channel (by city)"); continue }
                }
            } else if (ev.title.isNotEmpty()) {
                if (coreN != null && name.contains(coreN)) { add(g, 95, "Event channel"); continue }
                if (vs1 != null && vs2 != null) {
                    val n1 = name.contains(vs1); val n2 = name.contains(vs2)
                    if (n1 && n2) { add(g, if (replay) 70 else 100, "Event channel"); continue }
                    if ((n1 || n2) && league.any { name.contains(it) }) { add(g, if (replay) 65 else 90, "Event channel"); continue }
                }
            }
            for ((label, b) in bcs) {
                val bt = b.trimEnd()
                if (clean.startsWith(b) || (clean.startsWith(bt) && clean.length > bt.length && clean[bt.length].isDigit())) {
                    add(g, if (replay) 30 else 60, "Broadcaster: $label"); break
                }
            }
            if (league.isNotEmpty() && g.key !in results) {
                if (league.any { clean.contains(it) }) add(g, if (replay) 10 else 25, "${ev.league.shortName} channel")
                else if (league.any { catN.contains(it) }) add(g, if (replay) 5 else 15, "${ev.league.shortName} category")
            }
        }
        return results.values.sortedWith(compareByDescending<ChannelMatch> { it.score }.thenBy { it.channel.cleanName.lowercase() }).take(60)
    }
}
