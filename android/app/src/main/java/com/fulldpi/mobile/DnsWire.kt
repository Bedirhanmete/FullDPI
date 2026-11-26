package com.fulldpi.mobile

import java.io.ByteArrayOutputStream
import java.net.InetAddress
import kotlin.random.Random

/** Minimal DNS wire-format codec (A records only). Pure Kotlin, no Android imports. */
object DnsWire {

    /** [minTtl] is in seconds (0 when there are no A records). */
    class Answer(val addresses: List<InetAddress>, val minTtl: Long)

    private const val TYPE_A = 1
    private const val CLASS_IN = 1

    fun buildQuery(host: String, id: Int = Random.nextInt(0, 0x10000)): ByteArray {
        val out = ByteArrayOutputStream()
        writeU16(out, id and 0xFFFF)
        writeU16(out, 0x0100) // standard query, recursion desired
        writeU16(out, 1)      // QDCOUNT
        writeU16(out, 0)      // ANCOUNT
        writeU16(out, 0)      // NSCOUNT
        writeU16(out, 0)      // ARCOUNT
        val name = host.trimEnd('.')
        require(name.length <= 253) { "Ana bilgisayar adı çok uzun" }
        for (label in name.split('.')) {
            val bytes = label.toByteArray(Charsets.US_ASCII)
            require(bytes.isNotEmpty() && bytes.size <= 63) { "Geçersiz etiket: $label" }
            out.write(bytes.size)
            out.write(bytes)
        }
        out.write(0)
        writeU16(out, TYPE_A)
        writeU16(out, CLASS_IN)
        return out.toByteArray()
    }

    /**
     * Parses a DNS response. Returns null if the message is malformed or the id does not
     * match [expectedId]. NXDOMAIN-style responses (rcode != 0) return an empty answer.
     */
    fun parseResponse(resp: ByteArray, expectedId: Int): Answer? {
        if (resp.size < 12) return null
        if (u16(resp, 0) != (expectedId and 0xFFFF)) return null
        val flags = u16(resp, 2)
        if ((flags and 0x8000) == 0) return null // QR bit must mark a response
        if ((flags and 0x000F) != 0) return Answer(emptyList(), 0)

        val qdCount = u16(resp, 4)
        val anCount = u16(resp, 6)
        var p = 12
        repeat(qdCount) {
            p = skipName(resp, p) ?: return null
            if (p + 4 > resp.size) return null
            p += 4
        }

        val addresses = ArrayList<InetAddress>()
        var minTtl = Long.MAX_VALUE
        repeat(anCount) {
            p = skipName(resp, p) ?: return null
            if (p + 10 > resp.size) return null
            val type = u16(resp, p)
            val klass = u16(resp, p + 2)
            val ttl = u32(resp, p + 4)
            val rdLen = u16(resp, p + 8)
            p += 10
            if (p + rdLen > resp.size) return null
            if (type == TYPE_A && klass == CLASS_IN && rdLen == 4) {
                addresses.add(InetAddress.getByAddress(resp.copyOfRange(p, p + 4)))
                minTtl = minOf(minTtl, ttl)
            }
            p += rdLen
        }
        return Answer(addresses, if (addresses.isEmpty()) 0 else minTtl)
    }

    /**
     * Returns the offset just past a (possibly compressed) domain name starting at [start],
     * or null if it runs past the end of the buffer. Compression pointers are not followed
     * because they always terminate the name in place.
     */
    private fun skipName(buf: ByteArray, start: Int): Int? {
        var p = start
        while (true) {
            if (p >= buf.size) return null
            val len = buf[p].toInt() and 0xFF
            when {
                len == 0 -> return p + 1
                (len and 0xC0) == 0xC0 -> return if (p + 2 <= buf.size) p + 2 else null
                (len and 0xC0) != 0 -> return null // reserved label types
                else -> p += 1 + len
            }
        }
    }

    private fun u16(b: ByteArray, i: Int): Int = ((b[i].toInt() and 0xFF) shl 8) or (b[i + 1].toInt() and 0xFF)

    private fun u32(b: ByteArray, i: Int): Long =
        (((u16(b, i).toLong()) shl 16) or u16(b, i + 2).toLong()) and 0xFFFFFFFFL

    private fun writeU16(out: ByteArrayOutputStream, v: Int) {
        out.write((v shr 8) and 0xFF)
        out.write(v and 0xFF)
    }
}
