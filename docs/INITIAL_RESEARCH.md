# KiwaFish — initial technical research

**Research snapshot:** 2026-12-26  
**Phase:** feasibility study; no working Android server runtime has been demonstrated.

## 1. Goal

Run the upstream Jellyfin Server backend inside an Android app/process, rather than recreating Jellyfin's server features. Android-specific code should be a narrow adapter around the upstream server: lifecycle, paths, permissions, storage access, networking, native dependencies, and a small management UI.

Jellyfin Web is a separate project. The server can host its static distribution when supplied at startup; upstream documents the default local URL as `http://localhost:8096`. The Web client is a build/package input, not something KiwaFish should reimplement.

## 2. Current upstream snapshot

The live upstream `master` branch was inspected on 2026-12-26:

- `Jellyfin.Server/Jellyfin.Server.csproj` currently targets **`net11.0`**, uses `Microsoft.NET.Sdk.Web`, and outputs an executable named `jellyfin`.
- Upstream `global.json` currently pins SDK **11.0.100** with `rollForward: latestMinor`.
- The server project references multiple Jellyfin projects, including drawing/Skia, Live TV, HLS media encoding, database implementations, and Emby server implementations.
- The server README says the server is supported on major operating systems except FreeBSD; Android is not listed as a supported server platform.
- The server README says Web client static files are not included in the server repository; build or obtain `jellyfin-web/dist` and supply it with `--webdir`.
- The documented default local Web UI address is `http://localhost:8096`; API docs are at `/api-docs/swagger/index.html`.

**Important:** live upstream has moved beyond older .NET 10 references that may appear in cached search snippets. Inspect the exact tag/commit selected for a build and read its `global.json`, project files, and release notes. Do not hardcode today's branch state as a permanent requirement.

## 3. Main feasibility risks

### A. .NET Android is not the same as a Linux ARM64 server runtime

.NET for Android supports Android-specific runtime identifiers such as `android-arm64` for Android applications. That alone does not prove that the ASP.NET Core shared framework, the complete Jellyfin server dependency graph, or a generic `Microsoft.NET.Sdk.Web` executable can be hosted in an Android application.

.NET Android documentation describes Android app runtime packs and packaging. Kestrel documentation describes Kestrel as cross-platform on platforms supported by .NET, but this must be validated against the actual Android workload and ASP.NET Core framework availability. Build the smallest possible runtime spike before choosing an architecture.

Required proof:
1. A minimal Android ARM64 host starts the relevant .NET runtime.
2. It loads ASP.NET Core hosting assemblies.
3. Kestrel binds to `127.0.0.1` and serves a test response.
4. The same process can load actual Jellyfin server assemblies and boot far enough to expose a diagnostic endpoint.

If this fails, document the exact blocker and compare alternatives (for example, a bundled Linux userspace/proot environment versus a native Android port) with battery, storage, performance, lifecycle, and distribution trade-offs. Do not silently pivot to a different product.

### B. Native libraries and FFmpeg

Jellyfin uses FFmpeg for media probing and transcoding and recommends its Jellyfin-specific FFmpeg build. The Jellyfin FFmpeg portable builder documents Linux ARM64 builds targeting **glibc >= 2.28**. Android uses Bionic, not glibc. A Linux ARM64 archive must not be copied into an APK and assumed to work.

Required proof:
- Inventory every native library loaded by Jellyfin and its transitive dependencies.
- Determine whether SkiaSharp's Android native assets can satisfy server drawing requirements.
- Build/test FFmpeg for Android ARM64 using the Android NDK, with a clearly scoped initial codec/filter configuration.
- Verify probing and Direct Play first; treat transcoding as a later milestone.
- Record GPL/LGPL and third-party codec licensing implications for redistribution.

### C. Android storage model

Jellyfin's library scanner and metadata providers normally operate on filesystem paths. Android's Storage Access Framework returns document URIs and persisted access grants; it does not generally give apps a normal POSIX path to arbitrary cloud/document-provider files.

The proof of concept must answer how selected media reaches Jellyfin:
- app-specific/external directories with ordinary paths;
- MediaStore access for supported shared media;
- SAF URI access through a dedicated integration layer, if Jellyfin can consume streams or a virtual filesystem;
- or a deliberate copy/import workflow (last resort for large libraries).

Do not assume a SAF URI can be passed directly as a Jellyfin library path. Do not require root or copy a whole media collection without explicit user choice.

### D. Android process lifecycle and networking

A server that must remain reachable needs a foreground service with a visible notification and correct service type/permissions for the target Android version. Android may stop background work; the app must explain when the server is running and provide reliable start/stop controls.

Bind to loopback by default for the local Web UI. LAN access should be an explicit opt-in with clear network and security behavior. Do not expose an unauthenticated server to the LAN.

### E. Web client and Android client

- Upstream Web UI is `jellyfin/jellyfin-web`; package its built distribution into the server's expected web directory.
- Existing `jellyfin/jellyfin-android` is an Android **client** and can be studied for Android UX/integration, but it is not the server runtime.
- First validate the server's own Web UI in a WebView/browser at loopback. Consider client-app integration only after server boot and playback work.

## 4. Recommended proof-of-concept order

1. Pin an exact upstream Jellyfin tag/commit and capture commit SHA, SDK, target framework, and dependency versions.
2. Inspect all project references and native library loading paths.
3. On a normal Linux ARM64 host, build and run that exact upstream revision as a control.
4. In a separate tiny Android test project, test .NET runtime + ASP.NET Core/Kestrel loopback hosting.
5. Test Jellyfin server assemblies in that host. Do not start Android UI work yet.
6. Test FFmpeg/Skia native loading on Android.
7. Test one media folder through the proposed Android storage integration.
8. Only after these gates pass, create the Android manager app and CI packaging pipeline.

CI should run only targeted checks for each spike. Avoid repeated full builds, large downloads, or release APK jobs until there is a demonstrably viable runtime.

## 5. Sources

- Jellyfin Server: https://github.com/jellyfin/jellyfin
- Current server project file: https://github.com/jellyfin/jellyfin/blob/master/Jellyfin.Server/Jellyfin.Server.csproj
- Current SDK pin: https://github.com/jellyfin/jellyfin/blob/master/global.json
- Server developer README: https://github.com/jellyfin/jellyfin/blob/master/README.md
- Jellyfin Web client: https://github.com/jellyfin/jellyfin-web
- Jellyfin Android client: https://github.com/jellyfin/jellyfin-android
- Jellyfin FFmpeg: https://github.com/jellyfin/jellyfin-ffmpeg
- FFmpeg portable builder: https://github.com/jellyfin/jellyfin-ffmpeg/tree/jellyfin/builder
- Jellyfin source build docs: https://jellyfin.org/docs/general/installation/source/
- .NET for Android build properties: https://learn.microsoft.com/dotnet/android/building-apps/build-properties
- Kestrel: https://learn.microsoft.com/aspnet/core/fundamentals/servers/kestrel
- Android Storage Access Framework: https://developer.android.com/guide/topics/providers/document-provider
- Android foreground services: https://developer.android.com/develop/background-work/services/foreground-services

## 6. Decision gate

**Do not claim feasibility yet.** Move to implementation only after a minimal Android ARM64 proof demonstrates ASP.NET Core/Kestrel hosting and a clear path exists for Jellyfin's native dependencies and filesystem expectations. If a critical gate fails, report evidence and options instead of generating a large speculative app.
