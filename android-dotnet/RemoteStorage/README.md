# RemoteStorage module

This module is the KiwaSync transport/catalogue boundary for Jellyfin's first-class remote library integration. It does **not** emulate a local filesystem and does not use SAF document grants. The identity resolver reads the former `saf-roots.json` registry only to migrate saved `/kiwafish-saf/...` library locators; it does not open document URIs, query SAF, or request permissions.

## Components

- `RemoteMediaIdentity`: canonical opaque `kiwafish://remote/<serverId>/<base64url-relative-key>` identity. It contains no endpoint or credentials and is never a physical path. Existing `/kiwafish-remote/<serverId>/...` library roots are accepted only as migration input and upgraded/saved automatically during the first scan; new paths are never generated in that format.
- `RemoteMediaIdentityResolver`: resolves canonical identities and upgrades both historical `/kiwafish-remote` roots and `/kiwafish-saf` roots. For SAF-era roots it reads only the old registry/document ID; it never opens a SAF document or requests a grant.
- `RemotePlaybackSettings`: Direct Play/Direct Stream are available by default; remote transcoding is disabled until the user enables it in KiwaFish.
- `RemoteServerCatalog`: implements `IRemoteMediaCatalog` over KiwaSync's private IPC. It discovers sources, pages directory entries, reads metadata and opens seekable HTTP Range streams.
- `RemoteMediaLibraryAdapter`: converts catalogue entries into persisted Jellyfin `Movie`, `Audio` and `Folder` items with deterministic IDs; registers Jellyfin core hooks for `Folder`, `CollectionFolder`, metadata and media sources.
- `RemoteHttpRangeStream`: read-only HTTP Range stream with seek support, bounded reads, content-range validation and no redirects/cookies.
- `RemoteHttpBridge`: loopback-only token-protected HTTP endpoint for FFmpeg/FFprobe, which cannot consume the host's managed stream directly.
- `RemoteMediaStreamHooks`: connects the two minimal upstream stream hooks; it does not decorate `IFileSystem`.

## Jellyfin integration

- A remote library root is stored in `LibraryOptions.PathInfos` as an opaque identity. The native `CollectionFolder` enumerates it through the remote catalogue.
- Nested remote folders are enumerated by the `Folder` hook. Items are real Jellyfin entities and are persisted with stable IDs.
- Jellyfin's media-source manager receives a source whose `Path` is the opaque identity. Direct playback opens a Range stream; FFprobe/FFmpeg receive an ephemeral loopback URL.
- A library may contain multiple remote roots, but the first implementation rejects mixing local and remote roots in one library. Use separate Jellyfin libraries for local and remote locations.

## Security and failure semantics

- KiwaSync validates the calling UID and exact KiwaFish package before serving IPC.
- The server catalogue contains no credentials or endpoint URLs. `getEndpoint` returns one loopback endpoint and its Authorization header only when a stream is opened.
- Credentials remain in memory, are cleared when the Jellyfin host stops, and never enter a persisted identity, URL query or diagnostic log.
- Redirects are disabled and the remote endpoint must be HTTP on `127.0.0.1` or `::1`.
- Stopped configured servers remain visible as unavailable sources. Their I/O errors propagate to Jellyfin so a temporary outage is not interpreted as an empty library and persisted items are not removed.
- Remote sources are read-only. Jellyfin's local filesystem remains the unmodified upstream implementation.

## Validation status

The source adapter and upstream patches are published, and static contract checks cover catalogue identity, collection enumeration, media-source resolution and Range transport. A new Android build and device-level tests for scanning, metadata, persistence, seeking and transcoding are still required before calling the integration complete.
