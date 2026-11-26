package com.fulldpi.mobile

import android.os.Handler
import android.os.Looper
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicLong

/**
 * Process-wide status shared by the service and the activity.
 * Listeners are always invoked on the main thread.
 */
object AppState {

    enum class Status { OFF, STARTING, ON, ERROR }

    fun interface Listener {
        fun onAppStateChanged()
    }

    @Volatile
    var status: Status = Status.OFF
        private set

    /** Human-readable detail (error message while in ERROR state). */
    @Volatile
    var detail: String = ""
        private set

    /** Result text of the Discord API self-test, null if not run yet. */
    @Volatile
    var selfTest: String? = null
        private set

    @Volatile
    var selfTestOk: Boolean? = null
        private set

    /** UDP relay counters. Reset when a new connection attempt starts. */
    val udpFlows = AtomicInteger(0)
    val udpPacketsOut = AtomicLong(0)
    val udpPacketsIn = AtomicLong(0)
    val dnsQueries = AtomicLong(0)
    val dnsFailures = AtomicLong(0)
    val fakesSent = AtomicLong(0)

    @Volatile
    private var proxy: ProxyServer? = null

    private val listeners = CopyOnWriteArrayList<Listener>()
    private val mainHandler by lazy { Handler(Looper.getMainLooper()) }

    val activeConnections: Int
        get() = proxy?.activeConnections?.get() ?: 0

    val errorCount: Long
        get() = proxy?.errorCount?.get() ?: 0L

    val lastError: String?
        get() = proxy?.lastError

    fun setStatus(newStatus: Status, text: String = "") {
        status = newStatus
        detail = text
        if (newStatus == Status.OFF || newStatus == Status.STARTING) {
            selfTest = null
            selfTestOk = null
        }
        if (newStatus == Status.STARTING) {
            udpFlows.set(0)
            udpPacketsOut.set(0)
            udpPacketsIn.set(0)
            dnsQueries.set(0)
            dnsFailures.set(0)
            fakesSent.set(0)
        }
        notifyListeners()
    }

    fun setSelfTest(ok: Boolean?, text: String?) {
        selfTestOk = ok
        selfTest = text
        notifyListeners()
    }

    fun attachProxy(p: ProxyServer?) {
        proxy = p
        notifyListeners()
    }

    fun addListener(listener: Listener) {
        listeners.addIfAbsent(listener)
    }

    fun removeListener(listener: Listener) {
        listeners.remove(listener)
    }

    private fun notifyListeners() {
        mainHandler.post {
            for (l in listeners) l.onAppStateChanged()
        }
    }
}
