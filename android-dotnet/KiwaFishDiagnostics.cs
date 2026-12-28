using Android.Content;
using Android.OS;

namespace KiwaFish.AndroidHost;

/// <summary>
/// User-shareable diagnostics for the embedded Jellyfin runtime.
/// Logs stay in private app storage until the user explicitly shares them.
/// </summary>
internal static class KiwaFishDiagnostics
{
    private const string LogFileName = "kiwafish-android-diagnostics.log";

    private static string GetLogPath(Context context) =>
        Path.Combine(context.FilesDir!.AbsolutePath, "jellyfin", "logs", LogFileName);

    public static void Append(Context context, string message)
    {
        try
        {
            var path = GetLogPath(context);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.AppendAllText(path, $"[{DateTimeOffset.Now:O}] {message}{System.Environment.NewLine}{System.Environment.NewLine}");
        }
        catch
        {
            // Diagnostics must never prevent Jellyfin from starting or stopping.
        }
    }

    public static string BuildReport(Context context)
    {
        var prefs = context.GetSharedPreferences(KiwaFishServerService.PrefsName, FileCreationMode.Private);
        var state = prefs?.GetString("state", "UNKNOWN") ?? "UNKNOWN";
        var detail = prefs?.GetString("detail", "") ?? "";
        var path = GetLogPath(context);
        var logDirectory = Path.GetDirectoryName(path)!;
        var logFiles = Directory.Exists(logDirectory)
            ? Directory.EnumerateFiles(logDirectory, "*.log")
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .Take(5)
                .OrderBy(File.GetLastWriteTimeUtc)
                .ToArray()
            : Array.Empty<string>();
        var log = logFiles.Length == 0
            ? "(Todavía no hay archivos de diagnóstico.)"
            : string.Join(System.Environment.NewLine + System.Environment.NewLine, logFiles.Select(file =>
            {
                var content = File.ReadAllText(file);
                return $"===== {Path.GetFileName(file)} ====={System.Environment.NewLine}{(content.Length > 25000 ? content[^25000..] : content)}";
            }));
        const int maxLogChars = 60000;
        if (log.Length > maxLogChars)
            log = log[^maxLogChars..];

        var appInfo = context.PackageManager?.GetPackageInfo(
            context.PackageName!,
            Android.Content.PM.PackageInfoFlags.None);
        var nativeDir = context.ApplicationInfo?.NativeLibraryDir ?? "(unavailable)";
        var ffmpeg = Path.Combine(nativeDir, "libffmpeg.so");
        var ffprobe = Path.Combine(nativeDir, "libffprobe.so");

        return $"""
KiwaFish Android diagnostics
App: {context.PackageName}
Version: {appInfo?.VersionName ?? "unknown"}
Device: {Build.Manufacturer} {Build.Model}
Android API: {(int)Build.VERSION.SdkInt}
ABI: {Build.SupportedAbis?.FirstOrDefault() ?? "unknown"}
State: {state}
NativeLibraryDir: {nativeDir}
FFmpeg exists: {File.Exists(ffmpeg)} ({ffmpeg})
FFprobe exists: {File.Exists(ffprobe)} ({ffprobe})

Persisted service error:
{detail}

Diagnostic log:
{log}
""";
    }
}
