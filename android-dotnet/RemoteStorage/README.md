# RemoteStorage module

This module replaces the former SAF-backed storage path in KiwaFish.

## Boundaries

- `RemoteServerCatalog`: private IPC with KiwaSync, configured server discovery, path validation, metadata lookup and on-demand endpoint credentials.
- `RemoteHttpRangeStream`: read-only HTTP Range stream with seek support, bounded reads, content-range validation and no redirects/cookies.
- `RemoteHttpBridge`: loopback-only token-protected HTTP endpoint for FFmpeg/FFprobe.
- `RemoteAwareFileSystem`: the only Jellyfin-specific adapter; it maps stable virtual paths to the module's catalog and streams.

The first three components do not reference Jellyfin APIs. Upstream Jellyfin changes should normally require adapting only `RemoteAwareFileSystem` and the small patches under `engine/patches`.

## Security and failure semantics

- KiwaSync validates the calling UID and exact KiwaFish package before serving IPC.
- The server catalog contains no credentials or endpoint URLs. `getEndpoint` returns one loopback endpoint and its Authorization header only when a file is opened.
- Credentials remain in memory, are cleared when the Jellyfin host stops, and never enter a URL, FFmpeg argument or diagnostic log.
- Redirects are disabled and the remote endpoint must be HTTP on `127.0.0.1` or `::1`.
- Stopped configured servers remain visible as unavailable roots. Their I/O errors propagate to Jellyfin so a temporary outage is not interpreted as an empty directory.
- The filesystem is read-only. Local Jellyfin paths continue through the original upstream filesystem implementation.

No SAF URI, persisted document grant, FUSE mount or rclone mount is used by KiwaFish.
