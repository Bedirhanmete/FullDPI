package com.fulldpi.mobile

import java.io.ByteArrayOutputStream
import java.io.IOException
import java.io.InputStream
import java.net.InetAddress
import java.net.URL
import java.util.concurrent.ConcurrentHashMap
import javax.net.ssl.HttpsURLConnection

/**
 * Resolves host names over DNS-over-HTTPS (RFC 8484) by IP literal, so the lookup
 * does not depend on the poisoned system DNS.
 */
class DohResolver(private val provider: Provider = Provider.CLOUDFLARE) {

    enum class Provider(val primary: String, val secondary: String) {
        CLOUDFLARE("1.1.1.1", "1.0.0.1"),
        GOOGLE("8.8.8.8", "8.8.4.4"),
        QUAD9("9.9.9.9", "149.112.112.112"),
    }

    private class Entry(val addresses: List<InetAddress>, val expiresAtMs: Long)

    private val cache = ConcurrentHashMap<String, Entry>()

    /** Resolves [hostIn] to IPv4 addresses. Throws IOException when nothing usable is found. */
    fun resolve(hostIn: String): List<InetAddress> {
        val host = hostIn.trim().trimEnd('.').lowercase()
        if (host.isEmpty()) throw IOException("Boş ana bilgisayar adı")
        literalAddress(host)?.let { return listOf(it) }

        val now = System.currentTimeMillis()
        cache[host]?.let { entry ->
            if (entry.expiresAtMs > now) return entry.addresses
        }

        val (addresses, ttlSeconds) = queryWithFallback(host)
        val ttlMs = ttlSeconds.coerceIn(MIN_TTL_S, MAX_TTL_S) * 1000L
        cache[host] = Entry(addresses, now + ttlMs)
        return addresses
    }

    private fun queryWithFallback(host: String): Pair<List<InetAddress>, Long> {
        var lastError: Exception? = null
        for (ip in listOf(provider.primary, provider.secondary)) {
            try {
                val answer = queryOnce(ip, host)
                if (answer.addresses.isEmpty()) throw IOException("Kayıt bulunamadı: $host")
                return answer.addresses to answer.minTtl
            } catch (e: Exception) {
                lastError = e
            }
        }
        throw IOException("DNS çözümlenemedi ($host): ${lastError?.message}", lastError)
    }

    private fun queryOnce(ip: String, host: String): DnsWire.Answer {
        val id = kotlin.random.Random.nextInt(0, 0x10000)
        val query = DnsWire.buildQuery(host, id)
        val body = postDnsMessage(ip, query, MAX_RESPONSE)
        val answer = DnsWire.parseResponse(body, id) ?: throw IOException("Geçersiz DNS yanıtı ($ip)")
        if (answer.addresses.any { it.hostAddress == POISON_IP }) {
            throw IOException("Zehirlenmiş DNS yanıtı alındı ($ip)")
        }
        return answer
    }

    /**
     * Forwards a raw DNS wire query (e.g. from the TUN relay) and returns the raw wire response.
     * No record filtering is applied (AAAA, HTTPS, etc. are passed through). The response id must
     * match the query id. Tries the primary and secondary endpoints in order.
     */
    fun queryWire(query: ByteArray): ByteArray {
        if (query.size < 12) throw IOException("DNS sorgusu çok kısa")
        var lastError: Exception? = null
        for (ip in listOf(provider.primary, provider.secondary)) {
            try {
                val body = postDnsMessage(ip, query, MAX_WIRE_RESPONSE)
                if (body.size < 12 || body[0] != query[0] || body[1] != query[1]) {
                    throw IOException("DNS yanıt kimliği eşleşmiyor ($ip)")
                }
                return body
            } catch (e: Exception) {
                lastError = e
            }
        }
        throw IOException("DoH sorgusu başarısız: ${lastError?.message}", lastError)
    }

    /** POSTs an application/dns-message body to the provider endpoint at IP literal [ip]. */
    private fun postDnsMessage(ip: String, query: ByteArray, maxResponse: Int): ByteArray {
        val conn = URL("https://$ip/dns-query").openConnection() as HttpsURLConnection
        try {
            conn.requestMethod = "POST"
            conn.connectTimeout = TIMEOUT_MS
            conn.readTimeout = TIMEOUT_MS
            conn.useCaches = false
            conn.doOutput = true
            conn.setRequestProperty("Content-Type", "application/dns-message")
            conn.setRequestProperty("Accept", "application/dns-message")
            conn.outputStream.use { it.write(query) }
            if (conn.responseCode != 200) throw IOException("DoH HTTP ${conn.responseCode} ($ip)")
            return conn.inputStream.use { readLimited(it, maxResponse) }
        } finally {
            conn.disconnect()
        }
    }

    private fun readLimited(input: InputStream, max: Int): ByteArray {
        val out = ByteArrayOutputStream()
        val buf = ByteArray(1024)
        while (true) {
            val r = input.read(buf)
            if (r < 0) break
            out.write(buf, 0, r)
            if (out.size() > max) throw IOException("DoH yanıtı çok büyük")
        }
        return out.toByteArray()
    }

    companion object {
        /** The address the ISP returns for blocked domains. Never accepted as a result. */
        const val POISON_IP = "195.175.254.2"
        private const val TIMEOUT_MS = 4000
        private const val MAX_RESPONSE = 4096
        private const val MAX_WIRE_RESPONSE = 16384
        private const val MIN_TTL_S = 60L
        private const val MAX_TTL_S = 600L

        /** Returns the address if [host] is an IP literal (IPv4 or bracketed/plain IPv6), else null. */
        fun literalAddress(host: String): InetAddress? {
            val parts = host.split('.')
            if (parts.size == 4 && parts.all { p -> p.isNotEmpty() && p.length <= 3 && p.all { it.isDigit() } }) {
                val bytes = parts.map { it.toInt() }
                if (bytes.all { it in 0..255 }) {
                    return InetAddress.getByAddress(ByteArray(4) { bytes[it].toByte() })
                }
                return null
            }
            if (host.contains(':')) {
                return InetAddress.getByName(host.trim('[', ']'))
            }
            return null
        }
    }
}
