#!/usr/bin/env python3
"""Static ELF64 Android ARM64 compatibility auditor (stdlib only).

Checks binaries and shared libraries (.so) before bundling them into KiwaFish:
- Architecture is EM_AARCH64 (183)
- PT_INTERP (if present) points to Android linker64 rather than glibc ld-linux
- DT_NEEDED does not pull glibc-only libraries (libc.so.6, libpthread.so.0, etc.)
- PT_LOAD segments satisfy 16 KB (16384-byte) alignment for Android 15+/16
"""

from __future__ import annotations

import json
import struct
import sys
from pathlib import Path

ELF_MAGIC = b"\x7fELF"
ELFCLASS64 = 2
ELFDATA2LSB = 1
EM_AARCH64 = 183

PT_LOAD = 1
PT_DYNAMIC = 2
PT_INTERP = 3

DT_NULL = 0
DT_NEEDED = 1
DT_STRTAB = 5

PAGE_SIZE_16K = 16384
GLIBC_NEEDED_MARKERS = {
    "libc.so.6",
    "libm.so.6",
    "libpthread.so.0",
    "libdl.so.2",
    "librt.so.1",
    "ld-linux-aarch64.so.1",
    "libresolv.so.2",
}


def read_cstr(blob: bytes, offset: int) -> str:
    if offset < 0 or offset >= len(blob):
        return ""
    end = blob.find(b"\x00", offset)
    if end == -1:
        end = len(blob)
    return blob[offset:end].decode("utf-8", errors="replace")


def vaddr_to_offset(loads: list[tuple[int, int, int, int]], vaddr: int) -> int | None:
    for p_offset, p_vaddr, p_filesz, _p_align in loads:
        if p_vaddr <= vaddr < p_vaddr + p_filesz:
            return p_offset + (vaddr - p_vaddr)
    return None


def inspect_elf(path: Path) -> dict:
    data = path.read_bytes()
    if len(data) < 64 or data[:4] != ELF_MAGIC:
        return {"path": str(path), "is_elf": False, "status": "SKIP_NOT_ELF"}

    ei_class = data[4]
    ei_data = data[5]
    if ei_class != ELFCLASS64 or ei_data != ELFDATA2LSB:
        return {
            "path": str(path),
            "is_elf": True,
            "elf_class": ei_class,
            "elf_endian": ei_data,
            "status": "FAIL_UNSUPPORTED_ELF_FORMAT",
            "issues": ["Expected 64-bit little-endian ELF"],
        }

    # Elf64_Ehdr fields: e_machine @18, e_phoff @32, e_phentsize @54, e_phnum @56
    e_machine = struct.unpack_from("<H", data, 18)[0]
    e_phoff = struct.unpack_from("<Q", data, 32)[0]
    e_phentsize = struct.unpack_from("<H", data, 54)[0]
    e_phnum = struct.unpack_from("<H", data, 56)[0]

    loads: list[tuple[int, int, int, int]] = []
    interp: str | None = None
    dynamic_entries: tuple[int, int] | None = None

    for i in range(e_phnum):
        off = e_phoff + i * e_phentsize
        if off + 56 > len(data):
            break
        p_type, _p_flags, p_offset, p_vaddr, _p_paddr, p_filesz, _p_memsz, p_align = (
            struct.unpack_from("<IIQQQQQQ", data, off)
        )
        if p_type == PT_LOAD:
            loads.append((p_offset, p_vaddr, p_filesz, p_align))
        elif p_type == PT_INTERP and p_offset + p_filesz <= len(data):
            interp = data[p_offset : p_offset + p_filesz].rstrip(b"\x00").decode(
                "utf-8", errors="replace"
            )
        elif p_type == PT_DYNAMIC:
            dynamic_entries = (p_offset, p_filesz)

    needed_offsets: list[int] = []
    strtab_vaddr: int | None = None
    if dynamic_entries is not None:
        d_off, d_size = dynamic_entries
        for pos in range(d_off, min(d_off + d_size, len(data)), 16):
            if pos + 16 > len(data):
                break
            d_tag, d_val = struct.unpack_from("<qQ", data, pos)
            if d_tag == DT_NULL:
                break
            if d_tag == DT_NEEDED:
                needed_offsets.append(d_val)
            elif d_tag == DT_STRTAB:
                strtab_vaddr = d_val

    needed: list[str] = []
    if strtab_vaddr is not None and needed_offsets:
        strtab_off = vaddr_to_offset(loads, strtab_vaddr)
        if strtab_off is not None:
            for name_off in needed_offsets:
                name = read_cstr(data, strtab_off + name_off)
                if name:
                    needed.append(name)

    min_load_align = min((a for _o, _v, _s, a in loads), default=0)
    issues: list[str] = []

    if e_machine != EM_AARCH64:
        issues.append(f"Architecture mismatch: e_machine={e_machine} (expected {EM_AARCH64} AArch64)")
    if interp and "linker64" not in interp:
        issues.append(f"Non-Android PT_INTERP detected: {interp}")
    glibc_hits = sorted(lib for lib in needed if lib in GLIBC_NEEDED_MARKERS)
    if glibc_hits:
        issues.append(f"glibc dependencies detected: {', '.join(glibc_hits)}")
    if not loads or min_load_align < PAGE_SIZE_16K:
        issues.append(
            f"PT_LOAD alignment {min_load_align} bytes < {PAGE_SIZE_16K} bytes (16 KB page size incompatible)"
        )

    return {
        "path": str(path),
        "is_elf": True,
        "arch": "AArch64" if e_machine == EM_AARCH64 else f"unknown({e_machine})",
        "interp": interp,
        "min_pt_load_align": min_load_align,
        "needed": needed,
        "status": "PASS" if not issues else "FAIL",
        "issues": issues,
    }


def iter_targets(args: list[str]) -> list[Path]:
    targets: list[Path] = []
    for raw in args:
        p = Path(raw)
        if p.is_file():
            targets.append(p)
        elif p.is_dir():
            for child in sorted(p.rglob("*")):
                if child.is_file():
                    targets.append(child)
    return targets


def main(argv: list[str]) -> int:
    if len(argv) < 2:
        print(f"Usage: {argv[0]} <elf-file-or-dir> [...]", file=sys.stderr)
        return 2

    results = [inspect_elf(target) for target in iter_targets(argv[1:])]
    print(json.dumps(results, indent=2))
    failed = any(r.get("status", "").startswith("FAIL") for r in results)
    return 1 if failed else 0


if __name__ == "__main__":
    raise SystemExit(main(sys.argv))
