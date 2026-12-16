package com.xtreamlive.tv

import android.content.Context
import android.content.Intent
import androidx.core.content.FileProvider
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import org.json.JSONArray
import java.io.File
import java.net.HttpURLConnection
import java.net.URL

/**
 * Updates from GitHub Releases (majedaw/XtreamLive). TV versions are released with tags "tv-1.0.1",
 * each carrying XtreamLive-TV.apk. Only public release information is requested.
 */
object Updater {
    private const val RELEASES = "https://api.github.com/repos/majedaw/XtreamLive/releases?per_page=20"

    data class Update(val version: String, val apkUrl: String, val sizeBytes: Long)

    private fun parts(v: String) = v.split('.', '-').mapNotNull { it.toIntOrNull() }

    fun isNewer(candidate: String, current: String): Boolean {
        val a = parts(candidate); val b = parts(current)
        for (i in 0 until maxOf(a.size, b.size)) {
            val x = a.getOrElse(i) { 0 }; val y = b.getOrElse(i) { 0 }
            if (x != y) return x > y
        }
        return false
    }

    suspend fun check(): Update? = withContext(Dispatchers.IO) {
        val c = (URL(RELEASES).openConnection() as HttpURLConnection).apply {
            connectTimeout = 15000; readTimeout = 20000
            setRequestProperty("Accept", "application/vnd.github+json")
            setRequestProperty("User-Agent", "XtreamLive-TV")
        }
        val text = c.inputStream.bufferedReader().use { it.readText() }
        c.disconnect()
        val arr = JSONArray(text)
        var best: Update? = null
        for (i in 0 until arr.length()) {
            val r = arr.getJSONObject(i)
            if (r.optBoolean("draft") || r.optBoolean("prerelease")) continue
            val tag = r.optString("tag_name")
            if (!tag.startsWith("tv-")) continue
            val ver = tag.removePrefix("tv-").removePrefix("v")
            val assets = r.optJSONArray("assets") ?: continue
            for (j in 0 until assets.length()) {
                val a = assets.getJSONObject(j)
                if (!a.optString("name").endsWith(".apk")) continue
                if (best == null || isNewer(ver, best.version))
                    best = Update(ver, a.optString("browser_download_url"), a.optLong("size"))
            }
        }
        best?.takeIf { isNewer(it.version, BuildConfig.VERSION_NAME) }
    }

    /** Downloads the APK and opens Android's installer (Android asks you to confirm). */
    suspend fun downloadAndInstall(ctx: Context, u: Update, progress: (Int) -> Unit) {
        val dir = File(ctx.cacheDir, "updates").apply { mkdirs(); listFiles()?.forEach { it.delete() } }
        val file = File(dir, "XtreamLive-TV-${u.version}.apk")
        withContext(Dispatchers.IO) {
            var url = URL(u.apkUrl)
            var conn: HttpURLConnection
            var hops = 0
            while (true) { // GitHub redirects to its file storage
                conn = (url.openConnection() as HttpURLConnection).apply {
                    instanceFollowRedirects = false; connectTimeout = 15000; readTimeout = 30000
                    setRequestProperty("User-Agent", "XtreamLive-TV")
                }
                val code = conn.responseCode
                if (code in 300..399 && hops++ < 5) { url = URL(url, conn.getHeaderField("Location")); conn.disconnect(); continue }
                if (code !in 200..299) throw Exception("Download failed ($code)")
                break
            }
            val total = conn.contentLengthLong.takeIf { it > 0 } ?: u.sizeBytes
            conn.inputStream.use { input ->
                file.outputStream().use { out ->
                    val buf = ByteArray(64 * 1024)
                    var done = 0L; var last = -1
                    while (true) {
                        val n = input.read(buf); if (n < 0) break
                        out.write(buf, 0, n); done += n
                        val pct = if (total > 0) (done * 100 / total).toInt() else 0
                        if (pct != last) { last = pct; withContext(Dispatchers.Main) { progress(pct) } }
                    }
                }
            }
            conn.disconnect()
        }
        val uri = FileProvider.getUriForFile(ctx, "${ctx.packageName}.files", file)
        ctx.startActivity(Intent(Intent.ACTION_VIEW).apply {
            setDataAndType(uri, "application/vnd.android.package-archive")
            addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_ACTIVITY_NEW_TASK)
        })
    }
}
