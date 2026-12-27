# Procedencia y licencias upstream

| Componente | Repositorio | Tag | Commit SHA | Licencia declarada |
|---|---|---|---|---|
| Jellyfin Server | `https://github.com/jellyfin/jellyfin` | `v12.4` | `83d0d0e7f76e23e2e085c8ff67d28b772d35967d` | Archivo raíz `LICENSE` del commit fijado; conservar avisos y revisar licencias de dependencias empaquetadas |
| Jellyfin Web | `https://github.com/jellyfin/jellyfin-web` | `v12.4` | `0a580ce8df89282dfd120b6d5efb8e106da23bd5` | `package.json`: GPL-2.0-or-later |

## Línea base vigente

La versión vigente de esta rama es Jellyfin Server/Web 12.4. Los SHA anteriores coinciden con `upstream/LOCK.json` y los gitlinks de los submódulos. Las referencias históricas a v12.0 en `docs/STAGE3_STATUS.md` a `docs/STAGE6_STATUS.md` describen experimentos anteriores y no son la línea base de la integración actual.

## Reproducibilidad

Las fuentes upstream se conservan como submódulos fijados por commit. Para recuperarlas y verificar sus SHA:

```bash
git submodule sync --recursive
git submodule update --init --recursive
```

La CI debe verificar los SHA antes de aplicar cualquier parche. Los parches de Android se aplican únicamente al checkout efímero del submódulo durante el build; no modifican el commit upstream ni sus tags.
