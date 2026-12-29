using Android.Content;
using Android.Database;
using Android.OS;
using Uri = Android.Net.Uri;

namespace KiwaFish.AndroidHost;

/// <summary>
/// Grants temporary, read-only access to the generated diagnostic report.
/// The report remains in the app's private cache; only explicitly shared URIs
/// are readable by recipient apps.
/// </summary>
[Android.Content.ContentProvider(new[] { "io.github.leaenojqdo.kiwafish.diagnostics" }, Exported = false, GrantUriPermissions = true)]
public sealed class KiwaFishDiagnosticProvider : ContentProvider
{
    private string GetReportPath()
    {
        var directory = Path.Combine(Context!.CacheDir!.AbsolutePath, "diagnostics");
        return Path.Combine(directory, "kiwafish-diagnostic.txt");
    }

    private static bool IsReportUri(Uri? uri) =>
        uri is not null &&
        string.Equals(uri.LastPathSegment, "diagnostic", StringComparison.Ordinal);

    public override bool OnCreate() => true;

    public override string? GetType(Uri? uri) =>
        IsReportUri(uri) ? "text/plain" : null;

    public override ParcelFileDescriptor? OpenFile(Uri? uri, string? mode)
    {
        if (!IsReportUri(uri) || !string.Equals(mode, "r", StringComparison.Ordinal))
            throw new Java.Lang.SecurityException("URI or access mode not allowed.");

        var path = GetReportPath();
        if (!File.Exists(path))
            throw new Java.IO.FileNotFoundException("Diagnostic report is not available.");

        return ParcelFileDescriptor.Open(new Java.IO.File(path), ParcelFileMode.ReadOnly);
    }

    public override ICursor? Query(Uri? uri, string[]? projection, string? selection,
        string[]? selectionArgs, string? sortOrder) => null;

    public override Uri? Insert(Uri? uri, ContentValues? values) =>
        throw new Java.Lang.SecurityException("Read-only provider.");

    public override int Delete(Uri? uri, string? selection, string[]? selectionArgs) =>
        throw new Java.Lang.SecurityException("Read-only provider.");

    public override int Update(Uri? uri, ContentValues? values, string? selection,
        string[]? selectionArgs) =>
        throw new Java.Lang.SecurityException("Read-only provider.");
}
