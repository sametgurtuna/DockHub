package dev.dockhub.phone

import android.app.Activity
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.provider.OpenableColumns
import android.util.Base64
import android.widget.Toast
import dev.dockhub.protocol.SecureLink
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put
import java.io.File
import java.io.InputStream
import java.util.UUID

/** "Share to DockHub": text becomes the PC's clipboard, files go to the PC's Downloads\DockHub. */
class ShareActivity : Activity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val service = LinkService.instance
        val link = service?.link
        if (service == null || link == null) {
            Toast.makeText(this, R.string.not_connected, Toast.LENGTH_LONG).show()
            finish()
            return
        }
        val files = streams(intent)
        val text = intent.getStringExtra(Intent.EXTRA_TEXT)
        if (files.isNotEmpty()) {
            // The files are opened now, while the grant to read them still holds; sending goes on after this closes.
            val opened = files.take(20).mapNotNull { uri -> open(uri) }
            Thread({ opened.forEach { send(applicationContext, link, it) } }, "dockhub-files").start()
        } else if (!text.isNullOrEmpty()) {
            service.send(buildJsonObject {
                put("t", "clip")
                put("text", text.take(100_000))
            })
            Toast.makeText(this, R.string.sent, Toast.LENGTH_SHORT).show()
        }
        finish()
    }

    @Suppress("DEPRECATION")
    private fun streams(intent: Intent): List<Uri> = when (intent.action) {
        Intent.ACTION_SEND -> listOfNotNull(
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) intent.getParcelableExtra(Intent.EXTRA_STREAM, Uri::class.java)
            else intent.getParcelableExtra(Intent.EXTRA_STREAM)
        )
        Intent.ACTION_SEND_MULTIPLE -> (
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) intent.getParcelableArrayListExtra(Intent.EXTRA_STREAM, Uri::class.java)
            else intent.getParcelableArrayListExtra<Uri>(Intent.EXTRA_STREAM)
        ).orEmpty()
        else -> emptyList()
    // Only what other apps offer through a provider: a file:// address could point into this app's own data.
    }.filter { it.scheme == "content" }

    private class Opened(val name: String, val size: Long, val stream: InputStream)

    private fun open(uri: Uri): Opened? = try {
        var name = "file"
        var size = -1L
        contentResolver.query(uri, arrayOf(OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE), null, null, null)?.use { c ->
            if (c.moveToFirst()) {
                if (!c.isNull(0)) name = c.getString(0)
                if (!c.isNull(1)) size = c.getLong(1)
            }
        }
        contentResolver.openInputStream(uri)?.let { Opened(name, size, it) }
    } catch (_: Exception) {
        null
    }

    companion object {
        private const val CHUNK = 384 * 1024
        private const val MAX = 200L shl 20

        private fun send(context: Context, link: SecureLink, file: Opened) {
            val main = Handler(Looper.getMainLooper())
            fun say(text: Int) = main.post { Toast.makeText(context, context.getString(text, file.name), Toast.LENGTH_SHORT).show() }
            var spool: File? = null
            try {
                file.stream.use { given ->
                    var input = given
                    var size = file.size
                    if (size < 0) {
                        // The size goes first: a stream that doesn't tell it is written down and measured.
                        spool = File.createTempFile("share", null, context.cacheDir)
                        spool!!.outputStream().use { given.copyTo(it) }
                        size = spool!!.length()
                        input = spool!!.inputStream()
                    }
                    if (size > MAX) {
                        say(R.string.too_large)
                        return
                    }
                    say(R.string.sending)
                    val id = UUID.randomUUID().toString().take(12)
                    link.send(buildJsonObject {
                        put("t", "file")
                        put("id", id)
                        put("name", file.name)
                        put("size", size)
                    })
                    input.use {
                        val buffer = ByteArray(CHUNK)
                        while (true) {
                            val n = it.read(buffer)
                            if (n < 0) break
                            if (n == 0) continue
                            link.send(buildJsonObject {
                                put("t", "chunk")
                                put("id", id)
                                put("data", Base64.encodeToString(buffer, 0, n, Base64.NO_WRAP))
                            })
                        }
                    }
                    link.send(buildJsonObject {
                        put("t", "file-end")
                        put("id", id)
                    })
                }
            } catch (_: Exception) {
                say(R.string.send_failed)
            } finally {
                spool?.delete()
            }
        }
    }
}
