package dev.dockhub.protocol

import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import kotlinx.serialization.json.put
import java.io.DataInputStream
import java.io.EOFException
import java.io.InputStream
import java.io.OutputStream
import java.nio.ByteBuffer
import java.security.MessageDigest
import java.security.SecureRandom
import java.util.Base64
import javax.crypto.Cipher
import javax.crypto.Mac
import javax.crypto.SecretKeyFactory
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.PBEKeySpec
import javax.crypto.spec.SecretKeySpec

/**
 * The phone link's wire format, byte for byte as DockHub's (src/v2/Core/DockHub.Core/Phone/PhoneProtocol.cs):
 * length-prefixed frames, a three-frame handshake with HMAC proofs over both nonces, then AES-256-GCM per direction
 * with a counter as the nonce (never sent), so a replayed or reordered frame fails.
 */
object PhoneProtocol {
    const val VERSION = 1
    const val DEFAULT_PORT = 47830
    const val MAX_FRAME = 1 shl 20
    const val KEY_SIZE = 32
    const val NONCE_SIZE = 16
    const val PAIR_ITERATIONS = 100_000
    const val PAIR_HELLO = "pair"
    private val pairSalt = "dockhub-pair-v1".toByteArray(Charsets.US_ASCII)
    private val random = SecureRandom()

    fun writeFrame(out: OutputStream, payload: ByteArray) {
        require(payload.size <= MAX_FRAME) { "frame too large" }
        out.write(ByteBuffer.allocate(4).putInt(payload.size).array())
        out.write(payload)
        out.flush()
    }

    /** The next frame, or null when the other side closed. */
    fun readFrame(input: InputStream): ByteArray? {
        val data = DataInputStream(input)
        val first = data.read()
        if (first < 0) return null
        val rest = ByteArray(3)
        data.readFully(rest)
        val length = (first shl 24) or ((rest[0].toInt() and 0xFF) shl 16) or ((rest[1].toInt() and 0xFF) shl 8) or (rest[2].toInt() and 0xFF)
        if (length < 0 || length > MAX_FRAME) throw IllegalStateException("frame too large")
        val payload = ByteArray(length)
        data.readFully(payload)
        return payload
    }

    fun json(o: JsonObject): ByteArray = o.toString().toByteArray(Charsets.UTF_8)

    fun parse(bytes: ByteArray): JsonObject = Json.parseToJsonElement(bytes.toString(Charsets.UTF_8)).jsonObject

    fun normalize(code: String): String = code.uppercase().filter { it != '-' && it != ' ' }

    fun pairKey(code: String): ByteArray {
        val spec = PBEKeySpec(normalize(code).toCharArray(), pairSalt, PAIR_ITERATIONS, KEY_SIZE * 8)
        return SecretKeyFactory.getInstance("PBKDF2WithHmacSHA256").generateSecret(spec).encoded
    }

    fun proof(key: ByteArray, who: String, phoneNonce: ByteArray, pcNonce: ByteArray) = mac(key, "dockhub-$who", phoneNonce, pcNonce)

    /** PC to phone, then phone to PC. */
    fun sessionKeys(key: ByteArray, phoneNonce: ByteArray, pcNonce: ByteArray) =
        mac(key, "dockhub-s2c", phoneNonce, pcNonce) to mac(key, "dockhub-c2s", phoneNonce, pcNonce)

    private fun mac(key: ByteArray, label: String, a: ByteArray, b: ByteArray): ByteArray {
        val mac = Mac.getInstance("HmacSHA256")
        mac.init(SecretKeySpec(key, "HmacSHA256"))
        mac.update(label.toByteArray(Charsets.US_ASCII))
        mac.update(a)
        mac.update(b)
        return mac.doFinal()
    }

    fun random(size: Int) = ByteArray(size).also { random.nextBytes(it) }

    internal fun b64(bytes: ByteArray): String = Base64.getEncoder().encodeToString(bytes)

    internal fun bytes(o: JsonObject, name: String): ByteArray =
        try { Base64.getDecoder().decode((o[name] as? JsonPrimitive)?.content ?: "") } catch (e: IllegalArgumentException) { ByteArray(0) }

    /** The phone's side of the handshake; null when the PC's proof is wrong (a wrong code, or not DockHub). */
    fun connect(input: InputStream, out: OutputStream, who: String, key: ByteArray): SecureLink? {
        val phoneNonce = random(NONCE_SIZE)
        writeFrame(out, json(buildJsonObject {
            put("v", VERSION)
            put("hello", who)
            put("nonce", b64(phoneNonce))
        }))
        val reply = parse(readFrame(input) ?: return null)
        val pcNonce = bytes(reply, "nonce")
        if (pcNonce.size != NONCE_SIZE || !MessageDigest.isEqual(bytes(reply, "proof"), proof(key, "pc", phoneNonce, pcNonce))) return null
        writeFrame(out, json(buildJsonObject { put("proof", b64(proof(key, "phone", phoneNonce, pcNonce))) }))
        val (toPhone, toPc) = sessionKeys(key, phoneNonce, pcNonce)
        return SecureLink(input, out, sendKey = toPc, receiveKey = toPhone)
    }
}

/** AES-256-GCM in one direction; the nonce is 4 zero bytes and an 8-byte big-endian counter. */
class FrameCipher(key: ByteArray) {
    private val key = SecretKeySpec(key, "AES")
    private var counter = 0L

    private fun nonce() = ByteBuffer.allocate(12).putInt(0).putLong(counter++).array()

    fun seal(plain: ByteArray): ByteArray = Cipher.getInstance("AES/GCM/NoPadding").run {
        init(Cipher.ENCRYPT_MODE, key, GCMParameterSpec(128, nonce()))
        doFinal(plain)
    }

    /** Throws when the frame isn't the next one, or was changed. */
    fun open(frame: ByteArray): ByteArray = Cipher.getInstance("AES/GCM/NoPadding").run {
        init(Cipher.DECRYPT_MODE, key, GCMParameterSpec(128, nonce()))
        doFinal(frame)
    }
}

/** An open, checked link: JSON messages each way. */
class SecureLink(private val input: InputStream, private val out: OutputStream, sendKey: ByteArray, receiveKey: ByteArray) {
    private val send = FrameCipher(sendKey)
    private val receive = FrameCipher(receiveKey)
    private val writing = Any()

    fun send(message: JsonObject) = synchronized(writing) { PhoneProtocol.writeFrame(out, send.seal(PhoneProtocol.json(message))) }

    /** The next message, or null when the link closed. */
    fun receive(): JsonObject? {
        val frame = try { PhoneProtocol.readFrame(input) } catch (e: EOFException) { null } ?: return null
        return PhoneProtocol.parse(receive.open(frame))
    }
}

/** A message's type ("t"). */
val JsonObject.type: String? get() = (this["t"] as? JsonPrimitive)?.content

fun JsonObject.text(name: String): String? = (this[name] as? JsonPrimitive)?.content
