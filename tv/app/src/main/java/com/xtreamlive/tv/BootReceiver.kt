package com.xtreamlive.tv

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent

/** "Start with the TV": opens XtreamLive on your last channel after the TV starts up (when turned on in Settings). */
class BootReceiver : BroadcastReceiver() {
    override fun onReceive(ctx: Context, intent: Intent) {
        if (!Store(ctx).autoStart || !Store(ctx).hasLogin) return
        try {
            ctx.startActivity(Intent(ctx, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
        } catch (_: Exception) { /* the TV didn't allow it */ }
    }
}
