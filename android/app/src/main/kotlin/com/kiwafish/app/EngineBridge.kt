package com.kiwafish.app

import org.json.JSONObject
import java.io.File

/**
 * Kotlin-side startup and IPC contract matching C#
 * `engine/KiwaFish.Engine.Host/KiwaFishEngineJsonBridge.cs`.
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
        val pluginsDir: File = File(dataDir, "plugins"),
    ) {
        fun ensureCreated() {
            listOf(dataDir, cacheDir, configDir, logDir, webDir, pluginsDir).forEach { dir ->
                if (!dir.exists()) {
                    dir.mkdirs()
                }
            }
        }
    }

    fun resolveDirectories(filesDir: File, cacheDir: File): EngineDirectories {
        val dataDir = File(filesDir, "jellyfin/data")
        return EngineDirectories(
            dataDir = dataDir,
            cacheDir = File(cacheDir, "jellyfin/cache"),
            configDir = File(filesDir, "jellyfin/config"),
            logDir = File(filesDir, "jellyfin/logs"),
            webDir = File(filesDir, "jellyfin/web"),
            pluginsDir = File(dataDir, "plugins"),
        )
    }

    fun buildCommandJson(
        action: String,
        policy: EnginePolicy,
        dirs: EngineDirectories,
        ffmpegPath: File?,
        androidNativeLibDir: File? = null,
        baseUrl: String = "",
        maxEncodingThreads: Int = 2,
    ): String {
        val config = JSONObject()
            .put("dataDir", dirs.dataDir.absolutePath)
            .put("cacheDir", dirs.cacheDir.absolutePath)
            .put("configDir", dirs.configDir.absolutePath)
            .put("logDir", dirs.logDir.absolutePath)
            .put("webDir", dirs.webDir.absolutePath)
            .put("ffmpegPath", ffmpegPath?.takeIf { it.exists() }?.absolutePath ?: JSONObject.NULL)
            .put("androidNativeLibDir", androidNativeLibDir?.absolutePath ?: JSONObject.NULL)
            .put("allowHostFfmpegFallback", false)
            .put("bindLan", policy.bindLan)
            .put("httpPort", policy.httpPort)
            .put("baseUrl", baseUrl)
            .put("allowVideoTranscoding", policy.allowVideoTranscoding)
            .put("allowAudioTranscoding", policy.allowAudioTranscoding)
            .put("allowRemuxing", policy.allowRemuxing)
            .put("maxEncodingThreads", maxEncodingThreads.coerceIn(1, 4))

        return JSONObject()
            .put("action", action)
            .put("config", config)
            .toString()
    }

    fun buildRegisterLibraryJson(
        id: String,
        displayName: String,
        pathOrUri: String,
        isSafUri: Boolean,
        hasPersistentPermission: Boolean,
    ): String = JSONObject()
        .put("action", "register_library")
        .put(
            "library",
            JSONObject()
                .put("id", id)
                .put("displayName", displayName)
                .put("pathOrUri", pathOrUri)
                .put("isSafUri", isSafUri)
                .put("hasPersistentPermission", hasPersistentPermission),
        )
        .toString()

    fun buildCreateUserJson(
        username: String,
        password: String,
        isAdministrator: Boolean = false,
    ): String = JSONObject()
        .put("action", "create_user")
        .put("username", username)
        .put("password", password)
        .put("isAdministrator", isAdministrator)
        .toString()

    fun buildAuthUserJson(
        username: String,
        password: String,
        deviceId: String,
    ): String = JSONObject()
        .put("action", "auth_user")
        .put("username", username)
        .put("password", password)
        .put("deviceId", deviceId)
        .toString()

    fun buildScanLibraryJson(libraryId: String): String = JSONObject()
        .put("action", "scan_library")
        .put("libraryId", libraryId)
        .toString()

    fun buildTogglePluginJson(pluginId: String, enabled: Boolean): String = JSONObject()
        .put("action", "toggle_plugin")
        .put("pluginId", pluginId)
        .put("enabled", enabled)
        .toString()

    fun buildMediaActionJson(action: String, mediaPath: String): String = JSONObject()
        .put("action", action)
        .put("mediaPath", mediaPath)
        .toString()
}
