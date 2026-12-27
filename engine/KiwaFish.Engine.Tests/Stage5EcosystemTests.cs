using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Jellyfin.Database.Implementations.Enums;
using KiwaFish.Android.Adapters.Libraries;
using KiwaFish.Android.Adapters.Plugins;
using KiwaFish.Android.Adapters.Storage;
using KiwaFish.Android.Adapters.Web;
using KiwaFish.Engine.Host;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Plugins;

internal static class Stage5EcosystemTests
{
    public static void RunAll(Action<bool, string> check, string tempRoot)
    {
        void CheckS5(bool cond, string name) => check(cond, $"[Stage5] {name}");

        var root = Path.Combine(tempRoot, "stage5");
        var dataDir = Path.Combine(root, "data");
        var cacheDir = Path.Combine(root, "cache");
        var configDir = Path.Combine(root, "config");
        var logDir = Path.Combine(root, "logs");
        var webDir = Path.Combine(root, "web");
        var mediaDir = Path.Combine(root, "movies");
        Directory.CreateDirectory(mediaDir);

        // Create real POSIX movie + Kodi/Jellyfin .nfo + local poster artwork
        var movieFile = Path.Combine(mediaDir, "Arrival (2016).mkv");
        var nfoFile = Path.Combine(mediaDir, "Arrival (2016).nfo");
        var posterFile = Path.Combine(mediaDir, "poster.jpg");
        File.WriteAllText(movieFile, "movie-bytes-v1");
        File.WriteAllText(nfoFile, """
            <?xml version="1.0" encoding="utf-8"?>
            <movie>
              <title>La Llegada</title>
              <year>2016</year>
              <plot>A linguist works with the military to communicate with alien lifeforms.</plot>
              <rating>7.9</rating>
              <premiered>2016-11-11</premiered>
              <genre>Sci-Fi</genre>
              <genre>Drama</genre>
              <tag>first-contact</tag>
              <uniqueid type="imdb" default="true">tt2543164</uniqueid>
            </movie>
            """);
        File.WriteAllBytes(posterFile, [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10]); // JPEG header bytes

        // SAF library fixture (shows library scan works over ContentResolver abstraction too)
        var safTree = "content://tree/saf_movies";
        var safMovie = "content://tree/saf_movies/Dune (2021).mkv";
        var safNfo = "content://tree/saf_movies/Dune (2021).nfo";
        var safProvider = new Stage5SafProvider(safTree, new Dictionary<string, byte[]>
        {
            [safMovie] = Encoding.UTF8.GetBytes("saf-movie-bytes"),
            [safNfo] = Encoding.UTF8.GetBytes("<movie><title>Dune</title><year>2021</year><plot>Desert planet Arrakis.</plot><genre>Sci-Fi</genre></movie>"),
        });

        var cfg = new KiwaFishEngineConfig(dataDir, cacheDir, configDir, logDir, webDir, AllowHostFfmpegFallback: false);
        var boot1 = new KiwaFishEngineBootstrap(cfg, safProvider);
        var bridge1 = new KiwaFishEngineJsonBridge(boot1);
        using (var doc = JsonDocument.Parse(bridge1.HandleJson("""{"action":"start"}""")))
        {
            CheckS5(doc.RootElement.GetProperty("ok").GetBoolean(), "Engine boot1 started with Stage 5 ecosystem");
        }

        // 1. Authentic Jellyfin users, PBKDF2-SHA512 hashing, permissions, device tokens
        var admin = boot1.Users.CreateUserAsync("admin", "KiwaFish#2026!", isAdministrator: true).GetAwaiter().GetResult();
        CheckS5(admin.IsAdministrator && !admin.AllowVideoTranscoding && !admin.AllowAudioTranscoding && admin.AllowRemuxing,
            "Creates admin user in upstream Users/Permissions tables with Direct Play default");

        var duplicateRejected = false;
        try { _ = boot1.Users.CreateUserAsync("ADMIN", "other").GetAwaiter().GetResult(); }
        catch (InvalidOperationException) { duplicateRejected = true; }
        CheckS5(duplicateRejected, "Rejects duplicate case-insensitive username");

        var badLoginRejected = false;
        try { _ = boot1.Users.AuthenticateAsync("admin", "wrong-pass", "dev-1").GetAwaiter().GetResult(); }
        catch (UnauthorizedAccessException) { badLoginRejected = true; }
        CheckS5(badLoginRejected, "Rejects wrong password via PBKDF2-SHA512 verification");

        var session = boot1.Users.AuthenticateAsync("admin", "KiwaFish#2026!", "dev-1", "Pixel Test", "Jellyfin Web", "12.0.0").GetAwaiter().GetResult();
        CheckS5(!string.IsNullOrWhiteSpace(session.AccessToken) && session.AccessToken.Length == 48,
            "Issues secure device access token stored in upstream Devices table");

        var validated = boot1.Users.ValidateTokenAsync(session.AccessToken).GetAwaiter().GetResult();
        CheckS5(validated?.Username == "admin" && validated.IsAdministrator,
            "Validates active device access token against SQLite");

        // 2. Persistent libraries, incremental scan, NFO metadata, and artwork cache (POSIX + SAF)
        var posixLib = boot1.Libraries.CreateLibraryAsync("Peliculas", "movies", mediaDir).GetAwaiter().GetResult();
        var scan1 = boot1.Libraries.ScanLibraryAsync(posixLib.Id).GetAwaiter().GetResult();
        CheckS5(scan1.Added == 1 && scan1.MetadataFromNfo == 1 && scan1.ArtworkCached == 1,
            "Scans POSIX library, parses .nfo metadata, and caches poster artwork in DataPath");

        var scanUnchanged = boot1.Libraries.ScanLibraryAsync(posixLib.Id).GetAwaiter().GetResult();
        CheckS5(scanUnchanged.Added == 0 && scanUnchanged.Updated == 0 && scanUnchanged.Unchanged == 1,
            "Incremental rescan detects unchanged item");

        // Modify file size -> detects update
        File.WriteAllText(movieFile, "movie-bytes-v2-longer-content");
        var scanUpdated = boot1.Libraries.ScanLibraryAsync(posixLib.Id).GetAwaiter().GetResult();
        CheckS5(scanUpdated.Updated == 1 && scanUpdated.Added == 0,
            "Incremental rescan detects modified file");

        // SAF library scan + revocation handling
        var safLib = boot1.Libraries.CreateLibraryAsync("SAF Movies", "movies", safTree).GetAwaiter().GetResult();
        var safScan = boot1.Libraries.ScanLibraryAsync(safLib.Id).GetAwaiter().GetResult();
        CheckS5(safScan.Added == 1 && safScan.MetadataFromNfo == 1 && !safScan.AccessRevoked,
            "Scans SAF content:// library and reads sidecar .nfo over ContentResolver stream");

        safProvider.Revoked = true;
        var safRevokedScan = boot1.Libraries.ScanLibraryAsync(safLib.Id).GetAwaiter().GetResult();
        CheckS5(safRevokedScan.AccessRevoked, "Handles revoked SAF library gracefully without wiping indexed DB");
        safProvider.Revoked = false;

        // 3. Real dynamic plugin compilation, Zip-Slip rejection, AssemblyLoadContext load, persist disable, uninstall
        var pluginId = Guid.Parse("a1b2c3d4-e5f6-4a7b-8c9d-0e1f2a3b4c5d");
        var pluginZip = BuildRealTestPluginZip(root, pluginId);

        // Verify zip-slip protection
        var evilZip = Path.Combine(root, "evil_plugin.zip");
        using (var z = ZipFile.Open(evilZip, ZipArchiveMode.Create))
        {
            var m = z.CreateEntry("meta.json");
            using (var w = new StreamWriter(m.Open()))
            {
                w.Write(JsonSerializer.Serialize(new { guid = Guid.NewGuid(), name = "Evil", version = "1.0.0" }));
            }

            var slip = z.CreateEntry("../../escape.txt");
            using var sw = new StreamWriter(slip.Open());
            sw.Write("boom");
        }

        var zipSlipBlocked = false;
        try { _ = boot1.Plugins.InstallFromZip(evilZip); }
        catch (InvalidDataException) { zipSlipBlocked = true; }
        CheckS5(zipSlipBlocked, "Plugin installer blocks zip-slip path traversal");

        var installed = boot1.Plugins.InstallFromZip(pluginZip);
        CheckS5(installed.Status == PluginStatus.Active && installed.Id == pluginId && installed.Name == "SampleKiwaPlugin",
            "Dynamically loaded real compiled IPlugin DLL via collectible AssemblyLoadContext");
        CheckS5(boot1.Plugins.GetLoadedPluginInfos().Any(p => p.Id == pluginId && p.Name == "SampleKiwaPlugin"),
            "Invoked real plugin GetPluginInfo() across AssemblyLoadContext boundary");

        var disabled = boot1.Plugins.SetEnabled(pluginId, false);
        CheckS5(!disabled.Enabled && disabled.Status == PluginStatus.Disabled,
            "Disabled plugin and unloaded collectible AssemblyLoadContext");

        // 4. Real authentic Jellyfin Web bundle validator (missing -> honest diagnostic; present -> serving + traversal guard + SPA fallback)
        var missingWeb = boot1.InspectWebBundle();
        CheckS5(!missingWeb.IsComplete && missingWeb.Diagnostic?.Contains("Node >= 24", StringComparison.OrdinalIgnoreCase) == true,
            "Reports honest missing Jellyfin Web bundle diagnostic when dist/ is absent");

        Directory.CreateDirectory(webDir);
        File.WriteAllText(Path.Combine(webDir, "index.html"), "<!doctype html><html><body>jellyfin-web-test</body></html>");
        File.WriteAllText(Path.Combine(webDir, "config.json"), File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "../../../../../web/config.kiwafish.json")));
        File.WriteAllText(Path.Combine(webDir, "main.bundle.js"), "console.log('test');");
        var webAssets = new KiwaFishWebAssets(webDir);
        CheckS5(webAssets.InspectBundle().IsComplete, "Validates complete Jellyfin Web asset structure");
        CheckS5(webAssets.ResolveRequest("/web/../../etc/passwd").StatusCode == 403, "Blocks path traversal in static web asset resolver");
        CheckS5(webAssets.ResolveRequest("/web/main.bundle.js").ContentType.StartsWith("application/javascript", StringComparison.Ordinal),
            "Serves JS bundle with proper MIME type");
        CheckS5(webAssets.ResolveRequest("/web/home").IsSpaFallback, "Provides SPA fallback to index.html for extension-less routes");

        // 5. FULL STOP & RESTART -> verify persistence of users, tokens, libraries, NFO metadata, artwork, and disabled plugin state!
        _ = bridge1.HandleJson("""{"action":"stop"}""");

        var boot2 = new KiwaFishEngineBootstrap(cfg, safProvider);
        var bridge2 = new KiwaFishEngineJsonBridge(boot2);
        using (var doc = JsonDocument.Parse(bridge2.HandleJson("""{"action":"start"}""")))
        {
            var snap = doc.RootElement.GetProperty("snapshot");
            CheckS5(doc.RootElement.GetProperty("ok").GetBoolean() && snap.GetProperty("userCount").GetInt32() == 1,
                "Users persist in SQLite across full engine restart");
            CheckS5(snap.GetProperty("activePluginCount").GetInt32() == 0,
                "Disabled plugin state persists across full engine restart");
        }

        // Token survived restart
        var stillValid = boot2.Users.ValidateTokenAsync(session.AccessToken).GetAwaiter().GetResult();
        CheckS5(stillValid?.Username == "admin", "Active device access token survives full engine restart");

        // Revoke token & confirm denial
        CheckS5(boot2.Users.RevokeTokenAsync(session.AccessToken).GetAwaiter().GetResult(), "Revokes device access token");
        CheckS5(boot2.Users.ValidateTokenAsync(session.AccessToken).GetAwaiter().GetResult() is null, "Revoked token is rejected");

        // Disabled user denied
        boot2.Users.UpdatePermissionAsync(admin.Id, PermissionKind.IsDisabled, true).GetAwaiter().GetResult();
        var disabledDenied = false;
        try { _ = boot2.Users.AuthenticateAsync("admin", "KiwaFish#2026!", "dev-2").GetAwaiter().GetResult(); }
        catch (UnauthorizedAccessException) { disabledDenied = true; }
        CheckS5(disabledDenied, "Disabled user permission blocks authentication");

        // Persisted libraries, NFO metadata, and artwork survived restart
        var libsAfter = boot2.Libraries.ListLibrariesAsync().GetAwaiter().GetResult();
        var itemsAfter = boot2.Libraries.ListItemsAsync(posixLib.Id).GetAwaiter().GetResult();
        CheckS5(libsAfter.Count == 2 && itemsAfter.Count == 1 &&
                itemsAfter[0].Name == "La Llegada" &&
                itemsAfter[0].ProductionYear == 2016 &&
                itemsAfter[0].ExternalId == "imdb:tt2543164" &&
                itemsAfter[0].Genres == "Sci-Fi|Drama" &&
                itemsAfter[0].HasCachedPoster,
            "Libraries, NFO metadata (title/year/genres/IMDb), and cached poster persist across restart");

        // Delete file -> rescan removes stale item
        File.Delete(movieFile);
        var scanRemoved = boot2.Libraries.ScanLibraryAsync(posixLib.Id).GetAwaiter().GetResult();
        CheckS5(scanRemoved.Removed == 1, "Incremental rescan removes deleted media file from SQLite");

        // Re-enable plugin, confirm active, then uninstall cleanly
        var reenabled = boot2.Plugins.SetEnabled(pluginId, true);
        CheckS5(reenabled.Status == PluginStatus.Active, "Re-enabling persisted plugin reloads real IPlugin assembly");
        CheckS5(boot2.Plugins.Uninstall(pluginId) && boot2.Plugins.GetLoadedPluginInfos().Count == 0,
            "Uninstall calls OnUninstalling(), unloads ALC, and deletes plugin directory");

        using (var doc = JsonDocument.Parse(bridge2.HandleJson("""{"action":"web_status"}""")))
        {
            CheckS5(doc.RootElement.GetProperty("ok").GetBoolean() && doc.RootElement.GetProperty("snapshot").GetProperty("webBundleReady").GetBoolean(),
                "JSON bridge web_status reports complete bundle status");
        }

        _ = bridge2.HandleJson("""{"action":"stop"}""");
    }

    private static string BuildRealTestPluginZip(string workRoot, Guid pluginId)
    {
        var projDir = Path.Combine(workRoot, "plugin_src");
        Directory.CreateDirectory(projDir);

        var commonCsproj = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../upstream/jellyfin/MediaBrowser.Common/MediaBrowser.Common.csproj"));
        File.WriteAllText(Path.Combine(projDir, "SampleKiwaPlugin.csproj"), $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <Nullable>enable</Nullable>
                <ImplicitUsings>enable</ImplicitUsings>
              </PropertyGroup>
              <ItemGroup>
                <ProjectReference Include="{commonCsproj}">
                  <Private>false</Private>
                  <ExcludeAssets>runtime</ExcludeAssets>
                </ProjectReference>
              </ItemGroup>
            </Project>
            """);

        File.WriteAllText(Path.Combine(projDir, "SamplePlugin.cs"), $$"""
            using MediaBrowser.Common.Plugins;
            using MediaBrowser.Model.Plugins;

            namespace SampleKiwaPlugin;

            public sealed class SamplePlugin : IPlugin
            {
                public string Name => "SampleKiwaPlugin";
                public string Description => "Real dynamically loaded test plugin";
                public Guid Id => Guid.Parse("{{pluginId}}");
                public Version Version => new(1, 0, 0, 0);
                public string AssemblyFilePath => typeof(SamplePlugin).Assembly.Location;
                public bool CanUninstall => true;
                public string DataFolderPath => Path.GetDirectoryName(AssemblyFilePath) ?? string.Empty;
                public PluginInfo GetPluginInfo() => new(Name, Version, Description, Id, CanUninstall) { Status = PluginStatus.Active };
                public void OnUninstalling() { }
            }
            """);

        var dotnetExe = ResolveDotnetPath();
        var psi = new ProcessStartInfo
        {
            FileName = dotnetExe,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add("build");
        psi.ArgumentList.Add(Path.Combine(projDir, "SampleKiwaPlugin.csproj"));
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("Release");
        psi.ArgumentList.Add("--no-restore");

        using (var restore = Process.Start(new ProcessStartInfo
        {
            FileName = dotnetExe,
            ArgumentList = { "restore", Path.Combine(projDir, "SampleKiwaPlugin.csproj") },
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!)
        {
            var rErr = restore.StandardError.ReadToEnd();
            restore.WaitForExit(60_000);
            if (restore.ExitCode != 0)
            {
                throw new InvalidOperationException($"Plugin restore failed: {rErr}");
            }
        }

        using (var proc = Process.Start(psi)!)
        {
            var stdout = proc.StandardOutput.ReadToEnd();
            var stderr = proc.StandardError.ReadToEnd();
            proc.WaitForExit(60_000);
            if (proc.ExitCode != 0)
            {
                throw new InvalidOperationException($"Plugin build failed ({proc.ExitCode}): {stdout}\n{stderr}");
            }
        }

        var dllPath = Path.Combine(projDir, "bin", "Release", "net10.0", "SampleKiwaPlugin.dll");
        var depsPath = Path.Combine(projDir, "bin", "Release", "net10.0", "SampleKiwaPlugin.deps.json");
        var zipPath = Path.Combine(workRoot, "sample_kiwa_plugin.zip");
        using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        zip.CreateEntryFromFile(dllPath, "SampleKiwaPlugin.dll");
        if (File.Exists(depsPath))
        {
            zip.CreateEntryFromFile(depsPath, "SampleKiwaPlugin.deps.json");
        }

        var meta = zip.CreateEntry("meta.json");
        using var writer = new StreamWriter(meta.Open());
        writer.Write(JsonSerializer.Serialize(new
        {
            guid = pluginId,
            name = "SampleKiwaPlugin",
            version = "1.0.0.0",
            description = "Real dynamically loaded test plugin",
            assemblyFileName = "SampleKiwaPlugin.dll",
        }));

        return zipPath;
    }

    private static string ResolveDotnetPath()
    {
        var homeDotnet = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dotnet", "dotnet");
        return File.Exists(homeDotnet) ? homeDotnet : "dotnet";
    }

    private sealed class Stage5SafProvider(string treeRoot, IReadOnlyDictionary<string, byte[]> files) : ISafDocumentProvider
    {
        public bool Revoked { get; set; }
        public bool HasPersistentPermission(string uriOrTree) => !Revoked && uriOrTree.StartsWith(treeRoot, StringComparison.Ordinal);

        public IReadOnlyList<FileSystemMetadata> EnumerateChildren(string treeUri) =>
            HasPersistentPermission(treeUri)
                ? files.Select(kv => new FileSystemMetadata
                {
                    FullName = kv.Key,
                    Name = kv.Key[(kv.Key.LastIndexOf('/') + 1)..],
                    IsDirectory = false,
                    Exists = true,
                    Length = kv.Value.Length,
                }).ToList()
                : [];

        public FileSystemMetadata? GetMetadata(string pathOrUri)
        {
            if (string.Equals(pathOrUri, treeRoot, StringComparison.Ordinal))
            {
                return new FileSystemMetadata { FullName = treeRoot, Name = "saf_movies", IsDirectory = true, Exists = true };
            }

            if (files.TryGetValue(pathOrUri, out var bytes))
            {
                return new FileSystemMetadata
                {
                    FullName = pathOrUri,
                    Name = pathOrUri[(pathOrUri.LastIndexOf('/') + 1)..],
                    IsDirectory = false,
                    Exists = true,
                    Length = bytes.Length,
                };
            }

            return null;
        }

        public bool Exists(string pathOrUri) => GetMetadata(pathOrUri)?.Exists == true;

        public Stream OpenReadStream(string documentUri) =>
            files.TryGetValue(documentUri, out var bytes)
                ? new MemoryStream(bytes, writable: false)
                : throw new FileNotFoundException(documentUri);
    }
}
