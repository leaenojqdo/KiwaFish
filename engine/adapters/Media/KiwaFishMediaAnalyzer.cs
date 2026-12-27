using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Jellyfin.Data.Enums;
using Jellyfin.Extensions.Json;
using Jellyfin.Extensions.Json.Converters;
using KiwaFish.Android.Adapters.Storage;
using MediaBrowser.MediaEncoding.Probing;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Globalization;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.Logging.Abstractions;

namespace KiwaFish.Android.Adapters.Media;

public sealed record KiwaFishMediaProbeReport(
    string SourcePath,
    bool ViaSafPipe,
    string Container,
    long? RunTimeTicks,
    double? DurationSeconds,
    long? SizeBytes,
    int? Bitrate,
    IReadOnlyList<MediaStream> Streams,
    IReadOnlyList<ChapterInfo> Chapters,
    MediaInfo UpstreamMediaInfo);

/// <summary>
/// Executes real <c>ffprobe</c> with safe <see cref="ProcessStartInfo.ArgumentList"/>
/// (matching upstream flags) and normalizes output through real upstream
/// <see cref="FFProbeHelpers"/> and <see cref="ProbeResultNormalizer"/>.
/// Supports SAF <c>content://</c> URIs via <c>pipe:0</c> without copying media libraries.
/// </summary>
public sealed class KiwaFishMediaAnalyzer
{
    private static readonly JsonSerializerOptions ProbeJsonOptions = CreateProbeJsonOptions();

    private readonly string _ffprobePath;
    private readonly ISafDocumentProvider? _safProvider;
    private readonly ProbeResultNormalizer _normalizer;
    private readonly int _threads;

    private static JsonSerializerOptions CreateProbeJsonOptions()
    {
        var opts = new JsonSerializerOptions(JsonDefaults.Options);
        opts.Converters.Add(new JsonBoolStringConverter());
        return opts;
    }

    public KiwaFishMediaAnalyzer(
        string ffprobePath,
        ISafDocumentProvider? safProvider = null,
        ILocalizationManager? localization = null,
        int threads = 2)
    {
        if (string.IsNullOrWhiteSpace(ffprobePath) || !File.Exists(ffprobePath))
        {
            throw new FileNotFoundException("Real ffprobe executable is required for media analysis.", ffprobePath);
        }

        _ffprobePath = ffprobePath;
        _safProvider = safProvider;
        _normalizer = new ProbeResultNormalizer(NullLogger.Instance, localization ?? new KiwaFishLocalizationManager());
        _threads = Math.Clamp(threads, 1, 4);
    }

    public async Task<KiwaFishMediaProbeReport> ProbeAsync(
        string pathOrUri,
        bool isAudio = false,
        bool extractChapters = true,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pathOrUri);

        var isSaf = KiwaFishFileSystemAdapter.IsContentUri(pathOrUri);
        if (isSaf && _safProvider is null)
        {
            throw new InvalidOperationException("ISafDocumentProvider is required to probe SAF content:// URIs.");
        }

        if (isSaf && !_safProvider!.HasPersistentPermission(pathOrUri))
        {
            throw new UnauthorizedAccessException($"Persistent SAF permission is missing or revoked for '{pathOrUri}'.");
        }

        if (!isSaf && !File.Exists(pathOrUri))
        {
            throw new FileNotFoundException("Media file not found.", pathOrUri);
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout ?? TimeSpan.FromSeconds(30));

        var psi = new ProcessStartInfo
        {
            FileName = _ffprobePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = isSaf,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        // Match upstream MediaEncoder.cs ffprobe flags using ArgumentList to prevent shell injection.
        psi.ArgumentList.Add("-analyzeduration");
        psi.ArgumentList.Add("10000000");
        psi.ArgumentList.Add("-probesize");
        psi.ArgumentList.Add("10000000");
        psi.ArgumentList.Add("-i");
        psi.ArgumentList.Add(isSaf ? "pipe:0" : pathOrUri);
        psi.ArgumentList.Add("-threads");
        psi.ArgumentList.Add(_threads.ToString(CultureInfo.InvariantCulture));
        psi.ArgumentList.Add("-v");
        psi.ArgumentList.Add("warning");
        psi.ArgumentList.Add("-print_format");
        psi.ArgumentList.Add("json");
        psi.ArgumentList.Add("-show_streams");
        if (extractChapters)
        {
            psi.ArgumentList.Add("-show_chapters");
        }

        psi.ArgumentList.Add("-show_format");

        using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        process.Start();

        try
        {
            var stderrTask = process.StandardError.ReadToEndAsync(cts.Token);
            using var outputMs = new MemoryStream();
            var stdoutTask = process.StandardOutput.BaseStream.CopyToAsync(outputMs, cts.Token);

            Task? pipeInputTask = null;
            if (isSaf)
            {
                pipeInputTask = PumpSafToStdinAsync(pathOrUri, process.StandardInput.BaseStream, cts.Token);
            }

            if (pipeInputTask is not null)
            {
                // Ignore broken pipe when ffprobe finishes probing header early without reading the whole file.
                try
                {
                    await pipeInputTask.ConfigureAwait(false);
                }
                catch (IOException)
                {
                }
            }

            await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
            await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);

            var stderr = await stderrTask.ConfigureAwait(false);
            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException(
                    $"ffprobe exited with code {process.ExitCode} for '{pathOrUri}': {stderr.Trim()}");
            }

            outputMs.Position = 0;
            var rawResult = await JsonSerializer.DeserializeAsync<InternalMediaInfoResult>(
                outputMs,
                ProbeJsonOptions,
                cts.Token).ConfigureAwait(false);

            if (rawResult is null || (rawResult.Streams is null && rawResult.Format is null))
            {
                throw new InvalidOperationException($"ffprobe returned empty streams/format for '{pathOrUri}'.");
            }

            FFProbeHelpers.NormalizeFFProbeResult(rawResult);

            var protocol = isSaf ? MediaProtocol.File : MediaProtocol.File;
            var mediaInfo = _normalizer.GetMediaInfo(
                rawResult,
                videoType: isAudio ? null : VideoType.VideoFile,
                isAudio: isAudio,
                path: pathOrUri,
                protocol: protocol);

            long? sizeBytes = null;
            if (!isSaf)
            {
                sizeBytes = new FileInfo(pathOrUri).Length;
            }
            else if (long.TryParse(rawResult.Format?.Size, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedSize))
            {
                sizeBytes = parsedSize;
            }

            var container = mediaInfo.Container
                ?? rawResult.Format?.FormatName?.Split(',', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()
                ?? "unknown";

            var durationSeconds = mediaInfo.RunTimeTicks.HasValue
                ? mediaInfo.RunTimeTicks.Value / (double)TimeSpan.TicksPerSecond
                : (double?)null;

            return new KiwaFishMediaProbeReport(
                SourcePath: pathOrUri,
                ViaSafPipe: isSaf,
                Container: container,
                RunTimeTicks: mediaInfo.RunTimeTicks,
                DurationSeconds: durationSeconds,
                SizeBytes: sizeBytes,
                Bitrate: mediaInfo.Bitrate,
                Streams: mediaInfo.MediaStreams?.ToList() ?? [],
                Chapters: mediaInfo.Chapters?.ToList() ?? [],
                UpstreamMediaInfo: mediaInfo);
        }
        catch
        {
            TryKill(process);
            throw;
        }
    }

    private async Task PumpSafToStdinAsync(string uri, Stream stdin, CancellationToken cancellationToken)
    {
        await using (stdin.ConfigureAwait(false))
        await using (var safStream = _safProvider!.OpenReadStream(uri))
        {
            var buffer = new byte[64 * 1024];
            int read;
            while ((read = await safStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                await stdin.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            }

            await stdin.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
        }
    }
}
