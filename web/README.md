# web/ — Integración de Jellyfin Web

KiwaFish reutiliza **Jellyfin Web `v12.0`** (`upstream/jellyfin-web`, SHA `0e83c6a724b31f3e9b5a499244331a288c060a4a`, `version: 12.0.0`) sin duplicar sus archivos fuente dentro de este directorio.

- **Fuente real:** `upstream/jellyfin-web/` (obtenida vía `./scripts/fetch-upstream.sh`).
- **Artefacto esperado en etapas posteriores:** `dist/` generado con Node.js (`v22.24.0` disponible) y servido localmente por el motor embebido desde `webDir` (`127.0.0.1:8096`).
- **Licencia:** `GPL-2.0-or-later` según `upstream/jellyfin-web/package.json`.
