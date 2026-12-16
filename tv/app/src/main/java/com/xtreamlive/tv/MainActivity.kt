package com.xtreamlive.tv

import android.app.Activity
import android.app.AlertDialog
import android.content.Intent
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.provider.Settings
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import android.text.InputType
import android.view.inputmethod.EditorInfo
import android.widget.EditText
import androidx.media3.common.C
import androidx.media3.common.TrackSelectionOverride
import androidx.media3.common.util.UnstableApi
import androidx.media3.ui.AspectRatioFrameLayout
import android.view.Gravity
import android.view.KeyEvent
import android.view.ViewGroup
import android.view.View
import android.view.WindowManager
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.ProgressBar
import android.widget.TextView
import androidx.media3.ui.PlayerView
import androidx.recyclerview.widget.LinearLayoutManager
import androidx.recyclerview.widget.RecyclerView
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.MainScope
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.text.DateFormat
import java.util.Date

/**
 * The TV screen: full-screen live video, a channel browser (OK), an info banner, all driven by the remote.
 *   OK            open the channel list            CH+/▲  next channel     CH−/▼  previous channel
 *   ◀             back to the previous channel     ▶      channel info     0-9    type a channel number
 *   Back          close the list / press twice to exit                     ☰ / Settings row: settings
 */
class MainActivity : Activity(), PlayerController.Listener {
    private val scope = MainScope()
    private val ui = Handler(Looper.getMainLooper())
    private lateinit var store: Store
    private lateinit var api: XtreamApi
    private var account: Account? = null
    private lateinit var pc: PlayerController

    private var allGroups: List<ChannelGroup> = emptyList()
    private var visible: List<ChannelGroup> = emptyList()       // after the country filter
    private var categories: List<Category> = emptyList()
    private var byKey: Map<String, ChannelGroup> = emptyMap()
    private var playContext: List<ChannelGroup> = emptyList()  // what CH+/CH− walk through
    private var contextCat = ALL
    private var previous: ChannelGroup? = null
    private var stoppedInBackground = false
    private var backPressedAt = 0L
    private var digits = ""

    private lateinit var playerView: PlayerView
    private lateinit var status: TextView
    private lateinit var digitsView: TextView
    private lateinit var toast: TextView
    private lateinit var banner: LinearLayout
    private lateinit var controls: LinearLayout
    private lateinit var sports: SportsPanel
    private var searchQuery = ""
    private var searchResults: List<ChannelGroup> = emptyList()
    private lateinit var browser: LinearLayout
    private lateinit var catList: RecyclerView
    private lateinit var chList: RecyclerView
    private lateinit var listTitle: TextView
    private lateinit var catAdapter: CategoryAdapter
    private lateinit var chAdapter: ChannelAdapter

    companion object {
        const val FAV = "__fav"
        const val ALL = "__all"
        const val SETTINGS = "__settings"
        const val SEARCH = "__search"
        const val SPORTS = "__sports"
        const val RECENT = "__recent"
        /** Rows that open something instead of showing channels. */
        val ACTION_ROWS = setOf(SETTINGS, SPORTS)
    }

    // ------------------------------------------------------------------ start

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        store = Store(this)
        if (!store.hasLogin) { openLogin(null); return }
        window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        setContentView(R.layout.activity_main)

        playerView = findViewById(R.id.playerView)
        status = findViewById(R.id.status)
        digitsView = findViewById(R.id.digits)
        toast = findViewById(R.id.toast)
        banner = findViewById(R.id.banner)
        browser = findViewById(R.id.browser)
        catList = findViewById(R.id.categories)
        chList = findViewById(R.id.channels)
        listTitle = findViewById(R.id.listTitle)

        api = XtreamApi(store.server, store.username, store.password!!)
        pc = PlayerController(this, scope, store, { api }, { account?.allowedFormats ?: emptyList() })
        pc.listener = this
        playerView.player = pc.player
        pc.startWatchdog()
        controls = findViewById(R.id.controls)
        setupControls()
        sports = SportsPanel(findViewById(R.id.sports), scope, store, { visible },
            { g -> contextCat = g.categoryId; playContext = channelsFor(g.categoryId); watch(g) }, { dialog() })

        // Only switch the channel list when YOU move in the categories (▲/▼). Android sometimes gives a
        // category row focus on its own when the list opens; that must not change the category.
        catAdapter = CategoryAdapter(onFocus = { c ->
            if (c.id !in ACTION_ROWS && SystemClock.uptimeMillis() - lastNavKeyAt < 700) scheduleShowCategory(c.id)
        }, onClick = { c ->
            when (c.id) {
                SETTINGS -> showSettings()
                SPORTS -> { hideBrowser(); sports.show() }
                SEARCH -> showSearch()
                else -> { showCategory(c.id); focusFirstChannel() }
            }
        })
        chAdapter = ChannelAdapter(onClick = { g -> watchFromList(g) }, onLongClick = { g -> onChannelHold(g) })
        ImageLoader.init(this)
        catList.layoutManager = TvLayoutManager(this)
        catList.adapter = catAdapter
        chList.layoutManager = TvLayoutManager(this)
        chList.adapter = chAdapter
        catList.setHasFixedSize(true)
        chList.setHasFixedSize(true)
        chList.setItemViewCacheSize(12)
        catList.itemAnimator = null
        chList.itemAnimator = null

        scope.launch { startup() }
        scope.launch { clockLoop() }
        scope.launch { delay(20_000); quietUpdateCheck() }
    }

    private suspend fun startup() {
        // 0. The channel you were watching starts right away; the full list is read while it plays.
        val last = withContext(Dispatchers.IO) { store.loadLastGroup() }
        if (last != null && pc.current == null) {
            contextCat = store.lastCategory ?: ALL
            store.lastChannel = last.key
            showBanner(last, null)
            pc.play(last)
        }
        // 1. Cached list: shows without waiting for the server.
        val cached = withContext(Dispatchers.IO) { store.loadCache() }
        if (cached != null) {
            applyLists(cached.first, cached.second)
            listsReady = true
            resumeLastChannel()
        } else if (pc.current == null) showStatus("Loading channels…")

        // 2. Check the login and refresh the list in the background.
        try {
            account = api.login()
            updateAccountText()
            if (cached == null || store.cacheAgeMs > 6 * 3600 * 1000L) {
                val cats = api.categoriesJson()
                val streams = api.streamsJson()
                withContext(Dispatchers.IO) { store.saveCache(cats, streams) }
                applyLists(cats, streams)
                listsReady = true
                if (cached == null) { if (pc.current == null) showStatus(""); resumeLastChannel() }
            }
        } catch (e: XtreamException) {
            if (e.isAccountProblem) { openLogin(e.message); return }
            if (cached == null) showStatus(e.message ?: "Can't reach the server.")
        } catch (e: Exception) {
            if (cached == null) showStatus("Couldn't load channels: ${e.message}")
        }
        if (store.countries == null && allGroups.isNotEmpty()) chooseCountries(firstTime = true)
    }

    private suspend fun applyLists(catsJson: String, streamsJson: String) {
        val (cats, groups) = withContext(Dispatchers.Default) {
            val c = Parse.categories(catsJson)
            c to ChannelGrouper.group(Parse.streams(streamsJson), c)
        }
        categories = cats
        allGroups = groups
        byKey = groups.associateBy { it.key }
        val favs = store.favorites
        groups.forEach { it.isFavorite = it.key in favs }
        applyFilter()
    }

    private fun applyFilter() {
        val chosen = store.countries
        visible = if (chosen.isNullOrEmpty()) allGroups else allGroups.filter { it.country in chosen }
        val counts = visible.groupingBy { it.categoryId }.eachCount()
        val items = ArrayList<CatItem>()
        items += CatItem(SETTINGS, "⚙  Settings", -1)   // first row: easy to reach (the remote's ≡ key opens the TV's own menu)
        if (searchQuery.isNotEmpty()) searchResults = search(searchQuery)
        items += searchItem()
        items += CatItem(SPORTS, "🏆  Sports Center", -1)
        items += CatItem(FAV, "★  Favorites", visible.count { it.isFavorite })
        items += CatItem(RECENT, "🕘  Recent", recentChannels().size)
        items += CatItem(ALL, "All channels", visible.size)
        categories.filter { (counts[it.id] ?: 0) > 0 }.forEach { items += CatItem(it.id, it.name, counts[it.id]!!) }
        catAdapter.items = items
        playContext = channelsFor(contextCat)
        if (browser.visibility == View.VISIBLE) showCategory(catAdapter.activeId ?: contextCat)
    }

    private fun channelsFor(catId: String): List<ChannelGroup> = when (catId) {
        FAV -> { val shown = visible.associateBy { it.key }; store.favOrder.mapNotNull { shown[it] } }
        RECENT -> recentChannels()
        ALL -> visible
        SEARCH -> searchResults
        else -> visible.filter { it.categoryId == catId }
    }

    private fun recentChannels(): List<ChannelGroup> = store.recent.mapNotNull { byKey[it] }

    private fun resumeLastChannel() {
        if (pc.current != null) return
        contextCat = store.lastCategory ?: ALL
        playContext = channelsFor(contextCat).ifEmpty { visible }
        val g = store.lastChannel?.let { byKey[it] } ?: playContext.firstOrNull()
        if (g != null) watch(g) else openBrowser()
    }

    // ------------------------------------------------------------------ watching

    private fun watch(g: ChannelGroup) {
        if (pc.current?.key != g.key) previous = pc.current
        store.lastChannel = g.key
        store.saveLastGroup(g)
        store.addRecent(g.key)
        asleep = false
        if (listsReady) catAdapter.items = catAdapter.items.map { if (it.id == RECENT) it.copy(count = recentChannels().size) else it }
        store.lastCategory = contextCat
        chAdapter.playingKey = g.key
        showBanner(g, null)
        pc.play(g)
    }

    private fun watchFromList(g: ChannelGroup) {
        val cat = catAdapter.activeId ?: ALL
        contextCat = cat
        playContext = channelsFor(cat)
        hideBrowser()
        if (pc.current?.key == g.key && pc.currentVariant != null) { showBanner(g, pc.currentVariant); return }
        watch(g)
    }

    private fun zap(step: Int) {
        val list = playContext.ifEmpty { visible }
        if (list.isEmpty()) return
        val i = list.indexOfFirst { it.key == pc.current?.key }
        val next = if (i < 0) 0 else Math.floorMod(i + step, list.size)
        watch(list[next])
    }

    override fun onStatus(text: String) = showStatus(text)

    override fun onStarted(group: ChannelGroup, variant: Variant) {
        showBanner(group, variant)
        loadGuide(group, variant)
    }

    override fun onFailed(group: ChannelGroup, message: String) = showStatus("${group.cleanName}\n$message")

    override fun onVideoSize(width: Int, height: Int) {
        findViewById<TextView>(R.id.bInfo).text = resolution(height)
    }

    private fun resolution(h: Int) = when {
        h >= 2000 -> "4K"; h >= 1000 -> "1080p"; h >= 700 -> "720p"; h > 0 -> "${h}p"; else -> ""
    }

    // ------------------------------------------------------------------ banner + guide

    private val hideBannerRunnable = Runnable { hideBanner() }

    private fun hideBanner() {
        banner.visibility = View.GONE
        controls.visibility = View.GONE
    }

    private fun showBanner(g: ChannelGroup, v: Variant?) {
        val pos = playContext.indexOfFirst { it.key == g.key }
        findViewById<TextView>(R.id.bNumber).text = if (pos >= 0) (pos + 1).toString() else ""
        findViewById<TextView>(R.id.bName).text = g.cleanName
        findViewById<TextView>(R.id.bQuality).apply {
            text = (v?.label ?: g.bestLabel); visibility = if (text.isEmpty()) View.GONE else View.VISIBLE
        }
        findViewById<TextView>(R.id.bLive).visibility = if (v != null) View.VISIBLE else View.GONE
        if (pc.current?.key != g.key || v == null) {
            findViewById<TextView>(R.id.bNow).text = g.categoryName
            findViewById<TextView>(R.id.bNext).text = ""
            findViewById<ProgressBar>(R.id.bProgress).visibility = View.INVISIBLE
            findViewById<TextView>(R.id.bInfo).text = ""
        }
        ImageLoader.load(findViewById<ImageView>(R.id.bLogo), g.icon)
        banner.visibility = View.VISIBLE
        ui.removeCallbacks(hideBannerRunnable)
        ui.postDelayed(hideBannerRunnable, 6000)
    }

    private fun loadGuide(g: ChannelGroup, v: Variant) {
        scope.launch {
            val items = try { api.shortEpg(v.stream.id, 3) } catch (_: Exception) { emptyList() }
            if (pc.current?.key != g.key) return@launch
            val now = System.currentTimeMillis()
            val cur = items.firstOrNull { it.startMs <= now && it.endMs > now }
            val next = items.firstOrNull { it.startMs >= (cur?.endMs ?: now) }
            val tf = DateFormat.getTimeInstance(DateFormat.SHORT)
            val bar = findViewById<ProgressBar>(R.id.bProgress)
            if (cur != null) {
                findViewById<TextView>(R.id.bNow).text = "${tf.format(Date(cur.startMs))}–${tf.format(Date(cur.endMs))}   ${cur.title}"
                bar.progress = ((now - cur.startMs) * 1000 / (cur.endMs - cur.startMs).coerceAtLeast(1)).toInt()
                bar.visibility = View.VISIBLE
            } else {
                findViewById<TextView>(R.id.bNow).text = g.categoryName
                bar.visibility = View.INVISIBLE
            }
            findViewById<TextView>(R.id.bNext).text = next?.let { "Next  ${tf.format(Date(it.startMs))}   ${it.title}" } ?: ""
            if (browser.visibility == View.VISIBLE) updatePreviewText()
        }
    }

    private suspend fun clockLoop() {
        val tf = DateFormat.getTimeInstance(DateFormat.SHORT)
        while (true) {
            findViewById<TextView>(R.id.bClock)?.text = tf.format(Date())
            delay(15_000)
        }
    }

    private fun updateAccountText() {
        val a = account ?: return
        val exp = a.expiresUtcMs?.let { "Expires " + DateFormat.getDateInstance(DateFormat.MEDIUM).format(Date(it)) } ?: "No expiry"
        findViewById<TextView>(R.id.accountText).text = "$exp · ${a.maxConnections} connection${if (a.maxConnections == 1) "" else "s"}"
    }

    // ------------------------------------------------------------------ channel browser

    private var listsReady = false

    private fun openBrowser() {
        if (!listsReady) { showToast("Loading channel list…"); return }
        hideBanner()
        ui.removeCallbacks(pendingCategory); pendingCatId = null
        lastNavKeyAt = 0L
        showBrowserPanel()
        val cat = if (catAdapter.items.any { it.id == contextCat }) contextCat else ALL
        showCategory(cat)
        val catPos = catAdapter.items.indexOfFirst { it.id == cat }
        catList.scrollToPosition(catPos.coerceAtLeast(0))
        focusChannel(playingIndex().coerceAtLeast(0))
    }

    private fun playingIndex(): Int {
        val key = pc.current?.key ?: store.lastChannel
        return chAdapter.items.indexOfFirst { it.key == key }
    }

    /** ◀ from the channels goes to the category being shown (not whichever row is at the same height). */
    private fun focusActiveCategory(tries: Int = 0) {
        val pos = catAdapter.items.indexOfFirst { it.id == catAdapter.activeId }.coerceAtLeast(0)
        if (tries == 0) catList.scrollToPosition(pos)
        catList.post {
            val v = catList.findViewHolderForAdapterPosition(pos)?.itemView
            if (v != null) v.requestFocus() else if (tries < 15) focusActiveCategory(tries + 1)
        }
    }

    private fun hideBrowser() {
        browser.visibility = View.GONE
        ui.removeCallbacks(pendingCategory)
        movePlayerTo(null)
    }

    /** The list fills the screen; the playing video shrinks into the preview box on the right. */
    private fun showBrowserPanel() {
        browser.visibility = View.VISIBLE
        updatePreviewText()
        val box = findViewById<View>(R.id.previewBox)
        box.post {
            val h = box.width * 9 / 16
            if (h > 0 && box.layoutParams.height != h) {
                box.layoutParams.height = h; box.requestLayout()
                box.post { if (browser.visibility == View.VISIBLE) movePlayerTo(box) }
            } else if (browser.visibility == View.VISIBLE) movePlayerTo(box)
        }
    }

    /** null = full screen again. */
    private fun movePlayerTo(box: View?) {
        val lp = playerView.layoutParams as android.widget.FrameLayout.LayoutParams
        if (box == null) {
            lp.width = ViewGroup.LayoutParams.MATCH_PARENT; lp.height = ViewGroup.LayoutParams.MATCH_PARENT
            lp.leftMargin = 0; lp.topMargin = 0; lp.gravity = Gravity.NO_GRAVITY
        } else {
            val b = IntArray(2); val r = IntArray(2)
            box.getLocationInWindow(b); (playerView.parent as View).getLocationInWindow(r)
            val inset = (2 * resources.displayMetrics.density).toInt()
            lp.width = box.width - 2 * inset; lp.height = box.height - 2 * inset
            lp.leftMargin = b[0] - r[0] + inset; lp.topMargin = b[1] - r[1] + inset
            lp.gravity = Gravity.TOP or Gravity.START
        }
        playerView.layoutParams = lp
    }

    private fun updatePreviewText() {
        val g = pc.current
        findViewById<TextView>(R.id.previewName).text = g?.cleanName ?: ""
        findViewById<TextView>(R.id.previewNow).text = if (g == null) "" else findViewById<TextView>(R.id.bNow).text
        findViewById<TextView>(R.id.previewNext).text = if (g == null) "" else findViewById<TextView>(R.id.bNext).text
    }

    private var pendingCatId: String? = null
    private val pendingCategory = Runnable { pendingCatId?.let { if (it != catAdapter.activeId) showCategory(it) } }

    private fun scheduleShowCategory(id: String) {
        pendingCatId = id
        ui.removeCallbacks(pendingCategory)
        ui.postDelayed(pendingCategory, 220)
    }

    private fun showCategory(id: String) {
        catAdapter.activeId = id
        val list = channelsFor(id)
        chAdapter.items = list
        chAdapter.playingKey = pc.current?.key
        val name = catAdapter.items.firstOrNull { it.id == id }?.name?.trim('★', ' ') ?: ""
        listTitle.text = when {
            list.isEmpty() && id == FAV -> "Favorites — hold OK on a channel to add it"
            id == SEARCH && searchQuery.isEmpty() -> "Search — press OK to type or say a channel name"
            id == SEARCH -> "Search: “$searchQuery”  ·  ${list.size}"
            else -> "$name  ·  ${list.size}"
        }
        chList.scrollToPosition(0)
    }

    /** Highlights channel row i, centered. The list may still be drawing after it opens, so wait for the row. */
    private fun focusChannel(i: Int, tries: Int = 0) {
        if (chAdapter.itemCount == 0) { if (!catList.hasFocus()) focusActiveCategory(); return }
        if (tries == 0) {
            val row = (68 * resources.displayMetrics.density).toInt()
            (chList.layoutManager as LinearLayoutManager).scrollToPositionWithOffset(i, ((chList.height - row) / 2).coerceAtLeast(0))
        }
        chList.post {
            val v = if (chList.hasPendingAdapterUpdates()) null else chList.findViewHolderForAdapterPosition(i)?.itemView
            when {
                v != null -> v.requestFocus()
                tries < 15 -> focusChannel(i, tries + 1)
                else -> chList.getChildAt(0)?.requestFocus()
            }
        }
    }

    private fun focusFirstChannel() = focusChannel(0)

    /** Hold OK on a channel: in Favorites it opens the arrange menu, elsewhere it adds/removes the favorite. */
    private fun onChannelHold(g: ChannelGroup) {
        if (catAdapter.activeId != FAV) { toggleFavorite(g); return }
        val order = store.favOrder.toMutableList()
        val i = order.indexOf(g.key)
        if (i < 0) { toggleFavorite(g); return }
        dialog().setTitle(g.cleanName)
            .setItems(arrayOf("▲  Move up", "▼  Move down", "⤒  Move to the top", "⤓  Move to the bottom", "Remove from favorites")) { _, which ->
                if (which == 4) { toggleFavorite(g); return@setItems }
                order.removeAt(i)
                val to = when (which) { 0 -> (i - 1).coerceAtLeast(0); 1 -> (i + 1).coerceAtMost(order.size); 2 -> 0; else -> order.size }
                order.add(to, g.key)
                store.favOrder = order
                showCategory(FAV)
                if (contextCat == FAV) playContext = channelsFor(FAV)
                focusChannel(chAdapter.items.indexOfFirst { it.key == g.key }.coerceAtLeast(0))
            }.show()
    }

    private fun toggleFavorite(g: ChannelGroup) {
        g.isFavorite = !g.isFavorite
        store.favorites = if (g.isFavorite) store.favorites + g.key else store.favorites - g.key
        showToast(if (g.isFavorite) "★  Added ${g.cleanName} to favorites" else "Removed ${g.cleanName} from favorites")
        val pos = chAdapter.items.indexOf(g)
        if (catAdapter.activeId == FAV) showCategory(FAV) else if (pos >= 0) chAdapter.notifyItemChanged(pos)
        catAdapter.items = catAdapter.items.map { if (it.id == FAV) it.copy(count = visible.count { c -> c.isFavorite }) else it }
    }

    // ------------------------------------------------------------------ remote control

    override fun dispatchKeyEvent(event: KeyEvent): Boolean {
        if (event.keyCode == KeyEvent.KEYCODE_DPAD_UP || event.keyCode == KeyEvent.KEYCODE_DPAD_DOWN) {
            TvLayoutManager.fast = event.action == KeyEvent.ACTION_DOWN && event.repeatCount > 0
            if (event.action == KeyEvent.ACTION_DOWN && browser.visibility == View.VISIBLE) lastNavKeyAt = SystemClock.uptimeMillis()
        }
        // Sports Center open: its own keys, everything else moves around inside it.
        if (sports.isVisible) {
            if (sports.handleKey(event)) return true
            return super.dispatchKeyEvent(event)
        }
        // After the sleep timer stopped playback: OK (or any arrow) starts watching again.
        if (asleep && event.action == KeyEvent.ACTION_DOWN && browser.visibility != View.VISIBLE &&
            (isOk(event.keyCode) || event.keyCode in KeyEvent.KEYCODE_DPAD_UP..KeyEvent.KEYCODE_DPAD_RIGHT)) {
            wakeUp(); return true
        }
        // Remote's media and search keys work everywhere.
        if (event.action == KeyEvent.ACTION_DOWN && event.repeatCount == 0) when (event.keyCode) {
            KeyEvent.KEYCODE_MEDIA_PLAY_PAUSE -> { togglePause(); return true }
            KeyEvent.KEYCODE_MEDIA_PLAY -> { if (pc.paused) togglePause(); return true }
            KeyEvent.KEYCODE_MEDIA_PAUSE -> { if (!pc.paused) togglePause(); return true }
            KeyEvent.KEYCODE_SEARCH -> { showSearch(); return true }
        }
        // Media controls showing: ◀ ▶ OK use the buttons, Back closes them, ▲ ▼ close them and change channel.
        if (controls.visibility == View.VISIBLE && browser.visibility != View.VISIBLE) {
            when (event.keyCode) {
                KeyEvent.KEYCODE_BACK -> { if (event.action == KeyEvent.ACTION_DOWN) hideBanner(); return true }
                KeyEvent.KEYCODE_DPAD_LEFT, KeyEvent.KEYCODE_DPAD_RIGHT,
                KeyEvent.KEYCODE_DPAD_CENTER, KeyEvent.KEYCODE_ENTER, KeyEvent.KEYCODE_NUMPAD_ENTER -> {
                    keepControlsOpen(); return super.dispatchKeyEvent(event)
                }
                else -> if (event.action == KeyEvent.ACTION_DOWN) hideBanner()
            }
        }
        // While watching: tap OK = channel list, hold OK = Settings.
        if (browser.visibility != View.VISIBLE && isOk(event.keyCode) && digits.isEmpty()) {
            if (event.action == KeyEvent.ACTION_DOWN) {
                if (event.repeatCount == 0) { okHeld = false; okDownAt = event.eventTime }
                else if (!okHeld && event.eventTime - okDownAt > 700) { okHeld = true; showSettings() }
            } else if (event.action == KeyEvent.ACTION_UP && okDownAt != 0L) {
                if (!okHeld) openBrowser()
                okDownAt = 0L
            }
            return true
        }
        if (browser.visibility == View.VISIBLE || event.action != KeyEvent.ACTION_DOWN) {
            if (browser.visibility == View.VISIBLE && event.action == KeyEvent.ACTION_DOWN) {
                when (event.keyCode) {
                    KeyEvent.KEYCODE_BACK -> { hideBrowser(); return true }
                    KeyEvent.KEYCODE_DPAD_LEFT -> if (chList.hasFocus()) { focusActiveCategory(); return true }
                    KeyEvent.KEYCODE_DPAD_RIGHT -> if (catList.hasFocus()) {
                        // Show the category you're on now (skip the short delay), then go to your channel or the first one.
                        ui.removeCallbacks(pendingCategory)
                        pendingCatId?.let { if (it !in ACTION_ROWS && it != catAdapter.activeId) showCategory(it) }
                        focusChannel(playingIndex().coerceAtLeast(0)); return true
                    }
                }
            }
            return super.dispatchKeyEvent(event)
        }
        when (event.keyCode) {
            KeyEvent.KEYCODE_DPAD_CENTER, KeyEvent.KEYCODE_ENTER, KeyEvent.KEYCODE_NUMPAD_ENTER -> {
                if (digits.isNotEmpty()) commitDigits() else openBrowser(); return true
            }
            // Arrows follow the list on screen: ▲ = the channel above, ▼ = the one below.
            // CH+ / CH− work like a normal TV: CH+ = next number.
            KeyEvent.KEYCODE_DPAD_UP, KeyEvent.KEYCODE_CHANNEL_DOWN -> { zap(-1); return true }
            KeyEvent.KEYCODE_DPAD_DOWN, KeyEvent.KEYCODE_CHANNEL_UP -> { zap(+1); return true }
            KeyEvent.KEYCODE_DPAD_LEFT, KeyEvent.KEYCODE_LAST_CHANNEL -> { previous?.let { watch(it) }; return true }
            KeyEvent.KEYCODE_DPAD_RIGHT, KeyEvent.KEYCODE_INFO, KeyEvent.KEYCODE_GUIDE -> { showControls(); return true }
            KeyEvent.KEYCODE_MENU, KeyEvent.KEYCODE_SETTINGS -> { showSettings(); return true }
            KeyEvent.KEYCODE_BACK -> {
                when {
                    digits.isNotEmpty() -> { digits = ""; digitsView.visibility = View.GONE }
                    banner.visibility == View.VISIBLE -> hideBanner()
                    else -> confirmExit()
                }
                return true
            }
        }
        val d = event.keyCode - KeyEvent.KEYCODE_0
        if (d in 0..9 || event.keyCode in KeyEvent.KEYCODE_NUMPAD_0..KeyEvent.KEYCODE_NUMPAD_9) {
            val digit = if (d in 0..9) d else event.keyCode - KeyEvent.KEYCODE_NUMPAD_0
            if (digits.length < 4) digits += digit
            digitsView.text = digits
            digitsView.visibility = View.VISIBLE
            ui.removeCallbacks(commitDigitsRunnable)
            ui.postDelayed(commitDigitsRunnable, 1600)
            return true
        }
        return super.dispatchKeyEvent(event)
    }

    // ------------------------------------------------------------------ media controls

    private val sizeNames = arrayOf("Fit", "Zoom", "Stretch")

    @androidx.annotation.OptIn(UnstableApi::class)
    private fun applyPictureSize() {
        playerView.resizeMode = when (store.pictureSize) {
            1 -> AspectRatioFrameLayout.RESIZE_MODE_ZOOM
            2 -> AspectRatioFrameLayout.RESIZE_MODE_FILL
            else -> AspectRatioFrameLayout.RESIZE_MODE_FIT
        }
        findViewById<TextView>(R.id.cSize).text = "Picture: ${sizeNames[store.pictureSize.coerceIn(0, 2)]}"
    }

    private fun setupControls() {
        applyPictureSize()
        findViewById<View>(R.id.cPlay).setOnClickListener { togglePause() }
        findViewById<View>(R.id.cLive).setOnClickListener {
            pc.current?.let { g -> showToast("Back to live"); pc.play(g) }
            updatePlayButton()
        }
        findViewById<View>(R.id.cAudio).setOnClickListener { chooseTrack(C.TRACK_TYPE_AUDIO) }
        findViewById<View>(R.id.cSubs).setOnClickListener { chooseTrack(C.TRACK_TYPE_TEXT) }
        findViewById<View>(R.id.cSize).setOnClickListener {
            store.pictureSize = (store.pictureSize + 1) % 3
            applyPictureSize()
        }
        findViewById<View>(R.id.cList).setOnClickListener { openBrowser() }
    }

    /** ▶ / Info while watching: channel info + the controls row, Pause/Play focused. */
    private fun showControls() {
        val g = pc.current ?: return
        showBanner(g, pc.currentVariant)
        pc.currentVariant?.let { loadGuide(g, it) }
        updatePlayButton()
        controls.visibility = View.VISIBLE
        findViewById<View>(R.id.cPlay).requestFocus()
        keepControlsOpen()
    }

    private fun keepControlsOpen() {
        ui.removeCallbacks(hideBannerRunnable)
        ui.postDelayed(hideBannerRunnable, 10_000)
    }

    private fun updatePlayButton() {
        findViewById<TextView>(R.id.cPlay).text = if (pc.paused) "▶  Play" else "❚❚  Pause"
    }

    private fun togglePause() {
        if (pc.current == null) return
        if (pc.paused) { pc.resume(); showStatus("") } else { pc.pause(); showStatus("Paused · press Play to continue") }
        updatePlayButton()
    }

    /** Audio language or subtitles: lists what the channel offers right now. */
    private fun chooseTrack(type: Int) {
        val player = pc.player
        val groups = player.currentTracks.groups.filter { it.type == type && it.isSupported }
        val choices = ArrayList<Pair<String, (() -> Unit)>>()
        if (type == C.TRACK_TYPE_TEXT) choices += "Off" to {
            player.trackSelectionParameters = player.trackSelectionParameters.buildUpon()
                .setTrackTypeDisabled(C.TRACK_TYPE_TEXT, true).build()
        }
        var selected = if (type == C.TRACK_TYPE_TEXT && groups.none { it.isSelected }) 0 else -1
        for (g in groups) for (i in 0 until g.length) {
            if (!g.isTrackSupported(i)) continue
            val f = g.getTrackFormat(i)
            val lang = f.language?.takeIf { it.isNotBlank() && it != "und" }?.let { java.util.Locale(it).displayLanguage }
            var label = listOfNotNull(f.label, lang).distinct().joinToString(" · ").ifEmpty { "Track ${choices.size + 1}" }
            if (type == C.TRACK_TYPE_AUDIO && f.channelCount > 2) label += "  (${f.channelCount}ch)"
            if (g.isTrackSelected(i)) selected = choices.size
            choices += label to {
                player.trackSelectionParameters = player.trackSelectionParameters.buildUpon()
                    .setTrackTypeDisabled(type, false)
                    .setOverrideForType(TrackSelectionOverride(g.mediaTrackGroup, i)).build()
            }
        }
        val what = if (type == C.TRACK_TYPE_AUDIO) "Audio" else "Subtitles"
        if (choices.isEmpty() || (type == C.TRACK_TYPE_TEXT && choices.size == 1)) {
            showToast("This channel has no ${what.lowercase()} to choose from"); return
        }
        dialog().setTitle(what)
            .setSingleChoiceItems(choices.map { it.first }.toTypedArray(), selected) { d, which ->
                choices[which].second(); d.dismiss()
            }.show()
    }

    // ------------------------------------------------------------------ search

    private fun searchItem() = CatItem(
        SEARCH, if (searchQuery.isEmpty()) "🔍  Search" else "🔍  “$searchQuery”", if (searchQuery.isEmpty()) -1 else searchResults.size,
    )

    private fun norm(s: String) = s.lowercase().replace(Regex("[^\\p{L}\\p{N}]+"), " ").trim()

    /** Every word you typed must appear in the channel name ("bein 2" finds "beIN Sports 2"). */
    private fun search(q: String): List<ChannelGroup> {
        val words = norm(q).split(' ').filter { it.isNotEmpty() }
        if (words.isEmpty()) return emptyList()
        return visible.filter { g -> val n = norm(g.cleanName); words.all { n.contains(it) } }
    }

    private fun showSearch() {
        val input = EditText(this).apply {
            setSingleLine(); hint = "Channel name"; setText(searchQuery); selectAll()
            inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS
            imeOptions = EditorInfo.IME_ACTION_SEARCH
        }
        val box = android.widget.FrameLayout(this).apply {
            val pad = (24 * resources.displayMetrics.density).toInt()
            setPadding(pad, pad / 2, pad, 0); addView(input)
        }
        val d = dialog().setTitle("Search channels").setView(box)
            .setPositiveButton("Search") { _, _ -> runSearch(input.text.toString()) }
            .setNegativeButton("Cancel", null).create()
        input.setOnEditorActionListener { _, action, _ ->
            if (action == EditorInfo.IME_ACTION_SEARCH || action == EditorInfo.IME_ACTION_DONE) {
                d.dismiss(); runSearch(input.text.toString()); true
            } else false
        }
        d.window?.setSoftInputMode(WindowManager.LayoutParams.SOFT_INPUT_STATE_ALWAYS_VISIBLE)
        d.show()
        input.requestFocus()
    }

    private fun runSearch(text: String) {
        searchQuery = text.trim()
        searchResults = search(searchQuery)
        catAdapter.items = catAdapter.items.map { if (it.id == SEARCH) searchItem() else it }
        if (searchQuery.isEmpty()) return
        if (searchResults.isEmpty()) { showToast("No channels match “$searchQuery”"); return }
        if (browser.visibility != View.VISIBLE) {
            hideBanner()
            showBrowserPanel()
        }
        ui.removeCallbacks(pendingCategory); pendingCatId = null
        showCategory(SEARCH)
        catList.scrollToPosition(catAdapter.items.indexOfFirst { it.id == SEARCH }.coerceAtLeast(0))
        focusFirstChannel()
    }

    private var lastNavKeyAt = 0L
    private var okDownAt = 0L
    private var okHeld = false
    private fun isOk(code: Int) =
        code == KeyEvent.KEYCODE_DPAD_CENTER || code == KeyEvent.KEYCODE_ENTER || code == KeyEvent.KEYCODE_NUMPAD_ENTER

    private val commitDigitsRunnable = Runnable { commitDigits() }

    private fun commitDigits() {
        ui.removeCallbacks(commitDigitsRunnable)
        val n = digits.toIntOrNull()
        digits = ""
        digitsView.visibility = View.GONE
        val list = playContext.ifEmpty { visible }
        if (n != null && n in 1..list.size) watch(list[n - 1]) else showToast("No channel $n in this list")
    }

    // ------------------------------------------------------------------ settings

    private fun dialog() = AlertDialog.Builder(this, android.R.style.Theme_DeviceDefault_Dialog_Alert)

    private fun showSettings() {
        val sleepLabel = if (sleepAt == 0L) "Off" else "stops at ${DateFormat.getTimeInstance(DateFormat.SHORT).format(Date(sleepAt))}"
        val entries = listOf<Pair<String, () -> Unit>>(
            "Sleep timer ($sleepLabel)" to { chooseSleep() },
            "Speed test" to { runSpeedTest() },
            "Start with the TV (${if (store.autoStart) "On" else "Off"})" to { toggleAutoStart() },
            "Countries…" to { chooseCountries(firstTime = false) },            "Reload channel list" to { reloadLists() },
            "Check for updates" to { checkForUpdates() },
            "Account" to { showAccount() },
            "Sign out" to { confirmSignOut() },
            "About (version ${BuildConfig.VERSION_NAME})" to {
                dialog().setTitle("XtreamLive TV ${BuildConfig.VERSION_NAME}")
                    .setMessage("Live channels from your Xtream Codes account.\nBest quality is picked automatically, one connection at a time.")
                    .setPositiveButton("OK", null).show()
            },
        )
        dialog().setTitle("Settings").setItems(entries.map { it.first }.toTypedArray()) { _, which -> entries[which].second() }.show()
    }

    /** Back with nothing else open: ask before closing. "Stay" is selected, so a stray press does nothing. */
    private fun confirmExit() {
        val d = dialog().setTitle("Exit XtreamLive?")
            .setMessage("The channel stops playing.")
            .setPositiveButton("Exit") { _, _ -> finish() }
            .setNegativeButton("Stay", null)
            .create()
        d.setOnShowListener { d.getButton(AlertDialog.BUTTON_NEGATIVE)?.requestFocus() }
        d.show()
    }

    // ------------------------------------------------------------------ sleep timer

    private var sleepAt = 0L
    private var asleep = false
    private val sleepRunnable = Runnable { fallAsleep() }
    private val sleepWarnRunnable = Runnable { showToast("Sleep timer: stopping in 1 minute · open Settings to change it") }

    private fun chooseSleep() {
        val mins = intArrayOf(0, 15, 30, 60, 90, 120, 180)
        val labels = mins.map { if (it == 0) "Off" else if (it < 60) "$it minutes" else "${it / 60}${if (it % 60 != 0) ".5" else ""} hour${if (it > 60) "s" else ""}" }
        dialog().setTitle("Sleep timer").setItems(labels.toTypedArray()) { _, i ->
            ui.removeCallbacks(sleepRunnable); ui.removeCallbacks(sleepWarnRunnable)
            if (mins[i] == 0) { sleepAt = 0L; showToast("Sleep timer off"); return@setItems }
            val ms = mins[i] * 60_000L
            sleepAt = System.currentTimeMillis() + ms
            ui.postDelayed(sleepRunnable, ms)
            ui.postDelayed(sleepWarnRunnable, ms - 60_000)
            showToast("Sleep timer: playback stops at ${DateFormat.getTimeInstance(DateFormat.SHORT).format(Date(sleepAt))}")
        }.show()
    }

    /** Stops the stream (frees the connection) and lets the TV go to sleep by itself. */
    private fun fallAsleep() {
        sleepAt = 0L
        asleep = true
        hideBrowser(); sports.hide(); hideBanner()
        pc.stop()
        window.clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        showStatus("Sleep timer ended\nPress OK to keep watching")
    }

    private fun wakeUp() {
        asleep = false
        window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        showStatus("")
        pc.current?.let { watch(it) } ?: resumeLastChannel()
    }

    // ------------------------------------------------------------------ speed test

    private fun runSpeedTest() {
        val d = dialog().setTitle("Speed test").setMessage("Testing… (this doesn't touch the channel you're watching)")
            .setPositiveButton("Close", null).show()
        scope.launch {
            val msg = try {
                val ping = api.ping()
                d.setMessage("Ping ${ping.toInt()} ms\nDownloading…")
                val (bytes, secs) = api.measureDownload()
                val mbps = bytes * 8 / secs / 1_000_000
                val verdict = when {
                    ping > 1500 -> "Slow: the server answers very slowly"
                    bytes >= 200_000 && mbps < 5 -> "Weak: SD only, HD may stutter"
                    ping > 600 -> "OK: channels may take a moment to start"
                    bytes >= 200_000 && mbps < 15 -> "Good: HD and FHD play fine"
                    else -> "Great: FHD and 4K play fine"
                }
                val down = if (bytes < 200_000) "too small to measure" else "%.1f Mbps".format(mbps)
                "Ping: ${ping.toInt()} ms\nDownload: $down\n\n$verdict"
            } catch (e: Exception) { "The test failed: ${e.message ?: "no answer from the server"}" }
            if (d.isShowing) d.setMessage(msg)
        }
    }

    // ------------------------------------------------------------------ start with the TV

    private fun toggleAutoStart() {
        if (store.autoStart) { store.autoStart = false; showToast("XtreamLive won't open by itself"); return }
        // Android only lets an app open itself at startup with "Display over other apps" allowed.
        if (Build.VERSION.SDK_INT >= 23 && !Settings.canDrawOverlays(this)) {
            dialog().setTitle("Start with the TV")
                .setMessage("Android needs one permission for this: on the next screen, allow XtreamLive TV to \"display over other apps\", then press Back and turn this on again.")
                .setPositiveButton("Open setting") { _, _ ->
                    try { startActivity(Intent(Settings.ACTION_MANAGE_OVERLAY_PERMISSION, Uri.parse("package:$packageName"))) }
                    catch (_: Exception) {
                        // Some TVs hide this screen; turn it on anyway (works when the TV allows it).
                        store.autoStart = true
                        showToast("This TV has no such setting. Turned on; it works if the TV allows it.")
                    }
                }
                .setNegativeButton("Cancel", null).show()
            return
        }
        store.autoStart = true
        showToast("XtreamLive will open when the TV starts")
    }

    private fun chooseCountries(firstTime: Boolean) {
        val counts = allGroups.groupingBy { it.country }.eachCount().entries.sortedByDescending { it.value }
        if (counts.isEmpty()) return
        val codes = counts.map { it.key }
        val labels = counts.map { "${CountryDetector.label(it.key)}   (${it.value})" }.toTypedArray()
        val chosen = store.countries.orEmpty()
        val checked = BooleanArray(codes.size) { chosen.isEmpty() && !firstTime || codes[it] in chosen }
        dialog().setTitle(if (firstTime) "Which countries do you watch?" else "Countries")
            .setMultiChoiceItems(labels, checked) { _, i, on -> checked[i] = on }
            .setPositiveButton("Save") { _, _ ->
                val set = codes.filterIndexed { i, _ -> checked[i] }.toSet()
                store.countries = if (set.size == codes.size) emptySet() else set
                applyFilter()
                if (pc.current != null && pc.current !in visible) { pc.stop(); resumeAfterFilter() }
            }
            .setNegativeButton(if (firstTime) "Show all" else "Cancel") { _, _ -> if (firstTime) { store.countries = emptySet(); applyFilter() } }
            .setCancelable(!firstTime)
            .show()
    }

    private fun resumeAfterFilter() {
        contextCat = ALL; playContext = visible
        visible.firstOrNull()?.let { watch(it) } ?: openBrowser()
    }

    private fun reloadLists() {
        showToast("Reloading channel list…")
        scope.launch {
            try {
                val cats = api.categoriesJson(); val streams = api.streamsJson()
                withContext(Dispatchers.IO) { store.saveCache(cats, streams) }
                applyLists(cats, streams)
                showToast("Channel list updated · ${visible.size} channels")
            } catch (e: Exception) { showToast(e.message ?: "Couldn't reload") }
        }
    }

    private fun showAccount() {
        val a = account
        val msg = if (a == null) "Account details aren't loaded yet." else buildString {
            append("Status: ${a.status}\n")
            append("Expires: ${a.expiresUtcMs?.let { DateFormat.getDateInstance(DateFormat.LONG).format(Date(it)) } ?: "never"}\n")
            append("Connections: ${a.activeConnections} in use of ${a.maxConnections}\n")
            append("Channels: ${allGroups.size} (${visible.size} shown)\n")
            append("Server: ${api.baseUrl}")
        }
        dialog().setTitle("Account · ${store.username}").setMessage(msg).setPositiveButton("OK", null).show()
    }

    private fun confirmSignOut() {
        dialog().setTitle("Sign out?").setMessage("Your favorites and country choice stay on this TV.")
            .setPositiveButton("Sign out") { _, _ -> pc.stop(); store.signOut(); openLogin(null) }
            .setNegativeButton("Cancel", null).show()
    }

    // ------------------------------------------------------------------ updates

    private suspend fun quietUpdateCheck() {
        val u = try { Updater.check() } catch (_: Exception) { null } ?: return
        if (store.skippedUpdate == u.version) return   // you said "Later" to this one; the next version asks again
        offerUpdate(u, fromCheck = false)
    }

    private fun offerUpdate(u: Updater.Update, fromCheck: Boolean) {
        val mb = if (u.sizeBytes > 0) " (%.1f MB)".format(u.sizeBytes / 1048576.0) else ""
        dialog().setTitle("Update available")
            .setMessage("XtreamLive TV ${u.version} is ready$mb. You have ${BuildConfig.VERSION_NAME}.\n\nInstall it now? It downloads by itself, then Android asks you to confirm.")
            .setPositiveButton("Install now") { _, _ -> installUpdate(u) }
            .setNegativeButton("Later") { _, _ -> if (!fromCheck) store.skippedUpdate = u.version }
            .show()
    }

    private fun installUpdate(u: Updater.Update) {
        // Android needs a one-time OK before an app may install updates of itself.
        if (Build.VERSION.SDK_INT >= 26 && !packageManager.canRequestPackageInstalls()) {
            dialog().setTitle("Allow updates")
                .setMessage("Android needs your OK once: on the next screen, turn on XtreamLive TV, then press Back and choose Install now again.")
                .setPositiveButton("Open setting") { _, _ ->
                    try {
                        startActivity(Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES, Uri.parse("package:$packageName")))
                    } catch (_: Exception) {
                        showToast("Open TV Settings → Apps → Security → Unknown sources, and allow XtreamLive TV")
                    }
                }
                .setNegativeButton("Cancel", null).show()
            return
        }
        scope.launch {
            try {
                pc.stop() // free the connection while Android installs
                Updater.downloadAndInstall(this@MainActivity, u) { p -> showStatus("Downloading update… $p%") }
                showStatus("")
            } catch (e: Exception) { showStatus(""); showToast("Update failed: ${e.message}") }
        }
    }

    private fun checkForUpdates() {
        scope.launch {
            showToast("Checking for updates…")
            val u = try { Updater.check() } catch (e: Exception) {
                dialog().setTitle("Updates").setMessage("Couldn't check for updates: ${e.message}").setPositiveButton("OK", null).show(); return@launch
            }
            if (u == null) {
                dialog().setTitle("Updates").setMessage("You have the latest version (${BuildConfig.VERSION_NAME}).").setPositiveButton("OK", null).show()
                return@launch
            }
            offerUpdate(u, fromCheck = true)
        }
    }

    // ------------------------------------------------------------------ helpers

    private fun showStatus(text: String) {
        status.text = text
        status.visibility = if (text.isEmpty()) View.GONE else View.VISIBLE
    }

    private val hideToastRunnable = Runnable { toast.visibility = View.GONE }

    private fun showToast(text: String) {
        toast.text = text
        toast.visibility = View.VISIBLE
        ui.removeCallbacks(hideToastRunnable)
        ui.postDelayed(hideToastRunnable, 3000)
    }

    private fun openLogin(message: String?) {
        startActivity(Intent(this, LoginActivity::class.java).putExtra("message", message))
        finish()
    }

    // One connection: leaving the app (Home button, TV off) closes the stream; coming back reopens it.
    override fun onStop() {
        super.onStop()
        if (::pc.isInitialized && pc.current != null) { pc.stop(); stoppedInBackground = true }
    }

    override fun onStart() {
        super.onStart()
        if (stoppedInBackground) { stoppedInBackground = false; if (!asleep) pc.current?.let { pc.play(it) } }
    }

    override fun onDestroy() {
        scope.cancel()
        if (::pc.isInitialized) pc.release()
        super.onDestroy()
    }
}
