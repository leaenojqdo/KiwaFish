package com.kiwafish.app

import android.Manifest
import android.app.Activity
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
import java.io.File

class MainActivity : Activity() {

    private lateinit var safBridge: SafStorageBridge
    private lateinit var statusView: TextView
    private lateinit var storageView: TextView
    private lateinit var shizukuView: TextView
    private lateinit var policyView: TextView
    private var policy = EnginePolicy()

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        safBridge = SafStorageBridge(applicationContext)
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
        column.addView(text(getString(R.string.header_subtitle), 14f, bottomMarginDp = 16))

        statusView = text("", 15f, bold = true, bottomMarginDp = 6)
        column.addView(statusView)
        column.addView(text(getString(R.string.status_engine_pending), 13f, bottomMarginDp = 12))
        column.addView(actionButton(getString(R.string.action_start_service)) {
            startForegroundService(Intent(this, KiwaFishServerService::class.java).apply {
                action = KiwaFishServerService.ACTION_START
            })
            statusView.postDelayed({ refreshUi() }, 200)
        })
        column.addView(actionButton(getString(R.string.action_stop_service)) {
            startService(Intent(this, KiwaFishServerService::class.java).apply {
                action = KiwaFishServerService.ACTION_STOP
            })
            statusView.postDelayed({ refreshUi() }, 200)
        })

        storageView = text("", 13f, topMarginDp = 12, bottomMarginDp = 8)
        column.addView(storageView)
        column.addView(actionButton(getString(R.string.action_pick_folder)) {
            @Suppress("DEPRECATION")
            startActivityForResult(
                Intent(Intent.ACTION_OPEN_DOCUMENT_TREE).apply {
                    addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_GRANT_PERSISTABLE_URI_PERMISSION)
                },
                REQ_PICK_SAF,
            )
        })

        column.addView(Switch(this).apply {
            text = getString(R.string.toggle_transcoding)
            minHeight = dp(48)
            isChecked = policy.allowVideoTranscoding
            setOnCheckedChangeListener { _, checked ->
                policy = policy.copy(allowVideoTranscoding = checked, allowAudioTranscoding = checked)
                refreshUi()
            }
        })
        column.addView(Switch(this).apply {
            text = getString(R.string.toggle_lan)
            minHeight = dp(48)
            isChecked = policy.bindLan
            setOnCheckedChangeListener { _, checked ->
                policy = policy.copy(bindLan = checked)
                refreshUi()
            }
        })
        policyView = text("", 12f, topMarginDp = 6, bottomMarginDp = 12).apply { typeface = Typeface.MONOSPACE }
        column.addView(policyView)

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
        refreshUi()
    }

    @Deprecated("Zero-dependency Stage 1 Activity result")
    override fun onActivityResult(requestCode: Int, resultCode: Int, data: Intent?) {
        super.onActivityResult(requestCode, resultCode, data)
        if (requestCode == REQ_PICK_SAF && resultCode == RESULT_OK) {
            val uri = data?.data ?: return
            safBridge.persistReadPermission(uri, data.flags)
            refreshUi()
        }
    }

    private fun refreshUi() {
        statusView.text = when (KiwaFishServerService.currentState) {
            KiwaFishServerService.EngineState.STOPPED -> getString(R.string.status_stopped)
            KiwaFishServerService.EngineState.READY_PENDING_HTTP_HOST -> getString(R.string.status_service_active)
            KiwaFishServerService.EngineState.TIMED_OUT -> "Servicio detenido por límite FGS"
        }

        val trees = safBridge.getPersistedTreeUris()
        storageView.text = if (trees.isEmpty()) {
            getString(R.string.storage_empty)
        } else {
            trees.joinToString("\n") { uri ->
                val s = safBridge.inspectTree(uri)
                if (s.error != null) "• ${uri.lastPathSegment}: ERROR (${s.error})"
                else "• ${uri.lastPathSegment}: ${s.childCount} elementos (${s.virtualCount} virtuales)"
            }
        }

        val dirs = EngineBridge.resolveDirectories(filesDir, cacheDir)
        val args = policy.toCanonicalJellyfinArgs(
            dirs.dataDir,
            dirs.cacheDir,
            dirs.configDir,
            dirs.logDir,
            dirs.webDir,
            File(applicationInfo.nativeLibraryDir, "libffmpeg.so"),
        )
        policyView.text =
            "baseline=${EngineBridge.JELLYFIN_BASELINE_TAG} | bind=${policy.bindAddress}:${policy.httpPort} | transcoding=${policy.allowVideoTranscoding}\n" +
                "${args.joinToString(" ")}\n" +
                "blocker=${EngineBridge.HOSTING_BLOCKER}"
    }

    private fun text(content: String, sizeSp: Float, bold: Boolean = false, topMarginDp: Int = 0, bottomMarginDp: Int = 0) =
        TextView(this).apply {
            text = content
            textSize = sizeSp
            if (bold) setTypeface(typeface, Typeface.BOLD)
            layoutParams = LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT,
                ViewGroup.LayoutParams.WRAP_CONTENT,
            ).apply {
                topMargin = dp(topMarginDp)
                bottomMargin = dp(bottomMarginDp)
            }
        }

    private fun actionButton(label: String, onClick: () -> Unit) = Button(this).apply {
        text = label
        isAllCaps = false
        minHeight = dp(48)
        layoutParams = LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MATCH_PARENT,
            ViewGroup.LayoutParams.WRAP_CONTENT,
        ).apply { bottomMargin = dp(8) }
        setOnClickListener { onClick() }
    }

    private fun dp(value: Int) = (value * resources.displayMetrics.density).toInt()

    companion object {
        private const val REQ_PICK_SAF = 1001
        private const val REQ_NOTIF = 1002
    }
}
