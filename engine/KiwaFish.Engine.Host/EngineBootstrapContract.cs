using System.Text.Json.Serialization;
using KiwaFish.Android.Adapters.Hosting;
using KiwaFish.Android.Adapters.Persistence;

namespace KiwaFish.Engine.Host;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum KiwaFishEngineState
{
    Stopped,
    Initializing,
    ReadyPendingHttpHost,
    Stopping,
    Faulted,
}

public sealed record KiwaFishEngineConfig(
    string DataDir,
    string CacheDir,
    string ConfigDir,
    string LogDir,
    string WebDir,
    string? FfmpegPath = null,
    bool BindLan = false,
    int HttpPort = 8096,
    string BaseUrl = "",
    bool AllowVideoTranscoding = false,
    bool AllowAudioTranscoding = false,
    bool AllowRemuxing = true,
    int MaxEncodingThreads = 2,
    string? AndroidNativeLibDir = null,
    bool AllowHostFfmpegFallback = false)
{
    public string BindAddress => BindLan ? "0.0.0.0" : "127.0.0.1";
}

public sealed record KiwaFishLibraryRoot(
    string Id,
    string DisplayName,
    string PathOrUri,
    bool IsSafUri,
    bool HasPersistentPermission,
    bool IsVirtualProvider = false);

public sealed record KiwaFishRuntimeProbe(
    string FrameworkDescription,
    string RuntimeIdentifier,
    string JellyfinBaselineTag,
    bool AspNetCoreHostingAvailable,
    bool SqliteWalVerified,
    string? HostingBlocker);

public sealed record KiwaFishEngineSnapshot(
    KiwaFishEngineState State,
    string BindAddress,
    int HttpPort,
    string WebClientPath,
    bool DirectPlayDefault,
    bool TranscodingEnabled,
    IReadOnlyList<string> CanonicalArgs,
    KiwaFishRuntimeProbe Probe,
    SqliteHealthReport? SqliteHealth,
    PortProbeResult? PortStatus,
    int RegisteredLibraryCount,
    bool FfmpegAvailable,
    string FfmpegOrigin,
    int UserCount,
    int ActivePluginCount,
    bool WebBundleReady,
    string? LastError = null);

public sealed record KiwaFishBridgeCommand(
    string Action,
    KiwaFishEngineConfig? Config = null,
    KiwaFishLibraryRoot? Library = null,
    string? LibraryId = null,
    string? MediaPath = null,
    int? StreamIndex = null,
    string? OutputFormat = null,
    string? VideoCodec = null,
    string? AudioCodec = null,
    string? Username = null,
    string? Password = null,
    bool IsAdministrator = false,
    string? DeviceId = null,
    string? AccessToken = null,
    string? LibraryName = null,
    string? CollectionType = null,
    string? PluginId = null,
    bool? Enabled = null);

public sealed record KiwaFishBridgeResponse(
    bool Ok,
    string Action,
    KiwaFishEngineSnapshot Snapshot,
    string? Message = null,
    object? Data = null);
