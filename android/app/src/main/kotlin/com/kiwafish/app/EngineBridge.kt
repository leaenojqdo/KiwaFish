package com.kiwafish.app

import org.json.JSONObject
import java.io.File

/**
 * Kotlin-side startup contract matching C# engine/KiwaFish.Engine.Host/KiwaFishEngineJsonBridge.
 * Encapsulates directory provisioning, canonical Jellyfin CLI arguments, and honest runtime
 * diagnostics until the Android-compatible ASP.NET Core / MVC host is linked.
 */
object EngineBridge {

    const val JELLYFIN_BASELINE_TAG = "v12.0"
    const val HOSTING_BLOCKER =
        "NETSDK1082: Microsoft.AspNetCore.App.Runtime.android-arm64 is unavailable on NuGet (HTTP 404)."

    data class EngineDirectories(
        val dataDir: File,
        val cacheDir: File,
        val configDir: File,
        val logDir: File,
        val webDir: File,
    ) {
        fun ensureCreated() {
            listOf(dataDir, cacheDir, configDir, logDir, webDir).forEach { dir ->
                if (!dir.exists()) {
                    dir.mkdirs()
                }
            }
        }
    }

    fun resolveDirectories(filesDir: File, cacheDir: File): EngineDirectories =
        EngineDirectories(
            dataDir = File(filesDir, "jellyfin/data"),
            cacheDir = File(cacheDir, "jellyfin/cache"),
            configDir = File(filesDir, "jellyfin/config"),
            logDir = File(filesDir, "jellyfin/logs"),
            webDir = File(filesDir, "jellyfin/web"),
        )

    fun buildCommandJson(
        action: String,
        policy: EnginePolicy,
        dirs: EngineDirectories,
        ffmpegPath: File?,
    ): String {
        val config = JSONObject()
            .put("dataDir", dirs.dataDir.absolutePath)
            .put("cacheDir", dirs.cacheDir.absolutePath)
            .put("configDir", dirs.configDir.absolutePath)
            .put("logDir", dirs.logDir.absolutePath)
            .put("webDir", dirs.webDir.absolutePath)
            .put("ffmpegPath", ffmpegPath?.takeIf { it.exists() }?.absolutePath ?: JSONObject.NULL)
            .put("bindLan", policy.bindLan)
            .put("httpPort", policy.httpPort)
            .put("allowVideoTranscoding", policy.allowVideoTranscoding)
            .put("allowAudioTranscoding", policy.allowAudioTranscoding)
            .put("allowRemuxing", policy.allowRemuxing)
            .put("maxEncodingThreads", 2)

        return JSONObject()
            .put("action", action)
            .put("config", config)
            .toString()
    }
}
