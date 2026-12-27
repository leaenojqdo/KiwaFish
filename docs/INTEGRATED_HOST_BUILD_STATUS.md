# KiwaFish — auditoría y estado del host Android integrado

**Actualizado:** 2026-12-27  
**Rama:** work/dotnet11-jellyfin-integration  
**Upstream:** Jellyfin Server/Web 12.4, SHA fijados en upstream/LOCK.json  
**Estado:** experimento de integración; no hay APK completo de Jellyfin validado.

## 1. Qué está probado y qué no

| Capa | Estado | Evidencia / límite |
|---|---|---|
| Runtime .NET Android + Mono | Compilación PoC confirmada | No implica que el grafo Jellyfin completo sea compatible |
| Kestrel en Android 11/API 30 | Verificado por separado | HTTP loopback, Range 206, WebSocket echo; PoC independiente, no Jellyfin |
| Jellyfin Server 12.4 upstream | SHA fijado | No ha completado todavía el publish integrado |
| Jellyfin Web 12.4 | SHA fijado | Build de producción aún no superado en el workflow integrado |
| Parches de ciclo de vida/hosting | Revisión estática exacta completada; CI pendiente | Los 19 hunks de 0002–0007 se contrastaron secuencialmente contra los archivos del SHA fijado y cada contexto encontró una única coincidencia; la próxima run debe confirmar `git apply` real |
| APK ARM64 con servidor real | No generado | No hay artefacto que instalar |
| Wizard de primera ejecución | No validado | Gate posterior a APK y arranque real |
| SAF, FFmpeg, plugins y LAN | Pendientes | No forman parte de la aceptación de este primer build |

## 2. Historial de los últimos bloqueos de Actions

- **Run #10 (52123685568):** el publish de Jellyfin Server se detuvo por CA1860 promovido a error en el .editorconfig upstream. Se añadió una relajación limitada a ese diagnóstico en el checkout efímero.
- **Run #11 (52128451043):** el paso de preflight detectó un parche unificado mal formado (0004).
- **Run #12 (52129158272):** los parches de ciclo de vida y setup anteriores pasaron, pero 0005-embedded-jellyfin-identity.patch no encontró el contexto de dos modificaciones: la versión del ensamblado en Program.cs y ApplicationProductName en ApplicationHost.cs.

No se debe confundir la corrección de estos fallos de preparación con una compilación exitosa. Ninguno de esos tres runs produjo APK.

## 3. Cambios correctivos aplicados tras el run #12

- Rebasados los parches 0005 y 0007 sobre el código de Jellyfin 12.4, con contexto estable y la documentación XML de StopAsync preservada.
- Run #14 confirmó que la clase EmbeddedHostLifetime queda a nivel de namespace; SetupServer ahora la referencia con el nombre cualificado correcto. El registro de cancelación se libera con DisposeAsync para satisfacer CA1849.
- Los 19 hunks de los seis parches se simularon en secuencia contra los cuatro archivos upstream exactos: todos tienen recuentos válidos y una coincidencia única. Esto es una comprobación estática; la próxima run aún debe confirmar `git apply --check` en el checkout real.
- Añadido scripts/apply-jellyfin-android-patches.sh: comprueba el SHA Server contra el lockfile, aplica 0002–0007 de uno en uno, y verifica los símbolos críticos tras la aplicación.
- El workflow ejecuta el preflight antes de instalar el workload Android. Run #14 confirmó el preflight real y ya está en el build de Jellyfin Web.
- README, procedencia y documentos históricos actualizados para dejar de describir el estado anterior de v12.0 como si fuera el baseline actual.
- Se añadió un control para rechazar SQLitePCLRaw anterior a 2.1.12 por la vulnerabilidad CVE-2025-6965.

## 4. Contrato del host Android actual

- Proyecto: android-dotnet/KiwaFish.AndroidHost.csproj.
- Target: net10.0-android, Mono, android-arm64, min API 30, target API 33.
- El host Android ejecuta el Program.Main real de Jellyfin mediante RunEmbeddedAsync; no recrea sus controladores ni endpoints.
- El paquete ASP.NET Core Linux ARM64 se usa solo como fuente de assemblies administrados app-local. No se copian bibliotecas Linux nativas.
- Las bibliotecas nativas se recogen separadamente para Android ARM64 (SkiaSharp, HarfBuzzSharp, SQLite y PDFium) y deben superar auditoría ELF y comprobación dentro del APK.
- Los recursos Web y de setup se empaquetan como Android Assets y se extraen a almacenamiento privado. El assembly store de Mono se desactiva temporalmente para que el APK contenga `assemblies/jellyfin.dll` como entrada verificable individual.
- El primer host escucha solo en loopback. No hay exposición LAN en esta fase.
- La UI C# mínima de android-dotnet/ es una carcasa experimental; no es todavía la UI Kotlin definitiva.

## 5. Riesgos que siguen abiertos después de corregir los parches

1. **Aplicación real de parches:** solo la ejecución de preflight contra el submódulo exacto puede demostrar que todos los contextos coinciden. No inferirlo de recuentos de líneas.
2. **Restore/publish de Jellyfin:** analyzers, versiones de paquetes, referencias ASP.NET Core y targets de publish pueden revelar nuevos errores una vez superado el preflight.
3. **Carga de assemblies en Mono Android:** compilar el APK no garantiza que el resolver cargue el grafo ASP.NET Core/Jellyfin al ejecutar.
4. **Dependencias nativas:** verificar que las versiones Android corresponden a las versiones resueltas en jellyfin.deps.json, que las rutas ABI se detectan correctamente y que no falta ninguna dependencia ELF.
5. **Contenido estático:** confirmar que ServerSetupApp/index.mstemplate.html, wwwroot y todo jellyfin-web/dist aparecen en el APK y se extraen correctamente.
6. **Arranque y apagado:** probar el host Setup, migraciones, Kestrel principal, cancelación durante cada fase, liberación SQLite y reinicio.
7. **Identidad del ensamblado:** el entry assembly del APK es KiwaFish, no Jellyfin; todos los usos relevantes de Assembly.GetEntryAssembly() deben revisarse contra el código fijado.
8. **Almacenamiento de assemblies:** se desactivó `AndroidUseAssemblyStore`/compresión para verificar el DLL real por nombre; la próxima run debe confirmar que el workload respeta esa configuración.\n9. **Firma y actualizaciones:** el build usa firma temporal de CI; no es todavía una clave persistente de producción y puede no permitir actualización in-place entre APK.
10. **Compatibilidad del dispositivo:** Android 11/API 30 es objetivo empírico; la matriz oficial de soporte .NET no equivale al mínimo técnico de API.
11. **Funciones fuera del primer gate:** SAF real, FFmpeg/FFprobe Android, carga de plugins, LAN, servicio resistente a presión de memoria y UI Kotlin integrada.

## 6. Orden de aceptación para la próxima ejecución

1. Checkout de submódulos y verificación de SHA.
2. Aplicación secuencial de los seis parches y comprobaciones posteriores.
3. Instalación de workload Android y Node.
4. Build de Jellyfin Web 12.4.
5. Publish de Jellyfin Server net10.0.
6. Incorporación de assemblies ASP.NET Core administrados.
7. Descarga y auditoría de nativos Android ARM64.
8. Build del host Android.
9. Inspección del APK: firma, ABI, assets Web/setup, assemblies y bibliotecas nativas.
10. Subida del APK como artefacto.

Solo después de los diez pasos se debe instalar en el Moto E32 y validar /health, wizard real, creación de usuario, persistencia y apagado. Un APK compilado no es todavía un servidor Jellyfin funcional.

## 7. Regla de cambios

La integración se mantiene en la rama de trabajo y en una PR draft. No modificar main, no fusionar la PR y no reemplazar Jellyfin por endpoints simulados. Cada run nuevo debe seguir a una revisión estática de su causa raíz y de los siguientes gates previsibles.
