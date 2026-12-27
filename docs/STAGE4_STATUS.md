> **Nota histórica:** este informe documenta una etapa anterior basada en Jellyfin v12.0 y en una arquitectura de adaptadores que no constituye el host integrado actual. La línea base vigente es Jellyfin Server/Web v12.4. Consultar [INTEGRATED_HOST_BUILD_STATUS.md](INTEGRATED_HOST_BUILD_STATUS.md) y [JELLYFIN_ANDROID_BOOTSTRAP.md](JELLYFIN_ANDROID_BOOTSTRAP.md).

# KiwaFish — Estado de Etapa 4

**Fecha de verificación:** 2026-12-26  
**Línea base upstream:** `jellyfin v12.0` (`6c073e19ddf604b2369c638716164fdab4c952dc`) + `jellyfin-web v12.0` (`0e83c6a724b31f3e9b5a499244331a288c060a4a`)  
**FFmpeg fijado:** `jellyfin/jellyfin-ffmpeg` tag `v8.1.3-2` (`7250de8375a4959ac1c25c139ce9789fdac199fb`) / `FFmpeg/FFmpeg` tag `n8.1.3` (`1041abdc962f4cc4f394aa8de9dc5236c0c3b9e7`)

> **Diferenciación honesta de pruebas:**
> - **Código implementado y compilado para `android-arm64`:** adaptadores multimedia (`MediaBrowser.MediaEncoding`, `Jellyfin.MediaEncoding.Hls`, `StreamBuilder`, `SubtitleEditParser`, `EncoderValidator`, `ProbeResultNormalizer`, `KiwaFish.Android.Adapters`, `KiwaFish.Engine.Host`) y Kotlin (`MediaBinaryLocator`, `EngineController`, `MainActivity`).
> - **Binarios FFmpeg/FFprobe ejecutados en esta sesión:** **solo host `x86_64` (`/usr/bin/ffmpeg` 4.4.2)** para validar parsers reales, extracción de subtítulos, `pipe:0` SAF y pruebas de rango. **No** son binarios Android ni se empaquetan en el APK.
> - **Bloqueado en este entorno:** compilación cruzada de `libffmpeg.so`/`libffprobe.so` para `arm64-v8a` (**no hay Android NDK ni `clang`/`gcc`/`make`/`cmake`/`ninja`** instalados), ejecución en dispositivo/emulador Android real y hosting HTTP/MVC (`NETSDK1082`).

---

## 1. Archivos creados y modificados en Etapa 4

| Área | Rutas | Propósito |
| --- | --- | --- |
| FFmpeg / NDK / Licencias | `native/ffmpeg/LOCK.json`, `native/ffmpeg/build-android.sh`, `native/ffmpeg/LICENSES.md`, `native/DEPS_MATRIX.json` | Fija versiones/SHAs exactos, perfil de códecs/filtros/protocolos sin aceleraciones de escritorio, avisos LGPL/GPL y script reproducible NDK (`arm64-v8a` por defecto; `armeabi-v7a`/`x86_64` soportados) con alineación de página de 16 KB (`-Wl,-z,max-page-size=16384`) y salida `jniLibs/<abi>/libffmpeg.so` + `libffprobe.so`. |
| Adaptadores .NET multimedia | `engine/adapters/KiwaFish.Android.Adapters.csproj` (añade `MediaBrowser.MediaEncoding` y `Jellyfin.MediaEncoding.Hls`), `engine/adapters/Media/KiwaFishLocalizationManager.cs`, `KiwaFishFfmpegLocator.cs`, `KiwaFishMediaAnalyzer.cs`, `KiwaFishDirectPlayEngine.cs`, `KiwaFishSubtitleAdapter.cs`, `KiwaFishTranscodeGuard.cs`, `engine/adapters/Storage/KiwaFishFileSystemAdapter.cs` (`IsContentUri` estático) | Integración real con `EncoderValidator`, `ProbeResultNormalizer`, `FFProbeHelpers`, `JsonBoolStringConverter`, `StreamBuilder`, `ITranscoderSupport`, `SubtitleEditParser` (`libse`), lectura SAF vía `pipe:0`, streaming por rangos RFC 9110 y guardia de transcodificación desactivada por defecto. |
| Host del motor / IPC | `engine/KiwaFish.Engine.Host/EngineBootstrapContract.cs`, `KiwaFishEngineBootstrap.cs`, `KiwaFishEngineJsonBridge.cs` | Nuevas acciones JSON: `media_env`, `probe_media`, `plan_playback`, `list_subtitles`, `extract_subtitle`, `transcode_plan`; limpieza automática de cachés temporales de subtítulos/transcodificación en `stop`. |
| Android Kotlin | `android/app/src/main/AndroidManifest.xml` (`android:extractNativeLibs="true"`), `android/app/src/main/kotlin/com/kiwafish/app/MediaBinaryLocator.kt`, `EngineController.kt`, `MainActivity.kt` | Inspección ELF/ABI y permiso de ejecución en `applicationInfo.nativeLibraryDir`, verificación de espacio libre en `cacheDir`, limpieza en `markStopped`, estado de Direct Play y FFmpeg visible en UI (y prevención de bucle de callback en `Switch`). |
| Pruebas Etapa 4 | `engine/KiwaFish.Engine.Tests/Stage4MediaTests.cs`, `Program.cs` | 29 pruebas nuevas de Etapa 4 ejecutadas junto a las 25 de Etapa 3 (**54/54 en verde**). |

---

## 2. Hallazgos reales corregidos durante las pruebas

1. **`JsonBoolStringConverter` en salida real de `ffprobe`:** al ejecutar `ffprobe` real sobre MKV, el JSON contenía booleanos serializados como cadena. Se añadió `Jellyfin.Extensions.Json.Converters.JsonBoolStringConverter` (igual que `MediaEncoder.cs` upstream).
2. **`SubtitleEditParser.Parse`:** espera la extensión sin punto inicial (`"srt"`, no `".srt"`). Se corrigió en `KiwaFishSubtitleAdapter.ConvertSubtitleText`.
3. **`CultureDto` y `MediaOptions` en Jellyfin `v12.0`:** `KiwaFishLocalizationManager` usa el constructor de 4 parámetros de `CultureDto`, y `KiwaFishDirectPlayEngine` usa `MediaOptions` (no `VideoOptions`).
4. **`EncoderValidator` whitelist:** el `ffmpeg 4.4.2` del host coincidió con 32 decodificadores y 21 codificadores de la lista requerida por `EncoderValidator` upstream.

---

## 3. Resultados exactos de compilación y pruebas

| Verificación | Comando | Resultado |
| --- | --- | --- |
| Pruebas Etapa 3 + 4 (host `net10.0` + `/usr/bin/ffmpeg` 4.4.2) | `dotnet run --project engine/KiwaFish.Engine.Tests/KiwaFish.Engine.Tests.csproj -c Release` | **EXIT 0 — `ALL 54 STAGE 3+4 TESTS PASSED.`** |
| Adaptadores `android-arm64` (13 proyectos) | `dotnet build engine/adapters/KiwaFish.Android.Adapters.csproj -c Release -r android-arm64 --self-contained true -v minimal` | **EXIT 0 — `Build succeeded. 0 Warning(s) 0 Error(s)`** |
| Host del motor `android-arm64` (14 proyectos) | `dotnet build engine/KiwaFish.Engine.Host/KiwaFish.Engine.Host.csproj -c Release -r android-arm64 --self-contained true -v minimal` | **EXIT 0 — `Build succeeded. 0 Warning(s) 0 Error(s)`** |
| Kotlin Android (`compileDebugKotlin`) | `gradle -p android :app:compileDebugKotlin --no-daemon --console=plain` | **EXIT 0 — `BUILD SUCCESSFUL in 1m 2s`** |
| Regresión Etapa 1 | `python3 tests/verify_stage1.py` | **EXIT 0 — `Stage 1 summary: 26 passed, 0 failed.`** |
| Sintaxis script NDK | `bash -n native/ffmpeg/build-android.sh` | **EXIT 0 — `SYNTAX_OK`** |

### Cobertura real de las 29 pruebas de Etapa 4

- Localización y marcado honesto `HostDevelopmentOnly` del FFmpeg/FFprobe del host; validación vía `EncoderValidator` real upstream (32 decodificadores, 21 codificadores).
- Rechazo de binarios `libffmpeg.so`/`libffprobe.so` no-ELF y rechazo de binario `x86_64` cuando se exige ABI `arm64-v8a`.
- Generación real de `demo.mkv` (H.264 320x240 24fps + AAC 48kHz 2ch `eng` + SRT embebido `spa`) y `demo.mp4` fragmentado (`mov_text` `spa`).
- Análisis real con `ffprobe` + `FFProbeHelpers` + `ProbeResultNormalizer` sobre POSIX MKV (duración 2.02s, vídeo `h264`, audio `aac 48kHz 2ch eng`, subtítulo `subrip spa`).
- Análisis real con `ffprobe` sobre URI SAF `content://` vía `pipe:0` (sin copiar el vídeo al `DataPath`).
- Planificación con `StreamBuilder` real upstream: `DirectPlay` por defecto para MKV H.264/AAC; bloqueo de transcodificación silenciosa cuando un perfil incompatible exige recodificar y el opt-in está desactivado.
- Streaming por rangos RFC 9110: `200 OK` POSIX, `206 Partial Content` exacto en POSIX **y** SAF `content://`, y `416 Range Not Satisfiable` fuera de rango.
- Subtítulos: descubrimiento externo `.srt`/`.vtt` en POSIX y `.srt` en SAF `content://`, extracción real de SRT embebido vía `ffmpeg` y conversión SRT → `WEBVTT` con `SubtitleEditParser` real upstream (`libse`).
- `TranscodeGuard`: bloquea transcodificación por defecto, rechaza `h264_nvenc`, rechaza caché con espacio insuficiente y genera plan HLS con `-threads 2` únicamente con opt-in explícito.
- Puente JSON extremo a extremo: `media_env`, `probe_media`, `plan_playback`, `extract_subtitle` (`WEBVTT`), `transcode_plan` (bloqueado por defecto) y limpieza de caché de subtítulos al hacer `stop`.

---

## 4. Pendientes y bloqueos reales

- **Sin Android NDK en el entorno:** `native/ffmpeg/build-android.sh` está listo y validado sintácticamente, pero no se pudieron compilar binarios ELF `arm64-v8a` reales (`libffmpeg.so` / `libffprobe.so`) ni ejecutar `ffmpeg`/`ffprobe` en Android físico o emulador.
- **Integración HTTP/MVC (`NETSDK1082`):** `Microsoft.AspNetCore.App.Runtime.android-arm64` sigue devolviendo HTTP 404 en NuGet; el streaming por rangos y `plan_playback` están listos a nivel de adaptador pero falta el host HTTP real dentro del APK para servir a clientes Jellyfin externos.
- **Sin `.git` local ni GitHub Actions:** el workspace carece de directorio `.git`; no se han lanzado Actions ni APK firmados.
