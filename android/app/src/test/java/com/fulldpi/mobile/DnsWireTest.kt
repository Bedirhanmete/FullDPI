package com.fulldpi.mobile

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.ByteArrayOutputStream

class DnsWireTest {

    private fun u16(out: ByteArrayOutputStream, v: Int) {
        out.write((v shr 8) and 0xFF)
        out.write(v and 0xFF)
    }

    private fun u32(out: ByteArrayOutputStream, v: Long) {
        u16(out, ((v shr 16) and 0xFFFF).toInt())
        u16(out, (v and 0xFFFF).toInt())
    }

    /** Response: question "discord.com" A; answers AAAA (pointer name), A 1.2.3.4 ttl 300, A 5.6.7.8 ttl 120. */
    private fun response(id: Int): ByteArray {
        val out = ByteArrayOutputStream()
        u16(out, id)
        u16(out, 0x8180) // response, RD, RA, NOERROR
        u16(out, 1)      // QDCOUNT
        u16(out, 3)      // ANCOUNT
        u16(out, 0)
        u16(out, 0)
        // question at offset 12
        for (label in listOf("discord", "com")) {
            out.write(label.length)
            out.write(label.toByteArray())
        }
        out.write(0)
        u16(out, 1)
        u16(out, 1)

        // answer 1: AAAA via compression pointer to offset 12
        out.write(0xC0)
        out.write(0x0C)
        u16(out, 28)
        u16(out, 1)
        u32(out, 600)
        u16(out, 16)
        out.write(ByteArray(16) { 0x20 })

        // answer 2: A 1.2.3.4, ttl 300, pointer name
        out.write(0xC0)
        out.write(0x0C)
        u16(out, 1)
        u16(out, 1)
        u32(out, 300)
        u16(out, 4)
        out.write(byteArrayOf(1, 2, 3, 4))

        // answer 3: A 5.6.7.8, ttl 120, pointer name
        out.write(0xC0)
        out.write(0x0C)
        u16(out, 1)
        u16(out, 1)
        u32(out, 120)
        u16(out, 4)
        out.write(byteArrayOf(5, 6, 7, 8))
        return out.toByteArray()
    }

    @Test
    fun parsesTwoARecordsThroughCompressionPointers() {
        val answer = DnsWire.parseResponse(response(0xBEEF), 0xBEEF)
        assertTrue(answer != null)
        assertEquals(listOf("1.2.3.4", "5.6.7.8"), answer!!.addresses.map { it.hostAddress })
        assertEquals(120L, answer.minTtl)
    }

    @Test
    fun rejectsMismatchedId() {
        assertNull(DnsWire.parseResponse(response(0x1111), 0x2222))
    }

    @Test
    fun rejectsTruncatedResponse() {
        val full = response(0x0042)
        assertNull(DnsWire.parseResponse(full.copyOf(20), 0x0042))
        assertNull(DnsWire.parseResponse(full.copyOf(5), 0x0042))
    }

    @Test
    fun nxdomainYieldsEmptyAnswer() {
        val resp = response(0x0007).also {
            it[3] = (it[3].toInt() or 0x03).toByte() // rcode = NXDOMAIN
        }
        val answer = DnsWire.parseResponse(resp, 0x0007)
        assertTrue(answer != null && answer.addresses.isEmpty())
    }

    @Test
    fun buildQueryEncodesHeaderAndName() {
        val q = DnsWire.buildQuery("discord.com", 0x1234)
        // header
        assertEquals(0x12, q[0].toInt() and 0xFF)
        assertEquals(0x34, q[1].toInt() and 0xFF)
        assertEquals(0x01, q[2].toInt())   // RD
        assertEquals(0x00, q[3].toInt())
        assertEquals(1, q[5].toInt())      // QDCOUNT = 1
        // name: 7 "discord" 3 "com" 0, then type A, class IN
        assertEquals(7, q[12].toInt())
        assertEquals("discord", String(q, 13, 7))
        assertEquals(3, q[20].toInt())
        assertEquals("com", String(q, 21, 3))
        assertEquals(0, q[24].toInt())
        assertEquals(29, q.size)
    }
}
