package dev.dockhub.phone

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent

/** Starts the link again after the phone restarts, if it's paired and wasn't stopped by hand. */
class BootReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        if (intent.action == Intent.ACTION_BOOT_COMPLETED && Prefs.wanted(context)) LinkService.start(context)
    }
}

/** Whether the user wants the link running (Start and Stop on the screen). */
object Prefs {
    private fun prefs(context: Context) = context.getSharedPreferences("app", Context.MODE_PRIVATE)

    fun wanted(context: Context) = prefs(context).getBoolean("wanted", true)

    fun setWanted(context: Context, on: Boolean) = prefs(context).edit().putBoolean("wanted", on).apply()
}
