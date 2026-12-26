# KiwaFish — Matriz de viabilidad y compatibilidad Android ARM64

**Fecha de auditoría:** 2026-12-26  
**Alcance:** Investigación estática, verificación de documentación oficial y revisión de precedentes públicos (`arm64-v8a` / Bionic).  
**Estado de ejecución:** **No compilado ni ejecutado en dispositivo** en este entorno (no hay `.NET SDK`, Android NDK ni emulador/ADB instalados, y no se ha descargado ningún toolchain ni lanzado ninguna GitHub Action).

> **Regla de honestidad técnica:** Nada en este documento declara que un binario de Jellyfin compilado por KiwaFish ya funcione en Android. Cada fila distingue explícitamente entre **evidencia verificada documentalmente / precedente público** y **prueba de ejecución pendiente**.

---

## 1. Resumen ejecutivo de decisión (Go / No-Go)

| Enfoque evaluado | Veredicto | Evidencia principal |
|---|---|---|
| **Opción A:** `.NET for Android` (`Microsoft.NET.Sdk.Android`, RID `android-arm64`) referenciando `Microsoft.AspNetCore.App` / Kestrel | **NO-GO** | Microsoft no publica un runtime pack `Microsoft.AspNetCore.App.Runtime.android-arm64` ni `linux-bionic-arm64`. El SDK falla en build con `NETSDK1082: There was no runtime pack for Microsoft.AspNetCore.App available for the specified RuntimeIdentifier 'android-arm64'`. |
| **Opción B:** **CoreCLR `linux-bionic-arm64`** (`Microsoft.NETCore.App.Runtime.linux-bionic-arm64` + `libhostfxr.so`/`libcoreclr.so`) ejecutando `jellyfin.dll` (IL portable) + ensamblados IL gestionados de `Microsoft.AspNetCore.App` + librerías nativas Bionic (`OpenSSL`, `e_sqlite3`, `SkiaSharp`, `ffmpeg` NDK) | **GO CONDICIONAL (Recomendada)** | Mantiene el código upstream de `jellyfin/jellyfin` prácticamente intacto, evita emulación/glibc/proot y tiene precedente público en producción (`Suz41/Fishbowl`, GPLv3, ejecuta Jellyfin Server sobre .NET 10 + Android Bionic sin root ni Docker). Requiere resolver nativos Bionic, W^X (`DOTNET_EnableWriteXorExecute=0`), alineación ELF de 16 KB, empaquetado de ejecutables en `nativeLibraryDir` y estrategia de almacenamiento. |
| **Opción C:** `proot` + rootfs Linux ARM64 (`glibc`, p. ej. Debian/Ubuntu) | **FALLBACK** | Permite reutilizar paquetes oficiales `linux-arm64` de .NET y `jellyfin-ffmpeg` portable (`glibc >= 2.28`), pero introduce sobrecarga de `ptrace`/syscalls, mayor consumo de batería y almacenamiento, y mayor fragilidad frente a SELinux y al *Phantom Process Killer* (límite de 32 procesos hijos en Android 12+). Solo debe usarse si la Opción B choca con un bloqueo insalvable en dependencias nativas/plugins. |

---

## 2. Matriz de compatibilidad de dependencias y plataforma

| Componente | Estado en upstream (`jellyfin` / ecosistema) | Compatibilidad con Android ARM64 (Bionic) | Riesgo / Bloqueo | Mitigación / Estrategia | Estado de prueba |
|---|---|---|---|---|---|
| **Jellyfin Server** (`jellyfin/jellyfin`, GPLv2+) | Ramas estables `10.11.x` (oct 2025+) y **`12.x`** (12.0 publicada sep 2026; parches 12.x posteriores) usan **`net10.0`** según referencias de release/proyecto. `master` vivo (snapshot 2026-12-26) ya apunta a **`net11.0`** y `global.json` SDK `11.0.100`. | No soporta Android oficialmente. El host usa `Microsoft.NET.Sdk.Web` y produce `jellyfin.dll` (código IL multiplataforma). | Alto acoplamiento a rutas POSIX, lanzamiento de procesos (`ffmpeg`) y librerías nativas. **Pendiente fijar SHA exacto** del tag estable elegido (`12.x` vs `10.11.x`). | **No** seguir `master` (`net11.0`) para el primer PoC; fijar una etiqueta estable en **`net10.0`** donde `linux-bionic-arm64` está más maduro y probado. Aislar cambios Android en parches mínimos. | Estática (pendiente checkout/SHA exacto) |
| **.NET Runtime (CoreCLR)** (`Microsoft.NETCore.App`) | `.NET 8+` (y `.NET 10`) publican runtime packs `Microsoft.NETCore.App.Runtime.linux-bionic-arm64` y `android-arm64`. | **Viable.** Ejecuta directamente sobre Bionic (`arm64-v8a`). | En Android con `targetSdk >= 29`, SELinux prohíbe `execve()` desde `/data/data/<pkg>/files/`. Además, el JIT puede chocar con políticas W^X del kernel/dispositivo. | Empaquetar host/nativos en `jniLibs/arm64-v8a/` (`nativeLibraryDir`) o invocar vía `/system/bin/linker64`. Configurar `DOTNET_ROOT`, `DOTNET_EnableWriteXorExecute=0`, `DOTNET_TieredPGO=0` (si hay fallos JIT) y `DOTNET_GCHeapHardLimit` según RAM. | Evidencia documental + precedente público |
| **ASP.NET Core / Kestrel** (`Microsoft.AspNetCore.App`) | Incluido en `Microsoft.NET.Sdk.Web`. No existe `Microsoft.AspNetCore.App.Runtime.android-arm64` ni `linux-bionic-arm64` oficial en NuGet. | **Bloqueado** vía MSBuild directo (`android-arm64` → `NETSDK1082`). **Viable** cargando los ensamblados gestionados IL del shared framework sobre CoreCLR `linux-bionic-arm64`. | `Microsoft.AspNetCore.App` es mayormente IL gestionado sobre `System.Net.Sockets` / `libSystem.Native.so`. La falta de runtime pack oficial obliga a ensamblar el runtime layout manualmente o con script de publicación (no mediante `Microsoft.NET.Sdk.Android`). | Verificar con `poc/kestrel-bionic-probe/` enlazado únicamente a `127.0.0.1:8096`. Evitar HTTPS en loopback inicialmente (evita dependencia inmediata de OpenSSL para certs TLS locales). | **Pendiente ejecución** (`poc/` creado) |
| **Criptografía TLS / OpenSSL** (`System.Security.Cryptography.Native.OpenSsl`) | En Linux, .NET delega en `libssl` / `libcrypto` del sistema. | **Incompatible sin empaquetado propio.** Android no expone OpenSSL estándar en rutas globales; usa BoringSSL interno bajo restricciones de *linker namespaces*. | Faltará `libcrypto.so`/`libssl.so` al ejecutar TLS saliente (p. ej. plugins, scrapers TMDb/MusicBrainz, descargas HTTPS) o hashing OpenSSL. | Compilar OpenSSL para `aarch64-linux-android` con NDK (alineado a **16 KB**) y distribuirlo dentro del bundle nativo de la app (`libcrypto.so`, `libssl.so`), con `LD_LIBRARY_PATH` / RPATH controlado. | Estática (alto riesgo si se omite) |
| **Globalización / ICU** (`libSystem.Globalization.Native`) | En Linux depende de `libicu*` del sistema. | Android trae ICU interno, pero con versiones/namespaces privados no estables para enlace directo desde .NET. | `CultureInfo` / ordenación / normalización de cadenas (nombres de archivo, usuarios *case-insensitive* en Jellyfin 12.0) puede fallar sin ICU. | Evaluar primero `DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1` **solo** en el PoC mínimo; para Jellyfin real, probar si `jellyfin.db` y búsquedas requieren ICU completo empaquetado (`libicuuc`/`libicui18n`/`icudt`). | Estática (pendiente probar con Jellyfin real) |
| **EF Core + SQLite** (`Microsoft.EntityFrameworkCore.Sqlite` / `SQLitePCLRaw`) | Desde Jellyfin **10.11.0** (y **12.0**), el servidor consolidó su base de datos en `jellyfin.db` usando EF Core + SQLite. | **Viable.** `SQLitePCLRaw` provee `libe_sqlite3.so` para `android-arm64`. | Binarios antiguos de `e_sqlite3` estaban alineados a 4 KB y provocan fallo/advertencia `XA0141` en Android 15+/16 (páginas de **16 KB**). | Exigir `SQLitePCLRaw >= 2.1.10` (o compilar SQLite con NDK y `-Wl,-z,max-page-size=16384`). Validar con `poc/scripts/check_elf_android_compat.py`. | Estática |
| **SkiaSharp + HarfBuzz** (`Jellyfin.Drawing.Skia`) | Desde Jellyfin **10.11.x**, `SkiaSharp` pasó de la rama `2.88.x` a la rama **`3.x`** (`3.116.x` / `3.119.x`). | **Viable con nativo Android.** Existen `libSkiaSharp.so` y `libHarfBuzzSharp.so` compilados para `arm64-v8a`. | Usar un `libSkiaSharp.so` de Linux (`glibc`) o de versión `2.88.x` provoca `DllNotFoundException` / `TypeInitializationException`. Además, `2.88.x` y `HarfBuzz` antiguos no cumplen **16 KB**. | Usar estrictamente los binarios nativos Android `arm64-v8a` coincidentes con la versión `3.x` exacta que referencie `Directory.Packages.props` del tag fijado (`>= 3.116.1` para SkiaSharp, `>= 3.119.0` para HarfBuzz según requisitos 16 KB). Verificar alineación con el checker ELF. | Estática |
| **FFmpeg / ffprobe** (`jellyfin/jellyfin-ffmpeg`, GPLv2+/v3) | Las builds portables `linuxarm64-gpl` (7.1 / 8.0) enlazan contra **`glibc >= 2.28`** (algunas variantes usan símbolos hasta 2.35+). | **Build portable glibc: INCOMPATIBLE** con Bionic. **Build NDK (`--target-os=android`): VIABLE.** | Jellyfin invoca `ffmpeg`/`ffprobe` como subprocesos. Sin `ffprobe`, el escaneo de metadatos multimedia falla; sin `ffmpeg`, no hay transcodificación, remuxing ni miniaturas de vídeo. Además, las builds NDK requieren `-Wl,-z,max-page-size=16384`. | Paso 1: compilar `ffprobe`/`ffmpeg` mínimo con Android NDK Clang (`--target-os=android --arch=aarch64`), suficiente para **probe + Direct Play + remux** (sin aceleración por hardware en el hito 1). Paso 2: evaluar `mediacodec` y parches específicos de `jellyfin-ffmpeg`. Revisar obligaciones GPLv3 antes de redistribuir. | Estática (NO se ha compilado NDK aquí) |
| **Jellyfin Web** (`jellyfin/jellyfin-web`) | Repositorio separado; el servidor **no** incluye `dist/` y lo sirve desde `--webdir`. | **Totalmente viable.** Archivos estáticos HTML/JS/CSS servidos por Kestrel en `http://127.0.0.1:<port>`. | La versión de `jellyfin-web` debe coincidir con la de `jellyfin/jellyfin`. Android bloquea HTTP en texto plano (*cleartext*) por defecto en `targetSdk >= 28` (incluyendo WebView). | Empaquetar `jellyfin-web/dist` en assets/files y pasar `--webdir <ruta>`. Configurar `network_security_config.xml` permitiendo *cleartext* **únicamente** para `127.0.0.1` / `localhost`. Vincular Kestrel a loopback por defecto; acceso LAN opt-in explícito. | Estática |
| **Almacenamiento Android sin root** (SAF / MediaStore / POSIX) | Jellyfin (`System.IO`, `ServerApplicationPaths`, escáner y `ffprobe`) exige **rutas POSIX reales**. | **Desajuste estructural con SAF.** Los URIs `content://` de SAF (`DocumentFile`) no son rutas POSIX válidas para .NET ni para `ffprobe`. | Copiar bibliotecas enteras al sandbox es inviable. Proveedores en la nube (Drive, etc.) no tienen archivo local estable. `MANAGE_EXTERNAL_STORAGE` habilita rutas POSIX en `/storage/emulated/0/...`, pero está restringido por las políticas de Google Play (solo apps de gestión de archivos/backup aprobadas). | Estrategia por fases: (1) directorios propios externos `getExternalFilesDirs()` (sin permisos, POSIX real, ideal para PoC); (2) para distribución fuera de Play (GitHub/F-Droid), evaluar `MANAGE_EXTERNAL_STORAGE` en Android 11+ (acceso POSIX a carpetas locales seleccionadas); (3) **no** prometer soporte SAF arbitrario/nube en Jellyfin sin capa VFS/FUSE/proxy (que Android sin root impide montar con FUSE kernel). | Estática |
| **Ciclo de vida Android y procesos** | Servidor persistente de larga duración que además lanza subprocesos (`ffmpeg`/`ffprobe`). | **Viable con restricciones estrictas.** | Android 15 (API 35+) impone un **timeout de 6 horas / 24 h** a `foregroundServiceType="dataSync"` y `"mediaProcessing"`; si no llama a `stopSelf()` en `onTimeout()`, Android lanza `RemoteServiceException` y mata la app. Android 12+ aplica *Phantom Process Killer* (máx. **32 procesos hijos**). | Evaluar `specialUse` (con justificación clara si va a Play) / `mediaPlayback` únicamente durante reproducción activa, notificación persistente visible con botón *Detener*, `PARTIAL_WAKE_LOCK` opcional, y política clara de batería/optimización. Mantener el servidor + `ffmpeg` muy por debajo de 32 subprocesos. | Estática |
| **Alineación de páginas ELF (16 KB)** | Android 15+/16 y Google Play exigen alineación ELF de **16 KB (`0x4000`)** para librerías nativas de 64 bits. | **Obligatorio** para cualquier `.so` (y binarios empaquetados como `lib*.so` en `jniLibs/arm64-v8a/`). | Cualquier librería compilada a 4 KB (`libcoreclr.so`, `libhostfxr.so`, `libSkiaSharp.so`, `libe_sqlite3.so`, `libcrypto.so`, `ffmpeg`) puede fallar con `dlopen failed` en dispositivos de 16 KB. | Enlazar binarios propios con `-Wl,-z,max-page-size=16384`, usar `useLegacyPackaging = false` cuando proceda (ojo: `extractNativeLibs` / ejecución directa desde `nativeLibraryDir` requiere verificar extracción en disco vs `linker64`) y auditar **todos** los `.so` con `poc/scripts/check_elf_android_compat.py`. | Estática (`checker` listo) |

---

## 3. Superficie real de adaptación en `jellyfin/jellyfin`

El servidor upstream ya está muy bien parametrizado para redirigir sus directorios y binarios sin reescribir lógica de negocio (`StartupOptions` y `ServerApplicationPaths`):

| Parámetro CLI | Variable / propósito | Valor sugerido en Android |
|---|---|---|
| `--datadir` | Raíz de datos (`jellyfin.db`, metadatos, plugins) / `JELLYFIN_DATA_DIR` | `<context.filesDir>/jellyfin/data` |
| `--configdir` | Configuración (`system.xml`, `network.xml`, `encoding.xml`) | `<context.filesDir>/jellyfin/config` |
| `--cachedir` | Caché temporal e imágenes procesadas | `<context.cacheDir>/jellyfin` |
| `--logdir` | Logs de Serilog | `<context.filesDir>/jellyfin/logs` |
| `--webdir` | Distribución estática de `jellyfin-web/dist` | `<context.filesDir>/jellyfin/web` (o ruta extraída y versionada) |
| `--ffmpeg` | Ruta explícita a binario `ffmpeg` (y `ffprobe` hermano) | `<applicationInfo.nativeLibraryDir>/libffmpeg.so` (o ruta invocable verificada) |

### Variables de entorno críticas para CoreCLR `linux-bionic-arm64`
- `DOTNET_ROOT`: carpeta donde residen `host/fxr/` y `shared/Microsoft.NETCore.App/` + `Microsoft.AspNetCore.App/` (IL).
- `DOTNET_EnableWriteXorExecute=0`: evita fallos del JIT en dispositivos/kernels Android donde la mitigación W^X dinámica entra en conflicto.
- `DOTNET_TieredPGO=0`: mitigación documentada para estabilidad en ARM64 Android/Bionic.
- `DOTNET_GCHeapHardLimit`: límite explícito de heap para evitar que el LMK (*Low Memory Killer*) mate la app en dispositivos con RAM limitada.
- `DOTNET_SYSTEM_GLOBALIZATION_INVARIANT`: `1` solo para el spike mínimo de arranque; validar `0` + ICU empaquetado para producción.
- `JELLYFIN_PublishedServerUrl` (opcional): URL publicada solo cuando se active acceso LAN explícito.

### Serie mínima de parches upstream propuesta (cuando se valide el spike)
1. **Resolución de `ffprobe` junto a `ffmpeg` cuando tienen nombres `libffmpeg.so` / `libffprobe.so`** (si se empaquetan directamente en `nativeLibraryDir` para cumplir `targetSdk >= 29` W^X sin `linker64`).
2. **Enlace por defecto a `127.0.0.1` (`loopback`)** en la configuración inicial generada (`network.xml`), con exposición LAN únicamente tras opt-in del usuario.
3. **Hooks de apagado limpio (`SIGTERM`/`SIGINT` / endpoint de control loopback autenticado o stdin)** para que el `Service` Android cierre SQLite (`jellyfin.db` en modo WAL) sin corrupción.
4. **Carga de plugins / `AssemblyLoadContext`**: validar y documentar si plugins de terceros esperan librerías `glibc` o rutas absolutas de Linux.

---

## 4. Licencias y redistribución (antes de publicar cualquier APK)

| Componente | Licencia principal | Implicación para KiwaFish |
|---|---|---|
| `jellyfin/jellyfin` | **GNU GPL v2.0 or later** | Distribuir APK con el servidor implica obligaciones copyleft (publicar código fuente correspondiente y modificaciones/parches Android). |
| `jellyfin/jellyfin-web` | **GNU GPL v2.0** | Mantener licencia y fuente correspondiente de la versión exacta empaquetada. |
| `jellyfin-ffmpeg` | **GNU GPL v3.0** (con `--enable-gpl` / filtros GPL) o **LGPL v2.1+** | Las builds con codecs GPL (p. ej. `libx264`) convierten la distribución combinada en **GPLv3**; verificar compatibilidad GPLv2+ vs GPLv3 (compatible porque Jellyfin Server es GPLv2 **or later**). |
| `.NET Runtime` / `ASP.NET Core` | **MIT** | Conservar avisos de copyright de Microsoft. |
| `SkiaSharp` / `HarfBuzzSharp` | **MIT** | Conservar avisos de copyright. |
| `SQLite` | **Dominio público** | Sin restricciones copyleft. |
| `OpenSSL` | **Apache 2.0** | Compatible con GPLv3 (incompatible con GPLv2 estricta, compatible con GPLv2 **or later** / GPLv3). Verificar exacto. |

---

## 5. Qué falta por demostrar (puerta de decisión para pasar a código Android)

Para pasar de auditoría a un APK mínimo de prueba, deben superarse **en orden** estas 5 pruebas:

1. **Gate 1 — Fijación exacta upstream:** clonar `jellyfin/jellyfin` en un entorno de build, elegir tag estable (recomendado **`12.x`** o **`10.11.x`**, ambos `net10.0`), anotar `git rev-parse HEAD`, `global.json`, `Jellyfin.Server.csproj`, `Directory.Packages.props` y la versión exacta de `jellyfin-web` y `jellyfin-ffmpeg`.
2. **Gate 2 — Spike Kestrel Bionic (`poc/kestrel-bionic-probe/`):** en una **única** ejecución controlada (en máquina ARM64/NDK o una sola GitHub Action bajo demanda), comprobar que `libhostfxr.so` + `libcoreclr.so` (`linux-bionic-arm64`) + IL de `Microsoft.AspNetCore.App` levantan `KestrelProbe.dll` en `127.0.0.1:8096` en un Android ARM64 real.
3. **Gate 3 — Auditoría ELF de binarios nativos:** pasar `poc/scripts/check_elf_android_compat.py` sobre `libhostfxr.so`, `libcoreclr.so`, `libSystem.Native.so`, `libcrypto.so`, `libssl.so`, `libe_sqlite3.so`, `libSkiaSharp.so`, `libHarfBuzzSharp.so`, `libffmpeg.so` y `libffprobe.so` para confirmar: arquitectura `AArch64`, `libc.so` Bionic (sin `libc.so.6` glibc), y alineación `PT_LOAD >= 16384`.
4. **Gate 4 — Arranque real de `jellyfin.dll` + `jellyfin-web`:** arrancar el servidor upstream sin FFmpeg o con FFmpeg stub/mínimo, acceder al asistente inicial en `http://127.0.0.1:8096` desde el teléfono, crear usuario y comprobar estabilidad de `jellyfin.db` (SQLite) e imágenes (`SkiaSharp`).
5. **Gate 5 — FFmpeg NDK + una carpeta multimedia real:** compilar `ffprobe`/`ffmpeg` NDK ARM64 alineado a 16 KB, escanear una carpeta en almacenamiento externo propio (`getExternalFilesDirs`) y validar **Direct Play** + subtítulos.

---

## 6. Referencias verificadas

- Jellyfin Server: https://github.com/jellyfin/jellyfin
- Jellyfin Releases / blog (10.11.0 oct 2025, 12.0 sep 2026): https://github.com/jellyfin/jellyfin/releases y https://jellyfin.org/posts/
- Jellyfin Web: https://github.com/jellyfin/jellyfin-web
- Jellyfin Android (cliente, no servidor): https://github.com/jellyfin/jellyfin-android
- Jellyfin FFmpeg (portable builder, glibc >= 2.28): https://github.com/jellyfin/jellyfin-ffmpeg
- Guía de compilación desde fuente: https://jellyfin.org/docs/general/installation/source/
- Precedente público Jellyfin nativo en Android Bionic ARM64: https://github.com/Suz41/Fishbowl
- .NET for Android build properties: https://learn.microsoft.com/dotnet/android/building-apps/build-properties
- Kestrel (ASP.NET Core): https://learn.microsoft.com/aspnet/core/fundamentals/servers/kestrel
- Runtime pack `Microsoft.NETCore.App.Runtime.linux-bionic-arm64`: https://www.nuget.org/packages/Microsoft.NETCore.App.Runtime.linux-bionic-arm64
- Error `NETSDK1082` (`Microsoft.AspNetCore.App` en `android-arm64`): https://github.com/dotnet/aspnetcore y https://learn.microsoft.com/dotnet/core/tools/sdk-errors/netsdk1082
- Android 16 KB page sizes: https://developer.android.com/guide/practices/page-sizes
- Android Storage Access Framework (`DocumentFile`): https://developer.android.com/guide/topics/providers/document-provider
- Android `MANAGE_EXTERNAL_STORAGE`: https://developer.android.com/training/data-storage/manage-all-files
- Android Foreground Services (Android 15 timeout 6 h): https://developer.android.com/develop/background-work/services/fgs/timeout
