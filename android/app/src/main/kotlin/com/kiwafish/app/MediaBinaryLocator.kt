package com.kiwafish.app

import android.content.Context
import android.os.Build
import android.os.StatFs
import java.io.File
import java.io.FileInputStream

data class MediaBinaryReport(
    val nativeLibraryDir: String,
    val ffmpegPath: String,
    val ffprobePath: String,
    val ffmpegPresent: Boolean,
    val ffprobePresent: Boolean,
    val ffmpegExecutable: Boolean,
    val ffprobeExecutable: Boolean,
    val ffmpegArch: String,
    val ffprobeArch: String,
    val primaryDeviceAbi: String,
    val abiMatches: Boolean,
    val transcodeCacheDir: String,
    val subtitleCacheDir: String,
    val freeCacheBytes: Long,
    val diagnostic: String,
)

/**
 * Locates and inspects packaged Android FFmpeg/FFprobe binaries inside
 * `applicationInfo.nativeLibraryDir` (`libffmpeg.so`, `libffprobe.so`).
 * Refuses to use desktop Linux binaries and verifies ELF machine architecture.
 */
object MediaBinaryLocator {
    private const val FFMPEG_NAME = "libffmpeg.so"
    private const val FFPROBE_NAME = "libffprobe.so"

    private const val ELF_MACHINE_ARM = 40
    private const val ELF_MACHINE_X86_64 = 62
    private const val ELF_MACHINE_AARCH64 = 183

    fun inspect(context: Context): MediaBinaryReport {
        val nativeDir = File(context.applicationInfo.nativeLibraryDir)
        val ffmpegFile = File(nativeDir, FFMPEG_NAME)
        val ffprobeFile = File(nativeDir, FFPROBE_NAME)

        val transcodeDir = File(context.cacheDir, "transcodes").apply { mkdirs() }
        val subtitleDir = File(context.cacheDir, "subtitles").apply { mkdirs() }
        val freeBytes = queryFreeBytes(context.cacheDir)
        val deviceAbi = Build.SUPPORTED_ABIS.firstOrNull() ?: "unknown"

        val mpegPresent = ffmpegFile.isFile
        val probePresent = ffprobeFile.isFile
        val mpegExec = mpegPresent && ffmpegFile.canExecute()
        val probeExec = probePresent && ffprobeFile.canExecute()
        val mpegArch = if (mpegPresent) readElfArch(ffmpegFile) else "missing"
        val probeArch = if (probePresent) readElfArch(ffprobeFile) else "missing"

        val abiMatches = mpegPresent && probePresent && mpegArch == deviceAbi && probeArch == deviceAbi
        val diagnostic = when {
            !mpegPresent || !probePresent ->
                "Binarios Android no empaquetados en jniLibs/$deviceAbi (compilar con native/ffmpeg/build-android.sh y Android NDK)."
            !mpegExec || !probeExec ->
                "Binarios encontrados pero sin permiso de ejecución en nativeLibraryDir."
            !abiMatches ->
                "Incompatibilidad ABI: dispositivo=$deviceAbi, ffmpeg=$mpegArch, ffprobe=$probeArch."
            else ->
                "Binarios FFmpeg/FFprobe Android verificados ($deviceAbi)."
        }

        return MediaBinaryReport(
            nativeLibraryDir = nativeDir.absolutePath,
            ffmpegPath = ffmpegFile.absolutePath,
            ffprobePath = ffprobeFile.absolutePath,
            ffmpegPresent = mpegPresent,
            ffprobePresent = probePresent,
            ffmpegExecutable = mpegExec,
            ffprobeExecutable = probeExec,
            ffmpegArch = mpegArch,
            ffprobeArch = probeArch,
            primaryDeviceAbi = deviceAbi,
            abiMatches = abiMatches,
            transcodeCacheDir = transcodeDir.absolutePath,
            subtitleCacheDir = subtitleDir.absolutePath,
            freeCacheBytes = freeBytes,
            diagnostic = diagnostic,
        )
    }

    fun cleanupTempCaches(context: Context): Int {
        var removed = 0
        for (name in listOf("transcodes", "subtitles")) {
            val dir = File(context.cacheDir, name)
            dir.listFiles()?.forEach { entry ->
                if (entry.deleteRecursively()) {
                    removed++
                }
            }
        }
        return removed
    }

    private fun queryFreeBytes(dir: File): Long = try {
        val stat = StatFs(dir.absolutePath)
        stat.availableBytes
    } catch (_: Throwable) {
        0L
    }

    private fun readElfArch(file: File): String = try {
        FileInputStream(file).use { input ->
            val header = ByteArray(20)
            val read = input.read(header)
            if (read < 20 ||
                header[0] != 0x7F.toByte() ||
                header[1] != 'E'.code.toByte() ||
                header[2] != 'L'.code.toByte() ||
                header[3] != 'F'.code.toByte()
            ) {
                return "not-elf"
            }
            val littleEndian = header[5].toInt() == 1
            val machine = if (littleEndian) {
                (header[18].toInt() and 0xFF) or ((header[19].toInt() and 0xFF) shl 8)
            } else {
                ((header[18].toInt() and 0xFF) shl 8) or (header[19].toInt() and 0xFF)
            }
            when (machine) {
                ELF_MACHINE_AARCH64 -> "arm64-v8a"
                ELF_MACHINE_ARM -> "armeabi-v7a"
                ELF_MACHINE_X86_64 -> "x86_64"
                else -> "unknown-$machine"
            }
        }
    } catch (_: Throwable) {
        "unreadable"
    }
}
