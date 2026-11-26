package com.fulldpi.mobile

import java.net.InetAddress

/**
 * Pure IPv4 / UDP / TCP packet parsing and building. No Android imports, so it is
 * unit-testable on the JVM. IPv4 addresses are plain Ints in network (big-endian) order.
 */
object Ipv4Packets {

    const val PROTO_TCP = 6
    const val PROTO_UDP = 17
    const val TCP_RST = 0x04
    const val TCP_SYN = 0x02
    const val TCP_ACK = 0x10

    private const val IP_HEADER = 20
    private const val UDP_HEADER = 8
    private const val TCP_HEADER = 20
    private const val DEFAULT_TTL = 64

    class UdpDatagram(
        val srcIp: Int,
        val dstIp: Int,
        val srcPort: Int,
        val dstPort: Int,
        val payloadOffset: Int,
        val payloadLength: Int,
    )

    class TcpSegment(
        val srcIp: Int,
        val dstIp: Int,
        val srcPort: Int,
        val dstPort: Int,
        val seq: Long,
        val flags: Int,
    )

    fun ip(a: Int, b: Int, c: Int, d: Int): Int =
        (a shl 24) or (b shl 16) or (c shl 8) or d

    fun toInetAddress(ip: Int): InetAddress = InetAddress.getByAddress(
        byteArrayOf((ip ushr 24).toByte(), (ip ushr 16).toByte(), (ip ushr 8).toByte(), ip.toByte()),
    )

    /**
     * Parses an IPv4 UDP datagram. Returns null for IPv6, non-UDP, IP fragments (MF set or
     * non-zero offset) and any inconsistent length field.
     */
    fun parseUdp(p: ByteArray, len: Int = p.size): UdpDatagram? {
        val ihl = ipv4HeaderLength(p, len)
        if (ihl < 0 || u8(p, 9) != PROTO_UDP) return null
        val total = u16(p, 2)
        if (total < ihl + UDP_HEADER) return null
        val udpLen = u16(p, ihl + 4)
        if (udpLen < UDP_HEADER || ihl + udpLen > total) return null
        return UdpDatagram(
            srcIp = u32(p, 12),
            dstIp = u32(p, 16),
            srcPort = u16(p, ihl),
            dstPort = u16(p, ihl + 2),
            payloadOffset = ihl + UDP_HEADER,
            payloadLength = udpLen - UDP_HEADER,
        )
    }

    /** Parses the fixed TCP fields of an IPv4 TCP segment (any flags). Null if not TCP over IPv4. */
    fun parseTcp(p: ByteArray, len: Int = p.size): TcpSegment? {
        val ihl = ipv4HeaderLength(p, len)
        if (ihl < 0 || u8(p, 9) != PROTO_TCP) return null
        val total = u16(p, 2)
        if (total < ihl + TCP_HEADER) return null
        return TcpSegment(
            srcIp = u32(p, 12),
            dstIp = u32(p, 16),
            srcPort = u16(p, ihl),
            dstPort = u16(p, ihl + 2),
            seq = u32(p, ihl + 4).toLong() and 0xFFFFFFFFL,
            flags = u8(p, ihl + 13),
        )
    }

    /** Builds an IPv4 + UDP packet with DF set and a correct IPv4 and UDP checksum. */
    fun buildUdp(
        srcIp: Int,
        srcPort: Int,
        dstIp: Int,
        dstPort: Int,
        payload: ByteArray,
        id: Int,
        ttl: Int = DEFAULT_TTL,
        payloadOffset: Int = 0,
        payloadLength: Int = payload.size - payloadOffset,
    ): ByteArray {
        val udpLen = UDP_HEADER + payloadLength
        val total = IP_HEADER + udpLen
        val out = ByteArray(total)
        writeIpv4Header(out, total, id, PROTO_UDP, ttl, srcIp, dstIp)
        putU16(out, IP_HEADER, srcPort)
        putU16(out, IP_HEADER + 2, dstPort)
        putU16(out, IP_HEADER + 4, udpLen)
        putU16(out, IP_HEADER + 6, 0)
        System.arraycopy(payload, payloadOffset, out, IP_HEADER + UDP_HEADER, payloadLength)
        var sum = transportChecksum(PROTO_UDP, srcIp, dstIp, out, IP_HEADER, udpLen)
        if (sum == 0) sum = 0xFFFF // RFC 768: a computed zero is sent as all ones
        putU16(out, IP_HEADER + 6, sum)
        return out
    }

    /**
     * Builds the RST/ACK answer to a SYN: from the SYN's destination back to its source,
     * seq = 0, ack = SYN seq + 1 (the SYN consumes one sequence number).
     */
    fun buildTcpRst(syn: TcpSegment, id: Int): ByteArray {
        val total = IP_HEADER + TCP_HEADER
        val out = ByteArray(total)
        writeIpv4Header(out, total, id, PROTO_TCP, DEFAULT_TTL, syn.dstIp, syn.srcIp)
        val t = IP_HEADER
        putU16(out, t, syn.dstPort)
        putU16(out, t + 2, syn.srcPort)
        putU32(out, t + 4, 0L)
        putU32(out, t + 8, (syn.seq + 1) and 0xFFFFFFFFL)
        out[t + 12] = ((TCP_HEADER / 4) shl 4).toByte()
        out[t + 13] = (TCP_RST or TCP_ACK).toByte()
        putU16(out, t + 14, 0) // window
        putU16(out, t + 16, 0) // checksum placeholder
        putU16(out, t + 18, 0) // urgent pointer
        putU16(out, t + 16, transportChecksum(PROTO_TCP, syn.dstIp, syn.srcIp, out, t, TCP_HEADER))
        return out
    }

    /** Ones-complement sum folded to 16 bits. Over a valid header including its checksum it is 0xFFFF. */
    fun onesComplementSum(buf: ByteArray, off: Int, len: Int): Int = fold(sum(buf, off, len, 0L))

    /** IPv4 header checksum over [off, off+20) with the checksum field set to zero. */
    fun ipv4Checksum(buf: ByteArray, off: Int = 0): Int =
        fold(sum(buf, off, IP_HEADER, 0L)).inv() and 0xFFFF

    private fun ipv4HeaderLength(p: ByteArray, len: Int): Int {
        if (len < IP_HEADER || p.size < len) return -1
        if ((u8(p, 0) ushr 4) != 4) return -1
        val ihl = (u8(p, 0) and 0xF) * 4
        if (ihl < IP_HEADER || ihl > len) return -1
        val total = u16(p, 2)
        if (total < ihl || total > len) return -1
        val fragField = u16(p, 6)
        if ((fragField and 0x2000) != 0 || (fragField and 0x1FFF) != 0) return -1
        return ihl
    }

    private fun writeIpv4Header(out: ByteArray, total: Int, id: Int, proto: Int, ttl: Int, src: Int, dst: Int) {
        out[0] = 0x45
        out[1] = 0
        putU16(out, 2, total)
        putU16(out, 4, id and 0xFFFF)
        putU16(out, 6, 0x4000) // DF
        out[8] = ttl.toByte()
        out[9] = proto.toByte()
        putU16(out, 10, 0)
        putU32(out, 12, src.toLong() and 0xFFFFFFFFL)
        putU32(out, 16, dst.toLong() and 0xFFFFFFFFL)
        putU16(out, 10, ipv4Checksum(out, 0))
    }

    /** TCP/UDP checksum over the pseudo-header and [off, off+len) (checksum field must be zero). */
    private fun transportChecksum(proto: Int, src: Int, dst: Int, buf: ByteArray, off: Int, len: Int): Int {
        var s = (src ushr 16).toLong() + (src and 0xFFFF) + (dst ushr 16) + (dst and 0xFFFF) + proto + len
        s = sum(buf, off, len, s)
        return fold(s).inv() and 0xFFFF
    }

    private fun sum(buf: ByteArray, off: Int, len: Int, init: Long): Long {
        var s = init
        var i = 0
        while (i + 1 < len) {
            s += ((buf[off + i].toInt() and 0xFF) shl 8 or (buf[off + i + 1].toInt() and 0xFF)).toLong()
            i += 2
        }
        if (i < len) s += ((buf[off + i].toInt() and 0xFF) shl 8).toLong()
        return s
    }

    private fun fold(sum: Long): Int {
        var s = sum
        while (s ushr 16 != 0L) s = (s and 0xFFFF) + (s ushr 16)
        return s.toInt()
    }

    private fun u8(b: ByteArray, i: Int): Int = b[i].toInt() and 0xFF

    private fun u16(b: ByteArray, i: Int): Int = ((b[i].toInt() and 0xFF) shl 8) or (b[i + 1].toInt() and 0xFF)

    private fun u32(b: ByteArray, i: Int): Int = (u16(b, i) shl 16) or u16(b, i + 2)

    private fun putU16(b: ByteArray, i: Int, v: Int) {
        b[i] = (v ushr 8).toByte()
        b[i + 1] = v.toByte()
    }

    private fun putU32(b: ByteArray, i: Int, v: Long) {
        b[i] = (v ushr 24).toByte()
        b[i + 1] = (v ushr 16).toByte()
        b[i + 2] = (v ushr 8).toByte()
        b[i + 3] = v.toByte()
    }
}
