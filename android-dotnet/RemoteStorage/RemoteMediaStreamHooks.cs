using Android.Content;
using MediaBrowser.Model.IO;

namespace KiwaFish.AndroidHost;

/// <summary>
/// Installs only the two stream-boundary hooks Jellyfin needs for opaque remote
/// identities. It does not decorate IFileSystem or expose remote paths as folders.
/// </summary>
internal static class RemoteMediaStreamHooks
{
    public static void Uninstall()
    {
        ExternalStorageHooks.ResolveNativeInputUrl = null;
        ExternalStorageHooks.OpenReadStream = null;
    }

    public static void Install(Context context, IRemoteMediaCatalog catalog, RemoteHttpBridge bridge, RemoteMediaIdentityResolver identityResolver)
    {
        ExternalStorageHooks.ResolveNativeInputUrl = path =>
        {
            if (!identityResolver.TryParse(path, out var identity) || identity.RelativePath.Length == 0)
                return null;

            KiwaFishDiagnostics.Append(context, $"REMOTE NATIVE INPUT resolved source={identity.ServerId} mode=loopback-range");
            return bridge.BuildPlaybackUrl(identity.ServerId, identity.RelativePath);
        };

        ExternalStorageHooks.OpenReadStream = path =>
        {
            if (!identityResolver.TryParse(path, out var identity) || identity.RelativePath.Length == 0)
                return null;

            return catalog.OpenRead(identity);
        };

        KiwaFishDiagnostics.Append(context, "REMOTE STREAM: opaque identity Range hooks installed; no filesystem decorator.");
    }
}
