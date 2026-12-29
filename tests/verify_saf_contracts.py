"""Static contract checks for Jellyfin 12.4's Android SAF integration."""

from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]


def read(path: str) -> str:
    return (ROOT / path).read_text(encoding="utf-8")


filesystem = read("android-dotnet/SafAwareFileSystem.cs")
stream = read("android-dotnet/SafSeekableStream.cs")
bridge = read("android-dotnet/SafHttpBridge.cs")
webview = read("android-dotnet/JellyfinWebViewActivity.cs")
main_activity = read("android-dotnet/MainActivity.cs")
runtime = read("android-dotnet/JellyfinEmbeddedRuntime.cs")
workflow = read(".github/workflows/android-integrated-host.yml")
apply_script = read("scripts/apply-jellyfin-android-patches.sh")

checks = {
    "SAF picker writes only into Jellyfin 12.4 directory picker":
        "BuildSafSelectionScript(entry.VirtualPath)" in webview
        and ".directoryPicker #txtDirectoryPickerPath" in webview
        and "target.getClientRects().length === 0" in webview
        and "target.readOnly" in webview
        and "HTMLInputElement.prototype, 'value'" in webview
        and "new Event('input', { bubbles: true })" in webview
        and "new Event('change', { bubbles: true })" in webview,
    "pinned Jellyfin Web source must retain the DOM selector KiwaFish targets":
        'id="txtDirectoryPickerPath"' in apply_script
        and "dlg.classList.add('directoryPicker')" in apply_script
        and "txtDirectoryPickerPath.id === 'txtDirectoryPickerPath'" in apply_script,

    "SAF picker JavaScript values are JSON-serialized rather than interpolated raw":
        "JsonSerializer.Serialize(path)" in webview
        and ("return " + "$" * 2 + '"""') in webview
        and "const selectedPath = {{pathJson}};" in webview,
    "SAF descriptors that are pipes remain readable as sequential streams":
        "_sequentialOnly = !CanUseRandomAccess(_fd)" in stream
        and "if (_sequentialOnly)\n            return ReadSequential(buffer, offset, toRead);" in stream
        and "private int ReadSequential(" in stream,
    "seek fallback handles Android unsupported-operation errno variants":
        "IsRandomAccessUnsupported(ex)" in stream
        and "OsConstants.Enotsup" in stream
        and "OsConstants.Eopnotsupp" in stream
        and "OsConstants.Enosys" in stream,

    "SAF bridge advertises byte ranges only when the opened descriptor can seek":
        "var supportsRanges = totalLength >= 0 && safStream.CanSeek;" in bridge
        and 'headers.ContainsKey("Range") && !supportsRanges' in bridge
        and "if (supportsRanges)\n                    sb.Append(\"Accept-Ranges: bytes\\r\\n\");" in bridge,
    "diagnostic callbacks cannot break SAF stream reads, seeks or disposal":
        'EmitDiagnostic($"read offset={offset}' in stream
        and 'EmitDiagnostic($"seek origin={origin}' in stream
        and 'EmitDiagnostic($"close bytesRead=' in stream
        and "private void EmitDiagnostic(string message)" in stream,
    "WebView result callback matches the Android Java Object binding":
        "OnReceiveValue(Java.Lang.Object? value)" in webview
        and "_callback(value?.ToString())" in webview,
    "SAF registration survives a WebView delivery failure without a false registration error":
        "var resolver = ContentResolver ?? throw new InvalidOperationException" in webview
        and "SAF WEBVIEW delivery failed; registration retained" in webview
        and "SAF PICK FAILED" in webview,
    "SAF tree grants are persisted and checked before use":
        "ActivityFlags.GrantPersistableUriPermission" in webview
        and "TakePersistableUriPermission(treeUri, ActivityFlags.GrantReadUriPermission)" in webview
        and "PersistedUriPermissions" in read("android-dotnet/SafLibraryRegistry.cs")
        and "hasPersistedReadGrant" in read("android-dotnet/SafLibraryRegistry.cs")
        and "ContentResolver ?? throw new InvalidOperationException" in main_activity,
    "SAF virtual paths reject dot segments and embedded NULs":
        "parts.Any(part => part is \".\" or \"..\" || part.IndexOf('\\0') >= 0)" in read("android-dotnet/SafLibraryRegistry.cs"),
    "virtual path normalization preserves leading and trailing spaces in document names":
        "var replaced = path.Replace('\\\\', '/');" in read("android-dotnet/SafLibraryRegistry.cs"),




    "WebView does not expose an unused JavaScript bridge to embedded frames":
        "AddJavascriptInterface" not in webview
        and "JavascriptInterface" not in webview
        and "KiwaFishSaf" not in webview,
    "native SAF picker is confined to the non-exported loopback WebView":
        'Exported = false' in webview
        and 'AllowedOrigin = "http://127.0.0.1:8096"' in webview
        and 'uri.Host, "127.0.0.1"' in webview
        and "uri.Port == 8096" in webview
        and 'Text = "+ SAF (KiwaSync)"' in webview,


    "unknown SAF sizes have an explicit known/unknown flag":
        "LengthIsKnown = doc.IsDirectory || doc.Length >= 0" in filesystem
        and "Math.Max(0, doc.Length)" not in filesystem,
    "unknown lengths are not passed to Jellyfin item-size persistence":
        "info.LengthIsKnown" in read("engine/patches/0012-jellyfin-unknown-file-length-contract.patch")
        and "file.LengthIsKnown" in read("engine/patches/0012-jellyfin-unknown-file-length-contract.patch"),
    "SAF streams expose exact length only when known":
        "KnownLength => _length >= 0 ? _length : null" in stream
        and "CanSeek => !_disposed && _length >= 0 && !_sequentialOnly" in stream,
    "seek semantics cover Begin, Current and End and reject unknown-length seeks":
        all(origin in stream for origin in ("SeekOrigin.Begin", "SeekOrigin.Current", "SeekOrigin.End"))
        and "El descriptor SAF no admite seek aleatorio" in stream,
    "stream diagnostics aggregate reads, seeks and close without breaking I/O":
        "RecordRead(readOffset, read)" in stream
        and "seek origin={origin}" in stream
        and "close bytesRead=" in stream,
    "non-seekable SAF streams ignore Range and continue with a full 200 response":
        "Range is optional in HTTP. Ignore it" in bridge
        and 'headers.ContainsKey("Range") && !supportsRanges' in bridge
        and 'sb.Append("HTTP/1.1 200 OK\\r\\n");' in bridge
        and "if (supportsRanges)" in bridge
        and "KnownLength ?? -1L" in bridge,
    "single byte ranges clamp their end to the real file length":
        "end = Math.Min(parsedEnd, totalLength - 1);" in bridge
        and "parsedStart >= totalLength || parsedStart > parsedEnd" in bridge,
    "multipart byte ranges are ignored instead of returning a false single-range response":
        "spec.Contains(',')" in bridge,

    "HTTP bridge logs requests, response ranges and transferred bytes":
        "SAF HTTP request" in bridge
        and "responseContentRange" in bridge
        and "bytes={payloadBytes}" in bridge,
    "HTTP bridge returns a real 404 if a SAF document disappears between resolve and open":
        "catch (FileNotFoundException ex)" in bridge
        and 'WriteStatusAsync(stream, 404, "Not Found"' in bridge,

    "HTTP bridge keeps request method in scope for exception diagnostics":
        "string? requestMethod = null;" in bridge
        and "requestMethod = method;" in bridge
        and bridge.count('method={requestMethod ?? "?"}') == 3,
    "path validation and IFileSystem use the same real SAF directory check":
        "ExternalStorageHooks.DirectoryExists = provider.DirectoryExists" in filesystem
        and "ResolveDocument(virtualPath).IsDirectory" in filesystem
        and "ExternalStorageHooks.DirectoryExists?.Invoke(i.Path)" in read("engine/patches/0010-saf-library-path-validation.patch"),
    "SAF disconnection propagates as IOException so Jellyfin aborts reconciliation":
        "internal sealed class SafAvailabilityException : IOException" in read("android-dotnet/SafLibraryRegistry.cs")
        and "throw;" in filesystem
        and "catch (Exception ex)" in filesystem,
    "pinned upstream folder refresh must abort before mutating children on I/O errors":
        "Finish enumeration before mutating the library" in apply_script
        and "GetNonCachedChildren(directoryService).ToArray()" in apply_script
        and "catch (IOException ex)" in apply_script,


    "SAF root availability checks are briefly cached during deep library scans":
        "AvailabilityCacheTtl = TimeSpan.FromSeconds(1)" in filesystem
        and "GetAvailability(root)" in filesystem
        and "_availabilityCache.Clear()" in filesystem,
    "SAF enumeration diagnostics are bounded for large directories":
        "results.Take(12)" in filesystem
        and "omitted={omitted}" in filesystem
        and "SAF ENUM entry" not in filesystem
        and "SAF ENUM cache-hit" not in filesystem
        and "SAF ENUM query-start" not in filesystem
        and "var listing = string.Join" not in filesystem
        and "if (timer.ElapsedMilliseconds >= 250 || results.Count >= 500)" in filesystem
        and "if (recursive || timer.ElapsedMilliseconds >= 250 || results.Count >= 500)" in filesystem,
    "successful per-file existence and metadata checks do not flood diagnostics":
        "SAF FS file-exists" not in filesystem
        and "SAF FS info path='{normalized}' exists=" not in filesystem,

    "virtual SAF root timestamps remain stable across scans":
        "LastWriteTimeUtc = DateTime.UnixEpoch" in filesystem
        and "LastWriteTimeUtc = DateTime.UtcNow" not in filesystem,
    "recursive root enumeration traverses each SAF root":
        "new Queue<SafDocumentInfo>(roots.Select(root => _saf.ResolveDocument(root.VirtualPath)))" in filesystem,
    "Serilog uses explicit sink/enricher assemblies":
        "CreateAndroidConfigurationReaderOptions" in read("engine/patches/0011-android-serilog-assembly-resolution.patch")
        and "new ConfigurationReaderOptions(configurationAssemblies)" in read("engine/patches/0011-android-serilog-assembly-resolution.patch"),
    "Android log overrides use logging.json and suppress repetitive EF SQL":
        'Path.Combine(configDirectory, "logging.json")' in runtime
        and 'overrides["Microsoft.EntityFrameworkCore.Database.Command"] = "Warning"' in runtime,
    "FFprobe logs SAF stream metadata and redacts bridge bearer tokens":
        "RedactSafBridgeToken(args)" in read("engine/patches/0013-jellyfin-ffprobe-diagnostics-redaction.patch")
        and "SAF FFprobe metadata for {PrimaryPath}" in read("engine/patches/0013-jellyfin-ffprobe-diagnostics-redaction.patch"),
    "build preflight verifies the Serilog assemblies it loads":
        "Serilog.Sinks.Console.dll" in workflow
        and "Serilog.Sinks.Async.dll" in workflow
        and "Serilog.Sinks.File.dll" in workflow
        and "Serilog.Enrichers.Thread.dll" in workflow,
    "local preflight applies every Jellyfin integration patch":
        all(name in apply_script for name in (
            "0010-saf-library-path-validation.patch",
            "0011-android-serilog-assembly-resolution.patch",
            "0012-jellyfin-unknown-file-length-contract.patch",
            "0013-jellyfin-ffprobe-diagnostics-redaction.patch",
        )),
}

failed = 0
for description, passed in checks.items():
    print(f"[{'PASS' if passed else 'FAIL'}] {description}")
    failed += not passed

print(f"SAF contract checks: {len(checks) - failed}/{len(checks)} passed")
raise SystemExit(1 if failed else 0)
