# engine/ — Adaptaciones Android del motor Jellyfin

Este directorio separa las adaptaciones específicas de Android del código upstream (`upstream/jellyfin/`) y de la aplicación Kotlin (`android/`).

## Estructura

- `adapters/` — Adaptadores administrados Android (SAF/`IFileSystem`, política Direct Play / transcodificación opt-in, red loopback por defecto, compatibilidad de plugins y contrato opcional Shizuku). En integración gradual; no sustituye los servicios upstream.
- `patches/` — Parches mínimos y reproducibles contra `upstream/jellyfin/` (para mantener upstream auditable y actualizable).

## Restricciones vigentes

- Sin CoreCLR `linux-bionic-arm64` como runtime externo Linux.
- Sin `proot`, `rootfs`, contenedores ni Fishbowl.
- Conservar APIs, controladores, bibliotecas y sistema de plugins upstream.
- El host Android principal de esta fase está en `android-dotnet/`; su compilación se realiza en GitHub Actions con .NET 10 y Android workload. El proyecto `android/` sigue siendo el prototipo Kotlin anterior.
