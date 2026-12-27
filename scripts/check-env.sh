#!/usr/bin/env bash
set -euo pipefail

echo "=== Toolchain Check ==="
for cmd in git java javac gradle node npm python3 go dotnet clang cmake ninja gcc make curl tar; do
  if command -v "$cmd" >/dev/null 2>&1; then
    echo "FOUND   ${cmd}: $(command -v "$cmd")"
  else
    echo "MISSING ${cmd}"
  fi
done

echo ""
echo "=== Versions ==="
git --version || true
java -version 2>&1 | head -n 1 || true
gradle --version 2>&1 | grep -E "Gradle |JVM:" || true
node --version || true
npm --version || true
python3 --version || true

echo ""
echo "=== Android SDK / NDK ==="
echo "ANDROID_SDK_ROOT=${ANDROID_SDK_ROOT:-<unset>}"
if [[ -n "${ANDROID_SDK_ROOT:-}" && -d "${ANDROID_SDK_ROOT}" ]]; then
  ls -d "${ANDROID_SDK_ROOT}/platforms/"* "${ANDROID_SDK_ROOT}/build-tools/"* "${ANDROID_SDK_ROOT}/ndk/"* 2>/dev/null || true
fi
