# KiwaFish .NET Android host bridge

## Why the APK host changes

The existing `android/` Gradle application cannot load Jellyfin's managed assemblies by copying DLLs into its APK. It has no .NET runtime. The tested Android Kestrel experiment was a .NET Android application, so the integration now uses that proven runtime model for the actual host.

The first integrated APK is built from `android-dotnet/KiwaFish.AndroidHost.csproj`:
- .NET 10 Android with Mono runtime, ARM64 only, minimum Android API 30.
- A small native Android Activity and foreground Service.
- Genuine Jellyfin Server 12.4 publish output linked as managed assemblies into the .NET Android APK.
- App-local ASP.NET Core managed assemblies from the tested .NET 10.0.16 runtime pack, referenced alongside Jellyfin.
- The matching Jellyfin Web 12.4 production distribution built from the pinned web submodule.
- Android ARM64 native libraries selected from NuGet assets, including the Android Skia/HarfBuzz variants.

The old `android/` Gradle project and Kotlin classes remain in the repository as the earlier UI/storage prototype. They are not yet the entry point of this .NET-hosted APK. Reusing the Kotlin UI as an AAR can be evaluated after the real server host is proven; the immediate goal is not to block Jellyfin startup on a UI migration.

## Real upstream lifecycle

A minimal, reproducible patch is applied to the pinned Jellyfin submodule during CI:
- `RunEmbeddedAsync(args, cancellationToken)` invokes the upstream `Program.Main` path.
- `StopEmbedded()` requests `IHostApplicationLifetime.StopApplication()`.
- A cancellation requested before Kestrel starts is remembered and applied immediately after the real host starts.

All original argument parsing, path initialization, logging, migrations, dependency injection, CoreAppHost initialization, controllers, middleware, authentication, WebSockets, health checks and startup tasks remain upstream. The patch does not recreate Jellyfin endpoints.

The Android service reports READY only after it can successfully GET the actual Jellyfin `/health` endpoint. It does not report ready merely because the process or foreground service started.

## Storage and address

Persistent server state is under app-private storage:
- `files/jellyfin/data`
- `files/jellyfin/config`
- `files/jellyfin/cache`
- `files/jellyfin/logs`
- `files/jellyfin/runtime`
- `files/jellyfin/web`

The first device build creates a Jellyfin network configuration bound to `127.0.0.1`, with remote access disabled. The browser URL on the same phone is `http://127.0.0.1:8096`. LAN exposure is intentionally not enabled in this first integration.

## Build

Workflow: `.github/workflows/android-integrated-host.yml` (manual dispatch or a deliberate change to `android-dotnet/BUILD_TRIGGER`; no source-code push triggers a build by itself).

It verifies the exact pinned Server/Web submodule SHAs, applies the upstream lifecycle patch and exact-match Android native-asset preparation script in the CI checkout only, builds the matching Web distribution, publishes the real Server assemblies, adds app-local ASP.NET Core assemblies and Android native assets, then creates an ARM64 APK.

## Explicitly unverified / not included in this first milestone

- The complete Jellyfin dependency graph has not yet been proven to load under .NET Android Mono.
- Android 11 device startup of the real Jellyfin server has not yet been tested.
- The first-run setup wizard has not yet been confirmed in the phone browser.
- FFmpeg/FFprobe Android binaries are not bundled yet; playback/transcoding is a later milestone. The first goal is server startup and the real web setup wizard.
- SAF document-tree roots are not yet wired into Jellyfin's real library filesystem pipeline.
- The first build binds only to loopback; no LAN access is offered.
- Graceful stop is implemented through the upstream host lifetime patch, but must be verified on-device.

A successful APK compilation is not proof that Jellyfin starts. Device acceptance is: install, tap Start, wait for the real health endpoint, open the local URL, and see the genuine Jellyfin first-run web setup. Capture the complete startup log if any dependency or platform API fails.
