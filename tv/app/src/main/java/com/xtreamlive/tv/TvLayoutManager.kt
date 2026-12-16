package com.xtreamlive.tv

import android.content.Context
import android.graphics.Rect
import android.view.View
import androidx.recyclerview.widget.LinearLayoutManager
import androidx.recyclerview.widget.RecyclerView

/**
 * Vertical list for the remote: the focused row stays in the middle and the list moves under it.
 * Up/Down always go to the next row (never jump to the other column), and stop at the ends.
 */
class TvLayoutManager(ctx: Context) : LinearLayoutManager(ctx) {
    companion object {
        /** True while a direction key is held down: scroll instantly so the list keeps up. */
        @JvmStatic var fast = false
    }

    init { initialPrefetchItemCount = 8 }

    // Lay out rows above and below the screen so the next row always exists when focus moves.
    override fun calculateExtraLayoutSpace(state: RecyclerView.State, extra: IntArray) {
        extra[0] = height / 2; extra[1] = height / 2
    }

    override fun requestChildRectangleOnScreen(
        parent: RecyclerView, child: View, rect: Rect, immediate: Boolean, focusedChildVisible: Boolean,
    ): Boolean {
        val center = paddingTop + (height - paddingTop - paddingBottom) / 2
        val dy = (child.top + child.height / 2) - center
        if (dy == 0) return false
        if (immediate || fast) parent.scrollBy(0, dy) else parent.smoothScrollBy(0, dy, null, 130)
        return true
    }

    override fun onInterceptFocusSearch(focused: View, direction: Int): View? {
        if (direction != View.FOCUS_DOWN && direction != View.FOCUS_UP) return null
        val item = findContainingItemView(focused) ?: return null
        val next = getPosition(item) + if (direction == View.FOCUS_DOWN) 1 else -1
        if (next < 0) return null                                   // ▲ on the first row: buttons above, if any
        if (next >= itemCount) return focused                       // ▼ on the last row: stay
        return findViewByPosition(next) ?: focused.also { scrollToPosition(next) }
    }
}
