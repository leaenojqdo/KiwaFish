using System.Text.Json;

namespace KiwaFish.Engine.Host;

/// <summary>
/// Structured JSON IPC dispatcher matching Android Kotlin EngineBridge.kt.
/// Allows clean lifecycle commands (probe, start, status, stop) across the host/engine boundary.
/// </summary>
public sealed class KiwaFishEngineJsonBridge
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private readonly KiwaFishEngineBootstrap _bootstrap;

    public KiwaFishEngineJsonBridge(KiwaFishEngineBootstrap bootstrap)
    {
        _bootstrap = bootstrap ?? throw new ArgumentNullException(nameof(bootstrap));
    }

    public string HandleJson(string commandJson)
    {
        if (string.IsNullOrWhiteSpace(commandJson))
        {
            return Serialize(new KiwaFishBridgeResponse(false, "unknown", _bootstrap.GetSnapshot(), "Empty command payload."));
        }

        KiwaFishBridgeCommand? command;
        try
        {
            command = JsonSerializer.Deserialize<KiwaFishBridgeCommand>(commandJson, JsonOptions);
        }
        catch (JsonException ex)
        {
            return Serialize(new KiwaFishBridgeResponse(false, "invalid", _bootstrap.GetSnapshot(), ex.Message));
        }

        var action = command?.Action?.Trim().ToLowerInvariant() ?? string.Empty;
        var response = action switch
        {
            "probe" => HandleProbe(),
            "start" => HandleStart(command?.Config),
            "status" => new KiwaFishBridgeResponse(true, "status", _bootstrap.GetSnapshot()),
            "stop" => new KiwaFishBridgeResponse(true, "stop", _bootstrap.Stop(), "Engine stopped cleanly."),
            _ => new KiwaFishBridgeResponse(false, action, _bootstrap.GetSnapshot(), $"Unsupported action: {action}"),
        };

        return Serialize(response);
    }

    private KiwaFishBridgeResponse HandleProbe()
    {
        var probe = _bootstrap.Probe();
        var msg = probe.AspNetCoreHostingAvailable
            ? "ASP.NET Core hosting runtime detected."
            : probe.HostingBlocker;
        return new KiwaFishBridgeResponse(true, "probe", _bootstrap.GetSnapshot(), msg);
    }

    private KiwaFishBridgeResponse HandleStart(KiwaFishEngineConfig? config)
    {
        var snapshot = _bootstrap.Initialize(config);
        var ok = snapshot.State != KiwaFishEngineState.Faulted;
        var msg = snapshot.State == KiwaFishEngineState.ReadyPendingHttpHost
            ? "Core bootstrap and SQLite WAL verified; waiting for Android HTTP/MVC host."
            : snapshot.LastError;
        return new KiwaFishBridgeResponse(ok, "start", snapshot, msg);
    }

    private static string Serialize(KiwaFishBridgeResponse response) =>
        JsonSerializer.Serialize(response, JsonOptions);
}
