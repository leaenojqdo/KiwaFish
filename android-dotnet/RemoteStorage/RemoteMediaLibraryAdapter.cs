using System.Security.Cryptography;
using System.Text;
using Android.Content;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;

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

    private readonly RemoteServerCatalog _catalog;
    private readonly Context _context;

    public RemoteMediaLibraryAdapter(Context context, RemoteServerCatalog catalog)
    {
        _context = context.ApplicationContext ?? context;
        _catalog = catalog;
    }

    public void Register()
    {
        RemoteLibraryHooks.IsRemotePath = IsRemotePath;
        RemoteLibraryHooks.IsRemoteItem = IsRemoteItem;
        RemoteLibraryHooks.IsRemoteFolder = IsRemoteFolder;
        RemoteLibraryHooks.ValidateRemoteFolderPath = ValidateRemoteFolderPath;
        RemoteLibraryHooks.GetChildren = GetChildren;
        KiwaFishDiagnostics.Append(_context, "REMOTE LIBRARY: Jellyfin native catalogue hooks registered.");
    }

    private static bool IsRemotePath(string path) =>
        RemoteMediaIdentity.TryParse(path, out _);

    private static bool IsRemoteItem(BaseItem item) =>
        item is not null && RemoteMediaIdentity.TryParse(item.Path, out _);

    private static bool IsRemoteFolder(Folder folder) =>
        folder is not null && RemoteMediaIdentity.TryParse(folder.Path, out _);

    private bool ValidateRemoteFolderPath(string path)
    {
        if (!RemoteMediaIdentity.TryParse(path, out var identity))
            return false;

        return _catalog.GetEntry(identity).IsDirectory;
    }

    private IEnumerable<BaseItem> GetChildren(Folder folder)
    {
        if (!RemoteMediaIdentity.TryParse(folder.Path, out var identity))
            throw new IOException("Jellyfin solicitó enumerar una identidad remota no válida.");

        var entries = _catalog.GetChildren(identity);
        var children = new List<BaseItem>(entries.Count);
        foreach (var entry in entries)
        {
            var item = CreateItem(entry);
            if (item is not null)
                children.Add(item);
        }

        KiwaFishDiagnostics.Append(
            _context,
            $"REMOTE LIBRARY enumerate source={identity.ServerId} path='{identity.RelativePath}' entries={entries.Count} jellyfinItems={children.Count}");

        return children;
    }

    private static BaseItem? CreateItem(RemoteMediaEntry entry)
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

        var modified = entry.LastModified?.UtcDateTime ?? DateTime.UtcNow;
        item.Id = CreateStableId(entry.Identity);
        item.Name = entry.IsDirectory ? entry.Name : Path.GetFileNameWithoutExtension(entry.Name);
        item.Path = entry.Identity.ToUri();
        item.DateCreated = modified;
        item.DateModified = modified;
        return item;
    }

    private static Guid CreateStableId(RemoteMediaIdentity identity)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(identity.ToUri()));
        return new Guid(hash.AsSpan(0, 16));
    }
}
