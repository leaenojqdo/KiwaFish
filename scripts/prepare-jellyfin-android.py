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

# The pinned upstream .editorconfig promotes CA1860 to an error. SDK 10.0.405
# reports this analyzer suggestion in several untouched upstream files. Lower
# only this diagnostic to an IDE suggestion in the ephemeral CI checkout; keep
# every other analyzer severity and TreatWarningsAsErrors unchanged.
editorconfig_path = root / ".editorconfig"
editorconfig = editorconfig_path.read_text()
strict_ca1860 = "dotnet_diagnostic.CA1860.severity = error"
if editorconfig.count(strict_ca1860) != 1:
    raise SystemExit("Expected exactly one strict CA1860 severity setting in upstream .editorconfig.")
editorconfig_path.write_text(
    editorconfig.replace(strict_ca1860, "dotnet_diagnostic.CA1860.severity = suggestion", 1)
)
if "dotnet_diagnostic.CA1860.severity = suggestion" not in editorconfig_path.read_text():
    raise SystemExit("Failed to apply the scoped CA1860 analyzer override.")

print("Validated upstream net10.0 native assets; Android .so files are separate.")
print("Scoped CA1860 to suggestion for this ephemeral build; all other analyzer rules remain strict.")
