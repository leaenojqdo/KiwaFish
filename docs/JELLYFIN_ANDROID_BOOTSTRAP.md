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

1. **Managed runtime in the APK.** The existing Android application is a Kotlin/Gradle app. It does not currently package or initialize the .NET Android runtime, and no Kotlin-to-managed engine bridge is wired. The isolated .NET Android/Kestrel experiment proves the runtime and ASP.NET Core assemblies can run on the target Android 11 ARM64 device, but it is not yet an embedding solution for this Kotlin APK.
2. **Reusable server lifecycle.** Upstream `Program.Main` is a process entry point and uses console lifetime and a blocking wait-for-shutdown flow. The Android service needs an explicit start/stop API with cancellation and orderly host disposal. The adaptation should extract/reuse the upstream startup orchestration with minimal, auditable changes; it must not start a second independent server or use `Environment.Exit` to stop the Android process.
3. **Paths and Android storage.** Supply app-private persistent data/config/log/cache paths and a real Android-aware filesystem implementation. SAF library roots need to be integrated through Jellyfin's actual filesystem abstractions; merely storing tree URIs in preferences does not make Jellyfin able to scan them.
4. **HTTP host.** Preserve Jellyfin's ASP.NET Core middleware, controllers, authentication, Range responses, WebSockets and static web hosting. Bind loopback by default; LAN binding must be an explicit user setting. The device PoC already verified Kestrel HTTP, Range and WebSocket behavior on Android 11, but not the full Jellyfin pipeline.
5. **Web client.** Build the pinned `jellyfin-web` revision and package its actual distribution into the APK. Stage it into the configured Jellyfin web path before server startup, then verify the first-run setup page through the actual server URL.
6. **Native dependencies.** Audit the full upstream dependency closure (including SkiaSharp, SQLite provider, FFmpeg/FFprobe and platform-specific libraries) for Android ARM64. Do not assume that the existing placeholder adapters or a Linux runtime pack make those dependencies Android-compatible.

## Current honest status

- Pinned upstream Server/Web source: yes.
- Kestrel on Android 11 ARM64: verified separately, including HTTP Range and WebSocket echo.
- Foreground service shell: present, but it currently provisions state and does **not** host Jellyfin.
- Kotlin-to-.NET runtime bridge: not implemented.
- Real Jellyfin server startup on Android: not implemented or device-tested.
- Jellyfin Web distribution inside the app: not yet built/packaged.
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
