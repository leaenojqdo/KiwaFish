package com.kiwafish.app

import android.content.Context
import android.os.Handler
import android.os.Looper
import java.io.File
import java.net.InetAddress
import java.net.ServerSocket
import java.util.concurrent.CopyOnWriteArraySet
import java.util.concurrent.Executors
import java.util.concurrent.atomic.AtomicLong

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
    val webBundlePresent: Boolean,
)

/**
 * Application-scoped controller decoupling engine lifecycle, SAF libraries,
 * persistent SQLite directory paths, optional authentic web asset staging,
 * and off-main-thread port diagnostics from Activity recreation.
 */
class EngineController private constructor(private val appContext: Context) {

    interface Listener {
        fun onSnapshotChanged(snapshot: EngineControllerSnapshot)
    }

    val safBridge = SafStorageBridge(appContext)
    private val prefs = appContext.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
    private val listeners = CopyOnWriteArraySet<Listener>()
    private val mainHandler = Handler(Looper.getMainLooper())
    private val ioExecutor = Executors.newSingleThreadExecutor { runnable ->
        Thread(runnable, "kiwafish-engine-io").apply { isDaemon = true }
    }
    private val lifecycleGeneration = AtomicLong(0L)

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

    @Volatile
    private var webBundlePresent: Boolean = false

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
        val gen = lifecycleGeneration.incrementAndGet()
        state = KiwaFishLifecycleState.STARTING
        lastError = null
        notifyListeners()

        // Keep filesystem provisioning, asset staging, and ServerSocket checks off the main thread
        // to avoid ANRs and NetworkOnMainThreadException when invoked from Service.onStartCommand().
        ioExecutor.execute {
            try {
                if (lifecycleGeneration.get() != gen) return@execute
                val dirs = directories
                dirs.ensureCreated()
                webBundlePresent = syncBundledWebAssetsIfPresent(dirs.webDir)

                val currentPolicy = policy
                val (available, diagnostic) = probePort(currentPolicy)
                if (lifecycleGeneration.get() != gen) return@execute

                lastPortAvailable = available
                lastPortDiagnostic = diagnostic
                val nativeDir = File(appContext.applicationInfo.nativeLibraryDir)
                lastCommandJson = EngineBridge.buildCommandJson(
                    action = "start",
                    policy = currentPolicy,
                    dirs = dirs,
                    ffmpegPath = File(nativeDir, "libffmpeg.so"),
                    androidNativeLibDir = nativeDir,
                )
                state = KiwaFishLifecycleState.READY_PENDING_HTTP_HOST
            } catch (t: Throwable) {
                if (lifecycleGeneration.get() != gen) return@execute
                state = KiwaFishLifecycleState.FAULTED
                lastError = t.message ?: t::class.java.simpleName
            }
            prefs.edit().putString(KEY_LAST_STATE, state.name).apply()
            notifyListeners()
        }
    }

    fun markStopped(targetState: KiwaFishLifecycleState = KiwaFishLifecycleState.STOPPED) {
        lifecycleGeneration.incrementAndGet()
        state = KiwaFishLifecycleState.STOPPING
        safBridge.closeAllTrackedFds()
        MediaBinaryLocator.cleanupTempCaches(appContext)
        val nativeDir = File(appContext.applicationInfo.nativeLibraryDir)
        lastCommandJson = EngineBridge.buildCommandJson(
            action = "stop",
            policy = policy,
            dirs = directories,
            ffmpegPath = File(nativeDir, "libffmpeg.so"),
            androidNativeLibDir = nativeDir,
        )
        state = targetState
        prefs.edit().putString(KEY_LAST_STATE, state.name).apply()
        notifyListeners()
    }

    fun markFaulted(message: String) {
        lifecycleGeneration.incrementAndGet()
        state = KiwaFishLifecycleState.FAULTED
        lastError = message
        prefs.edit().putString(KEY_LAST_STATE, state.name).apply()
        notifyListeners()
    }

    fun checkPortAvailability() {
        ioExecutor.execute {
            val (available, diagnostic) = probePort(policy)
            lastPortAvailable = available
            lastPortDiagnostic = diagnostic
            notifyListeners()
        }
    }

    fun refreshStorage() = notifyListeners()

    fun snapshot(): EngineControllerSnapshot {
        val dirs = directories
        val summaries = safBridge.getSavedTreeUris().map { safBridge.inspectTree(it) }
        val localWebReady = webBundlePresent || File(dirs.webDir, "index.html").isFile
        return EngineControllerSnapshot(
            state = state,
            policy = policy,
            dirs = dirs,
            sqliteDbPath = sqliteDatabasePath,
            portAvailable = lastPortAvailable,
            portDiagnostic = lastPortDiagnostic,
            lastCommandJson = lastCommandJson,
            lastError = lastError,
            safSummaries = summaries,
            mediaReport = MediaBinaryLocator.inspect(appContext),
            webBundlePresent = localWebReady,
        )
    }

    private fun probePort(targetPolicy: EnginePolicy): Pair<Boolean, String> {
        val port = targetPolicy.httpPort
        if (port !in 1024..65535) {
            return false to "Puerto $port fuera del rango sin root (1024-65535)."
        }
        return try {
            ServerSocket(port, 1, InetAddress.getByName(targetPolicy.bindAddress)).use {
                true to "Puerto ${targetPolicy.bindAddress}:$port disponible."
            }
        } catch (t: Throwable) {
            false to "Puerto ocupado o no permitido: ${t.message ?: t::class.java.simpleName}"
        }
    }

    /**
     * Stages authentic compiled jellyfin-web assets from APK assets/web/ into filesDir/jellyfin/web/
     * only when actually packaged by web/build-web.sh. Never fabricates placeholder HTML.
     */
    private fun syncBundledWebAssetsIfPresent(targetWebDir: File): Boolean {
        val existingIndex = File(targetWebDir, "index.html")
        val assetFiles = try {
            appContext.assets.list("web") ?: emptyArray()
        } catch (_: Throwable) {
            emptyArray()
        }
        if (!assetFiles.contains("index.html")) {
            return existingIndex.isFile
        }
        copyAssetTree("web", targetWebDir)
        return existingIndex.isFile
    }

    private fun copyAssetTree(assetPath: String, destination: File) {
        val children = appContext.assets.list(assetPath) ?: emptyArray()
        if (children.isEmpty()) {
            destination.parentFile?.mkdirs()
            appContext.assets.open(assetPath).use { input ->
                destination.outputStream().use { output -> input.copyTo(output) }
            }
            return
        }
        destination.mkdirs()
        for (child in children) {
            copyAssetTree("$assetPath/$child", File(destination, child))
        }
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
