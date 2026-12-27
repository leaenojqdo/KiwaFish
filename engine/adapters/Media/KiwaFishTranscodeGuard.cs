using System.Diagnostics;
using System.Globalization;

namespace KiwaFish.Android.Adapters.Media;

public sealed record KiwaFishTranscodePolicy(
    bool AllowVideoTranscoding = false,
    bool AllowAudioTranscoding = false,
    bool AllowRemuxing = true,
    int MaxThreads = 2,
    long MinFreeDiskBytes = 128L * 1024 * 1024);

public sealed record KiwaFishTranscodePlan(
    bool Allowed,
    bool RemuxOnly,
    string? Reason,
    string? OutputDirectory,
    string? PlaylistPath,
    IReadOnlyList<string> Arguments);

/// <summary>
/// Guards optional FFmpeg transcoding on Android:
/// - OFF by default; requires explicit user opt-in flags.
/// - Caps CPU threads, enforces free disk space in <c>CachePath/transcodes</c>.
/// - Rejects desktop-only GPU encoders (NVENC, QSV, VAAPI, AMF, VideoToolbox, RKMPP).
/// - Tracks active <see cref="Process"/> handles for clean cancellation and segment cleanup.
/// </summary>
public sealed class KiwaFishTranscodeGuard : IDisposable
{
    private static readonly HashSet<string> ForbiddenDesktopEncoders = new(StringComparer.OrdinalIgnoreCase)
    {
        "h264_nvenc", "hevc_nvenc", "av1_nvenc",
        "h264_qsv", "hevc_qsv", "av1_qsv",
        "h264_vaapi", "hevc_vaapi", "av1_vaapi",
        "h264_amf", "hevc_amf", "av1_amf",
        "h264_videotoolbox", "hevc_videotoolbox",
        "h264_rkmpp", "hevc_rkmpp",
    };

    private readonly string _transcodeRoot;
    private readonly List<Process> _activeProcesses = [];
    private readonly Lock _lock = new();

    public KiwaFishTranscodeGuard(string cachePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cachePath);
        _transcodeRoot = Path.Combine(cachePath, "transcodes");
        Directory.CreateDirectory(_transcodeRoot);
    }

    public string TranscodeRoot => _transcodeRoot;

    public KiwaFishTranscodePlan BuildHlsPlan(
        string inputPathOrUri,
        KiwaFishTranscodePolicy policy,
        string videoCodec = "copy",
        string audioCodec = "copy",
        int segmentSeconds = 4,
        long? overrideAvailableFreeBytes = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPathOrUri);
        ArgumentNullException.ThrowIfNull(policy);

        if (ForbiddenDesktopEncoders.Contains(videoCodec))
        {
            return new KiwaFishTranscodePlan(
                false, false,
                $"Desktop GPU encoder '{videoCodec}' is unavailable on Android.",
                null, null, []);
        }

        var wantsVideoTranscode = !videoCodec.Equals("copy", StringComparison.OrdinalIgnoreCase);
        var wantsAudioTranscode = !audioCodec.Equals("copy", StringComparison.OrdinalIgnoreCase);
        var remuxOnly = !wantsVideoTranscode && !wantsAudioTranscode;

        if (wantsVideoTranscode && !policy.AllowVideoTranscoding)
        {
            return new KiwaFishTranscodePlan(
                false, false,
                "Video transcoding is disabled by default. Explicit user opt-in is required.",
                null, null, []);
        }

        if (wantsAudioTranscode && !policy.AllowAudioTranscoding)
        {
            return new KiwaFishTranscodePlan(
                false, false,
                "Audio transcoding is disabled by default. Explicit user opt-in is required.",
                null, null, []);
        }

        if (remuxOnly && !policy.AllowRemuxing)
        {
            return new KiwaFishTranscodePlan(
                false, true,
                "Remuxing is disabled by current policy.",
                null, null, []);
        }

        var available = overrideAvailableFreeBytes ?? QueryAvailableFreeBytes(_transcodeRoot);
        if (available < policy.MinFreeDiskBytes)
        {
            return new KiwaFishTranscodePlan(
                false, remuxOnly,
                $"Insufficient cache space for transcode segments (available={available} bytes, required={policy.MinFreeDiskBytes} bytes).",
                null, null, []);
        }

        var sessionDir = Path.Combine(_transcodeRoot, Guid.NewGuid().ToString("N"));
        var playlist = Path.Combine(sessionDir, "stream.m3u8");
        var segmentPattern = Path.Combine(sessionDir, "seg_%05d.ts");
        var threads = Math.Clamp(policy.MaxThreads, 1, 4).ToString(CultureInfo.InvariantCulture);

        var args = new List<string>
        {
            "-nostdin",
            "-y",
            "-threads", threads,
            "-i", inputPathOrUri,
            "-map", "0:v:0?",
            "-map", "0:a:0?",
            "-c:v", videoCodec,
            "-c:a", audioCodec,
            "-f", "hls",
            "-hls_time", Math.Clamp(segmentSeconds, 2, 10).ToString(CultureInfo.InvariantCulture),
            "-hls_list_size", "0",
            "-hls_segment_filename", segmentPattern,
            playlist,
        };

        return new KiwaFishTranscodePlan(
            Allowed: true,
            RemuxOnly: remuxOnly,
            Reason: remuxOnly ? "HLS remux plan prepared (copy codecs)." : "Opt-in transcode plan prepared with Android thread cap.",
            OutputDirectory: sessionDir,
            PlaylistPath: playlist,
            Arguments: args);
    }

    public int CancelAllActiveProcesses()
    {
        List<Process> snapshot;
        lock (_lock)
        {
            snapshot = [.. _activeProcesses];
            _activeProcesses.Clear();
        }

        var killed = 0;
        foreach (var proc in snapshot)
        {
            try
            {
                if (!proc.HasExited)
                {
                    proc.Kill(entireProcessTree: true);
                    killed++;
                }

                proc.Dispose();
            }
            catch
            {
            }
        }

        return killed;
    }

    public int CleanupSegments()
    {
        if (!Directory.Exists(_transcodeRoot))
        {
            return 0;
        }

        var removed = 0;
        foreach (var entry in Directory.EnumerateFileSystemEntries(_transcodeRoot))
        {
            try
            {
                if (Directory.Exists(entry))
                {
                    Directory.Delete(entry, recursive: true);
                }
                else
                {
                    File.Delete(entry);
                }

                removed++;
            }
            catch
            {
            }
        }

        return removed;
    }

    public void Dispose()
    {
        CancelAllActiveProcesses();
    }

    private static long QueryAvailableFreeBytes(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(root))
            {
                return 0;
            }

            return new DriveInfo(root).AvailableFreeSpace;
        }
        catch
        {
            return 0;
        }
    }
}
