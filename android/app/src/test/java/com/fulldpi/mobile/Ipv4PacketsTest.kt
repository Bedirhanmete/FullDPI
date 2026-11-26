package com.fulldpi.mobile

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class Ipv4PacketsTest {

    private val client = Ipv4Packets.ip(10, 111, 0, 1)
    private val server = Ipv4Packets.ip(162, 159, 128, 5)

    /** Independent ones-complement checksum (test-side, does not reuse production code). */
    private fun onesSum(bytes: ByteArray): Int {
        var s = 0L
        var i = 0
        while (i < bytes.size) {
            val hi = bytes[i].toInt() and 0xFF
            val lo = if (i + 1 < bytes.size) bytes[i + 1].toInt() and 0xFF else 0
            s += (hi shl 8) or lo
            i += 2
        }
        while (s ushr 16 != 0L) s = (s and 0xFFFF) + (s ushr 16)
        return s.toInt()
    }

    private fun ipBytes(ip: Int) = byteArrayOf((ip ushr 24).toByte(), (ip ushr 16).toByte(), (ip ushr 8).toByte(), ip.toByte())

    private fun pseudoHeader(src: Int, dst: Int, proto: Int, len: Int): ByteArray =
        ipBytes(src) + ipBytes(dst) + byteArrayOf(0, proto.toByte(), (len ushr 8).toByte(), len.toByte())

    private fun u16(b: ByteArray, i: Int) = ((b[i].toInt() and 0xFF) shl 8) or (b[i + 1].toInt() and 0xFF)

    private fun udp(payload: ByteArray, id: Int = 0x1234) =
        Ipv4Packets.buildUdp(client, 50001, server, 3478, payload, id)

    @Test
    fun ipv4HeaderChecksumVerifies() {
        val p = udp(byteArrayOf(1, 2, 3))
        assertEquals(0xFFFF, onesSum(p.copyOfRange(0, 20)))
        assertEquals(0xFFFF, Ipv4Packets.onesComplementSum(p, 0, 20))
    }

    @Test
    fun udpChecksumVerifiesWithPseudoHeader() {
        val payload = ByteArray(33) { (it * 7).toByte() } // odd length exercises padding
        val p = udp(payload)
        val segment = p.copyOfRange(20, p.size)
        assertEquals(p.size - 20, u16(p, 24))
        assertEquals(0xFFFF, onesSum(pseudoHeader(client, server, 17, segment.size) + segment))
    }

    @Test
    fun builtPacketRoundTripsThroughParser() {
        val payload = byteArrayOf(9, 8, 7, 6, 5)
        val p = udp(payload)
        val d = Ipv4Packets.parseUdp(p, p.size)
        assertNotNull(d)
        d!!
        assertEquals(client, d.srcIp)
        assertEquals(server, d.dstIp)
        assertEquals(50001, d.srcPort)
        assertEquals(3478, d.dstPort)
        assertArrayEquals(payload, p.copyOfRange(d.payloadOffset, d.payloadOffset + d.payloadLength))
    }

    @Test
    fun parserUsesIhlAndIgnoresTrailingBytes() {
        val payload = byteArrayOf(4, 4)
        val built = udp(payload)
        // Pad with trailing garbage beyond the IP total length; parser must honour total length.
        val padded = built + ByteArray(10) { 0x55 }
        val d = Ipv4Packets.parseUdp(padded, built.size)
        assertNotNull(d)
        assertEquals(2, d!!.payloadLength)
    }

    @Test
    fun fragmentsAreRejected() {
        val p = udp(byteArrayOf(1, 2, 3, 4))
        // More-fragments flag
        val mf = p.copyOf()
        mf[6] = (mf[6].toInt() or 0x20).toByte()
        assertNull(Ipv4Packets.parseUdp(mf, mf.size))
        // Non-zero fragment offset
        val off = p.copyOf()
        off[7] = 0x08
        assertNull(Ipv4Packets.parseUdp(off, off.size))
    }

    @Test
    fun nonUdpAndIpv6AreRejected() {
        val p = udp(byteArrayOf(1))
        val tcpProto = p.copyOf()
        tcpProto[9] = 6
        assertNull(Ipv4Packets.parseUdp(tcpProto, tcpProto.size))

        val v6 = p.copyOf()
        v6[0] = 0x60
        assertNull(Ipv4Packets.parseUdp(v6, v6.size))

        val short = p.copyOf(20)
        assertNull(Ipv4Packets.parseUdp(short, short.size))
    }

    @Test
    fun inconsistentUdpLengthIsRejected() {
        val p = udp(byteArrayOf(1, 2))
        p[24] = 0
        p[25] = 200.toByte() // UDP length larger than the packet
        assertNull(Ipv4Packets.parseUdp(p, p.size))
    }

    /** SYN from client:40000 to server:443, seq 1000, no options. */
    private fun synPacket(seq: Long, flags: Int = 0x02): ByteArray {
        val p = ByteArray(40)
        p[0] = 0x45
        p[2] = 0
        p[3] = 40
        p[8] = 64
        p[9] = 6
        ipBytes(client).copyInto(p, 12)
        ipBytes(server).copyInto(p, 16)
        p[20] = (40000 ushr 8).toByte()
        p[21] = 40000.toByte()
        p[22] = (443 ushr 8).toByte()
        p[23] = 443.toByte()
        p[24] = (seq ushr 24).toByte()
        p[25] = (seq ushr 16).toByte()
        p[26] = (seq ushr 8).toByte()
        p[27] = seq.toByte()
        p[32] = 0x50
        p[33] = flags.toByte()
        p[34] = 0xFF.toByte()
        p[35] = 0xFF.toByte()
        return p
    }

    @Test
    fun tcpRstHasCorrectAckAndChecksums() {
        val syn = Ipv4Packets.parseTcp(synPacket(1000L), 40)
        assertNotNull(syn)
        assertEquals(0x02, syn!!.flags and 0x02)

        val rst = Ipv4Packets.buildTcpRst(syn, 7)
        assertEquals(40, rst.size)
        // IPv4 header: swapped addresses, valid checksum
        assertEquals(server, Ipv4Packets.parseTcp(rst, rst.size)!!.srcIp)
        assertEquals(client, Ipv4Packets.parseTcp(rst, rst.size)!!.dstIp)
        assertEquals(0xFFFF, onesSum(rst.copyOfRange(0, 20)))
        // TCP ports swapped
        assertEquals(443, u16(rst, 20))
        assertEquals(40000, u16(rst, 22))
        // seq = 0, ack = syn seq + 1, flags RST|ACK
        assertEquals(0, u16(rst, 24))
        assertEquals(0, u16(rst, 26))
        assertEquals(0, u16(rst, 28))
        assertEquals(1001, u16(rst, 30))
        assertEquals(0x14, rst[33].toInt() and 0xFF)
        // TCP checksum via pseudo-header
        val seg = rst.copyOfRange(20, 40)
        assertEquals(0xFFFF, onesSum(pseudoHeader(server, client, 6, 20) + seg))
    }

    @Test
    fun tcpRstAckWrapsAroundSequenceSpace() {
        val syn = Ipv4Packets.parseTcp(synPacket(0xFFFFFFFFL), 40)!!
        val rst = Ipv4Packets.buildTcpRst(syn, 1)
        assertEquals(0, u16(rst, 30)) // (0xFFFFFFFF + 1) mod 2^32 == 0
        assertEquals(0, u16(rst, 28))
    }

    @Test
    fun parseTcpRejectsUdpAndSynParserRequiresPureSyn() {
        val udpPacket = udp(byteArrayOf(1))
        assertNull(Ipv4Packets.parseTcp(udpPacket, udpPacket.size))
        assertNull(Ipv4Packets.parseUdp(synPacket(1), 40))
        assertTrue((Ipv4Packets.parseTcp(synPacket(1, flags = 0x12), 40)!!.flags and Ipv4Packets.TCP_ACK) != 0)
    }
}
