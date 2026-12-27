package com.kiwafish.app

import java.io.File

/**
 * Stage 1 runtime configuration contract for future engine integration:
 * - Direct Play is default; transcoding is preserved but disabled until user opt-in.
 * - Network binding defaults strictly to loopback (127.0.0.1).
 */
data class EnginePolicy(
    val allowVideoTranscoding: Boolean = false,
    val allowAudioTranscoding: Boolean = false,
    val allowRemuxing: Boolean = true,
    val bindLan: Boolean = false,
    val httpPort: Int = 8096,
) {
    val bindAddress: String
        get() = if (bindLan) "0.0.0.0" else "127.0.0.1"

    fun toCanonicalJellyfinArgs(
        dataDir: File,
        cacheDir: File,
        configDir: File,
        logDir: File,
        webDir: File,
        ffmpegPath: File?,
    ): List<String> = buildList {
        add("--datadir"); add(dataDir.absolutePath)
        add("--cachedir"); add(cacheDir.absolutePath)
        add("--configdir"); add(configDir.absolutePath)
        add("--logdir"); add(logDir.absolutePath)
        add("--webdir"); add(webDir.absolutePath)
        if (ffmpegPath != null && ffmpegPath.exists()) {
            add("--ffmpeg"); add(ffmpegPath.absolutePath)
        }
        add("--nowebclient"); add("false")
    }
}
