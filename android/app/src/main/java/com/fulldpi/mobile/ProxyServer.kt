package com.fulldpi.mobile

import java.io.ByteArrayOutputStream
import java.io.EOFException
import java.io.IOException
import java.io.InputStream
import java.io.OutputStream
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.ServerSocket
import java.net.Socket
import java.net.SocketTimeoutException
import java.net.URI
import java.util.concurrent.ExecutorService
import java.util.concurrent.Executors
import java.util.concurrent.RejectedExecutionException
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicLong

/**
 * Local HTTP proxy on 127.0.0.1. CONNECT tunnels get their first TLS record split
 * (SNI-aware) before the tunnel is pumped; absolute-form HTTP is forwarded as-is.
 * Names are resolved through [DohResolver], never through the system DNS.
 */
class ProxyServer(
    private val resolver: DohResolver,
    private val strategy: TlsSplitter.Strategy,
    private val preferredPort: Int = PREFERRED_PORT,
) {
    companion object {
        const val PREFERRED_PORT = 18119
        private const val MAX_HEAD = 16 * 1024
        private const val HEAD_TIMEOUT_MS = 10_000
        private const val FIRST_RECORD_TIMEOUT_MS = 3_000
        private const val CONNECT_TIMEOUT_MS = 6_000
        private const val BUF_SIZE = 32 * 1024
        private const val CHUNK_DELAY_MS = 10L
    }

    /** Actual listening port (preferred port, or an ephemeral one if that was taken). */
    @Volatile
    var port: Int = 0
        private set

    val activeConnections = AtomicInteger(0)
    val totalConnections = AtomicLong(0)
    val errorCount = AtomicLong(0)

    @Volatile
    var lastError: String? = null
        private set

    @Volatile
    private var running = false
    @Volatile
    private var serverSocket: ServerSocket? = null
    @Volatile
    private var pool: ExecutorService? = null

    @Synchronized
    fun start(): Int {
        check(!running) { "Proxy zaten çalışıyor" }
        val address = InetAddress.getByName("127.0.0.1")
        val ss = ServerSocket()
        ss.reuseAddress = true
        try {
            ss.bind(InetSocketAddress(address, preferredPort))
        } catch (e: IOException) {
            ss.bind(InetSocketAddress(address, 0))
        }
        serverSocket = ss
        port = ss.localPort
        pool = Executors.newCachedThreadPool { r -> Thread(r, "fulldpi-conn").apply { isDaemon = true } }
        running = true
        Thread({ acceptLoop(ss) }, "fulldpi-accept").apply {
            isDaemon = true
            start()
        }
        return port
    }

    @Synchronized
    fun stop() {
        running = false
        runCatching { serverSocket?.close() }
        pool?.shutdownNow()
        serverSocket = null
        pool = null
    }

    private fun acceptLoop(ss: ServerSocket) {
        while (running) {
            val client = try {
                ss.accept()
            } catch (e: IOException) {
                if (running) recordError(e)
                break
            }
            totalConnections.incrementAndGet()
            val p = pool ?: break
            try {
                p.execute { handle(client) }
            } catch (e: RejectedExecutionException) {
                closeQuietly(client)
            }
        }
    }

    private fun handle(client: Socket) {
        activeConnections.incrementAndGet()
        var upstream: Socket? = null
        var replied = false
        try {
            client.tcpNoDelay = true
            client.soTimeout = HEAD_TIMEOUT_MS
            val head = readHead(client.getInputStream())
            val lines = String(head, Charsets.ISO_8859_1).split("\r\n")
            val parts = lines[0].split(' ')
            if (parts.size != 3) {
                writeStatus(client, "400 Bad Request")
                return
            }
            val method = parts[0]
            val target = parts[1]
            val version = parts[2]

            if (method.equals("CONNECT", ignoreCase = true)) {
                val (host, port) = parseHostPort(target, 443)
                upstream = connectTo(host, port)
                client.getOutputStream().run {
                    write("HTTP/1.1 200 Connection Established\r\n\r\n".toByteArray(Charsets.ISO_8859_1))
                    flush()
                }
                replied = true
                forwardFirstRecord(client, upstream)
                pump(client, upstream)
            } else if (target.startsWith("http://", ignoreCase = true)) {
                val uri = URI(target)
                val host = uri.host ?: throw IOException("Geçersiz adres: $target")
                val port = if (uri.port == -1) 80 else uri.port
                var path = uri.rawPath.orEmpty().ifEmpty { "/" }
                if (uri.rawQuery != null) path += "?" + uri.rawQuery
                upstream = connectTo(host, port)
                val rewritten = StringBuilder("$method $path $version\r\n")
                for (line in lines.drop(1)) {
                    if (line.isEmpty()) continue
                    if (line.startsWith("Proxy-Connection:", ignoreCase = true)) continue
                    rewritten.append(line).append("\r\n")
                }
                rewritten.append("\r\n")
                upstream.getOutputStream().run {
                    write(rewritten.toString().toByteArray(Charsets.ISO_8859_1))
                    flush()
                }
                pump(client, upstream)
            } else {
                writeStatus(client, "400 Bad Request")
            }
        } catch (e: Exception) {
            recordError(e)
            if (!replied) writeStatus(client, "502 Bad Gateway")
        } finally {
            closeQuietly(upstream)
            closeQuietly(client)
            activeConnections.decrementAndGet()
        }
    }

    /**
     * Reads the first TLS record from the client (up to 3 s) and writes it to the upstream
     * in the chunks chosen by [strategy]. Anything read beyond the record, or any non-TLS
     * data, is forwarded unchanged.
     */
    private fun forwardFirstRecord(client: Socket, upstream: Socket) {
        val input = client.getInputStream()
        val out = upstream.getOutputStream()
        val buf = ByteArray(BUF_SIZE)
        var n = 0
        client.soTimeout = FIRST_RECORD_TIMEOUT_MS
        try {
            while (true) {
                if (n >= 1 && buf[0] != 0x16.toByte()) break
                if (n >= 5) {
                    val total = TlsSplitter.firstRecordLength(buf, n) ?: break
                    if (n >= total) break
                }
                if (n == buf.size) break
                val r = input.read(buf, n, buf.size - n)
                if (r < 0) break
                n += r
            }
        } catch (e: SocketTimeoutException) {
            // forward whatever arrived
        }

        val recLen = if (n >= 5 && buf[0] == 0x16.toByte()) TlsSplitter.firstRecordLength(buf, n) else null
        if (recLen != null && n >= recLen) {
            val chunks = TlsSplitter.split(buf, recLen, strategy)
            chunks.forEachIndexed { i, chunk ->
                out.write(chunk)
                out.flush()
                if (i < chunks.size - 1) Thread.sleep(CHUNK_DELAY_MS)
            }
            if (n > recLen) {
                out.write(buf, recLen, n - recLen)
            }
        } else if (n > 0) {
            out.write(buf, 0, n)
        }
        out.flush()
        client.soTimeout = 0
    }

    /** Pumps both directions until either side ends, then closes both sockets. */
    private fun pump(client: Socket, upstream: Socket) {
        client.soTimeout = 0
        upstream.soTimeout = 0
        val closeBoth = {
            closeQuietly(client)
            closeQuietly(upstream)
        }
        val reverse = Thread({
            copyStream(upstream.getInputStream(), client.getOutputStream())
            closeBoth()
        }, "fulldpi-pump")
        reverse.isDaemon = true
        reverse.start()
        copyStream(client.getInputStream(), upstream.getOutputStream())
        closeBoth()
    }

    private fun copyStream(from: InputStream, to: OutputStream) {
        val buf = ByteArray(BUF_SIZE)
        try {
            while (true) {
                val r = from.read(buf)
                if (r < 0) break
                to.write(buf, 0, r)
                to.flush()
            }
        } catch (e: IOException) {
            // one side went away; the caller closes both sockets
        }
    }

    private fun connectTo(host: String, port: Int): Socket {
        val addresses = resolver.resolve(host)
        var last: IOException? = null
        for (address in addresses) {
            val s = Socket()
            try {
                s.tcpNoDelay = true
                s.connect(InetSocketAddress(address, port), CONNECT_TIMEOUT_MS)
                return s
            } catch (e: IOException) {
                last = e
                closeQuietly(s)
            }
        }
        throw last ?: IOException("Adres bulunamadı: $host")
    }

    /** Reads bytes one at a time until the blank line that ends the request head. */
    private fun readHead(input: InputStream): ByteArray {
        val out = ByteArrayOutputStream()
        var last4 = 0
        while (true) {
            val b = input.read()
            if (b < 0) throw EOFException("İstek başlığı tamamlanmadan bağlantı kapandı")
            out.write(b)
            last4 = (last4 shl 8) or b
            if (last4 == 0x0D0A0D0A) return out.toByteArray()
            if (out.size() > MAX_HEAD) throw IOException("İstek başlığı çok büyük")
        }
    }

    private fun parseHostPort(target: String, defaultPort: Int): Pair<String, Int> {
        val host: String
        val portPart: String?
        if (target.startsWith("[")) {
            val end = target.indexOf(']')
            if (end < 0) throw IOException("Geçersiz adres: $target")
            host = target.substring(1, end)
            portPart = target.substring(end + 1).removePrefix(":").ifEmpty { null }
        } else {
            val idx = target.lastIndexOf(':')
            if (idx <= 0) return target to defaultPort
            host = target.substring(0, idx)
            portPart = target.substring(idx + 1)
        }
        val port = portPart?.toIntOrNull() ?: defaultPort
        if (port !in 1..65535) throw IOException("Geçersiz port: $target")
        return host to port
    }

    private fun writeStatus(client: Socket, status: String) {
        try {
            client.getOutputStream().run {
                write("HTTP/1.1 $status\r\nConnection: close\r\nContent-Length: 0\r\n\r\n".toByteArray(Charsets.ISO_8859_1))
                flush()
            }
        } catch (e: IOException) {
            // client already gone
        }
    }

    private fun recordError(e: Exception) {
        errorCount.incrementAndGet()
        lastError = e.message ?: e.javaClass.simpleName
    }

    private fun closeQuietly(s: Socket?) {
        try {
            s?.close()
        } catch (e: IOException) {
            // already closed
        }
    }
}
