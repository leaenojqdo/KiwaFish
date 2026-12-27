# engine/ — Adaptaciones Android del motor Jellyfin

Este directorio separa las adaptaciones específicas de Android del código upstream (`upstream/jellyfin/`) y de la aplicación Kotlin (`android/`).

## Estructura

- `adapters/` — Adaptadores administrados Android (SAF/`IFileSystem`, política Direct Play / transcodificación opt-in, red loopback por defecto, compatibilidad de plugins y contrato opcional Shizuku). Reservado para Etapa 2+.
- `patches/` — Parches mínimos y reproducibles contra `upstream/jellyfin/` (para mantener upstream auditable y actualizable).

## Restricciones vigentes

- Sin CoreCLR `linux-bionic-arm64` como runtime externo Linux.
- Sin `proot`, `rootfs`, contenedores ni Fishbowl.
- Conservar APIs, controladores, bibliotecas y sistema de plugins upstream.
- Requiere `.NET SDK 10.x` (no instalado por defecto en el entorno actual) para compilar proyectos C# en etapas posteriores.
