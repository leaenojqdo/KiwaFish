#!/usr/bin/env python3
"""Collect and validate Android ARM64 native libraries from NuGet packages.

Supports NuGet runtime assets and Android AARs. Nested AARs are read in memory
so ZIP entries with UNIX mode 0000 (SQLitePCLRaw 2.1.11-2.1.14) remain readable.
"""
from __future__ import annotations

import argparse
import io
import json
import os
import pathlib
import re
import shutil
import struct
import urllib.request
import zipfile

ANDROID_SYSTEM_LIBS = frozenset({
    "libandroid.so", "libc.so", "libdl.so", "libEGL.so", "libGLESv1_CM.so",
    "libGLESv2.so", "libGLESv3.so", "libjnigraphics.so", "liblog.so", "libm.so",
    "libmediandk.so", "libOpenSLES.so", "libvulkan.so", "libz.so",
})
PT_LOAD, PT_DYNAMIC, PT_INTERP, PT_NOTE = 1, 2, 3, 4
DT_NULL, DT_NEEDED, DT_STRTAB, DT_SONAME = 0, 1, 5, 14
ET_DYN, EM_AARCH64 = 3, 183


def parse_semver_core(version: str) -> tuple[int, int, int]:
    # Reject prereleases: 2.1.12-rc1 is not the patched stable 2.1.12 release.
    match = re.fullmatch(r"(\d+)\.(\d+)\.(\d+)(?:\+[0-9A-Za-z.-]+)?", version.strip())
    if not match:
        raise SystemExit(f"Invalid or prerelease semantic version string: {version!r}")
    return tuple(map(int, match.groups()))


def android_tfm_sort_key(path: str) -> tuple[int, int, int, int, int, str]:
    """Sort Android AAR target frameworks numerically, not lexicographically."""
    match = re.search(r"(?:^|/)net(\d+)\.(\d+)-android(\d+)\.(\d+)(?:/|$)", path.lower())
    if not match:
        return (0, 0, 0, 0, 0, path.lower())
    return (1, *(int(x) for x in match.groups()), path.lower())


def resolve_single_dep_version(deps_json: pathlib.Path, prefix: str, label: str) -> str:
    deps = json.loads(deps_json.read_text(encoding="utf-8"))
    matches = [n.rsplit("/", 1)[1] for n in deps["libraries"] if n.lower().startswith(prefix.lower())]
    if len(matches) != 1:
        raise SystemExit(f"Expected one resolved {label} package in {deps_json}, found: {matches}")
    return matches[0]


def download_nupkg(package_id: str, version: str, work_dir: pathlib.Path) -> pathlib.Path:
    lower = package_id.lower()
    dest = work_dir / f"{lower}.{version}.nupkg"
    if dest.exists() and dest.stat().st_size:
        return dest
    url = f"https://api.nuget.org/v3-flatcontainer/{lower}/{version}/{lower}.{version}.nupkg"
    last_error = None
    for _ in range(3):
        try:
            with urllib.request.urlopen(url, timeout=60) as response:
                dest.write_bytes(response.read())
            return dest
        except Exception as exc:  # pragma: no cover - network retry
            last_error = exc
    raise SystemExit(f"Failed to download {package_id} {version} from {url}: {last_error}")


def extract_android_arm64_so(nupkg_path: pathlib.Path, expected_so: str) -> tuple[bytes, str]:
    """Extract an ARM64 .so from a standard runtime folder or nested AAR."""
    with zipfile.ZipFile(nupkg_path) as package:
        entries = package.namelist()
        expected = expected_so.lower()
        direct = [n for n in entries if n.lower() == f"runtimes/android-arm64/native/{expected}"]
        if len(direct) == 1:
            return package.read(direct[0]), f"{nupkg_path.name}:{direct[0]}"
        if len(direct) > 1:
            raise SystemExit(f"Ambiguous direct matches for {expected_so}: {direct}")

        aars = [
            n for n in entries
            if n.lower().startswith("lib/") and "android" in n.lower() and n.lower().endswith(".aar")
        ]
        # Numeric TFM ordering handles net10 > net9; fall back if newest AAR lacks this ABI asset.
        for aar_name in sorted(aars, key=android_tfm_sort_key, reverse=True):
            with zipfile.ZipFile(io.BytesIO(package.read(aar_name))) as aar:
                matches = [n for n in aar.namelist() if n.lower() == f"jni/arm64-v8a/{expected}"]
                if len(matches) == 1:
                    return aar.read(matches[0]), f"{nupkg_path.name}:{aar_name}!/{matches[0]}"
                if len(matches) > 1:
                    raise SystemExit(f"Ambiguous AAR matches for {expected_so} in {aar_name}: {matches}")
        raise SystemExit(
            f"Could not find Android ARM64 {expected_so} in {nupkg_path.name}; checked "
            "runtimes/android-arm64/native/ and lib/*android*/*.aar::jni/arm64-v8a/. "
            f"Package entries: {entries}"
        )


def inspect_elf64_android_arm64(path: pathlib.Path) -> dict[str, object]:
    data = path.read_bytes()
    if len(data) < 64 or data[:4] != b"\x7fELF":
        raise SystemExit(f"Not a valid ELF file: {path}")
    if data[4] != 2 or data[5] != 1:
        raise SystemExit(f"Not 64-bit little-endian ELF: {path}")
    (
        e_type, e_machine, _version, _entry, phoff, _shoff, _flags,
        _ehsize, phentsize, phnum, _shentsize, _shnum, _shstrndx,
    ) = struct.unpack_from("<HHIQQQIHHHHHH", data, 16)
    if e_machine != EM_AARCH64 or e_type != ET_DYN:
        raise SystemExit(f"Expected ELF64 AArch64 shared object (machine={e_machine}, type={e_type}): {path}")

    expected_phentsize = struct.calcsize("<IIQQQQQQ")
    if phentsize < expected_phentsize or phoff > len(data) or phnum > (len(data) - phoff) // phentsize:
        raise SystemExit(f"Invalid ELF program-header table: {path}")
    phdrs = [struct.unpack_from("<IIQQQQQQ", data, phoff + i * phentsize) for i in range(phnum)]
    if any(p[0] == PT_INTERP for p in phdrs):
        raise SystemExit(f"Unexpected PT_INTERP segment (not an Android shared library): {path}")
    aligns = sorted({p[7] for p in phdrs if p[0] == PT_LOAD})

    def vaddr_to_offset(address: int) -> int | None:
        for typ, _flags, offset, vaddr, _paddr, filesz, _memsz, _align in phdrs:
            if typ == PT_LOAD and vaddr <= address < vaddr + filesz:
                return offset + address - vaddr
        return None

    dynamic: list[tuple[int, int]] = []
    for typ, _flags, offset, _vaddr, _paddr, filesz, _memsz, _align in phdrs:
        if typ == PT_DYNAMIC:
            if offset > len(data) or filesz > len(data) - offset or filesz % 16:
                raise SystemExit(f"Malformed/out-of-bounds PT_DYNAMIC segment: {path}")
            for pos in range(offset, offset + filesz, 16):
                tag, value = struct.unpack_from("<qQ", data, pos)
                dynamic.append((tag, value))
                if tag == DT_NULL:
                    break

    strtab_va = next((value for tag, value in dynamic if tag == DT_STRTAB), None)
    strtab_off = vaddr_to_offset(strtab_va) if strtab_va is not None else None
    if strtab_off is None:
        raise SystemExit(f"Missing valid DT_STRTAB: {path}")

    def dyn_string(offset: int) -> str:
        start = strtab_off + offset
        if start < 0 or start >= len(data):
            raise SystemExit(f"Out-of-bounds dynamic string: {path}")
        end = data.find(b"\0", start)
        if end < 0:
            raise SystemExit(f"Unterminated dynamic string: {path}")
        return data[start:end].decode("utf-8", errors="replace")

    needed = [dyn_string(value) for tag, value in dynamic if tag == DT_NEEDED]
    soname = next((dyn_string(value) for tag, value in dynamic if tag == DT_SONAME), None)

    android_api = None
    ndk_version = None
    for typ, _flags, offset, _vaddr, _paddr, filesz, _memsz, _align in phdrs:
        if typ != PT_NOTE:
            continue
        if offset > len(data) or filesz > len(data) - offset:
            raise SystemExit(f"Out-of-bounds PT_NOTE segment: {path}")
        pos, end = offset, offset + filesz
        while pos + 12 <= end:
            namesz, descsz, note_type = struct.unpack_from("<III", data, pos)
            pos += 12
            name_end = pos + namesz
            desc_start = pos + ((namesz + 3) & ~3)
            desc_end = desc_start + descsz
            next_pos = desc_start + ((descsz + 3) & ~3)
            if name_end > end or desc_end > end or next_pos > end:
                raise SystemExit(f"Malformed PT_NOTE record: {path}")
            name = data[pos:name_end].rstrip(b"\0")
            desc = data[desc_start:desc_end]
            pos = next_pos
            if name == b"Android" and note_type == 1 and len(desc) >= 4:
                android_api = struct.unpack_from("<I", desc, 0)[0]
                if len(desc) >= 68:
                    ndk_version = desc[4:68].rstrip(b"\0").decode("utf-8", errors="replace")

    if android_api is None:
        raise SystemExit(f"Missing .note.android.ident; Android ABI cannot be verified: {path}")
    return {
        "soname": soname, "android_api": android_api, "ndk_version": ndk_version,
        "load_aligns": aligns, "needed": needed,
    }


def main() -> int:
    parser = argparse.ArgumentParser(description="Collect and audit Android ARM64 native libraries from NuGet.")
    parser.add_argument("--deps-json", type=pathlib.Path, required=True)
    parser.add_argument("--out-dir", type=pathlib.Path, default=pathlib.Path("android-dotnet/native/arm64-v8a"))
    parser.add_argument("--work-dir", type=pathlib.Path, default=pathlib.Path("/tmp/kiwafish-android-native"))
    parser.add_argument("--harfbuzz-version", default="8.3.1.5")
    parser.add_argument("--skiasharp-version", default="3.119.4")
    parser.add_argument("--max-api-level", type=int, default=30)
    args = parser.parse_args()
    args.out_dir.mkdir(parents=True, exist_ok=True)
    args.work_dir.mkdir(parents=True, exist_ok=True)

    sqlite_version = resolve_single_dep_version(
        args.deps_json, "sqlitepclraw.bundle_e_sqlite3/", "SQLitePCLRaw bundle"
    )
    if parse_semver_core(sqlite_version) < (2, 1, 12):
        raise SystemExit(
            f"Refusing vulnerable or prerelease SQLitePCLRaw {sqlite_version}; "
            "stable 2.1.12 or newer is required (CVE-2025-6965)."
        )
    print(f"SQLitePCLRaw native package version accepted: {sqlite_version}")

    pdfium_version = resolve_single_dep_version(args.deps_json, "bblanchon.pdfium.linux/", "PDFium Linux")
    print(f"PDFium native package version matched: {pdfium_version}")
    specs = [
        ("HarfBuzzSharp.NativeAssets.Android", args.harfbuzz_version, "libHarfBuzzSharp.so"),
        ("SkiaSharp.NativeAssets.Android", args.skiasharp_version, "libSkiaSharp.so"),
        ("SQLitePCLRaw.lib.e_sqlite3.android", sqlite_version, "libe_sqlite3.so"),
        ("bblanchon.PDFium.Android", pdfium_version, "libpdfium.so"),
    ]

    # Remove only the four generated assets before collecting, preventing stale files masking failures.
    for _, _, filename in specs:
        (args.out_dir / filename).unlink(missing_ok=True)
    for package_id, version, filename in specs:
        package = download_nupkg(package_id, version, args.work_dir)
        raw, origin = extract_android_arm64_so(package, filename)
        output = args.out_dir / filename
        output.write_bytes(raw)
        os.chmod(output, 0o644)
        print(f"Extracted {filename} ({len(raw):,} bytes) from {origin}")

    all_needed: set[str] = set()
    for _, _, filename in specs:
        path = args.out_dir / filename
        if not path.is_file() or path.stat().st_size == 0:
            raise SystemExit(f"Missing or empty required native library: {path}")
        info = inspect_elf64_android_arm64(path)
        api = info["android_api"]
        if not isinstance(api, int) or api > args.max_api_level:
            raise SystemExit(
                f"{filename} requires Android API {api}, above supported API {args.max_api_level}."
            )
        needed = info["needed"]
        all_needed.update(needed)
        print(
            f"ELF OK: {filename} | SONAME={info['soname']} | API={api} "
            f"({info['ndk_version']}) | PT_LOAD={[hex(x) for x in info['load_aligns']]} "
            f"| DT_NEEDED={needed}"
        )

    # Include NDK C++ runtime only if a collected library explicitly needs it.
    if "libc++_shared.so" in all_needed and not (args.out_dir / "libc++_shared.so").exists():
        android_home = os.environ.get("ANDROID_HOME") or os.environ.get("ANDROID_SDK_ROOT") or ""
        ndk_root = pathlib.Path(android_home) / "ndk" if android_home else None
        matches = list(ndk_root.rglob("sysroot/usr/lib/aarch64-linux-android/libc++_shared.so")) if ndk_root and ndk_root.is_dir() else []
        if not matches:
            raise SystemExit("libc++_shared.so is required but was not found under ANDROID_HOME/ndk.")
        cxx = args.out_dir / "libc++_shared.so"
        shutil.copyfile(matches[0], cxx)
        os.chmod(cxx, 0o644)
        cxx_info = inspect_elf64_android_arm64(cxx)
        if cxx_info["android_api"] > args.max_api_level:
            raise SystemExit(f"NDK libc++_shared.so requires API {cxx_info['android_api']}, above {args.max_api_level}.")
        print(f"Added libc++_shared.so from {matches[0]} (API={cxx_info['android_api']})")

    present = {p.name for p in args.out_dir.glob("*.so")}
    unresolved = sorted(lib for lib in all_needed if lib not in ANDROID_SYSTEM_LIBS and lib not in present)
    if unresolved:
        raise SystemExit(f"Unresolved non-system DT_NEEDED dependencies: {unresolved}")
    print("Native shared-library dependencies (all resolved):")
    for dep in sorted(all_needed):
        print(f"  - {dep} ({'Android system' if dep in ANDROID_SYSTEM_LIBS else 'Bundled'})")
    print("Android ARM64 native libraries:")
    for name in sorted(present):
        print(f"  - {name}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
