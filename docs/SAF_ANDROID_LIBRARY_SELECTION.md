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

### Opciones técnicas a evaluar

1. **DocumentsProvider en KiwaSync:** publica como raíces SAF solo los servidores activos. Los document IDs deben ser estables y no contener credenciales.
2. **ProxyFileDescriptor:** puede exponer archivos remotos mediante callbacks de lectura posicional desde Android API 26. Debe probarse su interoperabilidad con el runtime .NET y procesos nativos; no asumir que un descriptor abierto por la app se hereda automáticamente por FFmpeg.
3. **Puente HTTP local con Range:** KiwaFish puede servir un recurso virtual con soporte de rangos, conectado al rclone serve HTTP/WebDAV de KiwaSync. Debe integrarse en los contratos de Jellyfin y FFmpeg; un endpoint HTTP aislado no convierte por sí mismo una carpeta en biblioteca.
4. **Materialización temporal:** solo como último recurso acotado, nunca descargar por defecto una biblioteca o película completa.

No elegir una opción hasta demostrar lectura aleatoria y reproducción real en el dispositivo.

## Integración con Jellyfin Web

La acción Android debe aparecer junto al selector normal de carpetas como segunda opción, no sustituirlo. Se debe añadir solo al cliente local de KiwaFish, mediante un WebView/bridge nativo con origen restringido a `http://127.0.0.1:8096`. No se debe inyectar una dependencia Android en la Web upstream servida a clientes remotos.

El puente debe:
- validar origen y solicitudes;
- exponer solo la acción de selección y un resultado opaco;
- no aceptar JavaScript arbitrario ni credenciales;
- devolver el resultado al formulario Jellyfin sin cambiar su flujo normal;
- estar ausente en navegadores externos y sesiones desde laptop.

Antes de modificar Jellyfin Web upstream, implementar una prueba vertical: abrir Jellyfin Web en KiwaFish, invocar SAF, seleccionar una carpeta local, persistir permiso, listar contenido y leer un archivo por offset. Para KiwaSync se debe probar después el mismo flujo con WebDAV y HTTP activos/detenidos.

## Criterios de aceptación

- La selección normal de rutas de Jellyfin sigue funcionando en Android, laptop y clientes remotos.
- En KiwaFish local aparece una segunda acción para el selector SAF.
- El permiso sobrevive al cierre y reinicio de la app.
- KiwaSync detenido no provoca pérdida de la biblioteca ni falsos escaneos vacíos.
- Al reactivar KiwaSync, la misma ruta estable vuelve a estar disponible.
- Jellyfin puede escanear y reproducir un archivo remoto sin descargarlo completo.
- FFprobe y FFmpeg pueden leer por rangos/offset y buscar dentro del archivo.
