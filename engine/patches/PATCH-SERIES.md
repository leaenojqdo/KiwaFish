# Jellyfin patch-series ledger

This is the maintenance map for the ordered upstream adaptation patches. Source of truth for execution order: `patches=(...)` in `scripts/apply-jellyfin-android-patches.sh`. The upstream source is `jellyfin/jellyfin` at `83d0d0e7f76e23e2e085c8ff67d28b772d35967d`, pinned in `upstream/LOCK.json`.

**Rules:** Never remove/reorder a patch by filename alone. Search all patches, scripts, tests, Android adapters and post-apply assertions for every symbol it provides/consumes. Validate each patch against the tree after all earlier patches, not only pristine upstream. Require hunk-count validation, non-overlap validation and sequential `git apply --check` plus apply.

`0001-decouple-aspnetcore-android.patch` is a legacy, intentionally unapplied v12.0/build-engine patch; the active net10 Android host uses app-local ASP.NET Core assemblies. `0010` and `0012` virtual-filesystem patches were retired and are absent. Do not reintroduce them without redesigning and auditing the current native remote identity/stream architecture.

| Patch | Purpose | Main upstream touchpoints / contracts |
|---|---|---|
| 0002 | Embedded server startup/lifecycle foundation. | `Jellyfin.Server/Program.cs`. |
| 0003 | Android-compatible setup-server configuration/template. | `Jellyfin.Server/ServerSetupApp/SetupServer.cs`. |
| 0004 | Embedded startup diagnostics. | `Jellyfin.Server/Program.cs`. |
| 0005 | Jellyfin identity/version must use Jellyfin assemblies, not Android host entry assembly. | `Jellyfin.Server/Program.cs`, `Emby.Server.Implementations/ApplicationHost.cs`, `Jellyfin.Server/Migrations/JellyfinMigrationService.cs`. |
| 0006 | Embedded host lifetime registration for main and setup hosts. | `Program.cs`, `ServerSetupApp/SetupServer.cs`; `EmbeddedHostLifetime`, `HostDefaults.ApplicationKey`. |
| 0007 | Coordinated stop of embedded setup server. | `SetupServer.cs`, `Program.cs`; `RequestStop`. |
| 0008 | Android FFprobe native library prefix mapping. | `MediaBrowser.MediaEncoding/Encoder/MediaEncoder.cs`. |
| 0009 | Native remote stream, Range and subtitle/file response hooks. | `SubtitleController.cs`, `FileStreamResponseHelpers.cs`, `EncodingUtils.cs`, `ProbeResultNormalizer.cs`; `ExternalStorageHooks`. |
| 0011 | Embedded Serilog assembly/configuration resolution. | `Jellyfin.Server/Helpers/StartupHelpers.cs`. |
| 0013 | Remote-media encoder diagnostics and bridge-token redaction. | `MediaEncoder.cs`; `RedactRemoteBridgeToken`. |
| 0014 | First-class remote folders, collections, metadata, media sources and provider behavior. | `Folder.cs`, `CollectionFolder.cs`, `EnvironmentController.cs`, `MediaSourceManager.cs`, `MetadataService.cs`, `ProbeProvider.cs`, `FFProbeVideoInfo.cs`, `AudioFileProber.cs`, `VideoImageProvider.cs`, `AudioImageProvider.cs`, `EmbeddedImageProvider.cs`, new `RemoteLibraryHooks.cs`. |
| 0015 | Remote library path validation and local/remote separation. | `EnvironmentController.cs`, `LibraryManager.cs`; `ValidateRemoteFolderPath`. |
| 0016 | Remote NFO sidecar discovery/materialization. | `RemoteLibraryHooks.cs`, `BaseVideoNfoProvider.cs`, `BaseNfoProvider.cs`; `GetRemoteNfoFile`, `MaterializeRemoteSidecar`. |
| 0017 | Remote artwork sidecars and mixed-folder filename matching. | `RemoteLibraryHooks.cs`, `LocalImageProvider.cs`; `GetRemoteImageFiles`, `GetRemoteFileNameWithoutExtension`, `IsRemoteItemInMixedFolder`. |
| 0018 | External subtitle discovery for remote media. | `MediaInfoResolver.cs`; remote directory enumeration and subtitle path mapping. |
| 0019 | Remote encoder input URL and HTTP protocol selection. | `MediaEncoder.cs`; `ResolveNativeInputUrl`, `GetInputPathArgument`, `MediaProtocol.Http`. |

## Dependency map

- 0002–0007 are a lifecycle chain. 0006 provides embedded lifetime types consumed by the host/setup server; 0007 coordinates stopping.
- 0008 and 0013 both modify `MediaEncoder.cs`; retain order and validate against the prior patch result.
- 0009 supplies `ExternalStorageHooks`, consumed by Android runtime and 0019.
- 0011 is startup assembly resolution.
- 0014 creates the core `RemoteLibraryHooks` contract and remote-library integration points.
- 0015 extends path validation introduced by 0014.
- 0016/0017 extend `RemoteLibraryHooks` with NFO/artwork callbacks used by the Android remote adapter.
- 0018 uses remote directory enumeration from the 0014 hook contract.
- 0019 extends encoder input behavior introduced by 0009 and follows earlier encoder changes.

## Regression note

The previous 0017 patch had overlapping old-side context in two adjacent `LocalImageProvider.cs` hunks: the helper-method hunk repeated the `GetFiles` declaration included by the next hunk. Git rejected it even though each context appeared in pristine upstream. The hunks are now merged. The contract tests now reject overlapping hunk ranges and ensure this ledger matches the apply order. The same checks run at the start of `kiwafish remote-check`, before any upstream patch is applied.
