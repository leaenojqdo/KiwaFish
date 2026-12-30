> **SUPERSEDED — legacy design, 2026-12-30.** This document describes the virtual-filesystem approach that KiwaFish has decided to retire. It is retained only as a historical record of the old implementation. Do not use it as the target architecture; see [REMOTE_MEDIA_SOURCE_ARCHITECTURE.md](REMOTE_MEDIA_SOURCE_ARCHITECTURE.md).

# Almacenamiento remoto KiwaSync en KiwaFish

## Objetivo

KiwaFish consume los servidores HTTP y WebDAV que KiwaSync ya tiene activos. No monta rclone en el sistema Android, no usa FUSE y no depende de Android Storage Access Framework.

La ruta virtual estable es:

`/kiwafish-remote/<serverId>/<ruta-relativa>`

El identificador de servidor deriva del UUID persistente de KiwaSync, por lo que renombrar, detener o reiniciar un servidor no cambia la ruta.

## Comunicación entre aplicaciones

KiwaSync conserva su `KiwaDocumentsProvider` para los selectores de Android. KiwaFish no lo utiliza. La integración nueva usa un `ContentProvider.call()` independiente:

- Authority: `com.aistudio.kiwasync.kwrcln.kiwafish`.
- Métodos: `listActiveServers`, `listChildren`, `statEntry`.
- El proveedor comprueba `Binder.getCallingUid()` y exige que el único paquete asociado sea `io.github.leaenojqdo.kiwafish`.
- `listServers` entrega únicamente IDs, nombres, protocolos y estado; conserva también los servidores detenidos para distinguir una caída temporal de una eliminación.
- `getEndpoint` se invoca solo al abrir un medio seleccionado. KiwaSync descifra entonces sus credenciales y entrega el encabezado Authorization transitoriamente. No se guardan en KiwaFish ni se registran en logs.
- KiwaFish declara la visibilidad del paquete KiwaSync para Android 11+.

Este IPC no comparte ni modifica el contrato SAF existente.

## Capas en KiwaFish

- `RemoteServerCatalog`: consulta el catálogo y los metadatos por IPC, valida IDs, rutas y hosts loopback.
- `RemoteHttpRangeStream`: abre lecturas HTTP con Range, mantiene el stream secuencial y vuelve a abrirlo al hacer seek.
- `RemoteHttpBridge`: servidor HTTP loopback con token aleatorio por proceso para que FFmpeg/FFprobe puedan leer rutas virtuales sin recibir credenciales.
- `RemoteAwareFileSystem`: adapta el catálogo al `IFileSystem` de Jellyfin y deja intactas las rutas locales.

El cliente HTTP no depende de tipos internos de Jellyfin. Si una versión upstream cambia los hooks o la interfaz de filesystem, la adaptación debe limitarse a `RemoteAwareFileSystem` y los parches mínimos de Jellyfin.

## Protocolos y límites

- WebDAV: PROPFIND para listados/metadatos y GET Range para contenido.
- HTTP de rclone: listado/metadatos y GET Range a través del cliente ya existente de KiwaSync.
- Ambos protocolos usan HTTP claro en esta fase. HTTPS no está habilitado.
- Los redirects están desactivados para impedir que Authorization se reenvíe a otro host.
- Los endpoints aceptados deben ser `127.0.0.1` o `::1`.
- Las rutas remotas son de solo lectura desde Jellyfin.
- KiwaSync debe permanecer instalado y el servidor seleccionado debe estar activo.
- Si KiwaSync no está disponible, las rutas remotas fallan como I/O; no deben interpretarse como carpetas vacías ni borrar elementos existentes de la biblioteca.

## Selector de Jellyfin

El botón nativo `+ Remoto` aparece solo en el WebView local de KiwaFish. Muestra servidores activos de KiwaSync y escribe la ruta virtual en `.directoryPicker #txtDirectoryPickerPath` de Jellyfin Web 12.4, serializada como literal JSON. El selector normal de Jellyfin permanece sin cambios para rutas locales y para clientes remotos.

## Estado de validación

La integración fuente está conectada, pero no debe considerarse validada hasta completar:

1. Compilación .NET Android ARM64 y firma APK.
2. Arranque Jellyfin local con KiwaSync ausente (no debe bloquear el servidor).
3. Listado de carpetas y metadatos en servidores WebDAV y HTTP.
4. Bibliotecas con subcarpetas, nombres con espacios, tildes, NaN