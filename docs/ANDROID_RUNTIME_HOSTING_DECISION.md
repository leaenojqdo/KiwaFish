# Decisión arquitectónica: runtime .NET, Kotlin y hosting Jellyfin

**Estado:** bloqueo de arquitectura abierto; no aprobado para implementación productiva.  
**Fecha:** 2026-12-27  
**Rama:** work/dotnet11-jellyfin-integration

## 1. Tres problemas distintos que no deben confundirse

1. Ejecutar código administrado C# en Android.
2. Integrar ese runtime con la aplicación Android existente, cuya UI y ciclo de vida son Kotlin.
3. Ejecutar el servidor ASP.NET Core/Jellyfin completo, incluyendo Kestrel, MVC, middleware, autenticación, WebSockets y plugins.

.NET 11 resuelve parcialmente el primer punto: las aplicaciones Android construidas con .NET 11 usan CoreCLR y hay runtime packs `android-arm64`. Esto no implica que CoreCLR pueda insertarse como una biblioteca dentro de cualquier APK Kotlin, ni que el shared framework `Microsoft.AspNetCore.App` exista para Android.

## 2. Evidencia directa del árbol Jellyfin 12.4

En el tag oficial v12.4:
- `MediaBrowser.Model.csproj` declara `<FrameworkReference Include="Microsoft.AspNetCore.App" />`.
- `MediaBrowser.Common.csproj` declara la misma referencia.
- `MediaBrowser.Controller/ISystemManager.cs` utiliza `HttpRequest` y `Microsoft.AspNetCore.Mvc`.
- `MediaBrowser.Controller.csproj` depende de Model/Common y, por tanto, hereda el grafo de ASP.NET Core.
- El servidor completo configura sus servicios y pipeline mediante el hosting y las APIs ASP.NET Core.

La referencia `FrameworkReference Microsoft.AspNetCore.App` no es una referencia a unos pocos tipos que puedan reemplazarse con clases de igual nombre. Representa el shared framework completo y sus contratos binarios.

## 3. Por qué el parche de abstracciones mínimo no es una solución de servidor

El parche existente excluye el FrameworkReference en algunos proyectos y agrega `KiwaFish.AspNetCore.Abstractions`. El proyecto de abstracciones define subconjuntos propios de tipos dentro de `Microsoft.AspNetCore.Http`.

Eso puede servir para una prueba de compilación muy limitada de bibliotecas seleccionadas, pero no satisface el contrato binario de ASP.NET Core. El proyecto actual no implementa:
- `IApplicationBuilder`, `IEndpointRouteBuilder`, `RequestDelegate` y features completas;
- MVC, model binding, filtros, formatters, ApiExplorer ni controller activation;
- middleware de autenticación/autorización y el sistema de routing;
- DI/hosting/configuración/Options/logging en las versiones y contratos exactos requeridos;
- Kestrel, conexiones, TLS, WebSockets y lifetime del host;
- el shared framework `Microsoft.AspNetCore.App`.

Por tanto, no se debe ampliar este proyecto copiando tipos de ASP.NET Core ni crear endpoints que simulen las APIs Jellyfin. Hay que retirar su uso como supuesto sustituto del framework completo. Solo se puede conservar para tipos Android realmente aislados si una auditoría de dependencias demuestra que no participa en el pipeline del servidor.

## 4. Límites de .NET 11 para la app Kotlin actual

La documentación oficial de .NET 11 describe CoreCLR como runtime de aplicaciones .NET Android. El runtime se inicializa mediante el modelo de aplicación .NET for Android y el empaquetado de ese workload. No documenta una API soportada para cargar CoreCLR como runtime embebido dentro de un proceso de aplicación Kotlin arbitrario.

Por ello no se debe asumir que un AAR .NET puede simplemente añadirse a Gradle y que sus ensamblados C# se ejecutarán bajo CoreCLR. Las bibliotecas Android binding AAR sirven para exponer APIs Java/Kotlin a .NET; no equivalen a exportar un motor .NET con CoreCLR embebido a una app Kotlin.

## 5. Opciones a investigar, sin elegir todavía

### A. Aplicación .NET Android como host del proceso
- .NET 11/CoreCLR arranca como aplicación Android soportada.
- La interfaz Kotlin se conserva como biblioteca Android/AAR consumida por el host .NET mediante binding, o se migra por módulos.
- Ventaja: es el camino más cercano al modelo soportado de CoreCLR.
- Riesgos: inversión de la integración actual, compatibilidad de UI/Compose/Activity y dependencias Android, y que ASP.NET Core/Kestrel sigue sin estar validado.

### B. Kotlin como host + motor NativeAOT Android
- NativeAOT Android puede producir bibliotecas nativas invocables por JNI.
- Es experimental en Android.
- AOT y trimming chocan con el modelo de plugins Jellyfin que carga ensamblados dinámicamente; debe probarse si el requisito de plugins upstream puede mantenerse. No se acepta como solución si requiere eliminar plugins o reflection requerida.
- Tampoco resuelve por sí solo las dependencias ASP.NET Core/Kestrel.

### C. Kotlin host + runtime CoreCLR propio embebido
- No hay que diseñarlo sobre APIs internas o embedding no soportado.
- Solo se reconsiderará si Microsoft documenta y soporta una vía de embedding para Android que permita el ciclo de vida, GC, JNI, threading y dependencias completas.
- No usar CoreCLR Linux/Bionic, procesos Linux encapsulados, proot ni rootfs.

### D. Hosting HTTP alternativo compatible con Android
- Puede investigarse una implementación de servidor HTTP nativa/Android.
- Solo es válida si el pipeline auténtico Jellyfin puede ejecutarse sin reescribir o simular sus controladores, autenticación, middleware, serialización y comportamiento.
- Si no existe una forma de conservar el pipeline, no se declara port del servidor completo.

## 6. Gates de prueba requeridos

No cambiar el TFM de Jellyfin ni elevar minSdk antes de estos gates:

1. Crear un proyecto mínimo .NET 11 Android CoreCLR que muestre runtime/ABI/API y arranque desde un APK.
2. Ejecutarlo en Android 11/API 30 (dispositivo real) y Android 14+ (plataforma oficialmente listada).
3. Medir si Android 11 funciona como compatibilidad empírica, distinguiéndola de soporte oficial.
4. Comprobar sockets loopback, bind a LAN, almacenamiento privado, SAF vía ContentResolver, SQLite, seek, cancellation, WebSockets y foreground service.
5. Probar el paquete y referencias exactas de `Microsoft.AspNetCore.App` y `Microsoft.AspNetCore.Server.Kestrel`; verificar si existe un runtime pack Android compatible, no inferirlo de `Microsoft.NETCore.App.Runtime.android-arm64`.
6. Ejecutar una aplicación ASP.NET Core real con MVC, DI, middleware, auth, WebSockets y Kestrel en el dispositivo.
7. Solo después compilar e iniciar `Jellyfin.Server` sin reemplazar su Program/Startup/CoreAppHost.
8. Ejecutar smoke tests contra endpoints reales de Jellyfin y reproducir un archivo Direct Play desde Jellyfin Web.

## 7. Estado y política de producto

- Dispositivo objetivo principal: Moto E32 Android 11/API 30.
- No elevar minSdk a 34 silenciosamente.
- No declarar soporte oficial .NET 11 en Android 11: la matriz .NET 11 enumera Android 14–17, aunque el mínimo técnico de SDK sea API 24.
- No abandonar Android 11 sin decisión explícita.
- No eliminar Jellyfin Web, APIs, plugins, usuarios ni transcodificación para hacer pasar una compilación.
- No ejecutar GitHub Actions ni generar APK de producción hasta tener un gate reproducible local.

## Fuentes oficiales

- https://learn.microsoft.com/dotnet/android/building-apps/build-properties
- https://learn.microsoft.com/en-us/dotnet/core/compatibility/maui/11/mobile-runtime-replacement
- https://github.com/dotnet/core/blob/main/release-notes/11.0/supported-os.md
- https://learn.microsoft.com/en-us/aspnet/core/fundamentals/servers/kestrel
- https://github.com/jellyfin/jellyfin/tree/v12.4

## Conclusión

.NET 11 es una línea válida para investigar CoreCLR Android, pero todavía no es una actualización directa del motor KiwaFish. El host Kotlin, el runtime CoreCLR y el shared framework ASP.NET Core son tres capas diferentes. La arquitectura solo se elige después de demostrar en dispositivo que el modelo de ejecución puede alojar el servidor Jellyfin real.
