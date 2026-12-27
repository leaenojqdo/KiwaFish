> **Actualización 2026-12-27:** la PoC de Kestrel sí se ejecutó en el Moto E32 Android 11/API 30 (HTTP, Range, WebSocket). La integración del Jellyfin completo sigue sin compilar ni arrancar; el estado de Actions y los siguientes gates están en [INTEGRATED_HOST_BUILD_STATUS.md](INTEGRATED_HOST_BUILD_STATUS.md). Esta decisión sigue siendo provisional, no aprobación de producción.

# Decisión arquitectónica: runtime .NET, Kotlin y hosting Jellyfin

**Estado:** A seleccionada para una prueba de concepto acotada; no aprobada para producción.  
**Fecha:** 2026-12-27  
**Rama:** work/dotnet11-jellyfin-integration

## 1. Decisión provisional

**Preferencia: A — una aplicación .NET Android como anfitriona del proceso, con la UI Kotlin integrada como biblioteca Android/AAR.**

**Descartar B — NativeAOT — como arquitectura principal** mientras el requisito sea conservar el sistema de plugins y la carga dinámica de Jellyfin upstream.

Aún no se ha demostrado que ASP.NET Core/Kestrel pueda ejecutarse como shared framework completo en Android. Tampoco existe todavía una prueba de que Jellyfin Server pueda arrancar en Android 11. Esta decisión solo selecciona el camino de experimentación, no declara que el port sea viable.

## 2. Tres problemas distintos que no deben confundirse

1. Ejecutar código administrado C# en Android.
2. Integrar ese runtime con la aplicación Android existente, cuya UI y ciclo de vida son Kotlin.
3. Ejecutar el servidor ASP.NET Core/Jellyfin completo, incluyendo Kestrel, MVC, middleware, autenticación, WebSockets y plugins.

.NET Android resuelve el primer punto dentro de su propio modelo de aplicación. No implica que CoreCLR pueda insertarse como una biblioteca dentro de cualquier APK Kotlin, ni que el shared framework `Microsoft.AspNetCore.App` esté disponible para Android.

## 3. Qué versión de .NET tiene más sentido

Jellyfin Server v12.4 apunta a `net10.0`. Por tanto:

- **.NET 10 + Mono (predeterminado):** primera variante que conviene probar en dispositivo. Coincide con el TFM net10.0 de Jellyfin y usa el runtime Android tradicional de .NET 10, sin activar una característica experimental. La API AssemblyLoadContext existe en .NET 10, pero su carga dinámica real de plugins debe verificarse en Android.
- **.NET 10 + CoreCLR opt-in:** segunda variante comparativa. Coincide con el major de Jellyfin y el runtime se parece más al que usa Jellyfin habitualmente en desktop/server, pero CoreCLR Android en .NET 10 es experimental y no está pensado para producción.
- **.NET 11 + CoreCLR:** CoreCLR es el runtime predeterminado y estable para aplicaciones Android en .NET 11. Sin embargo, Jellyfin 12.4 sigue apuntando a .NET 10. No debemos asumir que alojar assemblies net10 en un host net11 y resolver el shared framework ASP.NET Core 10→11 funcionará sin cambios o regresiones.
- No cambiar automáticamente Jellyfin a net11 ni actualizar todo su grafo de dependencias. Mantener net10 y comparar Mono/CoreCLR dentro de la aplicación host reduce variables.

La documentación oficial indica que el mínimo técnico es API 21 en .NET 10 y API 24 en .NET 11. Pero las matrices oficiales de sistemas operativos de ambas versiones enumeran Android 14–17. **Android 11/API 30 queda fuera del soporte oficial en ambas matrices**, aunque supere el mínimo técnico. Esto no demuestra que sea imposible ejecutarlo allí; significa que cualquier funcionamiento en Android 11 sería compatibilidad empírica no respaldada oficialmente.

## 4. Evidencia directa del árbol Jellyfin 12.4

En el tag oficial v12.4:
- `MediaBrowser.Model.csproj` declara `<FrameworkReference Include="Microsoft.AspNetCore.App" />`.
- `MediaBrowser.Common.csproj` declara la misma referencia.
- `MediaBrowser.Controller/ISystemManager.cs` utiliza `HttpRequest` y `Microsoft.AspNetCore.Mvc`.
- `MediaBrowser.Controller.csproj` depende de Model/Common y, por tanto, hereda el grafo de ASP.NET Core.
- El servidor completo configura sus servicios y pipeline mediante el hosting y las APIs ASP.NET Core.

La referencia `FrameworkReference Microsoft.AspNetCore.App` no es una referencia a unos pocos tipos que puedan reemplazarse con clases de igual nombre. Representa el shared framework completo y sus contratos binarios.

## 5. Por qué las abstracciones mínimas no son una solución de servidor

El parche existente excluye el FrameworkReference en algunos proyectos y agrega `KiwaFish.AspNetCore.Abstractions`. El proyecto de abstracciones define subconjuntos propios de tipos dentro de `Microsoft.AspNetCore.Http`.

Eso puede servir para una prueba de compilación muy limitada de bibliotecas seleccionadas, pero no satisface el contrato binario de ASP.NET Core. El proyecto actual no implementa:
- `IApplicationBuilder`, `IEndpointRouteBuilder`, `RequestDelegate` y features completas;
- MVC, model binding, filtros, formatters, ApiExplorer ni controller activation;
- middleware de autenticación/autorización y el sistema de routing;
- DI/hosting/configuración/Options/logging en las versiones y contratos exactos requeridos;
- Kestrel, conexiones, TLS, WebSockets y lifetime del host;
- el shared framework `Microsoft.AspNetCore.App`.

No se debe ampliar este proyecto copiando tipos de ASP.NET Core ni crear endpoints que simulen las APIs Jellyfin. Hay que retirar su uso como supuesto sustituto del framework completo. Solo se puede conservar para tipos Android realmente aislados si una auditoría de dependencias demuestra que no participa en el pipeline del servidor.

## 6. Comparación de las arquitecturas

### A. Aplicación .NET Android como host del proceso — preferida para PoC

- El propio host .NET Android arranca el runtime dentro del modelo soportado por .NET for Android.
- La UI Kotlin se conserva como biblioteca Android/AAR consumida por el host mediante bindings, o se migra por módulos.
- Probar primero .NET 10 + Mono (predeterminado); después repetir el mismo test con .NET 10 + CoreCLR opt-in. No cambiar Jellyfin de net10.0 en estas pruebas.
- La API AssemblyLoadContext está presente en .NET 10, pero el sistema real de plugins de Jellyfin debe demostrar carga, resolución de dependencias y descarga/aislamiento en Android.
- Ventaja: mantiene la carga dinámica en un runtime .NET normal; no tiene la limitación de NativeAOT.
- Costes: inversión de integración (el host pasa a ser .NET), validación de Activity/Services/Compose y dependencias Android; además, el empaquetado de ASP.NET Core sigue siendo un gate no resuelto.

### B. Kotlin como host + motor NativeAOT Android — no recomendada

- NativeAOT Android es experimental.
- La documentación de NativeAOT declara que no admite carga dinámica de assemblies (por ejemplo `Assembly.LoadFile`) ni generación de código en runtime.
- Eso entra en conflicto directo con el modelo de plugins de Jellyfin. No se acepta como solución si requiere quitar plugins, sustituir su carga o limitar arbitrariamente reflection requerida.
- Tampoco resuelve por sí solo ASP.NET Core/Kestrel.
- Solo podría reabrirse si se demostrara que el sistema real de plugins de Jellyfin puede preservarse íntegramente bajo esas restricciones, algo que hoy no tenemos demostrado.

### C. Kotlin host + CoreCLR propio embebido

No diseñar sobre APIs internas o embedding no soportado. Solo reconsiderar si Microsoft documenta y soporta una vía de embedding para Android que permita ciclo de vida, GC, JNI, threading y dependencias completas. No usar CoreCLR Linux/Bionic, procesos Linux encapsulados, proot ni rootfs.

## 7. ASP.NET Core y Kestrel: el bloqueo principal pendiente

Jellyfin necesita el shared framework ASP.NET Core real. Kestrel es el servidor web de ASP.NET Core y la documentación lo describe como multiplataforma para plataformas soportadas por .NET. Pero eso no prueba que el framework compartido completo esté publicado y empaquetable para Android.

La mera existencia de `Microsoft.NETCore.App.Runtime.android-arm64` no demuestra que exista un runtime pack Android equivalente para `Microsoft.AspNetCore.App`. Hay que consultar los package IDs y después intentar el build real del host. La prueba ligera de GitHub Actions añadida en esta rama consulta la disponibilidad de esos paquetes sin instalar toolchains ni compilar Jellyfin. No reemplaza una prueba de build o dispositivo.

No usar los contratos falsos actuales para saltar este bloqueo. Si no se puede distribuir y ejecutar el framework real, hay que declarar el port bloqueado en lugar de simularlo.

## 8. Resultados de la prueba documental y de GitHub Actions

El workflow ligero `.github/workflows/android-host-feasibility.yml` consultó los índices NuGet en GitHub Actions, sin instalar workloads ni compilar Jellyfin. La ejecución de inspección de paquetes terminó correctamente (run 3):

| Paquete | Resultado |
|---|---|
| `Microsoft.NETCore.App.Runtime.android-arm64` 10.0.16 y 11.0.1 | Publicados |
| `Microsoft.AspNetCore.App.Runtime.android-arm64` 10.0.16 y 11.0.1 | HTTP 404 |
| `Microsoft.AspNetCore.App.Runtime.Mono.android-arm64` 10.0.16 y 11.0.1 | HTTP 404 |
| `Microsoft.AspNetCore.App.Runtime.linux-arm64` 10.0.16 y 11.0.1 | Publicados |
| `Microsoft.AspNetCore.App.Ref` 10.0.16 y 11.0.1 | Publicado |

Esto confirma que el runtime base Android y el targeting pack ASP.NET Core existen por separado, pero no encontramos un runtime pack ASP.NET Core para Android en los identificadores oficiales consultados. No equivale a demostrar que sea imposible compilar/empaquetar manualmente las DLL administradas; sí descarta el camino directo de un runtime pack Android oficial.

Además, la issue [dotnet/sdk #29567](https://github.com/dotnet/sdk/issues/29567), que pregunta por usar `Microsoft.AspNetCore.App` como servidor Blazor accesible desde otros dispositivos Android, sigue abierta y fue marcada stale en diciembre de 2026. En 2022 un miembro del equipo indicó que esa capacidad no estaba en la hoja de ruta. Es una señal adicional de que no debemos suponer soporte oficial de hosting ASP.NET Core en Android.

La siguiente inspección de Actions descargó únicamente el paquete ASP.NET Core Linux ARM64 10.0.16. El paquete contiene 141 entradas DLL y cero entradas `.so`, `.dylib` o `.a`. La herramienta `file` identificó las DLL de muestra como ensamblados PE .NET/Mono administrados (no como bibliotecas nativas Linux). Esto abre una posibilidad realista para estudiar un empaquetado app-local de assemblies administrados con el runtime Android, sin reutilizar binarios Linux nativos. Aun así, no demuestra que sean automáticamente portables ni que el pipeline arranque: hay que verificar dependencias transitivas, APIs de plataforma, resolución de assemblies, TLS y Kestrel en Android.

El runner de Actions ya trae .NET SDK 10.0.405 y 11.0.101, además del Android SDK/NDK; no trae instalado el workload .NET Android. Se añadió una PoC aislada en `experiments/aspnetcore-android-host/` que referencia las DLL administradas del paquete Linux y arranca un endpoint Kestrel loopback. Su workflow instala únicamente el workload Android y compila esa APK de prueba; no compila Jellyfin ni modifica la app principal. El objetivo inicial es validar el empaquetado y la compilación, no declarar todavía que Kestrel funcione en un dispositivo.

## 9. Gates de prueba requeridos

1. Terminar de inspeccionar el contenido del runtime pack Linux: formato de las DLL, dependencias nativas y referencias de plataforma.
2. Crear una prueba mínima .NET 10 Android con Mono (predeterminado) y otra con CoreCLR opt-in; no incluir Jellyfin todavía.
3. Probar carga dinámica de assemblies y dependencias de plugins en ambos runtimes.
4. Ejecutar las pruebas en Android 11/API 30 real y Android 14+ (plataforma oficialmente listada).
5. Comprobar sockets loopback, bind a LAN, almacenamiento privado, SAF vía ContentResolver, SQLite, seek, cancellation, WebSockets y foreground service.
6. Probar el empaquetado app-local del shared framework ASP.NET Core real, sin los contratos falsos actuales.
7. Ejecutar una aplicación ASP.NET Core real con MVC, DI, middleware, auth, WebSockets y Kestrel en el dispositivo.
8. Solo después compilar e iniciar `Jellyfin.Server` sin reemplazar su Program/Startup/CoreAppHost.
9. Ejecutar smoke tests contra endpoints reales de Jellyfin y reproducir un archivo Direct Play desde Jellyfin Web.

Las pruebas de Actions deben ser pequeñas, con un único job, timeout corto, sin builds de producción ni descargas del árbol completo. Solo ampliar el alcance cuando el gate anterior pase.

## 10. Estado y política de producto

- Dispositivo objetivo principal: Moto E32 Android 11/API 30.
- No elevar minSdk a 34 silenciosamente.
- No declarar soporte oficial de .NET 10/11 en Android 11: ambas matrices oficiales enumeran Android 14–17.
- No abandonar Android 11 sin decisión explícita.
- No eliminar Jellyfin Web, APIs, plugins, usuarios ni transcodificación para hacer pasar una compilación.
- No generar APK de producción antes de superar los gates de runtime y servidor real.

## Fuentes oficiales

- .NET Android build properties: https://learn.microsoft.com/dotnet/android/building-apps/build-properties
- .NET 10 supported OS: https://github.com/dotnet/core/blob/main/release-notes/10.0/supported-os.md
- .NET 11 supported OS: https://github.com/dotnet/core/blob/main/release-notes/11.0/supported-os.md
- .NET MAUI runtime model: https://learn.microsoft.com/dotnet/maui/deployment/runtimes-compilation
- .NET SDK issue: https://github.com/dotnet/sdk/issues/29567
- NativeAOT limitations: https://learn.microsoft.com/dotnet/core/deploying/native-aot
- Kestrel: https://learn.microsoft.com/aspnet/core/fundamentals/servers/kestrel
- Jellyfin Server v12.4: https://github.com/jellyfin/jellyfin/tree/v12.4

## Conclusión

A es la arquitectura que merece el primer experimento, preferentemente con .NET 10 CoreCLR para coincidir con Jellyfin 12.4. B queda descartada como ruta principal por su incompatibilidad documentada con carga dinámica de assemblies. Sin embargo, Android 11 no tiene soporte oficial en las matrices .NET 10/11 y el runtime ASP.NET Core para Android aún debe demostrarse. **La viabilidad de KiwaFish depende de que A supere esos dos bloqueos en un dispositivo real; todavía no se declara que el servidor funcione.**


## Contingency if Kestrel fails specifically on Android 11

Do not immediately replace ASP.NET Core or downgrade Jellyfin. First classify the failure:

1. **Android API gap:** identify the exact missing Android/BCL API and check whether the call can be replaced with an API available on API 30 while preserving .NET 10 semantics.
2. **Runtime-pack/resolution issue:** keep the ASP.NET Core managed assemblies app-local and fix dependency resolution, linker/trimmer configuration, or native interop packaging. Do not copy Linux native libraries into the APK.
3. **Kestrel transport issue:** keep the ASP.NET Core application pipeline (HttpContext, routing, MVC, DI, middleware, authentication, authorization, WebSockets) intact. Only if evidence proves Kestrel's transport cannot operate on Android 11, evaluate a narrowly scoped custom `IServer`/connection transport backed by Android-compatible sockets. This is a substantial compatibility port, not a replacement HTTP implementation; it must pass the same protocol and security tests.
4. **Framework-level incompatibility:** evaluate a source-level backport of the smallest affected ASP.NET Core component while retaining the Jellyfin-targeted API surface. Do not downgrade the complete Jellyfin server or fabricate framework contracts.
5. **No acceptable compatibility path:** report Android 11 as unsupported rather than silently changing minSdk or shipping a server that only partially works.

Any transport adaptation must pass HTTP/1.1, range requests, streaming, cancellation, TLS, WebSockets, keep-alive, concurrent clients, authentication middleware, reverse-proxy headers where used, graceful shutdown, and LAN binding tests. API 30 is not assumed to be the cause until a failing test identifies an OS-specific dependency.


## PoC build result (2026-12-27)

The first isolated .NET 10 Android + Mono build completed successfully and produced a signed APK. The APK archive was approximately 65.5 MB and included both arm64-v8a and x86_64 assemblies/runtime payloads. This confirms the app-local ASP.NET Core managed references can pass Android packaging, but it is not a runtime/Kestrel success: no Android device executed the app yet.

The project is now restricted to `android-arm64` for the user's ARM64 Moto E32 test and to avoid shipping an unused x86_64 payload. A follow-up Actions run is rebuilding and inspecting the ABI and manifest before its APK is offered for device testing.
