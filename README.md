# KiwaFish

**Objetivo:** ejecutar Jellyfin Server y Jellyfin Web upstream dentro de una aplicación Android, con adaptaciones específicas de plataforma sin sustituir el servidor por una implementación propia.

## Estado actual

La única implementación activa del APK es **`android-dotnet/KiwaFish.AndroidHost.csproj`**: .NET 10 Android + Mono, ARM64, Android API 30 mínimo, Jellyfin Server/Web 12.4 fijados por SHA y FFmpeg/FFprobe Android.

Hitos comprobados en un Motorola Moto E32 con Android 11:
- El APK integrado compila y se instala.
- Jellyfin upstream inicia y responde en `http://127.0.0.1:8096`.
- Jellyfin Web y el asistente de configuración inicial se sirven desde el teléfono.
- Las API de Jellyfin atendieron solicitudes HTTP locales.
- FFmpeg y FFprobe Android ARM64 ejecutaron correctamente sus comprobaciones `-version`.

Estos hitos corresponden a una compilación anterior a los cambios SAF descritos más abajo; la última run exitosa no incluye esta revisión del código. La siguiente compilación debe iniciarse manualmente para validar los cambios nuevos.

Esto **no equivale todavía a declarar Jellyfin completamente funcional**. Falta validar sistemáticamente el ciclo completo de bibliotecas, escaneo, metadatos, plugins, Direct Play, transcodificación, acceso LAN y almacenamiento SAF/remoto. El servidor probado hasta ahora escucha solo en loopback.

## Una sola ruta de ejecución

El host .NET Android es la única ruta que produce el APK de KiwaFish y ejecuta Jellyfin. La antigua aplicación Gradle/Kotlin y los adaptadores de `engine/` fueron prototipos de investigación: no son otro motor activo y no deben recibir nuevas funciones independientes ni generar APK alternativos.

- Host Android real: `android-dotnet/`
- Parches mínimos al Jellyfin upstream fijado: `engine/patches/`
- Preparación y verificación de los parches: `scripts/apply-jellyfin-android-patches.sh`
- Workflow integrado: `.github/workflows/android-integrated-host.yml`
- Estado y decisiones: `docs/`

No se debe copiar el prototipo Kotlin al APK ni crear un segundo Jellyfin host. Las adaptaciones futuras deben conectarse al proceso upstream que ya ejecuta `Program.RunEmbeddedAsync`.

## Principios

- Conservar APIs, controladores, usuarios, bibliotecas, metadatos, plugins, subtítulos, protocolos y funciones upstream de Jellyfin.
- Adaptar únicamente las capas necesarias para Android: ciclo de vida, almacenamiento, red, procesos y dependencias nativas.
- Direct Play como comportamiento preferido; la transcodificación debe seguir disponible y ser configurable, no eliminarse.
- No usar root, proot, rootfs, contenedores ni un servidor externo.
- Las rutas locales que Jellyfin ya admite deben seguir funcionando sin cambios.
- Las ubicaciones SAF/remotas serán una opción adicional, nunca un reemplazo del explorador y las rutas normales de Jellyfin.
- No afirmar compatibilidad funcional basándose solo en una compilación. Se requiere prueba en dispositivo.

## Almacenamiento Android y KiwaSync

La integración SAF está implementada como una opción adicional del cliente KiwaFish ejecutado en Android:
- El explorador de rutas original de Jellyfin permanece disponible para todos los clientes.
- Solo el WebView local de KiwaFish muestra `+ SAF (KiwaSync)`; la selección se realiza con el selector nativo de Android.
- La ruta se inserta en el campo real del `DirectoryBrowser` Jellyfin 12.4 y se dejan actuar sus eventos de listado/validación.
- Si Jellyfin Web se abre desde una laptop u otro dispositivo, no se intenta abrir el selector del teléfono servidor: se mantiene el flujo normal de Jellyfin.
- KiwaSync ya publica servidores HTTP/WebDAV activos como raíces de su `DocumentsProvider`. KiwaFish conserva la referencia SAF aunque KiwaSync se detenga temporalmente.

KiwaFish registra la URI persistente y expone una ruta virtual al `IFileSystem` upstream. El puente de medios usa descriptores SAF y HTTP Range para FFmpeg/FFprobe cuando el proveedor permite tamaño y seek verificables; si entrega un descriptor no seekable, se transmite secuencialmente y se ignora Range. La integración de código está hecha, pero el escaneo y la reproducción completos aún deben validarse de extremo a extremo en dispositivo. Ver `docs/SAF_ANDROID_LIBRARY_SELECTION.md`.

La integración de biblioteca y reproducción todavía requiere pruebas funcionales de extremo a extremo con KiwaSync activo/detenido, escaneo, FFprobe, Direct Play, seek y transcodificación en dispositivo; no se debe interpretar una compilación correcta como validación de esos escenarios.

## Construcción

El workflow integrado compila Jellyfin Server/Web 12.4 y el host Android ARM64. Los submódulos deben estar fijados según `upstream/LOCK.json`. No se debe lanzar una Actions run para probar hipótesis pequeñas: primero revisar el código y los gates previsibles, y luego realizar una única compilación deliberada.

## Referencias

- [Decisión de host Android](docs/ANDROID_DOTNET_HOST_BRIDGE.md)
- [Estado de la compilación integrada](docs/INTEGRATED_HOST_BUILD_STATUS.md)
- [Diseño SAF y selección de bibliotecas](docs/SAF_ANDROID_LIBRARY_SELECTION.md)
- [Investigación Android](docs/ANDROID_FEASIBILITY.md)
- [Parches upstream](engine/patches/README.md)


## Herramientas y componentes de la compilación

- Host Android: **.NET 10 + Mono**, proyecto `android-dotnet/KiwaFish.AndroidHost.csproj`.
- Target: Android ARM64, mínimo API 30; compilación Android mediante .NET SDK / workload Android.
- Servidor y web: Jellyfin upstream **12.4**, fijados por SHA en `upstream/LOCK.json`.
- Motor multimedia: FFmpeg upstream **n8.1.3**, compilado con Android NDK mediante `native/ffmpeg/build-android.sh`.
- Parches Android de Jellyfin: `engine/patches/`, aplicados por `scripts/apply-jellyfin-android-patches.sh`.
- Automatización: GitHub Actions; revisar primero los locks y scripts antes de iniciar una compilación.

## Licencias y código de terceros

KiwaFish integra Jellyfin Server y Jellyfin Web, ambos bajo **GPL-2.0-only** en las revisiones fijadas. Por ello, la distribución integrada de KiwaFish se publica bajo GPL-2.0-only. FFmpeg es un componente separado y conserva su propia licencia según el perfil de compilación: LGPL-2.1-or-later por defecto, o GPL-3.0-or-later al usar `--gpl`. Consulta [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md), [native/ffmpeg/LICENSES.md](native/ffmpeg/LICENSES.md) y `LICENSES/`.

