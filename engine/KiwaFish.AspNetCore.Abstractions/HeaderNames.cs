namespace Microsoft.Net.Http.Headers;

/// <summary>
/// Minimal Android-compatible subset of <c>Microsoft.Net.Http.Headers.HeaderNames</c>
/// required by upstream <c>AuthorizationContext</c> and <c>M3UTunerHost</c>.
/// </summary>
public static class HeaderNames
{
    public const string Accept = "Accept";
    public const string AcceptRanges = "Accept-Ranges";
    public const string Authorization = "Authorization";
    public const string CacheControl = "Cache-Control";
    public const string ContentDisposition = "Content-Disposition";
    public const string ContentLength = "Content-Length";
    public const string ContentRange = "Content-Range";
    public const string ContentType = "Content-Type";
    public const string Cookie = "Cookie";
    public const string ETag = "ETag";
    public const string Host = "Host";
    public const string IfNoneMatch = "If-None-Match";
    public const string Location = "Location";
    public const string Origin = "Origin";
    public const string Range = "Range";
    public const string Referer = "Referer";
    public const string SetCookie = "Set-Cookie";
    public const string UserAgent = "User-Agent";
}
