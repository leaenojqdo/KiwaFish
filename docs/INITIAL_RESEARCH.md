> **Nota de vigencia:** documento de investigación histórica. La integración posterior ya fija Jellyfin Server/Web v12.4 y prueba una ruta de hosting real con .NET 10/Mono Android; el APK completo sigue sin compilarse. Ver [estado vigente](INTEGRATED_HOST_BUILD_STATUS.md).

# KiwaFish — Investigación técnica y definición del port Android

**Fecha:** 2026-12-26  
**Fase:** redefinición de arquitectura después de descartar el enfoque Linux/Bionic encapsulado.  
**Estado:** investigación; no existe todavía un motor Jellyfin Android funcional.

## 1. Objetivo real

Cada versión de KiwaFish debe producir un APK que contenga:

- La aplicación de administración Android nativa.
- Una versión del motor Jellyfin adaptada a Android y construida desde el código fuente.
- Las dependencias nativas Android ARM64 que correspondan.
- La versión compatible de Jellyfin Web, servida por el motor integrado.

El teléfono no debe necesitar root, una distribución Linux, proot, un contenedor ni un servidor externo.

No se busca reimplementar Jellyfin desde cero ni crear un clon. Se debe conservar el código y comportamiento upstream siempre que sea viable. Sin embargo, **sí se asume que habrá que reescribir o adaptar componentes del servidor**: las capas que dependen de hosting, procesos, sistema de archivos, APIs de sistema o servicios que no existan en Android no pueden simplemente copiarse sin cambios.

La meta es mantener la mayor paridad funcional posible: APIs, bibliotecas, metadatos, usuarios, autenticación, plugins compatibles, reproducción, subtítulos, clientes y capacidades multimedia. Las diferencias inevitables deben documentarse como limitaciones reales, no introducirse como recortes arbitrarios.

## 2. Corrección de la decisión anterior

La investigación anterior identificó que el SDK estándar de .NET para Android no publica el runtime pack de ASP.NET Core esperado y propuso ejecutar Jellyfin IL sobre CoreCLR \`linux-bionic-arm64\`, ensamblados IL de ASP.NET Core y bibliotecas Bionic.

Esa propuesta queda **descartada para KiwaFish**. Aunque un precedente externo pueda demostrar que un runtime Bionic puede funcionar en Android, eso no satisface la arquitectura solicitada: convertiría el motor en un servidor Linux/Bionic alojado dentro de la app, en vez de adaptar el servidor a Android.

También quedan descartados como arquitectura:
- proot y rootfs Debian/Ubuntu;
- contenedores o entornos Linux encapsulados;
- ejecutar un binario Linux de Jellyfin o FFmpeg como sustituto del port Android;
- adoptar Fishbowl como base arquitectónica.

El error NETSDK1082 sigue siendo un dato técnico relevante: demuestra que la ruta directa de hosting ASP.NET Core con el workload .NET Android estándar no está resuelta por el SDK. **No demuestra que el port Android completo sea imposible**, porque el objetivo ahora incluye adaptar/reimplementar la capa de hosting y las integraciones de plataforma. Pero tampoco permite afirmar que Kestrel o ASP.NET Core funcionen en Android.

## 3. Modelo de port: conservar el servidor, adaptar la plataforma

La investigación debe dividir Jellyfin en capas y clasificarlas:

1. **Lógica de servidor y dominio:** bibliotecas, modelos, metadatos, usuarios, permisos, autenticación, APIs, tareas, plugins y lógica de reproducción. Reutilizar upstream siempre que sea compatible.
2. **Hosting HTTP y middleware:** estudiar si ASP.NET Core puede alojarse sobre un runtime Android soportado. Si no, identificar el coste de adaptar el hosting y el pipeline HTTP a un servidor Android nativo, preservando rutas, filtros, autenticación, serialización y contratos.
3. **Sistema de archivos y almacenamiento:** sustituir supuestos POSIX por adaptadores Android cuando sea posible; diseñar acceso a archivos locales y SAF sin copiar toda la biblioteca del usuario.
4. **Ciclo de vida y procesos:** integrar el motor con un Foreground Service, notificaciones, apagado limpio, límites de memoria y restricciones de Android.
5. **Dependencias nativas:** integrar builds Android ARM64 verificadas para SQLite, SkiaSharp/HarfBuzz, FFmpeg y cualquier otra dependencia requerida.
6. **Web:** servir la versión de Jellyfin Web emparejada con la versión del motor; no sustituirla por una UI propia simplificada.

Cada módulo debe registrar: código upstream reutilizable, cambios Android necesarios, alternativas nativas, cobertura funcional, licencias y pruebas.

## 4. FFmpeg y política de transcodificación

FFmpeg es un componente reemplazable por una build Android nativa; no es una razón para ejecutar Linux dentro de Android.

Investigar:
- builds Android ARM64 de FFmpeg/FFprobe, preferentemente compiladas con Android NDK;
- compatibilidad de codecs, contenedores, protocolos, filtros y subtítulos que Jellyfin realmente utiliza;
- alineación ELF de 16 KB en bibliotecas nativas cuando corresponda;
- licencias y avisos de cada configuración;
- integración y descubrimiento desde el motor adaptado.

**La transcodificación no debe ser el camino normal de reproducción.**

- Direct Play debe ser la primera opción siempre que el cliente soporte el medio.
- La transcodificación debe seguir disponible para casos específicos de incompatibilidad (por ejemplo, enviar a un televisor un archivo que no pueda decodificar).
- Debe ser una capacidad voluntaria y configurable por el usuario, desactivada por defecto en el perfil Android.
- La app debe poder limitar o impedir trabajos pesados y comunicar claramente el consumo potencial.
- No eliminar la funcionalidad de Jellyfin ni degradar el soporte de formatos por el hecho de que los teléfonos tengan recursos limitados.

La disponibilidad de transcodificación por hardware se investigará por separado mediante APIs multimedia Android. No asumir que MediaCodec reemplaza automáticamente todos los encoders, filtros o pipelines de FFmpeg.

## 5. Hosting HTTP: principal bloqueo técnico

La auditoría previa detectó que \`Microsoft.AspNetCore.App.Runtime.android-arm64\` no estaba disponible en el modelo estándar investigado y que \`NETSDK1082\` impedía la publicación directa con ese runtime identifier.

La investigación nueva debe comparar, con evidencia y prototipos pequeños:

- Qué partes del código de Jellyfin dependen directamente de ASP.NET Core, Kestrel, middleware, DI, routing, autenticación, websockets y APIs de servidor.
- Qué runtime .NET puede ejecutarse como parte de una aplicación Android nativa y con soporte real del workload Android.
- Si se puede compilar/reutilizar la lógica de servidor en assemblies compatibles y alojar las rutas mediante una capa HTTP Android propia.
- Qué coste tendría adaptar middleware, WebSockets, streaming, rangos HTTP, cancelación, conexiones largas y autenticación.
- Qué dependencias del servidor usan APIs no disponibles en Android.

No declarar viable una arquitectura solo porque compile una biblioteca aislada. La prueba debe demostrar una app Android nativa que arranque el host, responda en loopback y pueda servir streaming/rangos/WebSockets según lo que Jellyfin requiera.

Si se propone reemplazar Kestrel, entregar una tabla de compatibilidad de las características HTTP y un plan de adaptación del pipeline. No reemplazar endpoints de Jellyfin por endpoints caseros.

## 6. Almacenamiento y Android

Jellyfin tradicionalmente trabaja con rutas de archivos. Android ofrece almacenamiento privado, MediaStore y Storage Access Framework (SAF); un URI \`content://\` no es una ruta POSIX.

Investigar un adaptador de almacenamiento que:
- permita al usuario seleccionar ubicaciones y persistir permisos SAF;
- evite copiar toda la biblioteca al almacenamiento interno;
- soporte lectura/seek/streaming de forma eficiente;
- resuelva cómo exponer archivos a componentes que actualmente exigen rutas;
- documente las limitaciones de proveedores cloud, unidades desconectadas y permisos revocados.

No asumir que \`MANAGE_EXTERNAL_STORAGE\` será la única solución ni que todos los proveedores SAF se comportan como un disco local.

## 7. Compatibilidad Android y recursos

El objetivo es soportar una mayoría amplia de versiones Android. No elegir un minSdk por intuición. Construir una matriz que cruce:
- APIs Android necesarias para el servicio, SAF, red y multimedia;
- disponibilidad por versión de Android;
- runtime .NET / Kotlin / NDK y bibliotecas nativas;
- restricciones de ejecución en segundo plano;
- ABI y tamaño de página ELF;
- memoria, almacenamiento temporal y capacidad térmica.

Android 15+ y dispositivos con páginas de 16 KB requieren atención a la alineación de nativos; esto no significa que el minSdk deba ser Android 15.

El motor debe minimizar procesos auxiliares y memoria. El uso de CPU intensivo debe ser excepcional y visible para el usuario.

## 8. Integración y CI

La canalización final deberá:
1. fijar una versión/tag exacta de Jellyfin y su versión compatible de Jellyfin Web;
2. aplicar los parches Android mantenidos por KiwaFish;
3. compilar el motor y las dependencias Android nativas;
4. compilar la app Android;
5. empaquetar motor, recursos web y dependencias dentro del APK;
6. ejecutar pruebas unitarias, de integración y de compatibilidad;
7. generar artefactos firmados solo en el flujo de release.

No lanzar Actions durante la investigación documental. Antes de una ejecución, preparar una prueba mínima, revisar exactamente qué compila y agrupar validaciones para evitar ejecuciones redundantes.

## 9. Próximos hitos

1. Inventariar la arquitectura real de Jellyfin upstream y sus dependencias por módulos.
2. Construir la matriz de compatibilidad Android/.NET/hosting.
3. Prototipar una app Android nativa mínima que aloje un endpoint HTTP local con la tecnología elegida.
4. Validar streaming, rangos, WebSockets y middleware requerido antes de portar el servidor completo.
5. Auditar las capas de almacenamiento, SQLite, SkiaSharp y plugins.
6. Integrar FFmpeg Android nativo con Direct Play por defecto y transcodificación opt-in.
7. Definir el pipeline reproducible que genere APK + motor en una sola versión.

## 10. Estado de evidencia

El repositorio contiene una investigación estática anterior y una POC de Kestrel para Linux/Bionic. Esa POC **no valida la arquitectura Android nativa y no debe utilizarse como siguiente paso**. No hay pruebas de motor Android, APK funcional ni ejecución de Jellyfin en el teléfono.

Las conclusiones anteriores de GO condicional para CoreCLR Bionic quedan revocadas. La viabilidad del port Android está abierta y debe resolverse mediante investigación modular y prototipos nativos.