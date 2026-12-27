using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Emby.Naming.Common;
using Emby.Naming.Video;
using KiwaFish.Android.Adapters.Hosting;
using KiwaFish.Android.Adapters.Persistence;
using KiwaFish.Android.Adapters.Storage;
using KiwaFish.Engine.Host;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;

var passed = 0;

void Check(bool condition, string name)
{
    if (!condition)
    {
        throw new InvalidOperationException($"ASSERTION FAILED: {name}");
    }

    passed++;
    Console.WriteLine($"[PASS] {name}");
}

var tempRoot = Path.Combine(Path.GetTempPath(), $"kiwafish_stage3_{Guid.NewGuid():N}");
try
{
    var dataDir = Path.Combine(tempRoot, "data");
    var cacheDir = Path.Combine(tempRoot, "cache");
    var configDir = Path.Combine(tempRoot, "config");
    var logDir = Path.Combine(tempRoot, "logs");
    var webDir = Path.Combine(tempRoot, "web");
    var mediaDir = Path.Combine(tempRoot, "private_media");
    Directory.CreateDirectory(mediaDir);
    File.WriteAllText(Path.Combine(mediaDir, "Sample (2024).mkv"), "fake-mkv-payload");

    // 1. Storage classification across all 5 Android storage backends
    Check(StorageCapabilityClassifier.Classify(mediaDir, appPrivateRoot: tempRoot).Kind == StorageBackendKind.AppPrivatePosix, "Classifies app-private POSIX storage");
    Check(StorageCapabilityClassifier.Classify("/storage/emulated/0/Movies").Kind == StorageBackendKind.SharedStorageScoped, "Classifies shared scoped storage");
    Check(StorageCapabilityClassifier.Classify("content://com.android.externalstorage.documents/tree/primary%3AMovies").Kind == StorageBackendKind.SafLocalTree, "Classifies seekable local SAF tree");
    Check(StorageCapabilityClassifier.Classify("content://cloud/doc/1", isVirtualDocument: true, isLocalSafProvider: false).Kind == StorageBackendKind.SafCloudOrVirtual, "Classifies virtual/cloud SAF doc");
    Check(StorageCapabilityClassifier.Classify("content://tree/revoked", hasPersistentPermission: false).RequiresReauthorization, "Flags revoked SAF URI for re-authorization");
    Check(StorageCapabilityClassifier.Classify("ftp://host/file").Kind == StorageBackendKind.UnmappedResource, "Classifies unmapped URI scheme");

    // 2. Real upstream DirectoryService + SAF ContentResolver stream reading + revocation
    var safPayload = Encoding.UTF8.GetBytes("saf-content-resolver-bytes");
    var fakeSaf = new TestSafProvider(
        "content://tree/movies",
        [
            new FileSystemMetadata { FullName = "content://tree/movies/film.mkv", Name = "film.mkv", IsDirectory = false, Exists = true, Length = safPayload.Length },
            new FileSystemMetadata { FullName = "content://tree/movies/Sub", Name = "Sub", IsDirectory = true, Exists = true },
        ],
        safPayload);

    var config = new KiwaFishEngineConfig(dataDir, cacheDir, configDir, logDir, webDir, "/lib/libffmpeg.so", BaseUrl: "/jellyfin");
    var bootstrap = new KiwaFishEngineBootstrap(config, fakeSaf);
    var bridge = new KiwaFishEngineJsonBridge(bootstrap);

    // Real upstream DirectoryService over POSIX
    var posixEntries = bootstrap.DirectoryService.GetFiles(mediaDir);
    Check(posixEntries.Count == 1 && posixEntries[0].Name == "Sample (2024).mkv", "Upstream DirectoryService enumerates private POSIX folder");

    // Real upstream DirectoryService over SAF URI
    var safEntries = bootstrap.DirectoryService.GetFileSystemEntries("content://tree/movies");
    Check(safEntries.Length == 2, "Upstream DirectoryService enumerates SAF content:// tree");

    // Real stream read through ContentResolver abstraction
    using (var stream = bootstrap.FileSystem.OpenReadStream("content://tree/movies/film.mkv"))
    using (var ms = new MemoryStream())
    {
        stream.CopyTo(ms);
        Check(ms.ToArray().SequenceEqual(safPayload), "Reads real bytes from SAF stream via OpenReadStream");
    }

    // Revoked SAF permission raises UnauthorizedAccessException
    fakeSaf.Revoked = true;
    var unauthorized = false;
    try
    {
        _ = bootstrap.FileSystem.GetFileSystemEntries("content://tree/movies").ToList();
    }
    catch (UnauthorizedAccessException)
    {
        unauthorized = true;
    }
    Check(unauthorized, "Revoked SAF permission throws UnauthorizedAccessException");
    fakeSaf.Revoked = false;

    // Destructive delete blocked on SAF
    var deleteBlocked = false;
    try
    {
        bootstrap.FileSystem.DeleteFile("content://tree/movies/film.mkv");
    }
    catch (NotSupportedException)
    {
        deleteBlocked = true;
    }
    Check(deleteBlocked, "Blocks destructive DeleteFile on SAF content:// URI");

    // 3. Real upstream SqliteDatabaseProvider + JellyfinDbContext + cache-path rejection + backup/restore
    var cacheRejected = false;
    try
    {
        _ = new KiwaFishSqliteStorage(new KiwaFishApplicationPaths(Path.Combine(cacheDir, "bad_db"), cacheDir, configDir, logDir, webDir));
    }
    catch (InvalidOperationException)
    {
        cacheRejected = true;
    }
    Check(cacheRejected, "Rejects placing SQLite jellyfin.db inside temporary CachePath");

    // 4. Real TCP port conflict detection
    var busyListener = new TcpListener(IPAddress.Loopback, 0);
    busyListener.Start();
    var busyPort = ((IPEndPoint)busyListener.LocalEndpoint).Port;
    Check(!KiwaFishPortValidator.Probe("127.0.0.1", busyPort).Available, $"Detects busy TCP port {busyPort}");
    busyListener.Stop();
    Check(KiwaFishPortValidator.Probe("127.0.0.1", busyPort).Available, $"Detects freed TCP port {busyPort}");
    Check(!KiwaFishPortValidator.Probe("127.0.0.1", 80).Available, "Rejects privileged port 80 on non-root Android");

    // 5. Full Stage 3 JSON IPC lifecycle + real EF Core SQLite initialization + backup + shutdown checkpoint
    var startJson = bridge.HandleJson("""{"action":"start"}""");
    using (var doc = JsonDocument.Parse(startJson))
    {
        var snap = doc.RootElement.GetProperty("snapshot");
        Check(doc.RootElement.GetProperty("ok").GetBoolean(), "Bridge start succeeded");
        Check(snap.GetProperty("state").GetString() == "ReadyPendingHttpHost", "Reports ReadyPendingHttpHost honestly");
        Check(snap.GetProperty("webClientPath").GetString() == "/jellyfin/web/", "Normalized BaseUrl webClientPath configured");
        var sql = snap.GetProperty("sqliteHealth");
        Check(sql.GetProperty("exists").GetBoolean() && sql.GetProperty("journalMode").GetString() == "wal" && sql.GetProperty("integrityCheck").GetString() == "ok", "Upstream SqliteDatabaseProvider + JellyfinDbContext created persistent WAL DB with integrity_check=ok");
    }

    var regJson = bridge.HandleJson("""{"action":"register_library","library":{"id":"lib1","displayName":"Peliculas","pathOrUri":"content://tree/movies","isSafUri":true,"hasPersistentPermission":true}}""");
    using (var doc = JsonDocument.Parse(regJson))
    {
        Check(doc.RootElement.GetProperty("ok").GetBoolean() && doc.RootElement.GetProperty("snapshot").GetProperty("registeredLibraryCount").GetInt32() == 1, "Registers SAF library root via JSON bridge");
    }

    var enumJson = bridge.HandleJson("""{"action":"enumerate_library","libraryId":"lib1"}""");
    using (var doc = JsonDocument.Parse(enumJson))
    {
        Check(doc.RootElement.GetProperty("ok").GetBoolean() && doc.RootElement.GetProperty("data").GetArrayLength() == 2, "Enumerates registered SAF library via upstream DirectoryService over JSON bridge");
    }

    var backupJson = bridge.HandleJson("""{"action":"backup_db"}""");
    using (var doc = JsonDocument.Parse(backupJson))
    {
        var key = doc.RootElement.GetProperty("data").GetProperty("backupKey").GetString();
        Check(!string.IsNullOrWhiteSpace(key) && File.Exists(Path.Combine(dataDir, "SQLiteBackups", $"{key}_jellyfin.db")), "Real upstream MigrationBackupFast created SQLite backup");
    }

    var stopJson = bridge.HandleJson("""{"action":"stop"}""");
    using (var doc = JsonDocument.Parse(stopJson))
    {
        Check(doc.RootElement.GetProperty("snapshot").GetProperty("state").GetString() == "Stopped", "Stop checkpoints WAL and transitions cleanly to Stopped");
    }

    // 6. Upstream Emby.Naming + EncodingOptions regression check
    var movie = VideoResolver.Resolve("/media/Inception (2010).mkv", false, new NamingOptions());
    Check(movie?.Year == 2010, "Upstream Emby.Naming regression check passed");
    Check(KiwaFishEngineBootstrap.CreateEncodingOptions(config).HardwareAccelerationType == HardwareAccelerationType.none, "Desktop GPU backends disabled");

    // 7. Stage 4 real media, FFmpeg/FFprobe, Direct Play, byte-range, SAF pipe:0, subtitles & transcode guard tests
    Stage4MediaTests.RunAll(Check, tempRoot);

    // 8. Stage 5 ecosystem tests: users/PBKDF2/tokens, persistent libraries/NFO/artwork, dynamic IPlugin ALC, Jellyfin Web assets & restart persistence
    Stage5EcosystemTests.RunAll(Check, tempRoot);

    // 9. Stage 6 end-to-end integration tests: Kotlin JSON contract, strict Android FFmpeg guard, full IPC flow & restart persistence
    Stage6IntegrationTests.RunAll(Check, tempRoot);

    Console.WriteLine($"ALL {passed} STAGE 3+4+5+6 TESTS PASSED.");
}
finally
{
    if (Directory.Exists(tempRoot))
    {
        Directory.Delete(tempRoot, recursive: true);
    }
}

sealed class TestSafProvider(string treeRoot, IReadOnlyList<FileSystemMetadata> entries, byte[] payload) : ISafDocumentProvider
{
    public bool Revoked { get; set; }
    public bool HasPersistentPermission(string uriOrTree) => !Revoked && uriOrTree.StartsWith(treeRoot, StringComparison.Ordinal);
    public IReadOnlyList<FileSystemMetadata> EnumerateChildren(string treeUri) => HasPersistentPermission(treeUri) ? entries : [];
    public FileSystemMetadata? GetMetadata(string pathOrUri) =>
        string.Equals(pathOrUri, treeRoot, StringComparison.Ordinal)
            ? new FileSystemMetadata { FullName = treeRoot, Name = "movies", IsDirectory = true, Exists = true }
            : entries.FirstOrDefault(e => string.Equals(e.FullName, pathOrUri, StringComparison.Ordinal));
    public bool Exists(string pathOrUri) => GetMetadata(pathOrUri)?.Exists == true;
    public Stream OpenReadStream(string documentUri) => new MemoryStream(payload, writable: false);
}
