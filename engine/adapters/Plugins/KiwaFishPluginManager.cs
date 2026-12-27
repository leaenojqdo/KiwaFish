using System.IO.Compression;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Text.Json.Serialization;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;

namespace KiwaFish.Android.Adapters.Plugins;

public sealed record KiwaFishPluginManifest(
    Guid Guid,
    string Name,
    string Version,
    string? Description = null,
    string? Owner = null,
    string? TargetAbi = null,
    string? AssemblyFileName = null);

public sealed record KiwaFishPluginStateRecord(
    Guid Id,
    string Name,
    string Version,
    string? Description,
    string DirectoryPath,
    string? AssemblyPath,
    bool Enabled,
    PluginStatus Status,
    string? Diagnostic);

/// <summary>
/// Mirrors upstream <c>Emby.Server.Implementations.Plugins.PluginLoadContext</c>
/// using a collectible <see cref="AssemblyLoadContext"/> and <see cref="AssemblyDependencyResolver"/>.
/// </summary>
public sealed class KiwaFishPluginLoadContext : AssemblyLoadContext
{
    private readonly AssemblyDependencyResolver _resolver;

    public KiwaFishPluginLoadContext(string pluginAssemblyPath) : base(name: Path.GetFileNameWithoutExtension(pluginAssemblyPath), isCollectible: true)
    {
        _resolver = new AssemblyDependencyResolver(pluginAssemblyPath);
    }

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        // Keep shared host contracts (e.g. MediaBrowser.Common containing IPlugin) unified with default ALC.
        var existing = Default.Assemblies.FirstOrDefault(a =>
            string.Equals(a.GetName().Name, assemblyName.Name, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            return existing;
        }

        var path = _resolver.ResolveAssemblyToPath(assemblyName);
        return path is not null ? LoadFromAssemblyPath(path) : null;
    }
}

/// <summary>
/// Authentic Jellyfin plugin manager supporting discovery, zip-slip-safe install,
/// real dynamic <see cref="IPlugin"/> assembly loading via collectible <see cref="AssemblyLoadContext"/>,
/// persistent enable/disable state, unload, and uninstall.
/// </summary>
public sealed class KiwaFishPluginManager : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _pluginsDir;
    private readonly string _stateFilePath;
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, LoadedEntry> _loaded = [];
    private readonly Dictionary<Guid, bool> _enabledOverrides = [];

    public KiwaFishPluginManager(string pluginsDir, string pluginConfigDir)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginsDir);
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginConfigDir);
        _pluginsDir = pluginsDir;
        Directory.CreateDirectory(_pluginsDir);
        Directory.CreateDirectory(pluginConfigDir);
        _stateFilePath = Path.Combine(pluginConfigDir, "kiwafish_plugins.json");
        LoadPersistedState();
    }

    public string PluginsDirectory => _pluginsDir;

    public IReadOnlyList<KiwaFishPluginStateRecord> DiscoverAndLoadAll()
    {
        lock (_gate)
        {
            var results = new List<KiwaFishPluginStateRecord>();
            if (!Directory.Exists(_pluginsDir))
            {
                return results;
            }

            foreach (var dir in Directory.EnumerateDirectories(_pluginsDir))
            {
                results.Add(LoadSingleDirectoryLocked(dir));
            }

            SavePersistedStateLocked();
            return results;
        }
    }

    public KiwaFishPluginStateRecord InstallFromZip(string zipPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(zipPath);
        if (!File.Exists(zipPath))
        {
            throw new FileNotFoundException("Plugin archive not found.", zipPath);
        }

        using var archive = ZipFile.OpenRead(zipPath);
        var manifestEntry = archive.Entries.FirstOrDefault(e =>
            e.Name.Equals("meta.json", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException("Plugin archive is missing required meta.json.");

        KiwaFishPluginManifest manifest;
        using (var ms = manifestEntry.Open())
        {
            manifest = JsonSerializer.Deserialize<KiwaFishPluginManifest>(ms, JsonOptions)
                ?? throw new InvalidDataException("Invalid plugin meta.json.");
        }

        var safeName = SanitizeFolderName($"{manifest.Name}_{manifest.Version}");
        var targetDir = Path.GetFullPath(Path.Combine(_pluginsDir, safeName));
        if (Directory.Exists(targetDir))
        {
            Directory.Delete(targetDir, recursive: true);
        }

        Directory.CreateDirectory(targetDir);
        var targetPrefix = targetDir.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name))
            {
                continue;
            }

            var destination = Path.GetFullPath(Path.Combine(targetDir, entry.FullName));
            if (!destination.StartsWith(targetPrefix, StringComparison.Ordinal))
            {
                throw new InvalidDataException($"Rejected zip-slip path traversal entry: {entry.FullName}");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            entry.ExtractToFile(destination, overwrite: true);
        }

        lock (_gate)
        {
            _enabledOverrides[manifest.Guid] = true;
            var record = LoadSingleDirectoryLocked(targetDir);
            SavePersistedStateLocked();
            return record;
        }
    }

    public KiwaFishPluginStateRecord SetEnabled(Guid pluginId, bool enabled)
    {
        lock (_gate)
        {
            _enabledOverrides[pluginId] = enabled;
            if (!enabled && _loaded.TryGetValue(pluginId, out var existing))
            {
                existing.Context.Unload();
                _loaded.Remove(pluginId);
            }

            SavePersistedStateLocked();
            var matchDir = FindDirectoryForPluginId(pluginId);
            if (matchDir is null)
            {
                throw new KeyNotFoundException($"Plugin not found: {pluginId}");
            }

            return LoadSingleDirectoryLocked(matchDir);
        }
    }

    public bool Uninstall(Guid pluginId)
    {
        lock (_gate)
        {
            if (_loaded.TryGetValue(pluginId, out var entry))
            {
                try
                {
                    entry.Instance.OnUninstalling();
                }
                catch
                {
                }

                entry.Context.Unload();
                _loaded.Remove(pluginId);
            }

            _enabledOverrides.Remove(pluginId);
            var dir = FindDirectoryForPluginId(pluginId);
            if (dir is not null && Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }

            SavePersistedStateLocked();
            return dir is not null;
        }
    }

    public IReadOnlyList<PluginInfo> GetLoadedPluginInfos()
    {
        lock (_gate)
        {
            return _loaded.Values.Select(v => v.Instance.GetPluginInfo()).ToArray();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            foreach (var entry in _loaded.Values)
            {
                try
                {
                    entry.Context.Unload();
                }
                catch
                {
                }
            }

            _loaded.Clear();
        }
    }

    private KiwaFishPluginStateRecord LoadSingleDirectoryLocked(string dir)
    {
        var metaPath = Path.Combine(dir, "meta.json");
        if (!File.Exists(metaPath))
        {
            return new KiwaFishPluginStateRecord(Guid.Empty, Path.GetFileName(dir), "0.0.0", null, dir, null, false, PluginStatus.Malfunctioned, "Missing meta.json.");
        }

        KiwaFishPluginManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<KiwaFishPluginManifest>(File.ReadAllText(metaPath), JsonOptions);
        }
        catch (Exception ex)
        {
            return new KiwaFishPluginStateRecord(Guid.Empty, Path.GetFileName(dir), "0.0.0", null, dir, null, false, PluginStatus.Malfunctioned, $"Invalid meta.json: {ex.Message}");
        }

        if (manifest is null || manifest.Guid == Guid.Empty)
        {
            return new KiwaFishPluginStateRecord(Guid.Empty, Path.GetFileName(dir), "0.0.0", null, dir, null, false, PluginStatus.Malfunctioned, "meta.json missing valid guid.");
        }

        var enabled = !_enabledOverrides.TryGetValue(manifest.Guid, out var pref) || pref;
        var dllPath = !string.IsNullOrWhiteSpace(manifest.AssemblyFileName)
            ? Path.Combine(dir, manifest.AssemblyFileName)
            : Directory.EnumerateFiles(dir, "*.dll").FirstOrDefault();

        if (!enabled)
        {
            return new KiwaFishPluginStateRecord(manifest.Guid, manifest.Name, manifest.Version, manifest.Description, dir, dllPath, false, PluginStatus.Disabled, "Disabled by persisted configuration.");
        }

        if (string.IsNullOrWhiteSpace(dllPath) || !File.Exists(dllPath))
        {
            return new KiwaFishPluginStateRecord(manifest.Guid, manifest.Name, manifest.Version, manifest.Description, dir, dllPath, true, PluginStatus.Malfunctioned, "Plugin DLL not found.");
        }

        if (_loaded.TryGetValue(manifest.Guid, out var already))
        {
            return new KiwaFishPluginStateRecord(manifest.Guid, already.Instance.Name, already.Instance.Version.ToString(), already.Instance.Description, dir, dllPath, true, PluginStatus.Active, "Loaded in collectible AssemblyLoadContext.");
        }

        try
        {
            var alc = new KiwaFishPluginLoadContext(dllPath);
            var asm = alc.LoadFromAssemblyPath(Path.GetFullPath(dllPath));
            var pluginType = asm.GetTypes()
                .FirstOrDefault(t => typeof(IPlugin).IsAssignableFrom(t) && !t.IsAbstract && !t.IsInterface);

            if (pluginType is null)
            {
                alc.Unload();
                return new KiwaFishPluginStateRecord(manifest.Guid, manifest.Name, manifest.Version, manifest.Description, dir, dllPath, true, PluginStatus.Malfunctioned, "No concrete MediaBrowser.Common.Plugins.IPlugin implementation found.");
            }

            if (Activator.CreateInstance(pluginType) is not IPlugin instance)
            {
                alc.Unload();
                return new KiwaFishPluginStateRecord(manifest.Guid, manifest.Name, manifest.Version, manifest.Description, dir, dllPath, true, PluginStatus.Malfunctioned, $"Failed to instantiate plugin type '{pluginType.FullName}'.");
            }

            _loaded[manifest.Guid] = new LoadedEntry(alc, instance);
            return new KiwaFishPluginStateRecord(instance.Id, instance.Name, instance.Version.ToString(), instance.Description, dir, dllPath, true, PluginStatus.Active, "Loaded in collectible AssemblyLoadContext.");
        }
        catch (Exception ex)
        {
            return new KiwaFishPluginStateRecord(manifest.Guid, manifest.Name, manifest.Version, manifest.Description, dir, dllPath, true, PluginStatus.Malfunctioned, ex.Message);
        }
    }

    private string? FindDirectoryForPluginId(Guid pluginId)
    {
        if (!Directory.Exists(_pluginsDir))
        {
            return null;
        }

        foreach (var dir in Directory.EnumerateDirectories(_pluginsDir))
        {
            var meta = Path.Combine(dir, "meta.json");
            if (!File.Exists(meta))
            {
                continue;
            }

            try
            {
                var manifest = JsonSerializer.Deserialize<KiwaFishPluginManifest>(File.ReadAllText(meta), JsonOptions);
                if (manifest?.Guid == pluginId)
                {
                    return dir;
                }
            }
            catch
            {
            }
        }

        return null;
    }

    private void LoadPersistedState()
    {
        if (!File.Exists(_stateFilePath))
        {
            return;
        }

        try
        {
            var data = JsonSerializer.Deserialize<Dictionary<Guid, bool>>(File.ReadAllText(_stateFilePath), JsonOptions);
            if (data is not null)
            {
                foreach (var (id, enabled) in data)
                {
                    _enabledOverrides[id] = enabled;
                }
            }
        }
        catch
        {
        }
    }

    private void SavePersistedStateLocked()
    {
        File.WriteAllText(_stateFilePath, JsonSerializer.Serialize(_enabledOverrides, JsonOptions));
    }

    private static string SanitizeFolderName(string raw)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(raw.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return string.IsNullOrEmpty(cleaned) ? "plugin" : cleaned;
    }

    private sealed record LoadedEntry(KiwaFishPluginLoadContext Context, IPlugin Instance);
}
