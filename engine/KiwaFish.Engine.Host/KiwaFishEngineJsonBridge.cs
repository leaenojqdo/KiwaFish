using System.Text.Json;

namespace KiwaFish.Engine.Host;

/// <summary>
/// Structured JSON IPC dispatcher shared between Android Kotlin EngineController/EngineBridge
/// and KiwaFish.Engine.Host.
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
        try
        {
            var response = action switch
            {
                "probe" => HandleProbe(),
                "start" => HandleStart(command?.Config),
                "check_port" => new KiwaFishBridgeResponse(true, "check_port", _bootstrap.GetSnapshot(), Data: _bootstrap.CheckPort(command?.Config)),
                "register_library" => HandleRegisterLibrary(command?.Library),
                "list_libraries" => new KiwaFishBridgeResponse(true, "list_libraries", _bootstrap.GetSnapshot(), Data: _bootstrap.ListLibraries()),
                "enumerate_library" => HandleEnumerateLibrary(command?.LibraryId),
                "backup_db" => new KiwaFishBridgeResponse(true, "backup_db", _bootstrap.GetSnapshot(), Data: new { backupKey = _bootstrap.BackupDatabase() }),
                "status" => new KiwaFishBridgeResponse(true, "status", _bootstrap.GetSnapshot()),
                "stop" => new KiwaFishBridgeResponse(true, "stop", _bootstrap.Stop(), "Engine stopped and SQLite WAL checkpointed."),
                _ => new KiwaFishBridgeResponse(false, action, _bootstrap.GetSnapshot(), $"Unsupported action: {action}"),
            };

            return Serialize(response);
        }
        catch (Exception ex)
        {
            return Serialize(new KiwaFishBridgeResponse(false, action, _bootstrap.GetSnapshot(), ex.Message));
        }
    }

    private KiwaFishBridgeResponse HandleProbe()
    {
        var probe = _bootstrap.Probe();
        var msg = probe.AspNetCoreHostingAvailable ? "ASP.NET Core hosting runtime detected." : probe.HostingBlocker;
        return new KiwaFishBridgeResponse(true, "probe", _bootstrap.GetSnapshot(), msg);
    }

    private KiwaFishBridgeResponse HandleStart(KiwaFishEngineConfig? config)
    {
        var snapshot = _bootstrap.Initialize(config);
        var ok = snapshot.State != KiwaFishEngineState.Faulted;
        var msg = snapshot.State == KiwaFishEngineState.ReadyPendingHttpHost
            ? "Upstream SQLite, DirectoryService and port validation ready; waiting for Android HTTP/MVC host."
            : snapshot.LastError;
        return new KiwaFishBridgeResponse(ok, "start", snapshot, msg);
    }

    private KiwaFishBridgeResponse HandleRegisterLibrary(KiwaFishLibraryRoot? root)
    {
        if (root is null || string.IsNullOrWhiteSpace(root.Id) || string.IsNullOrWhiteSpace(root.PathOrUri))
        {
            return new KiwaFishBridgeResponse(false, "register_library", _bootstrap.GetSnapshot(), "Library id and pathOrUri are required.");
        }

        var saved = _bootstrap.RegisterLibrary(root);
        return new KiwaFishBridgeResponse(true, "register_library", _bootstrap.GetSnapshot(), Data: saved);
    }

    private KiwaFishBridgeResponse HandleEnumerateLibrary(string? libraryId)
    {
        if (string.IsNullOrWhiteSpace(libraryId))
        {
            return new KiwaFishBridgeResponse(false, "enumerate_library", _bootstrap.GetSnapshot(), "libraryId is required.");
        }

        var entries = _bootstrap.EnumerateLibrary(libraryId)
            .Select(e => new { e.Name, e.FullName, e.IsDirectory, e.Length })
            .ToArray();
        return new KiwaFishBridgeResponse(true, "enumerate_library", _bootstrap.GetSnapshot(), Data: entries);
    }

    private static string Serialize(KiwaFishBridgeResponse response) =>
        JsonSerializer.Serialize(response, JsonOptions);
}
