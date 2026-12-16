package com.xtreamlive.tv

import android.view.KeyEvent
import android.view.LayoutInflater
import android.view.View
import android.view.ViewGroup
import android.widget.ImageView
import android.widget.TextView
import androidx.recyclerview.widget.RecyclerView

private const val PAYLOAD = "state"

/** A row in the left column: Favorites, All channels, or a provider category. */
data class CatItem(val id: String, val name: String, val count: Int)

class CategoryAdapter(
    private val onFocus: (CatItem) -> Unit,
    private val onClick: (CatItem) -> Unit,
) : RecyclerView.Adapter<CategoryAdapter.VH>() {
    init { setHasStableIds(true) }

    /** Replacing the list keeps the focused row in place when the same categories come back (only counts changed). */
    var items: List<CatItem> = emptyList()
        set(v) {
            val sameRows = v.size == field.size && v.indices.all { v[it].id == field[it].id }
            field = v
            if (sameRows) notifyItemRangeChanged(0, v.size, PAYLOAD) else notifyDataSetChanged()
        }

    /** Changing the active category only touches the old and new rows, so the row you're on keeps focus. */
    var activeId: String? = null
        set(v) {
            if (v == field) return
            val old = items.indexOfFirst { it.id == field }
            field = v
            val new = items.indexOfFirst { it.id == v }
            if (old >= 0) notifyItemChanged(old, PAYLOAD)
            if (new >= 0) notifyItemChanged(new, PAYLOAD)
        }

    class VH(v: View) : RecyclerView.ViewHolder(v) {
        val name: TextView = v.findViewById(R.id.name)
        val count: TextView = v.findViewById(R.id.count)
    }

    override fun onCreateViewHolder(p: ViewGroup, t: Int) =
        VH(LayoutInflater.from(p.context).inflate(R.layout.item_category, p, false))

    override fun getItemCount() = items.size

    override fun getItemId(pos: Int) = items[pos].id.hashCode().toLong()

    override fun onBindViewHolder(h: VH, pos: Int, payloads: MutableList<Any>) {
        if (payloads.isEmpty()) return onBindViewHolder(h, pos)
        val c = items[pos]
        h.count.text = if (c.count < 0) "" else c.count.toString()
        h.itemView.isActivated = c.id == activeId
    }

    override fun onBindViewHolder(h: VH, pos: Int) {
        val c = items[pos]
        h.name.text = c.name
        h.count.text = if (c.count < 0) "" else c.count.toString()   // -1 = no count (Settings)
        h.itemView.isActivated = c.id == activeId
        h.itemView.setOnFocusChangeListener { _, has -> if (has) onFocus(c) }
        h.itemView.setOnClickListener { onClick(c) }
    }
}

class ChannelAdapter(
    private val onClick: (ChannelGroup) -> Unit,
    private val onLongClick: (ChannelGroup) -> Unit,
) : RecyclerView.Adapter<ChannelAdapter.VH>() {
    var items: List<ChannelGroup> = emptyList()
        set(v) { field = v; notifyDataSetChanged() }
    init { setHasStableIds(true) }

    /** Only the old and new "playing" rows are refreshed, so the focused row isn't rebuilt. */
    var playingKey: String? = null
        set(v) {
            if (v == field) return
            val old = items.indexOfFirst { it.key == field }
            field = v
            val new = items.indexOfFirst { it.key == v }
            if (old >= 0) notifyItemChanged(old, PAYLOAD)
            if (new >= 0) notifyItemChanged(new, PAYLOAD)
        }

    override fun getItemId(pos: Int) = items[pos].key.hashCode().toLong()

    override fun onBindViewHolder(h: VH, pos: Int, payloads: MutableList<Any>) {
        if (payloads.isEmpty()) return onBindViewHolder(h, pos)
        val g = items[pos]
        h.star.visibility = if (g.isFavorite) View.VISIBLE else View.GONE
        h.live.visibility = if (g.key == playingKey) View.VISIBLE else View.GONE
        h.itemView.isActivated = g.key == playingKey
    }

    class VH(v: View) : RecyclerView.ViewHolder(v) {
        val number: TextView = v.findViewById(R.id.number)
        val logo: ImageView = v.findViewById(R.id.logo)
        val initials: TextView = v.findViewById(R.id.initials)
        val name: TextView = v.findViewById(R.id.name)
        val star: TextView = v.findViewById(R.id.star)
        val quality: TextView = v.findViewById(R.id.quality)
        val live: TextView = v.findViewById(R.id.live)
    }

    override fun onCreateViewHolder(p: ViewGroup, t: Int) =
        VH(LayoutInflater.from(p.context).inflate(R.layout.item_channel, p, false))

    override fun getItemCount() = items.size

    override fun onBindViewHolder(h: VH, pos: Int) {
        val g = items[pos]
        h.number.text = (pos + 1).toString()
        h.name.text = g.cleanName
        h.initials.text = g.initials
        ImageLoader.load(h.logo, g.icon) { shown -> h.initials.visibility = if (shown) View.GONE else View.VISIBLE }
        h.star.visibility = if (g.isFavorite) View.VISIBLE else View.GONE
        h.quality.text = g.bestLabel
        h.quality.visibility = if (g.bestLabel.isEmpty()) View.GONE else View.VISIBLE
        h.live.visibility = if (g.key == playingKey) View.VISIBLE else View.GONE
        h.itemView.isActivated = g.key == playingKey
        h.itemView.setOnClickListener { onClick(g) }
        h.itemView.setOnLongClickListener { onLongClick(g); true }
        // Menu key on a channel = favorite too (some remotes have no long-press feel).
        h.itemView.setOnKeyListener { _, code, e ->
            if (code == KeyEvent.KEYCODE_MENU && e.action == KeyEvent.ACTION_UP) { onLongClick(g); true } else false
        }
    }
}
