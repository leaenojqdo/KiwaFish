using System.Collections.Concurrent;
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
    string? Authorization);

internal sealed record RemoteEntry(
    string Name,
    string RelativePath,
    bool IsDirectory,
    long Length,
    long LastWriteTimeMs,
    string MimeType);

/// <summary>
/// Discovers KiwaSync sources through its private IPC contract and exposes their
/// catalogues and range streams without manufacturing filesystem paths.
/// </summary>
internal sealed class RemoteServerCatalog : IRemoteMediaCatalog
{
    private const string Authority = "com.aistudio.kiwasync.kwrcln.kiwafish";
    private const string MethodListServers = "listServers";
    private const string MethodListChildren = "listChildren";
    private const string MethodStat = "statEntry";
    private const string MethodGetEndpoint = "getEndpoint";
    private const int PageSize = 200;
    private static readonly TimeSpan DirectoryCacheLifetime = TimeSpan.FromSeconds(3);

    private readonly Context _context;
    private readonly object _sync = new();
    private readonly ConcurrentDictionary<string, (DateTime ExpiresUtc, IReadOnlyList<RemoteMediaEntry> Entries)> _directoryCache = new(StringComparer.Ordinal);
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
                    if (!IsValidServerId(id) || (protocol != "http" && protocol != "webdav"))
                        continue;

                    // Endpoint and credentials are resolved ephemerally only when a stream is opened.
                    parsed.Add(new RemoteServerInfo(id, GetString(item, "name"), protocol, active, string.Empty, null));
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

    public IReadOnlyList<RemoteMediaSourceDescriptor> GetSources(bool forceRefresh = false) =>
        GetServers(forceRefresh)
            .Select(server => new RemoteMediaSourceDescriptor(server.Id, server.Name, server.Protocol, server.IsActive))
            .ToArray();

    public IReadOnlyList<RemoteMediaEntry> GetChildren(
        RemoteMediaIdentity directory,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var cacheKey = directory.ToUri();
        var now = DateTime.UtcNow;
        if (_directoryCache.TryGetValue(cacheKey, out var cached) && cached.ExpiresUtc > now)
            return cached.Entries;

        var parent = GetEntry(directory, cancellationToken);
        if (!parent.IsDirectory)
            throw new FileNotFoundException("El directorio remoto ya no existe o fue reemplazado por un archivo.");

        var entries = CallChildren(directory.ServerId, directory.RelativePath)
            .Select(entry => ToMediaEntry(directory.ServerId, entry))
            .ToArray();
        cancellationToken.ThrowIfCancellationRequested();
        _directoryCache[cacheKey] = (now.Add(DirectoryCacheLifetime), entries);

        if (_directoryCache.Count > 512)
        {
            foreach (var expired in _directoryCache.Where(pair => pair.Value.ExpiresUtc <= now).Take(128))
                _directoryCache.TryRemove(expired.Key, out _);
        }

        return entries;
    }

    public RemoteMediaEntry GetEntry(
        RemoteMediaIdentity identity,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var server = GetServer(identity.ServerId);
        if (!server.IsActive)
            throw new IOException("El servidor remoto está detenido o no disponible en KiwaSync.");

        var entry = CallEntryMethod(identity.ServerId, identity.RelativePath, MethodStat);
        return new RemoteMediaEntry(
            identity,
            identity.RelativePath.Length == 0 ? server.Name : entry.Name,
            entry.IsDirectory,
            entry.Length >= 0 ? entry.Length : null,
            ToDateTimeOffset(entry.LastWriteTimeMs),
            string.IsNullOrWhiteSpace(entry.MimeType) ? null : entry.MimeType);
    }

    public Stream OpenRead(
        RemoteMediaIdentity identity,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var entry = GetEntry(identity, cancellationToken);
        if (entry.IsDirectory)
            throw new IOException("No se puede abrir un directorio remoto como stream multimedia.");
        return new RemoteHttpRangeStream(FindServer(identity.ServerId), identity.RelativePath, entry.Size ?? -1);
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
            _directoryCache.Clear();
        }
    }

    public void Log(string message) => KiwaFishDiagnostics.Append(_context, message);

    public RemoteServerInfo FindServer(string serverId)
    {
        var server = GetServer(serverId);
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
            _servers = _servers.Select(existing => existing.Id == serverId ? resolved : existing).ToArray();
        return resolved;
    }

    private RemoteServerInfo GetServer(string serverId)
    {
        if (!IsValidServerId(serverId))
            throw new FileNotFoundException("El identificador del servidor remoto no es válido.");

        return GetServers().FirstOrDefault(server => server.Id == serverId)
            ?? GetServers(forceRefresh: true).FirstOrDefault(server => server.Id == serverId)
            ?? throw new FileNotFoundException("El servidor remoto ya no existe en KiwaSync.");
    }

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
                if (pageEntries.Length > PageSize ||
                    pageEntries.Any(entry => !IsDirectChild(relativePath, entry.RelativePath)))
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
            var entry = ParseEntry(document.RootElement);
            if (!string.Equals(entry.RelativePath, relativePath, StringComparison.Ordinal))
                throw new IOException("KiwaSync devolvió metadatos de otra entrada remota.");
            return entry;
        }
        catch (Exception ex)
        {
            throw new IOException("KiwaSync devolvió metadatos remotos no válidos.", ex);
        }
    }

    private Bundle Call(string method, string serverId, string relativePath, int? offset = null, int? limit = null)
    {
        if (!IsValidServerId(serverId) || !ValidateRelativePath(relativePath))
            throw new FileNotFoundException("La identidad remota contiene segmentos no permitidos.");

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

    private static RemoteMediaEntry ToMediaEntry(string serverId, RemoteEntry entry) =>
        new(
            new RemoteMediaIdentity(serverId, entry.RelativePath),
            entry.Name,
            entry.IsDirectory,
            entry.Length >= 0 ? entry.Length : null,
            ToDateTimeOffset(entry.LastWriteTimeMs),
            string.IsNullOrWhiteSpace(entry.MimeType) ? null : entry.MimeType);

    private static DateTimeOffset? ToDateTimeOffset(long unixMilliseconds)
    {
        if (unixMilliseconds < 0) return null;
        try { return DateTimeOffset.FromUnixTimeMilliseconds(unixMilliseconds); }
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

    private static bool IsValidServerId(string serverId) =>
        System.Text.RegularExpressions.Regex.IsMatch(serverId, "^[ui]_[a-z0-9-]+$");

    private static bool IsDirectChild(string parentPath, string childPath)
    {
        var prefix = parentPath.Length == 0 ? string.Empty : parentPath + "/";
        if (!childPath.StartsWith(prefix, StringComparison.Ordinal))
            return false;

        var childName = childPath[prefix.Length..];
        return childName.Length > 0 && !childName.Contains('/');
    }

    private static bool ValidateRelativePath(string path)
    {
        if (path.Contains('\\') || path.Contains('\0')) return false;
        if (path.Length == 0) return true;
        return path.Split('/').All(part =>
            part.Length > 0 && part != "." && part != ".." &&
            !part.Any(ch => ch < 0x20 || ch == 0x7f));
    }
}
