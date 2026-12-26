# AI Studio task — KiwaFish initial audit and feasibility spike

You are working in **leaenojqdo/KiwaFish**. Read the repository README and `docs/INITIAL_RESEARCH.md` first.

## Mission

Investigate whether the **real upstream Jellyfin Server** can run inside an Android ARM64 app/process. KiwaFish is a thin Android adaptation/runtime layer, not a rewritten media server or a new client.

Long-term target:
- upstream Jellyfin Server backend and API remain the source of truth;
- Jellyfin Web is served locally by the server;
- KiwaFish handles Android lifecycle, app data/config/cache/log paths, permissions, storage integration, networking, native dependencies, and a small management UI;
- upstream updates should be easy to adopt by keeping Android patches isolated and minimal.

## Critical instruction: research and prove before coding

**Do not create a full Android app, do not add a speculative build workflow, do not download large toolchains, and do not trigger repeated GitHub Actions runs.** This first task is an audit and small proof-of-concept only.

Do not assume that:
- a Linux ARM64 Jellyfin binary runs on Android ARM64;
- a .NET Android app can automatically host the ASP.NET Core shared framework;
- Kestrel support on generic .NET platforms guarantees Android server hosting;
- Linux ARM64 FFmpeg works on Android (Android uses Bionic, while the documented Jellyfin portable Linux ARM64 builds target glibc);
- a SAF document URI is a filesystem path;
- the existing Jellyfin Android app is a server (it is a client).

## Research sources (start here)

1. Server source: https://github.com/jellyfin/jellyfin
2. Current server project: https://github.com/jellyfin/jellyfin/blob/master/Jellyfin.Server/Jellyfin.Server.csproj
3. Current SDK pin: https://github.com/jellyfin/jellyfin/blob/master/global.json
4. Server README/build instructions: https://github.com/jellyfin/jellyfin/blob/master/README.md
5. Web client: https://github.com/jellyfin/jellyfin-web
6. Existing Android client: https://github.com/jellyfin/jellyfin-android
7. Jellyfin FFmpeg: https://github.com/jellyfin/jellyfin-ffmpeg
8. FFmpeg portable builder: https://github.com/jellyfin/jellyfin-ffmpeg/tree/jellyfin/builder
9. Source build docs: https://jellyfin.org/docs/general/installation/source/
10. .NET Android build properties: https://learn.microsoft.com/dotnet/android/building-apps/build-properties
11. Kestrel docs: https://learn.microsoft.com/aspnet/core/fundamentals/servers/kestrel
12. Android SAF: https://developer.android.com/guide/topics/providers/document-provider
13. Android foreground services: https://developer.android.com/develop/background-work/services/foreground-services

The upstream branch moves. At the 2026-12-26 research snapshot, live master had `global.json` SDK 11.0.100 and `Jellyfin.Server.csproj` target `net11.0`. Re-check the exact tag/commit and record its SHA; do not rely on stale .NET 10 snippets.

## Required investigation

### 1. Pin and audit upstream
- Choose the current stable release/tag, not an unpinned moving branch, unless nightly is explicitly selected.
- Record tag, commit SHA, target framework, SDK, RID/build model, project references, native dependencies, and web-client version compatibility.
- Inspect server startup, hosting model, path/config arguments, FFmpeg discovery, SkiaSharp usage, plugin loading, and data directories.
- Keep upstream code untouched in the audit; propose a small patch series separately.

### 2. Answer the runtime question with evidence
Determine whether an Android app can load the actual ASP.NET Core shared framework and host Kestrel on `android-arm64` with currently supported .NET tooling.
- Distinguish Android app runtime support from ASP.NET Core server framework support.
- Check whether `Microsoft.AspNetCore.App` is available/usable in the Android workload and whether Kestrel dependencies compile and run.
- Build the smallest possible Android ARM64 test host that binds only to `127.0.0.1` and serves a trivial HTTP response, if supported.
- If not possible, provide exact compiler/runtime errors and official support references. Do not mask the problem with a Linux binary.

### 3. Native dependencies
- Inventory native dependencies (especially SkiaSharp and FFmpeg).
- Confirm Android-compatible packaging requirements and ABIs.
- Treat Jellyfin portable Linux ARM64 FFmpeg as incompatible until proven otherwise; it is documented for glibc.
- Assess whether an NDK FFmpeg build is realistic and what initial codecs/features are required.
- Do not attempt hardware transcoding in the first milestone.

### 4. Android storage
Explain the mismatch between Jellyfin filesystem paths and Android SAF document URIs.
Recommend a testable approach that does not require root and does not copy a user's entire media library by default. Explicitly note cloud/document-provider limitations.

### 5. Lifecycle/security
Assess foreground-service requirements, Android background execution, notification, local loopback binding, optional LAN access, and safe shutdown. Default to loopback; LAN exposure must be explicit and authenticated.

## Deliverables (commit to main)

1. Update `docs/INITIAL_RESEARCH.md` with evidence, tested versions, exact commands/results, and a clear go/no-go decision.
2. Add `docs/ANDROID_FEASIBILITY.md` with a dependency/platform matrix: Jellyfin Server/.NET, ASP.NET Core/Kestrel, SkiaSharp, FFmpeg, Jellyfin Web, Android SAF/storage, and Android service lifecycle.
3. Add only the smallest reproducible proof-of-concept code if the runtime spike is actually viable. Keep it isolated under `poc/`. If it is not viable, commit the evidence and do not create placeholder app code.
4. Update README status and next steps to match actual evidence.
5. Provide a concise report: what was verified, what failed, remaining blockers, files changed, commit SHA, and whether any Actions run was triggered.

## CI discipline

- No full release workflow.
- No APK signing/release setup.
- No large dependency downloads unless essential to the minimal proof and explicitly justified.
- Do not trigger Actions more than once, and only if a small reproducible test requires it.
- Prefer static source analysis and a minimal local/CI compile check first.
- Never report a build as successful unless the output proves it.

## Architecture guardrails

- Keep upstream server as the actual server. Do not reimplement Jellyfin endpoints, library logic, metadata, users, plugins, or playback.
- Keep Android-specific changes isolated in a thin adapter/patch layer.
- Do not make KiwaFish dependent on a web server running on a separate PC.
- Do not add unrelated features or a custom media client.
- Do not start UI polish before proving the engine.
