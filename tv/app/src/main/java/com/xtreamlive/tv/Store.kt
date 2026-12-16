package com.xtreamlive.tv

import android.content.Context
import android.content.SharedPreferences
import org.json.JSONObject
import java.io.File

/**
 * Everything the app remembers on the TV: login (password encrypted with the Android Keystore),
 * favorites, chosen countries, last channel, which version of each channel works.
 * Nothing is ever sent anywhere except to your own IPTV server.
 */
class Store(private val ctx: Context) {
    private val p: SharedPreferences = ctx.getSharedPreferences("xtreamlive", Context.MODE_PRIVATE)

    var server: String
        get() = p.getString("server", "") ?: ""
        set(v) = p.edit().putString("server", v).apply()
    var username: String
        get() = p.getString("username", "") ?: ""
        set(v) = p.edit().putString("username", v).apply()
    var password: String?
        get() = Crypto.decrypt(p.getString("password", null))
        set(v) = p.edit().putString("password", v?.let { Crypto.encrypt(it) }).apply()

    val hasLogin get() = server.isNotEmpty() && username.isNotEmpty() && password != null

    fun signOut() {
        p.edit().remove("password").remove("lastChannel").remove("working").remove("bad").remove("format").apply()
        cacheFile("cats").delete(); cacheFile("streams").delete()
    }

    /** Country tags to show. Empty = all countries. null = never chosen yet. */
    var countries: Set<String>?
        get() = if (p.contains("countries")) p.getStringSet("countries", emptySet())!!.toSet() else null
        set(v) = p.edit().apply { if (v == null) remove("countries") else putStringSet("countries", v) }.apply()

    var favorites: Set<String>
        get() = p.getStringSet("favorites", emptySet())!!.toSet()
        set(v) {
            // Keep your own order: new favorites go to the end, removed ones drop out.
            val order = favOrder.filter { it in v } + v.filter { it !in favOrder }
            p.edit().putStringSet("favorites", v).putString("favOrder", order.joinToString("\n")).apply()
        }

    /** Favorites in the order you arranged them. */
    var favOrder: List<String>
        get() {
            val s = p.getString("favOrder", null)
            val favs = p.getStringSet("favorites", emptySet())!!
            val list = s?.split('\n')?.filter { it.isNotEmpty() && it in favs } ?: emptyList()
            return list + favs.filter { it !in list }.sorted()
        }
        set(v) = p.edit().putString("favOrder", v.joinToString("\n")).apply()

    /** Channels you watched, newest first (max 20). */
    var recent: List<String>
        get() = p.getString("recent", "")!!.split('\n').filter { it.isNotEmpty() }
        set(v) = p.edit().putString("recent", v.take(20).joinToString("\n")).apply()

    fun addRecent(key: String) { recent = listOf(key) + recent.filter { it != key } }

    /** Open XtreamLive when the TV starts. */
    var autoStart: Boolean
        get() = p.getBoolean("autoStart", false)
        set(v) = p.edit().putBoolean("autoStart", v).apply()

    /** Leagues shown in Sports Center (ids from Sports.catalog). */
    var sportsLeagues: List<String>
        get() = p.getString("sportsLeagues", null)?.split(',')?.filter { it.isNotEmpty() } ?: Sports.defaultLeagues
        set(v) = p.edit().putString("sportsLeagues", v.joinToString(",")).apply()

    var lastChannel: String?
        get() = p.getString("lastChannel", null)
        set(v) = p.edit().putString("lastChannel", v).apply()

    /** A version you answered "Later" to: not offered again automatically (Check for updates still shows it). */
    var skippedUpdate: String?
        get() = p.getString("skippedUpdate", null)
        set(v) = p.edit().putString("skippedUpdate", v).apply()

    /** Picture size: 0 = Fit, 1 = Zoom (fill, crop edges), 2 = Stretch. */
    var pictureSize: Int
        get() = p.getInt("pictureSize", 0)
        set(v) = p.edit().putInt("pictureSize", v).apply()

    var lastCategory: String?
        get() = p.getString("lastCategory", null)
        set(v) = p.edit().putString("lastCategory", v).apply()

    /** Format that worked last time ("ts" or "m3u8"): tried first. */
    var preferredFormat: String?
        get() = p.getString("format", null)
        set(v) = p.edit().putString("format", v).apply()

    // ---- which version of a channel works (so the next start is instant), and broken streams to skip

    private fun obj(key: String) = try { JSONObject(p.getString(key, "{}")!!) } catch (_: Exception) { JSONObject() }

    fun working(groupKey: String): Pair<String, String>? {
        val o = obj("working").optJSONObject(groupKey) ?: return null
        if (System.currentTimeMillis() - o.optLong("t") > 3L * 24 * 3600 * 1000) return null
        return o.optString("id") to o.optString("fmt")
    }

    fun setWorking(groupKey: String, streamId: String, fmt: String) {
        val all = obj("working")
        all.put(groupKey, JSONObject().put("id", streamId).put("fmt", fmt).put("t", System.currentTimeMillis()))
        if (all.length() > 400) all.keys().asSequence().toList().take(all.length() - 400).forEach { all.remove(it) }
        p.edit().putString("working", all.toString()).apply()
    }

    fun forgetWorking(groupKey: String) {
        val all = obj("working"); all.remove(groupKey)
        p.edit().putString("working", all.toString()).apply()
    }

    fun isBad(streamId: String): Boolean {
        val t = obj("bad").optLong(streamId, 0)
        return t > 0 && System.currentTimeMillis() - t < 3L * 24 * 3600 * 1000
    }

    fun markBad(streamId: String) {
        val all = obj("bad")
        val now = System.currentTimeMillis()
        all.keys().asSequence().toList().filter { now - all.optLong(it) > 3L * 24 * 3600 * 1000 }.forEach { all.remove(it) }
        all.put(streamId, now)
        p.edit().putString("bad", all.toString()).apply()
    }

    // ---- channel list cache: the list shows instantly at start, then refreshes in the background

    private fun cacheFile(name: String) = File(ctx.filesDir, "$name.json")

    fun saveCache(catsJson: String, streamsJson: String) {
        cacheFile("cats").writeText(catsJson)
        cacheFile("streams").writeText(streamsJson)
        p.edit().putLong("cacheTime", System.currentTimeMillis()).apply()
    }

    fun loadCache(): Pair<String, String>? {
        val c = cacheFile("cats"); val s = cacheFile("streams")
        if (!c.exists() || !s.exists()) return null
        return c.readText() to s.readText()
    }

    val cacheAgeMs get() = System.currentTimeMillis() - p.getLong("cacheTime", 0)

    // ---- the channel you were watching, saved on its own so it can start before the big list is ready

    fun saveLastGroup(g: ChannelGroup) {
        val vs = org.json.JSONArray()
        g.variants.forEach { v ->
            vs.put(JSONObject().put("id", v.stream.id).put("name", v.stream.name).put("cat", v.stream.categoryId)
                .put("icon", v.stream.icon ?: "").put("epg", v.stream.epgChannelId ?: "").put("num", v.stream.num)
                .put("label", v.label).put("score", v.score))
        }
        val o = JSONObject().put("key", g.key).put("raw", g.rawName).put("clean", g.cleanName).put("cat", g.categoryId)
            .put("catName", g.categoryName).put("country", g.country).put("initials", g.initials)
            .put("search", g.searchText).put("variants", vs)
        p.edit().putString("lastGroup", o.toString()).apply()
    }

    fun loadLastGroup(): ChannelGroup? = try {
        p.getString("lastGroup", null)?.let { s ->
            val o = JSONObject(s)
            val arr = o.getJSONArray("variants")
            val vs = MutableList(arr.length()) { i ->
                val v = arr.getJSONObject(i)
                Variant(
                    LiveStream(v.getString("id"), v.getString("name"), v.getString("cat"),
                        v.optString("icon").ifEmpty { null }, v.optString("epg").ifEmpty { null }, v.optInt("num")),
                    v.getString("label"), v.optInt("score"),
                )
            }
            if (vs.isEmpty()) null else ChannelGroup(o.getString("key"), o.getString("raw"), o.getString("clean"),
                o.getString("cat"), o.getString("catName"), o.getString("country"), vs, o.getString("initials"), o.getString("search"))
        }
    } catch (_: Exception) { null }

    // ---- Sports Center games, kept so reopening shows them at once while they refresh

    private val sportsFile get() = File(ctx.filesDir, "sports-games.json")

    fun saveSports(list: List<SportEvent>, at: Long) {
        try {
            val arr = org.json.JSONArray(); list.forEach { arr.put(Sports.toJson(it)) }
            sportsFile.writeText(JSONObject().put("at", at).put("games", arr).toString())
        } catch (_: Exception) { }
    }

    /** Saved games and when they were fetched, or null if there are none (or they're over 12 hours old). */
    fun loadSports(): Pair<Long, List<SportEvent>>? = try {
        val o = JSONObject(sportsFile.readText())
        val at = o.getLong("at")
        if (System.currentTimeMillis() - at > 12 * 3_600_000L) null else {
            val arr = o.getJSONArray("games")
            at to (0 until arr.length()).mapNotNull { Sports.fromJson(arr.getJSONObject(it)) }
        }
    } catch (_: Exception) { null }
}
