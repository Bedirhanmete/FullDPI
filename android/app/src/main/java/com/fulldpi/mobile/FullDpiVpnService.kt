package com.fulldpi.mobile

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Intent
import android.content.pm.PackageManager
import android.content.pm.ServiceInfo
import android.net.ProxyInfo
import android.net.VpnService
import android.os.Build
import android.os.ParcelFileDescriptor
import java.io.IOException
import java.net.InetSocketAddress
import java.net.Proxy
import java.net.URL
import javax.net.ssl.HttpsURLConnection

/**
 * VPN service that routes the Discord app's traffic into the local proxy (via a system HTTP
 * proxy) and relays its UDP (voice) traffic and DNS through [UdpRelay]. TCP packets that
 * bypass the proxy are answered with RST.
 */
class FullDpiVpnService : VpnService() {

    companion object {
        const val ACTION_START = "com.fulldpi.mobile.START"
        const val ACTION_STOP = "com.fulldpi.mobile.STOP"
        const val EXTRA_PROVIDER = "provider"
        const val EXTRA_STRATEGY = "strategy"
        const val EXTRA_FAKE_PACKETS = "fake_packets"

        private const val CHANNEL_ID = "fulldpi"
        private const val NOTIFICATION_ID = 1
        private const val SELF_TEST_URL = "https://discord.com/api/v10/gateway"
        private const val SELF_TEST_TIMEOUT_MS = 15_000
        private const val MAX_TEST_BODY = 64 * 1024

        /** Apps routed through the VPN. This package is deliberately NOT included. */
        private val TARGET_PACKAGES = listOf("com.discord")
    }

    private var tun: ParcelFileDescriptor? = null
    private var proxy: ProxyServer? = null
    private var udpRelay: UdpRelay? = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        when (intent?.action) {
            ACTION_START -> startVpn(intent)
            ACTION_STOP -> stopVpn()
            else -> if (tun == null) stopSelf()
        }
        return START_NOT_STICKY
    }

    private fun startVpn(intent: Intent) {
        showForeground(getString(R.string.notif_connecting))
        if (tun != null) return

        AppState.setStatus(AppState.Status.STARTING, getString(R.string.notif_connecting))

        val provider = runCatching {
            DohResolver.Provider.valueOf(intent.getStringExtra(EXTRA_PROVIDER) ?: "")
        }.getOrDefault(DohResolver.Provider.CLOUDFLARE)
        val strategy = runCatching {
            TlsSplitter.Strategy.valueOf(intent.getStringExtra(EXTRA_STRATEGY) ?: "")
        }.getOrDefault(TlsSplitter.Strategy.TLSREC_TCP)

        val fakePackets = intent.getBooleanExtra(EXTRA_FAKE_PACKETS, true)

        val installed = TARGET_PACKAGES.filter { isInstalled(it) }
        if (installed.isEmpty()) {
            fail(getString(R.string.err_no_discord))
            return
        }

        try {
            val resolver = DohResolver(provider)
            val p = ProxyServer(resolver, strategy)
            val port = p.start()
            proxy = p
            AppState.attachProxy(p)

            val builder = Builder()
                .setSession("FullDPI")
                .setMtu(1500)
                .addAddress("10.111.0.1", 32)
                .addRoute("0.0.0.0", 0)
                .addDnsServer("1.1.1.1")
                .setHttpProxy(ProxyInfo.buildDirectProxy("127.0.0.1", port))
            for (pkg in installed) {
                builder.addAllowedApplication(pkg)
            }
            val fd = builder.establish() ?: throw IOException(getString(R.string.err_vpn_denied))
            tun = fd
            val relay = UdpRelay(fd, resolver, fakePackets)
            udpRelay = relay
            relay.start()

            showForeground(getString(R.string.notif_connected))
            AppState.setStatus(AppState.Status.ON, getString(R.string.notif_connected))
            AppState.setSelfTest(null, getString(R.string.selftest_running))
            Thread({ runSelfTest(port) }, "fulldpi-selftest").apply {
                isDaemon = true
                start()
            }
        } catch (e: Exception) {
            fail(e.message ?: e.javaClass.simpleName)
        }
    }

    /** Fetches the Discord gateway endpoint through the local proxy. */
    private fun runSelfTest(port: Int) {
        val result: Pair<Boolean, String> = try {
            val httpProxy = Proxy(Proxy.Type.HTTP, InetSocketAddress("127.0.0.1", port))
            val conn = URL(SELF_TEST_URL).openConnection(httpProxy) as HttpsURLConnection
            try {
                conn.connectTimeout = SELF_TEST_TIMEOUT_MS
                conn.readTimeout = SELF_TEST_TIMEOUT_MS
                conn.useCaches = false
                val code = conn.responseCode
                val stream = if (code in 200..299) conn.inputStream else conn.errorStream
                val body = stream?.use { readBounded(it, MAX_TEST_BODY) }.orEmpty()
                val ok = code == 200 && body.contains("\"url\"")
                if (ok) {
                    true to getString(R.string.selftest_ok)
                } else {
                    false to getString(R.string.selftest_fail, "HTTP $code")
                }
            } finally {
                conn.disconnect()
            }
        } catch (e: Exception) {
            false to getString(R.string.selftest_fail, e.message ?: e.javaClass.simpleName)
        }
        AppState.setSelfTest(result.first, result.second)
    }

    /** Reads at most [max] bytes as UTF-8 (readNBytes is API 33+, so read manually). */
    private fun readBounded(input: java.io.InputStream, max: Int): String {
        val out = java.io.ByteArrayOutputStream()
        val buf = ByteArray(4096)
        while (out.size() < max) {
            val r = input.read(buf, 0, minOf(buf.size, max - out.size()))
            if (r < 0) break
            out.write(buf, 0, r)
        }
        return String(out.toByteArray(), Charsets.UTF_8)
    }

    private fun stopVpn() {
        teardown()
        AppState.setStatus(AppState.Status.OFF, "")
        stopForegroundCompat()
        stopSelf()
    }

    private fun fail(message: String) {
        teardown()
        AppState.setStatus(AppState.Status.ERROR, message)
        stopForegroundCompat()
        stopSelf()
    }

    /** Releases the relay, the TUN interface and the proxy. Does not touch [AppState]. */
    private fun teardown() {
        udpRelay?.stop()
        udpRelay = null
        runCatching { tun?.close() }
        tun = null
        proxy?.stop()
        proxy = null
        AppState.attachProxy(null)
    }

    private fun stopForegroundCompat() {
        stopForeground(STOP_FOREGROUND_REMOVE)
    }

    override fun onRevoke() {
        stopVpn()
    }

    override fun onDestroy() {
        teardown()
        if (AppState.status == AppState.Status.ON || AppState.status == AppState.Status.STARTING) {
            AppState.setStatus(AppState.Status.OFF, "")
        }
        super.onDestroy()
    }

    private fun isInstalled(pkg: String): Boolean {
        return try {
            packageManager.getPackageInfo(pkg, 0)
            true
        } catch (e: PackageManager.NameNotFoundException) {
            false
        }
    }

    private fun showForeground(text: String) {
        val manager = getSystemService(NotificationManager::class.java)
        val channel = NotificationChannel(
            CHANNEL_ID,
            getString(R.string.channel_name),
            NotificationManager.IMPORTANCE_LOW,
        )
        manager.createNotificationChannel(channel)

        val openApp = PendingIntent.getActivity(
            this,
            0,
            Intent(this, MainActivity::class.java),
            PendingIntent.FLAG_IMMUTABLE,
        )
        val notification: Notification = Notification.Builder(this, CHANNEL_ID)
            .setContentTitle(getString(R.string.app_name))
            .setContentText(text)
            .setSmallIcon(R.drawable.ic_stat_fulldpi)
            .setContentIntent(openApp)
            .setOngoing(true)
            .build()

        if (Build.VERSION.SDK_INT >= 34) {
            startForeground(NOTIFICATION_ID, notification, ServiceInfo.FOREGROUND_SERVICE_TYPE_SPECIAL_USE)
        } else {
            startForeground(NOTIFICATION_ID, notification)
        }
    }
}
