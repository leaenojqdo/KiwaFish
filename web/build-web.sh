#!/usr/bin/env bash
# Reproducible Jellyfin Web v12.0 build & packaging script for KiwaFish.
# Uses authentic upstream/jellyfin-web/ (SHA 0e83c6a724b31f3e9b5a499244331a288c060a4a).
# Stages compiled bundle into android/app/src/main/assets/web/ for offline local serving.

set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/.." && pwd)"
WEB_SRC="${REPO_ROOT}/upstream/jellyfin-web"
OUT_DIR="${1:-${REPO_ROOT}/android/app/src/main/assets/web}"

if [[ ! -f "${WEB_SRC}/package.json" ]]; then
  echo "ERROR: upstream/jellyfin-web/ not found. Run ./scripts/fetch-upstream.sh first." >&2
  exit 1
fi

NODE_MAJOR="$(node -p "process.versions.node.split('.')[0]" 2>/dev/null || echo 0)"
NPM_MAJOR="$(npm -v 2>/dev/null | cut -d. -f1 || echo 0)"
if [[ "${NODE_MAJOR}" -lt 24 || "${NPM_MAJOR}" -lt 11 ]]; then
  echo "ERROR: upstream jellyfin-web v12.0 requires Node >= 24 and npm >= 11 (found Node ${NODE_MAJOR}, npm ${NPM_MAJOR})." >&2
  exit 1
fi

cd "${WEB_SRC}"
npm ci --no-audit --no-fund
npm run build:production

rm -rf "${OUT_DIR}"
mkdir -p "${OUT_DIR}"
cp -a "${WEB_SRC}/dist/." "${OUT_DIR}/"
cp -f "${SCRIPT_DIR}/config.kiwafish.json" "${OUT_DIR}/config.json"

echo "Packaged authentic Jellyfin Web v12.0 into ${OUT_DIR}:"
ls -lh "${OUT_DIR}/index.html" "${OUT_DIR}/config.json"
