package com.kiwafish.app

import android.content.Context
import android.os.Handler
import android.os.Looper
import java.io.File
import java.net.InetAddress
import java.net.ServerSocket
import java.util.concurrent.CopyOnWriteArraySet

enum class KiwaFishLifecycleState {
    STOPPED,
    STARTING,
    READY_PENDING_HTTP_HOST,
    STOPPING,
    FAULTED,
    TIMED_OUT,
}

data class EngineControllerSnapshot(
    val state: KiwaFishLifecycleState,
    val policy: EnginePolicy,
    val dirs: EngineBridge.EngineDirectories,
    val sqliteDbPath: String,
    val portAvailable: Boolean?,
    val portDiagnostic: String?,
    val lastCommandJson: String?,
    val lastError: String?,
    val safSummaries: List<SafTreeSummary>,
    val mediaReport: MediaBinaryReport,
)

/**
 * Application-scoped controller decoupling engine lifecycle, SAF libraries,
 * persistent SQLite directory paths, and port diagnostics from Activity recreation.
 */
class EngineController private constructor(private val appContext: Context) {

    interface Listener {
        fun onSnapshotChanged(snapshot: EngineControllerSnapshot)
    }

    val safBridge = SafStorageBridge(appContext)
    private val prefs = appContext.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
    private val listeners = CopyOnWriteArraySet<Listener>()
    private val mainHandler = Handler(Looper.getMainLooper())

    @Volatile
    private var state: KiwaFishLifecycleState = KiwaFishLifecycleState.STOPPED

    @Volatile
    private var policy: EnginePolicy = EnginePolicy(
        allowVideoTranscoding = prefs.getBoolean(KEY_TRANSCODING, false),
        allowAudioTranscoding = prefs.getBoolean(KEY_TRANSCODING, false),
        bindLan = prefs.getBoolean(KEY_BIND_LAN, false),
        httpPort = prefs.getInt(KEY_HTTP_PORT, 8096),
    )

    @Volatile
    private var lastPortAvailable: Boolean? = null

    @Volatile
    private var lastPortDiagnostic: String? = null

    @Volatile
    private var lastCommandJson: String? = null

    @Volatile
    private var lastError: String? = null

    val directories: EngineBridge.EngineDirectories
        get() = EngineBridge.resolveDirectories(appContext.filesDir, appContext.cacheDir)

    val sqliteDatabasePath: String
        get() = File(directories.dataDir, "jellyfin.db").absolutePath

    fun addListener(listener: Listener) {
        listeners.add(listener)
        listener.onSnapshotChanged(snapshot())
    }

    fun removeListener(listener: Listener) {
        listeners.remove(listener)
    }

    fun updatePolicy(updated: EnginePolicy) {
        policy = updated
        prefs.edit()
            .putBoolean(KEY_TRANSCODING, updated.allowVideoTranscoding)
            .putBoolean(KEY_BIND_LAN, updated.bindLan)
            .putInt(KEY_HTTP_PORT, updated.httpPort)
            .apply()
        notifyListeners()
    }

    fun prepareEngineStart() {
        state = KiwaFishLifecycleState.STARTING
        lastError = null
        try {
            val dirs = directories
            dirs.ensureCreated()
            checkPortAvailability()
            lastCommandJson = EngineBridge.buildCommandJson(
                action = "start",
                policy = policy,
                dirs = dirs,
                ffmpegPath = File(appContext.applicationInfo.nativeLibraryDir, "libffmpeg.so"),
            )
            state = KiwaFishLifecycleState.READY_PENDING_HTTP_HOST
        } catch (t: Throwable) {
            state = KiwaFishLifecycleState.FAULTED
            lastError = t.message ?: t::class.java.simpleName
        }
        prefs.edit().putString(KEY_LAST_STATE, state.name).apply()
        notifyListeners()
    }

    fun markStopped(targetState: KiwaFishLifecycleState = KiwaFishLifecycleState.STOPPED) {
        state = KiwaFishLifecycleState.STOPPING
        safBridge.closeAllTrackedFds()
        MediaBinaryLocator.cleanupTempCaches(appContext)
        lastCommandJson = EngineBridge.buildCommandJson(
            action = "stop",
            policy = policy,
            dirs = directories,
            ffmpegPath = File(appContext.applicationInfo.nativeLibraryDir, "libffmpeg.so"),
        )
        state = targetState
        prefs.edit().putString(KEY_LAST_STATE, state.name).apply()
        notifyListeners()
    }

    fun markFaulted(message: String) {
        state = KiwaFishLifecycleState.FAULTED
        lastError = message
        prefs.edit().putString(KEY_LAST_STATE, state.name).apply()
        notifyListeners()
    }

    fun checkPortAvailability() {
        val port = policy.httpPort
        if (port !in 1024..65535) {
            lastPortAvailable = false
            lastPortDiagnostic = "Puerto $port fuera del rango sin root (1024-65535)."
            notifyListeners()
            return
        }
        try {
            ServerSocket(port, 1, InetAddress.getByName(policy.bindAddress)).use {
                lastPortAvailable = true
                lastPortDiagnostic = "Puerto ${policy.bindAddress}:$port disponible."
            }
        } catch (t: Throwable) {
            lastPortAvailable = false
            lastPortDiagnostic = "Puerto ocupado o no permitido: ${t.message ?: t::class.java.simpleName}"
        }
        notifyListeners()
    }

    fun refreshStorage() = notifyListeners()

    fun snapshot(): EngineControllerSnapshot {
        val summaries = safBridge.getSavedTreeUris().map { safBridge.inspectTree(it) }
        return EngineControllerSnapshot(
            state = state,
            policy = policy,
            dirs = directories,
            sqliteDbPath = sqliteDatabasePath,
            portAvailable = lastPortAvailable,
            portDiagnostic = lastPortDiagnostic,
            lastCommandJson = lastCommandJson,
            lastError = lastError,
            safSummaries = summaries,
            mediaReport = MediaBinaryLocator.inspect(appContext),
        )
    }

    private fun notifyListeners() {
        val snap = snapshot()
        mainHandler.post {
            for (listener in listeners) {
                listener.onSnapshotChanged(snap)
            }
        }
    }

    companion object {
        private const val PREFS_NAME = "kiwafish_engine_prefs"
        private const val KEY_TRANSCODING = "allow_transcoding"
        private const val KEY_BIND_LAN = "bind_lan"
        private const val KEY_HTTP_PORT = "http_port"
        private const val KEY_LAST_STATE = "last_state"

        @Volatile
        private var instance: EngineController? = null

        fun getInstance(context: Context): EngineController =
            instance ?: synchronized(this) {
                instance ?: EngineController(context.applicationContext).also { instance = it }
            }
    }
}
