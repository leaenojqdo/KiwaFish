> **Actualización 2026-12-27:** la PoC separada .NET 10/Mono + Kestrel pasó HTTP loopback, Range 206 y WebSocket echo en Android 11/API 30. El workflow integrado con Jellyfin 12.4 aún no ha generado APK; ver [estado actual](INTEGRATED_HOST_BUILD_STATUS.md). El resto de esta matriz conserva notas históricas y pendientes de validación.

# KiwaFish — Matriz de viabilidad del port nativo a Android

**Fecha:** 2026-12-26  
**Estado:** matriz de investigación; las celdas pendientes no representan compatibilidad demostrada.

## Criterio arquitectónico

KiwaFish debe distribuir el motor Jellyfin adaptado dentro de cada APK. Se parte del código upstream y se conservan sus funciones; se reescriben o sustituyen las capas que dependan de infraestructura no disponible en Android.

No se utilizará un runtime Linux/Bionic, proot, rootfs, contenedor ni entorno POSIX encapsulado. La anterior propuesta CoreCLR \`linux-bionic-arm64\` queda descartada. Fishbowl puede consultarse como referencia histórica de viabilidad técnica, pero no como arquitectura a copiar.

## Matriz de componentes

| Componente | Objetivo | Situación actual | Trabajo requerido |
|---|---|---|---|
| Jellyfin Server / lógica de dominio | Reutilizar upstream y conservar funciones | No auditado módulo por módulo para Android | Inventariar dependencias de plataforma y clasificar código reutilizable/adaptable |
| .NET runtime | Runtime integrado y soportado en una app Android | No resuelto | Investigar workload Android, ejecución de assemblies y límites de APIs |
| ASP.NET Core / Kestrel | Conservar hosting y middleware si es viable | La publicación directa investigada falló por falta de runtime pack ASP.NET Core Android (NETSDK1082) | Probar hosting Android nativo; si no es viable, diseñar adaptación HTTP que preserve el pipeline y contratos |
| HTTP, streaming y WebSockets | Compatibilidad con clientes Jellyfin | Sin pruebas | Probar rangos, streaming progresivo, cancelación, WebSockets, autenticación, middleware y conexiones largas |
| SQLite / EF Core | Mantener la base de datos Jellyfin | No validado en el port | Seleccionar provider/runtime Android compatible y probar migraciones, WAL y apagado limpio |
| SkiaSharp / HarfBuzz | Imágenes, thumbnails y gráficos | No validado | Verificar paquetes Android ARM64 compatibles con las versiones upstream |
| FFmpeg / FFprobe | Análisis y transcodificación | Builds Linux glibc no sirven como binarios Android | Investigar build Android NDK ARM64 y cobertura de codecs/filtros/protocolos |
| Direct Play | Ruta normal de reproducción | Requisito de diseño | Validar entrega del archivo original, subtítulos y streaming sin recodificar |
| Transcodificación | Capacidad opcional para clientes incompatibles | Requisito de diseño; sin implementación | Mantener función, pero desactivada por defecto y bajo decisión/límites del usuario |
| MediaCodec Android | Aceleración multimedia opcional | Sin investigación suficiente | Evaluar integración de hardware por fabricante/API; no asumir equivalencia con FFmpeg |
| Plugins | Mantener extensibilidad Jellyfin | Compatibilidad desconocida | Auditar plugins y APIs .NET; documentar plugins incompatibles por dependencias de sistema |
| Jellyfin Web | UI web upstream emparejada | Factible como recursos estáticos en principio; no probado en el port | Empaquetar versión compatible y servirla desde el motor integrado |
| Almacenamiento | Bibliotecas locales sin copiar todo el contenido | SAF no equivale a rutas POSIX | Adaptador Android, persistencia de permisos, streaming/seek y estrategia para APIs que requieren rutas |
| Lifecycle | Servidor persistente controlado por Android | Sin implementación | Foreground Service, notificación, recuperación, apagado seguro y límites por versión Android |
| Seguridad/red | Loopback por defecto; LAN opt-in | Sin implementación | Autenticación, binding, permisos, firewall lógico y cleartext local controlado |
| APK/CI | APK contiene app + motor + recursos y nativos | No iniciado | Pipeline reproducible con versiones fijadas, pruebas y artefactos |

## Hosting: decisión pendiente, no atajo Linux

La ausencia de \`Microsoft.AspNetCore.App.Runtime.android-arm64\` en la ruta de publicación estándar es un bloqueo concreto. No se debe resolver cambiando a \`linux-bionic-arm64\`: esa alternativa no cumple la arquitectura Android-native requerida.

Investigar dos caminos válidos:

1. **Hosting ASP.NET Core en Android nativo:** solo si se demuestra que el runtime, las bibliotecas y Kestrel funcionan dentro de una app Android real.
2. **Adaptación del hosting:** reutilizar la lógica de servidor y adaptar la capa HTTP/middleware a componentes que sí puedan ejecutarse en Android. La prueba debe cubrir todas las características que Jellyfin necesita (routing, autenticación, streaming, rangos, WebSockets, cancelación, DI, serialización, errores y conexiones largas).

No confundir reemplazar el host con reemplazar Jellyfin. Los endpoints, API, modelos, comportamiento y funciones de servidor deben seguir siendo Jellyfin.

## Política de reproducción y transcodificación

**Direct Play primero.** Si el cliente puede decodificar el archivo, el servidor debe enviarlo sin recodificar.

La transcodificación:
- se conserva como función de Jellyfin;
- no se inicia automáticamente por defecto en Android;
- requiere habilitación/consentimiento del usuario para casos concretos;
- debe poder limitar resolución, concurrencia, duración y uso de almacenamiento temporal;
- debe mostrar cuándo se está consumiendo CPU/batería de forma intensiva;
- puede usar aceleración Android cuando exista una ruta compatible y probada.

La falta de potencia del teléfono no justifica borrar la función del código. Justifica hacerla opcional, configurable y conservadora.

## Dependencias nativas

Para cada biblioteca se debe documentar versión exacta, ABI, API mínima, licencia, tamaño, símbolos requeridos, alineación de página y pruebas en dispositivo:

- SQLite / SQLitePCLRaw;
- SkiaSharp y HarfBuzzSharp;
- FFmpeg / FFprobe;
- OpenSSL u otras dependencias criptográficas, solo si el código Android las necesita;
- bibliotecas auxiliares que aparezcan al auditar el servidor real.

Preferir paquetes Android oficiales o builds reproducibles con NDK. No copiar binarios Linux glibc ni asumir que un ELF AArch64 es automáticamente compatible con Android.

## Android storage

SAF ofrece URI \`content://\`, no rutas POSIX. Un adaptador debe poder abrir, leer, buscar y hacer seek en archivos seleccionados, y mantener permisos persistentes. Identificar los componentes Jellyfin que requieren rutas nativas o acceso aleatorio. No copiar la biblioteca completa al almacenamiento privado como solución general. Los proveedores cloud pueden tener latencia, disponibilidad intermitente y restricciones de seek.

## Versiones Android

No fijar minSdk hasta conocer las APIs y dependencias mínimas. Construir una matriz por API level que incluya:
- Foreground Service y restricciones de ejecución;
- SAF y permisos persistentes;
- APIs multimedia y MediaCodec;
- soporte de runtime y NDK;
- ABI arm64-v8a;
- requisitos ELF de 16 KB en dispositivos que los utilizan;
- RAM, almacenamiento temporal y restricciones térmicas.

La alineación ELF de 16 KB debe comprobarse para cada biblioteca nativa que se distribuya en dispositivos que la requieran; no implica que la app deba elevar su minSdk a Android 15.

## Pruebas mínimas antes del motor completo

1. App Android nativa de prueba que inicia y detiene un servicio local.
2. Host HTTP que escucha solo en loopback y devuelve una respuesta.
3. Pruebas de rangos HTTP, streaming, WebSockets y conexiones largas.
4. Integración de una biblioteca .NET real reutilizable desde la app Android.
5. SQLite: crear DB, migrar, escribir, cerrar limpiamente y volver a abrir.
6. SAF: abrir, seek y servir un archivo multimedia grande sin copiarlo entero.
7. FFmpeg Android: probe y remux; transcodificación aislada y opt-in.
8. Solo entonces integrar módulos de Jellyfin y generar el APK completo.

## Artefactos exploratorios anteriores

\`poc/kestrel-bionic-probe/\` y sus instrucciones prueban una hipótesis Linux/Bionic, no el port Android nativo. Quedan archivados como exploración descartada y no son un gate de desarrollo. El script ELF puede reutilizarse como herramienta genérica de inspección, pero sus criterios deben configurarse para validar binarios Android reales, no para habilitar runtimes Linux.