"""Static contract checks for KiwaFish's KiwaSync HTTP/WebDAV virtual filesystem."""

from pathlib import Path
import re

ROOT = Path(__file__).resolve().parents[1]


def read(path: str) -> str:
    return (ROOT / path).read_text(encoding="utf-8")


catalog = read("android-dotnet/RemoteStorage/RemoteServerCatalog.cs")
stream = read("android-dotnet/RemoteStorage/RemoteHttpRangeStream.cs")
bridge = read("android-dotnet/RemoteStorage/RemoteHttpBridge.cs")
filesystem = read("android-dotnet/RemoteStorage/RemoteAwareFileSystem.cs")
webview = read("android-dotnet/JellyfinWebViewActivity.cs")
diagnostics = read("android-dotnet/KiwaFishDiagnostics.cs")
runtime = read("android-dotnet/JellyfinEmbeddedRuntime.cs")
manifest = read("android-dotnet/AndroidManifest.xml")
patch_script = read("scripts/apply-jellyfin-android-patches.sh")
remote_patch = read("engine/patches/0013-jellyfin-remote-media-diagnostics.patch")
remote_library_patch = read("engine/patches/0014-first-class-remote-library-hooks.patch")
workflow = read(".github/workflows/android-integrated-host.yml")

def valid_unified_patch_hunks(patch: str) -> bool:
    expected_old = expected_new = None
    seen_old = seen_new = 0
    hunk_has_context = False
    found_hunk = False

    def finish_hunk() -> bool:
        if expected_old is None:
            return True
        return (
            seen_old == expected_old
            and seen_new == expected_new
            and (hunk_has_context or expected_old == 0)
        )

    for line in patch.splitlines():
        if line.startswith("diff --git "):
            if not finish_hunk():
                return False
            expected_old = expected_new = None
            continue

        if line.startswith("@@"):
            if not finish_hunk():
                return False
            match = re.match(r"^@@ -([0-9]+)(?:,([0-9]+))? \+([0-9]+)(?:,([0-9]+))? @@", line)
            if match is None:
                return False
            expected_old = int(match.group(2) or "1")
            expected_new = int(match.group(4) or "1")
            seen_old = seen_new = 0
            hunk_has_context = False
            found_hunk = True
            continue

        if expected_old is None:
            continue
        if line.startswith(" "):
            seen_old += 1
            seen_new += 1
            hunk_has_context = True
        elif line.startswith("-"):
            seen_old += 1
        elif line.startswith("+"):
            seen_new += 1
        elif line.startswith(chr(92)):
            continue
        elif line == "":
            continue
        else:
            return False

        if seen_old > expected_old or seen_new > expected_new:
            return False

    return found_hunk and finish_hunk()


checks = {
    "obsolete SAF implementation files and prototypes are removed": (
        all(not (ROOT / path).exists() for path in [
            "android-dotnet/SafAwareFileSystem.cs",
            "android-dotnet/SafHttpBridge.cs",
            "android-dotnet/SafLibraryRegistry.cs",
            "android-dotnet/SafSeekableStream.cs",
            "engine/adapters/Libraries/KiwaFishLibraryService.cs",
            "engine/adapters/Storage/KiwaFishFileSystemAdapter.cs",
        ])
    ),
    "active KiwaFish source contains no SAF APIs or grants": (
        all(token not in source for source in [catalog, stream, bridge, filesystem, webview, runtime, diagnostics]
            for token in ["DocumentsContract", "ACTION_OPEN_DOCUMENT_TREE", "TakePersistableUriPermission", "SafLibraryRegistry", "SafAwareFileSystem"])
        and "SAF" not in diagnostics
    ),
    "runtime installs the remote virtual filesystem and bridge": (
        "_remoteCatalog ??= new RemoteServerCatalog" in runtime
        and "_remoteBridge ??= new RemoteHttpBridge" in runtime
        and "RemoteAwareFileSystem.Install" in runtime
        and "SafLibraryRegistry" not in runtime
        and "SafAwareFileSystem" not in runtime
        and "SafHttpBridge" not in runtime
    ),
    "remote catalog only accepts loopback HTTP and WebDAV endpoints": (
        'protocol != "http" && protocol != "webdav"' in catalog
        and 'endpoint.Scheme != Uri.UriSchemeHttp' in catalog
        and 'endpoint.DnsSafeHost != "127.0.0.1" && endpoint.DnsSafeHost != "::1"' in catalog
    ),
    "remote virtual paths reject traversal, controls and invalid server IDs": (
        'Regex.IsMatch(serverId, "^[ui]_[a-z0-9-]+$")' in catalog
        and 'part != "." && part != ".."' in catalog
        and "ch < 0x20 || ch == 0x7f" in catalog
        and "path.Contains('\\\\')" in catalog
        and "path.Contains('\\0')" in catalog
    ),
    "stopped servers remain known and provider outages abort scans": (
        "bool IsActive" in catalog
        and "if (!server.IsActive)" in catalog
        and "catch (FileNotFoundException) { return false; }" in catalog
        and "catch (IOException) { return false; }" not in catalog
        and "MethodGetEndpoint" in catalog
        and 'GetString(item, "id") != server.Id' in catalog
        and 'authorization.StartsWith("Basic "' in catalog
        and "BaseUrl = string.Empty" in catalog
        and "Authorization = null" in catalog
    ),
    "catalog uses KiwaSync IPC instead of Android DocumentsContract": (
        "content://{Authority}" in catalog
        and "listServers" in catalog
        and "PageSize = 200" in catalog
        and 'GetBoolean("has_more")' in catalog
        and "nextOffset != offset + pageEntries.Length" in catalog
        and "listChildren" in catalog
        and "statEntry" in catalog
        and "getEndpoint" in catalog
        and "DocumentsContract" not in catalog
        and "PersistedUriPermissions" not in catalog
    ),
    "range stream sends authorization only to the loopback endpoint": (
        'TryAddWithoutValidation("Authorization", authorization)' in stream
        and "new RangeHeaderValue(_position, null)" in stream
        and "AllowAutoRedirect = false" in stream
        and "UseCookies = false" in stream
        and "UseProxy = false" in stream
        and "HttpStatusCode.PartialContent" in stream
        and "contentRange?.From == _position" in stream
        and "contentRange.To == _length - 1" in stream
        and "antes del tamaño anunciado." in stream
        and "encodingValid" in stream
    ),
    "range stream reopens on seek and preserves sequential streaming": (
        "CloseResponse();" in stream
        and "Position = target;" in stream
        and "ReadAsync(buffer[..count]" in stream
        and "CanSeek => !_disposed && _length >= 0" in stream
    ),
    "native bridge is loopback-only and token-protected": (
        "new TcpListener(IPAddress.Loopback, 0)" in bridge
        and "RandomNumberGenerator.GetBytes(16)" in bridge
        and 'var prefix = $"/remote/{_token}/"' in bridge
        and "TryParseRangeHeader" in bridge
        and "Accept-Ranges: bytes" in bridge
        and "El servidor rclone terminó la respuesta antes del tamaño anunciado." in bridge
        and "responseStatus == 0" in bridge
        and "doc.MimeType.Any(ch => ch is '\\r' or '\\n')" in bridge
    ),
    "native bridge never logs Authorization values or credentials": (
        "Authorization" not in bridge
        and 'Replace(_token, "[REDACTED]"' in bridge
        and "safePathForLog" in bridge
    ),
    "diagnostics classify remote storage events without SAF-specific code": (
        "RemoteStorage" in diagnostics
        and "Remote HTTP" in diagnostics
        and "SAF" not in diagnostics
    ),
    "local Jellyfin drives remain available when KiwaSync is absent": (
        "catch (IOException ex)" in filesystem
        and "remote drives catalog unavailable" in filesystem
        and "return list;" in filesystem
    ),
    "small fast remote directory listings are always observable": (
        "remote FS entries path=" in filesystem
        and "if (recursive || timer.ElapsedMilliseconds >= 250 || results.Count >= 500)" not in filesystem
        and "remote FS stat path=" in filesystem
    ),
    "Jellyfin IFileSystem delegates virtual paths to remote catalog": (
        "ExternalStorageHooks.IsVirtualPath = RemoteServerCatalog.IsVirtualPath" in filesystem
        and "ExternalStorageHooks.DirectoryExists = provider.DirectoryExists" in filesystem
        and "ExternalStorageHooks.FileSystemDecorator = inner => new RemoteAwareFileSystem" in filesystem
        and "ExternalStorageHooks.ResolveNativeInputUrl" in filesystem
        and "ExternalStorageHooks.OpenReadStream" in filesystem
    ),
    "remote server picker and dashboard use array Length after materializing server lists": (
        "servers.Length == 0" in webview
        and "args.Which >= servers.Length" in webview
        and "servers.Length == 0" in read("android-dotnet/MainActivity.cs")
        and "servers.Count" not in webview
        and "servers.Count" not in read("android-dotnet/MainActivity.cs")
    ),
    "remote picker selects active KiwaSync roots without SAF intents or grants": (
        "GetServers(forceRefresh: true)" in webview
        and ".Where(server => server.IsActive)" in webview
        and "new RemoteMediaIdentity(server.Id, string.Empty).ToUri()" in webview
        and "BuildVirtualPath(server.Id, string.Empty)" not in webview
        and "BuildRemoteSelectionScript" in webview
        and "ACTION_OPEN_DOCUMENT_TREE" not in webview
        and "TakePersistableUriPermission" not in webview
        and "SafLibraryRegistry" not in webview
    ),
    "picker writes only into the actual Jellyfin 12.4 directory browser": (
        ".directoryPicker #txtDirectoryPickerPath" in webview
        and "target.getClientRects().length === 0" in webview
        and "target.readOnly" in webview
        and "HTMLInputElement.prototype, 'value'" in webview
        and "new Event('input', { bubbles: true })" in webview
        and "new Event('change', { bubbles: true })" in webview
    ),
    "KiwaSync package visibility is declared for Android 11+": (
        'android:name="com.aistudio.kiwasync.kwrcln"' in manifest
    ),
    "remote diagnostics patch has valid unified-diff hunk boundaries": (
        valid_unified_patch_hunks(remote_patch)
    ),
    "FFprobe patch redacts the remote bridge token and labels remote metadata": (
        "RedactRemoteBridgeToken(args)" in remote_patch
        and 'const string marker = "/remote/";' in remote_patch
        and 'primaryPath.StartsWith("/kiwafish-remote/"' in remote_patch
        and "Remote FFprobe metadata" in remote_patch
        and "RedactRemoteBridgeToken(inputArgument)" in remote_patch
        and "RedactRemoteBridgeToken(process.StartInfo.Arguments)" in remote_patch
        and "RedactRemoteBridgeToken(string.Format" in remote_patch
        and "RedactSafBridgeToken" not in remote_patch
    ),
    "native adapter creates stable Jellyfin Movie, Audio and Folder entities": (
        "RemoteLibraryHooks.GetChildren = GetChildren" in remote_library_adapter
        and "new Movie()" in remote_library_adapter
        and "new Audio()" in remote_library_adapter
        and "new Folder()" in remote_library_adapter
        and "CreateStableId(entry.Identity)" in remote_library_adapter
        and "entry.Identity.ToUri()" in remote_library_adapter
        and "RemoteLibraryHooks.GetMediaSources = GetMediaSources" in remote_library_adapter
        and "Path = identity.ToUri()" in remote_library_adapter
        and "Protocol = MediaProtocol.File" in remote_library_adapter
        and "BuildPlaybackUrl(identity.ServerId, identity.RelativePath)" in filesystem
        and "provider.OpenRead(identity)" in filesystem
        and "new FileSystemMetadata" not in remote_library_adapter
    ),
    "remote folder scan failures propagate instead of becoming empty libraries": (
        "throw new IOException" in remote_library_adapter
        and "return children;" in remote_library_adapter
        and "catch (IOException" not in remote_library_adapter
    ),
    "Jellyfin playback probes the remote Range URL rather than the opaque item identity": (
        "RemoteLibraryHooks.GetMediaSources?.Invoke(item)" in remote_library_patch
        and "AddMediaInfoWithProbe(mediaSources[0]" in remote_library_patch
        and "RemoteLibraryHooks.IsRemoteItem?.Invoke(item)" in remote_library_patch
        and "MediaStreams.Count == 0" in remote_library_patch
        and "RemoteLibraryHooks.IsRemotePath?.Invoke(source.Path) != true" in remote_library_patch
        and "RemoteLibraryHooks.IsRemoteItem?.Invoke(item) != true" in remote_library_patch
    ),
    "Jellyfin core patch adds first-class remote library enumeration hooks": (
        valid_unified_patch_hunks(remote_library_patch)
        and "RemoteLibraryHooks.cs" in remote_library_patch
        and "RemoteLibraryHooks.IsRemoteFolder?.Invoke(this)" in remote_library_patch
        and "RemoteLibraryHooks.GetChildren?.Invoke(this)" in remote_library_patch
        and "RemoteLibraryHooks.GetMediaSources" in remote_library_patch
        and "ValidateRemoteFolderPath" in remote_library_patch
        and "RemoteLibraryHooks.IsRemoteItem?.Invoke(item)" in remote_library_patch
        and "0014-first-class-remote-library-hooks.patch" in patch_script
    ),
    "patch preflight applies the generic virtual filesystem integration": (
        "0009-android-virtual-filesystem-hooks.patch" in patch_script
        and "0010-virtual-library-path-validation.patch" in patch_script
        and "0013-jellyfin-remote-media-diagnostics.patch" in patch_script
        and "RedactRemoteBridgeToken(args)" in patch_script
    ),
    "build remains manual-only and remote preflight runs before expensive setup": (
        "workflow_dispatch:" in workflow
        and "bash ./kiwafish remote-check" in workflow
        and "on:\n  push:" not in workflow
    ),
}

failed = 0
for description, passed in checks.items():
    print(f"[{'PASS' if passed else 'FAIL'}] {description}")
    failed += not passed

print(f"Remote storage contract checks: {len(checks) - failed}/{len(checks)} passed")
raise SystemExit(1 if failed else 0)
