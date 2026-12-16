package com.xtreamlive.tv

import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.os.Handler
import android.os.Looper
import android.util.LruCache
import android.widget.ImageView
import java.io.File
import java.net.HttpURLConnection
import java.net.URL
import java.security.MessageDigest
import java.util.concurrent.LinkedBlockingDeque
import java.util.concurrent.ThreadPoolExecutor
import java.util.concurrent.TimeUnit

/**
 * Small logo loader: memory + disk cache, 4 download threads.
 * Newest requests go first (the rows on screen now), and rows that scrolled away are skipped.
 */
object ImageLoader {
    private val cache = object : LruCache<String, Bitmap>(24 * 1024 * 1024) {
        override fun sizeOf(key: String, value: Bitmap) = value.byteCount
    }
    private val failed = HashSet<String>()
    private val main = Handler(Looper.getMainLooper())
    private var diskDir: File? = null

    private class LifoQueue : LinkedBlockingDeque<Runnable>() {
        override fun offer(e: Runnable) = offerFirst(e)
    }
    private val pool = ThreadPoolExecutor(4, 4, 30, TimeUnit.SECONDS, LifoQueue())

    fun init(ctx: Context) {
        diskDir = File(ctx.cacheDir, "logos").apply { mkdirs() }
    }

    /** onDone(true) when a logo is shown, (false) when there is none, so the caller can show initials. */
    fun load(view: ImageView, url: String?, onDone: ((Boolean) -> Unit)? = null) {
        view.tag = url
        if (url.isNullOrEmpty() || url in failed) { view.setImageDrawable(null); onDone?.invoke(false); return }
        cache.get(url)?.let { view.setImageBitmap(it); onDone?.invoke(true); return }
        view.setImageDrawable(null)
        onDone?.invoke(false)
        pool.execute {
            if (view.tag != url) return@execute            // row was reused for another channel: skip
            val bmp = cache.get(url) ?: fromDisk(url) ?: fetch(url)
            main.post {
                if (bmp == null) failed += url else cache.put(url, bmp)
                if (view.tag == url && bmp != null) { view.setImageBitmap(bmp); onDone?.invoke(true) }
            }
        }
    }

    private fun diskFile(url: String): File? = diskDir?.let { dir ->
        val h = MessageDigest.getInstance("SHA-1").digest(url.toByteArray()).joinToString("") { "%02x".format(it) }
        File(dir, h)
    }

    private fun fromDisk(url: String): Bitmap? = try {
        diskFile(url)?.takeIf { it.exists() }?.let { BitmapFactory.decodeFile(it.path) }
    } catch (_: Exception) { null }

    private fun fetch(url: String): Bitmap? = try {
        val c = (URL(url).openConnection() as HttpURLConnection).apply {
            connectTimeout = 8000; readTimeout = 10000; instanceFollowRedirects = true
            setRequestProperty("User-Agent", "XtreamLive-TV/1.0")
        }
        val bytes = c.inputStream.use { it.readBytes() }
        c.disconnect()
        val o = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        BitmapFactory.decodeByteArray(bytes, 0, bytes.size, o)
        var sample = 1
        while (o.outWidth / (sample * 2) >= 160 && o.outHeight / (sample * 2) >= 90) sample *= 2
        val bmp = BitmapFactory.decodeByteArray(bytes, 0, bytes.size, BitmapFactory.Options().apply { inSampleSize = sample })
        // Keep a small copy on disk so logos show instantly next time.
        if (bmp != null) diskFile(url)?.outputStream()?.use { bmp.compress(Bitmap.CompressFormat.PNG, 100, it) }
        bmp
    } catch (_: Exception) { null }
}
