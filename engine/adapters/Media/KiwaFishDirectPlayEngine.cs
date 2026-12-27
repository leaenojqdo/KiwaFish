using System.Globalization;
using KiwaFish.Android.Adapters.Storage;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Session;
using Microsoft.Extensions.Logging.Abstractions;

namespace KiwaFish.Android.Adapters.Media;

public sealed record KiwaFishPlaybackPlan(
    string SourcePath,
    PlayMethod PlayMethod,
    bool Allowed,
    string Container,
    string? VideoCodec,
    string? AudioCodec,
    TranscodeReason TranscodeReasons,
    bool RequiresUserTranscodeOptIn,
    string Reason,
    string MimeType,
    bool SupportsByteRanges);

public sealed record KiwaFishByteRangeResult(
    int StatusCode,
    string? ContentRangeHeader,
    string AcceptRangesHeader,
    long Start,
    long End,
    long TotalLength,
    long ContentLength,
    string ContentType,
    byte[] Payload);

/// <summary>
/// Implements upstream <see cref="ITranscoderSupport"/> reflecting actual probed capabilities
/// AND KiwaFish's explicit transcode opt-in flags.
/// </summary>
public sealed class KiwaFishTranscoderSupport : ITranscoderSupport
{
    private readonly HashSet<string> _encoders;
    private readonly bool _allowAudioTranscoding;

    public KiwaFishTranscoderSupport(IEnumerable<string> availableEncoders, bool allowAudioTranscoding)
    {
        _encoders = new HashSet<string>(availableEncoders, StringComparer.OrdinalIgnoreCase);
        _allowAudioTranscoding = allowAudioTranscoding;
    }

    public bool CanEncodeToAudioCodec(string codec)
    {
        if (!_allowAudioTranscoding || string.IsNullOrWhiteSpace(codec))
        {
            return false;
        }

        return codec.ToLowerInvariant() switch
        {
            "aac" => _encoders.Contains("aac") || _encoders.Contains("libfdk_aac"),
            "mp3" => _encoders.Contains("libmp3lame") || _encoders.Contains("mp3"),
            "opus" => _encoders.Contains("libopus") || _encoders.Contains("opus"),
            "vorbis" => _encoders.Contains("libvorbis") || _encoders.Contains("vorbis"),
            "flac" => _encoders.Contains("flac"),
            "ac3" => _encoders.Contains("ac3"),
            _ => _encoders.Contains(codec),
        };
    }

    public bool CanEncodeToSubtitleCodec(string codec) =>
        codec.ToLowerInvariant() is "srt" or "subrip" or "ass" or "ssa" or "vtt" or "webvtt";

    public bool CanExtractSubtitles(string codec) =>
        codec.ToLowerInvariant() is "srt" or "subrip" or "ass" or "ssa" or "vtt" or "webvtt" or "mov_text" or "pgssub" or "dvdsub";
}

/// <summary>
/// Direct-Play-first playback planner powered by upstream <see cref="StreamBuilder"/>.
/// Never silently enables transcoding unless the user explicitly opted in via policy.
/// </summary>
public sealed class KiwaFishDirectPlayEngine
{
    private readonly StreamBuilder _streamBuilder;
    private readonly bool _allowVideoTranscoding;
    private readonly bool _allowAudioTranscoding;
    private readonly bool _allowRemuxing;

    public KiwaFishDirectPlayEngine(
        IEnumerable<string> availableEncoders,
        bool allowVideoTranscoding = false,
        bool allowAudioTranscoding = false,
        bool allowRemuxing = true)
    {
        _allowVideoTranscoding = allowVideoTranscoding;
        _allowAudioTranscoding = allowAudioTranscoding;
        _allowRemuxing = allowRemuxing;
        var support = new KiwaFishTranscoderSupport(availableEncoders, allowAudioTranscoding);
        _streamBuilder = new StreamBuilder(support, NullLogger.Instance);
    }

    public KiwaFishPlaybackPlan PlanVideoPlayback(
        KiwaFishMediaProbeReport probe,
        DeviceProfile? profile = null,
        bool forceDirectPlay = false)
    {
        ArgumentNullException.ThrowIfNull(probe);

        var effectiveProfile = profile ?? BuildDefaultAndroidDirectPlayProfile();
        var videoStream = probe.Streams.FirstOrDefault(s => s.Type == MediaStreamType.Video);
        var audioStream = probe.Streams.FirstOrDefault(s => s.Type == MediaStreamType.Audio);

        var mediaSource = new MediaSourceInfo
        {
            Id = "kiwafish-primary",
            Path = probe.SourcePath,
            Protocol = probe.UpstreamMediaInfo.Path is not null
                ? MediaBrowser.Model.MediaInfo.MediaProtocol.File
                : MediaBrowser.Model.MediaInfo.MediaProtocol.File,
            Container = probe.Container,
            Size = probe.SizeBytes,
            RunTimeTicks = probe.RunTimeTicks,
            Bitrate = probe.Bitrate,
            SupportsDirectPlay = true,
            SupportsDirectStream = _allowRemuxing,
            SupportsTranscoding = _allowVideoTranscoding || _allowAudioTranscoding,
            MediaStreams = probe.Streams.ToList(),
        };

        var options = new MediaOptions
        {
            ItemId = Guid.NewGuid(),
            MediaSources = [mediaSource],
            MediaSourceId = mediaSource.Id,
            Profile = effectiveProfile,
            Context = EncodingContext.Streaming,
            ForceDirectPlay = forceDirectPlay,
            EnableDirectPlay = true,
            EnableDirectStream = _allowRemuxing,
            AllowVideoStreamCopy = _allowRemuxing,
            AllowAudioStreamCopy = _allowRemuxing,
        };

        var streamInfo = _streamBuilder.GetOptimalVideoStream(options);
        var mimeType = ResolveMimeType(probe.Container);

        if (streamInfo is null)
        {
            return new KiwaFishPlaybackPlan(
                SourcePath: probe.SourcePath,
                PlayMethod: PlayMethod.Transcode,
                Allowed: false,
                Container: probe.Container,
                VideoCodec: videoStream?.Codec,
                AudioCodec: audioStream?.Codec,
                TranscodeReasons: TranscodeReason.ContainerNotSupported,
                RequiresUserTranscodeOptIn: true,
                Reason: "Client profile cannot Direct Play this media and transcoding is disabled by default.",
                MimeType: mimeType,
                SupportsByteRanges: true);
        }

        var method = streamInfo.PlayMethod;
        var reasons = streamInfo.TranscodeReasons;

        if (method == PlayMethod.Transcode && !_allowVideoTranscoding && !_allowAudioTranscoding)
        {
            return new KiwaFishPlaybackPlan(
                SourcePath: probe.SourcePath,
                PlayMethod: method,
                Allowed: false,
                Container: probe.Container,
                VideoCodec: videoStream?.Codec,
                AudioCodec: audioStream?.Codec,
                TranscodeReasons: reasons,
                RequiresUserTranscodeOptIn: true,
                Reason: $"Requires transcoding ({reasons}), blocked because transcoding is OFF by default in KiwaFish.",
                MimeType: mimeType,
                SupportsByteRanges: true);
        }

        if (method == PlayMethod.DirectStream && !_allowRemuxing)
        {
            return new KiwaFishPlaybackPlan(
                SourcePath: probe.SourcePath,
                PlayMethod: method,
                Allowed: false,
                Container: probe.Container,
                VideoCodec: videoStream?.Codec,
                AudioCodec: audioStream?.Codec,
                TranscodeReasons: reasons,
                RequiresUserTranscodeOptIn: true,
                Reason: $"Requires remuxing/DirectStream ({reasons}), disabled by current policy.",
                MimeType: mimeType,
                SupportsByteRanges: true);
        }

        return new KiwaFishPlaybackPlan(
            SourcePath: probe.SourcePath,
            PlayMethod: method,
            Allowed: true,
            Container: streamInfo.Container ?? probe.Container,
            VideoCodec: videoStream?.Codec,
            AudioCodec: audioStream?.Codec,
            TranscodeReasons: reasons,
            RequiresUserTranscodeOptIn: false,
            Reason: method == PlayMethod.DirectPlay
                ? "Direct Play selected (zero recoding)."
                : $"{method} selected under explicit user policy.",
            MimeType: mimeType,
            SupportsByteRanges: true);
    }

    public static DeviceProfile BuildDefaultAndroidDirectPlayProfile() => new()
    {
        Name = "KiwaFish DirectPlay Default",
        MaxStreamingBitrate = 120_000_000,
        DirectPlayProfiles =
        [
            new DirectPlayProfile
            {
                Container = "mp4,m4v,mov,mkv,webm,ts",
                Type = DlnaProfileType.Video,
                VideoCodec = "h264,hevc,vp8,vp9,av1,mpeg4",
                AudioCodec = "aac,mp3,opus,vorbis,flac,ac3,eac3",
            },
            new DirectPlayProfile
            {
                Container = "mp3,flac,ogg,opus,m4a,aac,wav",
                Type = DlnaProfileType.Audio,
            },
        ],
        SubtitleProfiles =
        [
            new SubtitleProfile { Format = "srt", Method = SubtitleDeliveryMethod.External },
            new SubtitleProfile { Format = "vtt", Method = SubtitleDeliveryMethod.External },
            new SubtitleProfile { Format = "ass", Method = SubtitleDeliveryMethod.External },
            new SubtitleProfile { Format = "ssa", Method = SubtitleDeliveryMethod.External },
            new SubtitleProfile { Format = "srt", Method = SubtitleDeliveryMethod.Embed },
            new SubtitleProfile { Format = "ass", Method = SubtitleDeliveryMethod.Embed },
            new SubtitleProfile { Format = "mov_text", Method = SubtitleDeliveryMethod.Embed },
        ],
    };

    public static string ResolveMimeType(string? container)
    {
        var primary = container?.Split(',', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim().ToLowerInvariant();
        return primary switch
        {
            "mp4" or "m4v" => "video/mp4",
            "mov" => "video/quicktime",
            "mkv" or "matroska" => "video/x-matroska",
            "webm" => "video/webm",
            "ts" or "mpegts" => "video/mp2t",
            "avi" => "video/x-msvideo",
            "mp3" => "audio/mpeg",
            "flac" => "audio/flac",
            "ogg" => "audio/ogg",
            "opus" => "audio/opus",
            "wav" => "audio/wav",
            "m4a" or "aac" => "audio/mp4",
            _ => "application/octet-stream",
        };
    }
}

/// <summary>
/// RFC 9110 byte-range streamer for Direct Play serving over both POSIX files and SAF streams.
/// Handles <c>200 OK</c>, <c>206 Partial Content</c>, and <c>416 Range Not Satisfiable</c>.
/// </summary>
public static class KiwaFishByteRangeStreamer
{
    public static KiwaFishByteRangeResult ReadRange(
        string pathOrUri,
        string? rangeHeader,
        string contentType,
        ISafDocumentProvider? safProvider = null,
        long? knownTotalLength = null)
    {
        var isSaf = KiwaFishFileSystemAdapter.IsContentUri(pathOrUri);
        if (isSaf && safProvider is null)
        {
            throw new InvalidOperationException("ISafDocumentProvider is required to stream SAF content:// URIs.");
        }

        if (isSaf && !safProvider!.HasPersistentPermission(pathOrUri))
        {
            throw new UnauthorizedAccessException($"Persistent SAF permission is missing or revoked for '{pathOrUri}'.");
        }

        using var stream = isSaf
            ? safProvider!.OpenReadStream(pathOrUri)
            : new FileStream(pathOrUri, FileMode.Open, FileAccess.Read, FileShare.Read);

        var totalLength = knownTotalLength ?? (stream.CanSeek ? stream.Length : MeasureStreamLength(stream));

        if (string.IsNullOrWhiteSpace(rangeHeader))
        {
            var all = ReadExact(stream, 0, totalLength);
            return new KiwaFishByteRangeResult(
                StatusCode: 200,
                ContentRangeHeader: null,
                AcceptRangesHeader: "bytes",
                Start: 0,
                End: Math.Max(0, totalLength - 1),
                TotalLength: totalLength,
                ContentLength: all.Length,
                ContentType: contentType,
                Payload: all);
        }

        if (!TryParseSingleByteRange(rangeHeader, totalLength, out var start, out var end))
        {
            return new KiwaFishByteRangeResult(
                StatusCode: 416,
                ContentRangeHeader: $"bytes */{totalLength}",
                AcceptRangesHeader: "bytes",
                Start: 0,
                End: 0,
                TotalLength: totalLength,
                ContentLength: 0,
                ContentType: contentType,
                Payload: []);
        }

        var count = end - start + 1;
        var payload = ReadExact(stream, start, count);
        return new KiwaFishByteRangeResult(
            StatusCode: 206,
            ContentRangeHeader: $"bytes {start}-{end}/{totalLength}",
            AcceptRangesHeader: "bytes",
            Start: start,
            End: end,
            TotalLength: totalLength,
            ContentLength: payload.Length,
            ContentType: contentType,
            Payload: payload);
    }

    public static bool TryParseSingleByteRange(string rangeHeader, long totalLength, out long start, out long end)
    {
        start = 0;
        end = 0;
        if (totalLength <= 0 || !rangeHeader.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var spec = rangeHeader["bytes=".Length..].Trim();
        if (spec.Contains(','))
        {
            return false; // Single range serving
        }

        var dash = spec.IndexOf('-');
        if (dash < 0)
        {
            return false;
        }

        var left = spec[..dash].Trim();
        var right = spec[(dash + 1)..].Trim();

        if (left.Length == 0 && right.Length == 0)
        {
            return false;
        }

        if (left.Length == 0)
        {
            if (!long.TryParse(right, NumberStyles.None, CultureInfo.InvariantCulture, out var suffix) || suffix <= 0)
            {
                return false;
            }

            start = Math.Max(0, totalLength - suffix);
            end = totalLength - 1;
            return true;
        }

        if (!long.TryParse(left, NumberStyles.None, CultureInfo.InvariantCulture, out start) || start < 0 || start >= totalLength)
        {
            return false;
        }

        if (right.Length == 0)
        {
            end = totalLength - 1;
            return true;
        }

        if (!long.TryParse(right, NumberStyles.None, CultureInfo.InvariantCulture, out end) || end < start)
        {
            return false;
        }

        end = Math.Min(end, totalLength - 1);
        return true;
    }

    private static byte[] ReadExact(Stream stream, long offset, long length)
    {
        if (stream.CanSeek)
        {
            stream.Seek(offset, SeekOrigin.Begin);
        }
        else if (offset > 0)
        {
            var skipBuf = new byte[16 * 1024];
            var remainingSkip = offset;
            while (remainingSkip > 0)
            {
                var skipped = stream.Read(skipBuf, 0, (int)Math.Min(skipBuf.Length, remainingSkip));
                if (skipped <= 0)
                {
                    break;
                }

                remainingSkip -= skipped;
            }
        }

        var result = new byte[length];
        var totalRead = 0;
        while (totalRead < length)
        {
            var read = stream.Read(result, totalRead, (int)(length - totalRead));
            if (read <= 0)
            {
                break;
            }

            totalRead += read;
        }

        return totalRead == length ? result : result[..totalRead];
    }

    private static long MeasureStreamLength(Stream stream)
    {
        var buffer = new byte[16 * 1024];
        long total = 0;
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += read;
        }

        return total;
    }
}
