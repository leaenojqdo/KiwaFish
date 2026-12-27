# Licencias y avisos de FFmpeg / jellyfin-ffmpeg en KiwaFish

## 1. Procedencia fijada

- **jellyfin/jellyfin-ffmpeg:** tag `v8.1.3-2`, commit `7250de8375a4959ac1c25c139ce9789fdac199fb` (pareado con Jellyfin `v12.0`).
- **FFmpeg/FFmpeg upstream:** tag `n8.1.3`, commit `1041abdc962f4cc4f394aa8de9dc5236c0c3b9e7` (objeto de tag `23151b11c75aa44d9ab8db796a53c76acf00f6c0`).

## 2. Licencias aplicables

| Componente | Licencia | Condiciones clave |
| --- | --- | --- |
| FFmpeg core (perfil por defecto de `build-android.sh`) | **LGPL v2.1 o posterior** (`COPYING.LGPLv2.1`) | Permite distribución con código fuente correspondiente, aviso de copyright y conservación de scripts de compilación. |
| FFmpeg con `--gpl` (si se añaden `libx264`/`libx265`, etc.) | **GPL v2/v3** (`COPYING.GPLv2`, `COPYING.GPLv3`) | Compatible con Jellyfin (`GPL-2.0` / `GPL-3.0`). **Nunca** activar `--enable-nonfree` en APK distribuibles. |
| `jellyfin-ffmpeg` | **GPL v3** (`LICENSE.md`, `COPYING.GPLv3`) | Requiere distribución del código fuente modificado y parches aplicados junto con las instrucciones de compilación. |
| Bibliotecas externas opcionales (cuando se compilen) | `libdav1d` (BSD-2), `libopus` (BSD-3), `libass` (ISC), `libvorbis` (BSD-3), `libvpx` (BSD-3), `libx264`/`libx265` (GPL-2+) | Deben conservarse los textos de licencia y configuración exacta de `ffmpeg -version` dentro del APK (`assets/licenses/`). |

## 3. Obligación de oferta de código fuente y reproducibilidad

- Cada APK publicado que incluya `libffmpeg.so` y `libffprobe.so` debe publicar en el repositorio el commit exacto de FFmpeg, los parches utilizados, `native/ffmpeg/LOCK.json` y `native/ffmpeg/build-android.sh`.
- Los binarios Linux de escritorio (`/usr/bin/ffmpeg`, `/usr/bin/ffprobe`) se usan **exclusivamente** para pruebas en el host de desarrollo y **nunca** se incluyen en el APK de KiwaFish.
