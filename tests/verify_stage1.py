"""Stage 1 integrity checks for KiwaFish repository preparation."""
from __future__ import annotations

import json
import pathlib
import re
import sys
import xml.etree.ElementTree as ET

ROOT = pathlib.Path(__file__).resolve().parent.parent
failures: list[str] = []
passed = 0


def check(cond: bool, msg: str) -> None:
    global passed
    if cond:
        passed += 1
        print(f"[PASS] {msg}")
    else:
        failures.append(msg)
        print(f"[FAIL] {msg}")


# 1. Directory separation
for rel in ("android", "upstream", "engine", "engine/adapters", "engine/patches", "web", "native", "scripts", "tests"):
    check((ROOT / rel).is_dir(), f"Directory exists: {rel}/")

# 2. Pinned upstream lockfile & real extracted sources
lock_path = ROOT / "upstream/LOCK.json"
check(lock_path.is_file(), "upstream/LOCK.json exists")
lock = json.loads(lock_path.read_text(encoding="utf-8"))

jf_dir = ROOT / "upstream/jellyfin"
web_dir = ROOT / "upstream/jellyfin-web"
check((jf_dir / "Jellyfin.sln").is_file(), "upstream/jellyfin/Jellyfin.sln exists")
check((jf_dir / "LICENSE").is_file(), "upstream/jellyfin/LICENSE exists")

global_json = json.loads((jf_dir / "global.json").read_text(encoding="utf-8"))
expected_sdk = lock["repositories"]["jellyfin"]["expectedSdkVersion"]
check(global_json.get("sdk", {}).get("version") == expected_sdk, f"global.json SDK matches lockfile ({expected_sdk})")

web_pkg = json.loads((web_dir / "package.json").read_text(encoding="utf-8"))
expected_web_ver = lock["repositories"]["jellyfin-web"]["expectedPackageVersion"]
expected_web_lic = lock["repositories"]["jellyfin-web"]["expectedLicense"]
check(web_pkg.get("version") == expected_web_ver, f"jellyfin-web package.json version matches {expected_web_ver}")
check(web_pkg.get("license") == expected_web_lic, f"jellyfin-web package.json license matches {expected_web_lic}")

# 3. Native dependency versions match Directory.Packages.props
props_text = (jf_dir / "Directory.Packages.props").read_text(encoding="utf-8")
deps_matrix = json.loads((ROOT / "native/DEPS_MATRIX.json").read_text(encoding="utf-8"))
for dep in deps_matrix["dependencies"]:
    if dep["name"] == "SkiaSharp":
        m = re.search(r'Include="SkiaSharp"\s+Version="([^"]+)"', props_text)
        check(bool(m) and m.group(1) == dep["upstreamVersion"], f"SkiaSharp version aligned ({dep['upstreamVersion']})")
    elif dep["name"] == "HarfBuzzSharp":
        m = re.search(r'Include="HarfBuzzSharp\.NativeAssets\.Linux"\s+Version="([^"]+)"', props_text)
        check(bool(m) and m.group(1) == dep["upstreamVersion"], f"HarfBuzzSharp version aligned ({dep['upstreamVersion']})")
    elif dep["name"] == "PDFtoImage":
        m = re.search(r'Include="PDFtoImage"\s+Version="([^"]+)"', props_text)
        check(bool(m) and m.group(1) == dep["upstreamVersion"], f"PDFtoImage version aligned ({dep['upstreamVersion']})")

# 4. Android manifest invariants (no broad storage permissions)
manifest_text = (ROOT / "android/app/src/main/AndroidManifest.xml").read_text(encoding="utf-8")
for forbidden in ("READ_EXTERNAL_STORAGE", "WRITE_EXTERNAL_STORAGE", "READ_MEDIA_IMAGES", "READ_MEDIA_VIDEO", "MANAGE_EXTERNAL_STORAGE"):
    check(forbidden not in manifest_text, f"Manifest omits broad permission: {forbidden}")

# 5. Network security config allows cleartext only on loopback
nsc_root = ET.parse(ROOT / "android/app/src/main/res/xml/network_security_config.xml").getroot()
base_cfg = nsc_root.find("base-config")
check(base_cfg is not None and base_cfg.attrib.get("cleartextTrafficPermitted") == "false", "Base cleartext disabled")
domains = [d.text.strip() for d in nsc_root.findall("./domain-config/domain") if d.text]
check(set(domains) == {"127.0.0.1", "localhost"}, f"Cleartext restricted to loopback only ({domains})")

# 6. No hard Shizuku dependency in Gradle
gradle_app = (ROOT / "android/app/build.gradle.kts").read_text(encoding="utf-8")
check("shizuku" not in gradle_app.lower(), "No hard Shizuku dependency in android/app/build.gradle.kts")

print(f"\nStage 1 summary: {passed} passed, {len(failures)} failed.")
sys.exit(1 if failures else 0)
