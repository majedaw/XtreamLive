package com.xtreamlive.tv

import android.util.Base64
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import org.json.JSONArray
import org.json.JSONObject
import java.io.IOException
import java.net.HttpURLConnection
import java.net.SocketTimeoutException
import java.net.URI
import java.net.URL
import java.net.URLEncoder

/** Panels send numbers as strings or ints, booleans as true/1; read any of them as text. */
fun JSONObject.str(name: String): String? {
    if (!has(name) || isNull(name)) return null
    return when (val v = get(name)) {
        is String -> v
        is Boolean -> if (v) "1" else "0"
        is Number -> if (v is Double && v % 1.0 == 0.0) v.toLong().toString() else v.toString()
        else -> null
    }
}

class XtreamException(message: String, val isAccountProblem: Boolean = false) : Exception(message)

data class Account(
    val status: String,
    val expiresUtcMs: Long?,
    val maxConnections: Int,
    val activeConnections: Int,
    val allowedFormats: List<String>,
) {
    val isActive get() = status.equals("Active", ignoreCase = true)
}

data class Category(val id: String, val name: String)

data class LiveStream(
    val id: String,
    val name: String,
    val categoryId: String,
    val icon: String?,
    val epgChannelId: String?,
    val num: Int,
)

data class EpgItem(val title: String, val description: String?, val startMs: Long, val endMs: Long)

/**
 * Talks to an Xtream Codes panel. Only the LIVE endpoints are used; movies and series are never requested.
 * The stream itself is opened by the player; everything here is the small API, never the stream connection.
 */
class XtreamApi(server: String, username: String, private val password: String) {
    val baseUrl: String = normalizeServer(server)
    val username: String = username.trim()

    companion object {
        /** Accepts "host:port", "http://host:port/" or a pasted player_api / get.php link. */
        fun normalizeServer(server: String): String {
            var s = server.trim()
            if (s.isEmpty()) throw XtreamException("Enter your server address.")
            if (!s.contains("://")) s = "http://$s"
            val u = try { URI(s) } catch (_: Exception) { null }
            if (u == null || u.host.isNullOrEmpty() || (u.scheme != "http" && u.scheme != "https"))
                throw XtreamException("That server address doesn't look right. Example: http://example.com:8080")
            return "${u.scheme}://${u.host}" + (if (u.port > 0) ":${u.port}" else "")
        }

        private fun enc(s: String) = URLEncoder.encode(s, "UTF-8").replace("+", "%20")

        private fun decode(s: String?): String? {
            if (s.isNullOrEmpty()) return s
            if (s.length % 4 == 0 && Regex("^[A-Za-z0-9+/]+={0,2}$").matches(s)) {
                try { return String(Base64.decode(s, Base64.DEFAULT), Charsets.UTF_8) } catch (_: Exception) { }
            }
            return s
        }
    }

    private fun apiUrl(action: String? = null) =
        "$baseUrl/player_api.php?username=${enc(username)}&password=${enc(password)}" +
            (if (action == null) "" else "&action=$action")

    /** Stream link for a live channel; ext is "ts" or "m3u8". */
    fun streamUrl(streamId: String, ext: String) = "$baseUrl/live/${enc(username)}/${enc(password)}/$streamId.$ext"

    private suspend fun getText(url: String): String = withContext(Dispatchers.IO) {
        val conn = (URL(url).openConnection() as HttpURLConnection).apply {
            connectTimeout = 20_000
            readTimeout = 45_000
            setRequestProperty("User-Agent", "XtreamLive-TV/1.0")
            instanceFollowRedirects = true
        }
        try {
            val code = conn.responseCode
            if (code == 401 || code == 403) throw XtreamException("The server refused the login. Check your username and password.", true)
            if (code !in 200..299) throw XtreamException("The server answered with an error ($code).")
            conn.inputStream.bufferedReader().use { it.readText() }
        } catch (e: SocketTimeoutException) {
            throw XtreamException("The server took too long to answer. Try again.")
        } catch (e: XtreamException) {
            throw e
        } catch (e: IOException) {
            throw XtreamException("Can't reach the server. Check the address and your internet connection.")
        } finally {
            conn.disconnect()
        }
    }

    // ---- speed test: API requests only, the stream connection is never touched (same as the Windows app)

    /** Round trip of a small request to the panel, in ms (best of 3). */
    suspend fun ping(): Double = withContext(Dispatchers.IO) {
        var best = Double.MAX_VALUE
        repeat(3) {
            val t0 = System.nanoTime()
            val c = (URL(apiUrl()).openConnection() as HttpURLConnection).apply {
                connectTimeout = 15_000; readTimeout = 15_000; setRequestProperty("User-Agent", "XtreamLive-TV/1.0")
            }
            try { c.responseCode } finally { c.disconnect() }
            best = minOf(best, (System.nanoTime() - t0) / 1e6)
        }
        best
    }

    /** Downloads the channel list once: (bytes, seconds), not counting the server's thinking time. */
    suspend fun measureDownload(): Pair<Long, Double> = withContext(Dispatchers.IO) {
        val c = (URL(apiUrl("get_live_streams")).openConnection() as HttpURLConnection).apply {
            connectTimeout = 20_000; readTimeout = 45_000; setRequestProperty("User-Agent", "XtreamLive-TV/1.0")
        }
        try {
            c.inputStream.use { s ->
                val buf = ByteArray(64 * 1024)
                var total = 0L; var first = 0L
                while (true) {
                    val n = s.read(buf); if (n < 0) break
                    if (total == 0L) first = System.nanoTime()
                    total += n
                }
                total to maxOf(0.001, (System.nanoTime() - first) / 1e9)
            }
        } finally { c.disconnect() }
    }

    suspend fun login(): Account {
        val text = getText(apiUrl())
        val root = try { JSONObject(text) } catch (_: Exception) { null }
            ?: throw XtreamException("The server's reply wasn't understood. Is this an Xtream Codes server?")
        val ui = root.optJSONObject("user_info") ?: throw XtreamException("Wrong username or password.", true)
        if (ui.str("auth") != "1") throw XtreamException("Wrong username or password.", true)
        val formats = ui.optJSONArray("allowed_output_formats")?.let { a -> (0 until a.length()).map { a.optString(it).lowercase() } } ?: emptyList()
        val acc = Account(
            status = ui.str("status") ?: "",
            expiresUtcMs = ui.str("exp_date")?.toLongOrNull()?.takeIf { it > 0 }?.times(1000),
            maxConnections = ui.str("max_connections")?.toIntOrNull() ?: 1,
            activeConnections = ui.str("active_cons")?.toIntOrNull() ?: 0,
            allowedFormats = formats,
        )
        if (!acc.isActive) throw XtreamException(
            when (acc.status.lowercase()) {
                "expired" -> "Your subscription has expired."
                "banned" -> "This account has been banned by the provider."
                "disabled" -> "This account is disabled by the provider."
                else -> "Your account status is \"${acc.status}\"."
            }, true
        )
        return acc
    }

    /** Raw JSON text of the categories (kept as-is in the cache). */
    suspend fun categoriesJson(): String = getText(apiUrl("get_live_categories"))
    suspend fun streamsJson(): String = getText(apiUrl("get_live_streams"))

    suspend fun shortEpg(streamId: String, limit: Int = 3): List<EpgItem> {
        val text = getText(apiUrl("get_short_epg") + "&stream_id=${enc(streamId)}&limit=$limit")
        val items = try { JSONObject(text).optJSONArray("epg_listings") } catch (_: Exception) { null } ?: return emptyList()
        val list = ArrayList<EpgItem>()
        for (i in 0 until items.length()) {
            val e = items.optJSONObject(i) ?: continue
            val start = e.str("start_timestamp")?.toLongOrNull() ?: continue
            val stop = e.str("stop_timestamp")?.toLongOrNull() ?: continue
            val title = decode(e.str("title"))?.trim().orEmpty()
            if (title.isEmpty() || stop <= start) continue
            list += EpgItem(title, decode(e.str("description"))?.trim(), start * 1000, stop * 1000)
        }
        return list.sortedBy { it.startMs }
    }
}

object Parse {
    fun categories(json: String): List<Category> {
        val a = try { JSONArray(json) } catch (_: Exception) { return emptyList() }
        return (0 until a.length()).mapNotNull { i ->
            val o = a.optJSONObject(i) ?: return@mapNotNull null
            val id = o.str("category_id") ?: return@mapNotNull null
            Category(id, (o.str("category_name") ?: "").trim())
        }
    }

    fun streams(json: String): List<LiveStream> {
        val a = try { JSONArray(json) } catch (_: Exception) { return emptyList() }
        val list = ArrayList<LiveStream>(a.length())
        for (i in 0 until a.length()) {
            val o = a.optJSONObject(i) ?: continue
            val type = o.str("stream_type")
            if (type != null && type != "live" && type != "created_live") continue
            val id = o.str("stream_id")
            if (id.isNullOrEmpty()) continue
            list += LiveStream(
                id = id,
                name = (o.str("name") ?: "").trim(),
                categoryId = o.str("category_id") ?: "",
                icon = o.str("stream_icon")?.trim()?.takeIf { it.isNotEmpty() },
                epgChannelId = o.str("epg_channel_id")?.trim()?.takeIf { it.isNotEmpty() },
                num = o.str("num")?.toIntOrNull() ?: 0,
            )
        }
        return list
    }
}
