# Parches de integración Android contra Jellyfin upstream

Los parches activos se aplican solo en el checkout efímero del submódulo pinned (`upstream/jellyfin`), en este orden:

1. `0002-embedded-host-lifecycle.patch` — wrapper de ciclo de vida para el `Program` upstream.
2. `0003-android-server-setup-template.patch` — ruta configurable del template de `SetupServer`.
3. `0004-embedded-startup-diagnostics.patch` — diagnóstico de excepciones de startup y cancelación del delay de error.
4. `0005-embedded-jellyfin-identity.patch` — identidad del ensamblado Jellyfin cuando el entry assembly real es el host Android.
5. `0006-android-host-lifetime.patch` — `IHostLifetime` no dependiente de `Console.CancelKeyPress` y `ApplicationKey` de Jellyfin.
6. `0007-stop-embedded-setup-server.patch` — parada del `SetupServer` y comprobaciones de cancelación durante startup/migraciones.
7. `0008-android-ffprobe-library-prefix.patch` — resuelve `libffmpeg.so` a `libffprobe.so` en Android.
8. `0009-android-saf-hooks.patch` — añade `MediaBrowser.Model.IO.ExternalStorageHooks` y los puntos de enlace SAF para `IFileSystem`, FFmpeg/FFprobe, Direct Play, subtítulos y `ValidatePath` (sin dependencias Android en upstream).
9. `0010-saf-library-path-validation.patch` — hace que `LibraryManager.AddVirtualFolder` y `AddMediaPathInternal` validen las rutas multimedia mediante `IFileSystem.DirectoryExists`, respetando el proveedor SAF decorado en lugar de llamar directamente a `Directory.Exists`. Las rutas locales mantienen el comportamiento normal.

### Nota sobre `0001-decouple-aspnetcore-android.patch`

`0001-decouple-aspnetcore-android.patch` es un parche heredado de las etapas iniciales (`v12.0` / `scripts/build-engine-android.sh`) para desacoplar `Microsoft.AspNetCore.App` en compilaciones con `KiwaFishAndroid=true` / RID `android-*`. **No** se aplica en la compilación activa (`android-integrated-host.yml`), donde `Jellyfin.Server` se publica como `net10.0` con ensamblados app-local de `microsoft.aspnetcore.app.runtime.linux-arm64`.

La CI usa `scripts/apply-jellyfin-android-patches.sh` para comprobar los SHA de Server/Web desde `upstream/LOCK.json`, ejecutar `git apply --check` y aplicar los parches en secuencia. También verifica los símbolos críticos después de aplicarlos.

Los parches no se aplican ni se commitean dentro del submódulo upstream. Sus contextos se deben revalidar siempre que cambie cualquiera de los SHA fijados.
