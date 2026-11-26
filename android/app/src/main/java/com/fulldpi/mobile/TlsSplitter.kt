package com.fulldpi.mobile

/**
 * TLS ClientHello inspection and splitting. Pure Kotlin, no Android imports.
 */
object TlsSplitter {

    enum class Strategy { TLSREC_TCP, TCP, TLSREC, NONE }

    private const val HANDSHAKE_TYPE = 0x16
    private const val CLIENT_HELLO = 0x01
    private const val SNI_EXT = 0x0000
    private const val RECORD_HEADER = 5
    private const val MAX_RECORD_PAYLOAD = 16384

    private fun u8(b: ByteArray, i: Int): Int = b[i].toInt() and 0xFF
    private fun u16(b: ByteArray, i: Int): Int = (u8(b, i) shl 8) or u8(b, i + 1)

    /**
     * Returns the inclusive byte range of the SNI host name inside the TLS record [rec]
     * (only the first [len] bytes are considered), or null if the input is not a complete
     * ClientHello with a server_name extension.
     */
    fun findSni(rec: ByteArray, len: Int): IntRange? {
        val n = minOf(len, rec.size)
        if (n < RECORD_HEADER + 4) return null
        if (u8(rec, 0) != HANDSHAKE_TYPE || u8(rec, 1) != 0x03) return null
        val recEnd = RECORD_HEADER + u16(rec, 3)
        if (recEnd > n) return null
        if (u8(rec, RECORD_HEADER) != CLIENT_HELLO) return null

        var p = RECORD_HEADER + 4 // skip handshake type (1) + length (3)
        p = skipFixed(p, 2, recEnd) ?: return null      // legacy_version
        p = skipFixed(p, 32, recEnd) ?: return null     // random
        p = skipVector(rec, p, 1, recEnd) ?: return null // session_id
        p = skipVector(rec, p, 2, recEnd) ?: return null // cipher_suites
        p = skipVector(rec, p, 1, recEnd) ?: return null // compression_methods
        if (p + 2 > recEnd) return null
        val extEnd = p + 2 + u16(rec, p)
        if (extEnd > recEnd) return null
        p += 2
        while (p + 4 <= extEnd) {
            val type = u16(rec, p)
            val dataLen = u16(rec, p + 2)
            val d = p + 4
            if (d + dataLen > extEnd) return null
            if (type == SNI_EXT) return parseServerName(rec, d, d + dataLen)
            p = d + dataLen
        }
        return null
    }

    private fun skipFixed(p: Int, n: Int, end: Int): Int? = if (p + n <= end) p + n else null

    /** Skips a vector whose length prefix is [lenBytes] (1 or 2) bytes long. */
    private fun skipVector(rec: ByteArray, p: Int, lenBytes: Int, end: Int): Int? {
        return if (lenBytes == 1) {
            if (p + 1 > end) return null
            skipFixed(p + 1, u8(rec, p), end)
        } else {
            if (p + 2 > end) return null
            skipFixed(p + 2, u16(rec, p), end)
        }
    }

    private fun parseServerName(rec: ByteArray, start: Int, end: Int): IntRange? {
        if (start + 2 > end) return null
        val listLen = u16(rec, start)
        val listEnd = start + 2 + listLen
        if (listEnd > end) return null
        var p = start + 2
        while (p + 3 <= listEnd) {
            val nameType = u8(rec, p)
            val nameLen = u16(rec, p + 1)
            val s = p + 3
            if (s + nameLen > listEnd) return null
            if (nameType == 0 && nameLen > 0) return IntRange(s, s + nameLen - 1)
            p = s + nameLen
        }
        return null
    }

    /**
     * Splits the first TLS record of [rec] (first [len] bytes) according to [strategy].
     * Returns the chunks to be written to the socket, in order. Concatenating the TLS
     * payloads of the output reproduces the original handshake bytes.
     * If no SNI is found or the strategy is NONE, returns the input unchanged as one chunk.
     */
    fun split(rec: ByteArray, len: Int, strategy: Strategy): List<ByteArray> {
        val n = minOf(len, rec.size)
        val whole = listOf(rec.copyOf(n))
        if (strategy == Strategy.NONE) return whole
        val sni = findSni(rec, n) ?: return whole
        val recEnd = RECORD_HEADER + u16(rec, 3)
        val mid = (sni.first + sni.last) / 2
        val tail = rec.copyOfRange(recEnd, n) // anything after the first record, forwarded unchanged

        val chunks: List<ByteArray> = when (strategy) {
            Strategy.TCP -> listOf(rec.copyOfRange(0, mid), rec.copyOfRange(mid, recEnd))
            Strategy.TLSREC -> listOf(record(rec, RECORD_HEADER, mid) + record(rec, mid, recEnd))
            Strategy.TLSREC_TCP -> listOf(record(rec, RECORD_HEADER, mid), record(rec, mid, recEnd))
            Strategy.NONE -> return whole
        }
        if (tail.isEmpty()) return chunks
        val out = chunks.toMutableList()
        out[out.lastIndex] = out.last() + tail
        return out
    }

    /** Builds one TLS record whose payload is rec[from until to], reusing rec's version bytes. */
    private fun record(rec: ByteArray, from: Int, to: Int): ByteArray {
        val plen = to - from
        val out = ByteArray(RECORD_HEADER + plen)
        out[0] = HANDSHAKE_TYPE.toByte()
        out[1] = rec[1]
        out[2] = rec[2]
        out[3] = (plen shr 8).toByte()
        out[4] = plen.toByte()
        System.arraycopy(rec, from, out, RECORD_HEADER, plen)
        return out
    }

    /**
     * Returns the total length (header + payload) of the TLS record starting at buf[0],
     * or null if fewer than 5 bytes are available or the declared payload exceeds 16 KB.
     */
    fun firstRecordLength(buf: ByteArray, n: Int): Int? {
        if (n < RECORD_HEADER || buf.size < RECORD_HEADER) return null
        val payload = u16(buf, 3)
        if (payload > MAX_RECORD_PAYLOAD) return null
        return RECORD_HEADER + payload
    }
}
