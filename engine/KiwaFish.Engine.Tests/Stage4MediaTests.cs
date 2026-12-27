using System.Diagnostics;
using System.Text;
using System.Text.Json;
using KiwaFish.Android.Adapters.Media;
using KiwaFish.Android.Adapters.Storage;
using KiwaFish.Engine.Host;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Session;

internal static class Stage4MediaTests
{
    public static int RunAll(Action<bool, string> check, string tempRoot)
    {
        var countBefore = 0;
        void CheckS4(bool cond, string name)
        {
            countBefore++;
            check(cond, $"[Stage4] {name}");
        }

        // 1. Locate host FFmpeg/FFprobe for host-side parser/pipeline verification (NEVER packaged for Android).
        var hostEnv = KiwaFishFfmpegLocator.LocateAndValidate(allowHostFallback: true);
        CheckS4(hostEnv.IsAvailable && !hostEnv.IsAndroidNativeBinary && hostEnv.Origin == KiwaFishBinaryOrigin.HostDevelopmentOnly,
            "Host FFmpeg/FFprobe located cleanly and marked HostDevelopmentOnly");
        CheckS4(hostEnv.VersionValidated && hostEnv.Decoders.Count > 20 && hostEnv.Encoders.Count > 10,
            $"Upstream EncoderValidator validated host FFmpeg ({hostEnv.Decoders.Count} decoders, {hostEnv.Encoders.Count} encoders)");

        // 2. Reject non-ELF dummy binary and wrong-ABI expectation.
        var badDir = Path.Combine(tempRoot, "bad_native_libs");
        Directory.CreateDirectory(badDir);
        File.WriteAllText(Path.Combine(badDir, "libffmpeg.so"), "not-an-elf-binary");
        File.WriteAllText(Path.Combine(badDir, "libffprobe.so"), "not-an-elf-binary");
        var badEnv = KiwaFishFfmpegLocator.LocateAndValidate(androidNativeLibDir: badDir, allowHostFallback: false);
        CheckS4(!badEnv.IsAvailable && badEnv.Diagnostic?.Contains("not a valid ELF", StringComparison.OrdinalIgnoreCase) == true,
            "Rejects non-ELF libffmpeg.so / libffprobe.so without fallback");

        var wrongAbiEnv = KiwaFishFfmpegLocator.LocateAndValidate(
            explicitFfmpegPath: hostEnv.FfmpegPath,
            explicitFfprobePath: hostEnv.FfprobePath,
            expectedAbi: "arm64-v8a");
        CheckS4(!wrongAbiEnv.IsAvailable && wrongAbiEnv.Diagnostic?.Contains("ABI mismatch", StringComparison.OrdinalIgnoreCase) == true,
            "Rejects x86_64 host binary when arm64-v8a ABI is required");

        // 3. Generate real synthetic media fixtures via host ffmpeg.
        var mediaDir = Path.Combine(tempRoot, "stage4_media");
        var dataDir = Path.Combine(tempRoot, "stage4_data");
        var cacheDir = Path.Combine(tempRoot, "stage4_cache");
        var configDir = Path.Combine(tempRoot, "stage4_config");
        var logDir = Path.Combine(tempRoot, "stage4_logs");
        var webDir = Path.Combine(tempRoot, "stage4_web");
        Directory.CreateDirectory(mediaDir);

        var srtFixture = Path.Combine(mediaDir, "demo.spa.srt");
        var vttFixture = Path.Combine(mediaDir, "demo.eng.vtt");
        File.WriteAllText(srtFixture, "1\n00:00:00,000 --> 00:00:01,500\nHola KiwaFish\n\n");
        File.WriteAllText(vttFixture, "WEBVTT\n\n00:00:00.000 --> 00:00:01.500\nHello KiwaFish\n\n");

        var mkvPath = Path.Combine(mediaDir, "demo.mkv");
        RunFfmpeg(hostEnv.FfmpegPath!, [
            "-y",
            "-f", "lavfi", "-i", "testsrc=size=320x240:rate=24:duration=2",
            "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=2",
            "-i", srtFixture,
            "-map", "0:v:0", "-map", "1:a:0", "-map", "2:0",
            "-c:v", "libx264", "-pix_fmt", "yuv420p", "-preset", "ultrafast",
            "-c:a", "aac", "-ac", "2",
            "-c:s", "srt",
            "-metadata:s:a:0", "language=eng",
            "-metadata:s:s:0", "language=spa",
            mkvPath,
        ]);

        var mp4Path = Path.Combine(mediaDir, "demo.mp4");
        RunFfmpeg(hostEnv.FfmpegPath!, [
            "-y",
            "-f", "lavfi", "-i", "testsrc=size=320x240:rate=24:duration=2",
            "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=2",
            "-i", srtFixture,
            "-map", "0:v:0", "-map", "1:a:0", "-map", "2:0",
            "-c:v", "libx264", "-pix_fmt", "yuv420p", "-preset", "ultrafast",
            "-c:a", "aac", "-ac", "2",
            "-c:s", "mov_text",
            "-movflags", "frag_keyframe+empty_moov+default_base_moof",
            "-metadata:s:s:0", "language=spa",
            mp4Path,
        ]);

        CheckS4(File.Exists(mkvPath) && new FileInfo(mkvPath).Length > 1000 &&
                File.Exists(mp4Path) && new FileInfo(mp4Path).Length > 1000,
            "Generated real MKV and fragmented MP4 fixtures with video, audio, and embedded subtitles");

        // 4. Real ffprobe + upstream ProbeResultNormalizer on POSIX MKV
        var mp4Bytes = File.ReadAllBytes(mp4Path);
        var safTree = "content://tree/media";
        var safMp4Uri = "content://tree/media/demo.mp4";
        var safSrtUri = "content://tree/media/demo.spa.srt";
        var srtBytes = File.ReadAllBytes(srtFixture);

        var safProvider = new Stage4SafProvider(safTree, new Dictionary<string, byte[]>
        {
            [safMp4Uri] = mp4Bytes,
            [safSrtUri] = srtBytes,
        });

        var analyzer = new KiwaFishMediaAnalyzer(hostEnv.FfprobePath!, safProvider);
        var mkvReport = analyzer.ProbeAsync(mkvPath).GetAwaiter().GetResult();
        var vStream = mkvReport.Streams.FirstOrDefault(s => s.Type == MediaStreamType.Video);
        var aStream = mkvReport.Streams.FirstOrDefault(s => s.Type == MediaStreamType.Audio);
        var sStream = mkvReport.Streams.FirstOrDefault(s => s.Type == MediaStreamType.Subtitle);

        CheckS4(mkvReport.DurationSeconds is >= 1.5 and <= 3.5 &&
                vStream?.Codec == "h264" && vStream.Width == 320 && vStream.Height == 240,
            $"Real ffprobe + ProbeResultNormalizer extracted video metadata (h264 320x240, {mkvReport.DurationSeconds:F2}s)");
        CheckS4(aStream?.Codec == "aac" && aStream.SampleRate == 48000 && aStream.Channels == 2 && aStream.Language == "eng",
            "Real ffprobe extracted audio metadata (aac 48kHz 2ch eng)");
        CheckS4(sStream is not null && sStream.Language == "spa" &&
                (sStream.Codec?.Equals("subrip", StringComparison.OrdinalIgnoreCase) == true ||
                 sStream.Codec?.Equals("srt", StringComparison.OrdinalIgnoreCase) == true),
            $"Real ffprobe extracted embedded subtitle metadata ({sStream?.Codec} {sStream?.Language})");

        // 5. Real ffprobe on SAF content:// URI piped over stdin (zero media library copy!)
        var safProbe = analyzer.ProbeAsync(safMp4Uri).GetAwaiter().GetResult();
        CheckS4(safProbe.ViaSafPipe &&
                safProbe.Streams.Any(s => s.Type == MediaStreamType.Video && s.Codec == "h264") &&
                safProbe.Streams.Any(s => s.Type == MediaStreamType.Audio && s.Codec == "aac"),
            "Real ffprobe probed SAF content:// MP4 via pipe:0 without copying media to DataPath");

        // 6. Direct Play default + transcode refusal via real upstream StreamBuilder
        var dpEngine = new KiwaFishDirectPlayEngine(hostEnv.Encoders, allowVideoTranscoding: false, allowAudioTranscoding: false, allowRemuxing: true);
        var dpPlan = dpEngine.PlanVideoPlayback(mkvReport);
        CheckS4(dpPlan.Allowed && dpPlan.PlayMethod == PlayMethod.DirectPlay && !dpPlan.RequiresUserTranscodeOptIn,
            "Upstream StreamBuilder selects DirectPlay by default for compatible H.264/AAC MKV");

        var incompatibleProfile = new DeviceProfile
        {
            Name = "AV1-only client",
            MaxStreamingBitrate = 10_000_000,
            DirectPlayProfiles =
            [
                new DirectPlayProfile { Container = "webm", Type = DlnaProfileType.Video, VideoCodec = "av1", AudioCodec = "opus" },
            ],
            TranscodingProfiles =
            [
                new TranscodingProfile { Container = "ts", Type = DlnaProfileType.Video, VideoCodec = "av1", AudioCodec = "opus" },
            ],
        };
        var blockedPlan = dpEngine.PlanVideoPlayback(mkvReport, incompatibleProfile);
        CheckS4(!blockedPlan.Allowed && blockedPlan.RequiresUserTranscodeOptIn,
            "Blocks silent transcoding when client profile requires transcode and opt-in is OFF");

        // 7. RFC 9110 Byte-Range streaming (200, 206, 416) on BOTH POSIX and SAF
        var fullRange = KiwaFishByteRangeStreamer.ReadRange(mp4Path, null, "video/mp4");
        CheckS4(fullRange.StatusCode == 200 && fullRange.Payload.Length == mp4Bytes.Length,
            "Direct Play streamer returns 200 OK full payload on POSIX");

        var partialPosix = KiwaFishByteRangeStreamer.ReadRange(mp4Path, "bytes=16-63", "video/mp4");
        CheckS4(partialPosix.StatusCode == 206 &&
                partialPosix.ContentRangeHeader == $"bytes 16-63/{mp4Bytes.Length}" &&
                partialPosix.Payload.SequenceEqual(mp4Bytes[16..64]),
            "Direct Play streamer returns exact 206 Partial Content bytes on POSIX");

        var partialSaf = KiwaFishByteRangeStreamer.ReadRange(safMp4Uri, "bytes=16-63", "video/mp4", safProvider);
        CheckS4(partialSaf.StatusCode == 206 &&
                partialSaf.Payload.SequenceEqual(mp4Bytes[16..64]),
            "Direct Play streamer returns exact 206 Partial Content bytes on SAF content://");

        var invalidRange = KiwaFishByteRangeStreamer.ReadRange(mp4Path, $"bytes={mp4Bytes.Length + 10}-", "video/mp4");
        CheckS4(invalidRange.StatusCode == 416,
            "Direct Play streamer returns 416 Range Not Satisfiable past EOF");

        // 8. Subtitles: external discovery (POSIX + SAF), real ffmpeg extraction, real upstream SubtitleEditParser conversion
        var fileSystem = new KiwaFishFileSystemAdapter(safProvider);
        var subAdapter = new KiwaFishSubtitleAdapter(fileSystem, cacheDir, safProvider);
        var posixSubs = subAdapter.DiscoverExternalSubtitles(mkvPath);
        CheckS4(posixSubs.Count == 2 &&
                posixSubs.Any(s => s.Format == "srt" && s.Language == "spa") &&
                posixSubs.Any(s => s.Format == "vtt" && s.Language == "eng"),
            "Discovers external .srt and .vtt sidecar subtitles on POSIX");

        var safSubs = subAdapter.DiscoverExternalSubtitles(safMp4Uri);
        CheckS4(safSubs.Count == 1 && safSubs[0].IsSaf && safSubs[0].Format == "srt" && safSubs[0].Language == "spa",
            "Discovers external .srt sidecar subtitle on SAF content://");

        var extractedSrtPath = subAdapter.ExtractEmbeddedSubtitleAsync(hostEnv.FfmpegPath!, mkvPath, sStream!.Index, "srt").GetAwaiter().GetResult();
        var extractedContent = File.ReadAllText(extractedSrtPath);
        CheckS4(extractedContent.Contains("Hola KiwaFish", StringComparison.Ordinal),
            "Real ffmpeg extracted embedded SRT subtitle track from MKV");

        using (var srtStream = File.OpenRead(extractedSrtPath))
        {
            var vttText = subAdapter.ConvertSubtitleText(srtStream, "srt", "vtt");
            CheckS4(vttText.StartsWith("WEBVTT", StringComparison.Ordinal) && vttText.Contains("Hola KiwaFish", StringComparison.Ordinal),
                "Real upstream SubtitleEditParser converted extracted SRT to WebVTT");
        }

        // 9. TranscodeGuard: OFF by default, opt-in capped plan, desktop GPU rejected, low disk rejected, cleanup
        using var guard = new KiwaFishTranscodeGuard(cacheDir);
        var denied = guard.BuildHlsPlan(mkvPath, new KiwaFishTranscodePolicy(), videoCodec: "libx264", audioCodec: "aac");
        CheckS4(!denied.Allowed, "TranscodeGuard refuses video/audio transcode when OFF by default");

        var desktopDenied = guard.BuildHlsPlan(mkvPath, new KiwaFishTranscodePolicy(AllowVideoTranscoding: true), videoCodec: "h264_nvenc");
        CheckS4(!desktopDenied.Allowed && desktopDenied.Reason?.Contains("Desktop GPU", StringComparison.OrdinalIgnoreCase) == true,
            "TranscodeGuard rejects desktop GPU encoder h264_nvenc on Android");

        var lowDiskDenied = guard.BuildHlsPlan(mkvPath, new KiwaFishTranscodePolicy(AllowRemuxing: true, MinFreeDiskBytes: 512), overrideAvailableFreeBytes: 128);
        CheckS4(!lowDiskDenied.Allowed && lowDiskDenied.Reason?.Contains("Insufficient cache space", StringComparison.OrdinalIgnoreCase) == true,
            "TranscodeGuard rejects HLS plan when cache disk space is below threshold");

        var optInPlan = guard.BuildHlsPlan(mkvPath, new KiwaFishTranscodePolicy(AllowVideoTranscoding: true, AllowAudioTranscoding: true, MaxThreads: 2), videoCodec: "libx264", audioCodec: "aac");
        CheckS4(optInPlan.Allowed && optInPlan.Arguments.Contains("-threads") && optInPlan.Arguments.Contains("2"),
            "TranscodeGuard builds thread-capped HLS plan only after explicit user opt-in");

        // 10. End-to-end JSON bridge check across Stage 4 actions
        var bridgeConfig = new KiwaFishEngineConfig(
            dataDir, cacheDir, configDir, logDir, webDir,
            AllowHostFfmpegFallback: true);
        var bootstrap = new KiwaFishEngineBootstrap(bridgeConfig, safProvider);
        var bridge = new KiwaFishEngineJsonBridge(bootstrap);
        _ = bridge.HandleJson("""{"action":"start"}""");

        using (var doc = JsonDocument.Parse(bridge.HandleJson("""{"action":"media_env"}""")))
        {
            CheckS4(doc.RootElement.GetProperty("ok").GetBoolean() &&
                    doc.RootElement.GetProperty("snapshot").GetProperty("ffmpegAvailable").GetBoolean(),
                "JSON bridge media_env reports validated FFmpeg environment");
        }

        var probeCmd = JsonSerializer.Serialize(new { action = "probe_media", mediaPath = mkvPath });
        using (var doc = JsonDocument.Parse(bridge.HandleJson(probeCmd)))
        {
            CheckS4(doc.RootElement.GetProperty("ok").GetBoolean() &&
                    doc.RootElement.GetProperty("data").GetProperty("streamCount").GetInt32() >= 3,
                "JSON bridge probe_media returns real streams");
        }

        var playCmd = JsonSerializer.Serialize(new { action = "plan_playback", mediaPath = mkvPath });
        using (var doc = JsonDocument.Parse(bridge.HandleJson(playCmd)))
        {
            CheckS4(doc.RootElement.GetProperty("ok").GetBoolean() &&
                    doc.RootElement.GetProperty("data").GetProperty("playMethod").GetString() == "DirectPlay",
                "JSON bridge plan_playback selects DirectPlay");
        }

        var subCmd = JsonSerializer.Serialize(new { action = "extract_subtitle", mediaPath = mkvPath, streamIndex = sStream.Index, outputFormat = "vtt" });
        using (var doc = JsonDocument.Parse(bridge.HandleJson(subCmd)))
        {
            var outVtt = doc.RootElement.GetProperty("data").GetProperty("outputPath").GetString();
            CheckS4(doc.RootElement.GetProperty("ok").GetBoolean() && outVtt is not null && File.ReadAllText(outVtt).Contains("WEBVTT", StringComparison.Ordinal),
                "JSON bridge extract_subtitle extracts WebVTT via real ffmpeg");
        }

        var tcCmd = JsonSerializer.Serialize(new { action = "transcode_plan", mediaPath = mkvPath, videoCodec = "libx264", audioCodec = "aac" });
        using (var doc = JsonDocument.Parse(bridge.HandleJson(tcCmd)))
        {
            CheckS4(!doc.RootElement.GetProperty("ok").GetBoolean(),
                "JSON bridge transcode_plan blocks transcoding by default");
        }

        _ = bridge.HandleJson("""{"action":"stop"}""");
        CheckS4(!Directory.EnumerateFiles(Path.Combine(cacheDir, "subtitles")).Any(),
            "Engine stop cleans up extracted temporary subtitle cache");

        return countBefore;
    }

    private static void RunFfmpeg(string ffmpegPath, IReadOnlyList<string> args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = ffmpegPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start ffmpeg.");
        var stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit(30_000);
        if (proc.ExitCode != 0)
        {
            throw new InvalidOperationException($"ffmpeg fixture generation failed ({proc.ExitCode}): {stderr}");
        }
    }

    private sealed class Stage4SafProvider(string treeRoot, IReadOnlyDictionary<string, byte[]> files) : ISafDocumentProvider
    {
        public bool HasPersistentPermission(string uriOrTree) => uriOrTree.StartsWith(treeRoot, StringComparison.Ordinal);

        public IReadOnlyList<FileSystemMetadata> EnumerateChildren(string treeUri) =>
            HasPersistentPermission(treeUri)
                ? files.Select(kv => new FileSystemMetadata
                {
                    FullName = kv.Key,
                    Name = kv.Key[(kv.Key.LastIndexOf('/') + 1)..],
                    IsDirectory = false,
                    Exists = true,
                    Length = kv.Value.Length,
                }).ToList()
                : [];

        public FileSystemMetadata? GetMetadata(string pathOrUri)
        {
            if (string.Equals(pathOrUri, treeRoot, StringComparison.Ordinal))
            {
                return new FileSystemMetadata { FullName = treeRoot, Name = "media", IsDirectory = true, Exists = true };
            }

            if (files.TryGetValue(pathOrUri, out var bytes))
            {
                return new FileSystemMetadata
                {
                    FullName = pathOrUri,
                    Name = pathOrUri[(pathOrUri.LastIndexOf('/') + 1)..],
                    IsDirectory = false,
                    Exists = true,
                    Length = bytes.Length,
                };
            }

            return null;
        }

        public bool Exists(string pathOrUri) => GetMetadata(pathOrUri)?.Exists == true;

        public Stream OpenReadStream(string documentUri) =>
            files.TryGetValue(documentUri, out var bytes)
                ? new MemoryStream(bytes, writable: false)
                : throw new FileNotFoundException(documentUri);
    }
}
