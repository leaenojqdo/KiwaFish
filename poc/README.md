# KiwaFish — Prueba de concepto mínima (`poc/`)

Esta carpeta contiene **únicamente** los artefactos mínimos del spike de viabilidad. **No** es una aplicación Android, **no** genera un APK, **no** incluye firmas y **no** activa GitHub Actions.

> **Estado actual:**
> - `kestrel-bionic-probe/`: **NO compilado ni ejecutado todavía** (este entorno no tiene `.NET SDK`, Android NDK ni dispositivo/emulador ARM64).
> - `scripts/check_elf_android_compat.py`: script autónomo en Python 3 estándar (**sin dependencias externas**), listo para auditar cualquier `.so` o binario ELF64 ARM64.

---

## 1. `kestrel-bionic-probe/`

Objetivo del Gate 2 (ver `docs/ANDROID_FEASIBILITY.md`): demostrar que **Kestrel (`Microsoft.AspNetCore.App`)** puede arrancar sobre el runtime **`linux-bionic-arm64`** (`Microsoft.NETCore.App.Runtime.linux-bionic-arm64`), enlazar **solo** a `127.0.0.1:8096` y responder HTTP JSON en un dispositivo Android ARM64 real.

### Por qué no se compila como `net10.0-android`
Compilar directamente con `-r android-arm64` o `Microsoft.NET.Sdk.Android` falla con `NETSDK1082` porque Microsoft no publica `Microsoft.AspNetCore.App.Runtime.android-arm64`.

### Cómo ejecutarlo en **una única prueba controlada** (cuando se disponga de `.NET 10 SDK` + Android ARM64)
1. Compilar el IL portable (framework-dependent) en un host x64/arm64 con `.NET 10 SDK`:
   ```bash
   dotnet publish poc/kestrel-bionic-probe/KestrelProbe.csproj \
     -c Release \
     --no-self-contained \
     -o out/kestrel-probe
   ```
2. Ensamblar el directorio `DOTNET_ROOT` mínimo combinando:
   - Nativo y runtime base de `Microsoft.NETCore.App.Runtime.linux-bionic-arm64` (`libhostfxr.so`, `libcoreclr.so`, `libSystem.Native.so`, `dotnet` host si aplica).
   - Ensamblados IL gestionados de `Microsoft.AspNetCore.App` (`10.0.x`).
   - Verificar **todos** los `.so` resultantes antes de copiarlos al dispositivo:
     ```bash
     python3 poc/scripts/check_elf_android_compat.py out/dotnet-bionic/
     ```
3. En un dispositivo Android ARM64 de prueba (o dentro de `nativeLibraryDir` de una app mínima de prueba en fases posteriores):
   ```bash
   export DOTNET_ROOT="$PWD/dotnet-bionic"
   export DOTNET_EnableWriteXorExecute=0
   export DOTNET_TieredPGO=0
   export DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1
   export DOTNET_GCHeapHardLimit=0x10000000
   "$DOTNET_ROOT/dotnet" out/kestrel-probe/KestrelProbe.dll
   ```
4. Verificar desde el propio dispositivo:
   - `GET http://127.0.0.1:8096/healthz`
   - `GET http://127.0.0.1:8096/runtime-info`

> **Nota sobre `targetSdk >= 29`:** en una app Android real no se puede ejecutar `dotnet` desde `/data/data/<pkg>/files/` directamente por SELinux (`noexec`). Deberá residir en `nativeLibraryDir` (`lib*.so`) o invocarse vía `/system/bin/linker64`.

---

## 2. `scripts/check_elf_android_compat.py`

Inspecciona cabeceras ELF64 sin instalar herramientas externas (solo biblioteca estándar de Python 3):
- Arquitectura (`EM_AARCH64` / `arm64-v8a`).
- Intérprete (`PT_INTERP`): detecta `/system/bin/linker64` (Android Bionic) frente a `/lib/ld-linux-aarch64.so.1` (glibc).
- Dependencias dinámicas (`DT_NEEDED`): alerta sobre `libc.so.6`, `libm.so.6`, `libpthread.so.0`, `libdl.so.2`, `librt.so.1`, `ld-linux-aarch64.so.1`.
- Alineación de segmentos `PT_LOAD` (`p_align >= 16384`): requisito obligatorio de **páginas de 16 KB** en Android 15+/16.

Uso:
```bash
python3 poc/scripts/check_elf_android_compat.py ruta/a/libSkiaSharp.so ruta/a/binarios/
```
