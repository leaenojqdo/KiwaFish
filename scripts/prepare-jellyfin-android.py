#!/usr/bin/env python3
"""Validate that pinned Jellyfin keeps net10.0 Linux asset references.

Android native assets are downloaded and packaged separately by the host workflow.
Do not replace these references with Android-TFM packages: Jellyfin.Server is
published as net10.0, not net10.0-android.
"""
from pathlib import Path
import sys

root = Path(sys.argv[1]).resolve()
project = (root / "src/Jellyfin.Drawing.Skia/Jellyfin.Drawing.Skia.csproj").read_text()
for reference in (
    'PackageReference Include="HarfBuzzSharp.NativeAssets.Linux"',
    'PackageReference Include="SkiaSharp.NativeAssets.Linux"',
):
    if reference not in project:
        raise SystemExit(f"Expected upstream server reference is missing: {reference}")
if "NativeAssets.Android" in project:
    raise SystemExit("Do not inject Android-TFM packages into Jellyfin's net10.0 server project.")
print("Validated upstream net10.0 native asset references; Android .so files are packaged separately.")
