# SAF como segunda opción de selección de bibliotecas

## Requisito de producto

El selector Android debe ser una opción adicional, no un reemplazo del explorador de Jellyfin.

- El explorador de rutas de Jellyfin y la entrada de rutas habituales deben permanecer sin cambios.
- Si el usuario accede desde una laptop u otro cliente, Jellyfin debe seguir mostrando su explorador y sus rutas normales.
- Solo cuando la interfaz se ejecuta dentro de KiwaFish en el mismo teléfono Android se puede mostrar una acción adicional para abrir `ACTION_OPEN_DOCUMENT_TREE`.
- La selección Android devuelve una referencia al servidor que corre en ese teléfono. No se debe intentar abrir el selector del teléfono desde una sesión Web remota.

## Flujo implementado en KiwaFish

1. Jellyfin Web conserva su `DirectoryBrowser` y el botón normal de explorar carpetas.
2. Solo el WebView local de KiwaFish muestra la acción nativa `+ SAF (KiwaSync)`; no se inyecta en navegadores remotos.
3. El usuario abre primero el selector normal de carpetas de Jellyfin y, con ese diálogo abierto, pulsa `+ SAF`.
4. KiwaFish ejecuta `ACTION_OPEN_DOCUMENT_TREE`, conserva el permiso de lectura con `TakePersistableUriPermission` y registra la URI del árbol.
5. Al volver, KiwaFish localiza el campo real de Jellyfin 12.4 `.directoryPicker #txtDirectoryPickerPath`, inserta la ruta virtual JSON-serializada y dispara los eventos `input` y `change`. Esto activa el propio `DirectoryBrowser` upstream para listar y validar la ruta; el usuario confirma con el botón normal de Jellyfin.
6. La ruta virtual `/kiwafish-saf/<rootId>/...` pasa por los hooks del filesystem upstream. Las rutas locales siguen usando el comportamiento normal.
7. Si no está abierto el selector de Jellyfin, KiwaFish deja la ruta en el portapapeles y muestra instrucciones; no afirma que se haya añadido a la biblioteca.

KiwaSync publica mediante su `DocumentsProvider` únicamente servidores HTTP/WebDAV activos. Sus document IDs son estables y sin credenciales; los archivos se abren con `StorageManager.openProxyFileDescriptor` y lecturas HTTP Range. Si el servidor se detiene, la referencia SAF permanece registrada en KiwaFish pero queda inaccesible temporalmente; al reactivarlo, la misma raíz vuelve a resolverse.

## Requisito de compatibilidad con el pipeline Jellyfin

No basta con devolver un URI `content://` al campo de ruta. Jellyfin 12.4 utiliza `IFileSystem` para operaciones de filesystem y enumeración, pero la interfaz no proporciona por sí sola una abstracción general de lectura de streams. Parte del pipeline multimedia y los procesos FFmpeg/FFprobe necesitan acceder al contenido como un archivo/ruta legible y realizar lecturas aleatorias.

Por tanto, la implementación debe resolver y probar como mínimo:
- Identidad estable de raíz/documento y mapeo URI ↔ ruta virtual.
- Enumeración recursiva, metadatos, tamaño, timestamps y MIME/extension.
- Apertura concurrente, lectura por offset, seek, EOF, cancelación y liberación.
- FFprobe, FFmpeg, Direct Play, remux, transcodificación y subtítulos.
- Caché acotada y temporal; no descargar bibliotecas enteras.
- Diferenciar proveedor detenido, permiso revocado, archivo borrado y carpeta vacía.
- Persistencia del permiso y recuperación tras reinicio de KiwaFish/Android.

### Implementación actual y límites

1. **DocumentsProvider en KiwaSync:** implementado en `KiwaDocumentsProvider`, publica solo servidores HTTP/WebDAV activos y usa document IDs estables sin credenciales.
2. **ProxyFileDescriptor:** KiwaSync expone los archivos con `StorageManager.openProxyFileDescriptor` y callbacks remotos de lectura/seek. KiwaFish abre el URI de documento mediante `ContentResolver.OpenFileDescriptor`.
3. **Filesystem Jellyfin:** KiwaFish decora el `IFileSystem` upstream, resuelve `/kiwafish-saf/<rootId>/...`, enumera directorios y mantiene cachés breves de listado y disponibilidad. Los parches upstream conectan la validación de bibliotecas, el pipeline de streams y FFmpeg/FFprobe.
4. **Puente HTTP local:** loopback IPv4, token aleatorio por proceso, GET/HEAD y Range de un solo segmento. Limita Range a streams con tamaño y seek verificables; recorta el final del rango al tamaño real. Si el descriptor no permite seek, ignora Range y entrega la representación completa secuencialmente.
5. **Tamaños desconocidos:** Jellyfin recibe el indicador `LengthIsKnown`; no persiste un tamaño desconocido como cero.
6. **Diagnósticos:** los listados no registran cada archivo ni repiten cache hits; solo se registra el resumen de operaciones lentas/grandes y una muestra máxima de 12 entradas.
7. **Materialización temporal:** no se usa como ruta normal; el diseño no descarga bibliotecas ni películas completas.

La implementación está conectada en código, pero aún no hay una validación de extremo a extremo posterior a estos cambios en un dispositivo. No declarar escaneo, Direct Play, seek ni transcodificación como confirmados hasta ejecutar esa prueba.

Para evitar borrar una biblioteca cuando KiwaSync se desconecta, `SafAvailabilityException` deriva de `IOException`. En el SHA upstream fijado, `Folder.RefreshChildren` termina la enumeración antes de modificar los hijos y aborta la reconciliación al recibir `IOException`. El preflight ahora comprueba ese contrato directamente en `MediaBrowser.Controller/Entities/Folder.cs`.

## Integración con Jellyfin Web

La acción Android aparece en la barra nativa del WebView local de KiwaFish como segunda opción, sin sustituir el selector normal de Jellyfin. El WebView se limita al origen `http://127.0.0.1:8096`; la página no recibe un `addJavascriptInterface` ni una dependencia Android. No se modifica la Web upstream servida a clientes remotos.

La integración actual no expone un `addJavascriptInterface` a la página ni a iframes. La acción SAF vive en la barra nativa del WebView. Al volver del selector Android, KiwaFish usa un script pequeño y con valores JSON-serializados que apunta únicamente a `.directoryPicker #txtDirectoryPickerPath` de Jellyfin Web 12.4; comprueba que el campo esté visible y no sea de solo lectura, establece el valor con el setter nativo y dispara `input`/`change` para que Jellyfin ejecute su listado y validación normales. Si el diálogo no está abierto, la ruta se copia al portapapeles y no se afirma que se haya añadido.

La siguiente prueba vertical tras una compilación manual debe verificar: abrir el selector de Jellyfin, invocar SAF, seleccionar una raíz KiwaSync, comprobar que el DirectoryBrowser lista sus carpetas, confirmar el diálogo, crear la biblioteca y ejecutar el escaneo. Después probar el mismo flujo con KiwaSync detenido/reactivado, y reproducir con FFprobe, Direct Play, seek y transcodificación.

## Criterios de aceptación

- La selección normal de rutas de Jellyfin sigue funcionando en Android, laptop y clientes remotos.
- En KiwaFish local aparece una segunda acción para el selector SAF.
- El permiso sobrevive al cierre y reinicio de la app.
- KiwaSync detenido no provoca pérdida de la biblioteca ni falsos escaneos vacíos.
- Al reactivar KiwaSync, la misma ruta estable vuelve a estar disponible.
- Jellyfin puede escanear y reproducir un archivo remoto sin descargarlo completo.
- FFprobe y FFmpeg pueden leer por rangos/offset y buscar dentro del archivo.
