# Parches de integración Android contra Jellyfin upstream

Los parches activos se aplican únicamente al checkout efímero del Jellyfin fijado por SHA en `upstream/LOCK.json`. El orden de aplicación está definido en `scripts/apply-jellyfin-android-patches.sh`. Los parches antiguos `0010` (filesystem virtual) y `0012` (tamaño desconocido del filesystem virtual) fueron retirados.

1. `0002-embedded-host-lifecycle.patch` — wrapper de ciclo de vida para el `Program` upstream.
2. `0003-android-server-setup-template.patch` — ruta configurable del template de `SetupServer`.
3. `0004-embedded-startup-diagnostics.patch` — diagnóstico de excepciones de startup y cancelación del delay de error.
4. `0005-embedded-jellyfin-identity.patch` — identidad del ensamblado Jellyfin cuando el entry assembly real es el host Android.
5. `0006-android-host-lifetime.patch` — `IHostLifetime` no dependiente de `Console.CancelKeyPress` y `ApplicationKey` de Jellyfin.
6. `0007-stop-embedded-setup-server.patch` — parada del `SetupServer` y comprobaciones de cancelación durante startup/migraciones.
7. `0008-android-ffprobe-library-prefix.patch` — resuelve `libffmpeg.so` a `libffprobe.so` en Android.
8. `0009-android-remote-stream-hooks.patch` — añade únicamente dos límites de stream: resolver una identidad remota a URL HTTP Range para FFmpeg/FFprobe y abrir un stream seekable para respuestas directas/subtítulos. No modifica `IFileSystem` ni `ApplicationHost`.
9. `0011-android-serilog-assembly-resolution.patch` — pasa a Serilog `ConfigurationReaderOptions` con los ensamblados de sinks/enrichers cargados explícitamente, evitando la detección automática mediante el `DependencyContext` del host Android.
10. `0013-jellyfin-remote-media-diagnostics.patch` — registra resultados técnicos de FFprobe remoto y redacta el token del puente antes de registrar argumentos o errores.
11. `0014-first-class-remote-library-hooks.patch` — integra el catálogo remoto en `Folder` y `CollectionFolder`, crea elementos Jellyfin persistibles, conecta fuentes de reproducción, permite FFprobe durante el primer escaneo, normaliza el protocolo de entrada para que el hook de stream reciba vídeo/audio remotos y habilita capturas de vídeo y arte incrustado de audio; evita que el metadata service trate identidades remotas como rutas locales y exige opt-in del host para permitir transcodificación remota.
12. `0015-remote-library-path-validation.patch` — valida roots remotos mediante el catálogo, evita shortcuts/sincronización de ubicaciones locales y rechaza mezclar roots locales y remotos en una misma biblioteca.
13. `0016-remote-nfo-sidecar-support.patch` — expone NFO remotos al parser Kodi de Jellyfin mediante materialización acotada en caché privada.
14. `0017-remote-image-sidecars.patch` — descubre artwork remoto, conserva el nombre base real del medio y distingue carpetas mixtas de carpetas dedicadas.
15. `0018-remote-external-subtitles.patch` — enumera subtítulos externos remotos y mapea sus rutas al catálogo KiwaSync.
16. `0019-remote-media-encoder-inputs.patch` — resuelve identidades opacas a URL Range local para FFmpeg/FFprobe y selecciona protocolo HTTP.

El inventario de responsabilidades, archivos tocados, dependencias y reglas de mantenimiento está en [`PATCH-SERIES.md`](PATCH-SERIES.md). El script de adaptación por SHA aplica la misma serie completa que la compilación y el preflight.

## Arquitectura resultante

- KiwaSync conserva el catálogo, los servidores HTTP/WebDAV, las credenciales y el transporte Range.
- KiwaFish asigna a cada elemento una identidad opaca `kiwafish://remote/...`; no crea una carpeta local ficticia ni depende de SAF.
- Jellyfin enumera los roots desde `CollectionFolder` y persiste elementos `Movie`, `Audio` y `Folder` con IDs deterministas.
- Direct Play y Direct Stream quedan disponibles por defecto; la transcodificación remota solo se permite si el usuario activa la opción de KiwaFish. La reproducción directa abre el stream remoto Range. FFprobe y FFmpeg reciben una URL loopback efímera mediante el hook de entrada nativa.
- Los locators `/kiwafish-remote/...` y `/kiwafish-saf/...` anteriores se migran al identificador opaco cuando puede recuperarse su identidad; el registro SAF se lee solo para esa migración y nunca se usa para abrir contenido. Los fallos de IPC/servidor remoto se propagan como errores de I/O para que una caída temporal no se interprete como una biblioteca vacía y no borre elementos persistidos.

### Nota sobre `0001-decouple-aspnetcore-android.patch`

`0001-decouple-aspnetcore-android.patch` es un parche heredado de las etapas iniciales (`v12.0` / `scripts/build-engine-android.sh`) para desacoplar `Microsoft.AspNetCore.App` en compilaciones con `KiwaFishAndroid=true` / RID `android-*`. **No** se aplica en la compilación activa (`android-integrated-host.yml`), donde `Jellyfin.Server` se publica como `net10.0` con ensamblados app-local de `microsoft.aspnetcore.app.runtime.linux-arm64`.

La CI usa `scripts/apply-jellyfin-android-patches.sh` para comprobar los SHA de Server/Web desde `upstream/LOCK.json`, ejecutar `git apply --check` y aplicar los parches en secuencia. También verifica los símbolos críticos después de aplicarlos.

Para preparar una actualización de Jellyfin sin rehacer los cambios a mano, `scripts/adapt-jellyfin-patches-by-sha.sh <target-sha>` aplica la serie actual sobre el SHA base fijado, construye un diff consolidado con índices Git reales e intenta trasladarlo al SHA candidato mediante `git apply --3way`. Si los contratos semánticos y la ausencia del filesystem virtual se mantienen, genera un parche adaptado en `upstream/`; si hay conflictos o cambian contratos internos, falla sin tocar `upstream/LOCK.json` ni el checkout original. La promoción del nuevo SHA sigue separada de la adaptación para no cambiar la versión activa sin una compilación posterior.

Los parches no se aplican ni se commitean dentro del submódulo upstream. Sus contextos se deben revalidar siempre que cambie cualquiera de los SHA fijados.
