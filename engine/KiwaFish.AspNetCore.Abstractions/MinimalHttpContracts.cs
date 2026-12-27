using System.Net;

namespace Microsoft.AspNetCore.Http;

/// <summary>
/// Minimal Android-compatible subset of ASP.NET Core <see cref="HostString"/>
/// used by upstream <c>Jellyfin.Networking.Manager.NetworkManager</c>.
/// </summary>
public readonly struct HostString : IEquatable<HostString>
{
    private readonly string? _value;

    public HostString(string value)
    {
        _value = value;
    }

    public HostString(string host, int port)
    {
        _value = $"{host}:{port}";
    }

    public string Value => _value ?? string.Empty;

    public bool HasValue => !string.IsNullOrEmpty(_value);

    public string Host
    {
        get
        {
            if (string.IsNullOrEmpty(_value))
            {
                return string.Empty;
            }

            if (_value.StartsWith('['))
            {
                var closeBracket = _value.IndexOf(']');
                return closeBracket >= 0 ? _value[..(closeBracket + 1)] : _value;
            }

            var colon = _value.LastIndexOf(':');
            return colon >= 0 ? _value[..colon] : _value;
        }
    }

    public int? Port
    {
        get
        {
            if (string.IsNullOrEmpty(_value))
            {
                return null;
            }

            var searchFrom = _value.StartsWith('[') ? _value.IndexOf(']') + 1 : 0;
            var colon = _value.LastIndexOf(':');
            if (colon >= searchFrom && int.TryParse(_value[(colon + 1)..], out var port))
            {
                return port;
            }

            return null;
        }
    }

    public bool Equals(HostString other) => string.Equals(_value, other._value, StringComparison.OrdinalIgnoreCase);

    public override bool Equals(object? obj) => obj is HostString other && Equals(other);

    public override int GetHashCode() => StringComparer.OrdinalIgnoreCase.GetHashCode(Value);

    public override string ToString() => Value;

    public static bool operator ==(HostString left, HostString right) => left.Equals(right);

    public static bool operator !=(HostString left, HostString right) => !left.Equals(right);
}

/// <summary>
/// Minimal Android-compatible subset of ASP.NET Core <see cref="IFormFile"/>
/// used by upstream <c>MediaBrowser.Model.Lyrics.UploadLyricDto</c>.
/// </summary>
public interface IFormFile
{
    string ContentType { get; }

    string ContentDisposition { get; }

    IReadOnlyDictionary<string, string[]> Headers { get; }

    long Length { get; }

    string Name { get; }

    string FileName { get; }

    Stream OpenReadStream();

    void CopyTo(Stream target);

    Task CopyToAsync(Stream target, CancellationToken cancellationToken = default);
}

/// <summary>
/// Minimal Android-compatible subset of ASP.NET Core <see cref="ConnectionInfo"/>
/// used by upstream <c>MediaBrowser.Common.Extensions.HttpContextExtensions</c>.
/// </summary>
public abstract class ConnectionInfo
{
    public abstract string Id { get; set; }

    public abstract IPAddress? RemoteIpAddress { get; set; }

    public abstract int RemotePort { get; set; }

    public abstract IPAddress? LocalIpAddress { get; set; }

    public abstract int LocalPort { get; set; }
}

/// <summary>
/// Minimal Android-compatible subset of ASP.NET Core <see cref="HttpRequest"/>
/// used by upstream <c>MediaBrowser.Common</c> and <c>Jellyfin.Networking</c>.
/// </summary>
public abstract class HttpRequest
{
    public abstract HttpContext HttpContext { get; }

    public abstract string Method { get; set; }

    public abstract string Scheme { get; set; }

    public abstract HostString Host { get; set; }

    public abstract string Path { get; set; }

    public abstract string QueryString { get; set; }

    public abstract IHeaderDictionary Headers { get; }

    public abstract IQueryCollection Query { get; set; }

    public abstract Stream Body { get; set; }

    public abstract long? ContentLength { get; set; }

    public abstract string? ContentType { get; set; }
}

/// <summary>
/// Minimal Android-compatible subset of ASP.NET Core <see cref="HttpResponse"/>.
/// </summary>
public abstract class HttpResponse
{
    public abstract HttpContext HttpContext { get; }

    public abstract int StatusCode { get; set; }

    public abstract IHeaderDictionary Headers { get; }

    public abstract Stream Body { get; set; }

    public abstract long? ContentLength { get; set; }

    public abstract string? ContentType { get; set; }

    public abstract bool HasStarted { get; }
}

/// <summary>
/// Minimal Android-compatible subset of ASP.NET Core <see cref="HttpContext"/>.
/// </summary>
public abstract class HttpContext
{
    public abstract HttpRequest Request { get; }

    public abstract HttpResponse Response { get; }

    public abstract ConnectionInfo Connection { get; }

    public abstract CancellationToken RequestAborted { get; set; }

    public abstract IServiceProvider RequestServices { get; set; }

    public abstract IDictionary<object, object?> Items { get; set; }
}
