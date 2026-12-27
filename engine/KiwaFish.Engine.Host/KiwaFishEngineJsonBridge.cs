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
                "media_env" => HandleMediaEnv(),
                "probe_media" => HandleProbeMedia(command?.MediaPath),
                "plan_playback" => HandlePlanPlayback(command?.MediaPath),
                "list_subtitles" => HandleListSubtitles(command?.MediaPath),
                "extract_subtitle" => HandleExtractSubtitle(command?.MediaPath, command?.StreamIndex, command?.OutputFormat),
                "transcode_plan" => HandleTranscodePlan(command?.MediaPath, command?.VideoCodec, command?.AudioCodec),
                "create_user" => HandleCreateUser(command),
                "auth_user" => HandleAuthUser(command),
                "validate_token" => HandleValidateToken(command?.AccessToken),
                "list_users" => new KiwaFishBridgeResponse(true, "list_users", _bootstrap.GetSnapshot(), Data: _bootstrap.Users.ListUsersAsync().GetAwaiter().GetResult()),
                "create_persistent_library" => HandleCreatePersistentLibrary(command),
                "scan_library" => HandleScanLibrary(command?.LibraryId),
                "list_items" => HandleListItems(command?.LibraryId),
                "list_plugins" => new KiwaFishBridgeResponse(true, "list_plugins", _bootstrap.GetSnapshot(), Data: _bootstrap.Plugins.GetLoadedPluginInfos()),
                "load_plugins" => new KiwaFishBridgeResponse(true, "load_plugins", _bootstrap.GetSnapshot(), Data: _bootstrap.Plugins.DiscoverAndLoadAll()),
                "toggle_plugin" => HandleTogglePlugin(command?.PluginId, command?.Enabled),
                "web_status" => new KiwaFishBridgeResponse(true, "web_status", _bootstrap.GetSnapshot(), Data: _bootstrap.InspectWebBundle()),
                "status" => new KiwaFishBridgeResponse(true, "status", _bootstrap.GetSnapshot()),
                "stop" => new KiwaFishBridgeResponse(true, "stop", _bootstrap.Stop(), "Engine stopped, plugins unloaded, media cache cleaned, and SQLite WAL checkpointed."),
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

    private KiwaFishBridgeResponse HandleMediaEnv()
    {
        var env = _bootstrap.InspectMediaEnvironment();
        return new KiwaFishBridgeResponse(env.IsAvailable, "media_env", _bootstrap.GetSnapshot(), env.Diagnostic, Data: new
        {
            env.IsAvailable,
            env.FfmpegPath,
            env.FfprobePath,
            origin = env.Origin.ToString(),
            env.IsAndroidNativeBinary,
            env.VersionValidated,
            env.VersionBanner,
            decoderCount = env.Decoders.Count,
            encoderCount = env.Encoders.Count,
            filterCount = env.Filters.Count,
            env.AndroidSafeHwAccels,
            ffmpegArch = env.FfmpegElf?.ArchitectureLabel,
            ffprobeArch = env.FfprobeElf?.ArchitectureLabel,
        });
    }

    private KiwaFishBridgeResponse HandleProbeMedia(string? mediaPath)
    {
        if (string.IsNullOrWhiteSpace(mediaPath))
        {
            return new KiwaFishBridgeResponse(false, "probe_media", _bootstrap.GetSnapshot(), "mediaPath is required.");
        }

        var report = _bootstrap.ProbeMedia(mediaPath);
        return new KiwaFishBridgeResponse(true, "probe_media", _bootstrap.GetSnapshot(), Data: new
        {
            report.SourcePath,
            report.ViaSafPipe,
            report.Container,
            report.DurationSeconds,
            report.SizeBytes,
            report.Bitrate,
            streamCount = report.Streams.Count,
            streams = report.Streams.Select(s => new
            {
                s.Index,
                type = s.Type.ToString(),
                s.Codec,
                s.Width,
                s.Height,
                s.AverageFrameRate,
                s.SampleRate,
                s.Channels,
                s.Language,
                s.IsDefault,
                s.IsForced,
            }).ToArray(),
            chapterCount = report.Chapters.Count,
        });
    }

    private KiwaFishBridgeResponse HandlePlanPlayback(string? mediaPath)
    {
        if (string.IsNullOrWhiteSpace(mediaPath))
        {
            return new KiwaFishBridgeResponse(false, "plan_playback", _bootstrap.GetSnapshot(), "mediaPath is required.");
        }

        var plan = _bootstrap.PlanPlayback(mediaPath);
        return new KiwaFishBridgeResponse(plan.Allowed, "plan_playback", _bootstrap.GetSnapshot(), plan.Reason, Data: new
        {
            plan.SourcePath,
            playMethod = plan.PlayMethod.ToString(),
            plan.Allowed,
            plan.Container,
            plan.VideoCodec,
            plan.AudioCodec,
            transcodeReasons = plan.TranscodeReasons.ToString(),
            plan.RequiresUserTranscodeOptIn,
            plan.MimeType,
            plan.SupportsByteRanges,
        });
    }

    private KiwaFishBridgeResponse HandleListSubtitles(string? mediaPath)
    {
        if (string.IsNullOrWhiteSpace(mediaPath))
        {
            return new KiwaFishBridgeResponse(false, "list_subtitles", _bootstrap.GetSnapshot(), "mediaPath is required.");
        }

        var subs = _bootstrap.ListExternalSubtitles(mediaPath);
        return new KiwaFishBridgeResponse(true, "list_subtitles", _bootstrap.GetSnapshot(), Data: subs);
    }

    private KiwaFishBridgeResponse HandleExtractSubtitle(string? mediaPath, int? streamIndex, string? outputFormat)
    {
        if (string.IsNullOrWhiteSpace(mediaPath) || !streamIndex.HasValue || string.IsNullOrWhiteSpace(outputFormat))
        {
            return new KiwaFishBridgeResponse(false, "extract_subtitle", _bootstrap.GetSnapshot(), "mediaPath, streamIndex, and outputFormat are required.");
        }

        var outputPath = _bootstrap.ExtractSubtitle(mediaPath, streamIndex.Value, outputFormat);
        return new KiwaFishBridgeResponse(true, "extract_subtitle", _bootstrap.GetSnapshot(), Data: new { outputPath });
    }

    private KiwaFishBridgeResponse HandleTranscodePlan(string? mediaPath, string? videoCodec, string? audioCodec)
    {
        if (string.IsNullOrWhiteSpace(mediaPath))
        {
            return new KiwaFishBridgeResponse(false, "transcode_plan", _bootstrap.GetSnapshot(), "mediaPath is required.");
        }

        var plan = _bootstrap.PlanTranscode(mediaPath, videoCodec ?? "copy", audioCodec ?? "copy");
        return new KiwaFishBridgeResponse(plan.Allowed, "transcode_plan", _bootstrap.GetSnapshot(), plan.Reason, Data: plan);
    }

    private KiwaFishBridgeResponse HandleCreateUser(KiwaFishBridgeCommand? cmd)
    {
        if (cmd is null || string.IsNullOrWhiteSpace(cmd.Username))
        {
            return new KiwaFishBridgeResponse(false, "create_user", _bootstrap.GetSnapshot(), "username is required.");
        }

        var user = _bootstrap.Users.CreateUserAsync(cmd.Username, cmd.Password ?? string.Empty, cmd.IsAdministrator).GetAwaiter().GetResult();
        return new KiwaFishBridgeResponse(true, "create_user", _bootstrap.GetSnapshot(), Data: user);
    }

    private KiwaFishBridgeResponse HandleAuthUser(KiwaFishBridgeCommand? cmd)
    {
        if (cmd is null || string.IsNullOrWhiteSpace(cmd.Username) || string.IsNullOrWhiteSpace(cmd.DeviceId))
        {
            return new KiwaFishBridgeResponse(false, "auth_user", _bootstrap.GetSnapshot(), "username and deviceId are required.");
        }

        var session = _bootstrap.Users.AuthenticateAsync(cmd.Username, cmd.Password ?? string.Empty, cmd.DeviceId).GetAwaiter().GetResult();
        return new KiwaFishBridgeResponse(true, "auth_user", _bootstrap.GetSnapshot(), Data: session);
    }

    private KiwaFishBridgeResponse HandleValidateToken(string? token)
    {
        var session = string.IsNullOrWhiteSpace(token)
            ? null
            : _bootstrap.Users.ValidateTokenAsync(token).GetAwaiter().GetResult();
        return new KiwaFishBridgeResponse(session is not null, "validate_token", _bootstrap.GetSnapshot(), Data: session);
    }

    private KiwaFishBridgeResponse HandleCreatePersistentLibrary(KiwaFishBridgeCommand? cmd)
    {
        if (cmd is null || string.IsNullOrWhiteSpace(cmd.LibraryName) || string.IsNullOrWhiteSpace(cmd.MediaPath))
        {
            return new KiwaFishBridgeResponse(false, "create_persistent_library", _bootstrap.GetSnapshot(), "libraryName and mediaPath are required.");
        }

        var lib = _bootstrap.Libraries.CreateLibraryAsync(cmd.LibraryName, cmd.CollectionType ?? "movies", cmd.MediaPath).GetAwaiter().GetResult();
        return new KiwaFishBridgeResponse(true, "create_persistent_library", _bootstrap.GetSnapshot(), Data: lib);
    }

    private KiwaFishBridgeResponse HandleScanLibrary(string? libraryId)
    {
        if (!Guid.TryParse(libraryId, out var id))
        {
            return new KiwaFishBridgeResponse(false, "scan_library", _bootstrap.GetSnapshot(), "Valid GUID libraryId is required.");
        }

        var report = _bootstrap.Libraries.ScanLibraryAsync(id).GetAwaiter().GetResult();
        return new KiwaFishBridgeResponse(!report.AccessRevoked, "scan_library", _bootstrap.GetSnapshot(), report.Warning, Data: report);
    }

    private KiwaFishBridgeResponse HandleListItems(string? libraryId)
    {
        Guid? filter = Guid.TryParse(libraryId, out var parsed) ? parsed : null;
        var items = _bootstrap.Libraries.ListItemsAsync(filter).GetAwaiter().GetResult();
        return new KiwaFishBridgeResponse(true, "list_items", _bootstrap.GetSnapshot(), Data: items);
    }

    private KiwaFishBridgeResponse HandleTogglePlugin(string? pluginId, bool? enabled)
    {
        if (!Guid.TryParse(pluginId, out var id) || !enabled.HasValue)
        {
            return new KiwaFishBridgeResponse(false, "toggle_plugin", _bootstrap.GetSnapshot(), "Valid pluginId and enabled flag are required.");
        }

        var record = _bootstrap.Plugins.SetEnabled(id, enabled.Value);
        return new KiwaFishBridgeResponse(true, "toggle_plugin", _bootstrap.GetSnapshot(), Data: record);
    }

    private static string Serialize(KiwaFishBridgeResponse response) =>
        JsonSerializer.Serialize(response, JsonOptions);
}
