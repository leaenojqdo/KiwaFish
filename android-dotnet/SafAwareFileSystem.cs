using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Android.Content;
using Android.Provider;
using MediaBrowser.Model.IO;

namespace KiwaFish.AndroidHost;

internal sealed record SafDocumentInfo(
    string RootId,
    string DocumentId,
    string VirtualPath,
    string Name,
    string MimeType,
    long Length,
    DateTime LastWriteTimeUtc,
    bool IsDirectory,
    Android.Net.Uri TreeUri,
    Android.Net.Uri DocumentUri,
    string[] RelativeSegments);

/// <summary>
/// Resolves virtual /kiwafish-saf/&lt;rootId&gt;/... paths through Android DocumentsContract
/// with a short-TTL directory cache so library scanning and FFprobe stay responsive.
/// </summary>
internal sealed class SafAwareFileSystemProvider
{
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan AvailabilityCacheTtl = TimeSpan.FromSeconds(1);

    private readonly Context _context;
    private readonly ConcurrentDictionary<string, (DateTime ExpiresUtc, List<SafDocumentInfo> Children)> _dirCache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (DateTime ExpiresUtc, SafRootAvailability Status)> _availabilityCache = new(StringComparer.Ordinal);

    public SafAwareFileSystemProvider(Context context)
    {
        _context = context;
    }

    public void InvalidateCache()
    {
        _dirCache.Clear();
        _availabilityCache.Clear();
    }

    private SafRootAvailability GetAvailability(SafRootEntry root)
    {
        var now = DateTime.UtcNow;
        if (_availabilityCache.TryGetValue(root.Id, out var cached) && cached.ExpiresUtc > now)
            return cached.Status;

        var status = SafLibraryRegistry.CheckAvailability(_context, root);
        _availabilityCache[root.Id] = (now.Add(AvailabilityCacheTtl), status);
        return status;
    }

    public void Log(string message) => KiwaFishDiagnostics.Append(_context, message);

    public bool DirectoryExists(string virtualPath)
    {
        if (!SafLibraryRegistry.IsVirtualPath(virtualPath))
            return false;
        var normalized = SafLibraryRegistry.NormalizeVirtualPath(virtualPath);
        if (string.Equals(normalized, SafLibraryRegistry.VirtualRootPrefix, StringComparison.Ordinal))
            return true;
        var timer = Stopwatch.StartNew();
        try
        {
            var exists = ResolveDocument(virtualPath).IsDirectory;
            Log($"SAF PATH validate path='{virtualPath}' exists={exists} elapsedMs={timer.ElapsedMilliseconds}");
            return exists;
        }
        catch (FileNotFoundException ex)
        {
            Log($"SAF PATH validate path='{virtualPath}' exists=false elapsedMs={timer.ElapsedMilliseconds} reason={ex.GetType().Name}");
            return false;
        }
    }

    public SafDocumentInfo ResolveDocument(string virtualPath)
    {
        if (!SafLibraryRegistry.TryParseVirtualPath(virtualPath, out var rootId, out var relSegments))
            throw new FileNotFoundException($"No es una ruta SAF válida: {virtualPath}");

        if (rootId is null)
            throw new FileNotFoundException("La raíz virtual /kiwafish-saf no es un documento.");

        var root = SafLibraryRegistry.FindById(rootId)
            ?? throw new SafAvailabilityException(SafRootAvailability.PermissionRevoked, $"La raíz SAF '{rootId}' no está registrada.");

        var availability = GetAvailability(root);
        if (availability != SafRootAvailability.Available)
        {
            var reason = availability == SafRootAvailability.PermissionRevoked
                ? $"El permiso SAF para '{root.DisplayName}' fue revocado."
                : $"El proveedor SAF para '{root.DisplayName}' está desconectado o no disponible.";
            throw new SafAvailabilityException(availability, reason);
        }

        var treeUri = Android.Net.Uri.Parse(root.TreeUri)
            ?? throw new SafAvailabilityException(SafRootAvailability.PermissionRevoked, $"URI SAF inválido para '{root.DisplayName}'.");
        var rootDocId = DocumentsContract.GetTreeDocumentId(treeUri);
        var rootDocUri = DocumentsContract.BuildDocumentUriUsingTree(treeUri, rootDocId)
            ?? throw new SafAvailabilityException(SafRootAvailability.Disconnected, $"No se pudo construir el URI raíz para '{root.DisplayName}'.");

        var current = new SafDocumentInfo(
            root.Id,
            rootDocId ?? string.Empty,
            root.VirtualPath,
            root.DisplayName,
            DocumentsContract.Document.MimeTypeDir,
            0,
            root.AddedAtUtc,
            true,
            treeUri,
            rootDocUri,
            []);

        if (relSegments.Length == 0)
            return current;

        var walked = new List<string>(relSegments.Length);
        foreach (var segment in relSegments)
        {
            var children = ListChildren(current);
            var match = children.FirstOrDefault(c => string.Equals(c.Name, segment, StringComparison.Ordinal))
                        ?? children.FirstOrDefault(c => string.Equals(c.Name, segment, StringComparison.OrdinalIgnoreCase));
            if (match is null)
                throw new FileNotFoundException($"No se encontró '{segment}' en '{current.VirtualPath}'.");
            walked.Add(match.Name);
            current = match;
        }

        return current;
    }

    public List<SafDocumentInfo> ListChildren(SafDocumentInfo directory)
    {
        if (!directory.IsDirectory) return [];
        var cacheKey = directory.VirtualPath;
        if (_dirCache.TryGetValue(cacheKey, out var cached) && cached.ExpiresUtc > DateTime.UtcNow)
        {
            Log($"SAF ENUM cache-hit path='{directory.VirtualPath}' children={cached.Children.Count}");
            return cached.Children;
        }
        var timer = Stopwatch.StartNew();
        var resolver = _context.ContentResolver
            ?? throw new SafAvailabilityException(SafRootAvailability.Disconnected, "ContentResolver no está disponible.");
        var childrenUri = DocumentsContract.BuildChildDocumentsUriUsingTree(directory.TreeUri, directory.DocumentId)
            ?? throw new SafAvailabilityException(SafRootAvailability.Disconnected, $"No se pudo consultar el directorio '{directory.VirtualPath}'.");
        string[] projection =
        [
            DocumentsContract.Document.ColumnDocumentId,
            DocumentsContract.Document.ColumnDisplayName,
            DocumentsContract.Document.ColumnMimeType,
            DocumentsContract.Document.ColumnSize,
            DocumentsContract.Document.ColumnLastModified,
            DocumentsContract.Document.ColumnFlags
        ];
        var results = new List<SafDocumentInfo>();
        try
        {
            Log($"SAF ENUM query-start path='{directory.VirtualPath}' uriAuthority='{directory.TreeUri.Authority}' documentIdHash={FingerprintDocumentId(directory.DocumentId)}");
            using var cursor = resolver.Query(childrenUri, projection, null, null, null);
            if (cursor is null)
                throw new SafAvailabilityException(SafRootAvailability.Disconnected, $"El proveedor SAF no devolvió resultados para '{directory.VirtualPath}'.");
            while (cursor.MoveToNext())
            {
                var docId = cursor.GetString(0);
                var name = cursor.GetString(1);
                var mime = cursor.GetString(2) ?? string.Empty;
                var size = cursor.IsNull(3) ? -1L : cursor.GetLong(3);
                var modifiedMs = cursor.IsNull(4) ? 0L : cursor.GetLong(4);
                var flags = cursor.IsNull(5) ? 0L : cursor.GetLong(5);
                if (string.IsNullOrWhiteSpace(docId) || string.IsNullOrWhiteSpace(name)) continue;
                var isDir = string.Equals(mime, DocumentsContract.Document.MimeTypeDir, StringComparison.Ordinal);
                var childDocUri = DocumentsContract.BuildDocumentUriUsingTree(directory.TreeUri, docId);
                if (childDocUri is null) continue;
                var rel = new string[directory.RelativeSegments.Length + 1];
                Array.Copy(directory.RelativeSegments, rel, directory.RelativeSegments.Length);
                rel[^1] = name;
                var childPath = $"{directory.VirtualPath}/{name}";
                var lastWrite = modifiedMs > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(modifiedMs).UtcDateTime : DateTime.UnixEpoch;
                results.Add(new SafDocumentInfo(directory.RootId, docId, childPath, name, mime,
                    isDir ? 0 : size, lastWrite, isDir, directory.TreeUri, childDocUri, rel));
                var displaySize = isDir ? "0" : size >= 0 ? size.ToString(System.Globalization.CultureInfo.InvariantCulture) : "unknown";
                Log($"SAF ENUM entry path='{childPath}' kind={(isDir ? "directory" : "file")} mime='{mime}' size={displaySize} flags={flags} documentIdHash={FingerprintDocumentId(docId)}");
            }
        }
        catch (SafAvailabilityException ex)
        {
            Log($"SAF ENUM failed path='{directory.VirtualPath}' elapsedMs={timer.ElapsedMilliseconds} error={ex.GetType().Name}: {ex.Message}");
            throw;
        }
        catch (Java.Lang.SecurityException ex)
        {
            Log($"SAF ENUM permission-failed path='{directory.VirtualPath}' elapsedMs={timer.ElapsedMilliseconds} error={ex.Message}");
            throw new SafAvailabilityException(SafRootAvailability.PermissionRevoked, $"Permiso SAF revocado al listar '{directory.VirtualPath}'.", ex);
        }
        catch (Exception ex)
        {
            Log($"SAF ENUM failed path='{directory.VirtualPath}' elapsedMs={timer.ElapsedMilliseconds} error={ex.GetType().Name}: {ex.Message}");
            throw new SafAvailabilityException(SafRootAvailability.Disconnected, $"Proveedor SAF inaccesible al listar '{directory.VirtualPath}': {ex.Message}", ex);
        }
        _dirCache[cacheKey] = (DateTime.UtcNow.Add(CacheTtl), results);
        var dirs = results.Count(x => x.IsDirectory);
        var listing = string.Join(" | ", results.Select(x => $"{(x.IsDirectory ? "DIR" : "FILE")} {x.Name} [{x.MimeType}; {x.Length} bytes]"));
        Log($"SAF ENUM query-done path='{directory.VirtualPath}' elapsedMs={timer.ElapsedMilliseconds} total={results.Count} dirs={dirs} files={results.Count - dirs} entries=[{listing}]");
        return results;
    }

    private static string FingerprintDocumentId(string documentId) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(documentId)).AsSpan(0, 6)).ToLowerInvariant();

    public Stream OpenReadStream(SafDocumentInfo doc)
    {
        var timer = Stopwatch.StartNew();
        Log($"SAF READ open-start path='{doc.VirtualPath}' size={doc.Length}");
        var resolver = _context.ContentResolver
            ?? throw new SafAvailabilityException(SafRootAvailability.Disconnected, "ContentResolver no está disponible.");
        try
        {
            var pfd = resolver.OpenFileDescriptor(doc.DocumentUri, "r")
                ?? throw new SafAvailabilityException(SafRootAvailability.Disconnected, $"El proveedor SAF no pudo abrir '{doc.VirtualPath}'.");
            var stream = new SafSeekableStream(pfd, doc.Length,
                message => Log($"SAF READ path='{doc.VirtualPath}' {message}"));
            var knownLength = stream.KnownLength?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "unknown";
            Log($"SAF READ open-ok path='{doc.VirtualPath}' elapsedMs={timer.ElapsedMilliseconds} canSeek={stream.CanSeek} length={knownLength}");
            return stream;
        }
        catch (SafAvailabilityException ex)
        {
            Log($"SAF READ failed path='{doc.VirtualPath}' elapsedMs={timer.ElapsedMilliseconds} error={ex.GetType().Name}: {ex.Message}");
            throw;
        }
        catch (Java.Lang.SecurityException ex)
        {
            Log($"SAF READ permission-failed path='{doc.VirtualPath}' elapsedMs={timer.ElapsedMilliseconds} error={ex.Message}");
            throw new SafAvailabilityException(SafRootAvailability.PermissionRevoked, $"Permiso SAF revocado al abrir '{doc.VirtualPath}'.", ex);
        }
        catch (Java.IO.FileNotFoundException ex)
        {
            Log($"SAF READ not-found path='{doc.VirtualPath}' elapsedMs={timer.ElapsedMilliseconds} error={ex.Message}");
            throw new FileNotFoundException($"Archivo SAF no encontrado: '{doc.VirtualPath}'.", ex);
        }
        catch (Exception ex)
        {
            Log($"SAF READ failed path='{doc.VirtualPath}' elapsedMs={timer.ElapsedMilliseconds} error={ex.GetType().Name}: {ex.Message}");
            throw new SafAvailabilityException(SafRootAvailability.Disconnected, $"Error abriendo archivo SAF '{doc.VirtualPath}': {ex.Message}", ex);
        }
    }
}

/// <summary>
/// Wraps Jellyfin's upstream ManagedFileSystem so virtual /kiwafish-saf/&lt;rootId&gt;/...
/// paths transparently enumerate and read Android SAF / KiwaSync documents while leaving
/// all normal local filesystem paths untouched.
/// </summary>
internal sealed class SafAwareFileSystem : IFileSystem
{
    private readonly IFileSystem _inner;
    private readonly SafAwareFileSystemProvider _saf;

    public SafAwareFileSystem(IFileSystem inner, SafAwareFileSystemProvider saf)
    {
        _inner = inner;
        _saf = saf;
    }

    public static void Install(Context context, SafAwareFileSystemProvider provider, SafHttpBridge bridge)
    {
        ExternalStorageHooks.IsVirtualPath = SafLibraryRegistry.IsVirtualPath;
        ExternalStorageHooks.DirectoryExists = provider.DirectoryExists;
        ExternalStorageHooks.FileSystemDecorator = inner => new SafAwareFileSystem(inner, provider);
        ExternalStorageHooks.ResolveNativeInputUrl = path =>
        {
            if (!SafLibraryRegistry.TryParseVirtualPath(path, out var rootId, out var rel) ||
                rootId is null || rel.Length == 0)
                return null;
            provider.Log($"SAF NATIVE INPUT resolved path='{path}' segments={rel.Length} mode=loopback-range");
            return bridge.BuildPlaybackUrl(rootId, rel);
        };
        ExternalStorageHooks.OpenReadStream = path =>
        {
            if (!SafLibraryRegistry.IsVirtualPath(path))
                return null;
            var doc = provider.ResolveDocument(path);
            if (doc.IsDirectory)
                return null;
            return provider.OpenReadStream(doc);
        };
        KiwaFishDiagnostics.Append(context, "SAF ExternalStorageHooks installed.");
    }

    public bool IsShortcut(string filename) => !SafLibraryRegistry.IsVirtualPath(filename) && _inner.IsShortcut(filename);
    public string? ResolveShortcut(string filename) => SafLibraryRegistry.IsVirtualPath(filename) ? null : _inner.ResolveShortcut(filename);
    public void CreateShortcut(string shortcutPath, string target)
    {
        if (SafLibraryRegistry.IsVirtualPath(shortcutPath))
            throw new UnauthorizedAccessException("El almacenamiento SAF es de solo lectura.");
        _inner.CreateShortcut(shortcutPath, target);
    }

    public string MakeAbsolutePath(string folderPath, string filePath)
    {
        if (SafLibraryRegistry.IsVirtualPath(filePath))
            return SafLibraryRegistry.NormalizeVirtualPath(filePath);
        if (SafLibraryRegistry.IsVirtualPath(folderPath))
            return SafLibraryRegistry.NormalizeVirtualPath($"{folderPath}/{filePath.TrimStart('/', '\\')}");
        return _inner.MakeAbsolutePath(folderPath, filePath);
    }

    public void MoveDirectory(string source, string destination)
    {
        if (SafLibraryRegistry.IsVirtualPath(source) || SafLibraryRegistry.IsVirtualPath(destination))
            throw new UnauthorizedAccessException("El almacenamiento SAF es de solo lectura.");
        _inner.MoveDirectory(source, destination);
    }

    public FileSystemMetadata GetFileSystemInfo(string path)
    {
        if (!SafLibraryRegistry.IsVirtualPath(path))
            return _inner.GetFileSystemInfo(path);

        var normalized = SafLibraryRegistry.NormalizeVirtualPath(path);
        if (string.Equals(normalized, SafLibraryRegistry.VirtualRootPrefix, StringComparison.Ordinal))
        {
            _saf.Log($"SAF FS info path='{normalized}' exists=true isDirectory=true size=0 kind=virtual-root");
            return new FileSystemMetadata
            {
                Exists = true,
                FullName = SafLibraryRegistry.VirtualRootPrefix,
                Name = "KiwaSync SAF",
                Extension = string.Empty,
                IsDirectory = true,
                CreationTimeUtc = DateTime.UnixEpoch,
                LastWriteTimeUtc = DateTime.UtcNow
            };
        }

        try
        {
            var metadata = ToMetadata(_saf.ResolveDocument(normalized));
            var displaySize = metadata.LengthIsKnown ? metadata.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) : "unknown";
            _saf.Log($"SAF FS info path='{normalized}' exists={metadata.Exists} isDirectory={metadata.IsDirectory} size={displaySize}");
            return metadata;
        }
        catch (FileNotFoundException)
        {
            return Missing(normalized, isDirectory: false);
        }
    }

    public FileSystemMetadata GetFileInfo(string path)
    {
        if (!SafLibraryRegistry.IsVirtualPath(path))
            return _inner.GetFileInfo(path);

        var info = GetFileSystemInfo(path);
        if (info.IsDirectory)
            return Missing(path, isDirectory: false);
        return info;
    }

    public FileSystemMetadata GetDirectoryInfo(string path)
    {
        if (!SafLibraryRegistry.IsVirtualPath(path))
            return _inner.GetDirectoryInfo(path);

        var info = GetFileSystemInfo(path);
        if (!info.IsDirectory)
            return Missing(path, isDirectory: true);
        return info;
    }

    public string GetValidFilename(string filename) => _inner.GetValidFilename(filename);

    public DateTime GetCreationTimeUtc(FileSystemMetadata info) => info.CreationTimeUtc;
    public DateTime GetCreationTimeUtc(string path) => SafLibraryRegistry.IsVirtualPath(path) ? GetFileSystemInfo(path).CreationTimeUtc : _inner.GetCreationTimeUtc(path);
    public DateTime GetLastWriteTimeUtc(FileSystemMetadata info) => info.LastWriteTimeUtc;
    public DateTime GetLastWriteTimeUtc(string path) => SafLibraryRegistry.IsVirtualPath(path) ? GetFileSystemInfo(path).LastWriteTimeUtc : _inner.GetLastWriteTimeUtc(path);

    public void SwapFiles(string file1, string file2)
    {
        if (SafLibraryRegistry.IsVirtualPath(file1) || SafLibraryRegistry.IsVirtualPath(file2))
            throw new UnauthorizedAccessException("El almacenamiento SAF es de solo lectura.");
        _inner.SwapFiles(file1, file2);
    }

    public bool AreEqual(string path1, string path2)
    {
        if (SafLibraryRegistry.IsVirtualPath(path1) || SafLibraryRegistry.IsVirtualPath(path2))
            return string.Equals(SafLibraryRegistry.NormalizeVirtualPath(path1), SafLibraryRegistry.NormalizeVirtualPath(path2), StringComparison.Ordinal);
        return _inner.AreEqual(path1, path2);
    }

    public bool ContainsSubPath(string parentPath, string path)
    {
        if (SafLibraryRegistry.IsVirtualPath(parentPath) || SafLibraryRegistry.IsVirtualPath(path))
        {
            var p = SafLibraryRegistry.NormalizeVirtualPath(parentPath);
            var c = SafLibraryRegistry.NormalizeVirtualPath(path);
            return c.StartsWith(p.TrimEnd('/') + "/", StringComparison.Ordinal);
        }
        return _inner.ContainsSubPath(parentPath, path);
    }

    public string GetFileNameWithoutExtension(FileSystemMetadata info) => _inner.GetFileNameWithoutExtension(info);

    public bool IsPathFile(string path)
    {
        if (!SafLibraryRegistry.IsVirtualPath(path))
            return _inner.IsPathFile(path);
        var info = GetFileSystemInfo(path);
        return info.Exists && !info.IsDirectory;
    }

    public void DeleteFile(string path)
    {
        if (SafLibraryRegistry.IsVirtualPath(path))
            throw new UnauthorizedAccessException("El almacenamiento SAF es de solo lectura.");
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
        if (!SafLibraryRegistry.IsVirtualPath(path))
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
        var requestedExtensions = extensions is null ? "any" : string.Join(",", extensions);
        _saf.Log($"SAF FILE FILTER path='{path}' pattern='{searchPattern}' recursive={recursive} extensions='{requestedExtensions}' matched={files.Count}");
        return files;
    }

    public IEnumerable<FileSystemMetadata> GetFileSystemEntries(string path, bool recursive = false)
    {
        if (!SafLibraryRegistry.IsVirtualPath(path))
            return _inner.GetFileSystemEntries(path, recursive);
        var timer = Stopwatch.StartNew();
        try
        {
            var normalized = SafLibraryRegistry.NormalizeVirtualPath(path);
            List<FileSystemMetadata> results;
            if (string.Equals(normalized, SafLibraryRegistry.VirtualRootPrefix, StringComparison.Ordinal))
            {
                var roots = SafLibraryRegistry.GetAll();
                results = roots.Select(r => new FileSystemMetadata
                {
                    Exists = true, FullName = r.VirtualPath, Name = r.DisplayName, Extension = string.Empty,
                    IsDirectory = true, CreationTimeUtc = r.AddedAtUtc, LastWriteTimeUtc = r.AddedAtUtc
                }).ToList();

                if (recursive)
                {
                    var queue = new Queue<SafDocumentInfo>(roots.Select(root => _saf.ResolveDocument(root.VirtualPath)));
                    while (queue.Count > 0)
                    {
                        var current = queue.Dequeue();
                        foreach (var child in _saf.ListChildren(current))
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
                var rootDoc = _saf.ResolveDocument(normalized);
                if (!rootDoc.IsDirectory)
                {
                    _saf.Log($"SAF FS entries path='{normalized}' recursive={recursive} result=not-directory elapsedMs={timer.ElapsedMilliseconds}");
                    return [];
                }
                if (!recursive)
                    results = _saf.ListChildren(rootDoc).Select(ToMetadata).ToList();
                else
                {
                    results = [];
                    var queue = new Queue<SafDocumentInfo>();
                    queue.Enqueue(rootDoc);
                    while (queue.Count > 0)
                    {
                        var current = queue.Dequeue();
                        foreach (var child in _saf.ListChildren(current))
                        {
                            results.Add(ToMetadata(child));
                            if (child.IsDirectory) queue.Enqueue(child);
                        }
                    }
                }
            }
            var dirs = results.Count(x => x.IsDirectory);
            _saf.Log($"SAF FS entries path='{normalized}' recursive={recursive} elapsedMs={timer.ElapsedMilliseconds} total={results.Count} dirs={dirs} files={results.Count - dirs}");
            return results;
        }
        catch (Exception ex)
        {
            _saf.Log($"SAF FS entries failed path='{path}' recursive={recursive} elapsedMs={timer.ElapsedMilliseconds} error={ex.GetType().Name}: {ex.Message}");
            throw;
        }
    }

    public IEnumerable<string> GetDirectoryPaths(string path, bool recursive = false)
        => SafLibraryRegistry.IsVirtualPath(path) ? GetDirectories(path, recursive).Select(d => d.FullName) : _inner.GetDirectoryPaths(path, recursive);

    public IEnumerable<string> GetFilePaths(string path, bool recursive = false)
        => SafLibraryRegistry.IsVirtualPath(path) ? GetFiles(path, recursive).Select(f => f.FullName) : _inner.GetFilePaths(path, recursive);

    public IEnumerable<string> GetFilePaths(string path, string[]? extensions, bool enableCaseSensitiveExtensions, bool recursive)
        => SafLibraryRegistry.IsVirtualPath(path) ? GetFiles(path, extensions, enableCaseSensitiveExtensions, recursive).Select(f => f.FullName) : _inner.GetFilePaths(path, extensions, enableCaseSensitiveExtensions, recursive);

    public IEnumerable<string> GetFileSystemEntryPaths(string path, bool recursive = false)
        => SafLibraryRegistry.IsVirtualPath(path) ? GetFileSystemEntries(path, recursive).Select(e => e.FullName) : _inner.GetFileSystemEntryPaths(path, recursive);

    public void SetHidden(string path, bool isHidden)
    {
        if (SafLibraryRegistry.IsVirtualPath(path)) return;
        _inner.SetHidden(path, isHidden);
    }

    public void SetAttributes(string path, bool isHidden, bool readOnly)
    {
        if (SafLibraryRegistry.IsVirtualPath(path)) return;
        _inner.SetAttributes(path, isHidden, readOnly);
    }

    public IEnumerable<FileSystemMetadata> GetDrives()
    {
        var list = _inner.GetDrives().ToList();
        var roots = SafLibraryRegistry.GetAll();
        if (roots.Count > 0)
        {
            list.Add(new FileSystemMetadata
            {
                Exists = true,
                FullName = SafLibraryRegistry.VirtualRootPrefix,
                Name = "KiwaSync SAF",
                Extension = string.Empty,
                IsDirectory = true,
                CreationTimeUtc = DateTime.UnixEpoch,
                LastWriteTimeUtc = DateTime.UtcNow
            });
        }
        return list;
    }

    public bool DirectoryExists(string path)
    {
        if (!SafLibraryRegistry.IsVirtualPath(path))
            return _inner.DirectoryExists(path);
        return _saf.DirectoryExists(path);
    }

    public bool FileExists(string path)
    {
        if (!SafLibraryRegistry.IsVirtualPath(path))
            return _inner.FileExists(path);
        var info = GetFileInfo(path);
        var exists = info.Exists && !info.IsDirectory;
        var displaySize = info.LengthIsKnown ? info.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) : "unknown";
        _saf.Log($"SAF FS file-exists path='{path}' exists={exists} size={displaySize}");
        return exists;
    }

    private static FileSystemMetadata ToMetadata(SafDocumentInfo doc) => new()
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
