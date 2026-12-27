using System.Diagnostics;
using System.Globalization;
using System.Text;
using KiwaFish.Android.Adapters.Storage;
using MediaBrowser.MediaEncoding.Subtitles;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging.Abstractions;
using Nikse.SubtitleEdit.Core.SubtitleFormats;

namespace KiwaFish.Android.Adapters.Media;

public sealed record KiwaFishExternalSubtitle(
    string PathOrUri,
    string Format,
    string? Language,
    bool IsForced,
    bool IsDefault,
    bool IsSaf);

/// <summary>
/// Manages external subtitle discovery (POSIX + SAF), real <c>ffmpeg</c> embedded
/// subtitle extraction/conversion, and text parsing/conversion using upstream
/// Jellyfin <see cref="SubtitleEditParser"/> (<c>libse</c>).
/// </summary>
public sealed class KiwaFishSubtitleAdapter
{
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".srt", ".ass", ".ssa", ".vtt", ".sub", ".idx",
    };

    private readonly IFileSystem _fileSystem;
    private readonly ISafDocumentProvider? _safProvider;
    private readonly string _subtitleCacheDir;
    private readonly SubtitleEditParser _parser;

    public KiwaFishSubtitleAdapter(
        IFileSystem fileSystem,
        string cachePath,
        ISafDocumentProvider? safProvider = null)
    {
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _safProvider = safProvider;
        _subtitleCacheDir = Path.Combine(cachePath, "subtitles");
        Directory.CreateDirectory(_subtitleCacheDir);
        _parser = new SubtitleEditParser(NullLogger<SubtitleEditParser>.Instance);
    }

    public IReadOnlyList<KiwaFishExternalSubtitle> DiscoverExternalSubtitles(string mediaPathOrUri)
    {
        var isSaf = KiwaFishFileSystemAdapter.IsContentUri(mediaPathOrUri);
        var dir = GetParentDirectoryOrUri(mediaPathOrUri, isSaf);
        if (string.IsNullOrWhiteSpace(dir))
        {
            return [];
        }

        var mediaFileName = GetBaseNameWithoutExtension(mediaPathOrUri, isSaf);
        if (string.IsNullOrWhiteSpace(mediaFileName))
        {
            return [];
        }

        var results = new List<KiwaFishExternalSubtitle>();
        foreach (var entry in _fileSystem.GetFiles(dir, false))
        {
            var ext = Path.GetExtension(entry.Name);
            if (!SupportedExtensions.Contains(ext))
            {
                continue;
            }

            var subBase = Path.GetFileNameWithoutExtension(entry.Name);
            if (!subBase.Equals(mediaFileName, StringComparison.OrdinalIgnoreCase) &&
                !subBase.StartsWith(mediaFileName + ".", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var suffix = subBase.Length > mediaFileName.Length
                ? subBase[(mediaFileName.Length + 1)..]
                : string.Empty;

            var tokens = suffix.Split('.', StringSplitOptions.RemoveEmptyEntries);
            var isForced = tokens.Any(t => t.Equals("forced", StringComparison.OrdinalIgnoreCase));
            var isDefault = tokens.Any(t => t.Equals("default", StringComparison.OrdinalIgnoreCase));
            var lang = tokens.FirstOrDefault(t =>
                !t.Equals("forced", StringComparison.OrdinalIgnoreCase) &&
                !t.Equals("default", StringComparison.OrdinalIgnoreCase) &&
                !t.Equals("sdh", StringComparison.OrdinalIgnoreCase) &&
                !t.Equals("hi", StringComparison.OrdinalIgnoreCase) &&
                t.Length is 2 or 3);

            results.Add(new KiwaFishExternalSubtitle(
                PathOrUri: entry.FullName,
                Format: ext.TrimStart('.').ToLowerInvariant(),
                Language: lang?.ToLowerInvariant(),
                IsForced: isForced,
                IsDefault: isDefault,
                IsSaf: isSaf || KiwaFishFileSystemAdapter.IsContentUri(entry.FullName)));
        }

        return results;
    }

    public string ConvertSubtitleText(Stream inputStream, string inputFormat, string outputFormat)
    {
        ArgumentNullException.ThrowIfNull(inputStream);
        var normalizedInput = NormalizeFormat(inputFormat);
        var normalizedOutput = NormalizeFormat(outputFormat);

        var parsed = _parser.Parse(inputStream, normalizedInput.TrimStart('.'));
        SubtitleFormat writer = normalizedOutput switch
        {
            ".srt" or ".subrip" => new SubRip(),
            ".vtt" or ".webvtt" => new WebVTT(),
            ".ass" => new AdvancedSubStationAlpha(),
            ".ssa" => new SubStationAlpha(),
            _ => throw new NotSupportedException($"Unsupported subtitle output format '{outputFormat}'."),
        };

        return writer.ToText(parsed, "kiwafish");
    }

    public async Task<string> ExtractEmbeddedSubtitleAsync(
        string ffmpegPath,
        string mediaPathOrUri,
        int streamIndex,
        string outputFormat,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(ffmpegPath) || !File.Exists(ffmpegPath))
        {
            throw new FileNotFoundException("Real ffmpeg executable is required for subtitle extraction.", ffmpegPath);
        }

        var isSaf = KiwaFishFileSystemAdapter.IsContentUri(mediaPathOrUri);
        if (isSaf && (_safProvider is null || !_safProvider.HasPersistentPermission(mediaPathOrUri)))
        {
            throw new UnauthorizedAccessException($"Persistent SAF permission is missing or revoked for '{mediaPathOrUri}'.");
        }

        var ext = NormalizeFormat(outputFormat);
        var codec = ext switch
        {
            ".srt" => "srt",
            ".vtt" => "webvtt",
            ".ass" => "ass",
            ".ssa" => "ssa",
            _ => throw new NotSupportedException($"Unsupported embedded subtitle extraction format '{outputFormat}'."),
        };

        var outPath = Path.Combine(_subtitleCacheDir, $"sub_{streamIndex}_{Guid.NewGuid():N}{ext}");
        var psi = new ProcessStartInfo
        {
            FileName = ffmpegPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardInput = isSaf,
            StandardErrorEncoding = Encoding.UTF8,
        };

        psi.ArgumentList.Add("-y");
        psi.ArgumentList.Add("-i");
        psi.ArgumentList.Add(isSaf ? "pipe:0" : mediaPathOrUri);
        psi.ArgumentList.Add("-map");
        psi.ArgumentList.Add($"0:{streamIndex.ToString(CultureInfo.InvariantCulture)}");
        psi.ArgumentList.Add("-c:s");
        psi.ArgumentList.Add(codec);
        psi.ArgumentList.Add(outPath);

        using var process = new Process { StartInfo = psi };
        process.Start();
        try
        {
            var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
            if (isSaf)
            {
                try
                {
                    await using var stdin = process.StandardInput.BaseStream;
                    await using var safStream = _safProvider!.OpenReadStream(mediaPathOrUri);
                    await safStream.CopyToAsync(stdin, cancellationToken).ConfigureAwait(false);
                }
                catch (IOException)
                {
                }
            }

            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            var stderr = await stderrTask.ConfigureAwait(false);
            if (process.ExitCode != 0 || !File.Exists(outPath))
            {
                TryDelete(outPath);
                throw new InvalidOperationException($"ffmpeg subtitle extraction failed (exit {process.ExitCode}): {stderr.Trim()}");
            }

            return outPath;
        }
        catch
        {
            TryKill(process);
            TryDelete(outPath);
            throw;
        }
    }

    public int CleanupCache()
    {
        if (!Directory.Exists(_subtitleCacheDir))
        {
            return 0;
        }

        var count = 0;
        foreach (var file in Directory.EnumerateFiles(_subtitleCacheDir))
        {
            TryDelete(file);
            count++;
        }

        return count;
    }

    private static string NormalizeFormat(string fmt)
    {
        var lower = fmt.Trim().TrimStart('.').ToLowerInvariant();
        return lower switch
        {
            "subrip" or "srt" => ".srt",
            "webvtt" or "vtt" => ".vtt",
            "ass" => ".ass",
            "ssa" => ".ssa",
            "mov_text" => ".srt",
            _ => "." + lower,
        };
    }

    private static void TryKill(Process p)
    {
        try
        {
            if (!p.HasExited)
            {
                p.Kill(entireProcessTree: true);
            }
        }
        catch
        {
        }
    }

    private static string? GetParentDirectoryOrUri(string pathOrUri, bool isSaf)
    {
        if (isSaf)
        {
            var lastSlash = pathOrUri.LastIndexOf('/');
            return lastSlash > "content://".Length ? pathOrUri[..lastSlash] : null;
        }

        return Path.GetDirectoryName(pathOrUri);
    }

    private static string GetBaseNameWithoutExtension(string pathOrUri, bool isSaf)
    {
        var name = isSaf
            ? pathOrUri[(pathOrUri.LastIndexOf('/') + 1)..]
            : Path.GetFileName(pathOrUri);
        return Path.GetFileNameWithoutExtension(name);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
        }
    }
}
