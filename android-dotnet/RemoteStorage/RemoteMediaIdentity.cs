using System.Text;
using System.Text.RegularExpressions;

namespace KiwaFish.AndroidHost;

/// <summary>
/// Stable identity for a media object owned by a KiwaSync remote source.
/// This is an opaque provider identity, not a filesystem path and must never be
/// passed to System.IO, IFileSystem, FFmpeg, or FFprobe as a local path.
/// </summary>
internal readonly record struct RemoteMediaIdentity
{
    private static readonly Regex ServerIdPattern = new("^[ui]_[a-z0-9-]+$", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public string ServerId { get; }
    public string RelativePath { get; }

    public RemoteMediaIdentity(string serverId, string relativePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serverId);
        ArgumentNullException.ThrowIfNull(relativePath);
        if (!ServerIdPattern.IsMatch(serverId))
            throw new ArgumentException("Invalid KiwaSync server identifier.", nameof(serverId));

        var normalized = relativePath.Replace('\\', '/').Trim('/');
        if (normalized.Length > 0)
        {
            foreach (var segment in normalized.Split('/'))
                if (segment.Length == 0 || segment is "." or ".." || segment.Any(ch => ch < 0x20 || ch == 0x7f))
                    throw new ArgumentException("Remote media identity contains an invalid path segment.", nameof(relativePath));
        }

        ServerId = serverId;
        RelativePath = normalized;
    }

    /// <summary>Serializes the identity as an opaque kiwafish://remote URI, never a local path.</summary>
    public string ToUri()
    {
        var payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(RelativePath))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        if (payload.Length == 0) payload = "0";
        return $"kiwafish://remote/{ServerId}/{payload}";
    }

    /// <summary>
    /// Reads the previous /kiwafish-remote/{serverId}/{relativePath} locator so
    /// existing Jellyfin libraries can be migrated to the opaque identity format.
    /// </summary>
    public static bool TryParseLegacyVirtualPath(string? value, out RemoteMediaIdentity identity)
    {
        identity = default;
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var normalized = value.Replace('\\', '/');
        while (normalized.Contains("//", StringComparison.Ordinal))
            normalized = normalized.Replace("//", "/", StringComparison.Ordinal);
        normalized = normalized.Trim('/');

        var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < 2 || !string.Equals(segments[0], "kiwafish-remote", StringComparison.Ordinal))
            return false;

        try
        {
            var relativePath = segments.Length == 2 ? string.Empty : string.Join("/", segments.Skip(2));
            identity = new RemoteMediaIdentity(segments[1], relativePath);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    public static bool TryParseAny(string? value, out RemoteMediaIdentity identity) =>
        TryParse(value, out identity) || TryParseLegacyVirtualPath(value, out identity);

    public static bool TryParse(string? value, out RemoteMediaIdentity identity)
    {
        identity = default;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            !string.Equals(uri.Scheme, "kiwafish", StringComparison.Ordinal) ||
            !string.Equals(uri.Host, "remote", StringComparison.Ordinal) ||
            uri.Query.Length != 0 || uri.Fragment.Length != 0)
            return false;

        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length != 2)
            return false;

        try
        {
            var relativePath = string.Empty;
            if (segments[1] != "0")
            {
                var encoded = segments[1].Replace('-', '+').Replace('_', '/');
                encoded += new string('=', (4 - encoded.Length % 4) % 4);
                relativePath = new UTF8Encoding(false, true).GetString(Convert.FromBase64String(encoded));
            }

            identity = new RemoteMediaIdentity(segments[0], relativePath);
            return string.Equals(identity.ToUri(), value, StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            return false;
        }
    }
}

/// <summary>Public metadata for a KiwaSync source; endpoint and credentials are intentionally excluded.</summary>
internal sealed record RemoteMediaSourceDescriptor(string Id, string Name, string Protocol, bool IsActive)
{
    public RemoteMediaIdentity RootIdentity => new(Id, string.Empty);
}

/// <summary>Provider-neutral description of one remote catalogue entry; no synthetic local path.</summary>
internal sealed record RemoteMediaEntry(
    RemoteMediaIdentity Identity,
    string Name,
    bool IsDirectory,
    long? Size,
    DateTimeOffset? LastModified,
    string? MimeType);

/// <summary>
/// Boundary between KiwaSync transport/catalogue and Jellyfin's remote-library adapter.
/// Provider outages must remain I/O errors, never be reported as empty folders.
/// </summary>
internal interface IRemoteMediaCatalog
{
    IReadOnlyList<RemoteMediaSourceDescriptor> GetSources(bool forceRefresh = false);
    IReadOnlyList<RemoteMediaEntry> GetChildren(RemoteMediaIdentity directory, CancellationToken cancellationToken = default);
    RemoteMediaEntry GetEntry(RemoteMediaIdentity identity, CancellationToken cancellationToken = default);
    Stream OpenRead(RemoteMediaIdentity identity, CancellationToken cancellationToken = default);
}
