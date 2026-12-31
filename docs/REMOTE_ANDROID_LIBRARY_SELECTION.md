# Selección de fuentes multimedia remotas

KiwaFish utiliza el catálogo privado de KiwaSync para añadir servidores HTTP/WebDAV a bibliotecas Jellyfin. La fuente no se monta mediante SAF ni se representa como una carpeta local.

## Añadir una biblioteca

1. Inicia en KiwaSync el servidor HTTP o WebDAV que contiene tus películas.
2. En KiwaFish, inicia Jellyfin y abre la interfaz web local.
3. Crea una biblioteca Jellyfin y pulsa **+ Remoto** en el selector de ubicaciones.
4. Elige el servidor activo de KiwaSync. KiwaFish inserta en el campo de Jellyfin una identidad opaca con formato `kiwafish://remote/...`; el selector puede navegar por sus carpetas y elegir la raíz o una subcarpeta.
5. Guarda la biblioteca y ejecuta el escaneo.

La identidad usa el ID persistente del servidor y una clave relativa codificada; no depende del nombre visible, la URL, el puerto ni las credenciales.

## Comportamiento

- KiwaSync debe permanecer instalado y el servidor seleccionado debe estar activo para enumerar y reproducir.
- Una biblioteca puede tener varios roots remotos, pero no se mezclan roots locales y remotos en la misma biblioteca.
- Las caídas del servidor se propagan como errores de I/O; no deben interpretarse como una carpeta vacía ni borrar los elementos que ya estaban guardados.
- Direct Play y Direct Stream están habilitados por defecto. La transcodificación remota con FFmpeg está desactivada hasta activar **Permitir transcodificación remota** en la pantalla principal de KiwaFish.
- KiwaFish no solicita permisos SAF ni abre documentos Android. Solo lee el antiguo registro `saf-roots.json` para migrar bibliotecas creadas con el diseño anterior.

## Estado de validación

El código de enumeración, persistencia, FFprobe y transporte Range está publicado en `main`, pero todavía falta ejecutar una compilación Android y comprobar el recorrido completo en el teléfono. No se debe considerar validado hasta confirmar escaneo recursivo, metadatos e imágenes, persistencia tras reinicio, Direct Play y seek.
