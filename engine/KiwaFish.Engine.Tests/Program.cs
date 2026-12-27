using System.Text.Json;
using Emby.Naming.Common;
using Emby.Naming.Video;
using KiwaFish.Engine.Host;
using MediaBrowser.Model.Entities;

var passed = 0;

void Check(bool condition, string name)
{
    if (!condition)
    {
        throw new InvalidOperationException($"ASSERTION FAILED: {name}");
    }

    passed++;
    Console.WriteLine($"[PASS] {name}");
}

var tempRoot = Path.Combine(Path.GetTempPath(), $"kiwafish_stage2_{Guid.NewGuid():N}");
try
{
    var config = new KiwaFishEngineConfig(
        DataDir: Path.Combine(tempRoot, "data"),
        CacheDir: Path.Combine(tempRoot, "cache"),
        ConfigDir: Path.Combine(tempRoot, "config"),
        LogDir: Path.Combine(tempRoot, "logs"),
        WebDir: Path.Combine(tempRoot, "web"),
        FfmpegPath: "/data/app/lib/arm64/libffmpeg.so");

    // 1. Real upstream Emby.Naming verification
    var naming = VideoResolver.Resolve(
        "/storage/emulated/0/Movies/Inception (2010)/Inception (2010).mkv",
        isDirectory: false,
        namingOptions: new NamingOptions());
    Check(naming is not null && naming.Year == 2010, "Upstream Emby.Naming resolves movie and year");

    // 2. Real upstream UserPolicy & EncodingOptions Direct Play invariants
    var userPolicy = KiwaFishEngineBootstrap.CreateUserPolicy(config);
    var encodingOptions = KiwaFishEngineBootstrap.CreateEncodingOptions(config);
    Check(!userPolicy.EnableVideoPlaybackTranscoding && !userPolicy.EnableAudioPlaybackTranscoding, "Direct Play default enforced on upstream UserPolicy");
    Check(userPolicy.EnablePlaybackRemuxing, "Remuxing remains enabled on upstream UserPolicy");
    Check(encodingOptions.HardwareAccelerationType == HardwareAccelerationType.none && !encodingOptions.EnableHardwareEncoding, "Desktop GPU backends disabled on upstream EncodingOptions");
    Check(encodingOptions.EnableThrottling && encodingOptions.EnableSegmentDeletion, "Throttling and segment cleanup enabled");

    // 3. Real KiwaFishEngineBootstrap lifecycle & JSON IPC bridge
    var bootstrap = new KiwaFishEngineBootstrap(config);
    var bridge = new KiwaFishEngineJsonBridge(bootstrap);

    var probeJson = bridge.HandleJson("""{"action":"probe"}""");
    using (var probeDoc = JsonDocument.Parse(probeJson))
    {
        Check(probeDoc.RootElement.GetProperty("ok").GetBoolean(), "JSON bridge probe ok=true");
        Check(probeDoc.RootElement.GetProperty("snapshot").GetProperty("probe").GetProperty("jellyfinBaselineTag").GetString() == "v12.0", "Probe reports pinned baseline v12.0");
    }

    var startJson = bridge.HandleJson("""{"action":"start"}""");
    using (var startDoc = JsonDocument.Parse(startJson))
    {
        var snap = startDoc.RootElement.GetProperty("snapshot");
        Check(startDoc.RootElement.GetProperty("ok").GetBoolean(), "JSON bridge start ok=true");
        Check(snap.GetProperty("state").GetString() == "ReadyPendingHttpHost", "Engine reaches ReadyPendingHttpHost without faking HTTP server");
        Check(snap.GetProperty("bindAddress").GetString() == "127.0.0.1", "Loopback bind enforced by default");
        Check(snap.GetProperty("probe").GetProperty("sqliteWalVerified").GetBoolean(), "Real SQLite WAL self-check verified on DataDir");
        Check(Directory.Exists(config.DataDir) && Directory.Exists(config.ConfigDir) && Directory.Exists(config.CacheDir) && Directory.Exists(config.LogDir), "Bootstrap creates required server directories");
    }

    var cliArgs = KiwaFishEngineBootstrap.BuildCanonicalJellyfinArgs(config);
    Check(cliArgs.Contains("--datadir") && cliArgs.Contains("--webdir") && cliArgs.Contains("--ffmpeg"), "Builds canonical Jellyfin Program.Main args");

    var optInConfig = config with { AllowVideoTranscoding = true, AllowAudioTranscoding = true, MaxEncodingThreads = 3 };
    var optInPolicy = KiwaFishEngineBootstrap.CreateUserPolicy(optInConfig);
    var optInEncoding = KiwaFishEngineBootstrap.CreateEncodingOptions(optInConfig);
    Check(optInPolicy.EnableVideoPlaybackTranscoding && optInEncoding.EncodingThreadCount == 3, "Opt-in transcoding applies cleanly");

    var stopJson = bridge.HandleJson("""{"action":"stop"}""");
    using (var stopDoc = JsonDocument.Parse(stopJson))
    {
        Check(stopDoc.RootElement.GetProperty("snapshot").GetProperty("state").GetString() == "Stopped", "JSON bridge stop transitions cleanly to Stopped");
    }

    var badJson = bridge.HandleJson("""{"action":"unknown_cmd"}""");
    using (var badDoc = JsonDocument.Parse(badJson))
    {
        Check(!badDoc.RootElement.GetProperty("ok").GetBoolean(), "JSON bridge rejects unknown command");
    }

    Console.WriteLine($"ALL {passed} STAGE 2 TESTS PASSED.");
}
finally
{
    if (Directory.Exists(tempRoot))
    {
        Directory.Delete(tempRoot, recursive: true);
    }
}
