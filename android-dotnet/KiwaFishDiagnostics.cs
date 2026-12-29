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
    private static readonly object AppendLock = new();

    private static string GetLogPath(Context context) =>
        Path.Combine(context.FilesDir!.AbsolutePath, "jellyfin", "logs", LogFileName);

    public static void Append(Context context, string message)
    {
        try
        {
            var path = GetLogPath(context);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            lock (AppendLock)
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
            ? Directory.EnumerateFiles(logDirectory, "*.log", SearchOption.TopDirectoryOnly)
                .OrderBy(File.GetLastWriteTimeUtc)
                .ToArray()
            : Array.Empty<string>();
        var log = logFiles.Length == 0
            ? "(Todavía no hay archivos de diagnóstico.)"
            : string.Join(System.Environment.NewLine + System.Environment.NewLine, logFiles.Select(file =>
            {
                try
                {
                    return $"===== {Path.GetFileName(file)} ({new FileInfo(file).Length} bytes) ====={System.Environment.NewLine}{File.ReadAllText(file)}";
                }
                catch (Exception ex)
                {
                    return $"===== {Path.GetFileName(file)} ====={System.Environment.NewLine}(No se pudo leer: {ex.GetType().Name}: {ex.Message})";
                }
            }));

        var dataDirectory = Path.Combine(context.FilesDir!.AbsolutePath, "jellyfin", "data");
        var pluginDirectory = Path.Combine(dataDirectory, "plugins");
        var pluginInventory = "(Directorio de plugins todavía no creado.)";
        if (Directory.Exists(pluginDirectory))
        {
            var entries = Directory.EnumerateFileSystemEntries(pluginDirectory)
                .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
                .Select(x => $"{(Directory.Exists(x) ? "DIR " : "FILE ")}{Path.GetFileName(x)}")
                .ToArray();
            pluginInventory = entries.Length == 0 ? "(Directorio de plugins vacío.)" : string.Join(System.Environment.NewLine, entries);
        }

        var appInfo = context.PackageManager?.GetPackageInfo(
            context.PackageName!,
            (Android.Content.PM.PackageInfoFlags)0);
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
Jellyfin data directory: {dataDirectory}
Jellyfin plugin directory: {pluginDirectory}
Plugin directory inventory:
{pluginInventory}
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
