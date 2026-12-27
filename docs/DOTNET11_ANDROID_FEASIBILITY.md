# .NET 11 en KiwaFish: evaluación de compatibilidad Android

**Fecha:** 2026-12-27  
**Estado:** decisión pendiente; no se cambia todavía el TFM del servidor ni el minSdk.

## Hallazgo confirmado

.NET 11 es GA desde el 10 de noviembre de 2026. En las aplicaciones Android .NET 11 el runtime predeterminado es CoreCLR; Mono deja de ser una alternativa soportada. Los runtime identifiers incluyen `android-arm64` (`arm64-v8a`). El mínimo técnico de API indicado por las propiedades de .NET for Android es API 24.

Fuentes oficiales:
- https://learn.microsoft.com/dotnet/android/building-apps/build-properties
- https://learn.microsoft.com/en-us/dotnet/core/compatibility/maui/11/mobile-runtime-replacement
- https://github.com/dotnet/core/blob/main/release-notes/11.0/supported-os.md
- https://dotnet.microsoft.com/en-us/platform/support/policy

## Restricción que afecta al dispositivo objetivo

La matriz de sistemas operativos soportados de .NET 11 (actualizada 2026-09-28) enumera Android 14, 15, 16 y 17. Android API 24 es el mínimo de plataforma declarado por el SDK, pero la matriz de soporte oficial no incluye Android 11.

El Moto E32 objetivo de KiwaFish ejecuta Android 11 (API 30). Por tanto:
- API 30 satisface el mínimo técnico API 24.
- Android 11 queda fuera de la matriz oficial de sistemas soportados de .NET 11.
- No se puede afirmar que .NET 11 sea compatible con el teléfono objetivo solo por compilar para `android-arm64`.

No elevar `minSdk` a 34 sin una decisión explícita: eso excluiría el dispositivo del usuario.

## Relación con Jellyfin 12.4

La versión upstream fijada para esta rama es Jellyfin Server/Web 12.4. El servidor Jellyfin 12.4 declara actualización a .NET 10.0.14 y sus proyectos están orientados a .NET 10. No se debe cambiar masivamente el TFM a net11.0 sin comprobar:
- compatibilidad de todos los paquetes y analyzers;
- cambios de API/behavior entre .NET 10 y 11;
- soporte Android de cada dependencia;
- compatibilidad de los proyectos upstream y del pipeline de compilación;
- si el host Android .NET 11 puede consumir bibliotecas Jellyfin net10 y cargar su grafo de dependencias sin ASP.NET Core shared framework.

.NET 11 es STS (dos años de soporte); .NET 10 sigue siendo LTS. La versión más nueva no es automáticamente la mejor base para cada componente.

## Decisión de ingeniería

No actualizar todavía `global.json`, `TargetFramework`, el SDK de Jellyfin ni `minSdk` a net11. Primero construir una prueba mínima separada, sin alterar la app existente:

1. .NET 11 Android ARM64 CoreCLR en API 30 real (si es técnicamente posible), además de un emulador Android 14+ para la matriz oficialmente soportada.
2. Arranque y apagado de C# desde una aplicación Android.
3. Carga de una biblioteca net10.0 desde el host Android net11.0, con sus dependencias reales.
4. SQLite, sockets TCP loopback, archivos, seek y WebSockets.
5. Probar explícitamente Kestrel y el framework ASP.NET Core completo; CoreCLR por sí solo no implica que exista un runtime pack ASP.NET Core Android ni que Kestrel esté soportado.
6. Medir tamaño del APK, RAM, CPU, tiempo de arranque y estabilidad en Android 11 y 14+.

Solo adoptar .NET 11 como runtime del APK si las pruebas pasan y se acepta formalmente la matriz de dispositivos resultante. Si Android 11 no funciona, mantener una vía compatible con Android 11 es requisito de producto; no ocultar la incompatibilidad elevando el mínimo.

## Hosting HTTP

La documentación pública de .NET 11 confirma CoreCLR móvil, no el soporte oficial de ASP.NET Core/Kestrel como servidor embebido Android. Se debe validar por separado el framework HTTP completo. No se sustituirá Jellyfin por endpoints manuales ni se considerará la creación de contratos mínimos bajo `Microsoft.AspNetCore.*` como hosting real.

Si Kestrel no es viable, investigar una capa de hosting Android que conserve los controladores, modelos, autenticación, serialización y comportamiento upstream de Jellyfin, y cubrir el pipeline completo con pruebas de conformidad.

## Resultado

.NET 11 es una línea de investigación prioritaria, no una actualización automática. La decisión queda bloqueada por compatibilidad real con Android 11 y por la disponibilidad del hosting ASP.NET Core. No se han ejecutado builds ni Actions en esta rama.
