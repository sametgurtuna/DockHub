package dev.dockhub.phone

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.BroadcastReceiver
import android.content.ClipData
import android.content.ClipboardManager
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.ServiceInfo
import android.media.AudioAttributes
import android.media.MediaMetadata
import android.media.Ringtone
import android.media.RingtoneManager
import android.media.session.MediaController
import android.media.session.MediaSessionManager
import android.media.session.PlaybackState
import android.os.BatteryManager
import android.os.Build
import android.os.Handler
import android.os.IBinder
import android.os.Looper
import android.widget.Toast
import dev.dockhub.protocol.PhoneProtocol
import dev.dockhub.protocol.SecureLink
import dev.dockhub.protocol.text
import dev.dockhub.protocol.type
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put
import java.io.IOException
import java.net.InetSocketAddress
import java.net.Socket
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit

/**
 * Keeps the phone connected to the PC while the user wants it (a foreground service with a quiet notification): it
 * reconnects by itself when both are on the same network again, sends the battery and what is playing, and does what
 * the PC asks (its copied text, player commands, ring).
 */
class LinkService : Service() {
    private val main = Handler(Looper.getMainLooper())
    private val out = Executors.newSingleThreadExecutor()
    private val timer = Executors.newSingleThreadScheduledExecutor()

    @Volatile private var running = false
    @Volatile private var socket: Socket? = null
    @Volatile var link: SecureLink? = null
        private set
    @Volatile private var pcName = ""
    private var worker: Thread? = null
    private var controllers: List<MediaController> = emptyList()
    private var lastMedia: JsonObject? = null
    private var lastBattery: JsonObject? = null
    private var ringtone: Ringtone? = null

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        if (intent?.action == ACTION_STOP) Prefs.setWanted(this, false)
        if (intent?.action == ACTION_STOP || PairingStore.load(this) == null) {
            stopSelf()
            return START_NOT_STICKY
        }
        startInForeground()
        if (!running) {
            running = true
            instance = this
            registerReceiver(battery, IntentFilter(Intent.ACTION_BATTERY_CHANGED))
            startMedia()
            timer.scheduleWithFixedDelay({ send(buildJsonObject { put("t", "ping") }) }, 25, 25, TimeUnit.SECONDS)
            worker = Thread(::loop, "dockhub-link").also { it.start() }
        }
        return START_STICKY
    }

    override fun onDestroy() {
        running = false
        instance = null
        try { unregisterReceiver(battery) } catch (_: IllegalArgumentException) { }
        try { getSystemService(MediaSessionManager::class.java).removeOnActiveSessionsChangedListener(sessions) } catch (_: Exception) { }
        controllers.forEach { it.unregisterCallback(playing) }
        timer.shutdownNow()
        out.shutdown()
        worker?.interrupt()
        try { socket?.close() } catch (_: IOException) { }
        changed()
        super.onDestroy()
    }

    val connected: Boolean get() = link != null

    /** Sends when connected; false when not (the message is dropped). */
    fun send(message: JsonObject): Boolean {
        val open = link ?: return false
        out.execute {
            try { open.send(message) } catch (e: Exception) { try { socket?.close() } catch (_: IOException) { } }
        }
        return true
    }

    private fun loop() {
        var wait = FIRST_WAIT
        while (running) {
            val pairing = PairingStore.load(this) ?: break
            pcName = pairing.pc
            try {
                Socket().use { s ->
                    socket = s
                    s.connect(InetSocketAddress(pairing.host, pairing.port), 8_000)
                    s.tcpNoDelay = true
                    // The PC answers every ping; 75 seconds of silence means it's gone.
                    s.soTimeout = 75_000
                    val open = PhoneProtocol.connect(s.getInputStream(), s.getOutputStream(), pairing.id, pairing.key)
                        ?: throw IOException("refused")
                    link = open
                    wait = FIRST_WAIT
                    changed()
                    main.post {
                        lastBattery?.let { send(it) }
                        lastMedia?.let { send(it) }
                    }
                    while (running) {
                        val message = open.receive() ?: break
                        if (message.type == "hello") message.text("pc")?.let { name ->
                            if (name != pairing.pc) PairingStore.save(this, pairing.copy(pc = name))
                            pcName = name
                            changed()
                        }
                        main.post { handle(message) }
                    }
                }
            } catch (_: Exception) {
            }
            socket = null
            if (link != null) {
                link = null
                changed()
            }
            if (!running) break
            try { Thread.sleep(wait) } catch (_: InterruptedException) { break }
            wait = (wait * 2).coerceAtMost(LONGEST_WAIT)
        }
    }

    private fun handle(message: JsonObject) {
        when (message.type) {
            "clip" -> message.text("text")?.let { text ->
                getSystemService(ClipboardManager::class.java).setPrimaryClip(ClipData.newPlainText("DockHub", text))
                Toast.makeText(this, R.string.clip_arrived, Toast.LENGTH_SHORT).show()
            }
            "media-cmd" -> current()?.let { controller ->
                val controls = controller.transportControls
                when (message.text("cmd")) {
                    "play-pause" -> if (isPlaying(controller)) controls.pause() else controls.play()
                    "next" -> controls.skipToNext()
                    "previous" -> controls.skipToPrevious()
                }
            }
            "ring" -> ring()
        }
    }

    private fun ring() {
        ringtone?.stop()
        val uri = RingtoneManager.getDefaultUri(RingtoneManager.TYPE_RINGTONE) ?: return
        ringtone = RingtoneManager.getRingtone(this, uri)?.apply {
            audioAttributes = AudioAttributes.Builder().setUsage(AudioAttributes.USAGE_ALARM).setContentType(AudioAttributes.CONTENT_TYPE_SONIFICATION).build()
            play()
        }
        main.postDelayed({ ringtone?.stop() }, 15_000)
    }

    // ---- What plays: needs notification access (Android's rule for seeing other apps' media sessions).

    private val sessions = MediaSessionManager.OnActiveSessionsChangedListener { watch(it ?: emptyList()) }

    private val playing = object : MediaController.Callback() {
        override fun onMetadataChanged(metadata: MediaMetadata?) = pushMedia()
        override fun onPlaybackStateChanged(state: PlaybackState?) = pushMedia()
    }

    fun startMedia() {
        try {
            val manager = getSystemService(MediaSessionManager::class.java)
            val me = ComponentName(this, PhoneNotificationListener::class.java)
            manager.removeOnActiveSessionsChangedListener(sessions)
            manager.addOnActiveSessionsChangedListener(sessions, me, main)
            watch(manager.getActiveSessions(me))
        } catch (_: SecurityException) {
            // Notification access isn't given (yet).
        }
    }

    private fun watch(list: List<MediaController>) {
        controllers.forEach { it.unregisterCallback(playing) }
        controllers = list
        list.forEach { it.registerCallback(playing, main) }
        pushMedia()
    }

    private fun isPlaying(c: MediaController) = c.playbackState?.state == PlaybackState.STATE_PLAYING

    private fun current(): MediaController? = controllers.firstOrNull(::isPlaying) ?: controllers.firstOrNull { it.metadata != null }

    private fun pushMedia() {
        val c = current()
        val title = c?.metadata?.getString(MediaMetadata.METADATA_KEY_TITLE).orEmpty()
        val message = buildJsonObject {
            put("t", "media")
            put("title", title)
            if (c != null && title.isNotEmpty()) {
                put("artist", c.metadata?.getString(MediaMetadata.METADATA_KEY_ARTIST).orEmpty())
                put("app", appName(this@LinkService, c.packageName))
                put("playing", isPlaying(c))
            }
        }
        if (message == lastMedia) return
        lastMedia = message
        send(message)
    }

    private val battery = object : BroadcastReceiver() {
        override fun onReceive(context: Context, intent: Intent) {
            val level = intent.getIntExtra(BatteryManager.EXTRA_LEVEL, -1)
            val scale = intent.getIntExtra(BatteryManager.EXTRA_SCALE, 100)
            if (level < 0 || scale <= 0) return
            val status = intent.getIntExtra(BatteryManager.EXTRA_STATUS, -1)
            val message = buildJsonObject {
                put("t", "battery")
                put("level", level * 100 / scale)
                put("charging", status == BatteryManager.BATTERY_STATUS_CHARGING || status == BatteryManager.BATTERY_STATUS_FULL)
            }
            if (message == lastBattery) return
            lastBattery = message
            send(message)
        }
    }

    // ---- The foreground notification and the screen's status.

    val status: String
        get() = getString(if (connected) R.string.connected else R.string.looking, pcName.ifEmpty { "PC" })

    private fun changed() {
        main.post {
            if (running) getSystemService(NotificationManager::class.java).notify(NOTIFICATION, notification())
            onChange?.invoke()
        }
    }

    private fun startInForeground() {
        val manager = getSystemService(NotificationManager::class.java)
        manager.createNotificationChannel(NotificationChannel(CHANNEL, getString(R.string.channel), NotificationManager.IMPORTANCE_LOW).apply { setShowBadge(false) })
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) startForeground(NOTIFICATION, notification(), ServiceInfo.FOREGROUND_SERVICE_TYPE_CONNECTED_DEVICE)
        else startForeground(NOTIFICATION, notification())
    }

    private fun notification(): Notification {
        val open = PendingIntent.getActivity(this, 0, Intent(this, MainActivity::class.java), PendingIntent.FLAG_IMMUTABLE)
        val stop = PendingIntent.getService(this, 1, Intent(this, LinkService::class.java).setAction(ACTION_STOP), PendingIntent.FLAG_IMMUTABLE)
        return Notification.Builder(this, CHANNEL)
            .setSmallIcon(android.R.drawable.stat_notify_sync_noanim)
            .setContentTitle(status)
            .setContentIntent(open)
            .setOngoing(true)
            .addAction(Notification.Action.Builder(null, getString(R.string.stop), stop).build())
            .build()
    }

    companion object {
        private const val CHANNEL = "link"
        private const val NOTIFICATION = 1
        private const val FIRST_WAIT = 3_000L
        private const val LONGEST_WAIT = 60_000L
        const val ACTION_STOP = "dev.dockhub.phone.STOP"

        /** The running service (same process), or null. */
        @Volatile
        var instance: LinkService? = null
            private set

        /** Told on the main thread when the connection changes (the open screen). */
        var onChange: (() -> Unit)? = null

        fun start(context: Context) {
            if (PairingStore.load(context) != null) context.startForegroundService(Intent(context, LinkService::class.java))
        }

        fun stop(context: Context) {
            context.stopService(Intent(context, LinkService::class.java))
        }

        fun appName(context: Context, packageName: String): String = try {
            val pm = context.packageManager
            pm.getApplicationLabel(pm.getApplicationInfo(packageName, 0)).toString()
        } catch (_: Exception) {
            packageName
        }
    }
}
