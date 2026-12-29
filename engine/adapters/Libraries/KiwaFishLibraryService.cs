using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using Emby.Naming.Common;
using Emby.Naming.Video;
using Jellyfin.Database.Implementations.Entities;
using KiwaFish.Android.Adapters.Persistence;
using KiwaFish.Android.Adapters.Storage;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.IO;
using Microsoft.EntityFrameworkCore;

namespace KiwaFish.Android.Adapters.Libraries;

public sealed record KiwaFishLibraryDefinition(
    Guid Id,
    string Name,
    string CollectionType,
    string PathOrUri,
    bool IsSafUri,
    DateTime DateCreatedUtc);

public sealed record KiwaFishScanReport(
    Guid LibraryId,
    string LibraryName,
    int Added,
    int Updated,
    int Unchanged,
    int Removed,
    int MetadataFromNfo,
    int ArtworkCached,
    bool AccessRevoked,
    string? Warning);

public sealed record KiwaFishLibraryItemSummary(
    Guid Id,
    Guid? LibraryId,
    string Name,
    string Type,
    string? Path,
    int? ProductionYear,
    string? Overview,
    string? Genres,
    float? CommunityRating,
    string? ExternalId,
    bool HasCachedPoster,
    bool IsVirtualMissing);

/// <summary>
/// Persistent Jellyfin library, incremental scanner, NFO metadata reader, and
/// local artwork cache backed directly by upstream <c>JellyfinDbContext.BaseItems</c>,
/// <see cref="DirectoryService"/>, and <c>Emby.Naming</c>.
/// Supports both POSIX paths and Android SAF <c>content://</c> trees.
/// </summary>
public sealed class KiwaFishLibraryService
{
    private const string CollectionFolderType = "MediaBrowser.Controller.Entities.CollectionFolder";
    private const string MovieItemType = "MediaBrowser.Controller.Entities.Movies.Movie";
    private const string EpisodeItemType = "MediaBrowser.Controller.Entities.TV.Episode";
    private const string AudioItemType = "MediaBrowser.Controller.Entities.Audio.Audio";

    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".m4v", ".mov", ".avi", ".webm", ".ts", ".m2ts", ".mts", ".wmv", ".mpg", ".mpeg", ".vob", ".ogv", ".3gp", ".flv", ".f4v", ".asf", ".divx",
    };

    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".flac", ".m4a", ".aac", ".ogg", ".opus", ".wav",
    };

    private static readonly string[] PosterCandidates = ["poster.jpg", "poster.png", "folder.jpg", "folder.png", "cover.jpg", "cover.png"];
    private static readonly string[] BackdropCandidates = ["fanart.jpg", "fanart.png", "backdrop.jpg", "backdrop.png"];

    private readonly KiwaFishSqliteStorage _storage;
    private readonly KiwaFishFileSystemAdapter _fileSystem;
    private readonly NamingOptions _namingOptions = new();
    private readonly string _metadataRoot;

    public KiwaFishLibraryService(
        KiwaFishSqliteStorage storage,
        KiwaFishFileSystemAdapter fileSystem,
        DirectoryService directoryService)
    {
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _ = directoryService ?? throw new ArgumentNullException(nameof(directoryService));
        _metadataRoot = Path.Combine(_storage.ApplicationPaths.DataPath, "metadata", "library");
        Directory.CreateDirectory(_metadataRoot);
    }

    public async Task<KiwaFishLibraryDefinition> CreateLibraryAsync(
        string name,
        string collectionType,
        string pathOrUri,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(collectionType);
        ArgumentException.ThrowIfNullOrWhiteSpace(pathOrUri);

        var id = CreateDeterministicGuid($"library:{collectionType.ToLowerInvariant()}:{pathOrUri}");
        var now = DateTime.UtcNow;

        await using var db = _storage.CreateDbContext();
        var existing = await db.BaseItems.FirstOrDefaultAsync(b => b.Id == id, cancellationToken).ConfigureAwait(false);
        if (existing is null)
        {
            existing = new BaseItemEntity
            {
                Id = id,
                Type = CollectionFolderType,
                Name = name.Trim(),
                CleanName = name.Trim().ToLowerInvariant(),
                SortName = name.Trim().ToLowerInvariant(),
                MediaType = collectionType.Trim().ToLowerInvariant(),
                Path = pathOrUri,
                IsFolder = true,
                DateCreated = now,
                DateModified = now,
            };
            db.BaseItems.Add(existing);
        }
        else
        {
            existing.Name = name.Trim();
            existing.MediaType = collectionType.Trim().ToLowerInvariant();
            existing.Path = pathOrUri;
            existing.DateModified = now;
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return new KiwaFishLibraryDefinition(
            Id: existing.Id,
            Name: existing.Name ?? name,
            CollectionType: existing.MediaType ?? collectionType,
            PathOrUri: existing.Path ?? pathOrUri,
            IsSafUri: KiwaFishFileSystemAdapter.IsContentUri(pathOrUri),
            DateCreatedUtc: existing.DateCreated ?? now);
    }

    public async Task<IReadOnlyList<KiwaFishLibraryDefinition>> ListLibrariesAsync(CancellationToken cancellationToken = default)
    {
        await using var db = _storage.CreateDbContext();
        var folders = await db.BaseItems
            .AsNoTracking()
            .Where(b => b.Type == CollectionFolderType && b.IsFolder)
            .OrderBy(b => b.SortName)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return folders
            .Select(f => new KiwaFishLibraryDefinition(
                Id: f.Id,
                Name: f.Name ?? string.Empty,
                CollectionType: f.MediaType ?? "mixed",
                PathOrUri: f.Path ?? string.Empty,
                IsSafUri: f.Path is not null && KiwaFishFileSystemAdapter.IsContentUri(f.Path),
                DateCreatedUtc: f.DateCreated ?? DateTime.UtcNow))
            .ToList();
    }

    public async Task<KiwaFishScanReport> ScanLibraryAsync(Guid libraryId, CancellationToken cancellationToken = default)
    {
        await using var db = _storage.CreateDbContext();
        var lib = await db.BaseItems.FirstOrDefaultAsync(b => b.Id == libraryId && b.Type == CollectionFolderType, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"Library not found: {libraryId}");

        // Use a fresh upstream DirectoryService per scan so added, modified, deleted, or
        // newly-revoked SAF entries are never masked by a previous scan's directory cache.
        var scanDirectoryService = new DirectoryService(_fileSystem);

        var rootPath = lib.Path ?? string.Empty;
        IReadOnlyList<FileSystemMetadata> entries;
        try
        {
            entries = scanDirectoryService.GetFileSystemEntries(rootPath);
        }
        catch (UnauthorizedAccessException ex)
        {
            return new KiwaFishScanReport(lib.Id, lib.Name ?? string.Empty, 0, 0, 0, 0, 0, 0, AccessRevoked: true, Warning: ex.Message);
        }
        catch (DirectoryNotFoundException ex)
        {
            return new KiwaFishScanReport(lib.Id, lib.Name ?? string.Empty, 0, 0, 0, 0, 0, 0, AccessRevoked: false, Warning: ex.Message);
        }

        // Walk all nested directories, not only the first child level. A fresh
        // DirectoryService keeps each scan independent from stale directory entries.
        var fileMap = new Dictionary<string, FileSystemMetadata>(StringComparer.OrdinalIgnoreCase);
        var discoveredMedia = new List<FileSystemMetadata>();
        var pendingDirectories = new Queue<FileSystemMetadata>();
        var visitedDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var emptyDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var inaccessibleDirectories = 0;

        void AddFile(FileSystemMetadata file)
        {
            fileMap[file.FullName] = file;
            if (IsSupportedMediaFile(file.Name))
                discoveredMedia.Add(file);
        }

        foreach (var entry in entries)
        {
            if (entry.IsDirectory)
            {
                if (!ShouldSkipDirectory(entry.Name))
                    pendingDirectories.Enqueue(entry);
            }
            else
            {
                AddFile(entry);
            }
        }

        while (pendingDirectories.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = pendingDirectories.Dequeue();
            if (!visitedDirectories.Add(directory.FullName))
                continue;

            try
            {
                var childCount = 0;
                foreach (var child in scanDirectoryService.GetFileSystemEntries(directory.FullName))
                {
                    childCount++;
                    if (child.IsDirectory)
                    {
                        if (!ShouldSkipDirectory(child.Name) && !visitedDirectories.Contains(child.FullName))
                            pendingDirectories.Enqueue(child);
                    }
                    else
                    {
                        AddFile(child);
                    }
                }

                if (childCount == 0)
                    emptyDirectories.Add(directory.FullName);
            }
            catch (UnauthorizedAccessException)
            {
                inaccessibleDirectories++;
            }
            catch (DirectoryNotFoundException)
            {
                inaccessibleDirectories++;
            }
            catch (IOException)
            {
                inaccessibleDirectories++;
            }
        }



        var existingItems = await db.BaseItems
            .Where(b => b.ParentId == lib.Id && !b.IsFolder)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        // Never interpret an empty or partially inaccessible SAF traversal as
        // mass deletion. Keep the last known catalogue until a complete scan
        // discovers at least one supported media file.
        var previouslyPopulatedDirectoryIsNowEmpty = emptyDirectories.Any(directory =>
            existingItems.Any(item => IsSameOrChildPath(directory, item.Path)));
        var preserveExistingItems = inaccessibleDirectories > 0 ||
            (discoveredMedia.Count == 0 && existingItems.Count > 0) ||
            previouslyPopulatedDirectoryIsNowEmpty;

        var warnings = new List<string>();
        if (inaccessibleDirectories > 0)
            warnings.Add($"No se pudieron enumerar {inaccessibleDirectories} directorios; el resto de la biblioteca sí se procesó.");
        if (discoveredMedia.Count == 0 && existingItems.Count > 0)
            warnings.Add("El escaneo no encontró archivos multimedia; se conservaron los elementos anteriores para evitar un borrado por una enumeración SAF vacía.");
        if (previouslyPopulatedDirectoryIsNowEmpty)
            warnings.Add("Uno o más directorios que antes contenían elementos aparecieron vacíos; se conservaron los elementos anteriores para evitar un borrado por una consulta SAF incompleta.");
        var scanWarning = warnings.Count == 0 ? null : string.Join(" ", warnings);

        var existingByPath = existingItems
            .Where(i => i.Path is not null)
            .ToDictionary(i => i.Path!, StringComparer.OrdinalIgnoreCase);

        var seenIds = new HashSet<Guid>();
        int added = 0, updated = 0, unchanged = 0, nfoCount = 0, artworkCount = 0;

        foreach (var media in discoveredMedia)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var itemId = CreateDeterministicGuid($"item:{lib.Id}:{media.FullName}");
            seenIds.Add(itemId);

            var targetModified = GetLatestMetadataTimestamp(media, fileMap);
            long? currentSize = media.LengthIsKnown ? media.Length : null;
            if (existingByPath.TryGetValue(media.FullName, out var unchangedEntity) &&
                unchangedEntity.Size == currentSize &&
                unchangedEntity.DateModified == targetModified &&
                !unchangedEntity.IsVirtualItem)
            {
                unchanged++;
                continue;
            }

            var ext = Path.GetExtension(media.Name);
            var isAudio = AudioExtensions.Contains(ext);
            var namingPath = KiwaFishFileSystemAdapter.IsContentUri(media.FullName) ? media.Name : media.FullName;
            var resolvedVideo = isAudio ? null : VideoResolver.Resolve(namingPath, false, _namingOptions);
            var defaultTitle = resolvedVideo?.Name ?? Path.GetFileNameWithoutExtension(media.Name);
            var defaultYear = resolvedVideo?.Year;

            var nfoMeta = TryReadSidecarNfo(media.FullName, fileMap);
            if (nfoMeta is not null)
            {
                nfoCount++;
            }

            var cachedPoster = TryCacheArtwork(itemId, media.FullName, fileMap, PosterCandidates, "poster");
            var cachedBackdrop = TryCacheArtwork(itemId, media.FullName, fileMap, BackdropCandidates, "backdrop");
            if (cachedPoster is not null || cachedBackdrop is not null)
            {
                artworkCount++;
            }

            var targetName = nfoMeta?.Title ?? defaultTitle;
            var targetYear = nfoMeta?.Year ?? defaultYear;
            var targetOverview = nfoMeta?.Overview;
            var targetGenres = nfoMeta?.Genres;
            var targetRating = nfoMeta?.Rating;
            var targetExternalId = nfoMeta?.ExternalId;
            long? targetSize = currentSize;
            targetModified = targetModified == default ? DateTime.UnixEpoch : targetModified;

            if (!existingByPath.TryGetValue(media.FullName, out var entity))
            {
                entity = new BaseItemEntity
                {
                    Id = itemId,
                    ParentId = lib.Id,
                    TopParentId = lib.Id,
                    Type = isAudio ? AudioItemType : (lib.MediaType == "tvshows" ? EpisodeItemType : MovieItemType),
                    IsMovie = !isAudio && lib.MediaType != "tvshows",
                    IsSeries = false,
                    IsFolder = false,
                    MediaType = isAudio ? "Audio" : "Video",
                    Path = media.FullName,
                    Name = targetName,
                    CleanName = targetName.ToLowerInvariant(),
                    SortName = targetName.ToLowerInvariant(),
                    ProductionYear = targetYear,
                    Overview = targetOverview,
                    Genres = targetGenres,
                    CommunityRating = targetRating,
                    ExternalId = targetExternalId,
                    PremiereDate = nfoMeta?.PremiereDate,
                    Tags = nfoMeta?.Tags,
                    Size = targetSize,
                    DateCreated = DateTime.UtcNow,
                    DateModified = targetModified,
                    DateLastRefreshed = DateTime.UtcNow,
                };
                db.BaseItems.Add(entity);
                added++;
            }
            else
            {
                var changed =
                    entity.Size != targetSize ||
                    !string.Equals(entity.Name, targetName, StringComparison.Ordinal) ||
                    entity.ProductionYear != targetYear ||
                    !string.Equals(entity.Overview, targetOverview, StringComparison.Ordinal) ||
                    !string.Equals(entity.Genres, targetGenres, StringComparison.Ordinal) ||
                    !string.Equals(entity.ExternalId, targetExternalId, StringComparison.Ordinal) ||
                    entity.IsVirtualItem;

                if (changed)
                {
                    entity.Name = targetName;
                    entity.CleanName = targetName.ToLowerInvariant();
                    entity.SortName = targetName.ToLowerInvariant();
                    entity.ProductionYear = targetYear;
                    entity.Overview = targetOverview;
                    entity.Genres = targetGenres;
                    entity.CommunityRating = targetRating;
                    entity.ExternalId = targetExternalId;
                    entity.PremiereDate = nfoMeta?.PremiereDate;
                    entity.Tags = nfoMeta?.Tags;
                    entity.Size = targetSize;
                    entity.DateModified = targetModified;
                    entity.DateLastRefreshed = DateTime.UtcNow;
                    entity.IsVirtualItem = false;
                    updated++;
                }
                else
                {
                    unchanged++;
                }
            }
        }

        // Remove items whose backing file is no longer present in the library root.
        var removed = 0;
        if (!preserveExistingItems)
        {
            foreach (var stale in existingItems.Where(i => !seenIds.Contains(i.Id)))
            {
                db.BaseItems.Remove(stale);
                removed++;
            }
        }

        lib.DateLastRefreshed = DateTime.UtcNow;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return new KiwaFishScanReport(lib.Id, lib.Name ?? string.Empty, added, updated, unchanged, removed, nfoCount, artworkCount, false, scanWarning);
    }

    public async Task<IReadOnlyList<KiwaFishLibraryItemSummary>> ListItemsAsync(Guid? libraryId = null, CancellationToken cancellationToken = default)
    {
        await using var db = _storage.CreateDbContext();
        var query = db.BaseItems.AsNoTracking().Where(b => !b.IsFolder && b.Type != CollectionFolderType);
        if (libraryId.HasValue)
        {
            query = query.Where(b => b.ParentId == libraryId.Value);
        }

        var items = await query.OrderBy(b => b.SortName).ToListAsync(cancellationToken).ConfigureAwait(false);
        return items.Select(i => new KiwaFishLibraryItemSummary(
            Id: i.Id,
            LibraryId: i.ParentId,
            Name: i.Name ?? string.Empty,
            Type: i.Type,
            Path: i.Path,
            ProductionYear: i.ProductionYear,
            Overview: i.Overview,
            Genres: i.Genres,
            CommunityRating: i.CommunityRating,
            ExternalId: i.ExternalId,
            HasCachedPoster: HasCachedArtwork(i.Id, "poster"),
            IsVirtualMissing: i.IsVirtualItem)).ToList();
    }

    public async Task<IReadOnlyList<KiwaFishLibraryItemSummary>> SearchItemsAsync(
        string queryText,
        Guid? libraryId = null,
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queryText);
        var escaped = queryText.Trim().ToLowerInvariant()
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);
        var pattern = $"%{escaped}%";

        await using var db = _storage.CreateDbContext();
        var query = db.BaseItems.AsNoTracking().Where(b => !b.IsFolder && b.Type != CollectionFolderType);
        if (libraryId.HasValue)
            query = query.Where(b => b.ParentId == libraryId.Value);

        query = query.Where(b =>
            EF.Functions.Like(b.CleanName ?? string.Empty, pattern, "\\") ||
            EF.Functions.Like(b.Name ?? string.Empty, pattern, "\\") ||
            EF.Functions.Like(b.ExternalId ?? string.Empty, pattern, "\\"));

        var items = await query
            .OrderBy(b => b.SortName)
            .Take(Math.Clamp(limit, 1, 200))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return items.Select(i => new KiwaFishLibraryItemSummary(
            Id: i.Id,
            LibraryId: i.ParentId,
            Name: i.Name ?? string.Empty,
            Type: i.Type,
            Path: i.Path,
            ProductionYear: i.ProductionYear,
            Overview: i.Overview,
            Genres: i.Genres,
            CommunityRating: i.CommunityRating,
            ExternalId: i.ExternalId,
            HasCachedPoster: HasCachedArtwork(i.Id, "poster"),
            IsVirtualMissing: i.IsVirtualItem)).ToList();
    }

    public string? GetCachedArtworkPath(Guid itemId, string kind = "poster")
    {
        var dir = Path.Combine(_metadataRoot, itemId.ToString("N"));
        if (!Directory.Exists(dir))
        {
            return null;
        }

        return Directory.EnumerateFiles(dir, $"{kind}.*").FirstOrDefault();
    }

    private bool HasCachedArtwork(Guid itemId, string kind) => GetCachedArtworkPath(itemId, kind) is not null;

    private static DateTime GetLatestMetadataTimestamp(
        FileSystemMetadata media,
        IReadOnlyDictionary<string, FileSystemMetadata> fileMap)
    {
        var latest = media.LastWriteTimeUtc;
        var isSaf = KiwaFishFileSystemAdapter.IsContentUri(media.FullName);
        var candidates = new List<string>
        {
            StripExtension(media.FullName) + ".nfo",
            CombineSibling(media.FullName, "movie.nfo", isSaf)!,
            CombineSibling(media.FullName, "tvshow.nfo", isSaf)!
        };
        candidates.AddRange(PosterCandidates.Select(name => CombineSibling(media.FullName, name, isSaf)!));
        candidates.AddRange(BackdropCandidates.Select(name => CombineSibling(media.FullName, name, isSaf)!));

        foreach (var candidate in candidates)
        {
            if (candidate is not null &&
                fileMap.TryGetValue(candidate, out var sidecar) &&
                sidecar.LastWriteTimeUtc > latest)
            {
                latest = sidecar.LastWriteTimeUtc;
            }
        }

        return latest;
    }

    private NfoMetadata? TryReadSidecarNfo(string mediaPathOrUri, IReadOnlyDictionary<string, FileSystemMetadata> fileMap)
    {
        var isSaf = KiwaFishFileSystemAdapter.IsContentUri(mediaPathOrUri);
        var basePath = StripExtension(mediaPathOrUri);
        var candidates = new[] { basePath + ".nfo", CombineSibling(mediaPathOrUri, "movie.nfo", isSaf), CombineSibling(mediaPathOrUri, "tvshow.nfo", isSaf) };

        var match = candidates.FirstOrDefault(c => c is not null && fileMap.ContainsKey(c));
        if (match is null)
        {
            return null;
        }

        try
        {
            using var stream = _fileSystem.OpenReadStream(match);
            var doc = XDocument.Load(stream);
            var root = doc.Root;
            if (root is null)
            {
                return null;
            }

            var title = root.Element("title")?.Value?.Trim();
            var overview = (root.Element("plot") ?? root.Element("outline"))?.Value?.Trim();
            int? year = int.TryParse(root.Element("year")?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var y) ? y : null;
            float? rating = float.TryParse(root.Element("rating")?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var r) ? r : null;
            DateTime? premiered = DateTime.TryParse(root.Element("premiered")?.Value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dt) ? dt.ToUniversalTime() : null;

            var genres = string.Join('|', root.Elements("genre").Select(e => e.Value.Trim()).Where(v => v.Length > 0));
            var tags = string.Join('|', root.Elements("tag").Select(e => e.Value.Trim()).Where(v => v.Length > 0));

            var externalId = root.Elements("uniqueid")
                .Select(e => $"{e.Attribute("type")?.Value}:{e.Value.Trim()}")
                .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))
                ?? root.Element("imdbid")?.Value?.Trim()
                ?? root.Element("tmdbid")?.Value?.Trim();

            return new NfoMetadata(
                string.IsNullOrWhiteSpace(title) ? null : title,
                string.IsNullOrWhiteSpace(overview) ? null : overview,
                year,
                rating,
                premiered,
                string.IsNullOrWhiteSpace(genres) ? null : genres,
                string.IsNullOrWhiteSpace(tags) ? null : tags,
                string.IsNullOrWhiteSpace(externalId) ? null : externalId);
        }
        catch
        {
            // Malformed or temporarily unreachable NFO must not crash library scanning.
            return null;
        }
    }

    private string? TryCacheArtwork(
        Guid itemId,
        string mediaPathOrUri,
        IReadOnlyDictionary<string, FileSystemMetadata> fileMap,
        string[] candidateNames,
        string cacheKind)
    {
        var isSaf = KiwaFishFileSystemAdapter.IsContentUri(mediaPathOrUri);
        var basePath = StripExtension(mediaPathOrUri);

        string? source = null;
        foreach (var name in candidateNames)
        {
            var sibling = CombineSibling(mediaPathOrUri, name, isSaf);
            if (sibling is not null && fileMap.ContainsKey(sibling))
            {
                source = sibling;
                break;
            }

            var prefixed = $"{basePath}-{name}";
            if (fileMap.ContainsKey(prefixed))
            {
                source = prefixed;
                break;
            }
        }

        if (source is null)
        {
            return null;
        }

        try
        {
            var ext = Path.GetExtension(source);
            var targetDir = Path.Combine(_metadataRoot, itemId.ToString("N"));
            Directory.CreateDirectory(targetDir);
            var targetFile = Path.Combine(targetDir, $"{cacheKind}{ext.ToLowerInvariant()}");

            using var input = _fileSystem.OpenReadStream(source);
            using var output = File.Create(targetFile);
            input.CopyTo(output);
            return targetFile;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsSameOrChildPath(string parentPath, string? childPath)
    {
        if (string.IsNullOrWhiteSpace(childPath))
            return false;
        var normalizedParent = parentPath.TrimEnd('/', '\\');
        return string.Equals(normalizedParent, childPath.TrimEnd('/', '\\'), StringComparison.OrdinalIgnoreCase) ||
               childPath.StartsWith(normalizedParent + "/", StringComparison.OrdinalIgnoreCase);
    }

    private static bool ShouldSkipDirectory(string name) =>
        name.Equals("@eaDir", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("#recycle", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith(".Trash", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("lost+found", StringComparison.OrdinalIgnoreCase);

    private static bool IsSupportedMediaFile(string fileName)
    {
        var ext = Path.GetExtension(fileName);
        return VideoExtensions.Contains(ext) || AudioExtensions.Contains(ext);
    }

    private static string StripExtension(string pathOrUri)
    {
        var dot = pathOrUri.LastIndexOf('.');
        var slash = Math.Max(pathOrUri.LastIndexOf('/'), pathOrUri.LastIndexOf('\\'));
        return dot > slash ? pathOrUri[..dot] : pathOrUri;
    }

    private static string? CombineSibling(string pathOrUri, string fileName, bool isSaf)
    {
        if (isSaf)
        {
            var slash = pathOrUri.LastIndexOf('/');
            return slash > "content://".Length ? $"{pathOrUri[..slash]}/{fileName}" : null;
        }

        var dir = Path.GetDirectoryName(pathOrUri);
        return dir is null ? null : Path.Combine(dir, fileName);
    }

    private static Guid CreateDeterministicGuid(string key)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        return new Guid(hash.AsSpan(0, 16));
    }

    private sealed record NfoMetadata(
        string? Title,
        string? Overview,
        int? Year,
        float? Rating,
        DateTime? PremiereDate,
        string? Genres,
        string? Tags,
        string? ExternalId);
}
