#!/usr/bin/env bash
# Reproducible isolated Android ARM64 build for KiwaFish engine & unlocked upstream Jellyfin libraries.
# Uses -p:KiwaFishAndroid=true + --artifacts-path so MSBuild NEVER mixes desktop ASP.NET Core DLLs
# with Android KiwaFish.AspNetCore.Abstractions builds across ProjectReference boundaries.

set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/.." && pwd)"
RID="${1:-android-arm64}"
ARTIFACTS_DIR="${2:-${REPO_ROOT}/artifacts/engine-${RID}}"

export DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_NOLOGO=1
if [[ -d "${HOME}/.dotnet" ]]; then
  export PATH="${HOME}/.dotnet:${PATH}"
fi

cd "${REPO_ROOT}"

PROJECTS=(
  "engine/KiwaFish.Engine.Host/KiwaFish.Engine.Host.csproj"
  "upstream/jellyfin/src/Jellyfin.Networking/Jellyfin.Networking.csproj"
  "upstream/jellyfin/src/Jellyfin.LiveTv/Jellyfin.LiveTv.csproj"
  "upstream/jellyfin/Jellyfin.Server.Implementations/Jellyfin.Server.Implementations.csproj"
)

for proj in "${PROJECTS[@]}"; do
  echo "=== Building ${proj} (${RID}, KiwaFishAndroid=true) ==="
  dotnet build "${proj}" \
    -c Release \
    -r "${RID}" \
    -p:KiwaFishAndroid=true \
    --self-contained true \
    --artifacts-path "${ARTIFACTS_DIR}" \
    -v minimal
done

echo "=== Auditing emitted assemblies for desktop ASP.NET Core leaks ==="
python3 - "${ARTIFACTS_DIR}/bin" <<'PY'
import pathlib, re, sys
root = pathlib.Path(sys.argv[1])
leaks = []
checked = 0
for dll in sorted(root.rglob("*.dll")):
    if not any(k in dll.name for k in ("KiwaFish", "MediaBrowser", "Jellyfin", "Emby")):
        continue
    if dll.name == "KiwaFish.AspNetCore.Abstractions.dll":
        continue
    checked += 1
    data = dll.read_bytes()
    # Only flag actual desktop ASP.NET Core assembly names (not the Microsoft.AspNetCore.Http namespace).
    bad = sorted(set(m.decode() for m in re.findall(
        rb"(?:Microsoft\.AspNetCore\.(?:App|Http\.Abstractions|Http\.Features|Mvc|Hosting|Routing|Authorization|Builder|Server)|Microsoft\.Net\.Http\.Headers)",
        data
    )))
    if bad:
        leaks.append((str(dll.relative_to(root)), bad))
if leaks:
    print("FAIL: Desktop ASP.NET Core assembly leaks detected:", leaks, file=sys.stderr)
    sys.exit(1)
print(f"OK: Audited {checked} assemblies in {root} — 0 desktop ASP.NET Core assembly leaks.")
PY
