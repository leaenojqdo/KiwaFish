> **Estado de implementación:** la rama de trabajo ya tiene un host experimental .NET 10 Android/Mono que invoca el arranque upstream real de Jellyfin 12.4. No usar runtime Linux/Bionic, proot ni endpoints simulados. La integración aún no ha producido un APK funcional; ver [estado actual](INTEGRATED_HOST_BUILD_STATUS.md). La UI C# actual es una carcasa temporal, no reemplaza la UI Kotlin definitiva.

# AI Studio — KiwaFish: corregir arquitectura y planificar el port Android nativo

Estás trabajando en \`leaenojqdo/KiwaFish\`. Lee primero \`README.md\`, \`docs/INITIAL_RESEARCH.md\` y \`docs/ANDROID_FEASIBILITY.md\`.

## Corrección obligatoria de arquitectura

La propuesta anterior de CoreCLR \`linux-bionic-arm64\` NO es la arquitectura de KiwaFish. Queda descartada. No sigas desarrollándola ni intentes demostrarla con más POC.

**Prohibido como solución del proyecto:**
- CoreCLR \`linux-bionic-arm64\` para ejecutar Jellyfin como servidor Linux;
- proot, rootfs Debian/Ubuntu, contenedores o distribución Linux dentro de la app;
- cualquier entorno POSIX/Linux encapsulado o virtualizado;
- usar Fishbowl como arquitectura base;
- copiar binarios Linux glibc y asumir que funcionan en Android.

Fishbowl puede ser una referencia comparativa para entender el problema, pero su enfoque no debe adoptarse.

## Qué estamos construyendo realmente

KiwaFish será una aplicación Android nativa que incluirá su propio **motor Jellyfin adaptado a Android**. Cada APK generado deberá incorporar la versión correspondiente del motor, sus recursos web y las dependencias nativas necesarias. No se dependerá de un servidor externo ni de que el usuario instale otro entorno.

Sí, habrá que reescribir/adaptar componentes del servidor: hosting, integración con Android, ciclo de vida, almacenamiento y cualquier API de sistema incompatible. Eso NO significa crear un servidor alternativo ni eliminar funciones. Partimos del código fuente upstream de Jellyfin y conservamos su lógica, API, modelos, bibliotecas, usuarios, metadatos, plugins, playback y capacidades multimedia siempre que sea posible. Cuando una capa no sea portable, se reemplaza por una implementación Android que mantenga los contratos y el comportamiento de Jellyfin.

**No simplifiques el producto quitando funciones para conseguir una demo.** Identifica incompatibilidades, explica el coste de adaptación y propone soluciones Android nativas.

## FFmpeg y política de reproducción

FFmpeg puede integrarse como dependencia Android nativa, idealmente ARM64 compilada con Android NDK o un paquete Android mantenido y verificable. Investiga origen, versión, codecs, filtros, protocolos, tamaño, ABI, alineación ELF y licencia antes de elegir.

La política de producto es:
- Direct Play es la opción normal y prioritaria.
- La transcodificación se conserva como capacidad del servidor, pero estará desactivada por defecto en Android.
- El usuario podrá habilitarla voluntariamente para casos específicos, por ejemplo enviar a un televisor un vídeo con un códec/audio/subtítulo incompatible.
- Debe ser posible limitar concurrencia, calidad, duración y temporales; advertir del consumo intensivo.
- No elimines transcodificación del motor ni la conviertas en requisito para reproducir.
- Investiga MediaCodec Android como posible aceleración, sin asumir que sustituye toda la funcionalidad FFmpeg.

El teléfono no debe recodificar vídeos por defecto: Direct Play evita gasto innecesario de CPU, RAM, batería y almacenamiento.

## Misión inmediata: auditoría técnica, no Actions

No generes APK todavía. No lances GitHub Actions. No descargues toolchains grandes. No hagas commits especulativos ni ejecuciones redundantes.

Realiza una auditoría del Jellyfin upstream estable y divide los componentes por categoría:

1. Reutilizable sin cambios en Android.
2. Reutilizable con adaptadores Android.
3. Requiere modificación/port del código.
4. Requiere sustitución por biblioteca o API Android nativa.
5. No resuelto, con bloqueo y alternativas.

Incluye referencias a archivos/clases concretos y versiones exactas. No inventes compatibilidad.

## Bloqueo principal: runtime y servidor HTTP

La investigación previa encontró que el workload .NET Android estándar no resolvía directamente el runtime pack de ASP.NET Core (\`NETSDK1082\`). No ocultes este resultado y no lo “soluciones” cambiando al runtime Linux/Bionic.

Investiga:
- qué runtime .NET se puede integrar realmente en una app Android nativa;
- qué partes de Jellyfin dependen de ASP.NET Core/Kestrel;
- si ASP.NET Core/Kestrel puede funcionar en Android con un modelo soportado;
- si es necesario adaptar el hosting HTTP;
- coste de conservar routing, middleware, DI, autenticación, WebSockets, rangos HTTP, streaming progresivo, cancelación, conexiones largas, serialización y manejo de errores;
- qué APIs y paquetes .NET usan APIs de sistema no disponibles en Android.

Si hay que reemplazar Kestrel, diseña una capa HTTP Android nativa que preserve las rutas, contratos y comportamiento Jellyfin. No escribas endpoints alternativos ni reimplementes las APIs de Jellyfin. Antes de recomendar una solución, presenta una matriz de compatibilidad y un POC Android pequeño.

## Otros subsistemas

- **Almacenamiento:** SAF entrega URI \`content://\`, no rutas POSIX. Diseña acceso persistente, lectura, seek y streaming sin copiar toda la biblioteca. Identifica APIs Jellyfin que exigen rutas reales.
- **SQLite/EF Core:** validar provider Android, migraciones, WAL y apagado seguro.
- **SkiaSharp/HarfBuzz:** verificar paquetes Android ARM64 y compatibilidad exacta con la versión upstream.
- **Plugins:** preservar sistema de plugins donde sea viable; inventariar dependencias incompatibles y no deshabilitarlo por comodidad.
- **Jellyfin Web:** incluir versión compatible upstream dentro del APK y servirla desde el motor.
- **Lifecycle:** Foreground Service, notificación, recuperación, shutdown limpio, permisos y límites de Android.
- **Seguridad:** loopback por defecto; acceso LAN solo opt-in, autenticado y claramente explicado.
- **Compatibilidad:** aspirar a una mayoría amplia de Android. Determinar minSdk mediante matriz real, no elegirlo por intuición. Considerar nativos y alineación de 16 KB en dispositivos que lo requieren.

## CI y empaquetado futuro

El objetivo de la pipeline de release es generar, en una versión coherente:
1. motor Jellyfin Android adaptado;
2. dependencias nativas Android ARM64;
3. Jellyfin Web compatible;
4. app Kotlin;
5. APK que contiene todo lo anterior.

No hay que construir ahora ese pipeline. Primero resolver arquitectura y demostrar pruebas pequeñas en dispositivo. Evitar múltiples Actions: preparar una sola ejecución agrupada cuando exista una prueba reproducible que realmente lo justifique.

## Entregables de esta tarea

1. Corregir cualquier documento que aún recomiende CoreCLR Bionic, proot o Fishbowl como solución.
2. Inventario upstream por módulos con referencias de código.
3. Matriz de reutilización/adaptación/reimplementación Android.
4. Análisis específico del hosting HTTP y alternativas Android nativas.
5. Propuesta de arquitectura que conserve la paridad funcional de Jellyfin.
6. Plan de hitos y pruebas pequeñas, sin compilar APK ni lanzar Actions.
7. Informe de incertidumbres y bloqueos: no declarar GO sin evidencia ejecutada.

No cambies esta misión por una demo que simplemente arranque Jellyfin dentro de un runtime Linux. El objetivo es un motor Jellyfin verdaderamente adaptado a Android, integrado en el APK y sin pérdida funcional arbitraria.