# native/ — Dependencias nativas Android

Este directorio agrupa la configuración y metadatos de las dependencias nativas que se integrarán en el APK en etapas posteriores (sin binarios Linux/glibc ni `linux-bionic-arm64`).

Ver `DEPS_MATRIX.json` para las versiones exactas detectadas en `upstream/jellyfin/Directory.Packages.props` (`v12.0`).

- **FFmpeg / FFprobe ARM64:** requeridos para análisis multimedia (`ffprobe`), extracción de subtítulos, imágenes/trickplay, remuxing y transcodificación opcional (desactivada por defecto). Requiere Android NDK (no disponible en este entorno).
- **SQLite / SkiaSharp / HarfBuzz:** se emparejarán con sus paquetes nativos Android oficiales (ej. `SQLitePCLRaw.lib.e_sqlite3.android`, `SkiaSharp.NativeAssets.Android`, `HarfBuzzSharp.NativeAssets.Android`) en etapas posteriores.
