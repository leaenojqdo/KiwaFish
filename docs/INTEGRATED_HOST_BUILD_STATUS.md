# KiwaFish — estado del host Android integrado

**Baseline:** Jellyfin Server/Web 12.4  
**Host activo:** `android-dotnet/KiwaFish.AndroidHost.csproj`  
**Workflow de APK:** `.github/workflows/android-integrated-host.yml`  
**Dispositivo de validación:** Motorola Moto E32, Android 11 / API 30

## Estado real

| Área | Estado | Evidencia / límite |
|---|---|---|
| APK .NET Android + Mono ARM64 | Compilado e instalado | Run integrado #34; APK 0.2.1-android-host. |
| Jellyfin Server upstream | Arranque comprobado en dispositivo | Responde en loopback; faltan pruebas de aceptación funcional completas. |
| Jellyfin Web 12.4 | Servido en dispositivo | Se abrió el asistente inicial desde el navegador del teléfono. |
| API HTTP Jellyfin | Comprobada | Solicitudes locales a endpoints de configuración devolvieron HTTP 200. |
| FFmpeg / FFprobe Android | Ejecución comprobada | Ambos binarios ARM64 ejecutaron `-version` en Android 11. |
| Persistencia y apagado | Parcial | Se observó cierre ordenado; falta matriz de reinicio/recuperación. |
| Bibliotecas locales normales | Pendiente de aceptación | No declarar completas sin crear, escanear y reproducir bibliotecas. |
| KiwaSync HTTP/WebDAV | Integración fuente conectada; build pendiente | IPC privado desde KiwaSync, catálogo virtual, metadatos, Range y puente loopback. Requiere APK actualizado de KiwaSync y validación real. |
| LAN | Deshabilitado intencionalmente | El runtime fuerza loopback en cada inicio. |
| Plugins / Direct Play / transcodificación | Pendiente de validación | No inferir compatibilidad completa por el hecho de arrancar. |

## Ruta única

La aplicación que genera el workflow es `android-dotnet/`. La antigua aplicación Gradle/Kotlin y `engine/adapters` no forman parte del APK ni controlan Jellyfin. No desarrollar funciones nuevas en esa ruta paralela. Los parches de `engine/patches` sí son activos porque se aplican al submódulo Jellyfin en CI.

## Próximos gates

1. Probar creación, persistencia, edición y escaneo de bibliotecas con rutas normales de Jellyfin.
2. Validar reproducción Direct Play y el comportamiento de FFmpeg/FFprobe con archivos locales.
3. Compilar e instalar también la versión actualizada de KiwaSync, que incorpora el proveedor IPC privado.
4. Probar bibliotecas remotas HTTP y WebDAV con autenticación, subcarpetas, nombres Unicode, FFprobe, Direct Play y seek.
5. Detener/reactivar KiwaSync y comprobar que las bibliotecas no se interpretan como vacías ni se pierden.
6. Habilitar LAN mediante configuración del runtime upstream, no mediante el prototipo Kotlin.
7. Validar plugins, subtítulos, transcodificación y reinicio.

Una compilación correcta o un endpoint `/health` disponible no equivalen a Jellyfin completamente funcional.
