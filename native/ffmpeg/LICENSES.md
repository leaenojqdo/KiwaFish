# Licencias y avisos de FFmpeg / FFprobe en KiwaFish

## Fuente que compila el script actual

`native/ffmpeg/build-android.sh` descarga directamente **FFmpeg/FFmpeg** tag `n8.1.3`, commit `1041abdc962f4cc4f394aa8de9dc5236c0c3b9e7`. No compila el fork `jellyfin-ffmpeg` registrado como referencia histórica en `LOCK.json`.

### Perfil predeterminado

El script configura:

- `--disable-gpl`
- `--disable-nonfree`

En ese perfil, FFmpeg se distribuye bajo **LGPL-2.1-or-later**. Se incluye el texto en [../../LICENSES/LGPL-2.1-or-later.txt](../../LICENSES/LGPL-2.1-or-later.txt).

### Perfil opcional `--gpl`

La opción `--gpl` configura `--enable-gpl --disable-nonfree --enable-version3`. Por tanto, el perfil resultante debe tratarse como **GPL-3.0-or-later**, no como GPL-2.0. Se incluye el texto en [../../LICENSES/GPL-3.0-or-later.txt](../../LICENSES/GPL-3.0-or-later.txt).

El script mantiene `--disable-nonfree` en ambos perfiles. No debe distribuirse un binario construido con opciones `nonfree`.

## Condiciones de distribución

Cada APK que incluya `libffmpeg.so` o `libffprobe.so` debe acompañarse de la licencia correspondiente al perfil realmente compilado, el código fuente correspondiente de FFmpeg, los parches (si los hubiera), `LOCK.json` y el script de compilación. La configuración real debe comprobarse en el binario publicado mediante `ffmpeg -buildconf` y conservarse junto a los artefactos.

Los binarios FFmpeg de escritorio del host de desarrollo no forman parte del APK.
