#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
LOCK_FILE="${ROOT_DIR}/upstream/LOCK.json"

if [[ ! -f "${LOCK_FILE}" ]]; then
  echo "ERROR: Missing ${LOCK_FILE}" >&2
  exit 1
fi

fetch_repo() {
  local name="$1"
  local url="$2"
  local archive_url="$3"
  local tag="$4"
  local expected_sha="$5"
  local dest="${ROOT_DIR}/upstream/${name}"

  echo "=== Verifying remote ref for ${name} (${tag}) ==="
  local remote_sha
  remote_sha="$(git ls-remote "${url}" "refs/tags/${tag}" | awk 'NR==1 {print $1}')"
  if [[ -z "${remote_sha}" ]]; then
    echo "ERROR: Tag ${tag} not found on ${url}" >&2
    exit 1
  fi
  if [[ "${remote_sha}" != "${expected_sha}" ]]; then
    echo "ERROR: SHA mismatch for ${name}: remote=${remote_sha} expected=${expected_sha}" >&2
    exit 1
  fi
  echo "Remote SHA verified: ${remote_sha}"

  rm -rf "${dest}"
  mkdir -p "${dest}"
  echo "Downloading ${archive_url} ..."
  curl -sSL "${archive_url}" | tar -xz --strip-components=1 -C "${dest}"

  local count
  count="$(find "${dest}" -type f | wc -l | tr -d ' ')"
  echo "Extracted ${name}: ${count} files into ${dest}"
}

python3 - "${LOCK_FILE}" <<'PY' | while IFS='|' read -r name url archive tag sha; do
import json, sys
data = json.load(open(sys.argv[1], encoding="utf-8"))
for name, info in data["repositories"].items():
    print(f"{name}|{info['url']}|{info['archiveUrl']}|{info['tag']}|{info['commitSha']}")
PY
  fetch_repo "${name}" "${url}" "${archive}" "${tag}" "${sha}"
done

echo "Done. Both upstream repositories match upstream/LOCK.json."
