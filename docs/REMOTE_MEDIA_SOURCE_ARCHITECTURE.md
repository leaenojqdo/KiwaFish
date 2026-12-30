# ADR: abandonar el filesystem virtual y adoptar fuentes multimedia remotas de primera clase

- Estado: aceptada como dirección arquitectónica; implementación pendiente.
- Fecha: 2026-12-30.
- Alcance: Jellyfin Server integrado en KiwaFish y fuentes HTTP/WebDAV gestionadas por KiwaSync.

## Decisión

KiwaFish dejará de presentar los servidores KiwaSync como directorios locales mediante rutas sintéticas y un decorador de `IFileSystem`.

No se añadirán nuevas funciones a `RemoteAwareFileSystem`, `ExternalStorageHooks` ni al selector que inyecta `/kiwafish-remote/<serverId>/...` en las ubicaciones físicas de Jellyfin. Esa integración queda congelada como implementación heredada hasta que exista un reemplazo funcional.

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

No se usará `BaseItem.Path` como un falso path Android. Si alguna API upstream exige una cadena locator, será un identificador opaco con esquema propio y solo podrá ser consumido por el resolver del proveedor, nunca por `System.IO`, `Directory.Exists` ni `PhysicalFileResult`.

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

## Fases y criterios de salida

### Fase A — Contrato y mapa de dependencias
- Enumerar todas las lecturas de `BaseItem.Path`, `System.IO`, `PhysicalFileResult`, `FileStream`, FFprobe, sidecars y subtítulos en el ciclo de biblioteca/reproducción.
- Clasificar cada uso: filesystem local, lectura de contenido, identidad o presentación.
- Definir el contrato remoto y el modelo persistente antes de tocar el escáner.

### Fase B — Integración vertical mínima
Una fuente de prueba debe poder:
- aparecer como origen seleccionable sin entrar en el selector de carpetas físicas;
- enumerar un único directorio remoto;
- identificar una película;
- obtener duración, streams y códecs mediante FFprobe;
- guardar el elemento en la base de datos con identidad estable;
- sobrevivir a renombrar el servidor y reiniciar KiwaSync.

### Fase C — Biblioteca real
- Escaneo recursivo, paginación, sidecars y errores parciales.
- Reconciliación segura y escaneo incremental.
- Proveedores de metadatos e imágenes upstream.
- Pruebas con WebDAV y HTTP.

### Fase D — Reproducción
- Direct Play con rangos, seek y cancelación.
- Subtítulos externos.
- Transcodificación optativa por FFmpeg.
- Sin exponer credenciales en URLs, logs o argumentos.

### Fase E — Retirada de la arquitectura anterior
Solo después de que B, C y D pasen pruebas:
- eliminar `RemoteAwareFileSystem`;
- eliminar `ExternalStorageHooks` y sus parches;
- eliminar las rutas `/kiwafish-remote` y el selector de ubicaciones físicas;
- eliminar las pruebas que solo certifican la emulación;
- conservar solo el puente de lectura si sigue siendo útil para el proveedor de medios.

## No objetivos

- No montar FUSE ni usar root.
- No copiar películas completas al almacenamiento local como requisito de escaneo o reproducción.
- No sustituir los proveedores de metadatos de Jellyfin.
- No hacer que KiwaSync dependa de KiwaFish.
- No lanzar GitHub Actions automáticamente ni generar APKs para validar hipótesis sin pruebas previas.

## Criterio principal

La arquitectura no se considera terminada porque compile o porque un endpoint HTTP responda. Se considera terminada cuando Jellyfin persiste películas remotas como elementos de primera clase, obtiene metadatos e imágenes y las reproduce con Direct Play/seek sin tratar la fuente como una carpeta física.
