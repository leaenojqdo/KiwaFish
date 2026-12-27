# KiwaFish

**Objetivo: llevar Jellyfin Server a Android como un motor integrado y adaptado nativamente a la plataforma, distribuido dentro del APK de KiwaFish.**

KiwaFish no pretende ejecutar un Linux dentro de Android ni envolver un servidor Linux en un entorno POSIX. Tampoco pretende crear un servidor multimedia alternativo que imite a Jellyfin. El objetivo es partir del código fuente upstream de Jellyfin y construir una adaptación Android real: reutilizar y conservar todo lo que pueda funcionar, y reescribir o sustituir las capas incompatibles con Android mediante componentes nativos de la plataforma.

Cada versión distribuida de KiwaFish deberá generar e incorporar su correspondiente versión del motor Jellyfin adaptado para Android. La app y el motor forman un único producto: no se dependerá de un servidor externo ni de que el usuario instale manualmente un entorno Linux.

> **Estado: integración experimental; todavía no existe un APK Jellyfin funcional validado.** Jellyfin Server/Web `v12.4` están fijados por SHA. Una PoC separada verificó Kestrel, HTTP Range y WebSocket en Android 11/API 30, pero el servidor Jellyfin completo aún no ha superado la compilación integrada. La ejecución #14 ya superó el preflight real: los seis parches se aplicaron contra los submódulos fijados. La Web 12.4 compiló correctamente; el publish del servidor llegó a compilar varios proyectos upstream y encontró dos errores C# de integración (tipo de lifetime y CA1849), ya corregidos en la rama. Todavía no hay APK. La UI Kotlin, SAF real, FFmpeg Android, plugins y arranque del servidor completo siguen pendientes.

## Principios no negociables

- **Jellyfin completo como objetivo:** conservar las funciones y el comportamiento del servidor upstream. No eliminar módulos, APIs, gestión de usuarios, bibliotecas, metadatos, plugins, subtítulos, protocolos ni capacidades de reproducción para simplificar el port.
- **Adaptar, no encapsular:** el motor debe integrarse con Android mediante APIs y componentes nativos. Se permite reescribir las capas de hosting, sistema de archivos, ciclo de vida, procesos y otras abstracciones incompatibles.
- **No crear un clon:** no implementar un servidor multimedia propio que sustituya las funciones de Jellyfin. Las adaptaciones deben seguir la arquitectura y contratos upstream siempre que sea técnicamente posible.
- **Dependencias nativas cuando convenga:** para componentes como FFmpeg, SQLite o bibliotecas gráficas se investigarán builds y bibliotecas Android ARM64 nativas, integradas en el APK y con sus licencias y avisos correspondientes.
- **Sin Linux virtualizado:** quedan excluidos proot, rootfs Debian/Ubuntu, contenedores, emulación de espacio de usuario y cualquier runtime Linux/POSIX encapsulado como arquitectura del motor.
- **Android amplio:** aspirar a soportar la mayor cantidad razonable de versiones de Android. El mínimo se decidirá a partir de una matriz real de APIs y dependencias, no por comodidad.
- **Direct Play primero:** la reproducción directa es el camino normal. La transcodificación se conserva como función opcional y voluntaria, activada por el usuario para casos concretos de incompatibilidad.
- **CI prudente:** cada APK de producción debe compilar la app y el motor compatible correspondiente. No ejecutar Actions repetidamente para investigar hipótesis; primero análisis y pruebas pequeñas reproducibles.

## Arquitectura conceptual

\`\`\`text
APK KiwaFish
  ├── Aplicación Android nativa (Kotlin)
  │    ├── UI de administración
  │    ├── permisos, almacenamiento y selección de carpetas
  │    ├── ciclo de vida / Foreground Service
  │    ├── red, seguridad y acceso LAN opcional
  │    └── supervisión y configuración del motor
  │
  ├── Motor Jellyfin adaptado a Android
  │    ├── código upstream reutilizado donde sea compatible
  │    ├── capas de hosting y servicios adaptadas/reimplementadas
  │    ├── API y lógica de servidor Jellyfin preservadas
  │    ├── bibliotecas, usuarios, metadatos, plugins y playback
  │    └── Jellyfin Web compatible servido por el motor
  │
  └── Dependencias Android nativas
       ├── SQLite / almacenamiento de datos
       ├── SkiaSharp u otra implementación compatible
       ├── FFmpeg / FFprobe Android ARM64
       └── otras bibliotecas nativas verificadas
\`\`\`

La arquitectura exacta del motor todavía debe investigarse. La rama de integración fija Jellyfin Server/Web 12.4 como submódulos en `upstream/jellyfin` y `upstream/jellyfin-web`; clonar con `git clone --recurse-submodules` o ejecutar `git submodule update --init --recursive`. .NET 11 CoreCLR Android está en evaluación, pero la matriz oficial de SO Android empieza en Android 14, mientras que el dispositivo objetivo usa Android 11. No se da por hecho que ASP.NET Core/Kestrel pueda ejecutarse directamente en Android. Ver [evaluación .NET 11](docs/DOTNET11_ANDROID_FEASIBILITY.md) y [decisión de arquitectura del runtime/hosting](docs/ANDROID_RUNTIME_HOSTING_DECISION.md).

## Política multimedia y transcodificación

1. **Direct Play por defecto:** si el cliente puede reproducir el archivo original, el servidor entrega el contenido sin recodificar.
2. **Transcodificación disponible, no automática por defecto:** se conserva para televisores o clientes que no acepten un contenedor, códec, audio o subtítulo concreto.
3. **Control explícito del usuario:** la app permitirá habilitar o deshabilitar la capacidad y decidir cuándo permitir trabajos de transcodificación. No se debe iniciar una recodificación pesada de forma silenciosa.
4. **Recursos limitados:** priorizar consumo bajo de RAM, CPU, batería y almacenamiento. Investigar límites de resolución, concurrencia, espacio temporal y duración; no asumir que un teléfono puede comportarse como un servidor de escritorio.
5. **No eliminar la función:** que la transcodificación esté desactivada inicialmente no significa quitarla del motor ni degradar Jellyfin. Debe seguir siendo una capacidad disponible cuando el usuario la necesite y el dispositivo pueda realizarla.

## Estado de investigación

| Área | Estado |
|---|---|
| Objetivo y límites de arquitectura | Definidos |
| Port Android del motor Jellyfin | Pendiente de investigación y diseño |
| PoC Kestrel / HTTP / Range / WebSocket en Android 11 | Verificado por separado; integración Jellyfin pendiente |
| Reutilización de lógica upstream | Pendiente de inventario por módulos |
| FFmpeg / FFprobe Android ARM64 | Investigar builds nativas y alcance funcional |
| Direct Play sin FFmpeg pesado | Validar con el motor adaptado |
| Transcodificación voluntaria | Requisito funcional; implementación pendiente |
| SQLite, SkiaSharp y otras dependencias | Matriz Android pendiente de completar |
| SAF y acceso a bibliotecas locales | Diseñar integración Android |
| APK que incorpora app + motor | Workflow integrado en construcción; sin APK completo validado |
| Compatibilidad entre versiones Android | Matriz pendiente |
| APK funcional | No existe todavía; falta compilar y probar Jellyfin completo |

## Documentos

- [Estado de la compilación integrada](docs/INTEGRATED_HOST_BUILD_STATUS.md)\n- [Investigación inicial](docs/INITIAL_RESEARCH.md)
- [Matriz de viabilidad Android](docs/ANDROID_FEASIBILITY.md)
- [Instrucciones para AI Studio](docs/AI_STUDIO_BRIEF.md)
- [POC y artefactos exploratorios](poc/README.md)

## Exclusiones explícitas

No usar CoreCLR \`linux-bionic-arm64\` como atajo para ejecutar Jellyfin como aplicación Linux; no usar proot, rootfs, contenedores ni Fishbowl como arquitectura; no depender de root; no reemplazar Jellyfin por un backend propio; no quitar funciones upstream para conseguir una demo más fácil; no hacer que la transcodificación sea obligatoria ni predeterminada.

El éxito se medirá por la fidelidad funcional de Jellyfin adaptado y por su integración real con Android, no por conseguir arrancar un proceso Linux dentro del teléfono.