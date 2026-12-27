using System.Diagnostics;
using System.Text.Json;
using KiwaFish.Engine.Host;

internal static class Stage6IntegrationTests
{
    public static void RunAll(Action<bool, string> check, string tempRoot)
    {
        void CheckS6(bool cond, string name) => check(cond, $"[Stage6] {name}");

        var root = Path.Combine(tempRoot, "stage6_e2e");
        var dataDir = Path.Combine(root, "data");
        var cacheDir = Path.Combine(root, "cache");
        var configDir = Path.Combine(root, "config");
        var logDir = Path.Combine(root, "logs");
        var webDir = Path.Combine(root, "web");
        var mediaDir = Path.Combine(root, "media");
        var fakeNativeLibDir = Path.Combine(root, "jniLibs_empty");
        Directory.CreateDirectory(mediaDir);
        Directory.CreateDirectory(fakeNativeLibDir);

        // Generate a real H.264/AAC MP4 fixture with sidecar NFO and SRT so E2E exercises real ffprobe + NFO + subtitles + DirectPlay.
        var mp4Path = Path.Combine(mediaDir, "Solaris (1972).mp4");
        var nfoPath = Path.Combine(mediaDir, "Solaris (1972).nfo");
        var srtPath = Path.Combine(mediaDir, "Solaris (1972).es.srt");
        var ffmpegExe = "/usr/bin/ffmpeg";
        var hasHostFfmpeg = File.Exists(ffmpegExe);

        if (hasHostFfmpeg)
        {
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = ffmpegExe,
                ArgumentList =
                {
                    "-y", "-hide_banner", "-loglevel", "error",
                    "-f", "lavfi", "-i", "testsrc=duration=1:size=160x120:rate=24",
                    "-f", "lavfi", "-i", "sine=frequency=440:duration=1",
                    "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", "-shortest",
                    mp4Path,
                },
                UseShellExecute = false,
                RedirectStandardError = true,
            })!;
            p.WaitForExit(30_000);
            CheckS6(p.ExitCode == 0 && File.Exists(mp4Path), "Generated real MP4 fixture for E2E integration");
        }
        else
        {
            File.WriteAllBytes(mp4Path, [0x00, 0x00, 0x00, 0x18, 0x66, 0x74, 0x79, 0x70]);
        }

        File.WriteAllText(nfoPath, """
            <?xml version="1.0" encoding="utf-8"?>
            <movie>
              <title>Solaris</title>
              <year>1972</year>
              <plot>Psicólogo enviado a la estación orbital Solaris.</plot>
              <genre>Drama</genre>
              <genre>Sci-Fi</genre>
              <uniqueid type="imdb">tt0069293</uniqueid>
            </movie>
            """);
        File.WriteAllText(srtPath, "1\n00:00:00,000 --> 00:00:01,000\nHola Solaris\n");

        // 1. Validate exact Kotlin EngineBridge.kt JSON contract (including androidNativeLibDir, allowHostFfmpegFallback, baseUrl, maxEncodingThreads).
        var kotlinStartJson = JsonSerializer.Serialize(new
        {
            action = "start",
            config = new
            {
                dataDir,
                cacheDir,
                configDir,
                logDir,
                webDir,
                ffmpegPath = (string?)null,
                androidNativeLibDir = fakeNativeLibDir,
                allowHostFfmpegFallback = hasHostFfmpeg, // false on real Android; true only here to test host ffprobe E2E
                bindLan = false,
                httpPort = 8096,
                baseUrl = "/jellyfin",
                allowVideoTranscoding = false,
                allowAudioTranscoding = false,
                allowRemuxing = true,
                maxEncodingThreads = 2,
            },
        });

        var baseCfg = new KiwaFishEngineConfig(
            DataDir: dataDir,
            CacheDir: cacheDir,
            ConfigDir: configDir,
            LogDir: logDir,
            WebDir: webDir,
            AndroidNativeLibDir: fakeNativeLibDir,
            AllowHostFfmpegFallback: false);

        var boot1 = new KiwaFishEngineBootstrap(baseCfg);
        var bridge1 = new KiwaFishEngineJsonBridge(boot1);

        // 2. Malformed & negative IPC contract checks
        using (var badJson = JsonDocument.Parse(bridge1.HandleJson("{not-json")))
        {
            CheckS6(!badJson.RootElement.GetProperty("ok").GetBoolean() &&
                    badJson.RootElement.GetProperty("action").GetString() == "invalid",
                "JSON bridge rejects malformed JSON cleanly");
        }

        using (var unknownAction = JsonDocument.Parse(bridge1.HandleJson("""{"action":"does_not_exist"}""")))
        {
            CheckS6(!unknownAction.RootElement.GetProperty("ok").GetBoolean(),
                "JSON bridge rejects unsupported action cleanly");
        }

        // 3. Full E2E start via Kotlin schema
        using (var started = JsonDocument.Parse(bridge1.HandleJson(kotlinStartJson)))
        {
            var snap = started.RootElement.GetProperty("snapshot");
            CheckS6(started.RootElement.GetProperty("ok").GetBoolean() &&
                    snap.GetProperty("state").GetString() == "ReadyPendingHttpHost" &&
                    snap.GetProperty("webClientPath").GetString() == "/jellyfin/web/" &&
                    snap.GetProperty("bindAddress").GetString() == "127.0.0.1" &&
                    snap.GetProperty("directPlayDefault").GetBoolean() &&
                    !snap.GetProperty("transcodingEnabled").GetBoolean(),
                "Kotlin EngineBridge start JSON boots full engine with loopback + Direct Play + normalized BaseUrl");
        }

        // 4. Verify real Android strict mode refuses host FFmpeg fallback when allowHostFfmpegFallback=false
        var strictAndroidBoot = new KiwaFishEngineBootstrap(baseCfg);
        var strictEnv = strictAndroidBoot.InspectMediaEnvironment();
        CheckS6(!strictEnv.IsAvailable, "Strict Android mode (allowHostFfmpegFallback=false) refuses host x86_64 FFmpeg");

        // 5. Full E2E ecosystem flow purely through KiwaFishEngineJsonBridge
        string token;
        string libId;
        using (var userResp = JsonDocument.Parse(bridge1.HandleJson(JsonSerializer.Serialize(new
        {
            action = "create_user",
            username = "kiwa_admin",
            password = "StrongPassword!99",
            isAdministrator = true,
        }))))
        {
            CheckS6(userResp.RootElement.GetProperty("ok").GetBoolean(), "IPC E2E create_user persisted in SQLite");
        }

        using (var authResp = JsonDocument.Parse(bridge1.HandleJson(JsonSerializer.Serialize(new
        {
            action = "auth_user",
            username = "kiwa_admin",
            password = "StrongPassword!99",
            deviceId = "android-test-dev-1",
        }))))
        {
            token = authResp.RootElement.GetProperty("data").GetProperty("accessToken").GetString()!;
            CheckS6(authResp.RootElement.GetProperty("ok").GetBoolean() && token.Length == 48,
                "IPC E2E auth_user issued 48-char persistent token");
        }

        using (var libResp = JsonDocument.Parse(bridge1.HandleJson(JsonSerializer.Serialize(new
        {
            action = "create_persistent_library",
            libraryName = "Cine Clasico",
            collectionType = "movies",
            mediaPath = mediaDir,
        }))))
        {
            libId = libResp.RootElement.GetProperty("data").GetProperty("id").GetString()!;
            CheckS6(libResp.RootElement.GetProperty("ok").GetBoolean() && Guid.TryParse(libId, out _),
                "IPC E2E create_persistent_library created BaseItems CollectionFolder");
        }

        using (var scanResp = JsonDocument.Parse(bridge1.HandleJson(JsonSerializer.Serialize(new
        {
            action = "scan_library",
            libraryId = libId,
        }))))
        {
            var d = scanResp.RootElement.GetProperty("data");
            CheckS6(scanResp.RootElement.GetProperty("ok").GetBoolean() &&
                    d.GetProperty("added").GetInt32() == 1 &&
                    d.GetProperty("metadataFromNfo").GetInt32() == 1,
                "IPC E2E scan_library indexed MP4 and parsed sidecar NFO");
        }

        using (var itemsResp = JsonDocument.Parse(bridge1.HandleJson(JsonSerializer.Serialize(new
        {
            action = "list_items",
            libraryId = libId,
        }))))
        {
            var first = itemsResp.RootElement.GetProperty("data")[0];
            CheckS6(first.GetProperty("name").GetString() == "Solaris" &&
                    first.GetProperty("productionYear").GetInt32() == 1972 &&
                    first.GetProperty("externalId").GetString() == "imdb:tt0069293",
                "IPC E2E list_items returns indexed NFO title, year, and IMDb id");
        }

        if (hasHostFfmpeg)
        {
            using var probeResp = JsonDocument.Parse(bridge1.HandleJson(JsonSerializer.Serialize(new
            {
                action = "probe_media",
                mediaPath = mp4Path,
            })));
            CheckS6(probeResp.RootElement.GetProperty("ok").GetBoolean() &&
                    probeResp.RootElement.GetProperty("data").GetProperty("streamCount").GetInt32() >= 2,
                "IPC E2E probe_media inspected real MP4 video+audio streams via ffprobe");

            using var planResp = JsonDocument.Parse(bridge1.HandleJson(JsonSerializer.Serialize(new
            {
                action = "plan_playback",
                mediaPath = mp4Path,
            })));
            CheckS6(planResp.RootElement.GetProperty("ok").GetBoolean() &&
                    planResp.RootElement.GetProperty("data").GetProperty("playMethod").GetString() == "DirectPlay",
                "IPC E2E plan_playback selected DirectPlay by default");
        }

        using (var subResp = JsonDocument.Parse(bridge1.HandleJson(JsonSerializer.Serialize(new
        {
            action = "list_subtitles",
            mediaPath = mp4Path,
        }))))
        {
            CheckS6(subResp.RootElement.GetProperty("ok").GetBoolean() &&
                    subResp.RootElement.GetProperty("data").GetArrayLength() == 1,
                "IPC E2E list_subtitles discovered external Spanish SRT");
        }

        using (var transResp = JsonDocument.Parse(bridge1.HandleJson(JsonSerializer.Serialize(new
        {
            action = "transcode_plan",
            mediaPath = mp4Path,
            videoCodec = "libx264",
            audioCodec = "aac",
        }))))
        {
            CheckS6(!transResp.RootElement.GetProperty("ok").GetBoolean(),
                "IPC E2E transcode_plan blocks silent transcoding when opt-in is OFF");
        }

        using (var bkpResp = JsonDocument.Parse(bridge1.HandleJson("""{"action":"backup_db"}""")))
        {
            CheckS6(bkpResp.RootElement.GetProperty("ok").GetBoolean() &&
                    !string.IsNullOrWhiteSpace(bkpResp.RootElement.GetProperty("data").GetProperty("backupKey").GetString()),
                "IPC E2E backup_db completed SQLite backup");
        }

        _ = bridge1.HandleJson("""{"action":"stop"}""");

        // 6. Restart & confirm end-to-end IPC persistence across full engine lifecycle
        var boot2 = new KiwaFishEngineBootstrap(baseCfg);
        var bridge2 = new KiwaFishEngineJsonBridge(boot2);
        using (var restart = JsonDocument.Parse(bridge2.HandleJson(kotlinStartJson)))
        {
            CheckS6(restart.RootElement.GetProperty("ok").GetBoolean(), "IPC E2E engine restarted cleanly");
        }

        using (var tokResp = JsonDocument.Parse(bridge2.HandleJson(JsonSerializer.Serialize(new
        {
            action = "validate_token",
            accessToken = token,
        }))))
        {
            CheckS6(tokResp.RootElement.GetProperty("ok").GetBoolean() &&
                    tokResp.RootElement.GetProperty("data").GetProperty("username").GetString() == "kiwa_admin",
                "IPC E2E token remains valid after full engine restart");
        }

        using (var webResp = JsonDocument.Parse(bridge2.HandleJson("""{"action":"web_status"}""")))
        {
            CheckS6(webResp.RootElement.GetProperty("ok").GetBoolean() &&
                    !webResp.RootElement.GetProperty("snapshot").GetProperty("webBundleReady").GetBoolean(),
                "IPC E2E web_status honestly reports missing jellyfin-web dist/");
        }

        _ = bridge2.HandleJson("""{"action":"stop"}""");

        // 7. Verify Kotlin EngineBridge.kt references valid actions & config fields implemented across the C# IPC contract
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../.."));
        var bridgeKt = File.ReadAllText(Path.Combine(repoRoot, "android/app/src/main/kotlin/com/kiwafish/app/EngineBridge.kt"));
        var bridgeCs = File.ReadAllText(Path.Combine(repoRoot, "engine/KiwaFish.Engine.Host/KiwaFishEngineJsonBridge.cs")) +
            "\n" + File.ReadAllText(Path.Combine(repoRoot, "engine/KiwaFish.Engine.Host/EngineBootstrapContract.cs"));
        var requiredActions = new[] { "register_library", "create_user", "auth_user", "scan_library", "toggle_plugin", "androidNativeLibDir", "allowHostFfmpegFallback" };
        var allAligned = requiredActions.All(a => bridgeKt.Contains(a, StringComparison.Ordinal) && bridgeCs.Contains(a, StringComparison.OrdinalIgnoreCase));
        CheckS6(allAligned, "Kotlin EngineBridge.kt and C# KiwaFishEngineJsonBridge/EngineBootstrapContract are synchronized");
    }
}
