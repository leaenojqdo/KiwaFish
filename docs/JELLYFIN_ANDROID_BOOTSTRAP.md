# Jellyfin 12.4 Android integration: real server bootstrap

## Goal for the first integrated APK

The first meaningful device build must start the **upstream Jellyfin Server 12.4 application**, serve its matching Jellyfin Web bundle, and expose the real first-run setup flow at a URL the user can open in the phone browser. A Kestrel health endpoint or a hand-written imitation of Jellyfin is not an acceptable substitute.

Pinned upstream revisions are defined in `upstream/LOCK.json`:
- Server: `jellyfin/jellyfin` tag `v12.4`, commit `83d0d0e7f76e23e2e085c8ff67d28b772d35967d`.
- Web: `jellyfin/jellyfin-web` tag `v12.4`, commit `0a580ce8df89282dfd120b6d5efb8e106da23bd5`.

## Verified upstream startup path

At the pinned server revision:
- `Jellyfin.Server/Jellyfin.Server.csproj` is an executable `Microsoft.NET.Sdk.Web` project targeting `net10.0`.
- `Jellyfin.Server/Program.cs` exposes `Jellyfin.Server.Program.Main(string[] args)`.
- `Program.Main` parses `StartupOptions`, creates the real `ServerApplicationPaths`, initializes logging/configuration, runs the setup server and migrations, constructs the real `CoreAppHost`, builds the ASP.NET Core host, initializes Jellyfin services, starts the host and awaits shutdown.
- The real web pipeline is configured in `Jellyfin.Server/Startup.cs`; it registers Jellyfin API controllers, authentication/authorization, WebSockets, health checks and serves the configured web client from the server's web path.

This is the integration point. KiwaFish must preserve the upstream dependency graph and startup/migration/service-registration path. It must not replace `Program.Main` with the existing adapter classes, manually recreate Jellyfin routes, or claim readiness after only provisioning directories.

## Android-specific work required

1. **Managed runtime in the APK.** A separate `android-dotnet/` .NET Android host project now packages the Mono Android runtime and loads the upstream Server assemblies from app-private storage. The old Kotlin/Gradle application is not the APK entry point for this experiment; its UI/storage prototype remains separate. The runtime-loading bridge has not yet been compiled or device-tested with Jellyfin itself.
2. **Reusable server lifecycle.** A minimal CI-applied patch now exposes `RunEmbeddedAsync` and `StopEmbedded` around the upstream `Program.Main` and `IHostApplicationLifetime`. It preserves upstream startup and adds cancellation-aware shutdown. This still needs a real build and device verification.
3. **Paths and Android storage.** The new host supplies app-private persistent data/config/log/cache/runtime/web paths. SAF library roots still need to be integrated through Jellyfin's actual filesystem abstractions; merely storing tree URIs in preferences does not make Jellyfin able to scan them.
4. **HTTP host.** The new host invokes the real upstream server pipeline, which owns Kestrel, middleware, controllers, authentication, Range responses, WebSockets and static web hosting. Its first-run network configuration forces loopback only and disables LAN autodiscovery. The device PoC verified Kestrel HTTP, Range and WebSocket behavior on Android 11, but not the full Jellyfin pipeline. During startup the upstream SetupServer serves a status HTML page with HTTP 503; the app recognizes that page as an available startup screen, while the browser polls the upstream status route and reloads into the real server once ready. The service monitors the embedded Program task and reports deferred startup exceptions.
5. **Web client.** The CI workflow now builds the pinned `jellyfin-web` revision and includes its production distribution as APK assets. Runtime staging and the actual first-run setup page still require build/device verification. The embedded startup status page intentionally responds with HTTP 503 while the main Jellyfin host initializes; the Android service treats that HTML page as available and monitors the upstream startup task until it exits or is stopped.
6. **Native dependencies.** The build preparation selects Android SkiaSharp/HarfBuzz native assets and collects Android ARM64 NuGet libraries. SQLite/native dependency completeness still needs to be checked in the build and on-device. FFmpeg/FFprobe Android binaries are a later milestone.

## Current honest status

- Pinned upstream Server/Web source: yes.
- Kestrel on Android 11 ARM64: verified separately, including HTTP Range and WebSocket echo.
- .NET Android host project, foreground service, asset loader and loopback URL UI: implemented in source; build and runtime remain unverified.
- Kotlin-to-.NET bridge: intentionally not used for this first APK; a small .NET Android UI owns the server.
- Real Jellyfin server startup on Android: not yet built or device-tested.
- Jellyfin Web packaging: CI build step added, not yet validated.
- First-run setup page from Jellyfin: not yet demonstrated.

## Acceptance criteria for the first integrated APK

The build is ready for device testing only when all of these are true:

- The APK contains the Android-compatible managed runtime and the real Jellyfin Server 12.4 assemblies/dependencies.
- Pressing Start launches the actual Jellyfin startup/migration/service pipeline from the Android foreground service.
- The app reports **ready only after** the real HTTP host is listening and the server responds.
- Opening the displayed URL in the phone browser shows the genuine Jellyfin Web first-run setup wizard, not a diagnostic page or placeholder.
- Stop performs graceful host shutdown and releases database/file resources.
- The server continues to use app-private persistent paths after app restarts.

Until these criteria are met, the app must label the server as not integrated rather than reporting a successful Jellyfin startup.
