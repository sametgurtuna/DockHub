package dev.dockhub.phone

import android.Manifest
import android.app.Activity
import android.content.ClipboardManager
import android.content.ComponentName
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Build
import android.os.Bundle
import android.provider.Settings
import android.text.InputType
import android.util.Base64
import android.view.View
import android.view.WindowInsets
import android.widget.Button
import android.widget.EditText
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView
import android.widget.Toast
import dev.dockhub.protocol.PhoneProtocol
import dev.dockhub.protocol.text
import dev.dockhub.protocol.type
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put
import java.net.InetSocketAddress
import java.net.Socket

/** One screen: pair with the PC, or, once paired, the link's state and what can be done with it. */
class MainActivity : Activity() {
    private lateinit var column: LinearLayout
    private var status: TextView? = null

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        column = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }
        val scroll = ScrollView(this).apply { addView(column) }
        val edge = dp(24)
        scroll.setPadding(edge, edge, edge, edge)
        scroll.setOnApplyWindowInsetsListener { v, insets ->
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
                val bars = insets.getInsets(WindowInsets.Type.systemBars() or WindowInsets.Type.ime())
                v.setPadding(edge + bars.left, edge + bars.top, edge + bars.right, edge + bars.bottom)
            }
            insets
        }
        setContentView(scroll)
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU && checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED)
            requestPermissions(arrayOf(Manifest.permission.POST_NOTIFICATIONS), 1)
        if (Prefs.wanted(this)) LinkService.start(this)
    }

    override fun onResume() {
        super.onResume()
        LinkService.onChange = ::showStatus
        build()
    }

    override fun onPause() {
        LinkService.onChange = null
        super.onPause()
    }

    private fun build() {
        column.removeAllViews()
        status = null
        column.addView(label("DockHub", 28f))
        val pairing = PairingStore.load(this)
        if (pairing == null) pairForm() else paired(pairing)
    }

    private fun pairForm() {
        column.addView(label(getString(R.string.intro)))
        column.addView(label(getString(R.string.pair_steps)))
        val address = field(R.string.address_hint, InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_VARIATION_URI)
        val code = field(R.string.code_hint, InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_FLAG_CAP_CHARACTERS or InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS)
        val message = label("")
        lateinit var go: Button
        go = button(getString(R.string.pair)) {
            val (host, port) = parseAddress(address.text.toString()) ?: run {
                message.setText(R.string.pair_bad_address)
                return@button
            }
            go.isEnabled = false
            message.setText(R.string.pairing)
            pair(host, port, code.text.toString()) { problem ->
                go.isEnabled = true
                if (problem == null) build() else message.setText(problem)
            }
        }
        column.addView(address)
        column.addView(code)
        column.addView(go)
        column.addView(message)
    }

    private fun paired(pairing: Pairing) {
        column.addView(label(getString(R.string.paired_with, pairing.pc.ifEmpty { pairing.host })))
        status = label("").also(column::addView)
        showStatus()
        val access = notificationAccess()
        column.addView(button(getString(if (access) R.string.notification_access_ok else R.string.notification_access)) {
            startActivity(Intent(Settings.ACTION_NOTIFICATION_LISTENER_SETTINGS))
        })
        column.addView(button(getString(R.string.send_clipboard)) {
            // Android lets an app read the clipboard only while it's on screen, so this is a button.
            val text = getSystemService(ClipboardManager::class.java).primaryClip?.takeIf { it.itemCount > 0 }?.getItemAt(0)?.coerceToText(this)?.toString().orEmpty()
            val sent = text.isNotEmpty() && LinkService.instance?.send(buildJsonObject {
                put("t", "clip")
                put("text", text.take(100_000))
            }) == true
            Toast.makeText(this, if (sent) R.string.sent else R.string.not_connected, Toast.LENGTH_SHORT).show()
        })
        val running = LinkService.instance != null
        column.addView(button(getString(if (running) R.string.stop else R.string.start)) {
            Prefs.setWanted(this, !running)
            if (running) LinkService.stop(this) else LinkService.start(this)
            column.postDelayed(::build, 400)
        })
        column.addView(button(getString(R.string.unpair)) {
            LinkService.stop(this)
            PairingStore.clear(this)
            build()
        })
    }

    private fun showStatus() {
        status?.text = LinkService.instance?.status ?: getString(R.string.stopped)
    }

    private fun notificationAccess(): Boolean {
        val me = ComponentName(this, PhoneNotificationListener::class.java)
        return Settings.Secure.getString(contentResolver, "enabled_notification_listeners").orEmpty()
            .split(":").any { ComponentName.unflattenFromString(it) == me }
    }

    /** Pairs off the main thread; tells null when it worked, else what to say. */
    private fun pair(host: String, port: Int, code: String, done: (Int?) -> Unit) {
        Thread({
            val problem: Int? = try {
                Socket().use { s ->
                    s.connect(InetSocketAddress(host, port), 8_000)
                    s.soTimeout = 10_000
                    val link = PhoneProtocol.connect(s.getInputStream(), s.getOutputStream(), PhoneProtocol.PAIR_HELLO, PhoneProtocol.pairKey(code))
                    if (link == null) R.string.pair_failed
                    else {
                        link.send(buildJsonObject {
                            put("t", "pair")
                            put("name", PairingStore.deviceName())
                        })
                        val answer = link.receive()
                        val id = answer?.text("id")
                        val key = answer?.text("key")?.let { Base64.decode(it, Base64.NO_WRAP) }
                        if (answer?.type != "paired" || id == null || key?.size != PhoneProtocol.KEY_SIZE) R.string.pair_failed
                        else {
                            PairingStore.save(this, Pairing(host, port, id, key, answer.text("pc").orEmpty()))
                            Prefs.setWanted(this, true)
                            null
                        }
                    }
                }
            } catch (_: Exception) {
                R.string.pair_unreachable
            }
            runOnUiThread {
                if (problem == null) LinkService.start(this)
                done(problem)
            }
        }, "dockhub-pair").start()
    }

    private fun parseAddress(text: String): Pair<String, Int>? {
        val parts = text.trim().split(":")
        val host = parts[0].trim()
        val port = if (parts.size > 1) parts[1].trim().toIntOrNull() else PhoneProtocol.DEFAULT_PORT
        return if (parts.size <= 2 && host.isNotEmpty() && port != null && port in 1..65535) host to port else null
    }

    private fun dp(n: Int) = (n * resources.displayMetrics.density).toInt()

    private fun spaced(v: View) = v.apply {
        layoutParams = LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT).also { it.topMargin = dp(12) }
    }

    private fun label(text: String, size: Float = 16f) = TextView(this).also {
        it.text = text
        it.textSize = size
        spaced(it)
    }

    private fun field(hint: Int, type: Int) = EditText(this).also {
        it.setHint(hint)
        it.inputType = type
        it.isSingleLine = true
        spaced(it)
    }

    private fun button(text: String, click: () -> Unit) = Button(this).also {
        it.text = text
        it.setOnClickListener { click() }
        spaced(it)
    }
}
