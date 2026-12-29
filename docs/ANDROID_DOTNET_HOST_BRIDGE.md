# Host Android único de KiwaFish

## Decisión

El único host activo es `android-dotnet/KiwaFish.AndroidHost.csproj`. Es una aplicación .NET 10 Android con Mono que empaqueta las assemblies reales de Jellyfin Server 12.4, la distribución Web coincidente y las dependencias Android ARM64.

La antigua aplicación `android/` (Gradle/Kotlin) y las clases de `engine/KiwaFish.Engine.Host` / `engine/adapters` fueron prototipos previos. No se compilan en el APK integrado, no controlan el servidor que se ejecuta en el teléfono y no deben tratarse como implementaciones funcionales paralelas. Se conservan temporalmente como material histórico de investigación; cualquier función que se recupere debe portarse directamente al host activo o eliminarse tras verificar que ya no aporta valor.

## Flujo de ejecución activo

1. `android-dotnet/MainActivity.cs` ofrece los controles básicos del servidor.
2. `KiwaFishServerService.cs` mantiene el servicio Android en primer plano y controla el ciclo de vida.
3. `JellyfinEmbeddedRuntime.cs` prepara los recursos, comprueba FFmpeg/FFprobe y ejecuta `Jellyfin.Server.Program.RunEmbeddedAsync`.
4. Los parches mínimos de `engine/patches/` adaptan el ciclo de vida y el hosting de Jellyfin upstream.
5. Jellyfin conserva su pipeline normal de configuración, migraciones, DI, Kestrel, controladores, autenticación, bibliotecas y Web.

No se crea un servidor alternativo ni se reimplementan endpoints Jellyfin.

## Comprobado en dispositivo

En el Motorola Moto E32 / Android 11:
- El host Jellyfin inicia.
- `127.0.0.1:8096` atiende el asistente Web y endpoints de API.
- FFmpeg y FFprobe Android ARM64 ejecutan `-version`.
- El apagado observado en logs terminó de forma ordenada cuando el servicio fue detenido.

Pendiente de una matriz de aceptación: alta de usuario, creación y persistencia de bibliotecas, escaneo, proveedores de metadatos, plugins, reproducción, subtítulos, Direct Play, transcodificación, LAN y reinicio tras cierre del proceso.

## Red

El runtime actual fuerza deliberadamente loopback en `EnsureLoopbackNetworkConfig`: desactiva acceso remoto y descubrimiento y fija `127.0.0.1`. La opción LAN del prototipo Kotlin no controla este host y no debe presentarse como funcional. La futura configuración LAN debe modificar el runtime real sin duplicar la lógica de red de Jellyfin.

## Almacenamiento remoto

KiwaFish ya no contiene el adaptador SAF ni consume `DocumentsProvider`. El host activo instala `RemoteAwareFileSystem`, que expone las carpetas HTTP/WebDAV de KiwaSync como rutas virtuales estables. KiwaSync conserva su proveedor SAF para otros selectores Android, pero la comunicación con KiwaFish se realiza mediante un `ContentProvider.call()` independiente, validado por UID y paquete.

El listado/metadatos se resuelven dentro de KiwaSync. Las credenciales se solicitan solo al abrir un medio, en memoria. Las lecturas usan HTTP Range al endpoint loopback; FFmpeg/FFprobe acceden a través de `RemoteHttpBridge`, también loopback y protegido con token aleatorio. La capa HTTP/IPC está separada de los hooks de Jellyfin para limitar futuras adaptaciones upstream. Véase [Remote Android library selection](REMOTE_ANDROID_LIBRARY_SELECTION.md).

La implementación fuente está conectada, pero requiere compilación y pruebas en dispositivo. No declarar todavía escaneo, FFprobe, Direct Play, seek ni transcodificación como validados.

## Workflow

`.github/workflows/android-integrated-host.yml` es el único workflow que produce el APK integrado. Los workflows de PoC/feasibility son históricos y no producen la aplicación distribuible.
