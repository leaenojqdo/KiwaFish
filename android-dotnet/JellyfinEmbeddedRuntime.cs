using System.Net.Http;
using System.Diagnostics;
using System.Xml.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Android.Content;
using Android.Content.Res;
using Jellyfin.Server;

namespace KiwaFish.AndroidHost;

/// <summary>
/// Starts the real upstream Jellyfin Server entry point from the managed assemblies
/// linked into the .NET Android APK. Jellyfin owns its normal ASP.NET Core/Kestrel pipeline.
/// </summary>
internal static class JellyfinEmbeddedRuntime
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static Task? _serverTask;
    private static SafAwareFileSystemProvider? _safProvider;
    private static SafHttpBridge? _safBridge;

    public static async Task StartAsync(Context context, CancellationToken token)
    {
        await Gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (_serverTask is not { IsCompleted: false })
            {
                var root = Path.Combine(context.FilesDir!.AbsolutePath, "jellyfin");
                await StageServerSetupTemplateAsync(context, root, token).ConfigureAwait(false);

                var webDirectory = Path.Combine(root, "web");
                Directory.CreateDirectory(webDirectory);
                await StageWebAssetsAsync(context, webDirectory, token).ConfigureAwait(false);
                if (!File.Exists(Path.Combine(webDirectory, "index.html")))
                    throw new FileNotFoundException("No se encontró la distribución real de Jellyfin Web dentro del APK.");

                var data = Path.Combine(root, "data");
                var config = Path.Combine(root, "config");
                var cache = Path.Combine(root, "cache");
                var logs = Path.Combine(root, "logs");
                var plugins = Path.Combine(data, "plugins");
                foreach (var directory in new[] { data, config, cache, logs, plugins }) Directory.CreateDirectory(directory);
                KiwaFishDiagnostics.Append(context,
                    $"JELLYFIN PATHS data='{data}' config='{config}' cache='{cache}' logs='{logs}' plugins='{plugins}' pluginDirectoryExists={Directory.Exists(plugins)}");

                EnsureLoopbackNetworkConfig(config);
                EnsureAndroidLoggingConfig(config);
                SafLibraryRegistry.Initialize(context);
                _safProvider ??= new SafAwareFileSystemProvider(context.ApplicationContext ?? context);
                _safProvider.InvalidateCache();
                _safBridge ??= new SafHttpBridge(context.ApplicationContext ?? context, _safProvider);
                SafAwareFileSystem.Install(context.ApplicationContext ?? context, _safProvider, _safBridge);
                var nativeLibraryDirectory = context.ApplicationInfo?.NativeLibraryDir;
                if (string.IsNullOrWhiteSpace(nativeLibraryDirectory))
                    throw new InvalidOperationException("Android no informó ApplicationInfo.NativeLibraryDir; no se puede localizar FFmpeg.");
                var ffmpegPath = Path.Combine(nativeLibraryDirectory, "libffmpeg.so");
                var ffprobePath = Path.Combine(nativeLibraryDirectory, "libffprobe.so");
                if (!File.Exists(ffmpegPath) || !File.Exists(ffprobePath))
                    throw new FileNotFoundException($"Faltan los ejecutables Android de Jellyfin. FFmpeg: {ffmpegPath} ({File.Exists(ffmpegPath)}); FFprobe: {ffprobePath} ({File.Exists(ffprobePath)}). Comprueba el empaquetado de libffmpeg.so y libffprobe.so.");

                KiwaFishDiagnostics.Append(context, $"NativeLibraryDir={nativeLibraryDirectory}; FFmpeg={ffmpegPath}; FFprobe={ffprobePath}");
                await ValidateExecutableAsync(ffmpegPath, "FFmpeg", context, token).ConfigureAwait(false);
                await ValidateExecutableAsync(ffprobePath, "FFprobe", context, token).ConfigureAwait(false);

                var args = new[]
                {
                    "--ffmpeg", ffmpegPath,
                    "--datadir", data,
                    "--configdir", config,
                    "--cachedir", cache,
                    "--logdir", logs,
                    "--webdir", webDirectory,
                    "--nonetchange"
                };

                // This is the pinned upstream Program.Main orchestration with a cancellation-aware
                // lifecycle wrapper applied by engine/patches/0002-embedded-host-lifecycle.patch.
                _serverTask = Program.RunEmbeddedAsync(args, token);
            }
        }
        finally { Gate.Release(); }

        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        var deadline = DateTime.UtcNow.AddMinutes(10);
        while (DateTime.UtcNow < deadline && !token.IsCancellationRequested)
        {
            if (Program.EmbeddedStartupException is { } startupFailure)
                throw new InvalidOperationException("Jellyfin informó un error durante el arranque.", startupFailure);
            if (_serverTask?.IsFaulted == true) await _serverTask.ConfigureAwait(false);
            if (_serverTask?.IsCompleted == true)
                throw new InvalidOperationException("El proceso upstream de Jellyfin terminó antes de responder.");
            try
            {
                using var response = await client.GetAsync("http://127.0.0.1:8096/health", token).ConfigureAwait(false);
                if (response.IsSuccessStatusCode) return;
            }
            // Android's Xamarin HTTP handler can surface a refused loopback
            // connection as WebException (wrapping Java.Net.ConnectException),
            // rather than HttpRequestException. During startup this is transient:
            // Kestrel may simply not be listening yet. Keep polling; the upstream
            // task/EmbeddedStartupException checks above still surface real failures.
            catch (System.Net.WebException) { }
            catch (HttpRequestException) { }
            catch (TaskCanceledException) when (!token.IsCancellationRequested) { }

            // During startup, upstream SetupServer intentionally serves its status page
            // with HTTP 503 while the main Jellyfin host is still initializing. Treat that
            // HTML page as available so the user can watch progress instead of waiting for
            // main-host /health before the UI can be opened.
            try
            {
                using var setupResponse = await client.GetAsync("http://127.0.0.1:8096/", token).ConfigureAwait(false);
                if (setupResponse.StatusCode == System.Net.HttpStatusCode.ServiceUnavailable &&
                    string.Equals(setupResponse.Content.Headers.ContentType?.MediaType, "text/html", StringComparison.OrdinalIgnoreCase))
                    return;
            }
            // Android's Xamarin HTTP handler can surface a refused loopback
            // connection as WebException (wrapping Java.Net.ConnectException),
            // rather than HttpRequestException. During startup this is transient:
            // Kestrel may simply not be listening yet. Keep polling; the upstream
            // task/EmbeddedStartupException checks above still surface real failures.
            catch (System.Net.WebException) { }
            catch (HttpRequestException) { }
            catch (TaskCanceledException) when (!token.IsCancellationRequested) { }
            await Task.Delay(1000, token).ConfigureAwait(false);
        }
        token.ThrowIfCancellationRequested();
        throw new TimeoutException("Jellyfin no respondió en http://127.0.0.1:8096/health dentro de diez minutos.");
    }

    private static async Task ValidateExecutableAsync(string path, string label, Context context, CancellationToken token)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = path,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("-version");
        KiwaFishDiagnostics.Append(context, $"PRECHECK {label}: executing '{path} -version'");

        try
        {
            using var process = Process.Start(startInfo)
                ?? throw new InvalidOperationException($"Android no pudo crear el proceso {label}.");
            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            try
            {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                throw new TimeoutException($"{label} no respondió a -version en 20 segundos.");
            }

            var stdout = await stdoutTask.ConfigureAwait(false);
            var stderr = await stderrTask.ConfigureAwait(false);
            KiwaFishDiagnostics.Append(context, $"PRECHECK {label}: exit={process.ExitCode}{Environment.NewLine}STDOUT:{Environment.NewLine}{stdout}{Environment.NewLine}STDERR:{Environment.NewLine}{stderr}");
            if (process.ExitCode != 0 || !stdout.Contains(label == "FFmpeg" ? "ffmpeg version" : "ffprobe version", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"{label} no superó la validación de ejecución (-version). Código: {process.ExitCode}. Salida: {stdout}. Error: {stderr}");
        }
        catch (Exception ex)
        {
            KiwaFishDiagnostics.Append(context, $"PRECHECK {label} FAILED: {ex}");
            throw;
        }
    }

    public static async Task MonitorAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            if (Program.EmbeddedStartupException is { } startupException)
                throw new InvalidOperationException("Jellyfin reported a startup failure.", startupException);

            var serverTask = _serverTask;
            if (serverTask is null)
                throw new InvalidOperationException("Jellyfin upstream startup task disappeared unexpectedly.");
            if (serverTask.IsCompleted)
            {
                await serverTask.ConfigureAwait(false);
                throw new InvalidOperationException("Jellyfin upstream server exited unexpectedly.");
            }
            await Task.Delay(1000, token).ConfigureAwait(false);
        }
    }

    public static async Task StopAsync()
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            try
            {
                Program.StopEmbedded();
                if (_serverTask is not null)
                {
                    var completed = await Task.WhenAny(_serverTask, Task.Delay(TimeSpan.FromSeconds(60))).ConfigureAwait(false);
                    if (completed != _serverTask)
                        throw new TimeoutException("Jellyfin no completó el apagado ordenado en 60 segundos.");
                    await _serverTask.ConfigureAwait(false);
                    _serverTask = null;
                }
            }
            finally
            {
                // Never leave the loopback media bridge listening after a failed shutdown.
                _safBridge?.Dispose();
                _safBridge = null;
            }
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async Task StageServerSetupTemplateAsync(Context context, string root, CancellationToken token)
    {
        const string templateAsset = "jellyfin/server/ServerSetupApp/index.mstemplate.html";
        var serverDirectory = Path.Combine(root, "server");
        var templatePath = Path.Combine(serverDirectory, "ServerSetupApp", "index.mstemplate.html");
        Directory.CreateDirectory(Path.GetDirectoryName(templatePath)!);
        await using (var input = context.Assets!.Open(templateAsset))
        await using (var output = File.Create(templatePath))
            await input.CopyToAsync(output, token).ConfigureAwait(false);

        // Preserve Jellyfin's server-side static resources (Swagger/Redoc) and make
        // them the ASP.NET Core content root for UseStaticFiles().
        await CopyAssetTreeAsync(
            context.Assets!,
            "jellyfin/server/wwwroot",
            Path.Combine(serverDirectory, "wwwroot"),
            token).ConfigureAwait(false);
        Environment.CurrentDirectory = serverDirectory;

        // Upstream SetupServer reads this template before it starts the main Kestrel host.
        Environment.SetEnvironmentVariable("JELLYFIN_SERVER_SETUP_TEMPLATE", templatePath);
    }

    private static async Task StageWebAssetsAsync(Context context, string destination, CancellationToken token)
    {
        var marker = Path.Combine(destination, ".kiwafish-web-staged");
        var appVersion = context.PackageManager?.GetPackageInfo(
            context.PackageName!,
            (Android.Content.PM.PackageInfoFlags)0)?.VersionName ?? "unknown";
        var markerVersion = $"12.4|{appVersion}";
        if (File.Exists(marker) &&
            string.Equals(await File.ReadAllTextAsync(marker, token).ConfigureAwait(false), markerVersion, StringComparison.Ordinal))
            return;
        if (Directory.Exists(destination))
            foreach (var file in Directory.EnumerateFiles(destination, "*", SearchOption.AllDirectories))
                File.Delete(file);
        await CopyAssetTreeAsync(context.Assets!, "jellyfin/web", destination, token).ConfigureAwait(false);
        Directory.CreateDirectory(destination);
        await File.WriteAllTextAsync(marker, markerVersion, token).ConfigureAwait(false);
    }

    private static async Task CopyAssetTreeAsync(AssetManager assets, string assetPath, string destination, CancellationToken token)
    {
        var children = assets.List(assetPath) ?? Array.Empty<string>();
        if (children.Length == 0)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            await using var input = assets.Open(assetPath);
            await using var output = File.Create(destination);
            await input.CopyToAsync(output, token).ConfigureAwait(false);
            return;
        }
        Directory.CreateDirectory(destination);
        foreach (var child in children)
            await CopyAssetTreeAsync(assets, assetPath + "/" + child, Path.Combine(destination, child), token).ConfigureAwait(false);
    }

    private static void EnsureAndroidLoggingConfig(string configDirectory)
    {
        // Jellyfin's bundled logging.default.json uses named Serilog sinks. Android's
        // packaged runtime does not reliably expose dependency metadata for automatic
        // sink discovery, so explicitly list the assemblies before Serilog reads it.
        var path = Path.Combine(configDirectory, "logging.default.json");
        JsonObject root;
        if (File.Exists(path))
        {
            root = JsonNode.Parse(File.ReadAllText(path)) as JsonObject
                ?? throw new InvalidDataException("Jellyfin logging.default.json must contain a JSON object.");
        }
        else
        {
            root = JsonNode.Parse("""
            {
              "Serilog": {
                "MinimumLevel": {
                  "Default": "Information",
                  "Override": {
                    "Microsoft": "Warning",
                    "System": "Warning"
                  }
                },
                "WriteTo": [
                  { "Name": "Console", "Args": { "outputTemplate": "[{Timestamp:HH:mm:ss.fff}] [{Level:u3}] [{ThreadId}] {SourceContext}: {Message:lj}{NewLine}{Exception}" } },
                  { "Name": "Async", "Args": { "configure": [
                    { "Name": "File", "Args": { "path": "%JELLYFIN_LOG_DIR%//log_.log", "rollingInterval": "Day", "retainedFileCountLimit": 3, "rollOnFileSizeLimit": true, "fileSizeLimitBytes": 100000000, "outputTemplate": "[{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz}] [{Level:u3}] [{ThreadId}] {SourceContext}: {Message}{NewLine}{Exception}" } }
                  ] } }
                ],
                "Enrich": [ "FromLogContext", "WithThreadId" ]
              }
            }
            """) as JsonObject ?? new JsonObject();
        }

        var serilog = root["Serilog"] as JsonObject ?? new JsonObject();
        root["Serilog"] = serilog;
        var usingAssemblies = serilog["Using"] as JsonArray ?? new JsonArray();
        foreach (var assembly in new[] { "Serilog.Sinks.Console", "Serilog.Sinks.Async", "Serilog.Sinks.File", "Serilog.Enrichers.Thread" })
        {
            if (!usingAssemblies.Any(node => string.Equals(node?.GetValue<string>(), assembly, StringComparison.Ordinal)))
                usingAssemblies.Add(assembly);
        }
        serilog["Using"] = usingAssemblies;

        var minimumLevel = serilog["MinimumLevel"] as JsonObject ?? new JsonObject();
        serilog["MinimumLevel"] = minimumLevel;
        var overrides = minimumLevel["Override"] as JsonObject ?? new JsonObject();
        minimumLevel["Override"] = overrides;
        overrides["Microsoft.EntityFrameworkCore.Database.Command"] = "Warning";

        File.WriteAllText(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        KiwaFishDiagnostics.Append(Android.App.Application.Context,
            "JELLYFIN LOGGING: ensured explicit Serilog sink assemblies and suppressed routine EF database command logging.");
    }

    private static void EnsureLoopbackNetworkConfig(string configDirectory)
    {
        var path = Path.Combine(configDirectory, "network.xml");
        var document = File.Exists(path)
            ? XDocument.Load(path)
            : new XDocument(new XElement("NetworkConfiguration"));
        var root = document.Root ?? new XElement("NetworkConfiguration");
        if (document.Root is null)
            document.Add(root);

        // This first integrated build is intentionally loopback-only. Reapply these
        // values on every start so an earlier wizard/configuration cannot expose Kestrel
        // or Jellyfin discovery on the LAN before the LAN feature is implemented.
        root.SetElementValue("EnableIPv4", true);
        root.SetElementValue("EnableIPv6", false);
        root.SetElementValue("EnableRemoteAccess", false);
        root.SetElementValue("AutoDiscovery", false);
        var addresses = root.Element("LocalNetworkAddresses");
        if (addresses is null)
        {
            addresses = new XElement("LocalNetworkAddresses");
            root.Add(addresses);
        }
        addresses.ReplaceNodes(new XElement("string", "127.0.0.1"));
        document.Save(path);
    }
}
