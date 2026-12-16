package com.xtreamlive.tv

import android.content.Context
import android.util.Log
import androidx.annotation.OptIn
import androidx.media3.common.C
import androidx.media3.common.MediaItem
import androidx.media3.common.MimeTypes
import androidx.media3.common.PlaybackException
import androidx.media3.common.Player
import androidx.media3.common.VideoSize
import androidx.media3.common.util.UnstableApi
import androidx.media3.datasource.DefaultHttpDataSource
import androidx.media3.exoplayer.DefaultLoadControl
import androidx.media3.exoplayer.DefaultRenderersFactory
import androidx.media3.exoplayer.ExoPlayer
import androidx.media3.exoplayer.source.DefaultMediaSourceFactory
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeoutOrNull

/**
 * Plays a channel with automatic best quality:
 *  - tries the best version first (the one that worked last time if remembered), then the next best…
 *  - per version: MPEG-TS first (lowest delay), HLS (.m3u8) as fallback, within what the account allows;
 *  - versions that failed recently go to the back of the line;
 *  - if a playing stream drops, it reconnects, and after repeated drops moves to the next version.
 * ONE connection only: the old stream is always stopped before another is opened, and nothing else
 * in the app ever opens a stream.
 */
@OptIn(UnstableApi::class)
class PlayerController(
    ctx: Context,
    private val scope: CoroutineScope,
    private val store: Store,
    private val api: () -> XtreamApi,
    private val allowedFormats: () -> List<String>,
) {
    interface Listener {
        fun onStatus(text: String)               // "" = clear
        fun onStarted(group: ChannelGroup, variant: Variant)
        fun onFailed(group: ChannelGroup, message: String)
        fun onVideoSize(width: Int, height: Int)
    }

    var listener: Listener? = null
    var current: ChannelGroup? = null; private set
    var currentVariant: Variant? = null; private set

    val player: ExoPlayer
    private var job: Job? = null
    private var attempt: CompletableDeferred<Boolean>? = null
    private var attemptError: String? = null
    private var currentIndex = 0
    private var playing = false
    private val recentDrops = ArrayList<Long>()

    init {
        val http = DefaultHttpDataSource.Factory()
            .setUserAgent("XtreamLive-TV/1.0")
            .setAllowCrossProtocolRedirects(true)
            .setConnectTimeoutMs(15_000)
            .setReadTimeoutMs(20_000)
        val load = DefaultLoadControl.Builder()
            .setBufferDurationsMs(15_000, 50_000, 1_500, 3_000)
            .build()
        player = ExoPlayer.Builder(ctx, DefaultRenderersFactory(ctx).setEnableDecoderFallback(true))
            .setMediaSourceFactory(DefaultMediaSourceFactory(http))
            .setLoadControl(load)
            .build()
        player.playWhenReady = true
        player.addListener(object : Player.Listener {
            override fun onPlaybackStateChanged(state: Int) {
                if (state == Player.STATE_READY) attempt?.complete(true)
                if (state == Player.STATE_ENDED) {
                    if (attempt != null) { attemptError = "stream ended"; attempt?.complete(false) }
                    else if (playing) onDropped("stream ended")
                }
            }

            override fun onPlayerError(error: PlaybackException) {
                attemptError = error.errorCodeName
                if (attempt != null) attempt?.complete(false)
                else if (playing) onDropped(error.errorCodeName)
            }

            override fun onVideoSizeChanged(videoSize: VideoSize) {
                if (videoSize.width > 0) listener?.onVideoSize(videoSize.width, videoSize.height)
            }
        })
    }

    /** Paused by you (Pause button / remote). The stream stays open; Play continues where it stopped. */
    var paused = false; private set

    fun pause() { if (playing) { paused = true; player.pause() } }
    fun resume() { paused = false; player.play() }

    /** Start a channel. Cancels whatever was starting before. */
    fun play(group: ChannelGroup, startIndex: Int? = null, reconnecting: Boolean = false) {
        paused = false
        job?.cancel()
        job = scope.launch { run(group, startIndex ?: resolveStart(group), reconnecting) }
    }

    fun stop() {
        job?.cancel()
        playing = false
        attempt = null
        player.stop()
        player.clearMediaItems()
    }

    fun release() {
        stop()
        player.release()
    }

    private fun resolveStart(g: ChannelGroup): Int {
        val mem = store.working(g.key) ?: return 0
        val idx = g.variants.indexOfFirst { it.stream.id == mem.first }
        return if (idx >= 0 && !store.isBad(mem.first)) idx else 0
    }

    private fun formatOrder(g: ChannelGroup, v: Variant): List<String> {
        val order = ArrayList<String>()
        store.working(g.key)?.let { if (it.first == v.stream.id) order += it.second }
        store.preferredFormat?.let { order += it }
        order += "ts"; order += "m3u8"
        val allowed = allowedFormats()
        val r = order.distinct().filter { allowed.isEmpty() || it in allowed }
        return r.ifEmpty { listOf("ts") }
    }

    private suspend fun run(g: ChannelGroup, startIndex0: Int, reconnecting: Boolean) {
        current = g
        playing = false
        val startIndex = startIndex0.coerceIn(0, g.variants.size - 1)
        val range = (startIndex until g.variants.size).toList()
        val order = range.filter { !store.isBad(g.variants[it].stream.id) } + range.filter { store.isBad(g.variants[it].stream.id) }
        val first = order.first()

        for (i in order) {
            val v = g.variants[i]
            val tries = if (i == first && reconnecting) 2 else 1
            for (t in 0 until tries) {
                if (t > 0) delay(2000L * t)
                for (fmt in formatOrder(g, v)) {
                    listener?.onStatus(if (reconnecting || t > 0) "Reconnecting…" else "Connecting…")
                    val ok = tryStart(api().streamUrl(v.stream.id, fmt), fmt)
                    Log.i("XtreamLive", "${g.cleanName}: ${if (ok) "started" else "failed"} version ${i + 1}/${g.variants.size} [${v.label}] .$fmt ${attemptError.orEmpty()}")
                    if (ok) {
                        currentIndex = i
                        currentVariant = v
                        playing = true
                        store.setWorking(g.key, v.stream.id, fmt)
                        store.preferredFormat = fmt
                        listener?.onStatus("")
                        listener?.onStarted(g, v)
                        return
                    }
                }
            }
            if (!reconnecting || i != first) store.markBad(v.stream.id)
        }

        player.stop()
        store.forgetWorking(g.key)
        listener?.onStatus("")
        listener?.onFailed(g, "This channel isn't working right now. Try again later or pick another channel.")
    }

    /** Open one stream and wait until it really plays, fails, or 15 seconds pass. */
    private suspend fun tryStart(url: String, fmt: String): Boolean {
        player.stop() // single connection: the old stream is closed first
        val d = CompletableDeferred<Boolean>()
        attemptError = null
        attempt = d
        try {
            val item = MediaItem.Builder()
                .setUri(url)
                .setMimeType(if (fmt == "m3u8") MimeTypes.APPLICATION_M3U8 else MimeTypes.VIDEO_MP2T)
                .setLiveConfiguration(MediaItem.LiveConfiguration.Builder().setTargetOffsetMs(C.TIME_UNSET).build())
                .build()
            player.setMediaItem(item)
            player.prepare()
            player.play()
            val r = withTimeoutOrNull(15_000) { d.await() }
            if (r == null) attemptError = "timed out"
            return r == true
        } finally {
            if (attempt === d) attempt = null // a newer attempt may already be running
        }
    }

    /** A playing stream stopped: reconnect; after 3 drops in 2 minutes, move to the next version. */
    private fun onDropped(why: String) {
        val g = current ?: return
        playing = false
        val now = System.currentTimeMillis()
        recentDrops.removeAll { now - it > 120_000 }
        recentDrops += now
        Log.i("XtreamLive", "${g.cleanName}: dropped ($why)")
        if (recentDrops.size >= 3 && currentIndex + 1 < g.variants.size) {
            recentDrops.clear()
            currentVariant?.let { store.markBad(it.stream.id) }
            play(g, currentIndex + 1, reconnecting = true)
        } else {
            play(g, currentIndex, reconnecting = true)
        }
    }

    /** Watchdog: a stream stuck buffering for 20 s counts as dropped. */
    fun startWatchdog() {
        scope.launch {
            var bufferingSince = 0L
            while (isActive) {
                delay(2000)
                if (playing && player.playbackState == Player.STATE_BUFFERING) {
                    if (bufferingSince == 0L) bufferingSince = System.currentTimeMillis()
                    else if (System.currentTimeMillis() - bufferingSince > 20_000) { bufferingSince = 0; onDropped("stalled") }
                } else bufferingSince = 0
            }
        }
    }
}
