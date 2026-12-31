using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Android.Content;

namespace KiwaFish.AndroidHost;

/// <summary>
/// Resolves canonical KiwaFish identities and the two historical library locator
/// formats. SAF is not used for media access; its old registry is read only to
/// recover the KiwaSync server key from already-saved Jellyfin library paths.
/// </summary>
internal sealed class RemoteMediaIdentityResolver
{
    private const string LegacySafRootPrefix = "kiwafish-saf";
    private const string KiwaSyncDocumentsAuthority = "com.aistudio.kiwasync.kwrcln.documents";

    private readonly Context _context;
    private readonly object _sync = new();
    private IReadOnlyDictionary<string, RemoteMediaIdentity> _legacySafRoots =
        new Dictionary<string, RemoteMediaIdentity>(StringComparer.OrdinalIgnoreCase);
    private bool _legacySafRootsLoaded;

    public RemoteMediaIdentityResolver(Context context) =>
        _context = context.ApplicationContext ?? context;

    public bool TryParse(string? path, out RemoteMediaIdentity identity)
    {
        if (RemoteMediaIdentity.TryParseAny(path, out identity))
            return true;

        return TryParseLegacySafPath(path, out identity);
    }

    public bool IsRemoteLocator(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        if (path.StartsWith("kiwafish://remote/", StringComparison.Ordinal))
            return RemoteMediaIdentity.TryParse(path, out _);

        if (path.StartsWith("/kiwafish-remote/", StringComparison.Ordinal) ||
            path.StartsWith("kiwafish-remote/", StringComparison.Ordinal))
            return RemoteMediaIdentity.TryParseLegacyVirtualPath(path, out _);

        return IsLegacySafLocator(path);
    }

    public bool IsLegacySafLocator(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        var normalized = path.Replace('\\', '/').Trim('/');
        var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments.Length >= 2 &&
            string.Equals(segments[0], LegacySafRootPrefix, StringComparison.Ordinal);
    }

    private bool TryParseLegacySafPath(string? path, out RemoteMediaIdentity identity)
    {
        identity = default;
        if (string.IsNullOrWhiteSpace(path))
            return false;

        var normalized = path.Replace('\\', '/');
        while (normalized.Contains("//", StringComparison.Ordinal))
            normalized = normalized.Replace("//", "/", StringComparison.Ordinal);
        normalized = normalized.Trim('/');

        var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < 2 ||
            !string.Equals(segments[0], LegacySafRootPrefix, StringComparison.Ordinal))
            return false;

        var roots = GetLegacySafRoots();
        if (!roots.TryGetValue(segments[1], out var rootIdentity))
            return false;

        try
        {
            var suffix = segments.Length > 2 ? string.Join("/", segments.Skip(2)) : string.Empty;
            var relativePath = rootIdentity.RelativePath.Length == 0
                ? suffix
                : suffix.Length == 0
                    ? rootIdentity.RelativePath
                    : rootIdentity.RelativePath + "/" + suffix;
            identity = new RemoteMediaIdentity(rootIdentity.ServerId, relativePath);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private IReadOnlyDictionary<string, RemoteMediaIdentity> GetLegacySafRoots()
    {
        lock (_sync)
        {
            if (_legacySafRootsLoaded)
                return _legacySafRoots;

            _legacySafRootsLoaded = true;
            var roots = new Dictionary<string, RemoteMediaIdentity>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var filePath = Path.Combine(_context.FilesDir!.AbsolutePath, "jellyfin", "saf-roots.json");
                if (!File.Exists(filePath))
                    return _legacySafRoots = roots;

                using var document = JsonDocument.Parse(File.ReadAllText(filePath));
                if (document.RootElement.ValueKind != JsonValueKind.Array)
                    return _legacySafRoots = roots;

                foreach (var entry in document.RootElement.EnumerateArray())
                {
                    var id = GetString(entry, "Id");
                    var treeUriString = GetString(entry, "TreeUri");
                    var authority = GetString(entry, "Authority");
                    if (string.IsNullOrWhiteSpace(id) ||
                        string.IsNullOrWhiteSpace(treeUriString) ||
                        !string.Equals(authority, KiwaSyncDocumentsAuthority, StringComparison.Ordinal))
                        continue;

                    if (!string.Equals(ComputeLegacyRootId(treeUriString), id, StringComparison.OrdinalIgnoreCase))
                        continue;

                    var treeUri = Android.Net.Uri.Parse(treeUriString);
                    if (treeUri is null ||
                        !string.Equals(treeUri.Authority, KiwaSyncDocumentsAuthority, StringComparison.Ordinal))
                        continue;

                    // Parse the persisted URI string only. Do not invoke the Android
                    // DocumentsProvider/SAF APIs or reopen a persisted document grant.
                    var pathSegments = treeUri.PathSegments;
                    var treeSegmentIndex = pathSegments.IndexOf("tree");
                    if (treeSegmentIndex < 0 || treeSegmentIndex + 1 >= pathSegments.Count)
                        continue;

                    var documentId = pathSegments[treeSegmentIndex + 1];
                    if (!TryParseKiwaSyncDocumentId(documentId, out var remoteIdentity))
                        continue;

                    roots[id] = remoteIdentity;
                }
            }
            catch (Exception)
            {
                // Migration is best-effort. A malformed old registry must not prevent
                // Jellyfin from starting or affect canonical remote identities.
            }

            _legacySafRoots = roots;
            return _legacySafRoots;
        }
    }

    private static bool TryParseKiwaSyncDocumentId(string documentId, out RemoteMediaIdentity identity)
    {
        identity = default;
        var parts = documentId.Split(':');
        if (parts.Length == 2 && string.Equals(parts[0], "r", StringComparison.Ordinal))
        {
            try
            {
                identity = new RemoteMediaIdentity(parts[1], string.Empty);
                return true;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        if (parts.Length != 3 || !string.Equals(parts[0], "p", StringComparison.Ordinal) || parts[2].Length == 0)
            return false;

        try
        {
            var encoded = parts[2].Replace('-', '+').Replace('_', '/');
            encoded += new string('=', (4 - encoded.Length % 4) % 4);
            var relativePath = new UTF8Encoding(false, true).GetString(Convert.FromBase64String(encoded));
            identity = new RemoteMediaIdentity(parts[1], relativePath);
            return true;
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            return false;
        }
    }

    private static string ComputeLegacyRootId(string treeUriString)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(treeUriString));
        return Convert.ToHexString(hash.AsSpan(0, 8)).ToLowerInvariant();
    }

    private static string GetString(JsonElement element, string propertyName)
    {
        if (element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String)
            return value.GetString() ?? string.Empty;

        return string.Empty;
    }
}
