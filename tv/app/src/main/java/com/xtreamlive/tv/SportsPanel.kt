package com.xtreamlive.tv

import android.app.AlertDialog
import android.graphics.Color
import android.os.Handler
import android.os.Looper
import android.view.KeyEvent
import android.view.LayoutInflater
import android.view.View
import android.view.ViewGroup
import android.widget.TextView
import androidx.recyclerview.widget.RecyclerView
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.text.DateFormat
import java.util.Calendar
import java.util.Date

/** A small list adapter: one layout, a bind function, focus and click callbacks. */
class SimpleAdapter<T>(
    private val layout: Int,
    private val bind: (View, T) -> Unit,
    private val onFocus: (T, Int) -> Unit,
    private val onClick: (T, Int) -> Unit,
) : RecyclerView.Adapter<RecyclerView.ViewHolder>() {
    var items: List<T> = emptyList()
        set(v) { field = v; notifyDataSetChanged() }

    override fun onCreateViewHolder(p: ViewGroup, t: Int) =
        object : RecyclerView.ViewHolder(LayoutInflater.from(p.context).inflate(layout, p, false)) {}

    override fun getItemCount() = items.size

    override fun onBindViewHolder(h: RecyclerView.ViewHolder, pos: Int) {
        val item = items[pos]
        bind(h.itemView, item)
        h.itemView.setOnFocusChangeListener { _, has -> if (has) onFocus(item, h.bindingAdapterPosition) }
        h.itemView.setOnClickListener { onClick(item, h.bindingAdapterPosition) }
    }
}

/**
 * Sports Center on the TV: live games and the next 24 hours for your leagues (finished games are left out),
 * and for the game you're on, the channels that probably show it. OK on a channel watches it.
 * Only public sports data is requested; the stream connection is never used.
 */
class SportsPanel(
    private val root: View,
    private val scope: CoroutineScope,
    private val store: Store,
    private val channels: () -> List<ChannelGroup>,
    private val watch: (ChannelGroup) -> Unit,
    private val dialog: () -> AlertDialog.Builder,
) {
    private val ui = Handler(Looper.getMainLooper())
    private val status: TextView = root.findViewById(R.id.sportsStatus)
    private val gameTitle: TextView = root.findViewById(R.id.sportsGameTitle)
    private val gameInfo: TextView = root.findViewById(R.id.sportsGameInfo)
    private val gamesList: RecyclerView = root.findViewById(R.id.sportsGames)
    private val chList: RecyclerView = root.findViewById(R.id.sportsChannels)
    private var loadedAt = 0L
    private var loadJob: Job? = null
    private var selected = -1
    private val tf = DateFormat.getTimeInstance(DateFormat.SHORT)

    private val games = SimpleAdapter<SportEvent>(R.layout.item_game, ::bindGame, { ev, pos -> select(ev, pos) }, { _, _ -> focusChannels() })
    private val matches = SimpleAdapter<ChannelMatch>(R.layout.item_match, { v, m ->
        v.findViewById<TextView>(R.id.name).text = m.channel.cleanName
        v.findViewById<TextView>(R.id.reason).text = m.reason
    }, { _, _ -> }, { m, _ -> hide(); watch(m.channel) })

    val isVisible get() = root.visibility == View.VISIBLE

    init {
        gamesList.layoutManager = TvLayoutManager(root.context); gamesList.adapter = games; gamesList.itemAnimator = null
        chList.layoutManager = TvLayoutManager(root.context); chList.adapter = matches; chList.itemAnimator = null
        root.findViewById<View>(R.id.sportsRefresh).setOnClickListener { load(force = true) }
        root.findViewById<View>(R.id.sportsLeagues).setOnClickListener { chooseLeagues() }
    }

    fun show() {
        root.visibility = View.VISIBLE
        val all = channels()
        scope.launch(Dispatchers.Default) { Sports.warmUp(all) }
        if (games.items.isEmpty()) showSaved()
        if (games.items.isNotEmpty()) focusGame(selected.coerceAtLeast(0))
        // Saved or older games show at once; fresh scores load behind them without clearing the list.
        if (System.currentTimeMillis() - loadedAt > 60_000 || games.items.isEmpty()) load(force = false, keepFocus = games.items.isNotEmpty())
        ui.removeCallbacks(autoRefresh); ui.postDelayed(autoRefresh, 60_000)
    }

    fun hide() {
        root.visibility = View.GONE
        ui.removeCallbacks(autoRefresh)
    }

    private val autoRefresh: Runnable = Runnable { if (isVisible) { load(force = false, keepFocus = true); ui.postDelayed(autoRefresh, 60_000) } }

    /** Keys while Sports Center is open. Returns true when handled. */
    fun handleKey(e: KeyEvent): Boolean {
        if (e.action != KeyEvent.ACTION_DOWN) return false
        return when (e.keyCode) {
            KeyEvent.KEYCODE_BACK -> { hide(); true }
            KeyEvent.KEYCODE_DPAD_RIGHT -> if (gamesList.hasFocus()) { focusChannels(); true } else false
            KeyEvent.KEYCODE_DPAD_LEFT -> if (chList.hasFocus()) { focusGame(selected.coerceAtLeast(0)); true } else false
            else -> false
        }
    }

    private fun load(force: Boolean, keepFocus: Boolean = false) {
        val ids = store.sportsLeagues
        val leagues = Sports.catalog.filter { it.id in ids }
        if (leagues.isEmpty()) { status.text = "No leagues chosen · press Leagues"; games.items = emptyList(); return }
        if (!force && loadJob?.isActive == true) return
        loadJob?.cancel()
        val had = games.items.isNotEmpty()
        status.text = if (had) "${status.text.toString().substringBefore(" · updating")} · updating…" else "Loading games…"
        loadJob = scope.launch {
            val list = try { Sports.liveAndUpcoming(leagues, games.items) }
                catch (e: kotlinx.coroutines.CancellationException) { throw e }   // replaced by a newer load
                catch (_: Exception) { null }
            if (list == null) {
                status.text = if (had) "Couldn't update · showing games from ${tf.format(Date(loadedAt))}"
                              else "Couldn't load games. Check the internet connection."
                return@launch
            }
            loadedAt = System.currentTimeMillis()
            withContext(Dispatchers.IO) { store.saveSports(list, loadedAt) }
            val keepKey = games.items.getOrNull(selected)?.let { "${it.league.id}:${it.id}" }
            games.items = list
            val live = list.count { it.state == EventState.Live }
            status.text = when {
                list.isEmpty() -> "No live or upcoming games in your leagues · press Leagues to add more"
                else -> "$live live · ${list.size - live} upcoming · updated ${tf.format(Date())}"
            }
            if (list.isEmpty()) { matches.items = emptyList(); gameTitle.text = ""; gameInfo.text = ""
                root.findViewById<View>(R.id.sportsLeagues).requestFocus(); return@launch }
            val idx = list.indexOfFirst { "${it.league.id}:${it.id}" == keepKey }.takeIf { it >= 0 } ?: 0
            // Keep the highlight on the same game even if its place in the list moved.
            if (!keepFocus || !root.hasFocus() || gamesList.hasFocus()) focusGame(idx) else selected = idx
        }
    }

    /** Puts the games saved last time on screen (if any are still live or upcoming). */
    private fun showSaved() {
        val (at, saved) = store.loadSports() ?: return
        val list = Sports.stillRelevant(saved, store.sportsLeagues)
        if (list.isEmpty()) return
        loadedAt = at
        games.items = list
        val live = list.count { it.state == EventState.Live }
        status.text = "$live live · ${list.size - live} upcoming · updated ${tf.format(Date(at))}"
    }

    private fun bindGame(v: View, ev: SportEvent) {
        val time = v.findViewById<TextView>(R.id.time)
        when (ev.state) {
            EventState.Live -> { time.text = "● LIVE\n${ev.statusText}"; time.setTextColor(Color.parseColor("#FF5A5A")) }
            EventState.Postponed -> { time.text = "Postponed"; time.setTextColor(Color.parseColor("#8A94A6")) }
            else -> { time.text = dayLabel(ev.startMs); time.setTextColor(Color.parseColor("#B8C0CC")) }
        }
        val h = ev.home; val a = ev.away
        v.findViewById<TextView>(R.id.title).text = if (h != null && a != null) {
            val scores = ev.state == EventState.Live && (h.score != null || a.score != null)
            if (scores) "${a.shortName}  ${a.score ?: "-"}   –   ${h.score ?: "-"}  ${h.shortName}" else "${a.shortName}  vs  ${h.shortName}"
        } else ev.title
        v.findViewById<TextView>(R.id.sub).text = listOfNotNull(ev.league.name,
            ev.broadcasts.takeIf { it.isNotEmpty() }?.joinToString(", ", prefix = "TV: ")).joinToString("  ·  ")
    }

    private fun dayLabel(ms: Long): String {
        val c = Calendar.getInstance(); val today = c.get(Calendar.DAY_OF_YEAR)
        c.timeInMillis = ms
        return if (c.get(Calendar.DAY_OF_YEAR) == today) tf.format(Date(ms)) else "Tomorrow\n${tf.format(Date(ms))}"
    }

    private var matchJob: Job? = null

    private fun select(ev: SportEvent, pos: Int) {
        if (pos == selected && matches.items.isNotEmpty()) return
        selected = pos
        gameTitle.text = ev.title
        gameInfo.text = listOfNotNull(
            if (ev.state == EventState.Live) "Live · ${ev.statusText}" else "Starts ${dayLabel(ev.startMs).replace('\n', ' ')}",
            ev.venue, ev.broadcasts.takeIf { it.isNotEmpty() }?.joinToString(", ", prefix = "TV: "),
        ).joinToString("  ·  ")
        val info = gameInfo.text.toString()
        matches.items = emptyList()
        gameInfo.text = "$info\nFinding channels…"
        matchJob?.cancel()
        matchJob = scope.launch {
            delay(250)   // moving quickly through games: only search the one you stop on
            val all = channels()
            val found = withContext(Dispatchers.Default) { Sports.findChannels(ev, all) }
            matches.items = found
            gameInfo.text = if (found.isEmpty()) "$info\nNo matching channels found in your list." else "$info\n${found.size} channels · ▶ to choose"
        }
    }

    private fun focusGame(i: Int, tries: Int = 0) {
        if (games.itemCount == 0) return
        if (tries == 0) gamesList.scrollToPosition(i)
        gamesList.post {
            val v = gamesList.findViewHolderForAdapterPosition(i)?.itemView
            if (v != null) v.requestFocus() else if (tries < 15) focusGame(i, tries + 1)
        }
    }

    private fun focusChannels(tries: Int = 0) {
        if (matches.itemCount == 0) return
        if (tries == 0) chList.scrollToPosition(0)
        chList.post {
            val v = chList.findViewHolderForAdapterPosition(0)?.itemView
            if (v != null) v.requestFocus() else if (tries < 15) focusChannels(tries + 1)
        }
    }

    private fun chooseLeagues() {
        val cat = Sports.catalog
        val chosen = store.sportsLeagues.toSet()
        val checked = BooleanArray(cat.size) { cat[it].id in chosen }
        dialog().setTitle("Leagues in Sports Center")
            .setMultiChoiceItems(cat.map { "${it.name}   (${it.sport})" }.toTypedArray(), checked) { _, i, on -> checked[i] = on }
            .setPositiveButton("Save") { _, _ ->
                store.sportsLeagues = cat.filterIndexed { i, _ -> checked[i] }.map { it.id }
                selected = -1
                games.items = Sports.stillRelevant(games.items, store.sportsLeagues)   // drop removed leagues right away
                load(force = true)
            }
            .setNegativeButton("Cancel", null).show()
    }
}
