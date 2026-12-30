using Android.Content;
using MediaBrowser.Model.IO;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace KiwaFish.AndroidHost;

/// <summary>
/// Wraps Jellyfin's upstream ManagedFileSystem so virtual /kiwafish-remote/&lt;serverId&gt;/...
/// paths transparently enumerate and read Android KiwaSync HTTP/WebDAV documents while leaving
/// all normal local filesystem paths untouched.
/// </summary>
internal sealed class RemoteAwareFileSystem : IFileSystem
{
    private readonly IFileSystem _inner;
    private readonly RemoteServerCatalog _remote;

    public RemoteAwareFileSystem(IFileSystem inner, RemoteServerCatalog remote)
    {
        _inner = inner;
        _remote = remote;
    }

    public static void Install(Context context, RemoteServerCatalog provider, RemoteHttpBridge bridge)
    {
        ExternalStorageHooks.IsVirtualPath = RemoteServerCatalog.IsVirtualPath;
        ExternalStorageHooks.DirectoryExists = provider.DirectoryExists;
        ExternalStorageHooks.FileSystemDecorator = inner => new RemoteAwareFileSystem(inner, provider);
        ExternalStorageHooks.ResolveNativeInputUrl = path =>
        {
            if (RemoteMediaIdentity.TryParse(path, out var identity))
            {
                if (identity.RelativePath.Length == 0)
                    return null;
                provider.Log($"REMOTE NATIVE INPUT resolved identity='{identity.ServerId}' mode=loopback-range");
                return bridge.BuildPlaybackUrl(identity.ServerId, identity.RelativePath);
            }

            if (!RemoteServerCatalog.TryParseVirtualPath(path, out var serverId, out var relativePath) ||
                serverId.Length == 0 || relativePath.Length == 0)
                return null;
            provider.Log($"REMOTE NATIVE INPUT resolved legacy path='{path}' mode=loopback-range");
            return bridge.BuildPlaybackUrl(serverId, relativePath);
        };
        ExternalStorageHooks.OpenReadStream = path =>
        {
            if (RemoteMediaIdentity.TryParse(path, out var identity))
            {
                var entry = provider.GetEntry(identity);
                return entry.IsDirectory ? null : provider.OpenRead(identity);
            }

            if (!RemoteServerCatalog.IsVirtualPath(path))
                return null;
            var doc = provider.ResolveDocument(path);
            if (doc.IsDirectory)
                return null;
            return new RemoteHttpRangeStream(provider.FindServer(doc.ServerId), doc.RelativePath, doc.Length);
        };
        KiwaFishDiagnostics.Append(context, "remote stream hooks installed; catalogue scanning uses RemoteLibraryHooks.");
    }

    public bool IsShortcut(string filename) => !RemoteServerCatalog.IsVirtualPath(filename) && _inner.IsShortcut(filename);
    public string? ResolveShortcut(string filename) => RemoteServerCatalog.IsVirtualPath(filename) ? null : _inner.ResolveShortcut(filename);
    public void CreateShortcut(string shortcutPath, string target)
    {
        if (RemoteServerCatalog.IsVirtualPath(shortcutPath))
            throw new UnauthorizedAccessException("El almacenamiento remote es de solo lectura.");
        _inner.CreateShortcut(shortcutPath, target);
    }

    public string MakeAbsolutePath(string folderPath, string filePath)
    {
        if (RemoteServerCatalog.IsVirtualPath(filePath))
            return RemoteServerCatalog.NormalizeVirtualPath(filePath);
        if (RemoteServerCatalog.IsVirtualPath(folderPath))
        {
            var combined = RemoteServerCatalog.NormalizeVirtualPath($"{folderPath}/{filePath.TrimStart('/', '\\')}");
            if (!RemoteServerCatalog.IsVirtualPath(combined))
                throw new UnauthorizedAccessException("La ruta remota contiene segmentos no permitidos.");
            return combined;
        }
        return _inner.MakeAbsolutePath(folderPath, filePath);
    }

    public void MoveDirectory(string source, string destination)
    {
        if (RemoteServerCatalog.IsVirtualPath(source) || RemoteServerCatalog.IsVirtualPath(destination))
            throw new UnauthorizedAccessException("El almacenamiento remote es de solo lectura.");
        _inner.MoveDirectory(source, destination);
    }

    public FileSystemMetadata GetFileSystemInfo(string path)
    {
        if (!RemoteServerCatalog.IsVirtualPath(path))
            return _inner.GetFileSystemInfo(path);

        var normalized = RemoteServerCatalog.NormalizeVirtualPath(path);
        if (string.Equals(normalized, RemoteServerCatalog.VirtualRootPrefix, StringComparison.Ordinal))
        {
            return new FileSystemMetadata
            {
                Exists = true,
                FullName = RemoteServerCatalog.VirtualRootPrefix,
                Name = "KiwaSync remote",
                Extension = string.Empty,
                IsDirectory = true,
                CreationTimeUtc = DateTime.UnixEpoch,
                LastWriteTimeUtc = DateTime.UnixEpoch
            };
        }

        try
        {
            var document = _remote.ResolveDocument(normalized);
            var metadata = ToMetadata(document);
            _remote.Log($"remote FS stat path='{normalized}' exists={metadata.Exists} directory={metadata.IsDirectory} lengthKnown={metadata.LengthIsKnown} length={metadata.Length}");
            return metadata;
        }
        catch (FileNotFoundException)
        {
            return Missing(normalized, isDirectory: false);
        }
    }

    public FileSystemMetadata GetFileInfo(string path)
    {
        if (!RemoteServerCatalog.IsVirtualPath(path))
            return _inner.GetFileInfo(path);

        var info = GetFileSystemInfo(path);
        if (info.IsDirectory)
            return Missing(path, isDirectory: false);
        return info;
    }

    public FileSystemMetadata GetDirectoryInfo(string path)
    {
        if (!RemoteServerCatalog.IsVirtualPath(path))
            return _inner.GetDirectoryInfo(path);

        var info = GetFileSystemInfo(path);
        if (!info.IsDirectory)
            return Missing(path, isDirectory: true);
        return info;
    }

    public string GetValidFilename(string filename) => _inner.GetValidFilename(filename);

    public DateTime GetCreationTimeUtc(FileSystemMetadata info) => info.CreationTimeUtc;
    public DateTime GetCreationTimeUtc(string path) => RemoteServerCatalog.IsVirtualPath(path) ? GetFileSystemInfo(path).CreationTimeUtc : _inner.GetCreationTimeUtc(path);
    public DateTime GetLastWriteTimeUtc(FileSystemMetadata info) => info.LastWriteTimeUtc;
    public DateTime GetLastWriteTimeUtc(string path) => RemoteServerCatalog.IsVirtualPath(path) ? GetFileSystemInfo(path).LastWriteTimeUtc : _inner.GetLastWriteTimeUtc(path);

    public void SwapFiles(string file1, string file2)
    {
        if (RemoteServerCatalog.IsVirtualPath(file1) || RemoteServerCatalog.IsVirtualPath(file2))
            throw new UnauthorizedAccessException("El almacenamiento remote es de solo lectura.");
        _inner.SwapFiles(file1, file2);
    }

    public bool AreEqual(string path1, string path2)
    {
        if (RemoteServerCatalog.IsVirtualPath(path1) || RemoteServerCatalog.IsVirtualPath(path2))
            return string.Equals(RemoteServerCatalog.NormalizeVirtualPath(path1), RemoteServerCatalog.NormalizeVirtualPath(path2), StringComparison.Ordinal);
        return _inner.AreEqual(path1, path2);
    }

    public bool ContainsSubPath(string parentPath, string path)
    {
        if (RemoteServerCatalog.IsVirtualPath(parentPath) || RemoteServerCatalog.IsVirtualPath(path))
        {
            var p = RemoteServerCatalog.NormalizeVirtualPath(parentPath);
            var c = RemoteServerCatalog.NormalizeVirtualPath(path);
            return c.StartsWith(p.TrimEnd('/') + "/", StringComparison.Ordinal);
        }
        return _inner.ContainsSubPath(parentPath, path);
    }

    public string GetFileNameWithoutExtension(FileSystemMetadata info) => _inner.GetFileNameWithoutExtension(info);

    public bool IsPathFile(string path)
    {
        if (!RemoteServerCatalog.IsVirtualPath(path))
            return _inner.IsPathFile(path);
        var info = GetFileSystemInfo(path);
        return info.Exists && !info.IsDirectory;
    }

    public void DeleteFile(string path)
    {
        if (RemoteServerCatalog.IsVirtualPath(path))
            throw new UnauthorizedAccessException("El almacenamiento remote es de solo lectura.");
        _inner.DeleteFile(path);
    }

    public IEnumerable<FileSystemMetadata> GetDirectories(string path, bool recursive = false)
        => GetFileSystemEntries(path, recursive).Where(e => e.IsDirectory);

    public IEnumerable<FileSystemMetadata> GetFiles(string path, bool recursive = false)
        => GetFileSystemEntries(path, recursive).Where(e => !e.IsDirectory);

    public IEnumerable<FileSystemMetadata> GetFiles(string path, string searchPattern, bool recursive = false)
        => GetFiles(path, searchPattern, null, false, recursive);

    public IEnumerable<FileSystemMetadata> GetFiles(string path, IReadOnlyList<string>? extensions, bool enableCaseSensitiveExtensions, bool recursive)
        => GetFiles(path, "*", extensions, enableCaseSensitiveExtensions, recursive);

    public IEnumerable<FileSystemMetadata> GetFiles(string path, string searchPattern, IReadOnlyList<string>? extensions, bool enableCaseSensitiveExtensions, bool recursive)
    {
        if (!RemoteServerCatalog.IsVirtualPath(path))
            return _inner.GetFiles(path, searchPattern, extensions, enableCaseSensitiveExtensions, recursive);

        var regex = BuildWildcardRegex(searchPattern);
        var comparison = enableCaseSensitiveExtensions ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var normalizedExtensions = extensions?
            .Select(ext => ext.StartsWith('.') ? ext : "." + ext)
            .ToArray();
        var files = GetFiles(path, recursive).Where(f =>
        {
            if (regex is not null && !regex.IsMatch(f.Name)) return false;
            if (normalizedExtensions is { Length: > 0 } && !normalizedExtensions.Any(ext => string.Equals(f.Extension, ext, comparison))) return false;
            return true;
        }).ToList();

        return files;
    }

    public IEnumerable<FileSystemMetadata> GetFileSystemEntries(string path, bool recursive = false)
    {
        if (!RemoteServerCatalog.IsVirtualPath(path))
            return _inner.GetFileSystemEntries(path, recursive);
        var timer = Stopwatch.StartNew();
        try
        {
            var normalized = RemoteServerCatalog.NormalizeVirtualPath(path);
            List<FileSystemMetadata> results;
            if (string.Equals(normalized, RemoteServerCatalog.VirtualRootPrefix, StringComparison.Ordinal))
            {
                var roots = _remote.GetServers();
                results = roots.Select(r => new FileSystemMetadata
                {
                    Exists = true, FullName = r.VirtualPath, Name = r.Name, Extension = string.Empty,
                    IsDirectory = true, CreationTimeUtc = DateTime.UnixEpoch, LastWriteTimeUtc = DateTime.UnixEpoch
                }).ToList();

                if (recursive)
                {
                    var queue = new Queue<RemoteDocumentInfo>(roots.Select(root => _remote.ResolveDocument(root.VirtualPath)));
                    while (queue.Count > 0)
                    {
                        var current = queue.Dequeue();
                        foreach (var child in _remote.ListChildren(current))
                        {
                            results.Add(ToMetadata(child));
                            if (child.IsDirectory)
                                queue.Enqueue(child);
                        }
                    }
                }
            }
            else
            {
                var rootDoc = _remote.ResolveDocument(normalized);
                if (!rootDoc.IsDirectory)
                {
                    _remote.Log($"remote FS entries path='{normalized}' recursive={recursive} result=not-directory elapsedMs={timer.ElapsedMilliseconds}");
                    return [];
                }
                if (!recursive)
                    results = _remote.ListChildren(rootDoc).Select(ToMetadata).ToList();
                else
                {
                    results = [];
                    var queue = new Queue<RemoteDocumentInfo>();
                    queue.Enqueue(rootDoc);
                    while (queue.Count > 0)
                    {
                        var current = queue.Dequeue();
                        foreach (var child in _remote.ListChildren(current))
                        {
                            results.Add(ToMetadata(child));
                            if (child.IsDirectory) queue.Enqueue(child);
                        }
                    }
                }
            }
            var dirs = results.Count(x => x.IsDirectory);
            // Always record successful listings, including small and fast folders.
            // The previous threshold hid the exact case expected for a small movie library.
            _remote.Log($"remote FS entries path='{normalized}' recursive={recursive} elapsedMs={timer.ElapsedMilliseconds} total={results.Count} dirs={dirs} files={results.Count - dirs}");
            return results;
        }
        catch (Exception ex)
        {
            _remote.Log($"remote FS entries failed path='{path}' recursive={recursive} elapsedMs={timer.ElapsedMilliseconds} error={ex.GetType().Name}: {ex.Message}");
            throw;
        }
    }

    public IEnumerable<string> GetDirectoryPaths(string path, bool recursive = false)
        => RemoteServerCatalog.IsVirtualPath(path) ? GetDirectories(path, recursive).Select(d => d.FullName) : _inner.GetDirectoryPaths(path, recursive);

    public IEnumerable<string> GetFilePaths(string path, bool recursive = false)
        => RemoteServerCatalog.IsVirtualPath(path) ? GetFiles(path, recursive).Select(f => f.FullName) : _inner.GetFilePaths(path, recursive);

    public IEnumerable<string> GetFilePaths(string path, string[]? extensions, bool enableCaseSensitiveExtensions, bool recursive)
        => RemoteServerCatalog.IsVirtualPath(path) ? GetFiles(path, extensions, enableCaseSensitiveExtensions, recursive).Select(f => f.FullName) : _inner.GetFilePaths(path, extensions, enableCaseSensitiveExtensions, recursive);

    public IEnumerable<string> GetFileSystemEntryPaths(string path, bool recursive = false)
        => RemoteServerCatalog.IsVirtualPath(path) ? GetFileSystemEntries(path, recursive).Select(e => e.FullName) : _inner.GetFileSystemEntryPaths(path, recursive);

    public void SetHidden(string path, bool isHidden)
    {
        if (RemoteServerCatalog.IsVirtualPath(path)) return;
        _inner.SetHidden(path, isHidden);
    }

    public void SetAttributes(string path, bool isHidden, bool readOnly)
    {
        if (RemoteServerCatalog.IsVirtualPath(path)) return;
        _inner.SetAttributes(path, isHidden, readOnly);
    }

    public IEnumerable<FileSystemMetadata> GetDrives()
    {
        var list = _inner.GetDrives().ToList();
        IReadOnlyList<RemoteServerInfo> roots;
        try
        {
            roots = _remote.GetServers();
        }
        catch (IOException ex)
        {
            _remote.Log($"remote drives catalog unavailable: {ex.GetType().Name}");
            return list;
        }
        if (roots.Count > 0)
        {
            list.Add(new FileSystemMetadata
            {
                Exists = true,
                FullName = RemoteServerCatalog.VirtualRootPrefix,
                Name = "KiwaSync remote",
                Extension = string.Empty,
                IsDirectory = true,
                CreationTimeUtc = DateTime.UnixEpoch,
                LastWriteTimeUtc = DateTime.UnixEpoch
            });
        }
        return list;
    }

    public bool DirectoryExists(string path)
    {
        if (!RemoteServerCatalog.IsVirtualPath(path))
            return _inner.DirectoryExists(path);
        return _remote.DirectoryExists(path);
    }

    public bool FileExists(string path)
    {
        if (!RemoteServerCatalog.IsVirtualPath(path))
            return _inner.FileExists(path);
        var info = GetFileInfo(path);
        return info.Exists && !info.IsDirectory;
    }

    private static FileSystemMetadata ToMetadata(RemoteDocumentInfo doc) => new()
    {
        Exists = true,
        FullName = doc.VirtualPath,
        Name = doc.Name,
        Extension = doc.IsDirectory ? string.Empty : Path.GetExtension(doc.Name),
        // Jellyfin's FileSystemMetadata.Length is non-nullable. Keep the numeric
        // placeholder at zero but mark it unknown so Jellyfin never persists it as item.Size.
        Length = doc.IsDirectory || doc.Length < 0 ? 0 : doc.Length,
        LengthIsKnown = doc.IsDirectory || doc.Length >= 0,
        LastWriteTimeUtc = doc.LastWriteTimeUtc,
        CreationTimeUtc = doc.LastWriteTimeUtc,
        IsDirectory = doc.IsDirectory
    };

    private static FileSystemMetadata Missing(string path, bool isDirectory) => new()
    {
        Exists = false,
        FullName = path,
        Name = Path.GetFileName(path),
        Extension = isDirectory ? string.Empty : Path.GetExtension(path),
        IsDirectory = isDirectory
    };

    private static Regex? BuildWildcardRegex(string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern) || pattern == "*")
            return null;
        var escaped = Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".");
        return new Regex($"^{escaped}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }
}
