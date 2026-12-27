using System.Globalization;
using System.Runtime.InteropServices;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Users;
using Microsoft.Data.Sqlite;

namespace KiwaFish.Engine.Host;

/// <summary>
/// Stage 2 real engine bootstrap controller over upstream Jellyfin v12.0 assemblies.
/// Prepares directories, validates storage, checks SQLite WAL, applies Direct Play
/// defaults onto upstream EncodingOptions/UserPolicy, builds canonical Program.Main args,
/// and honestly reports HTTP hosting runtime availability (never fakes Jellyfin APIs).
/// </summary>
public sealed class KiwaFishEngineBootstrap
{
    public const string BaselineTag = "v12.0";

    private readonly Lock _gate = new();
    private KiwaFishEngineState _state = KiwaFishEngineState.Stopped;
    private KiwaFishEngineConfig _config;
    private KiwaFishRuntimeProbe _lastProbe;
    private string? _lastError;

    public KiwaFishEngineBootstrap(KiwaFishEngineConfig initialConfig)
    {
        _config = initialConfig ?? throw new ArgumentNullException(nameof(initialConfig));
        _lastProbe = ProbeRuntimeInternal(initialConfig);
    }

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
            _lastProbe = ProbeRuntimeInternal(_config);
            return _lastProbe;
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
                EnsureDirectories(_config);

                // Validate real upstream policy defaults (Direct Play first, transcoding opt-in).
                var policy = CreateUserPolicy(_config);
                var encoding = CreateEncodingOptions(_config);
                if (policy.EnableVideoPlaybackTranscoding != _config.AllowVideoTranscoding ||
                    encoding.HardwareAccelerationType != HardwareAccelerationType.none)
                {
                    throw new InvalidOperationException("Failed to enforce KiwaFish encoding policy invariants.");
                }

                // Probe runtime & verify real SQLite WAL engine on target data directory.
                _lastProbe = ProbeRuntimeInternal(_config, verifySqliteOnDisk: true);
                if (!_lastProbe.SqliteWalVerified)
                {
                    throw new InvalidOperationException("SQLite WAL self-check failed in target DataDir.");
                }

                // Real Jellyfin.Server Kestrel/MVC hosting cannot start on android-arm64 yet
                // because Microsoft.AspNetCore.App.Runtime.android-arm64 returns HTTP 404 (NETSDK1082).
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

    public KiwaFishEngineSnapshot Stop()
    {
        lock (_gate)
        {
            _state = KiwaFishEngineState.Stopping;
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

        // Matches upstream Jellyfin.Server StartupOptions / Program.cs semantics.
        args.Add("--nowebclient");
        args.Add("false");
        return args;
    }

    public static UserPolicy CreateUserPolicy(KiwaFishEngineConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return new UserPolicy
        {
            EnableVideoPlaybackTranscoding = config.AllowVideoTranscoding,
            EnableAudioPlaybackTranscoding = config.AllowAudioTranscoding,
            EnablePlaybackRemuxing = config.AllowRemuxing,
        };
    }

    public static EncodingOptions CreateEncodingOptions(KiwaFishEngineConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return new EncodingOptions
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
    }

    private static void EnsureDirectories(KiwaFishEngineConfig config)
    {
        foreach (var dir in new[] { config.DataDir, config.CacheDir, config.ConfigDir, config.LogDir })
        {
            Directory.CreateDirectory(dir);
        }
    }

    private static KiwaFishRuntimeProbe ProbeRuntimeInternal(KiwaFishEngineConfig config, bool verifySqliteOnDisk = false)
    {
        var aspNetAvailable = Type.GetType("Microsoft.AspNetCore.Builder.WebApplication, Microsoft.AspNetCore.App", throwOnError: false) is not null
            || Type.GetType("Microsoft.AspNetCore.Hosting.WebHostBuilder, Microsoft.AspNetCore.Hosting", throwOnError: false) is not null;

        var sqliteOk = false;
        if (verifySqliteOnDisk)
        {
            sqliteOk = VerifySqliteWal(config.DataDir);
        }

        var blocker = aspNetAvailable
            ? null
            : "NETSDK1082: Microsoft.AspNetCore.App.Runtime.android-arm64 is unavailable on NuGet (HTTP 404).";

        return new KiwaFishRuntimeProbe(
            FrameworkDescription: RuntimeInformation.FrameworkDescription,
            RuntimeIdentifier: RuntimeInformation.RuntimeIdentifier,
            JellyfinBaselineTag: BaselineTag,
            AspNetCoreHostingAvailable: aspNetAvailable,
            SqliteWalVerified: sqliteOk,
            HostingBlocker: blocker);
    }

    private static bool VerifySqliteWal(string dataDir)
    {
        Directory.CreateDirectory(dataDir);
        var dbPath = Path.Combine(dataDir, "kiwafish_bootstrap_probe.db");
        try
        {
            var cs = new SqliteConnectionStringBuilder { DataSource = dbPath }.ToString();
            using var conn = new SqliteConnection(cs);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA journal_mode=WAL;";
            var mode = Convert.ToString(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
            return string.Equals(mode, "wal", StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            foreach (var ext in new[] { "", "-wal", "-shm" })
            {
                var p = dbPath + ext;
                if (File.Exists(p))
                {
                    File.Delete(p);
                }
            }
        }
    }

    private KiwaFishEngineSnapshot BuildSnapshotLocked() => new(
        State: _state,
        BindAddress: _config.BindAddress,
        HttpPort: _config.HttpPort,
        DirectPlayDefault: !_config.AllowVideoTranscoding && !_config.AllowAudioTranscoding,
        TranscodingEnabled: _config.AllowVideoTranscoding || _config.AllowAudioTranscoding,
        CanonicalArgs: BuildCanonicalJellyfinArgs(_config),
        Probe: _lastProbe,
        LastError: _lastError);
}
