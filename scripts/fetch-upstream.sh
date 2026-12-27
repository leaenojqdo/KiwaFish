#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
LOCK_FILE="${ROOT_DIR}/upstream/LOCK.json"

command -v git >/dev/null || { echo "ERROR: git is required" >&2; exit 1; }
command -v python3 >/dev/null || { echo "ERROR: python3 is required" >&2; exit 1; }

if [[ ! -f "${LOCK_FILE}" || ! -f "${ROOT_DIR}/.gitmodules" ]]; then
  echo "ERROR: Missing upstream lock or .gitmodules" >&2
  exit 1
fi

echo "=== Initializing pinned Jellyfin source submodules ==="
git -C "${ROOT_DIR}" submodule sync --recursive
git -C "${ROOT_DIR}" submodule update --init --recursive

python3 - "${LOCK_FILE}" "${ROOT_DIR}" <<'PY'
import json, pathlib, subprocess, sys
lock = json.loads(pathlib.Path(sys.argv[1]).read_text(encoding="utf-8"))
root = pathlib.Path(sys.argv[2])
failed = False
for name, info in lock["repositories"].items():
    path = root / "upstream" / name
    expected = info["commitSha"]
    if not (path / ".git").exists():
        print(f"ERROR: {name} submodule is not initialized: {path}")
        failed = True
        continue
    actual = subprocess.check_output(
        ["git", "-C", str(path), "rev-parse", "HEAD"], text=True
    ).strip()
    if actual != expected:
        print(f"ERROR: {name} checkout mismatch: actual={actual} expected={expected}")
        failed = True
        continue
    print(f"OK: {name} {info['tag']} @ {actual}")
    for required in (info.get("expectedLicenseFile"), info.get("expectedSolutionFile")):
        if required and not (path / required).is_file():
            print(f"ERROR: {name} missing required file: {required}")
            failed = True
    if name == "jellyfin-web" and not (path / "package.json").is_file():
        print("ERROR: jellyfin-web missing package.json")
        failed = True
if failed:
    sys.exit(1)
print("Both upstream submodules match upstream/LOCK.json.")
PY
