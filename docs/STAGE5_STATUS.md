> **Nota histórica:** este informe documenta una etapa anterior basada en Jellyfin v12.0 y en una arquitectura de adaptadores que no constituye el host integrado actual. La línea base vigente es Jellyfin Server/Web v12.4. Consultar [INTEGRATED_HOST_BUILD_STATUS.md](INTEGRATED_HOST_BUILD_STATUS.md) y [JELLYFIN_ANDROID_BOOTSTRAP.md](JELLYFIN_ANDROID_BOOTSTRAP.md).

# KiwaFish — Estado de Etapa 5

**Fecha de verificación:** 2026-12-26  
**Línea base upstream:** `jellyfin v12.0` (`6c073e19ddf604b2369c638716164fdab4c952dc`) + `jellyfin-web v12.0` (`0e83c6a724b31f3e9b5a499244331a288c060a4a`)  
**FFmpeg fijado:** `jellyfin/jellyfin-ffmpeg` tag `v8.1.3-2` (`7250de8375a4959ac1c25c139ce9789fdac199fb`) / `FFmpeg/FFmpeg` tag `n8.1.3` (`1041abdc962f4cc4f394aa8de9dc5236c0c3b9e7`)

> **Diferenciación honesta de pruebas y alcance:**
> - **Código implementado y compilado para `android-arm64`:** ecosistemas de usuarios/autenticación, bibliotecas/escaneo incremental/NFO/artwork, sistema de plugins con `AssemblyLoadContext` coleccionable y resolvedor estático de `jellyfin-web` — sumando `MediaBrowser.LocalMetadata` y `MediaBrowser.XbmcMetadata` (15 proyectos en `KiwaFish.Android.Adapters` y 16 en `KiwaFish.Engine.Host`, **0 errores, 0 advertencias**).
> - **Ejecutado y verificado en host `.NET 10.0.405`:** **85/85 pruebas Etapa 3+4+5** incluyendo compilación en tiempo de prueba de un ensamblado real `SampleKiwaPlugin` (`IPlugin` de `MediaBrowser.Common`), carga/ejecución/descarga/persistencia de deshabilitado/rehabilitación/desinstalación mediante `AssemblyLoadContext(isCollectible: true)`.
> - **Bloqueado en este entorno:**
>   1. Compilación de `jellyfin-web v12.0`: `upstream/jellyfin-web/package.json` exige **`node >= 24.0.0` y `npm >= 11.0.0`**; el contenedor dispone de `Node.js v22.24.0` y `npm 10.9.9`. No se instalaron ~1 GB de `node_modules` ni se inventó una UI falsa; `web/build-web.sh` queda listo y `KiwaFishWebAssets` devuelve un diagnóstico explícito cuando falta `dist/`.
>   2. `Jellyfin.Server.Implementations` para `android-arm64`: solo presenta **3 errores** (todos en `Security/AuthorizationContext.cs`: `Microsoft.Net.Http.Headers`, `IHeaderDictionary`, `IQueryCollection`). Por ello `KiwaFishUserAuthService` reutiliza directamente las entidades upstream `User`, `Permission`, `Device` y PBKDF2-SHA512 sin mutar dicho archivo.
>   3. `NETSDK1082` (`Microsoft.AspNetCore.App.Runtime.android-arm64` HTTP 404 en NuGet) sigue bloqueando `Emby.Server.Implementations`, `Jellyfin.Api` y `Jellyfin.Server` en `android-arm64`.
>   4. Sin Android NDK ni emulador/dispositivo físico en este entorno (`libffmpeg.so`/`libffprobe.so` `arm64-v8a` aún sin compilar).

---

## 1. Archivos creados y modificados en Etapa 5

| Área | Rutas | Propósito |
| --- | --- | --- |
| Proyectos upstream y SQLite | `engine/adapters/KiwaFish.Android.Adapters.csproj`, `engine/adapters/Persistence/KiwaFishSqliteStorage.cs` | Añade referencias a `MediaBrowser.LocalMetadata` y `MediaBrowser.XbmcMetadata`; expone `ApplicationPaths` y `CreateDbContext()` sobre `SqliteDatabaseProvider` + `NoLockBehavior` reales. |
| Usuarios y autenticación | `engine/adapters/Users/KiwaFishUserAuthService.cs` | Persiste `User`, `Permission` (`PermissionKind`), y `Device` reales en `jellyfin.db`; PBKDF2-SHA512 (`DefaultIterations=210000`, `DefaultSaltLength=16`, `DefaultOutputLength=64`, `CryptographicOperations.FixedTimeEquals`) alineado con `CryptographyProvider` upstream; Direct Play por defecto (`EnableVideoPlaybackTranscoding=false`, `EnableAudioPlaybackTranscoding=false`, `EnablePlaybackRemuxing=true`); alta, autenticación, emisión/validación/revocación de tokens hex de 48 caracteres, cambio de contraseña, permisos y listado. |
| Bibliotecas, escaneo, NFO y artwork | `engine/adapters/Libraries/KiwaFishLibraryService.cs` | Bibliotecas e ítems en `JellyfinDbContext.BaseItems` (`CollectionFolder`, `Movie`, `Episode`, `Audio`); usa `DirectoryService` fresco por escaneo + `KiwaFishFileSystemAdapter` (POSIX y SAF `content://`, tolerando revocación sin borrar BD) + `Emby.Naming.Video.VideoResolver`; parser sidecar `.nfo` (`title`, `plot`/`outline`, `year`, `rating`, `premiered`, `genre`, `tag`, `uniqueid`/`imdbid`/`tmdbid`) y caché local de `poster`/`backdrop` en `DataPath/metadata/library/<id>/`; escaneo incremental (`added`/`updated`/`unchanged`/`removed`). |
| Plugins y carga de ensamblados | `engine/adapters/Plugins/KiwaFishPluginManager.cs` | Replica `Emby.Server.Implementations.Plugins.PluginLoadContext` mediante `AssemblyLoadContext(isCollectible: true)` + `AssemblyDependencyResolver` (conservando identidad de tipos compartidos como `IPlugin`); descubrimiento en `DataPath/plugins/<dir>/meta.json`, instalación ZIP protegida contra Zip-Slip, persistencia habilitado/deshabilitado en `ConfigurationDirectoryPath/plugins/kiwafish_plugins.json`, descarga limpia (`Unload()`) y desinstalación (`OnUninstalling()` + borrado). |
| Jellyfin Web v12.0 | `web/config.kiwafish.json`, `web/build-web.sh`, `engine/adapters/Web/KiwaFishWebAssets.cs` | Configuración auténtica basada en `upstream/jellyfin-web/src/config.json`; script reproducible de build (`node >= 24`, `npm >= 11`, `npm ci`, `npm run build:production`, staging a `android/app/src/main/assets/web/`); validador/resolvedor estático con protección `403` contra path traversal, MIME mapping y SPA fallback a `index.html` solo cuando existe bundle auténtico. |
| Host del motor / IPC | `engine/KiwaFish.Engine.Host/EngineBootstrapContract.cs`, `KiwaFishEngineBootstrap.cs`, `KiwaFishEngineJsonBridge.cs` | Expone `UserCount`, `ActivePluginCount`, `WebBundleReady` en snapshot, descarga plugins en `Stop()`, y agrega acciones JSON: `create_user`, `auth_user`, `validate_token`, `list_users`, `create_persistent_library`, `scan_library`, `list_items`, `list_plugins`, `load_plugins`, `toggle_plugin`, `web_status`. |
| Android Kotlin | `android/app/src/main/kotlin/com/kiwafish/app/MainActivity.kt` | Actualiza subtítulo a Etapa 5 y añade `pluginsDir` y `webDir` a diagnósticos en UI. |
| Pruebas Etapa 5 | `engine/KiwaFish.Engine.Tests/Stage5EcosystemTests.cs`, `Program.cs` | 31 pruebas nuevas de Etapa 5 ejecutadas junto a las 25 de Etapa 3 y 29 de Etapa 4 (**85/85 en verde**). |

---

## 2. Hallazgos reales corregidos durante las pruebas

1. **Caché persistente de `DirectoryService` en reescaneo:** al reutilizar una única instancia compartida de `DirectoryService` entre llamadas consecutivas a `ScanLibraryAsync`, el reescaneo no detectaba cambios de tamaño ni eliminaciones. `KiwaFishLibraryService.ScanLibraryAsync` instancia ahora un `DirectoryService(_fileSystem)` fresco por escaneo (manteniendo el caché interno durante ese escaneo y evitando entradas obsoletas entre escaneos o tras revocar permisos SAF).
2. **Identidad de `IPlugin` entre `AssemblyLoadContext`:** el `AssemblyLoadContext` coleccionable mantiene resueltas en el contexto `Default` las referencias compartidas de `MediaBrowser.Common` para invocar `GetPluginInfo()` y `OnUninstalling()` sin duplicar tipos.

---

## 3. Resultados exactos de compilación y pruebas

| Verificación | Comando | Resultado |
| --- | --- | --- |
| Pruebas Etapa 3 + 4 + 5 (`net10.0` Release, con `SampleKiwaPlugin` real y `/usr/bin/ffmpeg` 4.4.2) | `dotnet run --project engine/KiwaFish.Engine.Tests/KiwaFish.Engine.Tests.csproj -c Release` | **EXIT 0 — `ALL 85 STAGE 3+4+5 TESTS PASSED.`** (25 Etapa 3 + 29 Etapa 4 + 31 Etapa 5) |
| Adaptadores `android-arm64` (15 proyectos, incl. `LocalMetadata` y `XbmcMetadata`) | `dotnet build engine/adapters/KiwaFish.Android.Adapters.csproj -c Release -r android-arm64 --self-contained true -v minimal` | **EXIT 0 — `Build succeeded. 0 Warning(s) 0 Error(s)`** |
| Host del motor `android-arm64` (16 proyectos) | `dotnet build engine/KiwaFish.Engine.Host/KiwaFish.Engine.Host.csproj -c Release -r android-arm64 --self-contained true -v minimal` | **EXIT 0 — `Build succeeded. 0 Warning(s) 0 Error(s)`** |
| Android Kotlin (`compileDebugKotlin`) | `gradle -p android :app:compileDebugKotlin --no-daemon --console=plain` | **EXIT 0 — `BUILD SUCCESSFUL in 37s`** |
| Regresión Etapa 1 | `python3 tests/verify_stage1.py` | **EXIT 0 — `26 passed, 0 failed`** |
| Sintaxis script `jellyfin-web` | `bash -n web/build-web.sh` | **EXIT 0 (`WEB_SCRIPT_OK`)** |

---

## 4. Bloques pendientes para etapas posteriores

1. **`jellyfin-web v12.0` `dist/`:** requiere entorno con `Node.js >= 24.0.0` y `npm >= 11.0.0` para ejecutar `web/build-web.sh`.
2. **Hosting HTTP/MVC y `AuthorizationContext.cs`:** `NETSDK1082` (`Microsoft.AspNetCore.App.Runtime.android-arm64`) en NuGet y 3 errores en `Jellyfin.Server.Implementations/Security/AuthorizationContext.cs`; además `Jellyfin.Networking`, `Jellyfin.LiveTv` y `MediaBrowser.Providers`.
3. **Binarios nativos FFmpeg `arm64-v8a`:** requieren Android NDK para ejecutar `native/ffmpeg/build-android.sh`.
4. **Control de versiones:** el workspace local carece de directorio `.git` (no se realizaron commits ni se ejecutaron GitHub Actions).
