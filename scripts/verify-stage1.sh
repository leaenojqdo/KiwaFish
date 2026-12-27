#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "${ROOT_DIR}"

echo "=== 1. Stage 1 Python integrity checks ==="
python3 tests/verify_stage1.py

echo ""
echo "=== 2. Android Kotlin compilation (Stage 1 shell) ==="
gradle -p android :app:compileDebugKotlin --no-daemon --console=plain

echo ""
echo "=== 3. Non-Android host toolchecks ==="
if command -v dotnet >/dev/null 2>&1; then
  dotnet --version
else
  echo "SKIP: dotnet not installed in this environment (expected blocker for C# engine builds in Stage 2+)."
fi
