# KiwaFish

**An Android-hosted Jellyfin Server runtime — research and feasibility phase.**

KiwaFish aims to run the **real upstream Jellyfin Server** on Android, with the smallest possible Android-specific compatibility layer. It is not a reimplementation of Jellyfin, a replacement media server, or a new client.

The long-term goal is to keep Jellyfin's backend, API, library management, plugins, and web interface as close to upstream as practical. KiwaFish should only own Android integration: process lifecycle, app-private data/config/cache paths, storage permissions and file access, networking, native dependencies, and the Android management UI.

> **Status: feasibility research. No Android server build is claimed to work yet.**
>
> First prove that the current Jellyfin Server can run inside an Android ARM64 process and serve its own Web UI on localhost. Do not start a full APK implementation until runtime and native-dependency questions are answered.

## Project principles

- **Upstream first:** track the official `jellyfin/jellyfin` source and releases. Keep Android changes isolated and small.
- **No feature reinvention:** Jellyfin remains responsible for server features and its API. KiwaFish adapts the runtime to Android.
- **Prove before packaging:** validate .NET hosting, Kestrel, native libraries, FFmpeg, storage and playback independently.
- **Android-native management:** eventually provide start/stop/status, logs, storage selection, permissions, and links to the local Web UI.
- **No unnecessary downloads or CI churn:** use small, reproducible proof-of-concept jobs. Do not build or publish an APK until feasibility gates pass.
- **ARM64 first:** initial target is `arm64-v8a`; other ABIs are out of scope until this works.

## Intended architecture

```text
KiwaFish Android app
  ├── Android lifecycle / foreground service
  ├── permissions and storage integration
  ├── configuration, data, cache and log directories
  ├── server process controller and diagnostics
  └── local Web UI launcher (WebView or browser)
             |
             v
      Jellyfin Server runtime
      (upstream source + minimal Android patches)
             |
             ├── Jellyfin API / Kestrel
             ├── library and metadata services
             ├── plugins and server configuration
             └── FFmpeg / native dependencies (compatibility to prove)
             |
             v
      http://127.0.0.1:<port>
             |
             v
      Jellyfin Web (served by the server)
```

This is the target, not a verified implementation. A Linux ARM64 binary is not automatically an Android binary: Android uses Bionic rather than glibc, and Android app runtime constraints differ from a conventional Linux server.

## First milestones

1. **Audit upstream:** record exact Jellyfin tag/commit, target framework, SDK, project references, native dependencies, and web-client packaging requirements.
2. **Runtime spike:** prove whether the current server's ASP.NET Core/Kestrel host can execute on Android ARM64 under supported .NET tooling. If not, document the blocker and compare alternatives before choosing one.
3. **Native dependency spike:** determine how SkiaSharp and FFmpeg are loaded, then test Android-compatible builds. Jellyfin's portable Linux ARM64 FFmpeg build is not assumed compatible with Android.
4. **Storage spike:** prove how media selected through Android's Storage Access Framework can be exposed to Jellyfin's path-based library scanner without copying entire libraries or requiring root.
5. **Local Web UI:** after the server starts, verify setup wizard, login, library scan, direct play, subtitles, and a client connection over localhost.
6. **Android manager:** build the minimal Kotlin app and foreground service around the proven runtime.
7. **Upstream update automation:** pin upstream versions, apply a small patch set, build/test, and report incompatibilities. Never blindly auto-merge upstream changes into Android patches.

## Important technical questions

- Does the current Jellyfin Server target framework/runtime support ASP.NET Core hosting on Android, not merely ordinary .NET Android applications?
- Can Kestrel bind to loopback and keep running under Android's foreground-service and background-execution rules?
- Can required .NET shared-framework assemblies and native dependencies be packaged legally and technically?
- Can Jellyfin's SkiaSharp/native graphics dependencies run on Android?
- Is an Android/NDK FFmpeg build practical, including codecs and filters Jellyfin expects?
- How can Android document URIs be mapped to stable filesystem paths? SAF grants do not generally provide ordinary POSIX paths.
- Which functions work without transcoding? Direct Play should be validated before attempting hardware/software transcoding.
- What changes are required for plugins, migrations, startup paths, and server updates?

## Upstream projects and references

- [Jellyfin Server](https://github.com/jellyfin/jellyfin) — upstream backend and API.
- [Jellyfin Web](https://github.com/jellyfin/jellyfin-web) — web client served by the server.
- [Jellyfin Android](https://github.com/jellyfin/jellyfin-android) — existing Android client; it is a client, not a server port.
- [Jellyfin FFmpeg](https://github.com/jellyfin/jellyfin-ffmpeg) — Jellyfin's FFmpeg fork/builds.
- [Jellyfin source build documentation](https://jellyfin.org/docs/general/installation/source/) — upstream build and packaging guidance.
- [Jellyfin server README](https://github.com/jellyfin/jellyfin/blob/master/README.md) — developer prerequisites and run instructions.
- [.NET for Android build properties](https://learn.microsoft.com/dotnet/android/building-apps/build-properties) — Android runtime identifiers and build configuration.
- [Kestrel documentation](https://learn.microsoft.com/aspnet/core/fundamentals/servers/kestrel) — ASP.NET Core web server.
- [Initial feasibility notes](docs/INITIAL_RESEARCH.md)
- [AI Studio task brief](docs/AI_STUDIO_BRIEF.md)

## Scope and non-goals

KiwaFish does not aim to rewrite Jellyfin's API or server features in Kotlin, invent a separate media-library engine, replace the existing Jellyfin Android client, promise transcoding or hardware acceleration before validation, or require root/custom ROM/a permanently running Linux distribution as an unstated prerequisite.

## Licensing and attribution

Jellyfin is free and open-source software. Before redistributing an APK or bundled runtime, inspect and comply with licenses and notices for Jellyfin, .NET, FFmpeg, SkiaSharp, plugins, and every bundled native dependency. Preserve upstream notices and clearly identify KiwaFish's Android-specific modifications.

## Development status

| Area | Status |
|---|---|
| Repository / project definition | Started |
| Upstream source audit | Initial research |
| Android .NET + ASP.NET Core hosting | Unproven |
| Kestrel on Android | Unproven |
| FFmpeg Android build | Unproven |
| SAF / filesystem integration | Unproven |
| Local Web UI | Not started |
| Android APK | Not started |
