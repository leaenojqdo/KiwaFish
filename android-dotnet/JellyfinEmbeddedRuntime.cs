using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.Loader;
using Android.Content;
using Android.Content.Res;

namespace KiwaFish.AndroidHost;

/// <summary>
/// Loads the genuine upstream Jellyfin Server publish output and matching ASP.NET Core managed runtime
/// assemblies from APK assets into the .NET for Android Mono runtime.
/// </summary>
internal static class JellyfinEmbeddedRuntime
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static Task? _serverTask;
    private static Assembly? _serverAssembly;
    private static string? _runtimeDirectory;
    private static int _stopRequested;

    public static async Task StartAsync(Context context, CancellationToken token)
    {
        await Gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (_serverTask is { IsCompleted: false }) return;
            Volatile.Write(ref _stopRequested, 0);
            _runtimeDirectory = Path.Combine(context.FilesDir!.AbsolutePath, "jellyfin", "runtime");
            var root = Path.Combine(context.FilesDir.AbsolutePath, "jellyfin");
            var webDirectory = Path.Combine(root, "web");
            Directory.CreateDirectory(_runtimeDirectory);
            Directory.CreateDirectory(webDirectory);
            await StageAssetsAsync(context, "jellyfin/runtime", _runtimeDirectory, token).ConfigureAwait(false);
            await StageAssetsAsync(context, "jellyfin/web", webDirectory, token).ConfigureAwait(false);
            if (!File.Exists(Path.Combine(webDirectory, "index.html")))
                throw new FileNotFoundException("No se encontró la distribución real de Jellyfin Web dentro del APK.");

            var data = Path.Combine(root, "data");
            var config = Path.Combine(root, "config");
            var cache = Path.Combine(root, "cache");
            var logs = Path.Combine(root, "logs");
            foreach (var path in new[] { data, config, cache, logs }) Directory.CreateDirectory(path);

            EnsureLoopbackNetworkConfig(config);
            InstallAssemblyResolver(_runtimeDirectory);
            var serverPath = Path.Combine(_runtimeDirectory, "jellyfin.dll");
            if (!File.Exists(serverPath)) throw new FileNotFoundException("Falta jellyfin.dll del servidor upstream.", serverPath);
            _serverAssembly = AssemblyLoadContext.Default.Assemblies.FirstOrDefault(a =>
                string.Equals(a.GetName().Name, "jellyfin", StringComparison.OrdinalIgnoreCase))
                ?? AssemblyLoadContext.Default.LoadFromAssemblyPath(serverPath);
            var program = _serverAssembly.GetType("Jellyfin.Server.Program", throwOnError: true)!;
            var run = program.GetMethod("RunEmbeddedAsync", BindingFlags.Public | BindingFlags.Static)
                ?? throw new MissingMethodException("El parche Android RunEmbeddedAsync no está presente en Jellyfin.Server.");
            var args = new[] { "--datadir", data, "--configdir", config, "--cachedir", cache, "--logdir", logs, "--webdir", webDirectory };
            _serverTask = (Task?)run.Invoke(null, new object[] { args, token })
                ?? throw new InvalidOperationException("Jellyfin no devolvió una tarea de arranque.");
        }
        finally { Gate.Release(); }

        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        var deadline = DateTime.UtcNow.AddMinutes(5);
        while (DateTime.UtcNow < deadline && !token.IsCancellationRequested)
        {
            if (_serverTask?.IsFaulted == true) await _serverTask.ConfigureAwait(false);
            if (_serverTask?.IsCompleted == true)
                throw new InvalidOperationException("El proceso upstream de Jellyfin terminó antes de responder.");
            try
            {
                using var response = await client.GetAsync("http://127.0.0.1:8096/health", token).ConfigureAwait(false);
                if (response.IsSuccessStatusCode) return;
            }
            catch (HttpRequestException) { }
            catch (TaskCanceledException) when (!token.IsCancellationRequested) { }
            await Task.Delay(1000, token).ConfigureAwait(false);
        }
        token.ThrowIfCancellationRequested();
        throw new TimeoutException("Jellyfin no respondió en http://127.0.0.1:8096/health dentro de cinco minutos.");
    }

    public static async Task StopAsync()
    {
        Volatile.Write(ref _stopRequested, 1);
        try
        {
            var stop = _serverAssembly?.GetType("Jellyfin.Server.Program")?
                .GetMethod("StopEmbedded", BindingFlags.Public | BindingFlags.Static);
            stop?.Invoke(null, null);
        }
        finally
        {
            if (_serverTask is not null)
            {
                var completed = await Task.WhenAny(_serverTask, Task.Delay(TimeSpan.FromSeconds(30))).ConfigureAwait(false);
                if (completed != _serverTask)
                    throw new TimeoutException("Jellyfin no completó el apagado ordenado en 30 segundos.");
                await _serverTask.ConfigureAwait(false);
            }
            _serverTask = null;
            _serverAssembly = null;
        }
    }

    private static void InstallAssemblyResolver(string directory)
    {
        AssemblyLoadContext.Default.Resolving -= ResolveAssembly;
        AssemblyLoadContext.Default.Resolving += ResolveAssembly;
        Assembly? ResolveAssembly(AssemblyLoadContext _, AssemblyName name)
        {
            var candidate = Path.Combine(directory, name.Name + ".dll");
            return File.Exists(candidate) ? AssemblyLoadContext.Default.LoadFromAssemblyPath(candidate) : null;
        }
    }

    private static async Task StageAssetsAsync(Context context, string assetRoot, string destination, CancellationToken token)
    {
        var marker = Path.Combine(destination, ".kiwafish-staged");
        if (File.Exists(marker)) return;
        if (Directory.Exists(destination))
            foreach (var file in Directory.EnumerateFiles(destination, "*", SearchOption.AllDirectories))
                File.Delete(file);
        await CopyAssetTreeAsync(context.Assets!, assetRoot, destination, token).ConfigureAwait(false);
        Directory.CreateDirectory(destination);
        await File.WriteAllTextAsync(marker, "12.4", token).ConfigureAwait(false);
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

    private static void EnsureLoopbackNetworkConfig(string configDirectory)
    {
        var path = Path.Combine(configDirectory, "network.xml");
        if (File.Exists(path)) return;
        File.WriteAllText(path, """
            <?xml version="1.0" encoding="utf-8"?>
            <NetworkConfiguration>
              <EnableIPv4>true</EnableIPv4>
              <EnableIPv6>false</EnableIPv6>
              <EnableRemoteAccess>false</EnableRemoteAccess>
              <LocalNetworkAddresses>
                <string>127.0.0.1</string>
              </LocalNetworkAddresses>
            </NetworkConfiguration>
            """);
    }
}
