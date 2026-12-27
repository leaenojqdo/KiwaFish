> **Nota histórica:** este informe documenta una etapa anterior basada en Jellyfin v12.0 y en una arquitectura de adaptadores que no constituye el host integrado actual. La línea base vigente es Jellyfin Server/Web v12.4. Consultar [INTEGRATED_HOST_BUILD_STATUS.md](INTEGRATED_HOST_BUILD_STATUS.md) y [JELLYFIN_ANDROID_BOOTSTRAP.md](JELLYFIN_ANDROID_BOOTSTRAP.md).

# KiwaFish — Estado de Etapa 3

**Fecha de verificación:** 2026-12-26  
**Línea base upstream:** `jellyfin v12.0` (`6c073e19ddf604b2369c638716164fdab4c952dc`) + `jellyfin-web v12.0` (`0e83c6a724b31f3e9b5a499244331a288c060a4a`)  
**Parche upstream condicional:** `engine/patches/0001-decouple-aspnetcore-android.patch` (activo solo cuando `$(RuntimeIdentifier.StartsWith('android-'))`; `Jellyfin.Server` `net10.0` host sin regresiones)

> **Alcance real:** Esta etapa integra y valida los adaptadores de almacenamiento, `DirectoryService`, SAF/`ContentResolver`, SQLite real upstream (`SqliteDatabaseProvider` + `JellyfinDbContext`), validación de host HTTP/puerto y ciclo de vida Android (`EngineController` + `KiwaFishServerService`). **No** resuelve aún el runtime ASP.NET Core / Kestrel / MVC en `android-arm64` (`NETSDK1082`), **no** se ha ejecutado en emulador/dispositivo físico Android y **no** se han lanzado GitHub Actions ni APK firmados.

---

## 1. Artefactos creados y actualizados en Etapa 3

| Componente | Ruta | Función |
| --- | --- | --- |
| Proyecto adaptadores | `engine/adapters/KiwaFish.Android.Adapters.csproj` | Referencia bibliotecas reales upstream (`Jellyfin.Data`, `Jellyfin.Extensions`, `MediaBrowser.Model`, `MediaBrowser.Common`, `MediaBrowser.Controller`, `Emby.Naming`, `Jellyfin.Database.Implementations`, `Jellyfin.Database.Providers.Sqlite`, `Jellyfin.MediaEncoding.Keyframes`). Añadido a `engine/KiwaFish.Engine.slnx`. |
| Clasificación de almacenamiento | `engine/adapters/Storage/LibraryStorageCapabilities.cs` | Modela 5 clases reales (`AppPrivatePosix`, `SharedStorageScoped`, `SafLocalTree`, `SafCloudOrVirtual`, `UnmappedResource`) y estado `RequiresReauthorization`. |
| Adaptador `IFileSystem` + SAF | `engine/adapters/Storage/KiwaFishFileSystemAdapter.cs` | Implementa `MediaBrowser.Model.IO.IFileSystem` completo consumido directamente por el `DirectoryService` real upstream; integra `ISafDocumentProvider` (`HasPersistentPermission`, `OpenReadStream`), lanza `UnauthorizedAccessException` ante permisos revocados y bloquea operaciones destructivas (`DeleteFile`/movimientos/enlaces) sobre `content://`. |
| Config HTTP y sonda de puerto | `engine/adapters/Hosting/KiwaFishHttpHostConfig.cs` | `KiwaFishHttpHostConfig` (loopback `127.0.0.1:8096` por defecto, LAN `0.0.0.0` opcional, `NormalizedBaseUrl`, `WebClientPath`, `AllowedWebOrigins`, rango `1024..65535`) y `KiwaFishPortValidator.Probe` TCP real. |
| SQLite real upstream | `engine/adapters/Persistence/KiwaFishSqliteStorage.cs` | Envuelve `SqliteDatabaseProvider`, `JellyfinDbContext` y `NoLockBehavior` reales; implementa `KiwaFishApplicationPaths : IApplicationPaths` (incluyendo `TrickplayPath` y `CreateAndCheckMarker` con detección de marcadores `.jellyfin-*` en conflicto). Rechaza `DataPath` dentro de `CachePath`, aplica WAL + `synchronous=NORMAL`, `PRAGMA integrity_check`, `MigrationBackupFast` (con checkpoint previo), `RestoreBackupFast` y `PRAGMA wal_checkpoint(TRUNCATE)` al detener. |
| Host del motor | `engine/KiwaFish.Engine.Host/EngineBootstrapContract.cs`, `KiwaFishEngineBootstrap.cs`, `KiwaFishEngineJsonBridge.cs`, `KiwaFish.Engine.Host.csproj` | Conecta `KiwaFishFileSystemAdapter`, `MediaBrowser.Controller.Providers.DirectoryService`, `KiwaFishSqliteStorage` y `KiwaFishPortValidator`. Nuevas acciones JSON: `check_port`, `register_library`, `list_libraries`, `enumerate_library`, `backup_db`. |
| Pruebas Etapa 3 | `engine/KiwaFish.Engine.Tests/Program.cs` | 25 pruebas automatizadas sobre almacenamiento, `DirectoryService`, SAF, SQLite real, puertos TCP reales, puente JSON y regresión `Emby.Naming`. |
| Puente SAF Android | `android/app/src/main/kotlin/com/kiwafish/app/SafStorageBridge.kt` | Persistencia en `SharedPreferences` de árboles SAF autorizados, `forgetTree`, `buildAuthorizeTreeIntent`, `openInputStream`, `openTrackedReadFd`, `detachFd`, `closeAllTrackedFds`, detección de revocación y `requiresReauthorization`. |
| Controlador de ciclo de vida | `android/app/src/main/kotlin/com/kiwafish/app/EngineController.kt` | Singleton de aplicación desacoplado de `Activity` con callbacks `Listener`, persistencia de política, comprobación real `ServerSocket` de puerto, `sqliteDatabasePath`, `prepareEngineStart`, `markStopped`, `markFaulted`, `refreshStorage`. |
| Servicio en primer plano | `android/app/src/main/kotlin/com/kiwafish/app/KiwaFishServerService.kt` | `specialUse`, notificación persistente con acciones Abrir y Detener, `onTimeout()` (Android 15+) y limpieza de FDs rastreados a través de `EngineController`. |
| UI Android mínima | `android/app/src/main/kotlin/com/kiwafish/app/MainActivity.kt` | Listener en `onStart`/`onStop`, manejo de `ForegroundServiceStartNotAllowedException` (Android 12+), botones **Reautorizar**/**Quitar** por raíz SAF, botón de verificación de puerto en vivo y visualización de ruta SQLite y bloqueos. |

---

## 2. Correcciones aplicadas durante la verificación

1. **`KiwaFishApplicationPaths` (`IApplicationPaths` v12.0):** Se añadieron los miembros faltantes `TrickplayPath` y `CreateAndCheckMarker(string path, string markerName, bool recursive = false)` replicando el chequeo de marcadores `.jellyfin-*` de `BaseApplicationPaths.cs`.
2. **`JellyfinDbContext` (v12.0):** Se actualizó la construcción para pasar los 4 parámetros requeridos (`DbContextOptions<JellyfinDbContext>`, `ILogger<JellyfinDbContext>`, `IJellyfinDatabaseProvider`, `IEntityFrameworkCoreLockingBehavior`) usando `NoLockBehavior` real de upstream.
3. **Consistencia de backup SQLite:** `KiwaFishSqliteStorage.BackupAsync` ahora ejecuta `CheckpointAndShutdownAsync` (`PRAGMA wal_checkpoint(TRUNCATE)` + `ClearAllPools`) antes de invocar `MigrationBackupFast`, asegurando que las páginas del WAL queden volcadas en `jellyfin.db` antes de la copia.

---

## 3. Resultados exactos de compilación y pruebas

| Verificación | Comando | Resultado exacto |
| --- | --- | --- |
| Pruebas Etapa 3 (host `net10.0`) | `dotnet run --project engine/KiwaFish.Engine.Tests/KiwaFish.Engine.Tests.csproj -c Release` | **EXIT 0 — `ALL 25 STAGE 3 TESTS PASSED.`** |
| Adaptadores `android-arm64` | `dotnet build engine/adapters/KiwaFish.Android.Adapters.csproj -c Release -r android-arm64 --self-contained true -v minimal` | **EXIT 0 — `Build succeeded. 0 Warning(s) 0 Error(s)`** |
| Host del motor `android-arm64` | `dotnet build engine/KiwaFish.Engine.Host/KiwaFish.Engine.Host.csproj -c Release -r android-arm64 --self-contained true -v minimal` | **EXIT 0 — `Build succeeded. 0 Warning(s) 0 Error(s)`** |
| Kotlin Android (`compileDebugKotlin`) | `gradle -p android :app:compileDebugKotlin --no-daemon --console=plain` | **EXIT 0 — `BUILD SUCCESSFUL in 45s`** |
| Regresión Etapa 1 | `python3 tests/verify_stage1.py` | **EXIT 0 — `Stage 1 summary: 26 passed, 0 failed.`** |

### Cobertura de las 25 pruebas Etapa 3

- Clasificación de las 5 clases de almacenamiento + marca de reautorización para SAF revocado.
- `DirectoryService` real upstream enumerando POSIX privado y árbol `content://`.
- Lectura de bytes reales vía `OpenReadStream` en proveedor SAF simulado.
- Excepción `UnauthorizedAccessException` al acceder a URI SAF revocada.
- Bloqueo de `DeleteFile` destructivo sobre URI `content://`.
- Rechazo de `jellyfin.db` dentro de `CachePath`.
- Sondas TCP reales: detección de puerto ocupado (`16201`), puerto liberado (`16201`) y rechazo de puerto privilegiado (`80`).
- Puente JSON: `start` (`ReadyPendingHttpHost`), `BaseUrl`/`webClientPath` normalizados, creación real de DB SQLite WAL con `integrity_check=ok` mediante `SqliteDatabaseProvider` + `JellyfinDbContext`, `register_library`, `enumerate_library`, `backup_db` (`MigrationBackupFast`) y `stop` con checkpoint WAL.
- Regresiones: `Emby.Naming` y backends GPU de escritorio deshabilitados.

---

## 4. Bloqueos pendientes (heredados / sin ocultar)

- **`NETSDK1082` en ASP.NET Core Android:** `Microsoft.AspNetCore.App.Runtime.android-arm64` devuelve **HTTP 404** en NuGet. Por ello `Emby.Server.Implementations`, `Jellyfin.Api` y `Jellyfin.Server` siguen bloqueados para `android-arm64`, y el motor reporta honestamente `ReadyPendingHttpHost`.
- **Dependencias ASP.NET/HTTP residuales en bibliotecas upstream (`android-arm64`):**
  - `src/Jellyfin.Networking`: `CS0012` en `HttpRequest` (propagación de `RuntimeIdentifier` a `ProjectReference` de `MediaBrowser.Common`).
  - `src/Jellyfin.LiveTv`: `M3UTunerHost.cs(27,17): error CS0234` (`Microsoft.Net.Http.Headers`).
  - `MediaBrowser.Providers`: `TmdbController.cs(3,28): error CS0234` (`Microsoft.AspNetCore.Authorization`).
  - `Jellyfin.Server.Implementations`: `AuthorizationContext.cs(17,17): error CS0234` (`Microsoft.Net.Http.Headers`).
- **Pendiente para etapas posteriores (no ejecutado):** hosting HTTP/Kestrel/MVC real dentro del APK, ejecución real del motor .NET CoreCLR embebido desde Kotlin, pruebas en emulador/dispositivo físico Android (SAF real, `ForegroundService`, `onTimeout`), FFmpeg/FFprobe Android y empaquetado de `jellyfin-web`.
- **Limitación conocida de `MigrationBackupFast` upstream:** la clave usa formato `yyyyMMddhhmmss` (resolución de 1 segundo sin sobrescritura), por lo que dos backups en el mismo segundo colisionan en `File.Copy`.
- **Sin `.git` local:** el workspace no contiene directorio `.git`; los cambios no están comiteados ni subidos a GitHub desde este entorno.
