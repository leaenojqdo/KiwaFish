using System.Text.RegularExpressions;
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
    private const int MaxRelevantLinesPerLog = 2500;
    private const int MaxCharactersPerLog = 1_000_000;
    private static readonly object AppendLock = new();

    private static readonly Regex RelevantLogLine = new(
        @"\b(EMERGENCY|FATAL|CRITICAL|ERROR|WARN(?:ING)?)\b|RemoteStorage|Remote HTTP|Serilog|MediaLibrary|LibraryManager|LibraryMonitor|FFprobe|FFmpeg|ProbeResult|ValidatePath|Scan media|media scan|scan completed|scanning\s+(?:directory|path|folder)|content root|file system|filesystem|permission denied|access denied",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex SecretPattern = new(
        @"(?i)(api[_-]?key|X-Emby-Token|access[_-]?token|refresh[_-]?token|authorization|password)(\s*[""':=]+\s*)([^\s&""',;}]+|""[^""]*"")",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static void Append(Context context, string message)
    {
        try
        {
            var path = GetLogPath(context);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            lock (AppendLock)
                File.AppendAllText(path, $"[{DateTimeOffset.Now:O}] {Redact(message)}{System.Environment.NewLine}{System.Environment.NewLine}");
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
            : string.Join(System.Environment.NewLine + System.Environment.NewLine,
                logFiles.Select(BuildCompactLogSection));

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
KiwaFish Android diagnostics (compact)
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
{Redact(detail)}

Log policy:
- Includes warnings, errors, fatal events, remote storage activity, library scanning and media probing.
- Suppresses routine SQL/Entity Framework command output and unrelated informational noise.
- Credentials and API tokens are redacted before sharing.

Diagnostic logs:
{log}
""";
    }

    private static string BuildCompactLogSection(string file)
    {
        try
        {
            var info = new FileInfo(file);
            var totalLines = 0;
            var retained = new Queue<string>();
            var characters = 0;
            var truncated = false;

            foreach (var rawLine in File.ReadLines(file))
            {
                totalLines++;
                var line = Redact(rawLine);
                if (!RelevantLogLine.IsMatch(line))
                    continue;

                if (line.Length > MaxCharactersPerLog)
                    line = line[..MaxCharactersPerLog];

                while (retained.Count >= MaxRelevantLinesPerLog || characters + line.Length > MaxCharactersPerLog)
                {
                    if (retained.Count == 0)
                        break;
                    characters -= retained.Dequeue().Length;
                    truncated = true;
                }

                if (line.Length <= MaxCharactersPerLog)
                {
                    retained.Enqueue(line);
                    characters += line.Length;
                }
            }

            var output = retained.Count == 0
                ? "(No se encontraron eventos relevantes en este archivo.)"
                : string.Join(System.Environment.NewLine, retained);

            return $"===== {Path.GetFileName(file)} ({info.Length} bytes; {totalLines} líneas; {retained.Count} líneas relevantes{(truncated ? "; salida limitada" : "")}) ====={System.Environment.NewLine}{output}";
        }
        catch (Exception ex)
        {
            return $"===== {Path.GetFileName(file)} ====={System.Environment.NewLine}(No se pudo leer: {ex.GetType().Name}: {ex.Message})";
        }
    }

    private static string Redact(string value) =>
        SecretPattern.Replace(value, match => match.Groups[1].Value + match.Groups[2].Value + "[REDACTED]");

    private static string GetLogPath(Context context) =>
        Path.Combine(context.FilesDir!.AbsolutePath, "jellyfin", "logs", LogFileName);
}
