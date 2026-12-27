#!/usr/bin/env python3
"""Apply KiwaFish's minimal Android native-asset selection to the pinned Jellyfin checkout."""
from pathlib import Path
import sys

root = Path(sys.argv[1]).resolve()

def replace_exact(relative: str, old: str, new: str) -> None:
    path = root / relative
    data = path.read_bytes()
    needle = old.encode("utf-8")
    replacement = new.encode("utf-8")
    count = data.count(needle)
    if count != 1:
        raise SystemExit(f"{relative}: expected one exact match, found {count}")
    path.write_bytes(data.replace(needle, replacement, 1))

replace_exact(
    "Directory.Packages.props",
    '    <PackageVersion Include="HarfBuzzSharp.NativeAssets.Linux" Version="8.3.1.5" />',
    '    <PackageVersion Include="HarfBuzzSharp.NativeAssets.Linux" Version="8.3.1.5" />\n'
    '    <PackageVersion Include="HarfBuzzSharp.NativeAssets.Android" Version="8.3.1.5" />',
)
replace_exact(
    "Directory.Packages.props",
    '    <PackageVersion Include="SkiaSharp.NativeAssets.Linux" Version="3.119.4" />',
    '    <PackageVersion Include="SkiaSharp.NativeAssets.Linux" Version="3.119.4" />\n'
    '    <PackageVersion Include="SkiaSharp.NativeAssets.Android" Version="3.119.4" />',
)
replace_exact(
    "src/Jellyfin.Drawing.Skia/Jellyfin.Drawing.Skia.csproj",
    '    <PackageReference Include="HarfBuzzSharp.NativeAssets.Linux" />',
    '    <PackageReference Include="HarfBuzzSharp.NativeAssets.Linux" Condition="\'$(KiwaFishAndroid)\' != \'true\'" />\n'
    '    <PackageReference Include="HarfBuzzSharp.NativeAssets.Android" Condition="\'$(KiwaFishAndroid)\' == \'true\'" />',
)
replace_exact(
    "src/Jellyfin.Drawing.Skia/Jellyfin.Drawing.Skia.csproj",
    '    <PackageReference Include="SkiaSharp.NativeAssets.Linux" />',
    '    <PackageReference Include="SkiaSharp.NativeAssets.Linux" Condition="\'$(KiwaFishAndroid)\' != \'true\'" />\n'
    '    <PackageReference Include="SkiaSharp.NativeAssets.Android" Condition="\'$(KiwaFishAndroid)\' == \'true\'" />',
)
print("Applied Android ARM64 SkiaSharp and HarfBuzzSharp native asset selection.")
