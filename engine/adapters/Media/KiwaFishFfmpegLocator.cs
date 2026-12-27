using System.Diagnostics;
using MediaBrowser.MediaEncoding.Encoder;
using Microsoft.Extensions.Logging.Abstractions;

namespace KiwaFish.Android.Adapters.Media;

public enum KiwaFishBinaryOrigin
{
    NotFound,
    AndroidNativeLibraryDir,
    ExplicitOverride,
    HostDevelopmentOnly,
}

public sealed record KiwaFishElfInspection(
    bool IsElf,
    int Bits,
    ushort Machine,
    string ArchitectureLabel);

public sealed record KiwaFishFfmpegEnvironment(
    bool IsAvailable,
    string? FfmpegPath,
    string? FfprobePath,
    KiwaFishBinaryOrigin Origin,
    bool IsAndroidNativeBinary,
    string? ExpectedAbi,
    KiwaFishElfInspection? FfmpegElf,
    KiwaFishElfInspection? FfprobeElf,
    bool VersionValidated,
    string? VersionBanner,
    IReadOnlyList<string> Decoders,
    IReadOnlyList<string> Encoders,
    IReadOnlyList<string> Filters,
    IReadOnlyList<string> HwAccels,
    IReadOnlyList<string> AndroidSafeHwAccels,
    string? Diagnostic);

/// <summary>
/// Locates and validates FFmpeg and FFprobe binaries strictly by ABI and origin.
/// On Android, expects <c>libffmpeg.so</c> and <c>libffprobe.so</c> in
/// <c>applicationInfo.nativeLibraryDir</c> (Android 10+ W^X compliant).
/// Never silently falls back to desktop Linux binaries when targeting Android.
/// </summary>
public static class KiwaFishFfmpegLocator
{
    private const ushort ElfMachineArm = 40;       // EM_ARM (armeabi-v7a)
    private const ushort ElfMachineX8664 = 62;     // EM_X86_64
    private const ushort ElfMachineAArch64 = 183;  // EM_AARCH64 (arm64-v8a)

    private static readonly HashSet<string> DesktopOnlyHwAccels = new(StringComparer.OrdinalIgnoreCase)
    {
        "cuda", "cuvid", "nvenc", "qsv", "vaapi", "dxva2", "d3d11va", "d3d12va",
        "videotoolbox", "vdpau", "amf", "rkmpp", "opencl", "mfx",
    };

    public static KiwaFishElfInspection InspectElf(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        Span<byte> header = stackalloc byte[20];
        var read = fs.Read(header);
        if (read < 20 || header[0] != 0x7F || header[1] != (byte)'E' || header[2] != (byte)'L' || header[3] != (byte)'F')
        {
            return new KiwaFishElfInspection(false, 0, 0, "not-elf");
        }

        var bits = header[4] == 2 ? 64 : header[4] == 1 ? 32 : 0;
        var littleEndian = header[5] == 1;
        ushort machine = littleEndian
            ? (ushort)(header[18] | (header[19] << 8))
            : (ushort)((header[18] << 8) | header[19]);

        var label = machine switch
        {
            ElfMachineAArch64 => "arm64-v8a",
            ElfMachineArm => "armeabi-v7a",
            ElfMachineX8664 => "x86_64",
            _ => $"unknown-machine-{machine}",
        };

        return new KiwaFishElfInspection(true, bits, machine, label);
    }

    public static KiwaFishFfmpegEnvironment LocateAndValidate(
        string? androidNativeLibDir = null,
        string? explicitFfmpegPath = null,
        string? explicitFfprobePath = null,
        bool allowHostFallback = false,
        string? expectedAbi = null)
    {
        string? ffmpeg = null;
        string? ffprobe = null;
        var origin = KiwaFishBinaryOrigin.NotFound;

        if (!string.IsNullOrWhiteSpace(androidNativeLibDir) && Directory.Exists(androidNativeLibDir))
        {
            var candMpeg = Path.Combine(androidNativeLibDir, "libffmpeg.so");
            var candProbe = Path.Combine(androidNativeLibDir, "libffprobe.so");
            if (File.Exists(candMpeg) && File.Exists(candProbe))
            {
                ffmpeg = candMpeg;
                ffprobe = candProbe;
                origin = KiwaFishBinaryOrigin.AndroidNativeLibraryDir;
            }
        }

        if (ffmpeg is null && !string.IsNullOrWhiteSpace(explicitFfmpegPath))
        {
            var candProbe = !string.IsNullOrWhiteSpace(explicitFfprobePath)
                ? explicitFfprobePath
                : DeriveProbePath(explicitFfmpegPath);
            if (File.Exists(explicitFfmpegPath) && File.Exists(candProbe))
            {
                ffmpeg = Path.GetFullPath(explicitFfmpegPath);
                ffprobe = Path.GetFullPath(candProbe);
                origin = KiwaFishBinaryOrigin.ExplicitOverride;
            }
        }

        if (ffmpeg is null && allowHostFallback && !OperatingSystem.IsAndroid())
        {
            var hostMpeg = FindInPath("ffmpeg");
            var hostProbe = FindInPath("ffprobe");
            if (hostMpeg is not null && hostProbe is not null)
            {
                ffmpeg = hostMpeg;
                ffprobe = hostProbe;
                origin = KiwaFishBinaryOrigin.HostDevelopmentOnly;
            }
        }

        if (ffmpeg is null || ffprobe is null)
        {
            return new KiwaFishFfmpegEnvironment(
                IsAvailable: false,
                FfmpegPath: null,
                FfprobePath: null,
                Origin: KiwaFishBinaryOrigin.NotFound,
                IsAndroidNativeBinary: false,
                ExpectedAbi: expectedAbi,
                FfmpegElf: null,
                FfprobeElf: null,
                VersionValidated: false,
                VersionBanner: null,
                Decoders: [],
                Encoders: [],
                Filters: [],
                HwAccels: [],
                AndroidSafeHwAccels: [],
                Diagnostic: "FFmpeg/FFprobe binaries not found for configured nativeLibraryDir/override.");
        }

        var ffmpegElf = InspectElf(ffmpeg);
        var ffprobeElf = InspectElf(ffprobe);
        if (!ffmpegElf.IsElf || !ffprobeElf.IsElf)
        {
            return new KiwaFishFfmpegEnvironment(
                false, ffmpeg, ffprobe, origin, false, expectedAbi, ffmpegElf, ffprobeElf,
                false, null, [], [], [], [], [],
                "Rejected FFmpeg/FFprobe: binary is not a valid ELF executable.");
        }

        if (!string.IsNullOrWhiteSpace(expectedAbi) &&
            (!string.Equals(ffmpegElf.ArchitectureLabel, expectedAbi, StringComparison.OrdinalIgnoreCase) ||
             !string.Equals(ffprobeElf.ArchitectureLabel, expectedAbi, StringComparison.OrdinalIgnoreCase)))
        {
            return new KiwaFishFfmpegEnvironment(
                false, ffmpeg, ffprobe, origin, false, expectedAbi, ffmpegElf, ffprobeElf,
                false, null, [], [], [], [], [],
                $"ABI mismatch: expected '{expectedAbi}', got ffmpeg='{ffmpegElf.ArchitectureLabel}', ffprobe='{ffprobeElf.ArchitectureLabel}'.");
        }

        var validator = new EncoderValidator(NullLogger.Instance, ffmpeg);
        var versionBanner = ReadFirstLine(ffmpeg, "-version");
        var versionValidated = validator.ValidateVersion();
        var decoders = validator.GetDecoders().Order(StringComparer.OrdinalIgnoreCase).ToList();
        var encoders = validator.GetEncoders().Order(StringComparer.OrdinalIgnoreCase).ToList();
        var filters = validator.GetFilters().Order(StringComparer.OrdinalIgnoreCase).ToList();
        var hwaccels = validator.GetHwaccels().Order(StringComparer.OrdinalIgnoreCase).ToList();
        var androidSafeHw = hwaccels.Where(h => !DesktopOnlyHwAccels.Contains(h)).ToList();

        var isAndroidNative = origin == KiwaFishBinaryOrigin.AndroidNativeLibraryDir ||
                              (OperatingSystem.IsAndroid() && ffmpegElf.ArchitectureLabel is "arm64-v8a" or "armeabi-v7a");

        return new KiwaFishFfmpegEnvironment(
            IsAvailable: true,
            FfmpegPath: ffmpeg,
            FfprobePath: ffprobe,
            Origin: origin,
            IsAndroidNativeBinary: isAndroidNative,
            ExpectedAbi: expectedAbi,
            FfmpegElf: ffmpegElf,
            FfprobeElf: ffprobeElf,
            VersionValidated: versionValidated,
            VersionBanner: versionBanner,
            Decoders: decoders,
            Encoders: encoders,
            Filters: filters,
            HwAccels: hwaccels,
            AndroidSafeHwAccels: androidSafeHw,
            Diagnostic: isAndroidNative
                ? "Validated Android native FFmpeg/FFprobe binaries."
                : "Host development FFmpeg/FFprobe validated for non-Android testing only (NOT packaged for Android).");
    }

    public static string DeriveProbePath(string ffmpegPath)
    {
        var dir = Path.GetDirectoryName(ffmpegPath) ?? string.Empty;
        var name = Path.GetFileName(ffmpegPath);
        var probeName = name.Contains("ffmpeg", StringComparison.OrdinalIgnoreCase)
            ? name.Replace("ffmpeg", "ffprobe", StringComparison.OrdinalIgnoreCase)
            : "ffprobe";
        return Path.Combine(dir, probeName);
    }

    private static string? FindInPath(string executable)
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv))
        {
            return null;
        }

        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(dir, executable);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static string? ReadFirstLine(string executable, string arg)
    {
        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = executable,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                },
            };
            proc.StartInfo.ArgumentList.Add(arg);
            proc.Start();
            var line = proc.StandardOutput.ReadLine();
            proc.WaitForExit(3000);
            return line;
        }
        catch
        {
            return null;
        }
    }
}
