#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
UPSTREAM_DIR="${ROOT_DIR}/upstream/jellyfin"
LOCK_FILE="${ROOT_DIR}/upstream/LOCK.json"

test -e "${UPSTREAM_DIR}/.git"
test -f "${LOCK_FILE}"

expected="$(python3 - "${LOCK_FILE}" <<'PY'
import json, sys
data = json.load(open(sys.argv[1], encoding="utf-8"))
print(data["repositories"]["jellyfin"]["commitSha"])
PY
)"
actual="$(git -C "${UPSTREAM_DIR}" rev-parse HEAD)"
if [[ "${actual}" != "${expected}" ]]; then
  echo "Pinned Jellyfin SHA mismatch: actual=${actual} expected=${expected}" >&2
  exit 1
fi

WEB_DIR="${ROOT_DIR}/upstream/jellyfin-web"
expected_web="$(python3 - "${LOCK_FILE}" <<'PY'
import json, sys
data = json.load(open(sys.argv[1], encoding="utf-8"))
print(data["repositories"]["jellyfin-web"]["commitSha"])
PY
)"
actual_web="$(git -C "${WEB_DIR}" rev-parse HEAD)"
if [[ "${actual_web}" != "${expected_web}" ]]; then
  echo "Pinned Jellyfin Web SHA mismatch: actual=${actual_web} expected=${expected_web}" >&2
  exit 1
fi
expected_web_version="$(python3 - "${LOCK_FILE}" <<'PY'
import json, sys
data = json.load(open(sys.argv[1], encoding="utf-8"))
print(data["repositories"]["jellyfin-web"]["expectedPackageVersion"])
PY
)"
actual_web_version="$(python3 - "${WEB_DIR}/package.json" <<'PY'
import json, sys
print(json.load(open(sys.argv[1], encoding="utf-8"))["version"])
PY
)"
if [[ "${actual_web_version}" != "${expected_web_version}" ]]; then
  echo "Jellyfin Web package version mismatch: actual=${actual_web_version} expected=${expected_web_version}" >&2
  exit 1
fi

test -f "${UPSTREAM_DIR}/LICENSE"
test -f "${UPSTREAM_DIR}/Jellyfin.sln"
# The native remote picker targets this exact Jellyfin Web 12.4 directory picker field.
web_directory_browser="${WEB_DIR}/src/components/directorybrowser/directorybrowser.js"
grep -Fq 'id="txtDirectoryPickerPath"' "${web_directory_browser}"
grep -Fq "dlg.classList.add('directoryPicker')" "${web_directory_browser}"
grep -Fq "txtDirectoryPickerPath.id === 'txtDirectoryPickerPath'" "${web_directory_browser}"
echo "Verified Jellyfin Server ${actual} and Web ${actual_web} (${actual_web_version}) plus remote picker DOM contract."

patches=(
  0002-embedded-host-lifecycle.patch
  0003-android-server-setup-template.patch
  0004-embedded-startup-diagnostics.patch
  0005-embedded-jellyfin-identity.patch
  0006-android-host-lifetime.patch
  0007-stop-embedded-setup-server.patch
  0008-android-ffprobe-library-prefix.patch
  0009-android-remote-stream-hooks.patch
  0011-android-serilog-assembly-resolution.patch
  0013-jellyfin-remote-media-diagnostics.patch
  0014-first-class-remote-library-hooks.patch
  0015-remote-library-path-validation.patch
  0016-remote-nfo-sidecar-support.patch
  0017-remote-image-sidecars.patch
  0018-remote-external-subtitles.patch
  0019-remote-media-encoder-inputs.patch
  0020-remote-image-provider-support.patch
)

for patch in "${patches[@]}"; do
  file="${ROOT_DIR}/engine/patches/${patch}"
  test -s "${file}"
  echo "Checking ${patch}"
  git -C "${UPSTREAM_DIR}" apply --check "${file}"
  git -C "${UPSTREAM_DIR}" apply "${file}"
  echo "Applied ${patch}"
done

python3 "${ROOT_DIR}/scripts/prepare-jellyfin-android.py" "${UPSTREAM_DIR}"

grep -Fq 'typeof(Program).Assembly.GetName().Version!.ToString(3)' "${UPSTREAM_DIR}/Jellyfin.Server/Program.cs"
grep -Fq 'public string ApplicationProductName { get; } = "Jellyfin";' "${UPSTREAM_DIR}/Emby.Server.Implementations/ApplicationHost.cs"
grep -Fq 'typeof(JellyfinMigrationService).Assembly.GetName().Version!.ToString()' "${UPSTREAM_DIR}/Jellyfin.Server/Migrations/JellyfinMigrationService.cs"
grep -Fq 'internal sealed class EmbeddedHostLifetime : IHostLifetime' "${UPSTREAM_DIR}/Jellyfin.Server/Program.cs"
grep -Fq 'await _embeddedStopRegistration.DisposeAsync().ConfigureAwait(false);' "${UPSTREAM_DIR}/Jellyfin.Server/Program.cs"
if grep -Fq '_embeddedStopRegistration.Dispose();' "${UPSTREAM_DIR}/Jellyfin.Server/Program.cs"; then
  echo "Embedded cancellation registration still uses blocking Dispose()." >&2
  exit 1
fi
grep -Fq 'JELLYFIN_SERVER_SETUP_TEMPLATE' "${UPSTREAM_DIR}/Jellyfin.Server/ServerSetupApp/SetupServer.cs"
grep -Fq 'RequestStop()' "${UPSTREAM_DIR}/Jellyfin.Server/ServerSetupApp/SetupServer.cs"
grep -Fq 'HostDefaults.ApplicationKey' "${UPSTREAM_DIR}/Jellyfin.Server/Program.cs"
grep -Fq 'HostDefaults.ApplicationKey' "${UPSTREAM_DIR}/Jellyfin.Server/ServerSetupApp/SetupServer.cs"
grep -Fq 'services.AddSingleton<IHostLifetime, EmbeddedHostLifetime>();' "${UPSTREAM_DIR}/Jellyfin.Server/Program.cs"
grep -Fq 'FfprobePathRegex().Replace(_ffmpegPath, "libffprobe$1")' "${UPSTREAM_DIR}/MediaBrowser.MediaEncoding/Encoder/MediaEncoder.cs"
grep -Fq 'ExternalStorageHooks.ResolveNativeInputUrl' "${UPSTREAM_DIR}/MediaBrowser.MediaEncoding/Encoder/EncodingUtils.cs"
grep -Fq 'ExternalStorageHooks.ResolveNativeInputUrl?.Invoke(inputFile)' "${UPSTREAM_DIR}/MediaBrowser.MediaEncoding/Encoder/MediaEncoder.cs"
grep -Fq 'MediaProtocol.Http' "${UPSTREAM_DIR}/MediaBrowser.MediaEncoding/Encoder/MediaEncoder.cs"
grep -Fq 'ExternalStorageHooks.OpenReadStream' "${UPSTREAM_DIR}/Jellyfin.Api/Helpers/FileStreamResponseHelpers.cs"
grep -Fq 'serv.AddSingleton<IHostLifetime, Jellyfin.Server.EmbeddedHostLifetime>();' "${UPSTREAM_DIR}/Jellyfin.Server/ServerSetupApp/SetupServer.cs"
grep -Fq 'CreateAndroidConfigurationReaderOptions()' "${UPSTREAM_DIR}/Jellyfin.Server/Helpers/StartupHelpers.cs"
grep -Fq 'new ConfigurationReaderOptions(configurationAssemblies)' "${UPSTREAM_DIR}/Jellyfin.Server/Helpers/StartupHelpers.cs"
# Remote-provider I/O failures must abort Jellyfin's folder reconciliation before existing children are mutated.
# Remote-provider IOException must abort enumeration before Jellyfin mutates a
# temporarily unavailable KiwaSync server from being interpreted as an empty library.
folder_source="${UPSTREAM_DIR}/MediaBrowser.Controller/Entities/Folder.cs"
grep -Fq 'Finish enumeration before mutating the library' "${folder_source}"
grep -Fq 'GetNonCachedChildren(directoryService).ToArray()' "${folder_source}"
grep -Fq 'catch (IOException ex)' "${folder_source}"
grep -Fq 'RemoteLibraryHooks.IsRemoteFolder?.Invoke(this)' "${folder_source}"
grep -Fq 'RemoteLibraryHooks.GetChildren?.Invoke(this)' "${folder_source}"
grep -Fq 'RemoteLibraryHooks.IsRemoteCollectionFolder?.Invoke(collectionFolder) == true' "${folder_source}"
grep -Fq 'RemoteLibraryHooks.GetRemoteNfoFile' "${UPSTREAM_DIR}/MediaBrowser.XbmcMetadata/Providers/BaseVideoNfoProvider.cs"
grep -Fq 'MaterializeRemoteSidecar' "${UPSTREAM_DIR}/MediaBrowser.XbmcMetadata/Providers/BaseNfoProvider.cs"
grep -Fq 'RemoteLibraryHooks.IsRemoteItem?.Invoke(item) == true' "${UPSTREAM_DIR}/MediaBrowser.LocalMetadata/Images/LocalImageProvider.cs"
grep -Fq 'GetRemoteImageFiles?.Invoke(item.Path)' "${UPSTREAM_DIR}/MediaBrowser.LocalMetadata/Images/LocalImageProvider.cs"
grep -Fq 'GetRemoteFileNameWithoutExtension?.Invoke(item.Path)' "${UPSTREAM_DIR}/MediaBrowser.LocalMetadata/Images/LocalImageProvider.cs"
grep -Fq 'IsRemoteItemInMixedFolder?.Invoke(item.Path)' "${UPSTREAM_DIR}/MediaBrowser.LocalMetadata/Images/LocalImageProvider.cs"
grep -Fq 'GetDirectoryContents?.Invoke(parentPath, true, false)' "${UPSTREAM_DIR}/MediaBrowser.Providers/MediaInfo/MediaInfoResolver.cs"
grep -Fq 'externalPathInfo.Path = entry.Path' "${UPSTREAM_DIR}/MediaBrowser.Providers/MediaInfo/MediaInfoResolver.cs"
grep -Fq 'IgnoredDirectoryNames.Contains(entry.Name)' "${ROOT_DIR}/android-dotnet/RemoteStorage/RemoteMediaLibraryAdapter.cs"
grep -Fq 'RemoteLibraryHooks.IsRemotePath?.Invoke(validatePathDto.Path)' "${UPSTREAM_DIR}/Jellyfin.Api/Controllers/EnvironmentController.cs"
grep -Fq 'RemoteLibraryHooks.GetDirectoryContents?.Invoke(path, includeFiles, includeDirectories)' "${UPSTREAM_DIR}/Jellyfin.Api/Controllers/EnvironmentController.cs"
grep -Fq 'RemoteLibraryHooks.GetParentPath?.Invoke(path)' "${UPSTREAM_DIR}/Jellyfin.Api/Controllers/EnvironmentController.cs"
grep -Fq 'RemoteLibraryHooks.ValidateRemoteFolderPath?.Invoke(validatePathDto.Path)' "${UPSTREAM_DIR}/Jellyfin.Api/Controllers/EnvironmentController.cs"
grep -Fq 'RemoteLibraryHooks.ValidateRemoteFolderPath?.Invoke(i.Path)' "${UPSTREAM_DIR}/Emby.Server.Implementations/Library/LibraryManager.cs"
grep -Fq 'Remote and local media paths cannot be mixed in one Jellyfin library.' "${UPSTREAM_DIR}/Emby.Server.Implementations/Library/LibraryManager.cs"
grep -Fq 'RemoteLibraryHooks.IsRemotePath?.Invoke(path) != true' "${UPSTREAM_DIR}/Emby.Server.Implementations/Library/LibraryManager.cs"
grep -Fq 'RemoteLibraryHooks.GetChildren?.Invoke(this)' "${UPSTREAM_DIR}/MediaBrowser.Controller/Entities/CollectionFolder.cs"
grep -Fq 'RemoteLibraryHooks.IsRemoteCollectionFolder?.Invoke(this)' "${UPSTREAM_DIR}/MediaBrowser.Controller/Entities/CollectionFolder.cs"
grep -Fq 'RemoteLibraryHooks.IsRemoteItem?.Invoke(item)' "${folder_source}"
grep -Fq 'item is CollectionFolder collectionFolder' "${folder_source}"
grep -Fq 'public static class RemoteLibraryHooks' "${UPSTREAM_DIR}/MediaBrowser.Controller/Entities/RemoteLibraryHooks.cs"
grep -Fq 'GetDirectoryContents' "${UPSTREAM_DIR}/MediaBrowser.Controller/Entities/RemoteLibraryHooks.cs"
grep -Fq 'GetParentPath' "${UPSTREAM_DIR}/MediaBrowser.Controller/Entities/RemoteLibraryHooks.cs"
grep -Fq 'AllowRemoteTranscoding' "${UPSTREAM_DIR}/MediaBrowser.Controller/Entities/RemoteLibraryHooks.cs"
grep -Fq 'AllowRemoteTranscoding?.Invoke() == true' "${UPSTREAM_DIR}/Emby.Server.Implementations/Library/MediaSourceManager.cs"
grep -Fq 'RemoteLibraryHooks.IsRemoteItem?.Invoke(item) != true' "${UPSTREAM_DIR}/MediaBrowser.Providers/MediaInfo/ProbeProvider.cs"
grep -Fq 'RemoteLibraryHooks.IsRemoteItem?.Invoke(item) != true' "${UPSTREAM_DIR}/MediaBrowser.Providers/MediaInfo/AudioImageProvider.cs"
grep -Fq 'RemoteLibraryHooks.IsRemoteItem?.Invoke(item) != true' "${UPSTREAM_DIR}/MediaBrowser.Providers/MediaInfo/EmbeddedImageProvider.cs"
grep -Fq 'RemoteLibraryHooks.IsRemoteItem?.Invoke(item) != true' "${UPSTREAM_DIR}/MediaBrowser.Providers/MediaInfo/VideoImageProvider.cs"
grep -Fq 'RemoteLibraryHooks.IsRemoteItem?.Invoke(item) != true' "${UPSTREAM_DIR}/MediaBrowser.Providers/MediaInfo/AudioImageProvider.cs"
grep -Fq 'RemoteLibraryHooks.IsRemoteItem?.Invoke(item) != true' "${UPSTREAM_DIR}/MediaBrowser.Providers/MediaInfo/EmbeddedImageProvider.cs"
grep -Fq 'Protocol = MediaBrowser.Controller.Entities.RemoteLibraryHooks.IsRemoteItem?.Invoke(item) == true' "${UPSTREAM_DIR}/MediaBrowser.Providers/MediaInfo/EmbeddedImageProvider.cs"
  grep -Fq 'protocol = MediaProtocol.File' "${prefix}/MediaBrowser.Providers/MediaInfo/FFProbeVideoInfo.cs"
  grep -Fq 'protocol = MediaProtocol.File' "${prefix}/MediaBrowser.Providers/MediaInfo/AudioFileProber.cs"
  grep -Fq 'Protocol = MediaBrowser.Controller.Entities.RemoteLibraryHooks.IsRemoteItem?.Invoke(item) == true' "${prefix}/MediaBrowser.Providers/MediaInfo/VideoImageProvider.cs"
grep -Fq 'RemoteLibraryHooks.GetMediaSources?.Invoke(item)' "${UPSTREAM_DIR}/Emby.Server.Implementations/Library/MediaSourceManager.cs"
grep -Fq 'AddMediaInfoWithProbe(mediaSources[0]' "${UPSTREAM_DIR}/Emby.Server.Implementations/Library/MediaSourceManager.cs"
grep -Fq 'RemoteLibraryHooks.IsRemotePath?.Invoke(source.Path) != true' "${UPSTREAM_DIR}/Emby.Server.Implementations/Library/MediaSourceManager.cs"
grep -Fq 'RemoteLibraryHooks.IsRemoteItem?.Invoke(item) != true' "${UPSTREAM_DIR}/MediaBrowser.Providers/Manager/MetadataService.cs"
grep -Fq 'RedactRemoteBridgeToken(args)' "${UPSTREAM_DIR}/MediaBrowser.MediaEncoding/Encoder/MediaEncoder.cs"
grep -Fq 'FFprobe metadata for {PrimaryPath}' "${UPSTREAM_DIR}/MediaBrowser.MediaEncoding/Encoder/MediaEncoder.cs"
if grep -Fq 'mediaPathInfos.FirstOrDefault(i => !Directory.Exists(i.Path))' "${UPSTREAM_DIR}/Emby.Server.Implementations/Library/LibraryManager.cs"; then
  echo "LibraryManager still validates media paths with Directory.Exists()." >&2
  exit 1
fi
if grep -Fq '.UseConsoleLifetime()' "${UPSTREAM_DIR}/Jellyfin.Server/ServerSetupApp/SetupServer.cs"; then
  echo "SetupServer still registers ConsoleLifetime, which uses unsupported console signals on Android." >&2
  exit 1
fi
if grep -Fq 'Assembly.GetEntryAssembly()' "${UPSTREAM_DIR}/Jellyfin.Server/Program.cs" ||
   grep -Fq 'Assembly.GetEntryAssembly()' "${UPSTREAM_DIR}/Emby.Server.Implementations/ApplicationHost.cs" ||
   grep -Fq 'Assembly.GetEntryAssembly()' "${UPSTREAM_DIR}/Jellyfin.Server/Migrations/JellyfinMigrationService.cs"; then
  echo "A Jellyfin identity path still depends on the Android host entry assembly." >&2
  exit 1
fi

if grep -Fq 'ExternalStorageHooks.IsVirtualPath' "${UPSTREAM_DIR}/Jellyfin.Api/Controllers/EnvironmentController.cs" ||
   grep -Fq 'ExternalStorageHooks.FileSystemDecorator' "${UPSTREAM_DIR}/Emby.Server.Implementations/ApplicationHost.cs" ||
   grep -Fq 'ExternalStorageHooks.DirectoryExists' "${UPSTREAM_DIR}/Emby.Server.Implementations/Library/LibraryManager.cs"; then
  echo "Obsolete virtual filesystem hooks remain in Jellyfin core." >&2
  exit 1
fi

echo "All pinned Jellyfin patches applied and post-patch assertions passed."
