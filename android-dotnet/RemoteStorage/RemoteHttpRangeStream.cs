using System.Net;
using System.Net.Http.Headers;

namespace KiwaFish.AndroidHost;

/// <summary>
/// Read-only HTTP stream for KiwaSync's loopback rclone serve endpoint.
/// Keeps one open-ended Range response for sequential reads and reopens it on seek.
/// </summary>
internal sealed class RemoteHttpRangeStream : Stream
{
    private static readonly HttpClient Client = CreateClient();
    private readonly RemoteServerInfo _server;
    private readonly long _length;
    private readonly string _relativePath;
    private HttpResponseMessage? _response;
    private Stream? _input;
    private long _position;
    private bool _disposed;

    public RemoteHttpRangeStream(RemoteServerInfo server, string relativePath, long knownLength)
    {
        _server = server;
        _relativePath = relativePath;
        _length = knownLength;
    }

    public override bool CanRead => !_disposed;
    public override bool CanSeek => !_disposed && _length >= 0;
    public override bool CanWrite => false;
    public override long Length => _length >= 0 ? _length : throw new NotSupportedException("El servidor remoto no informó el tamaño.");
    public override long Position
    {
        get => _position;
        set
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!CanSeek) throw new NotSupportedException("El recurso remoto no admite seek.");
            if (value < 0) throw new ArgumentOutOfRangeException(nameof(value));
            if (_position == value) return;
            _position = value;
            CloseResponse();
        }
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        ValidateBuffer(buffer, offset, count);
        return ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None)
            .AsTask().GetAwaiter().GetResult();
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (buffer.Length == 0 || (_length >= 0 && _position >= _length)) return 0;
        using var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        readTimeout.CancelAfter(TimeSpan.FromSeconds(45));
        await EnsureResponseAsync(readTimeout.Token).ConfigureAwait(false);
        var count = _length >= 0 ? (int)Math.Min(buffer.Length, _length - _position) : buffer.Length;
        var read = await _input!.ReadAsync(buffer[..count], readTimeout.Token).ConfigureAwait(false);
        if (read > 0)
            _position += read;
        else if (_length >= 0 && _position < _length)
            throw new EndOfStreamException("El servidor rclone terminó el archivo antes del tamaño anunciado.");
        return read;
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!CanSeek) throw new NotSupportedException("El recurso remoto no admite seek.");
        var target = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => checked(_position + offset),
            SeekOrigin.End => checked(_length + offset),
            _ => throw new ArgumentOutOfRangeException(nameof(origin)),
        };
        if (target < 0) throw new IOException("No se puede posicionar antes del inicio del recurso.");
        Position = target;
        return _position;
    }

    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    private async Task EnsureResponseAsync(CancellationToken cancellationToken)
    {
        if (_input is not null) return;
        var url = BuildItemUrl(_server.BaseUrl, _relativePath);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.AcceptEncoding.ParseAdd("identity");
        if (_server.Authorization is { Length: > 0 } authorization)
            request.Headers.TryAddWithoutValidation("Authorization", authorization);
        if (CanSeek)
            request.Headers.Range = new RangeHeaderValue(_position, null);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        HttpResponseMessage response;
        try
        {
            response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new IOException("No se pudo conectar con el servidor rclone local.", ex);
        }
        var valid = CanSeek ? response.StatusCode == HttpStatusCode.PartialContent
            : response.StatusCode == HttpStatusCode.OK;
        var contentEncoding = response.Content.Headers.ContentEncoding;
        var encodingValid = contentEncoding.Count == 0 ||
            (contentEncoding.Count == 1 && string.Equals(contentEncoding.First(), "identity", StringComparison.OrdinalIgnoreCase));
        var contentRange = response.Content.Headers.ContentRange;
        var rangeValid = !CanSeek ||
            (string.Equals(contentRange?.Unit, "bytes", StringComparison.OrdinalIgnoreCase) &&
             contentRange.From == _position &&
             contentRange.To == _length - 1 &&
             contentRange.Length == _length);
        var contentLength = response.Content.Headers.ContentLength;
        var contentLengthValid = !CanSeek || contentLength is null || contentLength == _length - _position;
        if (!valid || !encodingValid || !rangeValid || !contentLengthValid)
        {
            var status = (int)response.StatusCode;
            response.Dispose();
            throw new IOException($"Respuesta HTTP Range no válida del servidor rclone (HTTP {status}, encodingValid={encodingValid}, rangeValid={rangeValid}, contentLengthValid={contentLengthValid}).");
        }
        try
        {
            _input = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            _response = response;
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    private static string BuildItemUrl(string baseUrl, string relativePath)
    {
        var root = new Uri(baseUrl, UriKind.Absolute);
        var builder = new UriBuilder(root);
        var segments = relativePath.Length == 0
            ? string.Empty
            : string.Join("/", relativePath.Split('/').Select(Uri.EscapeDataString));
        builder.Path = root.AbsolutePath.TrimEnd('/') + (segments.Length == 0 ? string.Empty : "/" + segments);
        return builder.Uri.AbsoluteUri;
    }

    private void CloseResponse()
    {
        try { _input?.Dispose(); } catch { }
        try { _response?.Dispose(); } catch { }
        _input = null;
        _response = null;
    }

    private static HttpClient CreateClient()
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.None,
            UseCookies = false,
            UseProxy = false,
        };
        return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    private static void ValidateBuffer(byte[] buffer, int offset, int count)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        if (offset < 0 || count < 0 || offset > buffer.Length || count > buffer.Length - offset)
            throw new ArgumentOutOfRangeException(nameof(count));
    }

    protected override void Dispose(bool disposing)
    {
        if (!_disposed)
        {
            _disposed = true;
            if (disposing) CloseResponse();
        }
        base.Dispose(disposing);
    }
}
