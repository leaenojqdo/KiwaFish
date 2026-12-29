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

## Almacenamiento remoto y KiwaSync

KiwaFish ya no depende de Android Storage Access Framework, DocumentsProvider, URI grants ni permisos persistentes. La integración con KiwaSync usa un proveedor IPC privado y un filesystem virtual propio:

- KiwaSync conserva su `DocumentsProvider` para el resto de Android, pero KiwaFish no lo consume.
- Un `ContentProvider.call()` separado entrega a KiwaFish los servidores HTTP/WebDAV configurados y su estado de actividad, sin credenciales. Valida el UID y el paquete llamante; las credenciales solo se solicitan al abrir un medio y se transfieren en memoria, nunca se registran ni se persisten en KiwaFish.
- KiwaFish presenta los servidores como rutas estables `/kiwafish-remote/<serverId>/...` mediante su adaptador `IFileSystem` de Jellyfin.
- El listado (paginado para respetar el límite Binder de Android) y los metadatos se consultan a través de la lógica HTTP/WebDAV ya probada en KiwaSync. Las lecturas de medios usan HTTP Range hacia el endpoint loopback de rclone.
- FFmpeg/FFprobe acceden a un puente HTTP loopback con token aleatorio por proceso; las credenciales Basic Auth nunca aparecen en rutas ni argumentos de procesos.
- El selector nativo `+ Remoto` muestra los servidores activos y escribe la ruta virtual en el campo real del selector de carpetas Jellyfin 12.4. No altera el explorador normal ni las sesiones web remotas.
- WebDAV y HTTP usan HTTP claro en esta etapa; HTTPS queda fuera del alcance actual.

La arquitectura se separa en `RemoteServerCatalog`, `RemoteHttpRangeStream`, `RemoteHttpBridge` y `RemoteAwareFileSystem`. La comunicación con KiwaSync se mantiene fuera de los hooks Jellyfin para que, si cambia el servidor upstream, solo haya que adaptar la capa `IFileSystem`/hooks y no reescribir los clientes HTTP ni el catálogo IPC.

La integración de código aún necesita una compilación y pruebas en dispositivo. Para usarla también hay que instalar una compilación actualizada de KiwaSync que incluya el nuevo proveedor IPC; la versión antigua de KiwaSync no expone ese puente. No declarar escaneo, FFprobe, Direct Play, seek ni transcodificación como confirmados hasta probarlos de extremo a extremo con KiwaSync activo, detenido y reactivado.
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

