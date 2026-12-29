using System.IO.Enumeration;
using MediaBrowser.Model.IO;

namespace KiwaFish.Android.Adapters.Storage;

/// <summary>
/// Abstraction bridging Android ContentResolver/SAF documents into the .NET engine
/// without assuming physical POSIX paths exist.
/// </summary>
public interface ISafDocumentProvider
{
    bool HasPersistentPermission(string uriOrTree);
    /// <summary>
    /// Enumerates direct children. Providers must set <see cref="FileSystemMetadata.LengthIsKnown"/>
    /// to false when a file's exact length is unavailable; zero is a valid empty-file size.
    /// </summary>
    IReadOnlyList<FileSystemMetadata> EnumerateChildren(string treeUri);
    /// <summary>Returns metadata with LengthIsKnown=false when a file size is unknown.</summary>
    FileSystemMetadata? GetMetadata(string pathOrUri);
    bool Exists(string pathOrUri);
    Stream OpenReadStream(string documentUri);
}

/// <summary>
/// Full implementation of upstream Jellyfin <see cref="IFileSystem"/> unifying
/// private POSIX storage with SAF content:// URIs so upstream <c>DirectoryService</c>
/// works directly without modifying Jellyfin's directory caching logic.
/// </summary>
public sealed class KiwaFishFileSystemAdapter : IFileSystem
{
    private readonly ISafDocumentProvider _safProvider;

    public KiwaFishFileSystemAdapter(ISafDocumentProvider safProvider)
    {
        _safProvider = safProvider ?? throw new ArgumentNullException(nameof(safProvider));
    }

    public static bool IsContentUri(string path) =>
        path.StartsWith("content://", StringComparison.OrdinalIgnoreCase);

    public bool IsUriPath(string path) => IsContentUri(path);

    public Stream OpenReadStream(string pathOrUri)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pathOrUri);
        if (IsUriPath(pathOrUri))
        {
            EnsureSafPermission(pathOrUri);
            return _safProvider.OpenReadStream(pathOrUri);
        }

        return File.Open(pathOrUri, FileMode.Open, FileAccess.Read, FileShare.Read);
    }

    public bool IsShortcut(string filename) =>
        filename.EndsWith(".strm", StringComparison.OrdinalIgnoreCase) ||
        filename.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase);

    public string? ResolveShortcut(string filename) => filename;

    public void CreateShortcut(string shortcutPath, string target)
    {
        if (IsUriPath(shortcutPath))
        {
            throw new NotSupportedException($"Creating shortcuts is blocked on SAF URI: {shortcutPath}");
        }

        File.WriteAllText(shortcutPath, target);
    }

    public string MakeAbsolutePath(string folderPath, string filePath) =>
        IsUriPath(filePath) || Path.IsPathRooted(filePath) ? filePath : Path.Combine(folderPath, filePath);

    public void MoveDirectory(string source, string destination)
    {
        if (IsUriPath(source) || IsUriPath(destination))
        {
            throw new NotSupportedException("MoveDirectory is not supported on SAF content:// URIs.");
        }

        Directory.Move(source, destination);
    }

    public IEnumerable<FileSystemMetadata> GetFiles(string path, bool recursive = false) =>
        GetFiles(path, "*", extensions: null, enableCaseSensitiveExtensions: false, recursive);

    public IEnumerable<FileSystemMetadata> GetFiles(string path, string searchPattern, bool recursive = false) =>
        GetFiles(path, searchPattern, extensions: null, enableCaseSensitiveExtensions: false, recursive);

    public IEnumerable<FileSystemMetadata> GetFiles(
        string path,
        IReadOnlyList<string>? extensions,
        bool enableCaseSensitiveExtensions,
        bool recursive) =>
        GetFiles(path, "*", extensions, enableCaseSensitiveExtensions, recursive);

    public IEnumerable<FileSystemMetadata> GetFiles(
        string path,
        string searchPattern,
        IReadOnlyList<string>? extensions,
        bool enableCaseSensitiveExtensions,
        bool recursive)
    {
        var comparison = enableCaseSensitiveExtensions ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var normalized = extensions?.Select(ext => ext.StartsWith('.') ? ext : "." + ext).ToArray();

        if (IsUriPath(path))
        {
            EnsureSafPermission(path);
            foreach (var entry in EnumerateSafChildren(path))
            {
                if (entry.IsDirectory)
                {
                    if (recursive)
                    {
                        foreach (var nested in GetFiles(entry.FullName, searchPattern, extensions, enableCaseSensitiveExtensions, true))
                        {
                            yield return nested;
                        }
                    }

                    continue;
                }

                if (MatchesPattern(entry.Name, searchPattern) && MatchesExtensions(entry.Name, normalized, comparison))
                {
                    yield return entry;
                }
            }

            yield break;
        }

        if (!Directory.Exists(path))
        {
            yield break;
        }

        var option = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
        foreach (var file in Directory.EnumerateFiles(path, searchPattern, option))
        {
            var name = Path.GetFileName(file);
            if (MatchesExtensions(name, normalized, comparison))
            {
                yield return GetFileInfo(file);
            }
        }
    }

    public IEnumerable<FileSystemMetadata> GetDirectories(string path, bool recursive = false)
    {
        if (IsUriPath(path))
        {
            EnsureSafPermission(path);
            foreach (var entry in _safProvider.EnumerateChildren(path))
            {
                if (!entry.IsDirectory)
                {
                    continue;
                }

                yield return entry;
                if (recursive)
                {
                    foreach (var nested in GetDirectories(entry.FullName, true))
                    {
                        yield return nested;
                    }
                }
            }

            yield break;
        }

        if (!Directory.Exists(path))
        {
            yield break;
        }

        var option = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
        foreach (var dir in Directory.EnumerateDirectories(path, "*", option))
        {
            yield return GetDirectoryInfo(dir);
        }
    }

    public IEnumerable<FileSystemMetadata> GetFileSystemEntries(string path, bool recursive = false)
    {
        if (IsUriPath(path))
        {
            EnsureSafPermission(path);
            foreach (var entry in _safProvider.EnumerateChildren(path))
            {
                yield return entry;
                if (recursive && entry.IsDirectory)
                {
                    foreach (var nested in GetFileSystemEntries(entry.FullName, true))
                    {
                        yield return nested;
                    }
                }
            }

            yield break;
        }

        foreach (var file in GetFiles(path, recursive))
        {
            yield return file;
        }

        foreach (var dir in GetDirectories(path, recursive))
        {
            yield return dir;
        }
    }

    public IEnumerable<string> GetFilePaths(string path, bool recursive = false) =>
        GetFiles(path, recursive).Select(f => f.FullName);

    public IEnumerable<string> GetFilePaths(string path, string[]? extensions, bool enableCaseSensitiveExtensions, bool recursive) =>
        GetFiles(path, extensions, enableCaseSensitiveExtensions, recursive).Select(f => f.FullName);

    public IEnumerable<string> GetDirectoryPaths(string path, bool recursive = false) =>
        GetDirectories(path, recursive).Select(d => d.FullName);

    public IEnumerable<string> GetFileSystemEntryPaths(string path, bool recursive = false) =>
        GetFileSystemEntries(path, recursive).Select(e => e.FullName);

    public FileSystemMetadata GetDirectoryInfo(string path)
    {
        if (IsUriPath(path))
        {
            EnsureSafPermission(path);
            return GetSafMetadata(path) ?? new FileSystemMetadata { FullName = path, Name = path, IsDirectory = true, Exists = false };
        }

        var info = new DirectoryInfo(path);
        return new FileSystemMetadata
        {
            Exists = info.Exists,
            FullName = info.FullName,
            Name = info.Name,
            IsDirectory = true,
            LastWriteTimeUtc = info.Exists ? info.LastWriteTimeUtc : DateTime.MinValue,
            CreationTimeUtc = info.Exists ? info.CreationTimeUtc : DateTime.MinValue,
        };
    }

    public FileSystemMetadata GetFileInfo(string path)
    {
        if (IsUriPath(path))
        {
            EnsureSafPermission(path);
            return _safProvider.GetMetadata(path) ?? new FileSystemMetadata { FullName = path, Name = path, IsDirectory = false, Exists = false };
        }

        var info = new FileInfo(path);
        return new FileSystemMetadata
        {
            Exists = info.Exists,
            FullName = info.FullName,
            Name = info.Name,
            IsDirectory = false,
            Length = info.Exists ? info.Length : 0,
            LengthIsKnown = info.Exists,
            LastWriteTimeUtc = info.Exists ? info.LastWriteTimeUtc : DateTime.MinValue,
            CreationTimeUtc = info.Exists ? info.CreationTimeUtc : DateTime.MinValue,
        };
    }

    public FileSystemMetadata GetFileSystemInfo(string path)
    {
        if (IsUriPath(path))
        {
            EnsureSafPermission(path);
            return _safProvider.GetMetadata(path) ?? new FileSystemMetadata { FullName = path, Name = path, Exists = false };
        }

        return Directory.Exists(path) ? GetDirectoryInfo(path) : GetFileInfo(path);
    }

    public bool DirectoryExists(string path)
    {
        if (IsUriPath(path))
        {
            return _safProvider.HasPersistentPermission(path) && GetSafMetadata(path) is { Exists: true, IsDirectory: true };
        }

        return Directory.Exists(path);
    }

    public bool FileExists(string path)
    {
        if (IsUriPath(path))
        {
            return _safProvider.HasPersistentPermission(path) && GetSafMetadata(path) is { IsDirectory: false, Exists: true };
        }

        return File.Exists(path);
    }

    public void DeleteFile(string path)
    {
        if (IsUriPath(path))
        {
            throw new NotSupportedException($"Destructive delete blocked on SAF URI: {path}");
        }

        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    public DateTime GetCreationTimeUtc(string path) => GetFileSystemInfo(path).CreationTimeUtc;
    public DateTime GetCreationTimeUtc(FileSystemMetadata info) => info.CreationTimeUtc;
    public DateTime GetLastWriteTimeUtc(string path) => GetFileSystemInfo(path).LastWriteTimeUtc;
    public DateTime GetLastWriteTimeUtc(FileSystemMetadata info) => info.LastWriteTimeUtc;
    public void SetAttributes(string path, bool isHidden, bool readOnly) { }
    public void SetHidden(string path, bool isHidden) { }

    public IEnumerable<FileSystemMetadata> GetDrives() =>
        DriveInfo.GetDrives()
            .Where(d => d.IsReady)
            .Select(d => new FileSystemMetadata
            {
                FullName = d.RootDirectory.FullName,
                Name = d.Name,
                IsDirectory = true,
                Exists = true,
            });

    public string GetFileNameWithoutExtension(FileSystemMetadata info) => Path.GetFileNameWithoutExtension(info.Name);

    public string GetValidFilename(string filename)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(filename.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray());
    }

    public bool IsPathFile(string path) => !DirectoryExists(path);

    public void SwapFiles(string file1, string file2)
    {
        if (IsUriPath(file1) || IsUriPath(file2))
        {
            throw new NotSupportedException("SwapFiles is not supported on SAF content:// URIs.");
        }

        var backup = file1 + ".kiwafish.bak";
        File.Move(file1, backup, overwrite: true);
        File.Move(file2, file1, overwrite: true);
        File.Move(backup, file2, overwrite: true);
    }

    public bool AreEqual(string path1, string path2) =>
        string.Equals(path1, path2, StringComparison.Ordinal);

    public bool ContainsSubPath(string parentPath, string path)
    {
        var normalizedParent = parentPath.TrimEnd('/') + "/";
        return path.StartsWith(normalizedParent, StringComparison.Ordinal) ||
               string.Equals(path.TrimEnd('/'), parentPath.TrimEnd('/'), StringComparison.Ordinal);
    }

    private FileSystemMetadata? GetSafMetadata(string pathOrUri)
    {
        var metadata = _safProvider.GetMetadata(pathOrUri);
        return metadata is null ? null : NormalizeSafMetadata(metadata);
    }

    private IEnumerable<FileSystemMetadata> EnumerateSafChildren(string pathOrUri)
    {
        foreach (var entry in _safProvider.EnumerateChildren(pathOrUri))
            yield return NormalizeSafMetadata(entry);
    }

    private static FileSystemMetadata NormalizeSafMetadata(FileSystemMetadata metadata)
    {
        if (!metadata.IsDirectory && metadata.Length < 0)
        {
            metadata.Length = 0;
            metadata.LengthIsKnown = false;
        }

        return metadata;
    }

    private void EnsureSafPermission(string pathOrUri)
    {
        if (!_safProvider.HasPersistentPermission(pathOrUri))
        {
            throw new UnauthorizedAccessException($"SAF persistent permission missing or revoked for: {pathOrUri}");
        }
    }

    private static bool MatchesPattern(string name, string searchPattern) =>
        string.IsNullOrEmpty(searchPattern) || searchPattern == "*" ||
        FileSystemName.MatchesSimpleExpression(searchPattern, name, ignoreCase: true);

    private static bool MatchesExtensions(string name, string[]? normalizedExtensions, StringComparison comparison) =>
        normalizedExtensions is null || normalizedExtensions.Length == 0 ||
        normalizedExtensions.Any(ext => name.EndsWith(ext, comparison));
}
