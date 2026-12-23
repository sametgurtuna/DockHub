package dev.dockhub.phone

import android.app.Notification
import android.service.notification.NotificationListenerService
import android.service.notification.StatusBarNotification
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put

/** Passes the phone's notifications to the PC while it's connected. Nothing is kept or sent anywhere else. */
class PhoneNotificationListener : NotificationListenerService() {
    override fun onListenerConnected() {
        LinkService.instance?.startMedia()
    }

    override fun onNotificationPosted(sbn: StatusBarNotification) {
        if (sbn.packageName == packageName) return
        val n = sbn.notification
        // Not the ones that only sit there (calls in progress, downloads, players) nor group headers.
        if (n.flags and (Notification.FLAG_ONGOING_EVENT or Notification.FLAG_GROUP_SUMMARY) != 0) return
        if (n.category == Notification.CATEGORY_TRANSPORT) return
        // What the lock screen hides stays on the phone.
        if (n.visibility == Notification.VISIBILITY_SECRET) return
        val title = n.extras.getCharSequence(Notification.EXTRA_TITLE)?.toString().orEmpty()
        val body = n.extras.getCharSequence(Notification.EXTRA_TEXT)?.toString().orEmpty()
        if (title.isBlank() && body.isBlank()) return
        LinkService.instance?.send(buildJsonObject {
            put("t", "notif")
            put("key", sbn.key.take(200))
            put("app", LinkService.appName(this@PhoneNotificationListener, sbn.packageName))
            put("package", sbn.packageName)
            put("title", title.take(200))
            put("body", body.take(1000))
            put("at", sbn.postTime)
        })
    }

    override fun onNotificationRemoved(sbn: StatusBarNotification) {
        LinkService.instance?.send(buildJsonObject {
            put("t", "notif-gone")
            put("key", sbn.key.take(200))
        })
    }
}
