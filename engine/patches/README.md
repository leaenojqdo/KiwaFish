# Parches de integración Android contra Jellyfin upstream

Los parches se aplican solo en el checkout efímero del submódulo pinned, en este orden:

1. 0002 — wrapper de ciclo de vida para el Program upstream.
2. 0003 — ruta configurable del template de SetupServer.
3. 0004 — diagnóstico de excepciones de startup y cancelación del delay de error.
4. 0005 — identidad del ensamblado Jellyfin cuando el entry assembly real es el host Android.
5. 0006 — IHostLifetime no dependiente de Console.CancelKeyPress y ApplicationKey de Jellyfin.
6. 0007 — parada del SetupServer y comprobaciones de cancelación durante startup/migraciones.

La CI usa scripts/apply-jellyfin-android-patches.sh para comprobar los SHA de Server/Web desde upstream/LOCK.json, ejecutar git apply --check y aplicar los parches en secuencia. También verifica los símbolos críticos después de aplicarlos.

Los parches no se aplican ni se commitean dentro del submódulo upstream. Sus contextos se deben revalidar siempre que cambie cualquiera de los SHA fijados.
