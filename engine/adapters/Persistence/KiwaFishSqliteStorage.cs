using System.Globalization;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.DbConfiguration;
using Jellyfin.Database.Implementations.Locking;
using Jellyfin.Database.Providers.Sqlite;
using MediaBrowser.Common.Configuration;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace KiwaFish.Android.Adapters.Persistence;

public sealed record SqliteHealthReport(
    string DatabasePath,
    bool Exists,
    string JournalMode,
    string IntegrityCheck,
    long SizeBytes);

/// <summary>
/// Wraps the real upstream Jellyfin <see cref="SqliteDatabaseProvider"/> and
/// <see cref="JellyfinDbContext"/> for durable Android persistence in private DataPath.
/// Rejects cache/temp paths and enforces WAL + integrity verification + fast backup/restore.
/// </summary>
public sealed class KiwaFishSqliteStorage
{
    private readonly IApplicationPaths _paths;
    private readonly SqliteDatabaseProvider _provider;

    public KiwaFishSqliteStorage(IApplicationPaths paths)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        ValidatePersistentDataPath(_paths.DataPath, _paths.CachePath);
        Directory.CreateDirectory(_paths.DataPath);
        _provider = new SqliteDatabaseProvider(_paths, NullLogger<SqliteDatabaseProvider>.Instance);
    }

    public string DatabasePath => Path.Combine(_paths.DataPath, "jellyfin.db");

    public IApplicationPaths ApplicationPaths => _paths;

    public DbContextOptions<JellyfinDbContext> BuildOptions()
    {
        var builder = new DbContextOptionsBuilder<JellyfinDbContext>();
        _provider.Initialise(builder, new DatabaseConfigurationOptions
        {
            DatabaseType = "Jellyfin-SQLite",
        });
        return builder.Options;
    }

    public JellyfinDbContext CreateDbContext()
    {
        var options = BuildOptions();
        var locking = new NoLockBehavior(NullLogger<NoLockBehavior>.Instance);
        return new JellyfinDbContext(options, NullLogger<JellyfinDbContext>.Instance, _provider, locking);
    }

    public async Task<SqliteHealthReport> EnsureInitializedAsync(CancellationToken cancellationToken = default)
    {
        await using var db = CreateDbContext();
        await db.Database.EnsureCreatedAsync(cancellationToken).ConfigureAwait(false);
        await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", cancellationToken).ConfigureAwait(false);
        await db.Database.ExecuteSqlRawAsync("PRAGMA synchronous=NORMAL;", cancellationToken).ConfigureAwait(false);
        return await VerifyHealthAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<SqliteHealthReport> VerifyHealthAsync(CancellationToken cancellationToken = default)
    {
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Cache = SqliteCacheMode.Private,
        }.ToString();

        await using var conn = new SqliteConnection(cs);
        await conn.OpenAsync(cancellationToken).ConfigureAwait(false);

        string journalMode;
        await using (var modeCmd = conn.CreateCommand())
        {
            modeCmd.CommandText = "PRAGMA journal_mode;";
            journalMode = Convert.ToString(await modeCmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) ?? string.Empty;
        }

        string integrity;
        await using (var checkCmd = conn.CreateCommand())
        {
            checkCmd.CommandText = "PRAGMA integrity_check;";
            integrity = Convert.ToString(await checkCmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) ?? string.Empty;
        }

        var size = File.Exists(DatabasePath) ? new FileInfo(DatabasePath).Length : 0L;
        return new SqliteHealthReport(DatabasePath, File.Exists(DatabasePath), journalMode, integrity, size);
    }

    public async Task<string> BackupAsync(CancellationToken cancellationToken = default)
    {
        await CheckpointAndShutdownAsync(cancellationToken).ConfigureAwait(false);
        return await _provider.MigrationBackupFast(cancellationToken).ConfigureAwait(false);
    }

    public Task RestoreAsync(string backupKey, CancellationToken cancellationToken = default) =>
        _provider.RestoreBackupFast(backupKey, cancellationToken);

    public async Task CheckpointAndShutdownAsync(CancellationToken cancellationToken = default)
    {
        var cs = new SqliteConnectionStringBuilder { DataSource = DatabasePath, Cache = SqliteCacheMode.Private }.ToString();
        await using (var conn = new SqliteConnection(cs))
        {
            await conn.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        SqliteConnection.ClearAllPools();
    }

    private static void ValidatePersistentDataPath(string dataPath, string? cachePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataPath);
        var fullData = Path.GetFullPath(dataPath);
        if (!string.IsNullOrWhiteSpace(cachePath))
        {
            var fullCache = Path.GetFullPath(cachePath).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (fullData.StartsWith(fullCache, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(fullData.TrimEnd(Path.DirectorySeparatorChar), fullCache.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("SQLite database DataPath must NOT reside inside temporary CachePath.");
            }
        }
    }
}

public sealed class KiwaFishApplicationPaths : IApplicationPaths
{
    public KiwaFishApplicationPaths(string dataDir, string cacheDir, string configDir, string logDir, string webDir)
    {
        ProgramDataPath = dataDir;
        DataPath = dataDir;
        CachePath = cacheDir;
        ConfigurationDirectoryPath = configDir;
        LogDirectoryPath = logDir;
        WebPath = webDir;
        TempDirectory = Path.Combine(cacheDir, "temp");
        ImageCachePath = Path.Combine(cacheDir, "images");
        VirtualDataPath = dataDir;
        ProgramSystemPath = AppContext.BaseDirectory;
        PluginsPath = Path.Combine(dataDir, "plugins");
        PluginConfigurationsPath = Path.Combine(configDir, "plugins");
        SystemConfigurationFilePath = Path.Combine(configDir, "system.xml");
        TrickplayPath = Path.Combine(dataDir, "trickplay");
        BackupPath = Path.Combine(dataDir, "backups");
    }

    public string ProgramDataPath { get; }
    public string WebPath { get; }
    public string ProgramSystemPath { get; }
    public string DataPath { get; }
    public string VirtualDataPath { get; }
    public string ImageCachePath { get; }
    public string PluginsPath { get; }
    public string PluginConfigurationsPath { get; }
    public string LogDirectoryPath { get; }
    public string ConfigurationDirectoryPath { get; }
    public string SystemConfigurationFilePath { get; }
    public string CachePath { get; }
    public string TempDirectory { get; }
    public string TrickplayPath { get; }
    public string BackupPath { get; }

    public void MakeSanityCheckOrThrow()
    {
        CreateAndCheckMarker(ConfigurationDirectoryPath, "config");
        CreateAndCheckMarker(LogDirectoryPath, "log");
        CreateAndCheckMarker(PluginsPath, "plugin");
        CreateAndCheckMarker(CachePath, "cache");
        CreateAndCheckMarker(DataPath, "data");
    }

    public void CreateAndCheckMarker(string path, string markerName, bool recursive = false)
    {
        Directory.CreateDirectory(path);
        var expected = $".jellyfin-{markerName}";
        var searchOption = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
        var conflicting = Directory.EnumerateFiles(path, ".jellyfin-*", searchOption)
            .FirstOrDefault(e => !Path.GetFileName(e).Equals(expected, StringComparison.OrdinalIgnoreCase));
        if (conflicting is not null)
        {
            throw new InvalidOperationException(
                $"Found conflicting Jellyfin marker '{conflicting}' in '{path}' while expecting '{expected}'.");
        }

        var markerFile = Path.Combine(path, expected);
        if (!File.Exists(markerFile))
        {
            File.WriteAllText(markerFile, string.Empty);
        }
    }
}
