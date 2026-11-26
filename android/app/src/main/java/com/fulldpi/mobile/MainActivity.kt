package com.fulldpi.mobile

import android.Manifest
import android.content.Intent
import android.content.SharedPreferences
import android.content.pm.PackageManager
import android.graphics.Color
import android.graphics.drawable.GradientDrawable
import android.net.VpnService
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.view.View
import android.widget.AdapterView
import android.widget.ArrayAdapter
import android.widget.Button
import android.widget.CheckBox
import android.widget.Spinner
import android.widget.TextView
import android.app.Activity

class MainActivity : Activity() {

    companion object {
        private const val REQ_VPN = 1
        private const val REQ_NOTIFICATIONS = 2
        private const val PREFS = "fulldpi_prefs"
        private const val KEY_DNS = "dns"
        private const val KEY_METHOD = "method"
        private const val KEY_FAKE_PACKETS = "fake_packets"
        private const val TICK_MS = 1000L

        private val PROVIDERS = arrayOf(
            DohResolver.Provider.CLOUDFLARE,
            DohResolver.Provider.GOOGLE,
            DohResolver.Provider.QUAD9,
        )
        private val STRATEGIES = arrayOf(
            TlsSplitter.Strategy.TLSREC_TCP,
            TlsSplitter.Strategy.TCP,
            TlsSplitter.Strategy.TLSREC,
        )

        private const val COLOR_OFF = "#AA161B"
        private const val COLOR_STARTING = "#976C17"
        private const val COLOR_ON = "#20A43C"
    }

    private lateinit var powerButton: Button
    private lateinit var statusText: TextView
    private lateinit var detailText: TextView
    private lateinit var dnsSpinner: Spinner
    private lateinit var methodSpinner: Spinner
    private lateinit var fakePacketsCheck: CheckBox
    private lateinit var prefs: SharedPreferences

    private val stateListener = AppState.Listener { render() }

    /** Refreshes the live UDP/DNS counters while the activity is visible. */
    private val ticker = object : Runnable {
        override fun run() {
            if (AppState.status == AppState.Status.ON) render()
            handler.postDelayed(this, TICK_MS)
        }
    }
    private val handler by lazy { Handler(Looper.getMainLooper()) }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setContentView(R.layout.activity_main)

        prefs = getSharedPreferences(PREFS, MODE_PRIVATE)
        powerButton = findViewById(R.id.powerButton)
        statusText = findViewById(R.id.statusText)
        detailText = findViewById(R.id.detailText)
        dnsSpinner = findViewById(R.id.dnsSpinner)
        methodSpinner = findViewById(R.id.methodSpinner)
        fakePacketsCheck = findViewById(R.id.fakePacketsCheck)

        setupSpinner(dnsSpinner, R.array.dns_options, KEY_DNS)
        setupSpinner(methodSpinner, R.array.method_options, KEY_METHOD)
        fakePacketsCheck.isChecked = prefs.getBoolean(KEY_FAKE_PACKETS, true)
        fakePacketsCheck.setOnCheckedChangeListener { _, checked ->
            prefs.edit().putBoolean(KEY_FAKE_PACKETS, checked).apply()
        }

        powerButton.setOnClickListener { onPowerClicked() }

        if (savedInstanceState == null && Build.VERSION.SDK_INT >= 33 &&
            checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
        ) {
            requestPermissions(arrayOf(Manifest.permission.POST_NOTIFICATIONS), REQ_NOTIFICATIONS)
        }
        render()
    }

    override fun onStart() {
        super.onStart()
        AppState.addListener(stateListener)
        handler.post(ticker)
        render()
    }

    override fun onStop() {
        handler.removeCallbacks(ticker)
        AppState.removeListener(stateListener)
        super.onStop()
    }

    private fun setupSpinner(spinner: Spinner, optionsRes: Int, key: String) {
        val adapter = ArrayAdapter.createFromResource(this, optionsRes, android.R.layout.simple_spinner_item)
        adapter.setDropDownViewResource(android.R.layout.simple_spinner_dropdown_item)
        spinner.adapter = adapter
        spinner.setSelection(prefs.getInt(key, 0).coerceIn(0, adapter.count - 1))
        spinner.onItemSelectedListener = object : AdapterView.OnItemSelectedListener {
            override fun onItemSelected(parent: AdapterView<*>?, view: View?, position: Int, id: Long) {
                prefs.edit().putInt(key, position).apply()
            }

            override fun onNothingSelected(parent: AdapterView<*>?) {}
        }
    }

    private fun onPowerClicked() {
        when (AppState.status) {
            AppState.Status.ON, AppState.Status.STARTING -> {
                startService(Intent(this, FullDpiVpnService::class.java).setAction(FullDpiVpnService.ACTION_STOP))
            }
            else -> {
                val prepare = VpnService.prepare(this)
                if (prepare != null) {
                    @Suppress("DEPRECATION")
                    startActivityForResult(prepare, REQ_VPN)
                } else {
                    startVpnService()
                }
            }
        }
    }

    @Suppress("DEPRECATION", "OVERRIDE_DEPRECATION")
    override fun onActivityResult(requestCode: Int, resultCode: Int, data: Intent?) {
        super.onActivityResult(requestCode, resultCode, data)
        if (requestCode == REQ_VPN) {
            if (resultCode == RESULT_OK) {
                startVpnService()
            } else {
                AppState.setStatus(AppState.Status.ERROR, getString(R.string.err_vpn_denied))
            }
        }
    }

    @Suppress("OVERRIDE_DEPRECATION")
    override fun onRequestPermissionsResult(requestCode: Int, permissions: Array<out String>, grantResults: IntArray) {
        super.onRequestPermissionsResult(requestCode, permissions, grantResults)
        // Notifications are optional; the VPN works without them (the foreground notice may be hidden).
    }

    private fun startVpnService() {
        val provider = PROVIDERS[dnsSpinner.selectedItemPosition.coerceIn(0, PROVIDERS.size - 1)]
        val strategy = STRATEGIES[methodSpinner.selectedItemPosition.coerceIn(0, STRATEGIES.size - 1)]
        val intent = Intent(this, FullDpiVpnService::class.java)
            .setAction(FullDpiVpnService.ACTION_START)
            .putExtra(FullDpiVpnService.EXTRA_PROVIDER, provider.name)
            .putExtra(FullDpiVpnService.EXTRA_STRATEGY, strategy.name)
            .putExtra(FullDpiVpnService.EXTRA_FAKE_PACKETS, fakePacketsCheck.isChecked)
        startForegroundService(intent)
    }

    private fun render() {
        val status = AppState.status
        val (statusRes, colorHex, buttonRes) = when (status) {
            AppState.Status.OFF -> Triple(R.string.status_off, COLOR_OFF, R.string.btn_start)
            AppState.Status.STARTING -> Triple(R.string.status_starting, COLOR_STARTING, R.string.btn_stop)
            AppState.Status.ON -> Triple(R.string.status_on, COLOR_ON, R.string.btn_stop)
            AppState.Status.ERROR -> Triple(R.string.status_error, COLOR_OFF, R.string.btn_start)
        }
        statusText.setText(statusRes)
        powerButton.setText(buttonRes)
        (powerButton.background.mutate() as GradientDrawable).setColor(Color.parseColor(colorHex))

        detailText.text = when (status) {
            AppState.Status.ERROR -> AppState.detail
            AppState.Status.ON -> buildList {
                AppState.selfTest?.let { add(it) }
                add(getString(R.string.conn_info, AppState.activeConnections, AppState.errorCount))
                add(getString(R.string.udp_info, AppState.udpFlows.get(), AppState.dnsQueries.get()))
                AppState.lastError?.let { add(getString(R.string.last_error, it)) }
            }.joinToString("\n")
            else -> ""
        }
    }
}
