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

Estos hitos corresponden a una compilación anterior a los cambios de almacenamiento remoto descritos más abajo; la última run exitosa no incluye esta revisión del código. La siguiente compilación debe iniciarse manualmente para validar los cambios nuevos.

Esto **no equivale todavía a declarar Jellyfin completamente funcional**. Falta validar sistemáticamente el ciclo completo de bibliotecas, escaneo, metadatos, plugins, Direct Play, transcodificación, acceso LAN y almacenamiento remoto. El servidor probado hasta ahora escucha solo en loopback.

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
- Las ubicaciones remotas de KiwaSync serán una opción adicional, nunca un reemplazo del explorador y las rutas normales de Jellyfin.
- No afirmar compatibilidad funcional basándose solo en una compilación. Se requiere prueba en dispositivo.

## Fuentes multimedia remotas y KiwaSync

La implementación anterior que representaba WebDAV/HTTP como un filesystem virtual se está retirando. **El decorador `RemoteAwareFileSystem` y las rutas `/kiwafish-remote/...` ya no forman parte del host activo ni de la secuencia de parches.** KiwaFish conserva únicamente dos hooks de stream para que Jellyfin pueda abrir contenido remoto con rangos y resolver la entrada de FFmpeg/FFprobe; no hay decorador de `IFileSystem`.

La nueva integración en curso ya incluye:

- Identidad opaca y estable `kiwafish://remote/<serverId>/<relativeKey>`, independiente del nombre visible, endpoint y credenciales del servidor. Las ubicaciones antiguas `/kiwafish-remote/<serverId>/...` y `/kiwafish-saf/<rootId>/...` se aceptan solo como entrada de migración y se convierten automáticamente al nuevo locator al escanear cuando se puede recuperar la identidad de KiwaSync; nunca se generan rutas nuevas con esos formatos. Los elementos cacheados se conservan si una fuente está desconectada.
- Catálogo `IRemoteMediaCatalog` conectado al IPC de KiwaSync, con paginación, validación de rutas y errores de proveedor que no se convierten en directorios vacíos.
- Adaptador que crea elementos Jellyfin `Movie`, `Audio` y `Folder` con IDs deterministas. La raíz `CollectionFolder` enumera las ubicaciones remotas desde `LibraryOptions.PathInfos` y persiste los elementos como hijos reales.
- Fuente de reproducción Jellyfin que conserva la identidad opaca; FFprobe/FFmpeg reciben una URL loopback efímera y la reproducción directa abre el stream HTTP/WebDAV mediante Range.
- Validación de roots remotos en Jellyfin sin crear shortcuts locales. Por ahora, una biblioteca debe contener roots locales o roots remotos, no una mezcla de ambos.

KiwaSync conserva su DocumentsProvider SAF para otras aplicaciones Android. KiwaFish usa el IPC privado de KiwaSync; no solicita grants SAF ni necesita presentar las fuentes remotas como directorios Android. Direct Play y Direct Stream quedan habilitados por defecto; la transcodificación remota con FFmpeg permanece desactivada hasta activar su interruptor en la pantalla principal. Solo lee el antiguo `saf-roots.json` para traducir bibliotecas ya guardadas con `/kiwafish-saf/...`; no abre esos URI ni consulta el proveedor SAF.

**Estado de validación:** el código y los parches están publicados, pero esta revisión todavía no tiene una compilación nueva ni una prueba de extremo a extremo en el Moto E32. Los contratos estáticos se han ampliado para cubrir la integración de `Folder`, `CollectionFolder`, metadatos y reproducción; no se deben confundir esas comprobaciones con una prueba funcional.

- Diseño y mapa de dependencias: [REMOTE_MEDIA_SOURCE_ARCHITECTURE.md](docs/REMOTE_MEDIA_SOURCE_ARCHITECTURE.md).
- La próxima compilación debe iniciarse manualmente después de revisar el conjunto completo de cambios. No se ha iniciado una Actions run.
## Construcción

El workflow integrado compila Jellyfin Server/Web 12.4 y el host Android ARM64. Los submódulos deben estar fijados según `upstream/LOCK.json`. No se debe lanzar una Actions run para probar hipótesis pequeñas: primero revisar el código y los gates previsibles, y luego realizar una única compilación deliberada.

## Referencias

- [Decisión de host Android](docs/ANDROID_DOTNET_HOST_BRIDGE.md)
- [Estado de la compilación integrada](docs/INTEGRATED_HOST_BUILD_STATUS.md)
- [Diseño de almacenamiento remoto y selección de bibliotecas](docs/REMOTE_ANDROID_LIBRARY_SELECTION.md)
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

