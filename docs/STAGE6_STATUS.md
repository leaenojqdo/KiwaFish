> **Nota histórica:** este informe describe la etapa anterior basada en Jellyfin v12.0. No es el estado vigente del port ni la línea base actual. La integración posterior fija Jellyfin v12.4; consultar [INTEGRATED_HOST_BUILD_STATUS.md](INTEGRATED_HOST_BUILD_STATUS.md) y [JELLYFIN_ANDROID_BOOTSTRAP.md](JELLYFIN_ANDROID_BOOTSTRAP.md).

# KiwaFish — Estado de Etapa 6 (Integración final y pruebas)

**Fecha de verificación:** 2026-12-27  
**Línea base upstream fijada (`upstream/LOCK.json`):** `jellyfin v12.0` (`6c073e19ddf604b2369c638716164fdab4c952dc`) + `jellyfin-web v12.0` (`0e83c6a724b31f3e9b5a499244331a288c060a4a`)  
**FFmpeg fijado (`native/ffmpeg/LOCK.json`):** `jellyfin/jellyfin-ffmpeg` tag `v8.1.3-2` (`7250de8375a4959ac1c25c139ce9789fdac199fb`) / `FFmpeg/FFmpeg` tag `n8.1.3` (`1041abdc962f4cc4f394aa8de9dc5236c0c3b9e7`)

---

## 1. Integraciones y correcciones reales resueltas en Etapa 6

1. **Desacoplamiento real sin fuga de `Microsoft.AspNetCore.App` en `android-arm64`:**
   - Se detectó un fallo real en .NET SDK `10.0.405`: al compilar con `-r android-arm64`, MSBuild no propagaba `RuntimeIdentifier` a las bibliotecas referenciadas vía `ProjectReference`, por lo que `MediaBrowser.Model.dll` y `MediaBrowser.Common.dll` seguían enlazándose silenciosamente con `Microsoft.AspNetCore.Http.Abstractions` / `Microsoft.AspNetCore.App`.
   - **Corrección:** se añadió la propiedad no filtrada `KiwaFishAndroid=true` en `engine/patches/0001-decouple-aspnetcore-android.patch` (regenerado con `diff -u` real y verificado con `git apply --reverse --check`) junto con el script reproducible `scripts/build-engine-android.sh` (`--artifacts-path` aislado + auditoría automática de DLLs).
2. **Desbloqueo de 3 proyectos upstream adicionales para `android-arm64`:**
   - Se añadieron `engine/KiwaFish.AspNetCore.Abstractions/HeaderAndQueryContracts.cs` (`KiwaFishStringValues`, `IHeaderDictionary`, `IQueryCollection`) y `HeaderNames.cs` (`Microsoft.Net.Http.Headers.HeaderNames`) y se actualizaron `HttpRequest`/`HttpResponse` en `MinimalHttpContracts.cs`.
   - Resultado: **`Jellyfin.Networking`, `Jellyfin.LiveTv` y `Jellyfin.Server.Implementations` (incluyendo `Security/AuthorizationContext.cs`) ahora compilan para `android-arm64` con 0 advertencias y 0 errores** y **0 fugas de ensamblados ASP.NET Core de escritorio en 127 DLLs auditadas**.
3. **Alineación Kotlin ↔ Motor C# y ciclo de vida Android:**
   - `EngineBridge.kt`: añadido `pluginsDir`, `androidNativeLibDir`, `allowHostFfmpegFallback = false`, `baseUrl`, `maxEncodingThreads` y constructores JSON tipados alineados con `KiwaFishEngineJsonBridge.cs` y `EngineBootstrapContract.cs`.
   - `EngineController.kt`: aprovisionamiento de directorios, copia opcional de `assets/web/` auténtico (sin HTML falso) y prueba `ServerSocket` movidos fuera del hilo principal (`kiwafish-engine-io`) con contador generacional para evitar carreras `start`/`stop`.
   - `MainActivity.kt`: subtítulo actualizado a Etapa 6 y diagnósticos con `pluginsDir`, `webDir` y estado real de `webBundle`.
   - `KiwaFishLibraryService.cs`: eliminado campo `_directoryService` sin uso (se conserva el parámetro del constructor por compatibilidad).
4. **Recuperación verificada de upstream y parche:** tras reinicio del contenedor efímero se recuperaron `jellyfin v12.0` y `jellyfin-web v12.0` con `scripts/fetch-upstream.sh` (SHAs verificados), se corrigió el formato del parche `0001-decouple-aspnetcore-android.patch` y se reinstaló `.NET SDK 10.0.405`.
5. **Limpieza:** `artifacts/` añadido a `.gitignore`; escaneo de secretos (`NO_SECRETS_FOUND`); sintaxis `bash -n` correcta en los 5 scripts.

---

## 2. Resultados exactos de compilación y pruebas

| Verificación | Comando | Resultado |
| --- | --- | --- |
| Pruebas E2E Etapa 3 + 4 + 5 + 6 (`net10.0` Release, `/usr/bin/ffmpeg` 4.4.2, plugin real `SampleKiwaPlugin`) | `dotnet run --project engine/KiwaFish.Engine.Tests/KiwaFish.Engine.Tests.csproj -c Release` | **EXIT 0 — `ALL 104 STAGE 3+4+5+6 TESTS PASSED.`** (25 Etapa 3 + 29 Etapa 4 + 31 Etapa 5 + 19 Etapa 6) |
| Build aislado `android-arm64` + auditoría ASP.NET Core | `bash scripts/build-engine-android.sh android-arm64 /tmp/kiwa-stage6-final` | **EXIT 0 — 0 advertencias, 0 errores en `KiwaFish.Engine.Host`, `Jellyfin.Networking`, `Jellyfin.LiveTv` y `Jellyfin.Server.Implementations`; `OK: Audited 127 assemblies — 0 desktop ASP.NET Core assembly leaks.`** |
| Android Kotlin (`compileDebugKotlin`) | `gradle -p android :app:compileDebugKotlin --no-daemon --console=plain` | **EXIT 0 — `BUILD SUCCESSFUL in 1m 13s`** |
| Regresión Etapa 1 | `python3 tests/verify_stage1.py` | **EXIT 0 — `26 passed, 0 failed`** |
| Sintaxis de scripts | `bash -n scripts/*.sh web/build-web.sh native/ffmpeg/build-android.sh` | **EXIT 0 (`ALL_SCRIPTS_SYNTAX_OK`)** |
| Validación de parche | `git apply --directory=upstream/jellyfin --reverse --check engine/patches/0001-decouple-aspnetcore-android.patch` | **EXIT 0 (`PATCH_ROUNDTRIP_VERIFIED_OK`)** |
| Escaneo de secretos | `grep -rnIE ...` (excluyendo `upstream`, `bin`, `obj`, `.gradle`, `build`) | **`NO_SECRETS_FOUND`** |

---

## 3. Matriz honesta de estado real por componente

| Componente | Estado real | Alcance verificado / nota |
| --- | --- | --- |
| Contrato IPC Kotlin ↔ C# y ciclo de vida en Android | Compilado y probado parcialmente | `EngineBridge.kt` / `EngineController.kt` / `KiwaFishServerService.kt` compilan en `:app:compileDebugKotlin`; contrato JSON verificado E2E en host `.NET 10`. **Sin ejecución en dispositivo/emulador Android físico.** |
| SQLite upstream (`JellyfinDbContext`, WAL, backup, reinicio) | Probado de extremo a extremo (host `.NET 10`) | Persistencia, integridad `ok`, backup `MigrationBackupFast`, checkpoint WAL y reinicio verificados. |
| Usuarios PBKDF2-SHA512, permisos y tokens (`Devices`) | Probado de extremo a extremo (host `.NET 10`) | Alta, rechazo duplicados/clave errónea, tokens hex 48, revocación y persistencia tras reinicio. |
| Bibliotecas POSIX/SAF, escaneo incremental, `.nfo`, artwork | Probado de extremo a extremo (host `.NET 10` + SAF simulado) | `DirectoryService` fresco por escaneo, alta/modificación/borrado, revocación SAF sin borrar BD. Falta prueba con `ContentResolver` real en Android. |
| Plugins (`AssemblyLoadContext` coleccionable + Zip-Slip) | Probado de extremo a extremo (host `.NET 10`) | Compilación real de `SampleKiwaPlugin` (`IPlugin`), carga, `GetPluginInfo()`, deshabilitación persistente, rehabilitación y desinstalación. Falta prueba en CoreCLR Android real. |
| FFmpeg / FFprobe, Direct Play, rangos `206`, subtítulos, guardia de transcodificación | Probado parcialmente (host `x86_64`) | Ejecutado con `/usr/bin/ffmpeg` 4.4.2 de desarrollo; `allowHostFfmpegFallback=false` bloquea su uso en Android. **Falta compilar `libffmpeg.so`/`libffprobe.so` `arm64-v8a` (sin Android NDK).** |
| `Jellyfin.Networking`, `Jellyfin.LiveTv`, `Jellyfin.Server.Implementations` | Compilado (`android-arm64`) | 0 errores, 0 advertencias y 0 fugas ASP.NET Core; aún sin ejecución dentro de un proceso Android. |
| Hosting HTTP/MVC (`Emby.Server.Implementations`, `Jellyfin.Api`, `Jellyfin.Server`) | **Bloqueado** | `NETSDK1082`: `Microsoft.AspNetCore.App.Runtime.android-arm64` no existe en NuGet (HTTP 404). Sin servidor HTTP Kestrel activo en Android ni endpoints simulados. |
| `jellyfin-web v12.0` (`dist/`) | **Bloqueado en este entorno** | Requiere `Node >= 24.0.0` y `npm >= 11.0.0` (contenedor: `Node v22.24.0` / `npm 10.9.9`). Script `web/build-web.sh` y validador `KiwaFishWebAssets` listos. |
| APK de producción / GitHub Actions | No ejecutado | Por restricción explícita del proyecto. |

---

## 4. Herramientas externas necesarias para continuar

1. **Android NDK + `clang`/`make`/`cmake`/`ninja`/`nasm`** para ejecutar `native/ffmpeg/build-android.sh` (`libffmpeg.so`/`libffprobe.so` `arm64-v8a`).
2. **Node.js `>= 24.0.0` y npm `>= 11.0.0`** para ejecutar `web/build-web.sh` y generar `android/app/src/main/assets/web/`.
3. **Runtime HTTP/MVC compatible con Android** (adaptador/alternativa de hosting HTTP para los controladores de `Jellyfin.Api`, o disponibilidad de `Microsoft.AspNetCore.App.Runtime.android-arm64` / port .NET 11 CoreCLR Android).
4. **Dispositivo o emulador Android ARM64 real** para pruebas de `ContentResolver` SAF, `ForegroundService`, carga nativa CoreCLR y plugins en dispositivo.

---

## 5. Estado de Git y recuperación

- El espacio de trabajo local **no contiene directorio `.git`** (no se realizaron commits ni se ejecutaron GitHub Actions).
- Todos los archivos fuente, parches (`engine/patches/0001-decouple-aspnetcore-android.patch`), lockfiles (`upstream/LOCK.json`, `native/ffmpeg/LOCK.json`), scripts reproducibles (`scripts/fetch-upstream.sh`, `scripts/build-engine-android.sh`, `web/build-web.sh`, `native/ffmpeg/build-android.sh`) y documentación quedan listos en el repositorio para su sincronización manual o exportación a GitHub.
