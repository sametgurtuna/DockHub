package dev.dockhub.protocol

import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFailsWith

/** The same numbers DockHub's own tests fix (src/v2/Core/DockHub.Core.Tests/PhoneTests.cs): both ends agree. */
class PhoneProtocolTest {
    private fun hex(b: ByteArray) = b.joinToString("") { "%02x".format(it) }
    private val phoneNonce = ByteArray(16) { it.toByte() }
    private val pcNonce = ByteArray(16) { (it + 16).toByte() }
    private val key = ByteArray(32) { (it + 100).toByte() }

    @Test
    fun keysAndFramesMatchDockHub() {
        assertEquals("ABCD2345EFGH", PhoneProtocol.normalize("abcd-2345 efgh"))
        assertEquals("8390226fdcf3c453a8b888797b432681e5c745eff25470146543b3ed5ef8cf78", hex(PhoneProtocol.pairKey("ABCD-2345-EFGH")))
        assertEquals("d075e0c5ab33c49404b0509da9f2731fce6092e905563339316ccf49aa7b7174", hex(PhoneProtocol.proof(key, "pc", phoneNonce, pcNonce)))
        val (toPhone, toPc) = PhoneProtocol.sessionKeys(key, phoneNonce, pcNonce)
        assertEquals("e4216593e1dc2cc9c75442f4bb95008b8af0df2b3ee30d42673ef091976f0f98", hex(toPhone))
        assertEquals("cb518f2c600b242b1c418ada6b39dfa7cd9a0fabc03a04fce2253340c4209d2d", hex(toPc))
        val pc = FrameCipher(toPhone)
        pc.seal("x".toByteArray())
        assertEquals("d834f00406392751bb181ce662b53c2b88abe0866b010551e6bcba7d", hex(pc.seal("""{"t":"pong"}""".toByteArray())))
    }

    @Test
    fun framesOutOfOrderFail() {
        val k = PhoneProtocol.random(32)
        val send = FrameCipher(k)
        val a = send.seal("one".toByteArray())
        val b = send.seal("two".toByteArray())
        assertFailsWith<Exception> { FrameCipher(k).open(b) }
        val receive = FrameCipher(k)
        assertEquals("one", String(receive.open(a)))
        assertEquals("two", String(receive.open(b)))
    }
}
