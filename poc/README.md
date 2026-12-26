# KiwaFish — POC y artefactos exploratorios

Esta carpeta contiene artefactos de investigación anteriores. No representan todavía una prueba del motor Android nativo.

## Estado

- \`kestrel-bionic-probe/\`: **exploración archivada y descartada**. Fue creada para comprobar Kestrel sobre CoreCLR \`linux-bionic-arm64\`. Esa arquitectura no cumple los requisitos de KiwaFish y no debe compilarse, ampliarse ni utilizarse como base.
- \`scripts/check_elf_android_compat.py\`: herramienta genérica de inspección ELF escrita en Python estándar. Puede ser reutilizada o adaptada para auditar bibliotecas Android reales, pero los criterios anteriores de Bionic/Linux no validan por sí mismos compatibilidad Android.

## Siguiente POC válida

La próxima prueba debe ser una app Android nativa mínima, no un proceso Linux/Bionic. Debe demostrar de forma incremental:
1. servicio Android controlable y ciclo de vida;
2. host HTTP local accesible por loopback;
3. streaming, rangos HTTP, WebSockets y conexiones largas;
4. consumo de una biblioteca .NET o módulo del servidor que se pretenda reutilizar;
5. compatibilidad de dependencias nativas Android.

Antes de escribirla, resolver mediante auditoría qué runtime y stack HTTP son técnicamente viables en Android. No descargar toolchains grandes ni lanzar GitHub Actions hasta tener una prueba mínima definida y revisada.

La prueba no debe sustituir Jellyfin por endpoints propios ni reducir sus funciones. Su propósito es validar la infraestructura Android necesaria para portar el servidor real.