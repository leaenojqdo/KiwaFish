#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
UPSTREAM_DIR="${ROOT_DIR}/upstream/jellyfin"
LOCK_FILE="${ROOT_DIR}/upstream/LOCK.json"

usage() {
  echo "Uso: $0 <jellyfin-target-sha> [output.patch]" >&2
  echo "Adapta en un worktree temporal todos los parches KiwaFish desde el SHA fijado al SHA candidato mediante merge de tres vías." >&2
  exit 2
}

TARGET_SHA="${1:-}"
[[ "${TARGET_SHA}" =~ ^[0-9a-fA-F]{40}$ ]] || usage

BASE_SHA="$(python3 - "${LOCK_FILE}" <<'PY'
import json, sys
print(json.load(open(sys.argv[1], encoding="utf-8"))["repositories"]["jellyfin"]["commitSha"])
PY
)"

test -e "${UPSTREAM_DIR}/.git"
git -C "${UPSTREAM_DIR}" cat-file -e "${BASE_SHA}^{commit}" || {
  echo "No está disponible el SHA base fijado: ${BASE_SHA}" >&2
  exit 1
}
git -C "${UPSTREAM_DIR}" cat-file -e "${TARGET_SHA}^{commit}" || {
  echo "No está disponible el SHA candidato: ${TARGET_SHA}. Actualiza primero las refs de upstream/jellyfin." >&2
  exit 1
}

PATCHES=(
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
)

TMP_ROOT="$(mktemp -d "${TMPDIR:-/tmp}/kiwafish-jellyfin-adapt.XXXXXX")"
BASE_WORKTREE="${TMP_ROOT}/base"
CANDIDATE_WORKTREE="${TMP_ROOT}/candidate"
COMPOSITE_PATCH="${TMP_ROOT}/kiwafish-adapted.patch"
OUTPUT_PATCH="${2:-${ROOT_DIR}/upstream/kiwafish-jellyfin-${TARGET_SHA:0:12}.patch}"

cleanup() {
  git -C "${UPSTREAM_DIR}" worktree remove --force "${BASE_WORKTREE}" >/dev/null 2>&1 || true
  git -C "${UPSTREAM_DIR}" worktree remove --force "${CANDIDATE_WORKTREE}" >/dev/null 2>&1 || true
  rm -rf -- "${TMP_ROOT}"
}
trap cleanup EXIT

echo "Base SHA:      ${BASE_SHA}"
echo "Candidate SHA: ${TARGET_SHA}"

echo "Validando contratos y ledger de parches antes de crear worktrees..."
python3 "${ROOT_DIR}/tests/verify_remote_storage_contracts.py"
git -C "${UPSTREAM_DIR}" worktree add --detach "${BASE_WORKTREE}" "${BASE_SHA}" >/dev/null

echo "Aplicando la serie KiwaFish sobre la base conocida..."
for patch in "${PATCHES[@]}"; do
  patch_path="${ROOT_DIR}/engine/patches/${patch}"
  test -f "${patch_path}" || { echo "Falta el parche: ${patch_path}" >&2; exit 1; }
  git -C "${BASE_WORKTREE}" apply --check "${patch_path}"
  git -C "${BASE_WORKTREE}" apply "${patch_path}"
done

# Stage all changes so the composite diff includes newly-created hook files.
git -C "${BASE_WORKTREE}" add -A
git -C "${BASE_WORKTREE}" diff --cached --binary "${BASE_SHA}" -- > "${COMPOSITE_PATCH}"
test -s "${COMPOSITE_PATCH}"

echo "Intentando adaptar los cambios al SHA candidato mediante merge de tres vías..."
git -C "${UPSTREAM_DIR}" worktree add --detach "${CANDIDATE_WORKTREE}" "${TARGET_SHA}" >/dev/null
git -C "${CANDIDATE_WORKTREE}" apply --3way --index "${COMPOSITE_PATCH}"

require_symbol() {
  local file="$1"
  local symbol="$2"
  grep -Fq -- "${symbol}" "${CANDIDATE_WORKTREE}/${file}" || {
    echo "ERROR: el candidato no conserva el contrato ${symbol} en ${file}" >&2
    exit 1
  }
}

echo "Comprobando contratos semánticos en el candidato..."
require_symbol MediaBrowser.Controller/Entities/RemoteLibraryHooks.cs "public static class RemoteLibraryHooks"
require_symbol MediaBrowser.Controller/Entities/RemoteLibraryHooks.cs "GetDirectoryContents"
require_symbol MediaBrowser.Controller/Entities/RemoteLibraryHooks.cs "GetParentPath"
require_symbol MediaBrowser.Controller/Entities/Folder.cs "RemoteLibraryHooks.GetChildren?.Invoke(this)"
require_symbol MediaBrowser.Controller/Entities/Folder.cs "RemoteLibraryHooks.IsRemoteCollectionFolder?.Invoke(collectionFolder) == true"
require_symbol MediaBrowser.Controller/Entities/Folder.cs "item is CollectionFolder collectionFolder"
grep -Fq 'IgnoredDirectoryNames.Contains(entry.Name)' "${ROOT_DIR}/android-dotnet/RemoteStorage/RemoteMediaLibraryAdapter.cs"
require_symbol MediaBrowser.Controller/Entities/CollectionFolder.cs "RemoteLibraryHooks.IsRemoteCollectionFolder?.Invoke(this)"
require_symbol Emby.Server.Implementations/Library/MediaSourceManager.cs "RemoteLibraryHooks.GetMediaSources?.Invoke(item)"
require_symbol Emby.Server.Implementations/Library/MediaSourceManager.cs "AllowRemoteTranscoding?.Invoke() == true"
require_symbol Emby.Server.Implementations/Library/LibraryManager.cs "RemoteLibraryHooks.ValidateRemoteFolderPath"
require_symbol Jellyfin.Api/Controllers/EnvironmentController.cs "RemoteLibraryHooks.IsRemotePath?.Invoke(validatePathDto.Path)"
require_symbol Jellyfin.Api/Controllers/EnvironmentController.cs "RemoteLibraryHooks.GetDirectoryContents?.Invoke(path, includeFiles, includeDirectories)"
require_symbol Jellyfin.Api/Controllers/EnvironmentController.cs "RemoteLibraryHooks.GetParentPath?.Invoke(path)"
require_symbol Emby.Server.Implementations/Library/LibraryManager.cs "Remote and local media paths cannot be mixed in one Jellyfin library."
require_symbol MediaBrowser.Providers/MediaInfo/ProbeProvider.cs "RemoteLibraryHooks.IsRemoteItem?.Invoke(item) != true"
require_symbol MediaBrowser.Providers/MediaInfo/VideoImageProvider.cs "RemoteLibraryHooks.IsRemoteItem?.Invoke(item) != true"
require_symbol MediaBrowser.Providers/MediaInfo/AudioImageProvider.cs "RemoteLibraryHooks.IsRemoteItem?.Invoke(item) != true"
require_symbol MediaBrowser.Providers/MediaInfo/EmbeddedImageProvider.cs "RemoteLibraryHooks.IsRemoteItem?.Invoke(item) != true"
require_symbol MediaBrowser.Providers/MediaInfo/EmbeddedImageProvider.cs "Protocol = MediaBrowser.Controller.Entities.RemoteLibraryHooks.IsRemoteItem?.Invoke(item) == true"
require_symbol MediaBrowser.Providers/MediaInfo/FFProbeVideoInfo.cs "protocol = MediaProtocol.File"
require_symbol MediaBrowser.Providers/MediaInfo/AudioFileProber.cs "protocol = MediaProtocol.File"
require_symbol MediaBrowser.Model/IO/ExternalStorageHooks.cs "ResolveNativeInputUrl"
require_symbol MediaBrowser.Model/IO/ExternalStorageHooks.cs "OpenReadStream"
require_symbol MediaBrowser.XbmcMetadata/Providers/BaseVideoNfoProvider.cs "RemoteLibraryHooks.GetRemoteNfoFile"
require_symbol MediaBrowser.XbmcMetadata/Providers/BaseNfoProvider.cs "MaterializeRemoteSidecar"
require_symbol MediaBrowser.LocalMetadata/Images/LocalImageProvider.cs "GetRemoteImageFiles?.Invoke(item.Path)"
require_symbol MediaBrowser.LocalMetadata/Images/LocalImageProvider.cs "GetRemoteFileNameWithoutExtension?.Invoke(item.Path)"
require_symbol MediaBrowser.LocalMetadata/Images/LocalImageProvider.cs "IsRemoteItemInMixedFolder?.Invoke(item.Path)"
require_symbol MediaBrowser.Providers/MediaInfo/MediaInfoResolver.cs "GetDirectoryContents?.Invoke(parentPath, true, false)"
require_symbol MediaBrowser.MediaEncoding/Encoder/MediaEncoder.cs "ExternalStorageHooks.ResolveNativeInputUrl?.Invoke(inputFile)"
require_symbol MediaBrowser.MediaEncoding/Encoder/MediaEncoder.cs "MediaProtocol.Http"

if grep -R -n -E 'ExternalStorageHooks\.(IsVirtualPath|FileSystemDecorator|DirectoryExists)|RemoteAwareFileSystem' "${CANDIDATE_WORKTREE}/MediaBrowser.Controller" "${CANDIDATE_WORKTREE}/Emby.Server.Implementations" "${CANDIDATE_WORKTREE}/Jellyfin.Api"; then
  echo "ERROR: el candidato conserva dependencias del filesystem virtual retirado." >&2
  exit 1
fi

git -C "${CANDIDATE_WORKTREE}" diff --cached --check
mkdir -p "$(dirname "${OUTPUT_PATCH}")"
git -C "${CANDIDATE_WORKTREE}" diff --cached --binary "${TARGET_SHA}" -- > "${OUTPUT_PATCH}"
test -s "${OUTPUT_PATCH}"

echo "ADAPTACIÓN COMPATIBLE: ${TARGET_SHA}"
echo "Parche consolidado generado: ${OUTPUT_PATCH}"
echo "No se modificó upstream/LOCK.json ni se lanzó ninguna compilación."
