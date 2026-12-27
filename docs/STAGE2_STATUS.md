> **Nota histórica:** este informe documenta una etapa anterior basada en Jellyfin v12.0 y en una arquitectura de adaptadores que no constituye el host integrado actual. La línea base vigente es Jellyfin Server/Web v12.4. Consultar [INTEGRATED_HOST_BUILD_STATUS.md](INTEGRATED_HOST_BUILD_STATUS.md) y [JELLYFIN_ANDROID_BOOTSTRAP.md](JELLYFIN_ANDROID_BOOTSTRAP.md).

# Estado de Etapa 2 — KiwaFish

Fecha: 2026-12-26

## 1. Proyectos upstream integrados (`jellyfin v12.0`, `6c073e19ddf604b2369c638716164fdab4c952dc`)

- Total de proyectos no-test en `upstream/jellyfin`: **24** (23 runtime + `Jellyfin.CodeAnalysis`).
- Solo 2 bibliotecas declaran `<FrameworkReference Include="Microsoft.AspNetCore.App" />` directamente: `MediaBrowser.Model.csproj` y `MediaBrowser.Common.csproj`. `Jellyfin.Server.csproj` usa `Microsoft.NET.Sdk.Web`.
- `Jellyfin.Api/` contiene **96 archivos `.cs`** que referencian `Microsoft.AspNetCore`.
- `engine/KiwaFish.Engine.Host` integra y referencia directamente 9 proyectos reales de `upstream/jellyfin`: `Jellyfin.Data`, `Jellyfin.Extensions`, `MediaBrowser.Model`, `MediaBrowser.Common`, `MediaBrowser.Controller`, `Emby.Naming`, `Jellyfin.Database.Implementations`, `Jellyfin.Database.Providers.Sqlite` y `Jellyfin.MediaEncoding.Keyframes`.

## 2. Evaluación real del runtime Android (`.NET 10.0.405` + NuGet)

Consultado directamente en `https://api.nuget.org/v3-flatcontainer/`:
- `microsoft.netcore.app.runtime.mono.android-arm64`: **HTTP 200** — `10.0.16` (26 versiones `10.x`) y `11.0.1` (12 versiones `11.x`).
- `microsoft.netcore.app.runtime.android-arm64` (CoreCLR integrado Android, **no** `linux-bionic-arm64`): **HTTP 200** — `10.0.16` y `11.0.1`.
- `microsoft.aspnetcore.app.runtime.android-arm64`: **HTTP 404** (no existe paquete oficial de runtime ASP.NET Core para `android-arm64`).

Por tanto, el servidor HTTP Kestrel/MVC de `Jellyfin.Server` **todavía no puede ejecutarse directamente en `android-arm64`**, fallando literalmente con:
```text
error NETSDK1082: There was no runtime pack for Microsoft.AspNetCore.App available for the specified RuntimeIdentifier 'android-arm64'.
```

## 3. Compilaciones y pruebas ejecutadas

- **`dotnet build upstream/jellyfin/Jellyfin.Server/Jellyfin.Server.csproj -c Release`**: **`Build succeeded. 0 Warning(s) 0 Error(s)`** (host `net10.0` sin regresiones tras el parche condicional).
- **`dotnet run --project engine/KiwaFish.Engine.Tests/KiwaFish.Engine.Tests.csproj -c Release`**: **`ALL 16 STAGE 2 TESTS PASSED.`** (salida `0`).
- **`python3 tests/verify_stage1.py`**: **`Stage 1 summary: 26 passed, 0 failed.`** (sin regresiones de Etapa 1).
- **`gradle -p android :app:compileDebugKotlin --no-daemon --console=plain`**: **`BUILD SUCCESSFUL in 58s`**.

### Matriz `android-arm64` (`dotnet build -c Release -r android-arm64 --self-contained true`)
- **OK (`0 Warning(s), 0 Error(s)`) — 13 proyectos upstream + shim:** `KiwaFish.AspNetCore.Abstractions`, `MediaBrowser.Model`, `MediaBrowser.Common`, `Emby.Naming`, `MediaBrowser.Controller`, `Jellyfin.Database.Providers.Sqlite`, `Jellyfin.Drawing`, `Jellyfin.Drawing.Skia`, `Jellyfin.MediaEncoding.Hls`, `MediaBrowser.MediaEncoding`, `Emby.Photos`, `MediaBrowser.LocalMetadata`, `MediaBrowser.XbmcMetadata`.
  *(En Etapa 1/base también quedaron verificados `Jellyfin.Data`, `Jellyfin.Extensions`, `Jellyfin.Database.Implementations` y `Jellyfin.MediaEncoding.Keyframes`.)*
- **Pendientes con error literal:**
  - `src/Jellyfin.Networking`: `CS0012: The type 'HttpRequest' is defined in an assembly that is not referenced... Microsoft.AspNetCore.Http.Abstractions` (propagación de `RuntimeIdentifier` al `ProjectReference` de `MediaBrowser.Common`).
  - `src/Jellyfin.LiveTv`: `M3UTunerHost.cs(27,17): error CS0234: The type or namespace name 'Net' does not exist in the namespace 'Microsoft'` (`Microsoft.Net.Http.Headers`).
  - `MediaBrowser.Providers`: `Plugins/Tmdb/Api/TmdbController.cs(3,28): error CS0234: ... 'Authorization' ... 'Microsoft.AspNetCore'`.
  - `Jellyfin.Server.Implementations`: `Security/AuthorizationContext.cs(17,17): error CS0234: ... 'Net' ... 'Microsoft'`.
  - `Emby.Server.Implementations`, `Jellyfin.Api`, `Jellyfin.Server`: `NETSDK1082` (`Microsoft.AspNetCore.App` ausente para `android-arm64`).

## 4. Parche mínimo y contrato Kotlin <-> motor

- Parche guardado en `engine/patches/0001-decouple-aspnetcore-android.patch` (solo afecta builds `android-*`; host `net10.0` queda intacto).
- Contrato JSON compartido: `engine/KiwaFish.Engine.Host/KiwaFishEngineJsonBridge.cs` ↔ `android/app/src/main/kotlin/com/kiwafish/app/EngineBridge.kt` (`probe`, `start`, `status`, `stop`).
- `KiwaFishServerService` crea los directorios canónicos (`data`, `cache`, `config`, `logs`, `web`) y reporta honestamente `READY_PENDING_HTTP_HOST` (sin endpoints falsos).
