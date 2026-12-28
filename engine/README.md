# engine/ — parches upstream activos y prototipos históricos

## Activo

- `patches/`: parches mínimos y reproducibles aplicados al submódulo Jellyfin 12.4 por `scripts/apply-jellyfin-android-patches.sh`. Estos forman parte del host Android real.

## Histórico / no conectado al APK

Los proyectos `KiwaFish.Engine.Host`, `KiwaFish.Engine.Tests`, `KiwaFish.AspNetCore.Abstractions` y `adapters/`, junto con la antigua aplicación Gradle/Kotlin de `android/`, pertenecen a una arquitectura experimental anterior. No se compilan en el APK actual ni se inyectan en el contenedor DI del Jellyfin upstream que arranca en el teléfono.

No añadir nuevas funciones allí como si estuvieran activas. Si una idea o algoritmo sigue siendo útil, portarlo a `android-dotnet/` o a un parche upstream pequeño y verificable, con pruebas en el proyecto que realmente genera el APK.

## Regla de arquitectura

KiwaFish tiene un único host Android: `android-dotnet/KiwaFish.AndroidHost.csproj`. Jellyfin upstream sigue siendo el servidor, sus servicios y endpoints. Las adaptaciones Android no deben crear un segundo motor ni reemplazar las rutas y funciones originales de Jellyfin.
