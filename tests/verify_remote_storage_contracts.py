"""Static contracts for KiwaFish's first-class KiwaSync remote media integration."""

from pathlib import Path
import re

ROOT = Path(__file__).resolve().parents[1]


def read(path: str) -> str:
    return (ROOT / path).read_text(encoding="utf-8")


identity = read("android-dotnet/RemoteStorage/RemoteMediaIdentity.cs")
identity_resolver = read("android-dotnet/RemoteStorage/RemoteMediaIdentityResolver.cs")
playback_settings = read("android-dotnet/RemoteStorage/RemotePlaybackSettings.cs")
identity_tests = read("tests/RemoteMediaIdentityContractTests.cs")
identity_test_project = read("tests/RemoteMediaIdentity.ContractTests.csproj")
catalog = read("android-dotnet/RemoteStorage/RemoteServerCatalog.cs")
adapter = read("android-dotnet/RemoteStorage/RemoteMediaLibraryAdapter.cs")
stream_hooks = read("android-dotnet/RemoteStorage/RemoteMediaStreamHooks.cs")
stream = read("android-dotnet/RemoteStorage/RemoteHttpRangeStream.cs")
bridge = read("android-dotnet/RemoteStorage/RemoteHttpBridge.cs")
runtime = read("android-dotnet/JellyfinEmbeddedRuntime.cs")
webview = read("android-dotnet/JellyfinWebViewActivity.cs")
patch_script = read("scripts/apply-jellyfin-android-patches.sh")
adaptation_script = read("scripts/adapt-jellyfin-patches-by-sha.sh")
library_patch = read("engine/patches/0014-first-class-remote-library-hooks.patch")
stream_patch = read("engine/patches/0009-android-remote-stream-hooks.patch")
path_validation_patch = read("engine/patches/0015-remote-library-path-validation.patch")
workflow = read(".github/workflows/android-integrated-host.yml")
remote_check_script = read("kiwafish")


def valid_unified_patch_hunks(patch: str) -> bool:
    diff_paths = re.findall(r"^diff --git a/(.*?) b/(.*?)$", patch, re.MULTILINE)
    if not diff_paths or any(old_path != new_path for old_path, new_path in diff_paths):
        return False
    if len({old_path for old_path, _ in diff_paths}) != len(diff_paths):
        return False

    expected_old = expected_new = None
    seen_old = seen_new = 0
    has_context = False
    found = False

    def finish() -> bool:
        if expected_old is None:
            return True
        return (
            seen_old == expected_old
            and seen_new == expected_new
            and (has_context or expected_old == 0 or expected_new == 0)
        )

    for line in patch.splitlines():
        if line.startswith("diff --git "):
            if not finish():
                return False
            expected_old = expected_new = None
            continue

        if line.startswith("@@"):
            if not finish():
                return False
            match = re.match(r"^@@ -([0-9]+)(?:,([0-9]+))? \+([0-9]+)(?:,([0-9]+))? @@", line)
            if match is None:
                return False
            expected_old = int(match.group(2) or "1")
            expected_new = int(match.group(4) or "1")
            seen_old = seen_new = 0
            has_context = False
            found = True
            continue

        if expected_old is None:
            continue
        if line.startswith(" "):
            seen_old += 1
            seen_new += 1
            has_context = True
        elif line.startswith("-"):
            seen_old += 1
        elif line.startswith("+"):
            seen_new += 1
        elif line.startswith(chr(92)) or line == "":
            continue
        else:
            return False

        if seen_old > expected_old or seen_new > expected_new:
            return False

    return found and finish()

def patch_hunks_are_well_formed(patch: str) -> bool:
    expected_old = expected_new = None
    seen_old = seen_new = 0
    completed = True
    found = False

    def finish() -> bool:
        return expected_old is None or (seen_old == expected_old and seen_new == expected_new)

    for line in patch.splitlines():
        if line.startswith("@@"):
            if not finish():
                return False
            match = re.match(r"^@@ -[0-9]+(?:,([0-9]+))? \+[0-9]+(?:,([0-9]+))? @@", line)
            if match is None:
                return False
            expected_old = int(match.group(1) or "1")
            expected_new = int(match.group(2) or "1")
            seen_old = seen_new = 0
            completed = False
            found = True
            if expected_old == 0 and expected_new == 0:
                completed = True
            continue

        if expected_old is None:
            continue
        if completed:
            if line.startswith(" ") or line.startswith("+") or line.startswith("-"):
                if not (line.startswith("--- ") or line.startswith("+++ ")):
                    return False
            continue

        if line.startswith(" "):
            seen_old += 1
            seen_new += 1
        elif line.startswith("-"):
            seen_old += 1
        elif line.startswith("+"):
            seen_new += 1
        elif line.startswith(chr(92)):
            continue
        else:
            return False

        if seen_old > expected_old or seen_new > expected_new:
            return False
        completed = seen_old == expected_old and seen_new == expected_new

    return found and finish()


def patch_hunks_do_not_overlap(patch: str) -> bool:
    current_path = None
    previous_end = -1
    found = False
    for line in patch.splitlines():
        if line.startswith("--- "):
            current_path = line[6:] if line.startswith("--- a/") else None
            previous_end = -1
            continue
        if not line.startswith("@@"):
            continue
        match = re.match(r"^@@ -([0-9]+)(?:,([0-9]+))? \+[0-9]+(?:,[0-9]+)? @@", line)
        if match is None:
            return False
        old_start = int(match.group(1))
        old_count = int(match.group(2) or "1")
        if old_count:
            if current_path is None:
                return False
            if previous_end >= 0 and old_start < previous_end:
                return False
            previous_end = old_start + old_count
        found = True
    return found


checks = {
    "preflight and build apply the identical complete Jellyfin patch sequence": (
        re.findall(r"^\s+(00[0-9][0-9]-[^ ]+\.patch)$", patch_script, re.MULTILINE)
        == re.findall(r"^  (00[0-9][0-9]-[^ ]+\.patch)$", remote_check_script, re.MULTILINE)
        == re.findall(r"^  (00[0-9][0-9]-[^ ]+\.patch)$", adaptation_script, re.MULTILINE)
        and 'bash -n' in remote_check_script
        and 'scripts/apply-jellyfin-android-patches.sh' in remote_check_script
    ),

        "single-movie remote folders use Jellyfin's non-mixed artwork lookup": (
        "movie.IsInMixedFolder = movieDisplayName is null;" in adapter
        and "var singleVideoFolderName = videoEntries.Length == 1 ? folder.Name : null;" in adapter
        and "GetRemoteImageFiles?.Invoke(item.Path)" in read("engine/patches/0017-remote-image-sidecars.patch")
    ),
"every pinned Jellyfin patch has complete unified hunks and a final newline": (
        all(
            (lambda patch: patch.endswith("\n") and patch_hunks_are_well_formed(patch))(
                read("engine/patches/" + name)
            )
            for name in re.findall(r"^  (00[0-9][0-9]-[^ ]+\.patch)$", patch_script, re.MULTILINE)
        )
    ),

    "remote identity is an opaque canonical URI, not a synthetic filesystem path": (
        "kiwafish://remote/" in identity
        and "Convert.ToBase64String" in identity
        and "TryParse(string? value" in identity
        and "TryParseLegacyVirtualPath" in identity
        and "TryParseAny" in identity
        and "kiwafish-remote" in identity
        and "Path.GetFullPath" not in identity
        and "using System.IO;" not in identity
    ),
    "remote identity has executable behavior tests wired into manual CI": (
        "TestEmptyRoot" in identity_tests
        and "TestUnicodePath" in identity_tests
        and "TestLegacyVirtualPath" in identity_tests
        and "TestUnsafePaths" in identity_tests
        and "TargetFramework>net10.0" in identity_test_project
        and "RemoteMediaIdentity.cs" in identity_test_project
        and "dotnet run --project tests/RemoteMediaIdentity.ContractTests.csproj" in workflow
    ),
    "remote transcoding is explicitly opt-in while Direct Play remains enabled": (
        "RemotePlaybackSettings.IsTranscodingEnabled(_context)" in adapter
        and "SupportsTranscoding = false" in adapter
        and "AllowRemoteTranscoding" in library_patch
        and "AllowRemoteTranscoding?.Invoke() == true" in library_patch
        and "SetTranscodingEnabled" in playback_settings
        and "GetBoolean(AllowTranscodingKey, false)" in playback_settings
        and "Permitir transcodificación remota" in read("android-dotnet/MainActivity.cs")
    ),
    "legacy SAF roots are migrated through the saved KiwaSync document ID without SAF access": (
        "saf-roots.json" in identity_resolver
        and "KiwaSyncDocumentsAuthority" in identity_resolver
        and "treeUri.PathSegments" in identity_resolver
        and "TryParseKiwaSyncDocumentId" in identity_resolver
        and "string.Equals(parts[0], \"r\", StringComparison.Ordinal)" in identity_resolver
        and "string.Equals(parts[0], \"p\", StringComparison.Ordinal)" in identity_resolver
        and "ComputeLegacyRootId(treeUriString)" in identity_resolver
        and "ContentResolver" not in identity_resolver
        and "PersistedUriPermissions" not in identity_resolver
        and "OpenDocument" not in identity_resolver
        and "DocumentsContract" not in identity_resolver
        and "Android.Provider" not in identity_resolver
        and "RemoteMediaIdentity.TryParseAny(path, out identity)" in identity_resolver
        and "IsRemoteLocator(string? path)" in identity_resolver
        and "IsLegacySafLocator(string? path)" in identity_resolver
        and "LegacySafRootPrefix" in identity_resolver
        and "RemoteMediaIdentityResolver" in stream_hooks
        and "_remoteLibraryAdapter.IdentityResolver" in runtime
    ),
    "remote identity rejects traversal, control characters and invalid source IDs": (
        'ServerIdPattern = new("^[ui]_[a-z0-9-]+$"' in identity
        and 'segment is "." or ".."' in identity
        and "ch < 0x20 || ch == 0x7f" in identity
        and "new UTF8Encoding(false, true)" in identity
    ),
    "remote catalogue is independent of the retired virtual path scheme": (
        "RemoteServerCatalog : IRemoteMediaCatalog" in catalog
        and "GetSources(bool forceRefresh = false)" in catalog
        and "GetChildren(" in catalog
        and "GetEntry(" in catalog
        and "OpenRead(" in catalog
        and "VirtualRootPrefix" not in catalog
        and "BuildVirtualPath" not in catalog
        and "IsVirtualPath" not in catalog
    ),
    "KiwaSync catalogue uses IPC pagination and validates returned entries": (
        "content://{Authority}" in catalog
        and "MethodListChildren = \"listChildren\"" in catalog
        and "MethodStat = \"statEntry\"" in catalog
        and "PageSize = 200" in catalog
        and 'GetBoolean("has_more")' in catalog
        and "nextOffset != offset + pageEntries.Length" in catalog
        and "IsDirectChild(relativePath, entry.RelativePath)" in catalog
        and "metadatos de otra entrada remota" in catalog
        and "ValidateRelativePath(relativePath)" in catalog
        and "entry.Name" in catalog
    ),
    "KiwaSync endpoints and credentials are resolved only for active stream reads": (
        "MethodGetEndpoint = \"getEndpoint\"" in catalog
        and "if (!server.IsActive)" in catalog
        and 'endpoint.Scheme != Uri.UriSchemeHttp' in catalog
        and 'endpoint.DnsSafeHost != "127.0.0.1" && endpoint.DnsSafeHost != "::1"' in catalog
        and 'authorization.StartsWith("Basic "' in catalog
        and "Authorization = null" in catalog
        and "BaseUrl = string.Empty" in catalog
    ),
    "remote catalogue failures remain I/O errors instead of empty directories": (
        "throw new IOException" in catalog
        and "catch (IOException) { return false; }" not in catalog
        and "Provider outages must remain I/O errors" in identity
    ),
    "adapter creates stable native Jellyfin Movie, Audio and Folder items": (
        "new Movie()" in adapter
        and "new Audio()" in adapter
        and "new Folder()" in adapter
        and "CreateStableId(entry.Identity)" in adapter
        and "item.Path = entry.Identity.ToUri()" in adapter
        and "item.Size = entry.Size.Value" in adapter
        and "DateTime.UnixEpoch" in adapter
        and "movie.IsInMixedFolder = movieDisplayName is null;" in adapter
        and "VideoType.Iso" in adapter
        and "VideoType.VideoFile" in adapter
        and "singleVideoFolderName" in adapter
        and "movieDisplayName ?? Path.GetFileNameWithoutExtension" in adapter
        and "ShouldIncludeEntry(collectionFolder, entry)" in adapter
        and "IgnoredDirectoryNames.Contains(entry.Name)" in adapter
        and "entry.Name.StartsWith(\".\", StringComparison.Ordinal)" in adapter
        and "BaseItem.LibraryManager.GetContentType(folder).ToString()" in adapter
    ),
    "Jellyfin directory picker browses remote folders through the catalogue": (
        "RemoteLibraryHooks.GetDirectoryContents" in library_patch
        and "RemoteLibraryHooks.GetParentPath" in library_patch
        and "GetDirectoryContents?.Invoke(path, includeFiles, includeDirectories)" in path_validation_patch
        and "GetParentPath?.Invoke(path)" in path_validation_patch
        and "private IReadOnlyList<FileSystemEntryInfo> GetDirectoryContents" in adapter
        and "private string? GetParentPath" in adapter
        and "new FileSystemEntryInfo(" in adapter
    ),
    "remote CollectionFolder roots enumerate their configured remote path infos": (
        "IsRemoteCollectionFolder = IsRemoteCollectionFolder" in adapter
        and "collectionFolder.GetLibraryOptions().PathInfos" in adapter
        and "_catalog.GetChildren(rootIdentity)" in adapter
        and "catch (IOException ex)" in adapter
        and "cachedItemsPreserved={cached.Length}" in adapter
        and "return _identityResolver.IsLegacySafLocator(item.Path)" in adapter
        and "combined.GroupBy(item => item.Id)" in adapter
        and "GetTopLevelRemoteRoots(collectionFolder)" in adapter
        and "SaveLibraryOptions(folder.Path, options)" in adapter
        and "_identityResolver.TryParse(pathInfo.Path, out identity)" in adapter
        and "return paths.Length > 0 && paths.Any(path => _identityResolver.IsRemoteLocator(path.Path))" in adapter
        and "a collection contains both local and remote roots" in adapter
        and "A saved KiwaSync source could not be migrated" in adapter
        and "root.RelativePath.StartsWith(other.RelativePath + \"/\", StringComparison.Ordinal)" in adapter
        and "RemoteLibraryHooks.GetChildren = GetChildren" in adapter
        and "IRemoteMediaCatalog _catalog" in adapter
        and "RemoteServerCatalog" not in adapter
        and "IRemoteMediaCatalog catalog" in stream_hooks
    ),
    "remote media sources retain opaque IDs and use Jellyfin's normal playback pipeline": (
        "Path = identity.ToUri()" in adapter
        and "Protocol = MediaProtocol.File" in adapter
        and "Type = MediaSourceType.Default" in adapter
        and "SupportsDirectPlay = true" in adapter
        and "SupportsDirectStream = true" in adapter
        and "SupportsTranscoding = false" in adapter
        and "RemoteLibraryHooks.GetMediaSources = GetMediaSources" in adapter
    ),
    "stream hooks open remote identities directly and resolve FFmpeg inputs to Range URLs": (
        "ExternalStorageHooks.OpenReadStream = path" in stream_hooks
        and "catalog.OpenRead(identity)" in stream_hooks
        and "identityResolver.TryParse(path, out var identity)" in stream_hooks
        and stream_hooks.count("identityResolver.TryParse(path, out var identity)") == 2
        and "ExternalStorageHooks.ResolveNativeInputUrl = path" in stream_hooks
        and "bridge.BuildPlaybackUrl(identity.ServerId, identity.RelativePath)" in stream_hooks
        and "RemoteAwareFileSystem" not in stream_hooks
        and "FileSystemDecorator" not in stream_hooks
    ),
    "remote media can generate Jellyfin video thumbnails after probing": (
        "MediaBrowser.Providers/MediaInfo/VideoImageProvider.cs" in library_patch
        and "RemoteLibraryHooks.IsRemoteItem?.Invoke(item) != true" in library_patch
        and "MediaBrowser.Providers/MediaInfo/AudioImageProvider.cs" in library_patch
        and "MediaBrowser.Providers/MediaInfo/EmbeddedImageProvider.cs" in library_patch
        and "SupportsDirectPlay = true" in adapter
        and "Path = identity.ToUri()" in adapter
    ),
    "remote FFprobe and video thumbnail inputs force the stream-hook protocol": (
        "MediaBrowser.Providers/MediaInfo/FFProbeVideoInfo.cs" in library_patch
        and "MediaBrowser.Providers/MediaInfo/AudioFileProber.cs" in library_patch
        and "protocol = MediaProtocol.File" in library_patch
        and "Protocol = MediaBrowser.Controller.Entities.RemoteLibraryHooks.IsRemoteItem?.Invoke(item) == true" in library_patch
    ),
    "remote FFprobe runs during initial library metadata refresh": (
        "RemoteLibraryHooks.IsRemoteItem?.Invoke(item) != true" in library_patch
        and library_patch.count("EnableRemoteContentProbe && !item.IsFileProtocol && MediaBrowser.Controller.Entities.RemoteLibraryHooks.IsRemoteItem?.Invoke(item) != true") == 2
        and "|| (!item.IsFileProtocol && MediaBrowser.Controller.Entities.RemoteLibraryHooks.IsRemoteItem?.Invoke(item) != true)" in library_patch
    ),
    "FFmpeg Range bridge resolves opaque identities without virtual paths": (
        "new RemoteMediaIdentity(serverId, relativePath)" in bridge
        and "_provider.GetEntry(identity)" in bridge
        and "_provider.OpenRead(identity)" in bridge
        and "RemoteServerCatalog.VirtualRootPrefix" not in bridge
        and "_provider.ResolveDocument(" not in bridge
        and "new RemoteHttpRangeStream(_provider.FindServer" not in bridge
    ),
    "Range transport supports seeking and authenticated KiwaSync reads": (
        "new RangeHeaderValue(_position, null)" in stream
        and "AllowAutoRedirect = false" in stream
        and "UseCookies = false" in stream
        and "UseProxy = false" in stream
        and "HttpStatusCode.PartialContent" in stream
        and "contentRange?.From == _position" in stream
        and "contentRange.To == _length - 1" in stream
        and 'string.Equals(contentRange?.Unit, "bytes", StringComparison.OrdinalIgnoreCase)' in stream
        and "contentRange.Length == _length" in stream
        and "contentLengthValid" in stream
        and 'TryAddWithoutValidation("Authorization", authorization)' in stream
        and "Position = target;" in stream
    ),
    "runtime registers remote library and stream adapters before Jellyfin starts": (
        "_remoteLibraryAdapter.Register()" in runtime
        and "RemoteMediaStreamHooks.Install" in runtime
        and "RemoteMediaStreamHooks.Uninstall()" in runtime
        and "_remoteLibraryAdapter?.Unregister()" in runtime
        and "RemoteAwareFileSystem" not in runtime
        and "RemoteLibraryHooks" in adapter
        and "Program.RunEmbeddedAsync(args, token)" in runtime
    ),
    "native picker submits opaque source identities rather than virtual paths": (
        "new RemoteMediaIdentity(server.Id, string.Empty).ToUri()" in webview
        and "BuildVirtualPath" not in webview
        and "VirtualRootPrefix" not in webview
        and "ACTION_OPEN_DOCUMENT_TREE" not in webview
        and "TakePersistableUriPermission" not in webview
        and "txtDirectoryPickerPath" in webview
    ),
    "Jellyfin core patch integrates Folder, CollectionFolder, metadata and playback": (
        valid_unified_patch_hunks(library_patch)
        and "RemoteLibraryHooks.IsRemoteFolder?.Invoke(this)" in library_patch
        and "RemoteLibraryHooks.IsRemoteCollectionFolder?.Invoke(collectionFolder) == true" in library_patch
        and "item is CollectionFolder collectionFolder" in library_patch
        and "RemoteLibraryHooks.IsRemoteCollectionFolder?.Invoke(this)" in library_patch
        and "RemoteLibraryHooks.GetChildren?.Invoke(this)" in library_patch
        and "PhysicalFolderIds = Array.Empty<Guid>()" in library_patch
        and "PhysicalLocationsList = Array.Empty<string>()" in library_patch
        and "GetPhysicalFolders(true).SelectMany(c => c.Children).Any()" in library_patch
        and "GetCachedChildren().Concat(GetPhysicalFolders(true).SelectMany(c => c.Children))" in library_patch
        and "RemoteLibraryHooks.GetMediaSources?.Invoke(item)" in library_patch
        and "AddMediaInfoWithProbe(mediaSources[0]" in library_patch
        and "RemoteLibraryHooks.IsRemoteItem?.Invoke(item) != true" in library_patch
    ),
    "stream-only upstream patch has no virtual filesystem or IFileSystem decorator": (
        valid_unified_patch_hunks(stream_patch)
        and "ResolveNativeInputUrl" in stream_patch
        and "OpenReadStream" in stream_patch
        and "IsVirtualPath" not in stream_patch
        and "DirectoryExists" not in stream_patch
        and "FileSystemDecorator" not in stream_patch
        and "ApplicationHost.cs" not in stream_patch
        and "EnvironmentController.cs" not in stream_patch
    ),
    "remote library path patch validates catalogue roots and avoids local shortcuts": (
        valid_unified_patch_hunks(path_validation_patch)
        and "RemoteLibraryHooks.ValidateRemoteFolderPath" in path_validation_patch
        and "Jellyfin.Api/Controllers/EnvironmentController.cs" in path_validation_patch
        and "RemoteLibraryHooks.IsRemotePath?.Invoke(validatePathDto.Path)" in library_patch
        and "CreateShortcut(virtualFolderPath, pathInfo)" in path_validation_patch
        and "IsRemotePath?.Invoke(path) != true" in path_validation_patch
        and "Remote and local media paths cannot be mixed in one Jellyfin library." in path_validation_patch
        and "SyncLibraryOptionsToLocations(virtualFolderPath, libraryOptions)" in path_validation_patch
    ),
    "patch pipeline excludes obsolete virtual validation and applies native remote contracts": (
        "0010-virtual-library-path-validation.patch" not in patch_script
        and "0012-jellyfin-unknown-file-length-contract.patch" not in patch_script
        and "0009-android-remote-stream-hooks.patch" in patch_script
        and "0014-first-class-remote-library-hooks.patch" in patch_script
        and "0015-remote-library-path-validation.patch" in patch_script
        and "RemoteLibraryHooks.IsRemoteCollectionFolder?.Invoke(this)" in patch_script
        and "ExternalStorageHooks.FileSystemDecorator" in patch_script
    ),
    "obsolete virtual filesystem adapter is absent from the application": (
        not (ROOT / "android-dotnet/RemoteStorage/RemoteAwareFileSystem.cs").exists()
        and "VirtualRootPrefix" not in catalog
        and "BuildVirtualPath" not in catalog
    ),
    "Jellyfin version adaptation uses the pinned base and a three-way merge": (
        "git worktree add --detach" in adaptation_script
        and '["repositories"]["jellyfin"]["commitSha"]' in adaptation_script
        and "apply --3way --index" in adaptation_script
        and "TARGET_SHA" in adaptation_script
        and "upstream/LOCK.json ni se lanzó ninguna compilación" in adaptation_script
        and "adapt-jellyfin-patches-by-sha.sh" in read("kiwafish")
    ),
    "build workflow remains manual-only": (
        "workflow_dispatch:" in workflow
        and "on:\n  push:" not in workflow
    ),
    "SHA adaptation preserves NFO, artwork, subtitle and remote encoder contracts": (
        "0016-remote-nfo-sidecar-support.patch" in adaptation_script
        and "0017-remote-image-sidecars.patch" in adaptation_script
        and "0018-remote-external-subtitles.patch" in adaptation_script
        and "0019-remote-media-encoder-inputs.patch" in adaptation_script
        and "GetRemoteNfoFile" in adaptation_script
        and "GetRemoteImageFiles?.Invoke(item.Path)" in adaptation_script
        and "GetDirectoryContents?.Invoke(parentPath, true, false)" in adaptation_script
        and "ExternalStorageHooks.ResolveNativeInputUrl?.Invoke(inputFile)" in adaptation_script
    ),
}


checks["remote NFO sidecars reuse Jellyfin's upstream Kodi parser with a bounded private cache"] = (
    "RemoteLibraryHooks.GetRemoteNfoFile = GetRemoteNfoFile" in adapter
    and "RemoteLibraryHooks.MaterializeRemoteSidecar = MaterializeRemoteSidecar" in adapter
    and "isNfo ? 4L * 1024 * 1024" in adapter
    and "0016-remote-nfo-sidecar-support.patch" in patch_script
    and "GetRemoteNfoFile" in read("engine/patches/0016-remote-nfo-sidecar-support.patch")
    and "MaterializeRemoteSidecar" in read("engine/patches/0016-remote-nfo-sidecar-support.patch")
)

checks["remote movies use Jellyfin's filename parser and preserve provider IDs from source paths"] = (
    "BaseItem.LibraryManager.ParseName(movie.Name)" in adapter
    and "movie.ProductionYear ??= parsed.Year" in adapter
    and "MetadataProvider.Tmdb" in adapter
    and "MetadataProvider.Tvdb" in adapter
    and "MetadataProvider.Imdb" in adapter
    and 'ExtractPathAttribute(movie.Name, "tmdbid")' in adapter
    and 'ExtractPathAttribute(mediaFileName, "tmdbid")' in adapter
    and 'ExtractPathAttribute(identity.RelativePath, "imdbid")' in adapter
    and "ApplyMovieLookupIdentity(movie, entry.Identity, entry.Name)" in adapter
)

checks["remote sidecar artwork is visible to Jellyfin LocalImageProvider"] = (
    "GetRemoteImageFiles = GetRemoteImageFiles" in adapter
    and "GetRemoteFileNameWithoutExtension = GetRemoteFileNameWithoutExtension" in adapter
    and "IsRemoteItemInMixedFolder = IsRemoteItemInMixedFolder" in adapter
    and "20L * 1024 * 1024" in adapter
    and "new FileInfo(cachedPath)" in adapter
    and "Length = cachedFile.Length" in adapter
    and "Path.GetFileName(identity.RelativePath)" in adapter
    and "0017-remote-image-sidecars.patch" in patch_script
    and "RemoteLibraryHooks.IsRemoteItem?.Invoke(item) == true" in read("engine/patches/0017-remote-image-sidecars.patch")
    and "GetRemoteImageFiles?.Invoke(item.Path)" in read("engine/patches/0017-remote-image-sidecars.patch")
    and "GetFileNameWithoutExtension(item)" in read("engine/patches/0017-remote-image-sidecars.patch")
    and "IsRemoteItemInMixedFolder" in read("engine/patches/0017-remote-image-sidecars.patch")
)

checks["remote external subtitle sidecars are resolved through the KiwaSync catalogue"] = (
    "0018-remote-external-subtitles.patch" in patch_script
    and "GetDirectoryContents?.Invoke(parentPath, true, false)" in read("engine/patches/0018-remote-external-subtitles.patch")
    and "externalPathInfo.Path = entry.Path" in read("engine/patches/0018-remote-external-subtitles.patch")
    and "idxNames.IntersectWith(subNames)" in read("engine/patches/0018-remote-external-subtitles.patch")
    and "extension.Equals(\".idx\"" in read("engine/patches/0018-remote-external-subtitles.patch")
    and "RemoteLibraryHooks.IsRemoteItem?.Invoke(video) != true" in read("engine/patches/0018-remote-external-subtitles.patch")
)

checks["loopback Range bridge bounds clients, times out headers and drains sockets on shutdown"] = (
    "MaxConcurrentClients = 8" in bridge
    and "HeaderTimeout = TimeSpan.FromSeconds(5)" in bridge
    and "_clientSlots.Wait(0)" in bridge
    and "headerTimeout.CancelAfter(HeaderTimeout)" in bridge
    and "_acceptLoop.GetAwaiter().GetResult()" in bridge
    and "Task.WhenAll(pending).GetAwaiter().GetResult()" in bridge
    and "remoteStream.CanSeek ? remoteStream.Length" in bridge
    and "Task.Run(() => HandleClientAsync(client, token))" not in bridge
)

checks["remote directory listings use a short bounded cache shared by sidecar lookups"] = (
    "DirectoryCacheLifetime = TimeSpan.FromSeconds(3)" in catalog
    and "_directoryCache.TryGetValue(cacheKey" in catalog
    and "_directoryCache.Count > 512" in catalog
    and "_directoryCache.Clear()" in catalog
)

checks["remote NFO refresh notices sidecar timestamp changes without a one-minute blind spot"] = (
    "file.LastWriteTimeUtc > item.DateLastSaved.AddSeconds(1)" in read("engine/patches/0016-remote-nfo-sidecar-support.patch")
    and "TimeSpan.FromMinutes(1)" not in read("engine/patches/0016-remote-nfo-sidecar-support.patch")
)
checks["remote sidecar lookups fail soft while the source is offline"] = (
    "catch (IOException) { return null; }" in adapter
    and "catch (IOException) { return []; }" in adapter
    and "catch (IOException) { return true; }" in adapter
)

checks["FFmpeg and FFprobe resolve opaque media locators to the loopback Range bridge"] = (
    "0019-remote-media-encoder-inputs.patch" in patch_script
    and "ExternalStorageHooks.ResolveNativeInputUrl?.Invoke(inputFile)" in read("engine/patches/0019-remote-media-encoder-inputs.patch")
    and "MediaProtocol.Http" in read("engine/patches/0019-remote-media-encoder-inputs.patch")
    and "GetInputPathArgument" in read("engine/patches/0019-remote-media-encoder-inputs.patch")
)
checks["Jellyfin's embedded, generated-video and audio image providers accept remote media"] = (
    read("engine/patches/0014-first-class-remote-library-hooks.patch").count("RemoteLibraryHooks.IsRemoteItem?.Invoke(item) != true") >= 3
)


patch_series_names = re.findall(
    r"^  (00[0-9][0-9]-[^ ]+\.patch)$",
    patch_script,
    re.MULTILINE,
)
patch_series_ledger = read("engine/patches/PATCH-SERIES.md")
checks["patch ledger matches apply order and every patch has non-overlapping hunks"] = (
    re.findall(r"^\|\s*(00[0-9][0-9])\s*\|", patch_series_ledger, re.MULTILINE)
    == [name[:4] for name in patch_series_names]
    and all(
        read("engine/patches/" + name).endswith("\n")
        and patch_hunks_are_well_formed(read("engine/patches/" + name))
        and patch_hunks_do_not_overlap(read("engine/patches/" + name))
        for name in patch_series_names
    )
)

checks["remote NFO, artwork, subtitle and encoder patches have valid unified hunks"] = all(
    valid_unified_patch_hunks(read(path))
    for path in (
        "engine/patches/0016-remote-nfo-sidecar-support.patch",
        "engine/patches/0017-remote-image-sidecars.patch",
        "engine/patches/0018-remote-external-subtitles.patch",
        "engine/patches/0019-remote-media-encoder-inputs.patch",
    )
)

checks["nested remote folders preserve cached children on IPC/offline failures but remove missing folders"] = (
    "catch (FileNotFoundException ex)" in adapter
    and "catch (IOException ex)" in adapter
    and "return folder.Children.ToArray();" in adapter
    and "directory removed" in adapter
)
checks["remote catalog distinguishes a removed/non-directory root from an unavailable server"] = (
    "throw new FileNotFoundException(\"El directorio remoto ya no existe" in catalog
)

failed = 0
for description, passed in checks.items():
    print(f"[{'PASS' if passed else 'FAIL'}] {description}")
    failed += not passed

print(f"Remote media contract checks: {len(checks) - failed}/{len(checks)} passed")
raise SystemExit(1 if failed else 0)
