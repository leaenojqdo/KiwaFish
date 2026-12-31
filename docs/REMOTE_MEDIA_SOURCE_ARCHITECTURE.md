# ADR: abandonar el filesystem virtual y adoptar fuentes multimedia remotas de primera clase

- Estado: implementación de código publicada en `main`; preflight y pruebas de contrato ampliados. Todavía sin compilación nueva ni validación extremo a extremo en dispositivo.
- Fecha: 2026-12-30.
- Alcance: Jellyfin Server integrado en KiwaFish y fuentes HTTP/WebDAV gestionadas por KiwaSync.

## Decisión

KiwaFish dejará de presentar los servidores KiwaSync como directorios locales mediante rutas sintéticas y un decorador de `IFileSystem`.

Se elimina `RemoteAwareFileSystem`, la ruta `/kiwafish-remote/<serverId>/...` y el decorador de `IFileSystem`. `ExternalStorageHooks` se conserva reducido a dos límites de contenido: abrir un stream remoto y resolver la identidad opaca a una URL loopback para FFmpeg/FFprobe. El selector escribe una identidad de catálogo, no una carpeta ficticia.

La solución objetivo es una **fuente multimedia remota de primera clase**. Jellyfin debe saber que un elemento procede de un proveedor remoto y solicitarle explícitamente enumeración, metadatos, lectura y reproducción. No debe inferir que el elemento es un archivo del almacenamiento Android.

## Motivo

El diseño anterior cruza varias abstracciones incompatibles:

1. El selector de bibliotecas guarda ubicaciones que Jellyfin interpreta como directorios.
2. `IFileSystem` solo adapta una parte de las operaciones de almacenamiento.
3. Los resolvers, analizadores, lectores de sidecars, FFprobe, subtítulos, reproducción y transcodificación pueden volver a tratar `BaseItem.Path` como una ruta física.
4. El parcheo de cada nueva versión de Jellyfin debe interceptar más usos de rutas y flujos; una compilación correcta no demuestra que el recorrido de escaneo esté integrado.
5. La persistencia de una ruta sintética mezcla identidad de servidor, estructura remota y representación de almacenamiento.

El ID persistente de KiwaSync ya es independiente del nombre visible del servidor. El nombre cambiante no es el defecto principal de identidad: el defecto es modelar una fuente como una ruta física.

## Modelo objetivo

### Identidad y configuración

- Cada fuente tiene un `SourceId` persistente e independiente de su nombre, URL, puerto, protocolo y credenciales.
- KiwaSync sigue siendo la autoridad para configuración, estado, autenticación y operaciones HTTP/WebDAV.
- KiwaFish almacena una referencia a `SourceId` y opciones de biblioteca; no guarda credenciales ni construye una ruta física.
- Cada elemento remoto se identifica por la pareja `SourceId + RelativeItemKey`. Los renombres del servidor no alteran esa identidad.
- Los cambios de endpoint, puerto o credenciales no cambian la identidad del elemento.

### Contrato de fuente

Introducir en la capa de integración de Jellyfin un contrato explícito, versionado y testeable, conceptualmente equivalente a:

- `IRemoteMediaSourceProvider`: descubre y resuelve fuentes.
- `IRemoteMediaSource`: obtiene estado, enumera hijos, consulta atributos y abre contenido.
- `RemoteItemDescriptor`: identidad estable, nombre visible, tipo, tamaño conocido/desconocido, fecha, MIME y relaciones/sidecars.
- `RemoteReadHandle`: stream seekable o lector por rangos, cancelable y con longitud opcional.
- `RemotePlaybackDescriptor`: lectura para Direct Play o entrada de FFmpeg/FFprobe con credenciales protegidas.

Estos nombres describen el contrato deseado; no se presentan como interfaces existentes en Jellyfin.

### Integración con el ciclo de biblioteca

La fuente remota debe participar explícitamente en las etapas de:

1. Enumeración remota paginada.
2. Identificación usando los parsers y reglas de nombres de Jellyfin.
3. Lectura de NFO, tags, subtítulos y otros sidecars a través del proveedor.
4. FFprobe y análisis de streams mediante un lector remoto, no mediante `FileStream(path)`.
5. Enriquecimiento con los proveedores de metadatos ya existentes de Jellyfin.
6. Persistencia como elementos con identidad de fuente, no como archivos locales.
7. Reconciliación segura: una caída o listado incompleto del proveedor nunca equivale a una biblioteca vacía ni borra elementos.
8. Reproducción Direct Play con HTTP Range y transcodificación optativa usando el mismo proveedor de lectura.

La implementación debe reutilizar los identificadores, parsers, proveedores de metadatos, base de datos, DTOs y controladores de Jellyfin siempre que sea posible. No se escribirá un segundo servidor de metadatos ni un escáner de películas paralelo.

## Modelo de persistencia requerido

El diseño debe separar explícitamente:

- ubicación física local (comportamiento upstream sin cambios);
- origen remoto (`SourceId`);
- clave relativa del elemento dentro del origen (`RelativeItemKey`);
- estado de disponibilidad del origen;
- información de reproducción/lectura resuelta en tiempo de uso.

No se usará `BaseItem.Path` como un falso path Android. Cuando Jellyfin necesita su campo `Path`, se almacena el locator opaco `kiwafish://remote/...`; solo los hooks del proveedor pueden interpretarlo. Nunca se debe pasar a `System.IO`, `Directory.Exists`, resolución de symlinks ni `PhysicalFileResult`.

## KiwaSync

KiwaSync conserva su DocumentsProvider SAF para el resto de Android. KiwaFish seguirá utilizando IPC privado autenticado por UID/paquete para consultar el catálogo y solicitar operaciones remotas. La implementación del backend HTTP/WebDAV de KiwaSync puede reutilizarse; el contrato IPC deberá evolucionar de operaciones centradas en documentos/rutas a operaciones explícitas de fuente/elemento cuando sea necesario.

No se eliminará SAF de KiwaSync. La decisión es retirar SAF y la emulación de filesystem del camino de biblioteca de KiwaFish.

## Estrategia respecto a Jellyfin upstream

- Mantener una revisión upstream fijada por SHA.
- Añadir una capa de integración propia mediante parches pequeños, ordenados, con preflight y pruebas de contrato.
- Cada actualización upstream ejecutará un script que verifica SHA, aplica parches, compila los proyectos afectados y ejecuta pruebas específicas de las interfaces tocadas.
- El script fallará ante conflictos o cambios semánticos; nunca debe forzar una aplicación de parches ni asumir que un contexto coincidente significa compatibilidad.
- Mantener un informe de compatibilidad por SHA: interfaces, archivos tocados, pruebas y riesgos.
- No adoptar automáticamente ramas o PRs upstream sin merge.

## Investigación upstream relevante

- Jellyfin PR #18982 propone un escáner nuevo por etapas (File Scan, identificación, agregación, enriquecimiento, persistencia y postprocesamiento) con puntos de extensión para plugins. Al 2026-12-30 permanece abierto y no debe tratarse como parte de la revisión fijada en KiwaFish.
- La propuesta jellyfin-meta #118 describe elementos externos de primera clase y reconoce que hace falta soporte en el core para persistir y reproducir elementos sin archivo local. Es una propuesta, no una API disponible.

El escáner nuevo podría ofrecer el punto de extensión adecuado si se integra en upstream; aun así, debe comprobarse que su contrato admite elementos con contenido remoto sin exigir una ruta local. Si no lo hace, KiwaFish implementará los puntos de extensión equivalentes en su revisión fijada.

## Estado de implementación (2026-12-30)

Ya están publicados en `main` estos componentes:

- `RemoteMediaIdentity`: identidad canónica `kiwafish://remote/<serverId>/<base64url-relative-key>`; el ID del servidor no depende del nombre visible, URL ni credenciales. Las ubicaciones guardadas con `/kiwafish-remote/<serverId>/...` y `/kiwafish-saf/<rootId>/...` se convierten automáticamente al locator nuevo cuando existe el registro antiguo; los elementos anteriores se purgan cuando la fuente vuelve a estar disponible. El registro SAF se lee solo para recuperar el documentId y nunca se usa para acceder al contenido.
- `RemoteServerCatalog : IRemoteMediaCatalog`: IPC de KiwaSync para descubrir fuentes, paginar hijos, consultar atributos y abrir streams Range. Los fallos del proveedor se propagan como I/O y no como directorios vacíos.
- `RemoteMediaLibraryAdapter`: crea elementos Jellyfin `Movie`, `Audio` y `Folder` con IDs deterministas. La raíz `CollectionFolder` lee los roots remotos desde `LibraryOptions.PathInfos`; los elementos se guardan como hijos reales de la colección.
- Parches Jellyfin para `Folder`, `CollectionFolder`, `MediaSourceManager`, `MetadataService`, `EnvironmentController`, `LibraryManager`, `ProbeProvider`, `VideoImageProvider`, `AudioImageProvider` y `EmbeddedImageProvider`. El primer escaneo puede analizar medios remotos con FFprobe y generar capturas de vídeo y arte incrustado de audio; los proveedores de metadatos e imágenes de internet de Jellyfin siguen usando el nombre/lookup info del elemento. La reproducción directa abre el stream remoto Range.
- `RemoteMediaStreamHooks` y `RemoteHttpBridge`: reemplazan el decorador del filesystem por apertura/resolución de streams a partir de identidades opacas; el puente FFmpeg ya no reconstruye rutas `/kiwafish-remote`. La antigua clase `RemoteAwareFileSystem` y los parches antiguos `0010`/ `0012` fueron retirados.
- `RemotePlaybackSettings`: Direct Play/Direct Stream quedan disponibles por defecto; la transcodificación remota requiere activación explícita.
- El selector de carpetas Jellyfin también consulta el catálogo remoto para listar subcarpetas y calcular el padre sin pasar por `IFileSystem`.
- `tests/RemoteMediaIdentity.ContractTests.csproj`: añade pruebas ejecutables de round-trip Unicode, migración de locators antiguos y rechazo de traversal. El workflow ejecuta estas pruebas antes de instalar Android SDK/NDK.
- `scripts/adapt-jellyfin-patches-by-sha.sh`: prepara una adaptación de la serie de parches a otro SHA con un merge Git de tres vías y comprobaciones semánticas; no cambia el lock activo ni promueve un candidato sin una compilación posterior.

**Restricción explícita de la primera integración:** una biblioteca Jellyfin debe contener roots locales o roots remotos, no ambos mezclados. Se pueden configurar varios roots remotos en una misma biblioteca. Se rechaza una mezcla porque el flujo estándar de `CollectionFolder` no puede enumerar simultáneamente ambos tipos sin un adaptador adicional.

**Pendiente de validar:** aplicar los parches al checkout exacto de Jellyfin 12.4, ejecutar las pruebas ejecutables de identidad, compilar el host Android, instalarlo y comprobar en el Moto E32 el alta de una biblioteca remota, escaneo recursivo, metadatos/imágenes, persistencia tras reinicio, seek Range, Direct Play y transcodificación. Los contratos estáticos y las pruebas de identidad no sustituyen esas pruebas funcionales. No se ha lanzado GitHub Actions.

## Fases y criterios de salida

### Fase A — Contrato y mapa de dependencias
- [x] Identificar el flujo de escaneo `Folder`/`CollectionFolder` y la resolución de fuentes en `MediaSourceManager`.
- [x] Separar identidad remota de filesystem local y definir el contrato `IRemoteMediaCatalog`.
- [x] Localizar y conectar los puntos de entrada de streams, FFprobe y capturas de vídeo.
- [x] Incorporar lectura de NFO remotos con el parser upstream de Jellyfin y caché privada limitada a 4 MiB.
- [ ] Usos restantes de `BaseItem.Path` que requieran proveedores remotos específicos.

### Fase B — Integración vertical mínima
- [x] Selector KiwaSync integrado en el campo de ubicación; guarda el locator opaco.
- [x] Enumeración desde `CollectionFolder`, sin `IFileSystem` remoto.
- [x] Creación de elementos `Movie`/`Audio`/`Folder` con IDs deterministas y tamaño/fecha de catálogo.
- [x] Contratos de FFprobe y reproducción conectados al stream remoto.
- [ ] Confirmar persistencia real, escaneo y reproducción en una compilación instalada.

### Fase C — Biblioteca real
- [x] Escaneo recursivo y paginación IPC.
- [x] Errores de proveedor conservan elementos cacheados en lugar de simular directorios vacíos.
- [x] FFprobe durante el primer refresco y soporte de capturas remotas.
- [x] Los proveedores de metadatos e imágenes de internet de Jellyfin permanecen disponibles.
- [x] NFO remotos: sidecar por nombre de archivo y `movie.nfo` solo cuando hay una película en la carpeta; caché privada de XML limitada a 4 MiB.
- [x] Identificación de películas remotas: limpiar nombre/año con `LibraryManager.ParseName` y recuperar IDs TMDb/TVDb del nombre de película/carpeta con fallback al archivo e IMDb de la ruta relativa, siguiendo el alcance de `MovieResolver`.
- [x] Imágenes sidecar remotas: `LocalImageProvider` recibe imágenes remotas en caché privada, respeta el nombre real del archivo y distingue carpetas con una película de carpetas mixtas. Límite de 20 MiB por imagen; la caché conserva el nombre original en un directorio aislado por identidad para que Jellyfin pueda reconocer `poster.jpg`, `folder.jpg` y los nombres prefijados.
- [x] Subtítulos externos remotos con los sufijos e idiomas que reconoce Jellyfin; el resolver conserva el locator remoto al pasar al parser de streams. VobSub `.idx/.sub` se empareja por nombre exacto dentro del mismo directorio.
- [x] `MediaEncoder` resuelve los locators remotos a URLs HTTP Range de loopback antes de invocar FFprobe/FFmpeg; cubre análisis, subtítulos externos y extracción de imágenes embebidas/generadas.
- [ ] Reconciliación incremental por fecha/tamaño.
- [x] Catálogo remoto con caché de directorios de 3 segundos (compartida entre enumeración, NFO e imágenes) y límite de 512 directorios; el puente Range valida unidad, offsets y longitud anunciada.
- [x] Reconciliación segura: una caída IPC/servidor conserva los hijos ya guardados; una carpeta eliminada o reemplazada por un archivo se retira sin borrar el resto de la biblioteca.
- [ ] Pruebas reales con WebDAV y HTTP.

### Fase D — Reproducción
- [x] Direct Play/Direct Stream con puente loopback Range y autenticación efímera.
- [x] Transcodificación optativa por FFmpeg, desactivada por defecto.
- [x] Redacción del token del puente en logs/argumentos.
- [ ] Validar seek, cancelación y subtítulos en el dispositivo.

### Fase E — Retirada de la arquitectura anterior
La retirada del filesystem virtual ya se aplicó en el código y la secuencia activa de parches:
- eliminar `RemoteAwareFileSystem` y el decorador de `IFileSystem` (retirados);
- eliminar las rutas `/kiwafish-remote` y los hooks de existencia/enumeración de directorios virtuales (retirados);
- conservar solo los dos hooks de stream de `ExternalStorageHooks` para `FileStreamResponseHelpers` y `EncodingUtils`;
- mantener las pruebas de contrato del proveedor y añadir pruebas de dispositivo antes de declarar terminada la integración.

## No objetivos

- No montar FUSE ni usar root.
- No copiar películas completas al almacenamiento local como requisito de escaneo o reproducción.
- No sustituir los proveedores de metadatos de Jellyfin.
- No hacer que KiwaSync dependa de KiwaFish.
- No lanzar GitHub Actions automáticamente ni generar APKs para validar hipótesis sin pruebas previas.

## Criterio principal

La arquitectura no se considera terminada porque compile o porque un endpoint HTTP responda. Se considera terminada cuando Jellyfin persiste películas remotas como elementos de primera clase, obtiene metadatos e imágenes y las reproduce con Direct Play/seek sin tratar la fuente como una carpeta física.
