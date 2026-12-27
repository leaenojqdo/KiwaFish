using System.Text.Json.Serialization;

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
    bool AllowVideoTranscoding = false,
    bool AllowAudioTranscoding = false,
    bool AllowRemuxing = true,
    int MaxEncodingThreads = 2)
{
    public string BindAddress => BindLan ? "0.0.0.0" : "127.0.0.1";
}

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
    bool DirectPlayDefault,
    bool TranscodingEnabled,
    IReadOnlyList<string> CanonicalArgs,
    KiwaFishRuntimeProbe Probe,
    string? LastError = null);

public sealed record KiwaFishBridgeCommand(
    string Action,
    KiwaFishEngineConfig? Config = null);

public sealed record KiwaFishBridgeResponse(
    bool Ok,
    string Action,
    KiwaFishEngineSnapshot Snapshot,
    string? Message = null);
