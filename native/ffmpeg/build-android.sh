#!/usr/bin/env bash
# Reproducible Android NDK cross-compile script for FFmpeg & FFprobe (KiwaFish).
# Targets arm64-v8a by default; supports armeabi-v7a and x86_64.
# Packages executables as libffmpeg.so / libffprobe.so in android/app/src/main/jniLibs/<abi>/
# so Android 10+ W^X permits execve() from applicationInfo.nativeLibraryDir.
#
# Usage:
#   ANDROID_NDK_HOME=/path/to/ndk ./native/ffmpeg/build-android.sh [arm64-v8a|armeabi-v7a|x86_64] [--gpl] [--api 26]

set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/../.." && pwd)"
LOCK_FILE="${SCRIPT_DIR}/LOCK.json"

ABI="${1:-arm64-v8a}"
shift || true

ENABLE_GPL=0
API_LEVEL=26
while [[ $# -gt 0 ]]; do
  case "$1" in
    --gpl) ENABLE_GPL=1; shift ;;
    --api) API_LEVEL="$2"; shift 2 ;;
    *) echo "Unknown flag: $1" >&2; exit 2 ;;
  esac
done

NDK="${ANDROID_NDK_HOME:-${ANDROID_NDK_ROOT:-}}"
if [[ -z "${NDK}" || ! -d "${NDK}/toolchains/llvm/prebuilt" ]]; then
  echo "ERROR: ANDROID_NDK_HOME/ANDROID_NDK_ROOT is not set or missing LLVM toolchain." >&2
  echo "Refusing to fall back to desktop host ffmpeg binaries." >&2
  exit 1
fi

HOST_TAG="$(ls -1 "${NDK}/toolchains/llvm/prebuilt" | head -n 1)"
TOOLCHAIN="${NDK}/toolchains/llvm/prebuilt/${HOST_TAG}"
SYSROOT="${TOOLCHAIN}/sysroot"

case "${ABI}" in
  arm64-v8a)
    ARCH="aarch64"
    CPU="armv8-a"
    TRIPLE="aarch64-linux-android"
    EXTRA_CFLAGS="-O2 -fPIC -fPIE"
    EXTRA_LDFLAGS="-pie -Wl,-z,max-page-size=16384 -Wl,--build-id=sha1"
    ;;
  armeabi-v7a)
    ARCH="arm"
    CPU="armv7-a"
    TRIPLE="armv7a-linux-androideabi"
    EXTRA_CFLAGS="-O2 -fPIC -fPIE -mfloat-abi=softfp -mfpu=neon"
    EXTRA_LDFLAGS="-pie -Wl,-z,max-page-size=16384 -Wl,--build-id=sha1"
    ;;
  x86_64)
    ARCH="x86_64"
    CPU="x86-64"
    TRIPLE="x86_64-linux-android"
    EXTRA_CFLAGS="-O2 -fPIC -fPIE"
    EXTRA_LDFLAGS="-pie -Wl,-z,max-page-size=16384 -Wl,--build-id=sha1"
    ;;
  *)
    echo "Unsupported ABI: ${ABI} (expected arm64-v8a, armeabi-v7a, x86_64)" >&2
    exit 2
    ;;
esac

CC="${TOOLCHAIN}/bin/${TRIPLE}${API_LEVEL}-clang"
CXX="${TOOLCHAIN}/bin/${TRIPLE}${API_LEVEL}-clang++"
AR="${TOOLCHAIN}/bin/llvm-ar"
NM="${TOOLCHAIN}/bin/llvm-nm"
RANLIB="${TOOLCHAIN}/bin/llvm-ranlib"
STRIP="${TOOLCHAIN}/bin/llvm-strip"

FFMPEG_TAG="n8.1.3"
FFMPEG_SHA="1041abdc962f4cc4f394aa8de9dc5236c0c3b9e7"
SRC_DIR="${REPO_ROOT}/upstream/ffmpeg"
BUILD_DIR="${REPO_ROOT}/build/ffmpeg-android/${ABI}"
OUT_DIR="${KIWAFISH_FFMPEG_OUT_DIR:-${REPO_ROOT}/android-dotnet/native/${ABI}}"

if [[ ! -d "${SRC_DIR}/.git" ]]; then
  echo "Fetching official FFmpeg source (${FFMPEG_TAG} @ ${FFMPEG_SHA})..."
  mkdir -p "$(dirname "${SRC_DIR}")"
  git clone --depth 1 --branch "${FFMPEG_TAG}" https://github.com/FFmpeg/FFmpeg.git "${SRC_DIR}"
fi

ACTUAL_SHA="$(git -C "${SRC_DIR}" rev-parse HEAD)"
if [[ "${ACTUAL_SHA}" != "${FFMPEG_SHA}" ]]; then
  echo "ERROR: FFmpeg HEAD (${ACTUAL_SHA}) does not match pinned SHA (${FFMPEG_SHA})." >&2
  exit 1
fi

mkdir -p "${BUILD_DIR}" "${OUT_DIR}"

GPL_FLAGS=(--disable-gpl --disable-nonfree)
if [[ "${ENABLE_GPL}" -eq 1 ]]; then
  GPL_FLAGS=(--enable-gpl --disable-nonfree --enable-version3)
fi

cd "${BUILD_DIR}"
"${SRC_DIR}/configure" \
  --target-os=android \
  --arch="${ARCH}" \
  --cpu="${CPU}" \
  --enable-cross-compile \
  --sysroot="${SYSROOT}" \
  --cc="${CC}" \
  --cxx="${CXX}" \
  --ar="${AR}" \
  --nm="${NM}" \
  --ranlib="${RANLIB}" \
  --strip="${STRIP}" \
  --enable-pic \
  --enable-static \
  --disable-shared \
  --enable-ffmpeg \
  --enable-ffprobe \
  --disable-ffplay \
  --disable-doc \
  --disable-debug \
  --disable-avdevice \
  --disable-symver \
  "${GPL_FLAGS[@]}" \
  --enable-mediacodec \
  --enable-jni \
  --enable-neon \
  --enable-network \
  --enable-protocol=file,pipe,http,hls,crypto,data \
  --disable-indevs \
  --disable-outdevs \
  --extra-cflags="${EXTRA_CFLAGS}" \
  --extra-ldflags="${EXTRA_LDFLAGS}" \
  --pkg-config-flags="--static" \
  --prefix="${BUILD_DIR}/install"

make -j"$(nproc 2>/dev/null || echo 4)"
make install

cp -f "${BUILD_DIR}/install/bin/ffmpeg" "${OUT_DIR}/libffmpeg.so"
cp -f "${BUILD_DIR}/install/bin/ffprobe" "${OUT_DIR}/libffprobe.so"
"${STRIP}" --strip-unneeded "${OUT_DIR}/libffmpeg.so" "${OUT_DIR}/libffprobe.so"
chmod 0755 "${OUT_DIR}/libffmpeg.so" "${OUT_DIR}/libffprobe.so"

echo "Built Android ${ABI} FFmpeg/FFprobe (API ${API_LEVEL}, 16KB page aligned) into ${OUT_DIR}:"
ls -lh "${OUT_DIR}/libffmpeg.so" "${OUT_DIR}/libffprobe.so"
"${TOOLCHAIN}/bin/llvm-readelf" -h "${OUT_DIR}/libffmpeg.so" | grep -E "Class:|Machine:|Type:"
