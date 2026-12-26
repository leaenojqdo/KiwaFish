# KiwaFish — Investigación técnica inicial y auditoría de viabilidad

**Fecha de auditoría:** 2026-12-26  
**Fase:** Auditoría estática y definición de prueba de concepto mínima (`poc/`).  
**Aviso crítico:** En este entorno **no** hay `.NET SDK`, Android NDK ni emulador/ADB, y no se ha descargado ningún toolchain ni ejecutado ninguna GitHub Action. Por tanto, **no se declara todavía ningún binario compilado ni probado en Android ARM64**.

Ver la matriz completa de compatibilidad en [`docs/ANDROID_FEASIBILITY.md`](ANDROID_FEASIBILITY.md).

---

## 1. Objetivo

Ejecutar el **auténtico Jellyfin Server upstream** dentro de un entorno/app Android ARM64 (`arm64-v8a`), con una capa de adaptación Android lo más fina posible (ciclo de vida, directorios, permisos, red, nativos y UI mínima de gestión). La interfaz de usuario principal es la propia **Jellyfin Web** servida localmente en `http://127.0.0.1:<puerto>`.

KiwaFish **no** es una reimplementación del servidor, **no** es un cliente alternativo y **no** busca inventar funciones fuera de upstream.

---

## 2. Instantánea upstream (`jellyfin/jellyfin`)

Distinción crítica detectada durante la auditoría:

- **Rama `master` viva** (snapshot del repositorio inicial al 2026-12-26):
  - `Jellyfin.Server/Jellyfin.Server.csproj` apunta a **`net11.0`** (`Microsoft.NET.Sdk.Web`, salida `jellyfin`).
  - `global.json` fija SDK **`11.0.100`** (`rollForward: latestMinor`).
- **Líneas estables de lanzamiento** (verificado en releases/blog oficial de Jellyfin):
  - **Jellyfin 10.11.0** (19 oct 2025) consolidó la base de datos en un único `jellyfin.db` con **Entity Framework Core + SQLite**, actualizó `SkiaSharp` de `2.88.x` a la rama **`3.x`** (`3.116.x`/`3.119.x`) y pasó a **`net10.0`**.
  - **Jellyfin 12.0** (7 sep 2026, con parches posteriores `12.x`) continúa esa arquitectura sobre **`net10.0`**, añade soporte de libros/cómics y convierte nombres de usuario en *case-insensitive*.
- **Web client (`jellyfin/jellyfin-web`)**: no viene incluido en el repositorio del servidor; se suministra como `dist/` vía `--webdir`.
- **URL local por defecto**: `http://localhost:8096` (OpenAPI/Swagger en `/api-docs/swagger/index.html`).
- **Licencia**: `jellyfin/jellyfin` es **GNU GPL v2.0 or later**.

> **Pendiente antes de compilar:** fijar un **tag estable exacto** (recomendado `12.x` o `10.11.x` en `net10.0`, evitando el blanco móvil `master`/`net11.0`) y registrar su SHA exacto con `git rev-parse HEAD`, junto con el contenido exacto de `global.json`, `Directory.Packages.props` y el tag pareado de `jellyfin-web`. No se ha inventado ningún SHA en esta auditoría porque no se ha clonado el repositorio aquí.

---

## 3. Respuestas basadas en evidencia a las 6 preguntas técnicas

### 1. ¿Podemos ejecutar el auténtico Jellyfin Server dentro de un proceso Android ARM64?
- **Respuesta: Sí, con condiciones (NO por la vía estándar `.NET for Android`).**
- Compilar `Jellyfin.Server` como app `net10.0-android` (`android-arm64`) **falla** por falta de runtime pack de ASP.NET Core (`NETSDK1082`).
- Sin embargo, ejecutar `jellyfin.dll` (código IL multiplataforma) mediante un **CoreCLR `linux-bionic-arm64`** (`libhostfxr.so` + `libcoreclr.so` + `Microsoft.AspNetCore.App` en IL) dentro del UID de la app Android (como proceso hijo supervisado por un `Service` en primer plano) **sí tiene precedentes públicos reales**: el proyecto open-source [`Suz41/Fishbowl`](https://github.com/Suz41/Fishbowl) ejecuta Jellyfin Server nativamente sobre Android ARM64 con .NET 10 y Bionic, sin root ni Docker.
- **Restricciones clave de Android:**
  - `targetSdk >= 29`: no se puede ejecutar `execve()` desde `/data/data/<pkg>/files/`. Los ejecutables/host nativos deben residir en `nativeLibraryDir` (`jniLibs/arm64-v8a/lib*.so`) o lanzarse a través de `/system/bin/linker64`.
  - Android 12+: *Phantom Process Killer* limita a **32 procesos hijos** por app antes de enviar `SIGKILL`.
  - Android 15+/16: alineación ELF de páginas de **16 KB** obligatoria en `arm64-v8a`.

### 2. ¿Podemos utilizar .NET y ASP.NET Core/Kestrel en ese entorno?
- **Respuesta: Parcialmente sí — requiere composición del runtime, no SDK estándar.**
- **Bloqueo confirmado documentalmente:** Microsoft publica `Microsoft.NETCore.App.Runtime.android-arm64` y `Microsoft.NETCore.App.Runtime.linux-bionic-arm64`, pero **NO** publica `Microsoft.AspNetCore.App.Runtime.android-arm64` ni `linux-bionic-arm64`. Referenciar `Microsoft.AspNetCore.App` bajo `android-arm64` produce:
  ```text
  error NETSDK1082: There was no runtime pack for Microsoft.AspNetCore.App available for the specified RuntimeIdentifier 'android-arm64'
  ```
- **Por qué Kestrel aun así funciona sobre `linux-bionic-arm64`:** `Microsoft.AspNetCore.App` y Kestrel son mayoritariamente ensamblados IL gestionados construidos sobre `System.Net.Sockets` y `libSystem.Native.so`. Al combinar el runtime nativo `linux-bionic-arm64` con los ensamblados IL gestionados del framework ASP.NET Core (y nativos Bionic para OpenSSL/ICU si se usan), Kestrel puede enlazar a `127.0.0.1:8096`.
- **Estado de prueba en KiwaFish:** Se dejó listo el proyecto mínimo `poc/kestrel-bionic-probe/` (sin compilar ni ejecutar todavía por ausencia de `.NET SDK` y hardware ARM64 en este entorno).

### 3. ¿Cómo resolveremos FFmpeg y SkiaSharp?
- **SkiaSharp (+ HarfBuzz):**
  - Jellyfin 10.11+ / 12.x requiere **`SkiaSharp` 3.x** (`3.116.x`/`3.119.x`), no la rama `2.88.x`.
  - Se deben usar los binarios nativos **Android `arm64-v8a`** (`libSkiaSharp.so`, `libHarfBuzzSharp.so`) coincidentes con la versión de `Directory.Packages.props`, asegurando alineación ELF de **16 KB** (SkiaSharp >= `3.116.1`, HarfBuzz >= `3.119.0`).
- **SQLite (`libe_sqlite3.so`):**
  - Desde Jellyfin 10.11+, EF Core + SQLite (`jellyfin.db`) es núcleo del servidor. Requiere `SQLitePCLRaw >= 2.1.10` (o build NDK con `-Wl,-z,max-page-size=16384`).
- **OpenSSL (`libcrypto.so`, `libssl.so`):**
  - Android no ofrece OpenSSL del sistema para apps (BoringSSL interno está restringido por namespaces del linker). Hay que compilar/empaquetar OpenSSL para `aarch64-linux-android` (16 KB).
- **FFmpeg / ffprobe (`jellyfin-ffmpeg`):**
  - Las builds portables `linuxarm64-gpl` (7.1 / 8.0) requieren **`glibc >= 2.28`**, por lo que **son incompatibles con Bionic** y no deben copiarse en un APK.
  - Solución real: compilar `ffmpeg`/`ffprobe` con **Android NDK Clang** (`--target-os=android --arch=aarch64 --enable-pic`, enlazado con `-Wl,-z,max-page-size=16384`), empezando por una build mínima para **probe + Direct Play + remux** (sin aceleración hardware en el primer hito). Revisar licencias GPLv2+/GPLv3 antes de redistribuir.

### 4. ¿Cómo adaptaremos las rutas y el acceso a archivos Android sin root?
- **Directorios internos del servidor:** Resuelto limpiamente con las banderas nativas de `Jellyfin.Server` (`--datadir`, `--configdir`, `--cachedir`, `--logdir`, `--webdir`, `--ffmpeg`) apuntando a `context.filesDir`, `context.cacheDir` y `nativeLibraryDir`.
- **Bibliotecas multimedia del usuario:**
  - **Problema real:** `Jellyfin.Server` y `ffprobe` exigen rutas POSIX reales. Los URIs `content://` del **Storage Access Framework (SAF)** / `DocumentFile` **no** son rutas POSIX y los proveedores en la nube no pueden pasarse como carpeta de biblioteca.
  - **Alternativas viables sin root:**
    1. *Fase PoC / universal (Play-safe):* carpetas dentro de `getExternalFilesDirs()` (rutas POSIX reales, sin permisos especiales).
    2. *Distribución directa (GitHub/F-Droid):* `MANAGE_EXTERNAL_STORAGE` en Android 11+, que habilita lectura/escritura por rutas POSIX en `/storage/emulated/0/...` (nota: restringido en Google Play salvo justificación aprobada).
    3. *No recomendado inicialmente:* copiar toda la biblioteca al sandbox privado o intentar un puente VFS/FUSE (sin root Android no permite montar FUSE kernel propio).

### 5. ¿Cómo mantendremos el servidor ejecutándose mediante un servicio Android?
- Usar un **Foreground Service** con notificación persistente visible y controles *Iniciar / Detener / Abrir Web UI*.
- **Precaución crítica Android 15 (API 35+):** los tipos `foregroundServiceType="dataSync"` y `"mediaProcessing"` tienen un **límite de 6 horas por periodo de 24 horas** en segundo plano; si no se llama a `stopSelf()` dentro de `Service.onTimeout()`, el sistema mata la app con `RemoteServiceException`.
- Evaluar `specialUse` (requiere declaración explícita si se publica en Play) y gestión de `PARTIAL_WAKE_LOCK` + solicitud al usuario de exención de optimización de batería (`REQUEST_IGNORE_BATTERY_OPTIMIZATIONS`, solo cuando aplique).
- Gestionar apagado limpio (`SIGTERM` / endpoint de control) para no corromper `jellyfin.db` en modo WAL.
- Vigilar el *Phantom Process Killer* (Android 12+, límite de 32 procesos hijos).

### 6. ¿Podemos servir Jellyfin Web desde localhost y acceder a ella desde el propio teléfono?
- **Respuesta: Sí.**
- Se empaqueta la build estática de `jellyfin-web/dist` (matching exacto de versión) y se arranca Jellyfin con `--webdir <ruta>`.
- Kestrel escucha en **`http://127.0.0.1:8096`** por defecto (no exponer a la LAN sin opt-in explícito y autenticación configurada).
- En la app Android se debe añadir `res/xml/network_security_config.xml` permitiendo tráfico *cleartext* **únicamente** hacia `127.0.0.1` / `localhost` para que `WebView` (o Chrome Custom Tabs/navegador) cargue el asistente y la interfaz.

---

## 4. Orden recomendado de pruebas (evitando CI innecesario)

1. Fijar tag estable (`12.x` o `10.11.x`, `net10.0`) y guardar su SHA exacto + `Directory.Packages.props`.
2. **Única ejecución controlada (local ARM64 o 1 workflow manual):** compilar `poc/kestrel-bionic-probe/` (framework-dependent portable IL) y combinarlo con `Microsoft.NETCore.App.Runtime.linux-bionic-arm64` + IL de `Microsoft.AspNetCore.App`.
3. Ejecutar `poc/scripts/check_elf_android_compat.py` sobre todos los nativos (`.so`, `ffmpeg`, `ffprobe`) para verificar `AArch64`, Bionic (sin `glibc`) y alineación `16 KB`.
4. Probar `KestrelProbe` en un dispositivo Android ARM64 real en `http://127.0.0.1:8096/healthz`.
5. Sustituir el probe por `jellyfin.dll` + `jellyfin-web/dist` con rutas Android y probar asistente inicial, login y `jellyfin.db`.
6. Compilar `ffmpeg`/`ffprobe` NDK mínimo y validar escaneo + Direct Play desde una carpeta local.
7. Solo tras superar las pruebas 2–6, crear la app Android Kotlin de gestión y la canalización de CI.

---

## 5. Decisión (Go / No-Go)

- **NO-GO** para portar Jellyfin Server como proyecto `Microsoft.NET.Sdk.Android` estándar (`android-arm64`).
- **GO CONDICIONAL** para el enfoque **CoreCLR `linux-bionic-arm64` + IL de `Microsoft.AspNetCore.App` + nativos Bionic + `Service` Android**, manteniendo el servidor upstream casi intacto.
- **Fallback documentado (no elegido aún):** `proot` + Debian/Ubuntu ARM64 `glibc` (mayor sobrecarga y consumo, solo si falla un bloqueo nativo en la Opción B).

---

## 6. Fuentes

- Jellyfin Server: https://github.com/jellyfin/jellyfin
- Jellyfin Releases: https://github.com/jellyfin/jellyfin/releases
- Jellyfin Blog (10.11.0 / 12.0): https://jellyfin.org/posts/
- Jellyfin Web: https://github.com/jellyfin/jellyfin-web
- Jellyfin Android (cliente): https://github.com/jellyfin/jellyfin-android
- Jellyfin FFmpeg: https://github.com/jellyfin/jellyfin-ffmpeg
- Guía oficial de compilación: https://jellyfin.org/docs/general/installation/source/
- Precedente público nativo Android Bionic: https://github.com/Suz41/Fishbowl
- .NET Android build properties: https://learn.microsoft.com/dotnet/android/building-apps/build-properties
- `Microsoft.NETCore.App.Runtime.linux-bionic-arm64`: https://www.nuget.org/packages/Microsoft.NETCore.App.Runtime.linux-bionic-arm64
- Error `NETSDK1082`: https://learn.microsoft.com/dotnet/core/tools/sdk-errors/netsdk1082
- Kestrel: https://learn.microsoft.com/aspnet/core/fundamentals/servers/kestrel
- Android 16 KB page sizes: https://developer.android.com/guide/practices/page-sizes
- Android SAF: https://developer.android.com/guide/topics/providers/document-provider
- Android `MANAGE_EXTERNAL_STORAGE`: https://developer.android.com/training/data-storage/manage-all-files
- Android Foreground Service timeouts (API 35+): https://developer.android.com/develop/background-work/services/fgs/timeout
