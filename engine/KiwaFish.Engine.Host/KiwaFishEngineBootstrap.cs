using System.Runtime.InteropServices;
using KiwaFish.Android.Adapters.Hosting;
using KiwaFish.Android.Adapters.Libraries;
using KiwaFish.Android.Adapters.Media;
using KiwaFish.Android.Adapters.Persistence;
using KiwaFish.Android.Adapters.Plugins;
using KiwaFish.Android.Adapters.Storage;
using KiwaFish.Android.Adapters.Users;
using KiwaFish.Android.Adapters.Web;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Users;

namespace KiwaFish.Engine.Host;

/// <summary>
/// Stage 3 engine bootstrap controller unifying:
/// - Real upstream Jellyfin SqliteDatabaseProvider + JellyfinDbContext (WAL, integrity check, backup/restore)
/// - Real upstream DirectoryService over KiwaFishFileSystemAdapter (POSIX + SAF ContentResolver)
/// - HTTP host configuration + live TCP port conflict detection + BaseUrl/CORS web readiness
/// - Honest reporting of the android-arm64 ASP.NET Core / Kestrel blocker (NETSDK1082)
/// </summary>
public sealed class KiwaFishEngineBootstrap
{
    public const string BaselineTag = "v12.4";

    private readonly Lock _gate = new();
    private readonly List<KiwaFishLibraryRoot> _libraries = [];
    private readonly ISafDocumentProvider _safProvider;
    private readonly KiwaFishFileSystemAdapter _fileSystem;
    private readonly DirectoryService _directoryService;

    private KiwaFishEngineState _state = KiwaFishEngineState.Stopped;
    private KiwaFishEngineConfig _config;
    private KiwaFishRuntimeProbe _lastProbe;
    private SqliteHealthReport? _sqliteHealth;
    private PortProbeResult? _portStatus;
    private KiwaFishSqliteStorage? _sqliteStorage;
    private KiwaFishFfmpegEnvironment? _ffmpegEnv;
    private KiwaFishTranscodeGuard? _transcodeGuard;
    private KiwaFishSubtitleAdapter? _subtitleAdapter;
    private KiwaFishUserAuthService? _userService;
    private KiwaFishLibraryService? _libraryService;
    private KiwaFishPluginManager? _pluginManager;
    private KiwaFishWebAssets? _webAssets;
    private string? _lastError;

    public KiwaFishEngineBootstrap(KiwaFishEngineConfig initialConfig, ISafDocumentProvider? safProvider = null)
    {
        _config = initialConfig ?? throw new ArgumentNullException(nameof(initialConfig));
        _safProvider = safProvider ?? new UnboundSafDocumentProvider();
        _fileSystem = new KiwaFishFileSystemAdapter(_safProvider);
        _directoryService = new DirectoryService(_fileSystem);
        _lastProbe = ProbeRuntimeInternal();
    }

    public DirectoryService DirectoryService => _directoryService;
    public KiwaFishFileSystemAdapter FileSystem => _fileSystem;

    public KiwaFishEngineSnapshot GetSnapshot()
    {
        lock (_gate)
        {
            return BuildSnapshotLocked();
        }
    }

    public KiwaFishRuntimeProbe Probe()
    {
        lock (_gate)
        {
            _lastProbe = ProbeRuntimeInternal(_sqliteHealth?.JournalMode.Equals("wal", StringComparison.OrdinalIgnoreCase) == true);
            return _lastProbe;
        }
    }

    public PortProbeResult CheckPort(KiwaFishEngineConfig? overrideConfig = null)
    {
        lock (_gate)
        {
            var cfg = overrideConfig ?? _config;
            var host = new KiwaFishHttpHostConfig(cfg.BindLan, cfg.HttpPort, cfg.BaseUrl);
            _portStatus = KiwaFishPortValidator.Probe(host.BindAddress, host.HttpPort);
            return _portStatus;
        }
    }

    public KiwaFishEngineSnapshot Initialize(KiwaFishEngineConfig? overrideConfig = null)
    {
        lock (_gate)
        {
            if (overrideConfig is not null)
            {
                _config = overrideConfig;
            }

            _state = KiwaFishEngineState.Initializing;
            _lastError = null;

            try
            {
                var hostConfig = new KiwaFishHttpHostConfig(_config.BindLan, _config.HttpPort, _config.BaseUrl);
                hostConfig.Validate();

                var paths = new KiwaFishApplicationPaths(
                    _config.DataDir,
                    _config.CacheDir,
                    _config.ConfigDir,
                    _config.LogDir,
                    _config.WebDir);
                paths.MakeSanityCheckOrThrow();

                // Enforce real upstream policy invariants (Direct Play default, transcoding opt-in).
                var policy = CreateUserPolicy(_config);
                var encoding = CreateEncodingOptions(_config);
                if (policy.EnableVideoPlaybackTranscoding != _config.AllowVideoTranscoding ||
                    encoding.HardwareAccelerationType != HardwareAccelerationType.none)
                {
                    throw new InvalidOperationException("Failed to enforce KiwaFish encoding policy invariants.");
                }

                // Real TCP port availability probe.
                _portStatus = KiwaFishPortValidator.Probe(hostConfig.BindAddress, hostConfig.HttpPort);

                // Real upstream SqliteDatabaseProvider + JellyfinDbContext initialization in persistent DataPath.
                _sqliteStorage = new KiwaFishSqliteStorage(paths);
                _sqliteHealth = _sqliteStorage.EnsureInitializedAsync().GetAwaiter().GetResult();
                var walOk = string.Equals(_sqliteHealth.JournalMode, "wal", StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(_sqliteHealth.IntegrityCheck, "ok", StringComparison.OrdinalIgnoreCase);

                _lastProbe = ProbeRuntimeInternal(walOk);
                if (!walOk)
                {
                    throw new InvalidOperationException($"SQLite health check failed: mode={_sqliteHealth.JournalMode}, integrity={_sqliteHealth.IntegrityCheck}");
                }

                // Stage 4: locate/validate FFmpeg & FFprobe (strictly ABI/origin aware; no desktop fallback on Android).
                _ffmpegEnv = KiwaFishFfmpegLocator.LocateAndValidate(
                    androidNativeLibDir: _config.AndroidNativeLibDir,
                    explicitFfmpegPath: _config.FfmpegPath,
                    allowHostFallback: _config.AllowHostFfmpegFallback);
                _transcodeGuard = new KiwaFishTranscodeGuard(_config.CacheDir);
                _subtitleAdapter = new KiwaFishSubtitleAdapter(_fileSystem, _config.CacheDir, _safProvider);

                // Stage 5: authentic users/auth, persistent libraries/metadata, dynamic plugins, Jellyfin Web assets.
                _userService = new KiwaFishUserAuthService(_sqliteStorage);
                _libraryService = new KiwaFishLibraryService(_sqliteStorage, _fileSystem, _directoryService);
                _pluginManager = new KiwaFishPluginManager(paths.PluginsPath, paths.PluginConfigurationsPath);
                _pluginManager.DiscoverAndLoadAll();
                _webAssets = new KiwaFishWebAssets(_config.WebDir);

                _state = KiwaFishEngineState.ReadyPendingHttpHost;
                return BuildSnapshotLocked();
            }
            catch (Exception ex)
            {
                _state = KiwaFishEngineState.Faulted;
                _lastError = ex.Message;
                return BuildSnapshotLocked();
            }
        }
    }

    public KiwaFishLibraryRoot RegisterLibrary(KiwaFishLibraryRoot root)
    {
        ArgumentNullException.ThrowIfNull(root);
        lock (_gate)
        {
            _libraries.RemoveAll(l => string.Equals(l.Id, root.Id, StringComparison.Ordinal));
            _libraries.Add(root);
            return root;
        }
    }

    public IReadOnlyList<KiwaFishLibraryRoot> ListLibraries()
    {
        lock (_gate)
        {
            return _libraries.ToArray();
        }
    }

    public IReadOnlyList<FileSystemMetadata> EnumerateLibrary(string libraryId)
    {
        KiwaFishLibraryRoot root;
        lock (_gate)
        {
            root = _libraries.FirstOrDefault(l => string.Equals(l.Id, libraryId, StringComparison.Ordinal))
                ?? throw new KeyNotFoundException($"Library not registered: {libraryId}");
        }

        // Uses real upstream MediaBrowser.Controller.Providers.DirectoryService!
        return _directoryService.GetFileSystemEntries(root.PathOrUri);
    }

    public string BackupDatabase()
    {
        KiwaFishSqliteStorage storage;
        lock (_gate)
        {
            storage = _sqliteStorage ?? throw new InvalidOperationException("SQLite storage is not initialized yet.");
        }

        return storage.BackupAsync().GetAwaiter().GetResult();
    }

    public KiwaFishFfmpegEnvironment InspectMediaEnvironment()
    {
        lock (_gate)
        {
            _ffmpegEnv ??= KiwaFishFfmpegLocator.LocateAndValidate(
                androidNativeLibDir: _config.AndroidNativeLibDir,
                explicitFfmpegPath: _config.FfmpegPath,
                allowHostFallback: _config.AllowHostFfmpegFallback);
            return _ffmpegEnv;
        }
    }

    public KiwaFishMediaProbeReport ProbeMedia(string pathOrUri)
    {
        var env = InspectMediaEnvironment();
        if (!env.IsAvailable || env.FfprobePath is null)
        {
            throw new InvalidOperationException(env.Diagnostic ?? "ffprobe is not available.");
        }

        var analyzer = new KiwaFishMediaAnalyzer(env.FfprobePath, _safProvider, threads: _config.MaxEncodingThreads);
        return analyzer.ProbeAsync(pathOrUri).GetAwaiter().GetResult();
    }

    public KiwaFishPlaybackPlan PlanPlayback(string pathOrUri)
    {
        var env = InspectMediaEnvironment();
        var probe = ProbeMedia(pathOrUri);
        KiwaFishEngineConfig cfg;
        lock (_gate)
        {
            cfg = _config;
        }

        var planner = new KiwaFishDirectPlayEngine(
            env.Encoders,
            allowVideoTranscoding: cfg.AllowVideoTranscoding,
            allowAudioTranscoding: cfg.AllowAudioTranscoding,
            allowRemuxing: cfg.AllowRemuxing);
        return planner.PlanVideoPlayback(probe);
    }

    public IReadOnlyList<KiwaFishExternalSubtitle> ListExternalSubtitles(string mediaPathOrUri)
    {
        KiwaFishSubtitleAdapter adapter;
        lock (_gate)
        {
            adapter = _subtitleAdapter ?? new KiwaFishSubtitleAdapter(_fileSystem, _config.CacheDir, _safProvider);
            _subtitleAdapter = adapter;
        }

        return adapter.DiscoverExternalSubtitles(mediaPathOrUri);
    }

    public string ExtractSubtitle(string mediaPathOrUri, int streamIndex, string outputFormat)
    {
        var env = InspectMediaEnvironment();
        if (!env.IsAvailable || env.FfmpegPath is null)
        {
            throw new InvalidOperationException(env.Diagnostic ?? "ffmpeg is not available.");
        }

        KiwaFishSubtitleAdapter adapter;
        lock (_gate)
        {
            adapter = _subtitleAdapter ?? new KiwaFishSubtitleAdapter(_fileSystem, _config.CacheDir, _safProvider);
            _subtitleAdapter = adapter;
        }

        return adapter.ExtractEmbeddedSubtitleAsync(env.FfmpegPath, mediaPathOrUri, streamIndex, outputFormat).GetAwaiter().GetResult();
    }

    public KiwaFishTranscodePlan PlanTranscode(string mediaPathOrUri, string videoCodec = "copy", string audioCodec = "copy")
    {
        KiwaFishEngineConfig cfg;
        KiwaFishTranscodeGuard guard;
        lock (_gate)
        {
            cfg = _config;
            guard = _transcodeGuard ?? new KiwaFishTranscodeGuard(cfg.CacheDir);
            _transcodeGuard = guard;
        }

        var policy = new KiwaFishTranscodePolicy(
            AllowVideoTranscoding: cfg.AllowVideoTranscoding,
            AllowAudioTranscoding: cfg.AllowAudioTranscoding,
            AllowRemuxing: cfg.AllowRemuxing,
            MaxThreads: cfg.MaxEncodingThreads);
        return guard.BuildHlsPlan(mediaPathOrUri, policy, videoCodec, audioCodec);
    }

    public KiwaFishUserAuthService Users => _userService ?? throw new InvalidOperationException("Engine is not initialized.");
    public KiwaFishLibraryService Libraries => _libraryService ?? throw new InvalidOperationException("Engine is not initialized.");
    public KiwaFishPluginManager Plugins => _pluginManager ?? throw new InvalidOperationException("Engine is not initialized.");
    public KiwaFishWebBundleStatus InspectWebBundle() => (_webAssets ?? new KiwaFishWebAssets(_config.WebDir)).InspectBundle();

    public KiwaFishEngineSnapshot Stop()
    {
        lock (_gate)
        {
            _state = KiwaFishEngineState.Stopping;
            _pluginManager?.Dispose();
            _transcodeGuard?.CancelAllActiveProcesses();
            _transcodeGuard?.CleanupSegments();
            _subtitleAdapter?.CleanupCache();
            if (_sqliteStorage is not null)
            {
                _sqliteStorage.CheckpointAndShutdownAsync().GetAwaiter().GetResult();
            }

            _state = KiwaFishEngineState.Stopped;
            _lastError = null;
            return BuildSnapshotLocked();
        }
    }

    public static IReadOnlyList<string> BuildCanonicalJellyfinArgs(KiwaFishEngineConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var args = new List<string>
        {
            "--datadir", config.DataDir,
            "--cachedir", config.CacheDir,
            "--configdir", config.ConfigDir,
            "--logdir", config.LogDir,
            "--webdir", config.WebDir,
        };
        if (!string.IsNullOrWhiteSpace(config.FfmpegPath))
        {
            args.Add("--ffmpeg");
            args.Add(config.FfmpegPath);
        }

        args.Add("--nowebclient");
        args.Add("false");
        return args;
    }

    public static UserPolicy CreateUserPolicy(KiwaFishEngineConfig config) => new()
    {
        EnableVideoPlaybackTranscoding = config.AllowVideoTranscoding,
        EnableAudioPlaybackTranscoding = config.AllowAudioTranscoding,
        EnablePlaybackRemuxing = config.AllowRemuxing,
    };

    public static EncodingOptions CreateEncodingOptions(KiwaFishEngineConfig config) => new()
    {
        TranscodingTempPath = Path.Combine(config.CacheDir, "transcodes"),
        EncoderAppPath = config.FfmpegPath ?? string.Empty,
        EncoderAppPathDisplay = config.FfmpegPath ?? string.Empty,
        HardwareAccelerationType = HardwareAccelerationType.none,
        EnableHardwareEncoding = false,
        EnableTonemapping = false,
        EnableVppTonemapping = false,
        EnableVideoToolboxTonemapping = false,
        EnableEnhancedNvdecDecoder = false,
        EnableIntelLowPowerH264HwEncoder = false,
        EnableIntelLowPowerHevcHwEncoder = false,
        VaapiDevice = string.Empty,
        QsvDevice = string.Empty,
        EncodingThreadCount = Math.Clamp(config.MaxEncodingThreads, 1, 4),
        EnableThrottling = true,
        EnableSegmentDeletion = true,
        EnableSubtitleExtraction = false,
    };

    private static KiwaFishRuntimeProbe ProbeRuntimeInternal(bool sqliteVerified = false)
    {
        var aspNetAvailable =
            Type.GetType("Microsoft.AspNetCore.Builder.WebApplication, Microsoft.AspNetCore.App", throwOnError: false) is not null ||
            Type.GetType("Microsoft.AspNetCore.Hosting.WebHostBuilder, Microsoft.AspNetCore.Hosting", throwOnError: false) is not null;

        var blocker = aspNetAvailable
            ? null
            : "NETSDK1082: Microsoft.AspNetCore.App.Runtime.android-arm64 is unavailable on NuGet (HTTP 404).";

        return new KiwaFishRuntimeProbe(
            FrameworkDescription: RuntimeInformation.FrameworkDescription,
            RuntimeIdentifier: RuntimeInformation.RuntimeIdentifier,
            JellyfinBaselineTag: BaselineTag,
            AspNetCoreHostingAvailable: aspNetAvailable,
            SqliteWalVerified: sqliteVerified,
            HostingBlocker: blocker);
    }

    private KiwaFishEngineSnapshot BuildSnapshotLocked()
    {
        var host = new KiwaFishHttpHostConfig(_config.BindLan, _config.HttpPort, _config.BaseUrl);
        return new KiwaFishEngineSnapshot(
            State: _state,
            BindAddress: host.BindAddress,
            HttpPort: host.HttpPort,
            WebClientPath: host.WebClientPath,
            DirectPlayDefault: !_config.AllowVideoTranscoding && !_config.AllowAudioTranscoding,
            TranscodingEnabled: _config.AllowVideoTranscoding || _config.AllowAudioTranscoding,
            CanonicalArgs: BuildCanonicalJellyfinArgs(_config),
            Probe: _lastProbe,
            SqliteHealth: _sqliteHealth,
            PortStatus: _portStatus,
            RegisteredLibraryCount: _libraries.Count,
            FfmpegAvailable: _ffmpegEnv?.IsAvailable == true,
            FfmpegOrigin: _ffmpegEnv?.Origin.ToString() ?? KiwaFishBinaryOrigin.NotFound.ToString(),
            UserCount: SafeUserCount(),
            ActivePluginCount: _pluginManager?.GetLoadedPluginInfos().Count ?? 0,
            WebBundleReady: (_webAssets ?? new KiwaFishWebAssets(_config.WebDir)).InspectBundle().IsComplete,
            LastError: _lastError);
    }

    private int SafeUserCount()
    {
        if (_userService is null || _state == KiwaFishEngineState.Stopped)
        {
            return 0;
        }

        try
        {
            return _userService.ListUsersAsync().GetAwaiter().GetResult().Count;
        }
        catch
        {
            return 0;
        }
    }

    private sealed class UnboundSafDocumentProvider : ISafDocumentProvider
    {
        public bool HasPersistentPermission(string uriOrTree) => false;
        public IReadOnlyList<FileSystemMetadata> EnumerateChildren(string treeUri) => [];
        public FileSystemMetadata? GetMetadata(string pathOrUri) => null;
        public bool Exists(string pathOrUri) => false;
        public Stream OpenReadStream(string documentUri) =>
            throw new UnauthorizedAccessException($"No Android ContentResolver SAF provider bound for {documentUri}");
    }
}
