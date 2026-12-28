# Prototipos históricos — no conectados al host activo

Los adaptadores de este directorio fueron desarrollados para una arquitectura Kotlin/.NET experimental anterior. No se compilan en el APK actual ni están registrados en el contenedor DI del Jellyfin upstream que ejecuta `android-dotnet/KiwaFish.AndroidHost.csproj`.

No utilizarlos como prueba de que SAF, bibliotecas, plugins, autenticación o hosting ya funcionan en el producto. Las funciones que se decida conservar deben portarse al host .NET Android activo y probarse contra el servidor real. El host activo y la única ruta de APK están documentados en `docs/ANDROID_DOTNET_HOST_BRIDGE.md`.
