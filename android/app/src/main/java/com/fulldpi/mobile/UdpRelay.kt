package com.fulldpi.mobile

import android.os.ParcelFileDescriptor
import android.system.Os
import android.system.OsConstants
import android.util.Log
import java.io.FileInputStream
import java.io.FileOutputStream
import java.io.IOException
import java.net.InetSocketAddress
import java.nio.ByteBuffer
import java.nio.channels.ClosedSelectorException
import java.nio.channels.DatagramChannel
import java.nio.channels.SelectionKey
import java.nio.channels.Selector
import java.util.concurrent.ConcurrentLinkedQueue
import java.util.concurrent.ExecutorService
import java.util.concurrent.Executors
import java.util.concurrent.RejectedExecutionException
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicInteger
import kotlin.random.Random

/**
 * Relays UDP packets read from the VPN TUN interface to the real network and back.
 *
 * - DNS (dst port 53) is answered through [DohResolver.queryWire] on a small thread pool.
 * - Other UDP gets one connected non-blocking [DatagramChannel] per (src port, dst ip, dst port)
 *   flow, multiplexed on a single [Selector] thread.
 * - Optional "fake" datagrams with a low IP TTL are sent before the first real datagram of
 *   voice-range flows (zapret-style, no root).
 * - TCP is not relayed; SYN packets get an RST so apps fail fast instead of hanging.
 *
 * The app itself is not inside the VPN, so sockets opened here bypass the tunnel.
 */
class UdpRelay(
    tun: ParcelFileDescriptor,
    private val resolver: DohResolver,
    private val fakePackets: Boolean,
    private val fakeTtl: Int = DEFAULT_FAKE_TTL,
) {

    companion object {
        private const val TAG = "FullDpiUdp"
        const val DEFAULT_FAKE_TTL = 4
        private const val TUN_READ_BUF = 32767
        private const val DATAGRAM_BUF = 65535
        private const val MAX_TUN_PACKET = 1500
        private const val MAX_FLOWS = 512
        private const val IDLE_MS = 120_000L
        private const val SELECT_TIMEOUT_MS = 1000L
        private const val DNS_THREADS = 4
        private const val FAKE_COUNT = 2
        private const val FAKE_SIZE = 64
        private const val REAL_TTL = 64
        private const val DNS_PORT = 53

        /** Ports where Discord voice servers usually listen (and STUN). */
        fun isVoicePort(port: Int): Boolean = port in 50000..65535 || port in 3478..3481

        private fun flowKey(srcPort: Int, dstIp: Int, dstPort: Int): Long =
            (srcPort.toLong() shl 48) or ((dstIp.toLong() and 0xFFFFFFFFL) shl 16) or dstPort.toLong()
    }

    private class Flow(
        val key: Long,
        val channel: DatagramChannel,
        val srcPort: Int,
        val dstIp: Int,
        val dstPort: Int,
        srcIp: Int,
    ) {
        @Volatile
        var srcIp: Int = srcIp

        @Volatile
        var lastActivity: Long = System.currentTimeMillis()

        @Volatile
        var pfd: ParcelFileDescriptor? = null

        val closed = AtomicBoolean(false)
    }

    private val tunIn = FileInputStream(tun.fileDescriptor)
    private val tunOut = FileOutputStream(tun.fileDescriptor)
    private val writeLock = Any()
    private val running = AtomicBoolean(false)
    private val ipId = AtomicInteger(Random.nextInt())
    private val ttlWarned = AtomicBoolean(false)

    /** Guarded by itself. Access-ordered so the first entry is the least recently used flow. */
    private val flows = LinkedHashMap<Long, Flow>(16, 0.75f, true)
    private val pending = ConcurrentLinkedQueue<Flow>()
    private val readBuf = ByteBuffer.allocate(DATAGRAM_BUF)

    @Volatile
    private var selector: Selector? = null
    private var dnsPool: ExecutorService? = null

    fun start() {
        if (!running.compareAndSet(false, true)) return
        val sel = Selector.open()
        selector = sel
        dnsPool = Executors.newFixedThreadPool(DNS_THREADS) { r ->
            Thread(r, "fulldpi-dns").apply { isDaemon = true }
        }
        Thread({ selectLoop(sel) }, "fulldpi-udp").apply {
            isDaemon = true
            start()
        }
        Thread({ readLoop() }, "fulldpi-tun").apply {
            isDaemon = true
            start()
        }
    }

    /**
     * Stops all threads and closes every channel and the selector. The TUN descriptor itself
     * is owned by the caller; closing it is what unblocks the TUN reader thread.
     */
    fun stop() {
        if (!running.compareAndSet(true, false)) return
        selector?.wakeup()
        dnsPool?.shutdownNow()
        closeAllFlows()
    }

    // ---- TUN reader -------------------------------------------------------------------------

    private fun readLoop() {
        val buf = ByteArray(TUN_READ_BUF)
        try {
            while (running.get()) {
                val n = tunIn.read(buf)
                if (n < 0) break
                if (n == 0) continue
                try {
                    handlePacket(buf, n)
                } catch (e: RuntimeException) {
                    // malformed packet: drop it and keep reading
                }
            }
        } catch (e: IOException) {
            // TUN closed
        }
    }

    private fun handlePacket(buf: ByteArray, len: Int) {
        val udp = Ipv4Packets.parseUdp(buf, len)
        if (udp != null) {
            val payload = buf.copyOfRange(udp.payloadOffset, udp.payloadOffset + udp.payloadLength)
            if (udp.dstPort == DNS_PORT) {
                handleDns(udp, payload)
            } else {
                handleUdp(udp, payload)
            }
            return
        }
        val tcp = Ipv4Packets.parseTcp(buf, len) ?: return
        val isPureSyn = (tcp.flags and Ipv4Packets.TCP_SYN) != 0 && (tcp.flags and Ipv4Packets.TCP_ACK) == 0
        if (isPureSyn) {
            writeToTun(Ipv4Packets.buildTcpRst(tcp, nextId()))
        }
    }

    private fun handleDns(udp: Ipv4Packets.UdpDatagram, query: ByteArray) {
        AppState.dnsQueries.incrementAndGet()
        val pool = dnsPool ?: return
        if (query.size < 12) {
            AppState.dnsFailures.incrementAndGet()
            return
        }
        try {
            pool.execute { answerDns(udp.srcIp, udp.srcPort, udp.dstIp, query) }
        } catch (e: RejectedExecutionException) {
            // shutting down
        }
    }

    private fun answerDns(clientIp: Int, clientPort: Int, serverIp: Int, query: ByteArray) {
        val answer = try {
            resolver.queryWire(query)
        } catch (e: Exception) {
            AppState.dnsFailures.incrementAndGet()
            return
        }
        val packet = Ipv4Packets.buildUdp(serverIp, DNS_PORT, clientIp, clientPort, answer, nextId())
        if (!writeToTun(packet)) AppState.dnsFailures.incrementAndGet()
    }

    private fun handleUdp(udp: Ipv4Packets.UdpDatagram, payload: ByteArray) {
        val key = flowKey(udp.srcPort, udp.dstIp, udp.dstPort)
        var flow = synchronized(flows) { flows[key] }
        if (flow == null || flow.closed.get()) {
            flow = createFlow(key, udp) ?: return
        }
        flow.srcIp = udp.srcIp
        flow.lastActivity = System.currentTimeMillis()
        try {
            flow.channel.write(ByteBuffer.wrap(payload))
            AppState.udpPacketsOut.incrementAndGet()
        } catch (e: IOException) {
            closeFlow(flow)
        }
    }

    private fun createFlow(key: Long, udp: Ipv4Packets.UdpDatagram): Flow? {
        val channel = DatagramChannel.open()
        try {
            channel.configureBlocking(false)
            channel.connect(InetSocketAddress(Ipv4Packets.toInetAddress(udp.dstIp), udp.dstPort))
        } catch (e: Exception) {
            runCatching { channel.close() }
            return null
        }
        val flow = Flow(key, channel, udp.srcPort, udp.dstIp, udp.dstPort, udp.srcIp)
        if (fakePackets && isVoicePort(udp.dstPort)) {
            sendFakes(flow)
        }
        synchronized(flows) {
            while (flows.size >= MAX_FLOWS) {
                val eldest = flows.values.iterator().next()
                closeFlow(eldest)
            }
            flows[key] = flow
        }
        AppState.udpFlows.incrementAndGet()
        pending.add(flow)
        selector?.wakeup()
        return flow
    }

    /**
     * Sends [FAKE_COUNT] junk datagrams with a low IP TTL so they expire before reaching the
     * server but may confuse on-path DPI. The real TTL is restored in a finally block. Failure
     * (for example, a setsockopt error) only skips fakes for this flow.
     */
    private fun sendFakes(flow: Flow) {
        try {
            val pfd = ParcelFileDescriptor.fromDatagramSocket(flow.channel.socket())
            flow.pfd = pfd
            val fd = pfd.fileDescriptor
            Os.setsockoptInt(fd, OsConstants.IPPROTO_IP, OsConstants.IP_TTL, fakeTtl)
            try {
                repeat(FAKE_COUNT) {
                    flow.channel.write(ByteBuffer.wrap(Random.nextBytes(FAKE_SIZE)))
                    AppState.fakesSent.incrementAndGet()
                }
            } finally {
                Os.setsockoptInt(fd, OsConstants.IPPROTO_IP, OsConstants.IP_TTL, REAL_TTL)
            }
        } catch (e: Exception) {
            if (ttlWarned.compareAndSet(false, true)) {
                Log.w(TAG, "Sahte UDP paketleri gönderilemedi; bu akışlarda atlanıyor", e)
            }
        }
    }

    // ---- Selector thread ----------------------------------------------------------------------

    private fun selectLoop(sel: Selector) {
        try {
            while (running.get()) {
                sel.select(SELECT_TIMEOUT_MS)
                registerPending(sel)
                val keys = sel.selectedKeys()
                val it = keys.iterator()
                while (it.hasNext()) {
                    val key = it.next()
                    it.remove()
                    if (!key.isValid || !key.isReadable) continue
                    readFlow(key.attachment() as Flow)
                }
                sweepIdle()
            }
        } catch (e: ClosedSelectorException) {
            // stopped
        } catch (e: IOException) {
            Log.w(TAG, "UDP selector hatası", e)
        } finally {
            closeAllFlows()
            runCatching { sel.close() }
        }
    }

    private fun registerPending(sel: Selector) {
        while (true) {
            val flow = pending.poll() ?: break
            if (flow.closed.get()) continue
            try {
                flow.channel.register(sel, SelectionKey.OP_READ, flow)
            } catch (e: Exception) {
                closeFlow(flow)
            }
        }
    }

    /** Reads all queued datagrams of [flow] and writes each back into the TUN as IPv4/UDP. */
    private fun readFlow(flow: Flow) {
        try {
            while (true) {
                readBuf.clear()
                val n = flow.channel.read(readBuf)
                if (n <= 0) break
                flow.lastActivity = System.currentTimeMillis()
                val packet = Ipv4Packets.buildUdp(
                    flow.dstIp, flow.dstPort, flow.srcIp, flow.srcPort,
                    readBuf.array(), nextId(), payloadOffset = 0, payloadLength = n,
                )
                if (writeToTun(packet)) AppState.udpPacketsIn.incrementAndGet()
            }
        } catch (e: IOException) {
            // e.g. ICMP port unreachable on a connected socket; the next packet recreates the flow
            closeFlow(flow)
        }
    }

    private fun sweepIdle() {
        val now = System.currentTimeMillis()
        val idle = synchronized(flows) { flows.values.filter { now - it.lastActivity > IDLE_MS } }
        for (flow in idle) closeFlow(flow)
    }

    // ---- Helpers ------------------------------------------------------------------------------

    /** Idempotent. Removes the flow from the table, closes its channel and descriptor. */
    private fun closeFlow(flow: Flow) {
        if (!flow.closed.compareAndSet(false, true)) return
        synchronized(flows) {
            if (flows[flow.key] === flow) flows.remove(flow.key)
        }
        AppState.udpFlows.decrementAndGet()
        runCatching { flow.channel.close() }
        runCatching { flow.pfd?.close() }
    }

    private fun closeAllFlows() {
        val all = synchronized(flows) { flows.values.toList() }
        for (flow in all) closeFlow(flow)
    }

    /** Writes exactly one packet to the TUN. Returns false if it was too large or the write failed. */
    private fun writeToTun(packet: ByteArray): Boolean {
        if (packet.size > MAX_TUN_PACKET) return false
        synchronized(writeLock) {
            try {
                tunOut.write(packet)
            } catch (e: IOException) {
                return false
            }
        }
        return true
    }

    private fun nextId(): Int = ipId.incrementAndGet() and 0xFFFF
}
