using System.Text.Json;
using Android.Content;
using Android.OS;

namespace KiwaFish.AndroidHost;

internal sealed record RemoteServerInfo(
    string Id,
    string Name,
    string Protocol,
    bool IsActive,
    string BaseUrl,
    string? Authorization)
{
    public string VirtualPath => RemoteServerCatalog.BuildVirtualPath(Id, string.Empty);
}

internal sealed record RemoteEntry(
    string Name,
    string RelativePath,
    bool IsDirectory,
    long Length,
    long LastWriteTimeMs,
    string MimeType);

internal sealed record RemoteDocumentInfo(
    string ServerId,
    string VirtualPath,
    string RelativePath,
    string Name,
    string MimeType,
    long Length,
    DateTime LastWriteTimeUtc,
    bool IsDirectory);

/// <summary>
/// Discovers KiwaSync's configured rclone HTTP/WebDAV servers through its private
/// ContentProvider IPC contract. No document URI or storage permission grant is involved.
/// </summary>
internal sealed class RemoteServerCatalog : IRemoteMediaCatalog
{
    public const string VirtualRootPrefix = "/kiwafish-remote";
    private const string Authority = "com.aistudio.kiwasync.kwrcln.kiwafish";
    private const string MethodListServers = "listServers";
    private const string MethodListChildren = "listChildren";
    private const string MethodStat = "statEntry";
    private const string MethodGetEndpoint = "getEndpoint";
    private const int PageSize = 200;

    private readonly Context _context;
    private readonly object _sync = new();
    private IReadOnlyList<RemoteServerInfo> _servers = [];
    private DateTime _expiresUtc = DateTime.MinValue;

    public RemoteServerCatalog(Context context) => _context = context.ApplicationContext ?? context;

    public IReadOnlyList<RemoteServerInfo> GetServers(bool forceRefresh = false)
    {
        lock (_sync)
        {
            if (!forceRefresh && _expiresUtc > DateTime.UtcNow)
                return _servers;
            _expiresUtc = DateTime.MinValue;
            _servers = _servers.Select(server => server with
            {
                BaseUrl = string.Empty,
                Authorization = null,
            }).ToArray();
            var uri = Android.Net.Uri.Parse($"content://{Authority}")
                ?? throw new IOException("URI IPC de KiwaSync no válida.");
            var resolver = _context.ContentResolver
                ?? throw new IOException("ContentResolver no está disponible.");
            Bundle result;
            try
            {
                result = resolver.Call(uri, MethodListServers, null, null)
                    ?? throw new IOException("KiwaSync no respondió al catálogo remoto.");
            }
            catch (Exception ex) when (ex is not IOException)
            {
                throw new IOException("No se pudo contactar el proveedor IPC de KiwaSync.", ex);
            }

            var json = result.GetString("servers_json") ?? "[]";
            var parsed = new List<RemoteServerInfo>();
            try
            {
                using var document = JsonDocument.Parse(json);
                foreach (var item in document.RootElement.EnumerateArray())
                {
                    var id = GetString(item, "id");
                    var protocol = GetString(item, "protocol");
                    var active = item.TryGetProperty("active", out var activeValue) && activeValue.ValueKind == JsonValueKind.True;
                    if (!System.Text.RegularExpressions.Regex.IsMatch(id, "^[ui]_[a-z0-9-]+$") ||
                        (protocol != "http" && protocol != "webdav"))
                        continue;

                    // The catalog contains no credentials or endpoint URLs. Those are
                    // requested from KiwaSync only when a selected file is actually opened.
                    parsed.Add(new RemoteServerInfo(
                        id,
                        GetString(item, "name"),
                        protocol,
                        active,
                        string.Empty,
                        null));
                }
            }
            catch (Exception ex)
            {
                throw new IOException("KiwaSync devolvió un catálogo remoto no válido.", ex);
            }
            _servers = parsed;
            _expiresUtc = DateTime.UtcNow.AddSeconds(2);
            return _servers;
        }
    }

    public void InvalidateCache()
    {
        lock (_sync)
        {
            _servers = _servers.Select(server => server with
            {
                BaseUrl = string.Empty,
                Authorization = null,
            }).ToArray();
            _expiresUtc = DateTime.MinValue;
        }
    }

    public void Log(string message) => KiwaFishDiagnostics.Append(_context, message);

    // Provider-neutral adapter used by the new Jellyfin remote-library pipeline.
    // The legacy path adapter remains temporarily behind this boundary until the
    // Jellyfin core scanner/playback hooks are migrated in the following patch set.
    public IReadOnlyList<RemoteMediaSourceDescriptor> GetSources(bool forceRefresh = false) =>
        GetServers(forceRefresh)
            .Select(server => new RemoteMediaSourceDescriptor(server.Id, server.Name, server.Protocol, server.IsActive))
            .ToArray();

    public IReadOnlyList<RemoteMediaEntry> GetChildren(
        RemoteMediaIdentity directory,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var parent = ResolveRemoteDocument(directory.ServerId, directory.RelativePath);
        if (!parent.IsDirectory)
            return [];
        return ListRemoteChildren(directory.ServerId, directory.RelativePath).Select(ToRemoteMediaEntry).ToArray();
    }

    public RemoteMediaEntry GetEntry(
        RemoteMediaIdentity identity,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ToRemoteMediaEntry(ResolveRemoteDocument(identity.ServerId, identity.RelativePath));
    }

    public Stream OpenRead(
        RemoteMediaIdentity identity,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var entry = GetEntry(identity, cancellationToken);
        if (entry.IsDirectory)
            throw new IOException("A remote directory cannot be opened as a media stream.");
        return new RemoteHttpRangeStream(FindServer(identity.ServerId), identity.RelativePath, entry.Size ?? -1);
    }

    private static RemoteMediaEntry ToRemoteMediaEntry(RemoteDocumentInfo document) =>
        new(
            new RemoteMediaIdentity(document.ServerId, document.RelativePath),
            document.Name,
            document.IsDirectory,
            document.Length >= 0 ? document.Length : null,
            document.LastWriteTimeUtc == DateTime.UnixEpoch ? null : new DateTimeOffset(document.LastWriteTimeUtc),
            string.IsNullOrWhiteSpace(document.MimeType) ? null : document.MimeType);

    public bool DirectoryExists(string virtualPath)
    {
        if (!IsVirtualPath(virtualPath)) return false;
        if (NormalizeVirtualPath(virtualPath) == VirtualRootPrefix)
            return GetServers().Count > 0;
        try { return ResolveDocument(virtualPath).IsDirectory; }
        catch (FileNotFoundException) { return false; }
    }

    public static string NormalizeVirtualPath(string path)
    {
        var normalized = path.Replace('\\', '/');
        while (normalized.Contains("//", StringComparison.Ordinal))
            normalized = normalized.Replace("//", "/", StringComparison.Ordinal);
        return normalized.Length > 1 ? normalized.TrimEnd('/') : normalized;
    }

    public RemoteDocumentInfo ResolveDocument(string virtualPath)
    {
        if (!TryParseVirtualPath(virtualPath, out var serverId, out var relativePath))
            throw new FileNotFoundException($"Ruta remota no válida: {virtualPath}");
        return ResolveRemoteDocument(serverId, relativePath);
    }

    private RemoteDocumentInfo ResolveRemoteDocument(string serverId, string relativePath)
    {
        var server = GetServers().FirstOrDefault(s => s.Id == serverId)
            ?? GetServers(forceRefresh: true).FirstOrDefault(s => s.Id == serverId)
            ?? throw new FileNotFoundException("El servidor remoto ya no está activo en KiwaSync.");

        var entry = CallEntryMethod(serverId, relativePath, MethodStat);
        return new RemoteDocumentInfo(
            serverId,
            string.Empty,
            relativePath,
            relativePath.Length == 0 ? server.Name : entry.Name,
            entry.MimeType,
            entry.Length,
            ToUtc(entry.LastWriteTimeMs),
            entry.IsDirectory);
    }

    private IReadOnlyList<RemoteDocumentInfo> ListRemoteChildren(string serverId, string relativePath)
    {
        var entries = CallChildren(serverId, relativePath);
        return entries.Select(entry => new RemoteDocumentInfo(
            serverId,
            string.Empty,
            entry.RelativePath,
            entry.Name,
            entry.MimeType,
            entry.Length,
            ToUtc(entry.LastWriteTimeMs),
            entry.IsDirectory)).ToArray();
    }

    public IReadOnlyList<RemoteDocumentInfo> ListChildren(RemoteDocumentInfo directory)
    {
        if (!directory.IsDirectory)
            return [];
        var entries = CallChildren(directory.ServerId, directory.RelativePath);
        return entries.Select(entry => new RemoteDocumentInfo(
            directory.ServerId,
            BuildVirtualPath(directory.ServerId, entry.RelativePath),
            entry.RelativePath,
            entry.Name,
            entry.MimeType,
            entry.Length,
            ToUtc(entry.LastWriteTimeMs),
            entry.IsDirectory)).ToArray();
    }

    public RemoteServerInfo FindServer(string serverId)
    {
        var server = GetServers().FirstOrDefault(s => s.Id == serverId)
            ?? GetServers(forceRefresh: true).FirstOrDefault(s => s.Id == serverId)
            ?? throw new FileNotFoundException("El servidor remoto ya no existe en KiwaSync.");
        if (!server.IsActive)
            throw new IOException("El servidor remoto está detenido o no disponible en KiwaSync.");
        if (!string.IsNullOrEmpty(server.BaseUrl))
            return server;

        var result = Call(MethodGetEndpoint, serverId, string.Empty);
        RemoteServerInfo resolved;
        try
        {
            using var document = JsonDocument.Parse(result.GetString("endpoint_json") ?? "{}");
            var item = document.RootElement;
            if (GetString(item, "id") != server.Id ||
                GetString(item, "protocol") != server.Protocol ||
                !item.TryGetProperty("active", out var activeValue) ||
                activeValue.ValueKind != JsonValueKind.True)
                throw new IOException("KiwaSync resolvió un servidor distinto o inactivo.");

            var baseUrl = GetString(item, "baseUrl");
            if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var endpoint) ||
                endpoint.Scheme != Uri.UriSchemeHttp ||
                (endpoint.DnsSafeHost != "127.0.0.1" && endpoint.DnsSafeHost != "::1") ||
                !string.IsNullOrEmpty(endpoint.UserInfo) ||
                !string.IsNullOrEmpty(endpoint.Query) ||
                !string.IsNullOrEmpty(endpoint.Fragment) ||
                endpoint.Port <= 0)
                throw new IOException("KiwaSync devolvió un endpoint remoto no válido.");

            var authorization = item.TryGetProperty("authorization", out var auth) && auth.ValueKind == JsonValueKind.String
                ? auth.GetString()
                : null;
            if (authorization is not null &&
                (!authorization.StartsWith("Basic ", StringComparison.Ordinal) ||
                 authorization.Any(ch => ch is '\r' or '\n')))
                throw new IOException("KiwaSync devolvió un encabezado de autenticación no válido.");

            resolved = server with
            {
                BaseUrl = endpoint.ToString().TrimEnd('/') + "/",
                Authorization = authorization,
            };
        }
        catch (IOException) { throw; }
        catch (Exception ex)
        {
            throw new IOException("KiwaSync devolvió credenciales o endpoint remoto no válidos.", ex);
        }
        lock (_sync)
        {
            _servers = _servers.Select(existing => existing.Id == serverId ? resolved : existing).ToArray();
        }
        return resolved;
    }

    public static bool IsVirtualPath(string? path) =>
        TryParseVirtualPath(path, out _, out _);

    public static bool TryParseVirtualPath(string? path, out string serverId, out string relativePath)
    {
        serverId = string.Empty;
        relativePath = string.Empty;
        if (string.IsNullOrWhiteSpace(path)) return false;
        var normalized = path.Replace('\\', '/');
        while (normalized.Contains("//", StringComparison.Ordinal))
            normalized = normalized.Replace("//", "/", StringComparison.Ordinal);
        normalized = normalized.TrimEnd('/');
        if (normalized == VirtualRootPrefix) return true;
        var prefix = VirtualRootPrefix + "/";
        if (!normalized.StartsWith(prefix, StringComparison.Ordinal)) return false;
        var rest = normalized[prefix.Length..];
        var slash = rest.IndexOf('/');
        serverId = slash < 0 ? rest : rest[..slash];
        relativePath = slash < 0 ? string.Empty : rest[(slash + 1)..];
        if (!System.Text.RegularExpressions.Regex.IsMatch(serverId, "^[ui]_[a-z0-9-]+$")) return false;
        return ValidateRelativePath(relativePath);
    }

    public static string BuildVirtualPath(string serverId, string relativePath) =>
        relativePath.Length == 0 ? $"{VirtualRootPrefix}/{serverId}" : $"{VirtualRootPrefix}/{serverId}/{relativePath}";

    private IReadOnlyList<RemoteEntry> CallChildren(string serverId, string relativePath)
    {
        var entries = new List<RemoteEntry>();
        var offset = 0;
        while (true)
        {
            var result = Call(MethodListChildren, serverId, relativePath, offset, PageSize);
            RemoteEntry[] pageEntries;
            try
            {
                using var document = JsonDocument.Parse(result.GetString("entries_json") ?? "[]");
                pageEntries = document.RootElement.EnumerateArray().Select(ParseEntry).ToArray();
                if (pageEntries.Length > PageSize || pageEntries.Any(entry => entry.RelativePath.Length == 0))
                    throw new IOException("KiwaSync devolvió una página remota no válida.");
                entries.AddRange(pageEntries);
            }
            catch (Exception ex) when (ex is not IOException)
            {
                throw new IOException("KiwaSync devolvió un listado remoto no válido.", ex);
            }

            if (!result.GetBoolean("has_more"))
                break;
            var nextOffset = result.GetInt("next_offset");
            if (pageEntries.Length == 0 || nextOffset != offset + pageEntries.Length)
                throw new IOException("KiwaSync devolvió un cursor de listado remoto no válido.");
            offset = nextOffset;
        }
        return entries;
    }

    private RemoteEntry CallEntryMethod(string serverId, string relativePath, string method)
    {
        var result = Call(method, serverId, relativePath);
        try
        {
            using var document = JsonDocument.Parse(result.GetString("entry_json") ?? "{}");
            return ParseEntry(document.RootElement);
        }
        catch (Exception ex)
        {
            throw new IOException("KiwaSync devolvió metadatos remotos no válidos.", ex);
        }
    }

    private Bundle Call(string method, string serverId, string relativePath, int? offset = null, int? limit = null)
    {
        if (!ValidateRelativePath(relativePath))
            throw new FileNotFoundException("La ruta remota contiene segmentos no permitidos.");
        var uri = Android.Net.Uri.Parse($"content://{Authority}")
            ?? throw new IOException("URI IPC de KiwaSync no válida.");
        var extras = new Bundle();
        extras.PutString("server_id", serverId);
        extras.PutString("relative_path", relativePath);
        if (offset.HasValue) extras.PutInt("offset", offset.Value);
        if (limit.HasValue) extras.PutInt("limit", limit.Value);
        var resolver = _context.ContentResolver
            ?? throw new IOException("ContentResolver no está disponible.");
        try
        {
            return resolver.Call(uri, method, null, extras)
                ?? throw new IOException("KiwaSync no respondió a la consulta remota.");
        }
        catch (Exception ex) when (ex is not IOException)
        {
            throw new IOException("No se pudo contactar el proveedor IPC de KiwaSync.", ex);
        }
    }

    private static DateTime ToUtc(long unixMilliseconds)
    {
        if (unixMilliseconds < 0) return DateTime.UnixEpoch;
        try { return DateTimeOffset.FromUnixTimeMilliseconds(unixMilliseconds).UtcDateTime; }
        catch (ArgumentOutOfRangeException ex)
        {
            throw new IOException("KiwaSync devolvió una fecha remota fuera de rango.", ex);
        }
    }

    private static RemoteEntry ParseEntry(JsonElement item)
    {
        var name = GetString(item, "name");
        var relativePath = GetString(item, "relativePath");
        if (name.Length == 0 ||
            name.Contains('/') ||
            name.Contains('\\') ||
            name.Any(ch => ch < 0x20 || ch == 0x7f) ||
            !ValidateRelativePath(relativePath))
            throw new IOException("KiwaSync devolvió una entrada remota con una ruta no válida.");

        return new RemoteEntry(
            name,
            relativePath,
            item.TryGetProperty("isDirectory", out var dir) && dir.ValueKind == JsonValueKind.True,
            GetLong(item, "size"),
            GetLong(item, "lastModified"),
            GetString(item, "mimeType"));
    }

    private static string GetString(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static long GetLong(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.TryGetInt64(out var number) ? number : -1L;

    private static bool ValidateRelativePath(string path)
    {
        if (path.Contains('\\') || path.Contains('\0')) return false;
        if (path.Length == 0) return true;
        return path.Split('/').All(part =>
            part.Length > 0 && part != "." && part != ".." &&
            !part.Any(ch => ch < 0x20 || ch == 0x7f));
    }
}
