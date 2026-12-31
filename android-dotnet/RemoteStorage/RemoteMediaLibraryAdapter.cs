using System.Security.Cryptography;
using System.Text;
using Android.Content;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;

namespace KiwaFish.AndroidHost;

/// <summary>
/// Converts KiwaSync catalogue records into genuine Jellyfin library entities.
/// No FileSystemMetadata, SAF URI, or synthetic disk directory is involved.
/// </summary>
internal sealed class RemoteMediaLibraryAdapter
{
    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".m4v", ".avi", ".mov", ".wmv", ".webm", ".mpg", ".mpeg",
        ".ts", ".m2ts", ".mts", ".flv", ".ogv", ".3gp", ".iso"
    };

    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".m4a", ".aac", ".flac", ".ogg", ".opus", ".wav", ".wma", ".alac",
        ".aiff", ".ape", ".wv"
    };

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".webp", ".tbn", ".gif", ".svg"
    };

    private static readonly HashSet<string> IgnoredDirectoryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "extras", "featurettes", "behind the scenes", "deleted scenes", "interviews",
        "scenes", "samples", "trailers", "subtitles", "subs", "metadata",
        "extrafanart", "extrathumbs", "@eaDir", "#recycle", "$RECYCLE.BIN",
        "System Volume Information", "Lost+Found"
    };

    private readonly IRemoteMediaCatalog _catalog;
    private readonly RemoteMediaIdentityResolver _identityResolver;
    private readonly Context _context;

    public RemoteMediaLibraryAdapter(Context context, IRemoteMediaCatalog catalog)
    {
        _context = context.ApplicationContext ?? context;
        _catalog = catalog;
        _identityResolver = new RemoteMediaIdentityResolver(_context);
    }

    public RemoteMediaIdentityResolver IdentityResolver => _identityResolver;

    public void Unregister()
    {
        RemoteLibraryHooks.IsRemotePath = null;
        RemoteLibraryHooks.IsRemoteItem = null;
        RemoteLibraryHooks.IsRemoteFolder = null;
        RemoteLibraryHooks.IsRemoteCollectionFolder = null;
        RemoteLibraryHooks.ValidateRemoteFolderPath = null;
        RemoteLibraryHooks.GetDirectoryContents = null;
        RemoteLibraryHooks.GetParentPath = null;
        RemoteLibraryHooks.GetChildren = null;
        RemoteLibraryHooks.GetMediaSources = null;
        RemoteLibraryHooks.GetRemoteNfoFile = null;
        RemoteLibraryHooks.MaterializeRemoteSidecar = null;
        RemoteLibraryHooks.GetRemoteImageFiles = null;
        RemoteLibraryHooks.GetRemoteFileNameWithoutExtension = null;
        RemoteLibraryHooks.IsRemoteItemInMixedFolder = null;
        RemoteLibraryHooks.AllowRemoteTranscoding = null;
    }

    public void Register()
    {
        RemoteLibraryHooks.IsRemotePath = IsRemotePath;
        RemoteLibraryHooks.IsRemoteItem = IsRemoteItem;
        RemoteLibraryHooks.IsRemoteFolder = IsRemoteFolder;
        RemoteLibraryHooks.IsRemoteCollectionFolder = IsRemoteCollectionFolder;
        RemoteLibraryHooks.ValidateRemoteFolderPath = ValidateRemoteFolderPath;
        RemoteLibraryHooks.GetDirectoryContents = GetDirectoryContents;
        RemoteLibraryHooks.GetParentPath = GetParentPath;
        RemoteLibraryHooks.GetChildren = GetChildren;
        RemoteLibraryHooks.GetMediaSources = GetMediaSources;
        RemoteLibraryHooks.GetRemoteNfoFile = GetRemoteNfoFile;
        RemoteLibraryHooks.MaterializeRemoteSidecar = MaterializeRemoteSidecar;
        RemoteLibraryHooks.GetRemoteImageFiles = GetRemoteImageFiles;
        RemoteLibraryHooks.GetRemoteFileNameWithoutExtension = GetRemoteFileNameWithoutExtension;
        RemoteLibraryHooks.IsRemoteItemInMixedFolder = IsRemoteItemInMixedFolder;
        RemoteLibraryHooks.AllowRemoteTranscoding = () => RemotePlaybackSettings.IsTranscodingEnabled(_context);
        KiwaFishDiagnostics.Append(_context, "REMOTE LIBRARY: Jellyfin native catalogue hooks registered.");
    }

    private bool IsRemotePath(string path) =>
        _identityResolver.IsRemoteLocator(path);

    private bool IsRemoteItem(BaseItem item) =>
        item is not null && _identityResolver.IsRemoteLocator(item.Path);

    private bool IsRemoteFolder(Folder folder) =>
        folder is not null && _identityResolver.IsRemoteLocator(folder.Path);

    private bool IsRemoteCollectionFolder(CollectionFolder folder)
    {
        var paths = folder.GetLibraryOptions().PathInfos;
        return paths.Length > 0 && paths.Any(path => _identityResolver.IsRemoteLocator(path.Path));
    }

    private bool ValidateRemoteFolderPath(string path)
    {
        if (!_identityResolver.TryParse(path, out var identity))
            return false;

        try
        {
            return _catalog.GetEntry(identity).IsDirectory;
        }
        catch (IOException ex)
        {
            KiwaFishDiagnostics.Append(_context, $"REMOTE LIBRARY path validation failed source={identity.ServerId} error={ex.GetType().Name}");
            return false;
        }
    }

    private IReadOnlyList<FileSystemEntryInfo> GetDirectoryContents(string path, bool includeFiles, bool includeDirectories)
    {
        if (!_identityResolver.TryParse(path, out var identity))
            throw new IOException("Jellyfin solicitó explorar una identidad remota no válida.");

        return _catalog.GetChildren(identity)
            .Where(entry => entry.IsDirectory
                ? includeDirectories && ShouldIncludeDirectory(entry.Name)
                : includeFiles)
            .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            .Select(entry => new FileSystemEntryInfo(
                entry.Name,
                entry.Identity.ToUri(),
                entry.IsDirectory ? FileSystemEntryType.Directory : FileSystemEntryType.File))
            .ToArray();
    }

    private string? GetParentPath(string path)
    {
        if (!_identityResolver.TryParse(path, out var identity))
            throw new IOException("Jellyfin solicitó el padre de una identidad remota no válida.");

        if (identity.RelativePath.Length == 0)
            return string.Empty;

        var separator = identity.RelativePath.LastIndexOf('/');
        var parentPath = separator < 0 ? string.Empty : identity.RelativePath[..separator];
        return new RemoteMediaIdentity(identity.ServerId, parentPath).ToUri();
    }

    private IReadOnlyList<FileSystemMetadata> GetRemoteImageFiles(string mediaPath)
    {
        if (!_identityResolver.TryParse(mediaPath, out var mediaIdentity) || mediaIdentity.RelativePath.Length == 0)
            return [];
        var slash = mediaIdentity.RelativePath.LastIndexOf('/');
        var parentPath = slash < 0 ? string.Empty : mediaIdentity.RelativePath[..slash];
        IReadOnlyList<RemoteMediaEntry> siblings;
        try { siblings = _catalog.GetChildren(new RemoteMediaIdentity(mediaIdentity.ServerId, parentPath)); }
        catch (IOException) { return []; }
        var files = new List<FileSystemMetadata>();
        foreach (var entry in siblings.Where(entry => !entry.IsDirectory && ImageExtensions.Contains(Path.GetExtension(entry.Name))))
        {
            string? cachedPath;
            try { cachedPath = MaterializeRemoteSidecar(entry.Identity.ToUri()); }
            catch (IOException) { continue; }
            if (cachedPath is null)
                continue;
            var cachedFile = new FileInfo(cachedPath);
            var modified = entry.LastModified?.UtcDateTime ?? cachedFile.LastWriteTimeUtc;
            files.Add(new FileSystemMetadata
            {
                Exists = cachedFile.Exists, IsDirectory = false, FullName = cachedPath, Name = entry.Name,
                Extension = Path.GetExtension(entry.Name), Length = cachedFile.Length,
                LastWriteTimeUtc = modified, CreationTimeUtc = cachedFile.CreationTimeUtc
            });
        }
        return files.OrderBy(file => Array.IndexOf(BaseItem.SupportedImageExtensions, file.Extension)).ToArray();
    }

    private string? GetRemoteFileNameWithoutExtension(string mediaPath)
    {
        if (!_identityResolver.TryParse(mediaPath, out var identity) || identity.RelativePath.Length == 0)
            return null;
        var slash = identity.RelativePath.LastIndexOf('/');
        var name = slash < 0 ? identity.RelativePath : identity.RelativePath[(slash + 1)..];
        return Path.GetFileNameWithoutExtension(name);
    }

    private bool IsRemoteItemInMixedFolder(string mediaPath)
    {
        if (!_identityResolver.TryParse(mediaPath, out var identity) || identity.RelativePath.Length == 0)
            return true;
        var slash = identity.RelativePath.LastIndexOf('/');
        var parentPath = slash < 0 ? string.Empty : identity.RelativePath[..slash];
        try
        {
            return _catalog.GetChildren(new RemoteMediaIdentity(identity.ServerId, parentPath))
                .Count(entry => !entry.IsDirectory && VideoExtensions.Contains(Path.GetExtension(entry.Name))) > 1;
        }
        catch (IOException) { return true; }
    }

    /// <summary>Finds a remote NFO sidecar without exposing it as a library item.</summary>
    private FileSystemMetadata? GetRemoteNfoFile(string mediaPath)
    {
        if (!_identityResolver.TryParse(mediaPath, out var mediaIdentity) || mediaIdentity.RelativePath.Length == 0)
            return null;
        var slash = mediaIdentity.RelativePath.LastIndexOf('/');
        var parentPath = slash < 0 ? string.Empty : mediaIdentity.RelativePath[..slash];
        var mediaName = slash < 0 ? mediaIdentity.RelativePath : mediaIdentity.RelativePath[(slash + 1)..];
        var stem = Path.GetFileNameWithoutExtension(mediaName);
        IReadOnlyList<RemoteMediaEntry> siblings;
        try { siblings = _catalog.GetChildren(new RemoteMediaIdentity(mediaIdentity.ServerId, parentPath)); }
        catch (IOException) { return null; }
        var nfo = siblings.FirstOrDefault(entry => !entry.IsDirectory && string.Equals(entry.Name, stem + ".nfo", StringComparison.OrdinalIgnoreCase));
        if (nfo is null && siblings.Count(entry => !entry.IsDirectory && VideoExtensions.Contains(Path.GetExtension(entry.Name))) == 1)
            nfo = siblings.FirstOrDefault(entry => !entry.IsDirectory && string.Equals(entry.Name, "movie.nfo", StringComparison.OrdinalIgnoreCase));
        if (nfo is null) return null;
        return new FileSystemMetadata
        {
            Exists = true, IsDirectory = false, FullName = nfo.Identity.ToUri(), Name = nfo.Name, Extension = ".nfo",
            Length = nfo.Size ?? 0,
            LastWriteTimeUtc = nfo.LastModified?.UtcDateTime ?? DateTime.UnixEpoch,
            CreationTimeUtc = nfo.LastModified?.UtcDateTime ?? DateTime.UnixEpoch
        };
    }

    /// <summary>Materializes only a bounded NFO sidecar so Jellyfin's upstream Kodi parser can read it.</summary>
    private string? MaterializeRemoteSidecar(string remotePath)
    {
        if (!_identityResolver.TryParse(remotePath, out var identity))
            return null;
        var extension = Path.GetExtension(identity.RelativePath);
        var isNfo = string.Equals(extension, ".nfo", StringComparison.OrdinalIgnoreCase);
        var isImage = ImageExtensions.Contains(extension);
        if (!isNfo && !isImage)
            return null;
        var entry = _catalog.GetEntry(identity);
        var maximumBytes = isNfo ? 4L * 1024 * 1024 : 20L * 1024 * 1024;
        if (entry.IsDirectory || (entry.Size.HasValue && entry.Size.Value > maximumBytes))
            throw new IOException($"El sidecar remoto supera el límite permitido de {maximumBytes / (1024 * 1024)} MiB.");
        var cacheRoot = Path.Combine(_context.CacheDir?.AbsolutePath ?? _context.FilesDir!.AbsolutePath, "remote-sidecars");
        var cacheKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity.ToUri() + "|" + entry.Size + "|" + entry.LastModified?.UtcDateTime.Ticks))).ToLowerInvariant();
        var cacheDirectory = Path.Combine(cacheRoot, cacheKey);
        Directory.CreateDirectory(cacheDirectory);
        // Jellyfin's LocalImageProvider matches artwork using Path.GetFileNameWithoutExtension(FullName),
        // so keep the original sidecar basename inside an identity-isolated cache directory.
        var destination = Path.Combine(cacheDirectory, Path.GetFileName(identity.RelativePath));
        if (File.Exists(destination) && entry.LastModified.HasValue) return destination;
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using var input = _catalog.OpenRead(identity);
            using var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            var buffer = new byte[32 * 1024];
            long total = 0;
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                total += read;
                if (total > maximumBytes) throw new IOException($"El sidecar remoto supera el límite permitido de {maximumBytes / (1024 * 1024)} MiB.");
                output.Write(buffer, 0, read);
            }
            output.Flush();
            File.Move(temporary, destination, overwrite: true);
            return destination;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private IReadOnlyList<MediaSourceInfo> GetMediaSources(BaseItem item)
    {
        if (!_identityResolver.TryParse(item.Path, out var identity))
            return [];

        var entry = _catalog.GetEntry(identity);
        if (entry.IsDirectory)
            return [];

        var source = new MediaSourceInfo
        {
            Id = CreateStableId(identity).ToString("N"),
            Name = entry.Name,
            Path = identity.ToUri(),
            Protocol = MediaProtocol.File,
            Type = MediaSourceType.Default,
            Container = Path.GetExtension(entry.Name).TrimStart('.'),
            Size = entry.Size,
            IsRemote = true,
            SupportsDirectPlay = true,
            SupportsDirectStream = true,
            SupportsTranscoding = false,
            SupportsProbing = true
        };

        KiwaFishDiagnostics.Append(
            _context,
            $"REMOTE LIBRARY source prepared id={source.Id} protocol={source.Protocol} size={source.Size?.ToString() ?? "unknown"}");
        return [source];
    }

    private IEnumerable<BaseItem> GetChildren(Folder folder)
    {
        if (folder is CollectionFolder collectionFolder && IsRemoteCollectionFolder(collectionFolder))
        {
            var configuredPaths = collectionFolder.GetLibraryOptions().PathInfos;
            var unresolvedPaths = configuredPaths
                .Where(pathInfo => !_identityResolver.TryParse(pathInfo.Path, out _))
                .ToArray();
            if (unresolvedPaths.Length > 0)
            {
                if (unresolvedPaths.Any(pathInfo => _identityResolver.IsLegacySafLocator(pathInfo.Path)))
                {
                    KiwaFishDiagnostics.Append(_context, "REMOTE LIBRARY ERROR: a saved KiwaSync SAF root could not be mapped; reselect the source from the KiwaSync picker.");
                    throw new IOException("A saved KiwaSync source could not be migrated. Reselect that source from the KiwaSync picker.");
                }

                KiwaFishDiagnostics.Append(_context, "REMOTE LIBRARY ERROR: a collection contains both local and remote roots; preserving cached items.");
                throw new IOException("Remote and local media paths cannot be mixed in one Jellyfin library.");
            }

            var combined = new List<BaseItem>();
            foreach (var rootIdentity in GetTopLevelRemoteRoots(collectionFolder))
            {
                try
                {
                    var rootEntries = _catalog.GetChildren(rootIdentity);
                    foreach (var entry in rootEntries)
                    {
                        if (!ShouldIncludeEntry(collectionFolder, entry))
                            continue;
                        var item = CreateItem(entry);
                        if (item is not null)
                            combined.Add(item);
                    }

                    KiwaFishDiagnostics.Append(
                        _context,
                        $"REMOTE LIBRARY collection enumerate source={rootIdentity.ServerId} entries={rootEntries.Count}");
                }
                catch (FileNotFoundException ex)
                {
                    KiwaFishDiagnostics.Append(_context, $"REMOTE LIBRARY root removed source={rootIdentity.ServerId} error={ex.GetType().Name}");
                }
                catch (IOException ex)
                {
                    // Keep the last persisted children for this source only. A single
                    // offline KiwaSync server must not block healthy roots or delete its items.
                    var cached = collectionFolder.Children
                        .Where(item =>
                        {
                            if (_identityResolver.TryParse(item.Path, out var itemIdentity))
                                return itemIdentity.ServerId == rootIdentity.ServerId &&
                                    IsDirectChildOfRoot(rootIdentity.RelativePath, itemIdentity.RelativePath);

                            // If the old SAF registry is missing, its source association
                            // cannot be recovered. Preserve those legacy entries until a
                            // successful online scan can replace them safely.
                            return _identityResolver.IsLegacySafLocator(item.Path);
                        })
                        .ToArray();
                    combined.AddRange(cached);
                    KiwaFishDiagnostics.Append(
                        _context,
                        $"REMOTE LIBRARY source unavailable source={rootIdentity.ServerId} cachedItemsPreserved={cached.Length} error={ex.GetType().Name}");
                }
            }

            return combined.GroupBy(item => item.Id).Select(group => group.First()).ToArray();
        }

        if (!_identityResolver.TryParse(folder.Path, out var identity))
            throw new IOException("Jellyfin solicitó enumerar una identidad remota no válida.");

        IReadOnlyList<RemoteMediaEntry> remoteEntries;
        try
        {
            remoteEntries = _catalog.GetChildren(identity);
        }
        catch (FileNotFoundException ex)
        {
            KiwaFishDiagnostics.Append(_context, $"REMOTE LIBRARY directory removed source={identity.ServerId} path='{identity.RelativePath}'");
            return [];
        }
        catch (IOException ex)
        {
            KiwaFishDiagnostics.Append(_context, $"REMOTE LIBRARY directory unavailable source={identity.ServerId} path='{identity.RelativePath}' cachedChildrenPreserved={folder.Children.Count} error={ex.GetType().Name}");
            return folder.Children.ToArray();
        }

        var entries = remoteEntries.Where(entry => ShouldIncludeEntry(folder, entry)).ToArray();
        var videoEntries = entries.Where(entry => !entry.IsDirectory && VideoExtensions.Contains(Path.GetExtension(entry.Name))).ToArray();
        var singleVideoFolderName = videoEntries.Length == 1 ? folder.Name : null;
        var children = new List<BaseItem>(entries.Length);
        foreach (var entry in entries)
        {
            var displayName = singleVideoFolderName is not null &&
                !entry.IsDirectory && VideoExtensions.Contains(Path.GetExtension(entry.Name))
                    ? singleVideoFolderName
                    : null;
            var item = CreateItem(entry, displayName);
            if (item is not null)
                children.Add(item);
        }

        KiwaFishDiagnostics.Append(
            _context,
            $"REMOTE LIBRARY enumerate source={identity.ServerId} path='{identity.RelativePath}' entries={entries.Length} jellyfinItems={children.Count}");

        return children;
    }

    private IReadOnlyList<RemoteMediaIdentity> GetTopLevelRemoteRoots(CollectionFolder folder)
    {
        var options = folder.GetLibraryOptions();
        var roots = new List<RemoteMediaIdentity>(options.PathInfos.Length);
        var migrated = false;

        foreach (var pathInfo in options.PathInfos)
        {
            if (RemoteMediaIdentity.TryParse(pathInfo.Path, out var identity))
            {
                roots.Add(identity);
                continue;
            }

            if (!_identityResolver.TryParse(pathInfo.Path, out identity))
                throw new IOException("The remote library contains an invalid or local root.");

            pathInfo.Path = identity.ToUri();
            roots.Add(identity);
            migrated = true;
        }

        if (migrated)
            CollectionFolder.SaveLibraryOptions(folder.Path, options);

        var distinctRoots = roots.Distinct().ToArray();
        return distinctRoots
            .Where(root => !distinctRoots.Any(other =>
                other.ServerId == root.ServerId &&
                other.RelativePath.Length < root.RelativePath.Length &&
                (other.RelativePath.Length == 0 ||
                 root.RelativePath.StartsWith(other.RelativePath + "/", StringComparison.Ordinal))))
            .ToArray();
    }

    private static bool IsDirectChildOfRoot(string rootPath, string childPath)
    {
        var prefix = rootPath.Length == 0 ? string.Empty : rootPath + "/";
        if (!childPath.StartsWith(prefix, StringComparison.Ordinal))
            return false;

        var childName = childPath[prefix.Length..];
        return childName.Length > 0 && !childName.Contains('/');
    }

    private static bool ShouldIncludeDirectory(string name) =>
        !name.StartsWith(".", StringComparison.Ordinal) &&
        !IgnoredDirectoryNames.Contains(name);

    private static bool ShouldIncludeEntry(Folder folder, RemoteMediaEntry entry)
    {
        if (entry.IsDirectory)
            return ShouldIncludeDirectory(entry.Name);

        var collectionType = BaseItem.LibraryManager.GetContentType(folder).ToString();
        var extension = Path.GetExtension(entry.Name);
        if (string.Equals(collectionType, "movies", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(collectionType, "homevideos", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(collectionType, "musicvideos", StringComparison.OrdinalIgnoreCase))
            return VideoExtensions.Contains(extension);

        if (string.Equals(collectionType, "music", StringComparison.OrdinalIgnoreCase))
            return AudioExtensions.Contains(extension);

        return VideoExtensions.Contains(extension) || AudioExtensions.Contains(extension);
    }

    private static BaseItem? CreateItem(RemoteMediaEntry entry, string? movieDisplayName = null)
    {
        BaseItem item;
        var extension = Path.GetExtension(entry.Name);

        if (entry.IsDirectory)
        {
            item = new Folder();
        }
        else if (VideoExtensions.Contains(extension))
        {
            item = new Movie();
        }
        else if (AudioExtensions.Contains(extension))
        {
            item = new Audio();
        }
        else
        {
            return null;
        }

        var modified = entry.LastModified?.UtcDateTime ?? DateTime.UnixEpoch;
        item.Id = CreateStableId(entry.Identity);
        item.Name = entry.IsDirectory
            ? entry.Name
            : movieDisplayName ?? Path.GetFileNameWithoutExtension(entry.Name);
        item.Path = entry.Identity.ToUri();
        item.DateCreated = modified;
        item.DateModified = modified;
        if (!entry.IsDirectory && entry.Size.HasValue)
            item.Size = entry.Size.Value;
        if (item is Movie movie)
        {
            // Opaque kiwafish:// locators cannot be parsed by MovieResolver. Reuse Jellyfin's
            // own naming parser here so TMDb receives a clean title and the extracted year.
            movie.IsInMixedFolder = movieDisplayName is null;
            movie.VideoType = string.Equals(extension, ".iso", StringComparison.OrdinalIgnoreCase)
                ? VideoType.Iso
                : VideoType.VideoFile;
            ApplyMovieLookupIdentity(movie, entry.Identity, entry.Name);
        }
        return item;
    }

    private static void ApplyMovieLookupIdentity(Movie movie, RemoteMediaIdentity identity, string mediaFileName)
    {
        // Match Jellyfin MovieResolver's exact scope: the movie's display folder/name,
        // then the media filename as fallback, and IMDb anywhere in the full media path.
        var tmdbId = ExtractPathAttribute(movie.Name, "tmdbid")
            ?? ExtractPathAttribute(mediaFileName, "tmdbid");
        var tvdbId = ExtractPathAttribute(movie.Name, "tvdbid")
            ?? ExtractPathAttribute(mediaFileName, "tvdbid");
        var imdbId = ExtractPathAttribute(identity.RelativePath, "imdbid");

        var parsed = BaseItem.LibraryManager.ParseName(movie.Name);
        if (!string.IsNullOrWhiteSpace(parsed.Name))
            movie.Name = parsed.Name;
        movie.ProductionYear ??= parsed.Year;

        movie.TrySetProviderId(MetadataProvider.Tmdb, tmdbId);
        movie.TrySetProviderId(MetadataProvider.Tvdb, tvdbId);
        movie.TrySetProviderId(MetadataProvider.Imdb, imdbId);
    }

    private static string? ExtractPathAttribute(string value, string attribute)
    {
        var marker = attribute + "-";
        var start = value.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (start < 0)
            return null;

        start += marker.Length;
        var end = start;
        while (end < value.Length &&
            !char.IsWhiteSpace(value[end]) &&
            value[end] is not (']' or ')' or '/' or ';'))
            end++;

        return end > start ? value[start..end] : null;
    }

    private static Guid CreateStableId(RemoteMediaIdentity identity)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(identity.ToUri()));
        return new Guid(hash.AsSpan(0, 16));
    }
}
