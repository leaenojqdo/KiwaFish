# KiwaFish

**Ejecución del auténtico Jellyfin Server upstream en Android ARM64 (`arm64-v8a`) — fase de auditoría y prueba de concepto.**

KiwaFish busca ejecutar el **servidor real de `jellyfin/jellyfin`** en Android con la capa de adaptación más fina posible. No es una reimplementación de Jellyfin, ni un servidor multimedia alternativo, ni un cliente nuevo.

El objetivo es mantener el backend, la API, la gestión de bibliotecas, plugins e interfaz web (`jellyfin-web`) lo más cercanos posible a upstream. KiwaFish solo se encarga de la integración con Android: ciclo de vida y servicio en primer plano, directorios privados de datos/config/caché/logs, permisos y acceso a almacenamiento, red, dependencias nativas y UI mínima de administración.

> **Estado actual: auditoría estática completada — GO CONDICIONAL.**
> - **NO-GO** para compilar `Jellyfin.Server` directamente como app `.NET for Android` (`android-arm64`), porque Microsoft no publica `Microsoft.AspNetCore.App.Runtime.android-arm64` (error `NETSDK1082`).
> - **GO CONDICIONAL** para ejecutar `jellyfin.dll` (IL portable) sobre **CoreCLR `linux-bionic-arm64`** + ensamblados IL gestionados de `Microsoft.AspNetCore.App` + dependencias nativas Bionic (precedente público: [`Suz41/Fishbowl`](https://github.com/Suz41/Fishbowl)).
> - **Todavía no hay APK ni binario compilado/probado en dispositivo.** En este entorno no hay `.NET SDK`, Android NDK ni ADB, y no se ha descargado ningún toolchain ni lanzado ninguna GitHub Action.

---

## Principios del proyecto

- **Upstream primero:** fijar un tag estable de `jellyfin/jellyfin` (recomendado `12.x` o `10.11.x` sobre `net10.0`, no el `master` móvil en `net11.0`) y mantener los parches Android mínimos y aislados.
- **Cero reinvención:** Jellyfin mantiene la API, bibliotecas y UI web; KiwaFish adapta el entorno Android.
- **Probar antes de empaquetar:** validar CoreCLR Bionic + Kestrel, nativos ELF (16 KB), FFmpeg NDK y almacenamiento antes de construir el APK.
- **Disciplina de CI:** no ejecutar workflows pesados, firmas ni compilaciones de APK hasta superar los *gates* técnicos.
- **Solo `arm64-v8a` inicialmente:** otras ABI quedan fuera de alcance.

## Arquitectura objetivo

```text
App Android KiwaFish (pendiente tras superar Gates 1-5)
  ├── Foreground Service + notificación + controles Iniciar/Detener
  ├── Permisos y almacenamiento (getExternalFilesDirs / MANAGE_EXTERNAL_STORAGE opt-in)
  ├── Directorios datos/config/caché/logs/web
  ├── Supervisión del subproceso servidor (límite < 32 hijos)
  └── Lanzador de Web UI (WebView/navegador, cleartext solo en 127.0.0.1)
             |
             v
  CoreCLR linux-bionic-arm64 (nativeLibraryDir / linker64)
  + IL gestionado Microsoft.AspNetCore.App
  + Nativos Bionic (OpenSSL, e_sqlite3 >= 2.1.10, SkiaSharp 3.x, FFmpeg NDK, 16 KB)
             |
             v
       Jellyfin Server upstream (jellyfin.dll + parches mínimos)
             |
             v
       http://127.0.0.1:8096  -->  jellyfin-web/dist (--webdir)
```

## Documentación y artefactos

- [`docs/ANDROID_FEASIBILITY.md`](docs/ANDROID_FEASIBILITY.md) — **matriz completa de compatibilidad** (.NET, ASP.NET Core/Kestrel, OpenSSL, ICU, SQLite, SkiaSharp, FFmpeg, Jellyfin Web, SAF/almacenamiento, ciclo de vida, licencias y 16 KB).
- [`docs/INITIAL_RESEARCH.md`](docs/INITIAL_RESEARCH.md) — auditoría detallada respondiendo a las 6 preguntas clave y decisión Go/No-Go.
- [`docs/AI_STUDIO_BRIEF.md`](docs/AI_STUDIO_BRIEF.md) — brief técnico inicial del proyecto.
- [`poc/`](poc/README.md) — prueba de concepto mínima:
  - `poc/kestrel-bionic-probe/` — sonda Kestrel loopback-only (`net10.0`, **pendiente de compilar/ejecutar** cuando se disponga de `.NET 10 SDK` + Android ARM64).
  - `poc/scripts/check_elf_android_compat.py` — auditor ELF64 (AArch64, Bionic vs glibc y alineación de páginas de **16 KB**), probado localmente sin dependencias externas.

## Estado de desarrollo

| Área | Estado |
|---|---|
| Definición del repositorio y principios | Hecho |
| Auditoría estática upstream y precedentes | Hecho (falta fijar SHA exacto del tag `net10.0` al clonar) |
| Matriz de compatibilidad y licencias | Hecho (`docs/ANDROID_FEASIBILITY.md`) |
| Hosting `.NET for Android` estándar (`android-arm64`) | **NO-GO** (`NETSDK1082`) |
| Hosting CoreCLR `linux-bionic-arm64` + IL `Microsoft.AspNetCore.App` | **GO condicional** (precedente público; `poc/` pendiente de ejecutar) |
| Auditor ELF64 (`AArch64` / Bionic / 16 KB) | Hecho y verificado sintéticamente (`poc/scripts/`) |
| Compilación NDK de `ffmpeg`/`ffprobe` | Pendiente (portable `glibc >= 2.28` incompatible) |
| Integración de almacenamiento sin root | Diseñada por fases (pendiente validar) |
| Web UI local (`jellyfin-web/dist` vía `--webdir`) | Viable documentalmente (pendiente probar) |
| App Android Kotlin / APK / GitHub Actions | **No iniciado** (bloqueado hasta superar Gates 1–5) |

## Siguientes pasos

1. **Gate 1:** fijar tag estable exacto de `jellyfin/jellyfin` (`12.x` o `10.11.x`, `net10.0`), anotar SHA, `global.json`, `Directory.Packages.props` y tag pareado de `jellyfin-web`.
2. **Gate 2:** en una **única ejecución controlada** (entorno con `.NET 10 SDK` + dispositivo ARM64), compilar y probar `poc/kestrel-bionic-probe/` en `http://127.0.0.1:8096/healthz`.
3. **Gate 3:** ejecutar `python3 poc/scripts/check_elf_android_compat.py` sobre todos los nativos (`.so`, `ffmpeg`, `ffprobe`).
4. **Gate 4:** arrancar `jellyfin.dll` real + `jellyfin-web/dist` con rutas Android y validar asistente inicial y `jellyfin.db`.
5. **Gate 5:** compilar `ffmpeg`/`ffprobe` mínimo con Android NDK (16 KB) y probar escaneo + Direct Play desde una carpeta local.

## Referencias oficiales

- [Jellyfin Server](https://github.com/jellyfin/jellyfin) · [Releases](https://github.com/jellyfin/jellyfin/releases) · [Source build docs](https://jellyfin.org/docs/general/installation/source/)
- [Jellyfin Web](https://github.com/jellyfin/jellyfin-web) · [Jellyfin Android (cliente)](https://github.com/jellyfin/jellyfin-android) · [Jellyfin FFmpeg](https://github.com/jellyfin/jellyfin-ffmpeg)
- [Precedente público nativo Android Bionic (`Suz41/Fishbowl`)](https://github.com/Suz41/Fishbowl)
- [.NET Android build properties](https://learn.microsoft.com/dotnet/android/building-apps/build-properties) · [Kestrel](https://learn.microsoft.com/aspnet/core/fundamentals/servers/kestrel) · [NETSDK1082](https://learn.microsoft.com/dotnet/core/tools/sdk-errors/netsdk1082)
- [Android 16 KB page sizes](https://developer.android.com/guide/practices/page-sizes) · [SAF](https://developer.android.com/guide/topics/providers/document-provider) · [Foreground service timeouts](https://developer.android.com/develop/background-work/services/fgs/timeout)

## Alcance y exclusiones

KiwaFish **no** reescribe la API ni el motor de Jellyfin en Kotlin, **no** reemplaza al cliente oficial Jellyfin Android, **no** promete transcodificación por hardware antes de validarla y **no** exige root, ROM personalizada ni distribución Linux permanente.
