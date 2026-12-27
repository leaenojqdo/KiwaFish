> **Decisión vigente 2026-12-27:** para el primer host que debe funcionar en Android 11/API 30 se usa .NET 10 + Mono, no .NET 11 CoreCLR. La evaluación de .NET 11 que sigue es investigación de compatibilidad futura y no describe el TFM del build actual. No subir minSdk para excluir el Moto E32.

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

No actualizar todavía `global.json`, `TargetFramework`, el SDK de Jellyfin ni `minSdk` a net11. Jellyfin 12.4 apunta a net10.0, así que la prueba inicial debe mantener ese TFM y comparar los runtimes Android de .NET 10:

1. .NET 10 Android ARM64 con Mono (predeterminado) en API 30 real.
2. Repetir el mismo smoke test con .NET 10 CoreCLR opt-in, que es experimental.
3. Probar .NET 11 CoreCLR solo como comparación adicional, incluyendo carga de assemblies net10.0 desde el host net11.0.
4. Arranque y apagado de C# desde una aplicación Android.
5. Carga dinámica real de plugins y dependencias mediante AssemblyLoadContext.
6. SQLite, sockets TCP loopback, archivos, seek y WebSockets.
7. Probar explícitamente Kestrel y el framework ASP.NET Core completo; CoreCLR por sí solo no implica que exista un runtime pack ASP.NET Core Android.
8. Medir tamaño del APK, RAM, CPU, tiempo de arranque y estabilidad en Android 11 y 14+.

La matriz oficial .NET 10 también enumera Android 14–17 aunque el mínimo técnico sea API 21. Por tanto, Mono .NET 10 no debe presentarse como soporte oficial para Android 11; es solo la variante más conservadora para una prueba empírica en el dispositivo objetivo.

Solo adoptar un runtime para el APK si las pruebas pasan y se acepta formalmente la matriz de dispositivos resultante. Si Android 11 no funciona, mantener una vía compatible con Android 11 es requisito de producto; no ocultar la incompatibilidad elevando el mínimo.

## Hosting HTTP

La documentación pública de .NET 11 confirma CoreCLR móvil, no el soporte oficial de ASP.NET Core/Kestrel como servidor embebido Android. Se debe validar por separado el framework HTTP completo. No se sustituirá Jellyfin por endpoints manuales ni se considerará la creación de contratos mínimos bajo `Microsoft.AspNetCore.*` como hosting real.

Si Kestrel no es viable, investigar una capa de hosting Android que conserve los controladores, modelos, autenticación, serialización y comportamiento upstream de Jellyfin, y cubrir el pipeline completo con pruebas de conformidad.

## Resultado de la investigación y Actions

Una ejecución controlada de GitHub Actions consultó NuGet sin instalar workloads ni compilar el repositorio:
- Los runtime packs `Microsoft.NETCore.App.Runtime.android-arm64` 10.0.16 y 11.0.1 están publicados.
- Los runtime packs `Microsoft.AspNetCore.App.Runtime.android-arm64` y `Microsoft.AspNetCore.App.Runtime.Mono.android-arm64` devolvieron HTTP 404 para ambas versiones.
- Los paquetes de referencia `Microsoft.AspNetCore.App.Ref` y el runtime pack ASP.NET Core Linux ARM64 sí están publicados.

Esto confirma que no existe el runtime pack ASP.NET Core Android directo bajo los IDs oficiales comprobados. No demuestra que sea imposible empaquetar sus assemblies administrados de otra forma, pero esa vía sería un port/paquete propio que requiere pruebas específicas y no soporte oficial directo.

La issue dotnet/sdk #29567 sobre `Microsoft.AspNetCore.App` en Android sigue abierta y stale; en 2022 un miembro del equipo indicó que no estaba en la hoja de ruta: https://github.com/dotnet/sdk/issues/29567.

.NET 11 sigue siendo una línea de investigación, no una actualización automática. La decisión está bloqueada por compatibilidad empírica con Android 11 y por el hosting ASP.NET Core completo. No se han ejecutado builds de KiwaFish, pruebas en dispositivo ni APK; solo la consulta de paquetes de NuGet en Actions.
