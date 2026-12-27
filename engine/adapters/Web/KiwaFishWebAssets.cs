namespace KiwaFish.Android.Adapters.Web;

public sealed record KiwaFishWebBundleStatus(
    string WebDirectory,
    bool IsComplete,
    bool HasIndexHtml,
    bool HasConfigJson,
    int BundleScriptCount,
    string? Diagnostic);

public sealed record KiwaFishResolvedStaticAsset(
    bool Found,
    int StatusCode,
    string? FilePath,
    string ContentType,
    bool IsSpaFallback);

/// <summary>
/// Validates and resolves static assets from an authentic <c>jellyfin-web</c> distribution
/// with strict path-traversal protection, MIME mapping, and SPA fallback ONLY when the
/// real <c>index.html</c> bundle is present.
/// </summary>
public sealed class KiwaFishWebAssets
{
    private readonly string _webDir;
    private readonly string _fullRoot;

    public KiwaFishWebAssets(string webDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(webDirectory);
        _webDir = webDirectory;
        _fullRoot = Path.GetFullPath(webDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
    }

    public KiwaFishWebBundleStatus InspectBundle()
    {
        if (!Directory.Exists(_webDir))
        {
            return new KiwaFishWebBundleStatus(
                _webDir, false, false, false, 0,
                "Jellyfin Web dist bundle not built/packaged yet (requires Node >= 24 and npm >= 11 via web/build-web.sh).");
        }

        var hasIndex = File.Exists(Path.Combine(_webDir, "index.html"));
        var hasConfig = File.Exists(Path.Combine(_webDir, "config.json"));
        var jsCount = Directory.EnumerateFiles(_webDir, "*.js", SearchOption.TopDirectoryOnly).Count();
        var complete = hasIndex && hasConfig && jsCount > 0;

        var diag = complete
            ? $"Authentic Jellyfin Web bundle ready ({jsCount} top-level JS bundles)."
            : $"Incomplete Jellyfin Web bundle (index.html={hasIndex}, config.json={hasConfig}, jsBundles={jsCount}).";

        return new KiwaFishWebBundleStatus(_webDir, complete, hasIndex, hasConfig, jsCount, diag);
    }

    public KiwaFishResolvedStaticAsset ResolveRequest(string requestPath, string baseUrl = "")
    {
        var path = (requestPath ?? "/").Split('?', 2)[0];
        var prefix = string.IsNullOrWhiteSpace(baseUrl) ? "/web/" : $"/{baseUrl.Trim('/')}/web/";

        if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            path = path[prefix.Length..];
        }
        else if (path.StartsWith("/web/", StringComparison.OrdinalIgnoreCase))
        {
            path = path["/web/".Length..];
        }

        path = path.TrimStart('/');
        if (string.IsNullOrEmpty(path))
        {
            path = "index.html";
        }

        if (path.Contains('\0'))
        {
            return new KiwaFishResolvedStaticAsset(false, 400, null, "text/plain", false);
        }

        var candidate = Path.GetFullPath(Path.Combine(_webDir, path.Replace('/', Path.DirectorySeparatorChar)));
        if (!candidate.StartsWith(_fullRoot, StringComparison.Ordinal))
        {
            return new KiwaFishResolvedStaticAsset(false, 403, null, "text/plain", false);
        }

        if (File.Exists(candidate))
        {
            return new KiwaFishResolvedStaticAsset(true, 200, candidate, ResolveContentType(candidate), false);
        }

        // SPA fallback only for extension-less routes when authentic index.html exists.
        var indexPath = Path.Combine(_webDir, "index.html");
        if (!Path.HasExtension(path) && File.Exists(indexPath))
        {
            return new KiwaFishResolvedStaticAsset(true, 200, indexPath, "text/html; charset=utf-8", true);
        }

        return new KiwaFishResolvedStaticAsset(false, 404, null, "text/plain", false);
    }

    public static string ResolveContentType(string filePath) =>
        Path.GetExtension(filePath).ToLowerInvariant() switch
        {
            ".html" => "text/html; charset=utf-8",
            ".js" or ".mjs" => "application/javascript; charset=utf-8",
            ".css" => "text/css; charset=utf-8",
            ".json" => "application/json; charset=utf-8",
            ".wasm" => "application/wasm",
            ".svg" => "image/svg+xml",
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".webp" => "image/webp",
            ".ico" => "image/x-icon",
            ".woff2" => "font/woff2",
            ".woff" => "font/woff",
            ".ttf" => "font/ttf",
            _ => "application/octet-stream",
        };
}
