package com.kiwafish.app

import android.Manifest
import android.app.Activity
import android.app.ForegroundServiceStartNotAllowedException
import android.content.Intent
import android.content.pm.PackageManager
import android.graphics.Typeface
import android.os.Build
import android.os.Bundle
import android.view.ViewGroup
import android.widget.Button
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.Switch
import android.widget.TextView
import kotlin.concurrent.thread

/**
 * Thin UI controller bound to the application-scoped EngineController.
 * Survives configuration changes without owning server state.
 */
class MainActivity : Activity(), EngineController.Listener {

    private lateinit var controller: EngineController
    private lateinit var statusView: TextView
    private lateinit var storageContainer: LinearLayout
    private lateinit var shizukuView: TextView
    private lateinit var diagnosticsView: TextView
    private lateinit var transcodingSwitch: Switch
    private lateinit var lanSwitch: Switch

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        controller = EngineController.getInstance(applicationContext)

        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU &&
            checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
        ) {
            requestPermissions(arrayOf(Manifest.permission.POST_NOTIFICATIONS), REQ_NOTIF)
        }

        val pad = dp(20)
        val column = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(pad, dp(28), pad, dp(32))
            layoutParams = ViewGroup.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT)
        }

        column.addView(text(getString(R.string.app_name), 26f, bold = true))
        column.addView(text("Integración nativa, motor Jellyfin v12.0 y pruebas (Etapa 6)", 14f, bottomMarginDp = 16))

        statusView = text("", 15f, bold = true, bottomMarginDp = 6)
        column.addView(statusView)
        column.addView(actionButton(getString(R.string.action_start_service)) { startEngineServiceSafely() })
        column.addView(actionButton(getString(R.string.action_stop_service)) {
            startService(Intent(this, KiwaFishServerService::class.java).apply { action = KiwaFishServerService.ACTION_STOP })
        })
        column.addView(actionButton("Comprobar puerto HTTP") {
            thread { controller.checkPortAvailability() }
        })

        column.addView(text("Bibliotecas SAF", 16f, bold = true, topMarginDp = 16, bottomMarginDp = 6))
        storageContainer = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }
        column.addView(storageContainer)
        column.addView(actionButton(getString(R.string.action_pick_folder)) { launchSafPicker() })

        column.addView(text("Política y red", 16f, bold = true, topMarginDp = 16, bottomMarginDp = 6))
        transcodingSwitch = Switch(this).apply {
            text = getString(R.string.toggle_transcoding)
            minHeight = dp(48)
            setOnCheckedChangeListener { _, checked ->
                controller.updatePolicy(
                    controller.snapshot().policy.copy(
                        allowVideoTranscoding = checked,
                        allowAudioTranscoding = checked,
                    ),
                )
            }
        }
        column.addView(transcodingSwitch)
        lanSwitch = Switch(this).apply {
            text = getString(R.string.toggle_lan)
            minHeight = dp(48)
            setOnCheckedChangeListener { _, checked ->
                controller.updatePolicy(controller.snapshot().policy.copy(bindLan = checked))
            }
        }
        column.addView(lanSwitch)

        diagnosticsView = text("", 12f, topMarginDp = 8, bottomMarginDp = 12).apply { typeface = Typeface.MONOSPACE }
        column.addView(diagnosticsView)

        shizukuView = text(getString(R.string.shizuku_unknown), 13f, bottomMarginDp = 8)
        column.addView(shizukuView)
        column.addView(actionButton(getString(R.string.action_check_shizuku)) {
            val s = ShizukuCapabilityBridge.probe(this)
            shizukuView.text = "${s.availability}: ${s.detail}"
        })

        setContentView(ScrollView(this).apply {
            isFillViewport = true
            addView(column)
        })
    }

    override fun onStart() {
        super.onStart()
        controller.addListener(this)
    }

    override fun onStop() {
        controller.removeListener(this)
        super.onStop()
    }

    override fun onSnapshotChanged(snapshot: EngineControllerSnapshot) {
        statusView.text = when (snapshot.state) {
            KiwaFishLifecycleState.STOPPED -> getString(R.string.status_stopped)
            KiwaFishLifecycleState.STARTING -> "Iniciando servicios del motor…"
            KiwaFishLifecycleState.READY_PENDING_HTTP_HOST -> getString(R.string.status_service_active)
            KiwaFishLifecycleState.STOPPING -> "Deteniendo y sincronizando SQLite…"
            KiwaFishLifecycleState.TIMED_OUT -> "Servicio detenido por límite FGS"
            KiwaFishLifecycleState.FAULTED -> "Error: ${snapshot.lastError ?: "desconocido"}"
        }

        if (transcodingSwitch.isChecked != snapshot.policy.allowVideoTranscoding) {
            transcodingSwitch.isChecked = snapshot.policy.allowVideoTranscoding
        }
        if (lanSwitch.isChecked != snapshot.policy.bindLan) {
            lanSwitch.isChecked = snapshot.policy.bindLan
        }

        storageContainer.removeAllViews()
        if (snapshot.safSummaries.isEmpty()) {
            storageContainer.addView(text(getString(R.string.storage_empty), 13f, bottomMarginDp = 8))
        } else {
            for (summary in snapshot.safSummaries) {
                val label = summary.treeUri.lastPathSegment ?: summary.treeUri.toString()
                val detail = if (summary.requiresReauthorization) {
                    "• $label — REVOCADO (${summary.error})"
                } else {
                    "• $label — ${summary.childCount} elementos (${summary.virtualCount} virtuales)"
                }
                storageContainer.addView(text(detail, 13f, bottomMarginDp = 4))
                if (summary.requiresReauthorization) {
                    storageContainer.addView(actionButton("Reautorizar $label") { launchSafPicker() })
                }
                storageContainer.addView(actionButton("Quitar $label") {
                    controller.safBridge.forgetTree(summary.treeUri)
                    controller.refreshStorage()
                })
            }
        }

        val portInfo = snapshot.portDiagnostic ?: "Puerto no comprobado"
        val media = snapshot.mediaReport
        val freeMb = media.freeCacheBytes / (1024L * 1024L)
        diagnosticsView.text =
            "baseline=${EngineBridge.JELLYFIN_BASELINE_TAG} | bind=${snapshot.policy.bindAddress}:${snapshot.policy.httpPort}\n" +
                "playback=DirectPlay(${!snapshot.policy.allowVideoTranscoding}) | transcodeOptIn=${snapshot.policy.allowVideoTranscoding}\n" +
                "ffmpeg=${if (media.abiMatches) "OK(${media.ffmpegArch})" else media.ffmpegArch} | cacheLibre=${freeMb}MB\n" +
                "pluginsDir=${snapshot.dirs.pluginsDir.absolutePath} | webBundle=${if (snapshot.webBundlePresent) "OK" else "FALTA(dist/)"}\n" +
                "webDir=${snapshot.dirs.webDir.absolutePath}\n" +
                "mediaDiag=${media.diagnostic}\n" +
                "port=$portInfo\n" +
                "sqlite=${snapshot.sqliteDbPath}\n" +
                "blocker=${EngineBridge.HOSTING_BLOCKER}"
    }

    @Deprecated("Zero-dependency Stage 3 Activity result")
    override fun onActivityResult(requestCode: Int, resultCode: Int, data: Intent?) {
        super.onActivityResult(requestCode, resultCode, data)
        if (requestCode == REQ_PICK_SAF && resultCode == RESULT_OK) {
            val uri = data?.data ?: return
            controller.safBridge.persistReadPermission(uri, data.flags)
            controller.refreshStorage()
        }
    }

    private fun startEngineServiceSafely() {
        val intent = Intent(this, KiwaFishServerService::class.java).apply {
            action = KiwaFishServerService.ACTION_START
        }
        try {
            startForegroundService(intent)
        } catch (ex: Throwable) {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S && ex is ForegroundServiceStartNotAllowedException) {
                controller.markFaulted("Android bloqueó el inicio FGS en segundo plano.")
            } else {
                controller.markFaulted(ex.message ?: ex::class.java.simpleName)
            }
        }
    }

    private fun launchSafPicker() {
        @Suppress("DEPRECATION")
        startActivityForResult(controller.safBridge.buildAuthorizeTreeIntent(), REQ_PICK_SAF)
    }

    private fun text(content: String, sizeSp: Float, bold: Boolean = false, topMarginDp: Int = 0, bottomMarginDp: Int = 0) =
        TextView(this).apply {
            text = content
            textSize = sizeSp
            if (bold) setTypeface(typeface, Typeface.BOLD)
            layoutParams = LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply {
                topMargin = dp(topMarginDp)
                bottomMargin = dp(bottomMarginDp)
            }
        }

    private fun actionButton(label: String, onClick: () -> Unit) = Button(this).apply {
        text = label
        isAllCaps = false
        minHeight = dp(48)
        layoutParams = LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply {
            bottomMargin = dp(6)
        }
        setOnClickListener { onClick() }
    }

    private fun dp(value: Int) = (value * resources.displayMetrics.density).toInt()

    companion object {
        private const val REQ_PICK_SAF = 1001
        private const val REQ_NOTIF = 1002
    }
}
