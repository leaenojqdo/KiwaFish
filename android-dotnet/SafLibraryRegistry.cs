using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Android.Content;
using Android.Provider;

namespace KiwaFish.AndroidHost;

internal enum SafRootAvailability
{
    Available,
    Disconnected,
    PermissionRevoked
}

internal sealed record SafRootEntry(
    string Id,
    string DisplayName,
    string TreeUri,
    string Authority,
    DateTime AddedAtUtc)
{
    public string VirtualPath => $"{SafLibraryRegistry.VirtualRootPrefix}/{Id}";
}

internal sealed class SafAvailabilityException : IOException
{
    public SafRootAvailability Availability { get; }

    public SafAvailabilityException(SafRootAvailability availability, string message, Exception? inner = null)
        : base(message, inner)
    {
        Availability = availability;
    }
}

/// <summary>
/// Persists Android SAF document tree registrations without storing credentials.
/// </summary>
internal static class SafLibraryRegistry
{
    public const string VirtualRootPrefix = "/kiwafish-saf";

    private static readonly object Sync = new();
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static string? _storagePath;
    private static List<SafRootEntry> _entries = [];

    public static void Initialize(Context context)
    {
        lock (Sync)
        {
            var root = Path.Combine(context.FilesDir!.AbsolutePath, "jellyfin");
            Directory.CreateDirectory(root);
            _storagePath = Path.Combine(root, "saf-roots.json");
            LoadUnsafe();
        }
    }

    public static IReadOnlyList<SafRootEntry> GetAll()
    {
        lock (Sync)
        {
            return _entries.ToList();
        }
    }

    public static SafRootEntry? FindById(string id)
    {
        lock (Sync)
        {
            return _entries.FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase));
        }
    }

    public static SafRootEntry Register(Context context, Android.Net.Uri treeUri, string? displayName = null)
    {
        var uriString = treeUri.ToString() ?? throw new ArgumentException("El URI SAF está vacío.", nameof(treeUri));
        var resolver = context.ContentResolver ?? throw new InvalidOperationException("ContentResolver no está disponible.");
        var hasPersistedReadGrant = resolver.PersistedUriPermissions.Any(permission =>
            string.Equals(permission.Uri?.ToString(), uriString, StringComparison.Ordinal) && permission.IsReadPermission);
        if (!hasPersistedReadGrant)
            throw new UnauthorizedAccessException("Android no confirmó un permiso SAF de lectura persistente para esta carpeta.");

        var authority = treeUri.Authority ?? string.Empty;
        var id = ComputeStableId(uriString);
        var resolvedName = string.IsNullOrWhiteSpace(displayName)
            ? TryQueryTreeDisplayName(context, treeUri) ?? authority
            : displayName.Trim();
        if (string.IsNullOrWhiteSpace(resolvedName))
            resolvedName = id;

        lock (Sync)
        {
            EnsureInitializedUnsafe(context);
            var existingIndex = _entries.FindIndex(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase));
            var entry = new SafRootEntry(id, resolvedName, uriString, authority, DateTime.UtcNow);
            if (existingIndex >= 0)
                _entries[existingIndex] = entry;
            else
                _entries.Add(entry);
            SaveUnsafe();
            KiwaFishDiagnostics.Append(context, $"SAF REGISTERED id={entry.Id} name='{entry.DisplayName}' authority='{entry.Authority}' path='{entry.VirtualPath}'");
            return entry;
        }
    }

    public static bool Remove(Context context, string id)
    {
        lock (Sync)
        {
            EnsureInitializedUnsafe(context);
            var removed = _entries.RemoveAll(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase)) > 0;
            if (removed)
                SaveUnsafe();
            return removed;
        }
    }

    public static bool IsVirtualPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;
        var normalized = NormalizeVirtualPath(path);
        return string.Equals(normalized, VirtualRootPrefix, StringComparison.Ordinal) ||
               normalized.StartsWith(VirtualRootPrefix + "/", StringComparison.Ordinal);
    }

    public static bool TryParseVirtualPath(string? path, out string? rootId, out string[] relativeSegments)
    {
        rootId = null;
        relativeSegments = [];
        if (string.IsNullOrWhiteSpace(path))
            return false;

        var normalized = NormalizeVirtualPath(path);
        if (string.Equals(normalized, VirtualRootPrefix, StringComparison.Ordinal))
            return true;

        var prefixWithSlash = VirtualRootPrefix + "/";
        if (!normalized.StartsWith(prefixWithSlash, StringComparison.Ordinal))
            return false;

        var rest = normalized.Substring(prefixWithSlash.Length);
        var parts = rest.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Any(part => part is "." or ".." || part.IndexOf('\\0') >= 0))
            return false;
        if (parts.Length == 0)
            return true;

        rootId = parts[0];
        relativeSegments = parts.Length > 1 ? parts[1..] : [];
        return true;
    }

    public static string NormalizeVirtualPath(string path)
    {
        var replaced = path.Replace('\\', '/').Trim();
        while (replaced.Contains("//", StringComparison.Ordinal))
            replaced = replaced.Replace("//", "/", StringComparison.Ordinal);
        if (replaced.Length > 1 && replaced.EndsWith('/'))
            replaced = replaced.TrimEnd('/');
        return replaced;
    }

    public static SafRootAvailability CheckAvailability(Context context, SafRootEntry entry)
    {
        var resolver = context.ContentResolver;
        if (resolver is null)
            return SafRootAvailability.Disconnected;

        var treeUri = Android.Net.Uri.Parse(entry.TreeUri);
        if (treeUri is null)
            return SafRootAvailability.PermissionRevoked;

        var hasPersistedRead = resolver.PersistedUriPermissions?
            .Any(p => p.IsReadPermission && string.Equals(p.Uri?.ToString(), entry.TreeUri, StringComparison.Ordinal)) == true;
        if (!hasPersistedRead)
            return SafRootAvailability.PermissionRevoked;

        try
        {
            var docId = DocumentsContract.GetTreeDocumentId(treeUri);
            var docUri = DocumentsContract.BuildDocumentUriUsingTree(treeUri, docId);
            if (docUri is null)
                return SafRootAvailability.Disconnected;

            using var cursor = resolver.Query(
                docUri,
                [DocumentsContract.Document.ColumnDocumentId],
                null,
                null,
                null);
            return cursor is not null && cursor.MoveToFirst()
                ? SafRootAvailability.Available
                : SafRootAvailability.Disconnected;
        }
        catch (Java.Lang.SecurityException)
        {
            return SafRootAvailability.PermissionRevoked;
        }
        catch
        {
            return SafRootAvailability.Disconnected;
        }
    }

    public static string ComputeStableId(string treeUriString)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(treeUriString));
        return Convert.ToHexString(hash.AsSpan(0, 8)).ToLowerInvariant();
    }

    private static string? TryQueryTreeDisplayName(Context context, Android.Net.Uri treeUri)
    {
        try
        {
            var docId = DocumentsContract.GetTreeDocumentId(treeUri);
            var docUri = DocumentsContract.BuildDocumentUriUsingTree(treeUri, docId);
            if (docUri is null) return null;
            using var cursor = context.ContentResolver?.Query(
                docUri,
                [DocumentsContract.Document.ColumnDisplayName],
                null,
                null,
                null);
            if (cursor is not null && cursor.MoveToFirst())
            {
                var name = cursor.GetString(0);
                if (!string.IsNullOrWhiteSpace(name))
                    return name;
            }
        }
        catch { }
        return null;
    }

    private static void EnsureInitializedUnsafe(Context context)
    {
        if (_storagePath is null)
        {
            var root = Path.Combine(context.FilesDir!.AbsolutePath, "jellyfin");
            Directory.CreateDirectory(root);
            _storagePath = Path.Combine(root, "saf-roots.json");
            LoadUnsafe();
        }
    }

    private static void LoadUnsafe()
    {
        if (_storagePath is null || !File.Exists(_storagePath))
        {
            _entries = [];
            return;
        }

        try
        {
            var json = File.ReadAllText(_storagePath);
            _entries = JsonSerializer.Deserialize<List<SafRootEntry>>(json, JsonOptions) ?? [];
        }
        catch
        {
            _entries = [];
        }
    }

    private static void SaveUnsafe()
    {
        if (_storagePath is null) return;
        var temp = _storagePath + ".tmp";
        var json = JsonSerializer.Serialize(_entries, JsonOptions);
        File.WriteAllText(temp, json);
        File.Move(temp, _storagePath, overwrite: true);
    }
}
