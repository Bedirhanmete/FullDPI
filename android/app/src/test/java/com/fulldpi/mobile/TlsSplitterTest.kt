package com.fulldpi.mobile

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.ByteArrayOutputStream
import kotlin.random.Random

/** Builds synthetic TLS ClientHello records for tests. */
object TestHello {

    fun build(host: String?, padding: Int = 0): ByteArray {
        val exts = ByteArrayOutputStream()
        if (host != null) {
            val name = host.toByteArray(Charsets.US_ASCII)
            val sniBody = ByteArrayOutputStream()
            sniBody.u16(name.size + 3) // server name list length
            sniBody.write(0)           // name type: host_name
            sniBody.u16(name.size)
            sniBody.write(name)
            ext(exts, 0x0000, sniBody.toByteArray())
        }
        ext(exts, 0x000a, byteArrayOf(0, 4, 0, 0x1d, 0, 0x17))      // supported_groups
        ext(exts, 0x000d, byteArrayOf(0, 4, 4, 3, 8, 4))            // signature_algorithms
        if (padding > 0) ext(exts, 0x0015, ByteArray(padding))      // padding

        val body = ByteArrayOutputStream()
        body.write(0x03)
        body.write(0x03)                                             // legacy_version TLS 1.2
        body.write(ByteArray(32) { (it + 1).toByte() })              // random
        body.write(32)
        body.write(ByteArray(32) { 0x55 })                           // session_id
        body.u16(4)
        body.write(byteArrayOf(0x13, 0x01, 0xc0.toByte(), 0x2f))     // cipher_suites
        body.write(1)
        body.write(0)                                                // compression: null
        body.u16(exts.size())
        body.write(exts.toByteArray())

        val bodyBytes = body.toByteArray()
        val hs = ByteArrayOutputStream()
        hs.write(0x01)                                               // ClientHello
        hs.write((bodyBytes.size shr 16) and 0xFF)
        hs.write((bodyBytes.size shr 8) and 0xFF)
        hs.write(bodyBytes.size and 0xFF)
        hs.write(bodyBytes)

        val rec = ByteArrayOutputStream()
        rec.write(0x16)
        rec.write(0x03)
        rec.write(0x01)
        rec.u16(hs.size())
        rec.write(hs.toByteArray())
        return rec.toByteArray()
    }

    private fun ext(out: ByteArrayOutputStream, type: Int, data: ByteArray) {
        out.u16(type)
        out.u16(data.size)
        out.write(data)
    }

    private fun ByteArrayOutputStream.u16(v: Int) {
        write((v shr 8) and 0xFF)
        write(v and 0xFF)
    }
}

class TlsSplitterTest {

    private val discord = "discord.com"

    private fun sniRange(rec: ByteArray): IntRange {
        val r = TlsSplitter.findSni(rec, rec.size)
        assertNotNull("SNI not found", r)
        return r!!
    }

    /** Splits a byte stream into TLS records, asserting the lengths are consistent. */
    private fun records(b: ByteArray): List<ByteArray> {
        val out = mutableListOf<ByteArray>()
        var p = 0
        while (p < b.size) {
            assertTrue("truncated record header", b.size - p >= 5)
            val len = ((b[p + 3].toInt() and 0xFF) shl 8) or (b[p + 4].toInt() and 0xFF)
            assertTrue("record overruns buffer", p + 5 + len <= b.size)
            out.add(b.copyOfRange(p, p + 5 + len))
            p += 5 + len
        }
        assertEquals("records do not end exactly at buffer end", b.size, p)
        return out
    }

    private fun payloads(recs: List<ByteArray>): ByteArray {
        val out = ByteArrayOutputStream()
        for (r in recs) out.write(r, 5, r.size - 5)
        return out.toByteArray()
    }

    private fun concat(chunks: List<ByteArray>): ByteArray {
        val out = ByteArrayOutputStream()
        for (c in chunks) out.write(c)
        return out.toByteArray()
    }

    @Test
    fun findSniReturnsExactHostBytes() {
        val rec = TestHello.build(discord, padding = 100)
        val r = sniRange(rec)
        assertArrayEquals(discord.toByteArray(), rec.copyOfRange(r.first, r.last + 1))
        assertEquals(String(rec, Charsets.ISO_8859_1).indexOf(discord), r.first)
    }

    @Test
    fun findSniReturnsNullWithoutSniExtension() {
        assertNull(TlsSplitter.findSni(TestHello.build(null), TestHello.build(null).size))
    }

    @Test
    fun findSniRejectsTruncatedInput() {
        val rec = TestHello.build(discord)
        assertNull(TlsSplitter.findSni(rec, rec.size - 10))
        assertNull(TlsSplitter.findSni(rec, 20))
        assertNull(TlsSplitter.findSni(rec, 0))
    }

    @Test
    fun findSniRejectsWrongRecordOrHandshakeType() {
        val rec = TestHello.build(discord)
        val notHandshake = rec.copyOf()
        notHandshake[0] = 0x17
        assertNull(TlsSplitter.findSni(notHandshake, notHandshake.size))
        val notClientHello = rec.copyOf()
        notClientHello[5] = 0x02
        assertNull(TlsSplitter.findSni(notClientHello, notClientHello.size))
    }

    @Test
    fun findSniNeverThrowsOnGarbage() {
        val rnd = Random(42)
        repeat(3000) {
            val junk = ByteArray(rnd.nextInt(0, 300)) { rnd.nextInt(256).toByte() }
            TlsSplitter.findSni(junk, junk.size)
        }
        val base = TestHello.build(discord, padding = 50)
        repeat(3000) {
            val mutated = base.copyOf()
            mutated[rnd.nextInt(mutated.size)] = rnd.nextInt(256).toByte()
            val len = rnd.nextInt(0, mutated.size + 1)
            TlsSplitter.findSni(mutated, len)
            TlsSplitter.split(mutated, len, TlsSplitter.Strategy.TLSREC_TCP)
        }
    }

    @Test
    fun tlsrecTcpWritesTwoRecordsInTwoChunks() {
        val rec = TestHello.build(discord, padding = 300)
        val sni = sniRange(rec)
        val mid = (sni.first + sni.last) / 2
        val chunks = TlsSplitter.split(rec, rec.size, TlsSplitter.Strategy.TLSREC_TCP)

        assertEquals(2, chunks.size)
        val r1 = records(chunks[0])
        val r2 = records(chunks[1])
        assertEquals(1, r1.size)
        assertEquals(1, r2.size)
        assertEquals(mid - 5, r1[0].size - 5)
        assertEquals(rec.size - mid, r2[0].size - 5)
        for (r in r1 + r2) {
            assertEquals(0x16.toByte(), r[0])
            assertEquals(rec[1], r[1])
            assertEquals(rec[2], r[2])
        }
        assertArrayEquals(rec.copyOfRange(5, rec.size), payloads(r1 + r2))
    }

    @Test
    fun tlsrecProducesTwoRecordsInOneChunk() {
        val rec = TestHello.build(discord, padding = 300)
        val chunks = TlsSplitter.split(rec, rec.size, TlsSplitter.Strategy.TLSREC)

        assertEquals(1, chunks.size)
        val recs = records(chunks[0])
        assertEquals(2, recs.size)
        assertArrayEquals(rec.copyOfRange(5, rec.size), payloads(recs))
        // The split point is inside the SNI host name.
        val sni = sniRange(rec)
        val mid = (sni.first + sni.last) / 2
        assertEquals(mid - 5, recs[0].size - 5)
        assertTrue(mid in sni.first..sni.last)
    }

    @Test
    fun tcpSplitsRawBytesInsideSni() {
        val rec = TestHello.build(discord, padding = 300)
        val sni = sniRange(rec)
        val mid = (sni.first + sni.last) / 2
        val chunks = TlsSplitter.split(rec, rec.size, TlsSplitter.Strategy.TCP)

        assertEquals(2, chunks.size)
        assertEquals(mid, chunks[0].size)
        assertArrayEquals(rec, concat(chunks))
        assertTrue(mid in sni.first..sni.last)
    }

    @Test
    fun noneReturnsOriginalAsSingleChunk() {
        val rec = TestHello.build(discord)
        val chunks = TlsSplitter.split(rec, rec.size, TlsSplitter.Strategy.NONE)
        assertEquals(1, chunks.size)
        assertArrayEquals(rec, chunks[0])
    }

    @Test
    fun allStrategiesPassThroughWhenNoSni() {
        val rec = TestHello.build(null, padding = 20)
        for (s in TlsSplitter.Strategy.values()) {
            val chunks = TlsSplitter.split(rec, rec.size, s)
            assertEquals("strategy $s", 1, chunks.size)
            assertArrayEquals("strategy $s", rec, chunks[0])
        }
    }

    @Test
    fun truncatedInputIsReturnedUnchanged() {
        val rec = TestHello.build(discord)
        for (s in TlsSplitter.Strategy.values()) {
            val chunks = TlsSplitter.split(rec, 40, s)
            assertEquals("strategy $s", 1, chunks.size)
            assertArrayEquals("strategy $s", rec.copyOf(40), chunks[0])
        }
    }

    @Test
    fun allStrategiesReproduceHandshakeBytes() {
        val rec = TestHello.build(discord, padding = 123)
        val original = rec.copyOfRange(5, rec.size)
        val tlsrecTcp = TlsSplitter.split(rec, rec.size, TlsSplitter.Strategy.TLSREC_TCP)
        assertArrayEquals(original, payloads(tlsrecTcp.flatMap { records(it) }))
        val tlsrec = TlsSplitter.split(rec, rec.size, TlsSplitter.Strategy.TLSREC)
        assertArrayEquals(original, payloads(records(tlsrec[0])))
        val tcp = TlsSplitter.split(rec, rec.size, TlsSplitter.Strategy.TCP)
        assertArrayEquals(rec, concat(tcp))
    }

    @Test
    fun firstRecordLengthReadsHeader() {
        assertNull(TlsSplitter.firstRecordLength(byteArrayOf(0x16, 3, 1, 0), 4))
        assertEquals(15, TlsSplitter.firstRecordLength(byteArrayOf(0x16, 3, 1, 0, 10), 5))
        assertNull(TlsSplitter.firstRecordLength(byteArrayOf(0x16, 3, 1, 0x50, 0), 5)) // 20480 > 16 KB
    }
}
