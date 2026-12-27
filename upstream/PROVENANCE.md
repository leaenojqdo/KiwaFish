# Procedencia y licencias upstream

| Componente | Repositorio | Tag | Commit SHA | Licencia declarada |
|---|---|---|---|---|
| Jellyfin Server | `https://github.com/jellyfin/jellyfin` | `v12.0` | `6c073e19ddf604b2369c638716164fdab4c952dc` | `LICENSE` raíz: GNU GPL v2 (June 1991); `.csproj` revisados (`MediaBrowser.Model`, `MediaBrowser.Common`): `GPL-3.0-only` |
| Jellyfin Web | `https://github.com/jellyfin/jellyfin-web` | `v12.0` | `0e83c6a724b31f3e9b5a499244331a288c060a4a` | `package.json`: `GPL-2.0-or-later` (`version: "12.0.0"`) |

## Nota sobre versión solicitada

Los repositorios oficiales de Jellyfin 12 no publican el tag `v12.0.0`; la línea base `12.0.0` se publica bajo el tag **`v12.0`** en ambos repositorios (verificado con `git ls-remote --tags`). No se sustituyó por `v12.4`.

## Reproducibilidad

Las copias de trabajo `upstream/jellyfin/` y `upstream/jellyfin-web/` están ignoradas en `.gitignore` para evitar duplicar miles de archivos upstream en el repositorio de KiwaFish. Para recuperarlas y verificar sus SHAs:

```bash
./scripts/fetch-upstream.sh
```
