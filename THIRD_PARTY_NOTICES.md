# Third-party notices

## Jellyfin Server and Jellyfin Web

KiwaFish packages the upstream Jellyfin server and web client:

- [jellyfin/jellyfin](https://github.com/jellyfin/jellyfin), tag `v12.4`, commit `83d0d0e7f76e23e2e085c8ff67d28b772d35967d` — **GPL-2.0-only**.
- [jellyfin/jellyfin-web](https://github.com/jellyfin/jellyfin-web), tag `v12.4`, commit `0a580ce8df89282dfd120b6d5efb8e106da23bd5` — **GPL-2.0-only**.

The repository-level KiwaFish distribution is therefore licensed under GPL-2.0-only. The exact upstream revisions, Android patches and build scripts are recorded in this repository.

## FFmpeg / FFprobe

The current Android build script fetches [FFmpeg/FFmpeg](https://github.com/FFmpeg/FFmpeg) tag `n8.1.3`, commit `1041abdc962f4cc4f394aa8de9dc5236c0c3b9e7`.

- Default profile (`--disable-gpl --disable-nonfree`): **LGPL-2.1-or-later**.
- Optional `--gpl` profile (`--enable-gpl --enable-version3 --disable-nonfree`): **GPL-3.0-or-later**.
- `jellyfin-ffmpeg` appears in `native/ffmpeg/LOCK.json` only as a historical/optional reference; the current script does not build it.

The corresponding license texts are in `LICENSES/`; see [native/ffmpeg/LICENSES.md](native/ffmpeg/LICENSES.md) for the build-profile distinction.

## Build tools

The active Android host uses .NET 10 / Mono and the Android workload. Jellyfin is built from its pinned upstream source. FFmpeg is built with the Android NDK and the checked-in script. Tooling itself remains under its own upstream licenses.

## Distribution reminder

Before publishing an APK, record the exact FFmpeg build profile, include the corresponding source and build instructions for GPL/LGPL components, and audit the complete licenses of the packaged .NET/Jellyfin transitive dependencies. This notice identifies the principal upstream components; it is not a substitute for a complete release SBOM and source-compliance review.
