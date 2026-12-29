# Parches de integración Android contra Jellyfin upstream

Los parches activos se aplican solo en el checkout efímero del submódulo pinned (`upstream/jellyfin`), en este orden:

1. `0002-embedded-host-lifecycle.patch` — wrapper de ciclo de vida para el `Program` upstream.
2. `0003-android-server-setup-template.patch` — ruta configurable del template de `SetupServer`.
3. `0004-embedded-startup-diagnostics.patch` — diagnóstico de excepciones de startup y cancelación del delay de error.
4. `0005-embedded-jellyfin-identity.patch` — identidad del ensamblado Jellyfin cuando el entry assembly real es el host Android.
5. `0006-android-host-lifetime.patch` — `IHostLifetime` no dependiente de `Console.CancelKeyPress` y `ApplicationKey` de Jellyfin.
6. `0007-stop-embedded-setup-server.patch` — parada del `SetupServer` y comprobaciones de cancelación durante startup/migraciones.
7. `0008-android-ffprobe-library-prefix.patch` — resuelve `libffmpeg.so` a `libffprobe.so` en Android.
8. `0009-android-virtual-filesystem-hooks.patch` — añade `MediaBrowser.Model.IO.ExternalStorageHooks` y los puntos de enlace del filesystem virtual para `IFileSystem`, FFmpeg/FFprobe, Direct Play, subtítulos y `ValidatePath` (sin dependencias Android en upstream).
9. `0010-virtual-library-path-validation.patch` — hace que `LibraryManager.AddVirtualFolder` y `AddMediaPathInternal` validen rutas virtuales con el mismo delegado de existencia virtual usado por `ValidatePath`; las rutas locales mantienen `IFileSystem.DirectoryExists`.
10. `0011-android-serilog-assembly-resolution.patch` — pasa a Serilog `ConfigurationReaderOptions` con los ensamblados de sinks/enrichers cargados explícitamente, evitando la detección automática mediante el `DependencyContext` del host Android.
11. `0012-jellyfin-unknown-file-length-contract.patch` — añade `FileSystemMetadata.LengthIsKnown` (por defecto `true`) y evita que Jellyfin persista un tamaño remoto desconocido como `item.Size = 0` o `-1`; los tamaños locales existentes no cambian.
12. `0013-jellyfin-remote-media-diagnostics.patch` — registra el resumen de FFprobe remoto (formato, duración, tamaño, códecs, resoluciones y pistas) en Information, conserva detalles técnicos en Debug, informa fallos de parseo y redacta el token del puente remoto antes de registrar argumentos o errores de extracción.

### Nota sobre `0001-decouple-aspnetcore-android.patch`

`0001-decouple-aspnetcore-android.patch` es un parche heredado de las etapas iniciales (`v12.0` / `scripts/build-engine-android.sh`) para desacoplar `Microsoft.AspNetCore.App` en compilaciones con `KiwaFishAndroid=true` / RID `android-*`. **No** se aplica en la compilación activa (`android-integrated-host.yml`), donde `Jellyfin.Server` se publica como `net10.0` con ensamblados app-local de `microsoft.aspnetcore.app.runtime.linux-arm64`.

La CI usa `scripts/apply-jellyfin-android-patches.sh` para comprobar los SHA de Server/Web desde `upstream/LOCK.json`, ejecutar `git apply --check` y aplicar los parches en secuencia. También verifica los símbolos críticos después de aplicarlos.

Los parches no se aplican ni se commitean dentro del submódulo upstream. Sus contextos se deben revalidar siempre que cambie cualquiera de los SHA fijados.
