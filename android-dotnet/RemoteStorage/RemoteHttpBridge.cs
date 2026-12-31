using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Android.Content;

namespace KiwaFish.AndroidHost;

/// <summary>
/// Loopback-only HTTP/1.1 Range server exposing opaque KiwaSync media identities to
/// native FFmpeg/FFprobe processes. Bound exclusively to 127.0.0.1 with a random per-process token.
/// </summary>
internal sealed class RemoteHttpBridge : IDisposable
{
    private const int StreamBufferSize = 64 * 1024;
    private const int MaxConcurrentClients = 8;
    private static readonly TimeSpan HeaderTimeout = TimeSpan.FromSeconds(5);

    private readonly Context _context;
    private readonly RemoteServerCatalog _provider;
    private readonly string _token;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _clientSlots = new(MaxConcurrentClients, MaxConcurrentClients);
    private readonly ConcurrentDictionary<long, Task> _clientTasks = new();
    private long _clientSequence;
    private readonly Task _acceptLoop;
    private bool _disposed;

    public int Port { get; }

    public RemoteHttpBridge(Context context, RemoteServerCatalog provider)
    {
        _context = context;
        _provider = provider;
        _token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts.Token));
        KiwaFishDiagnostics.Append(context, $"REMOTE HTTP Range bridge listening on http://127.0.0.1:{Port}/remote/<token>/");
    }

    public string BuildPlaybackUrl(string serverId, string relativePath)
    {
        var encoded = string.Join("/", relativePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.EscapeDataString));
        return $"http://127.0.0.1:{Port}/remote/{_token}/{Uri.EscapeDataString(serverId)}/{encoded}";
    }

    private async Task AcceptLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException ex) when (!token.IsCancellationRequested)
            {
                KiwaFishDiagnostics.Append(_context, $"REMOTE HTTP accept socket error: {ex.SocketErrorCode}");
                try
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(250), token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    break;
                }
                continue;
            }
            catch
            {
                break;
            }

            // Do not pass the shutdown token to Task.Run: an accepted socket must still
            // enter HandleClientAsync so its using-scope disposes it during shutdown.
            if (!_clientSlots.Wait(0))
            {
                client.Dispose();
                continue;
            }

            var id = Interlocked.Increment(ref _clientSequence);
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _clientTasks[id] = completion.Task;

            // Do not pass the shutdown token to Task.Run: every accepted socket must
            // enter HandleClientAsync so its using-scope disposes it during shutdown.
            _ = Task.Run(async () =>
            {
                try
                {
                    await HandleClientAsync(client, token).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _provider.Log($"REMOTE HTTP client task failed error={ex.GetType().Name}");
                }
                finally
                {
                    _clientSlots.Release();
                    completion.TrySetResult(true);
                    _clientTasks.TryRemove(id, out _);
                }
            });
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken serverToken)
    {
        using (client)
        {
            var requestTimer = Stopwatch.StartNew();
            long payloadBytes = 0;
            var safePathForLog = "<unresolved>";
            var responseStatus = 0;
            string? requestMethod = null;
            client.NoDelay = true;
            using var stream = client.GetStream();
            try
            {
                using var headerTimeout = CancellationTokenSource.CreateLinkedTokenSource(serverToken);
                headerTimeout.CancelAfter(HeaderTimeout);
                var (method, rawPath, headers) = await ReadRequestAsync(stream, headerTimeout.Token).ConfigureAwait(false);
                requestMethod = method;
                if (method is null || rawPath is null)
                    return;

                var isHead = string.Equals(method, "HEAD", StringComparison.OrdinalIgnoreCase);
                if (!isHead && !string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase))
                {
                    await WriteStatusAsync(stream, 405, "Method Not Allowed", "Solo se admiten GET y HEAD.", serverToken).ConfigureAwait(false);
                    return;
                }

                var pathOnly = rawPath.Split('?', 2)[0];
                var prefix = $"/remote/{_token}/";
                if (!pathOnly.StartsWith(prefix, StringComparison.Ordinal))
                {
                    await WriteStatusAsync(stream, 403, "Forbidden", "Token REMOTE inválido.", serverToken).ConfigureAwait(false);
                    return;
                }

                var remainder = pathOnly.Substring(prefix.Length);
                var parts = remainder.Split('/', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2)
                {
                    await WriteStatusAsync(stream, 404, "Not Found", "Ruta REMOTE incompleta.", serverToken).ConfigureAwait(false);
                    return;
                }

                RemoteMediaIdentity identity;
                try
                {
                    var serverId = Uri.UnescapeDataString(parts[0]);
                    var relativePath = string.Join("/", parts[1..].Select(Uri.UnescapeDataString));
                    identity = new RemoteMediaIdentity(serverId, relativePath);
                }
                catch (Exception ex) when (ex is ArgumentException or UriFormatException)
                {
                    responseStatus = 400;
                    await WriteStatusAsync(stream, 400, "Bad Request", "Identidad multimedia remota no válida.", serverToken).ConfigureAwait(false);
                    return;
                }

                safePathForLog = identity.ToUri();
                _provider.Log($"REMOTE HTTP request method={method} path='{safePathForLog}' range='{(headers.TryGetValue("Range", out var requestedRange) ? requestedRange : "none")}'");

                RemoteMediaEntry entry;
                try
                {
                    entry = _provider.GetEntry(identity);
                }
                catch (FileNotFoundException)
                {
                    responseStatus = 404;
                    _provider.Log($"REMOTE HTTP complete method={method} path='{safePathForLog}' status=404 bytes=0 elapsedMs={requestTimer.ElapsedMilliseconds} reason=not-found");
                    await WriteStatusAsync(stream, 404, "Not Found", "Archivo remoto no encontrado.", serverToken).ConfigureAwait(false);
                    return;
                }
                catch (IOException ex)
                {
                    responseStatus = 503;
                    _provider.Log($"REMOTE HTTP complete method={method} path='{safePathForLog}' status=503 bytes=0 elapsedMs={requestTimer.ElapsedMilliseconds} reason={ex.GetType().Name}");
                    await WriteStatusAsync(stream, 503, "Service Unavailable", "Servidor remoto no disponible.", serverToken).ConfigureAwait(false);
                    return;
                }

                if (entry.IsDirectory)
                {
                    responseStatus = 400;
                    _provider.Log($"REMOTE HTTP complete method={method} path='{safePathForLog}' status=400 bytes=0 elapsedMs={requestTimer.ElapsedMilliseconds} reason=is-directory");
                    await WriteStatusAsync(stream, 400, "Bad Request", "La ruta remota es un directorio.", serverToken).ConfigureAwait(false);
                    return;
                }

                using var remoteStream = _provider.OpenRead(identity);
                // OpenRead performs its own stat; use that exact stream's length for Range math.
                var totalLength = remoteStream.CanSeek ? remoteStream.Length : entry.Size ?? -1;
                var contentType = string.IsNullOrWhiteSpace(entry.MimeType) || entry.MimeType.Any(ch => ch is '\r' or '\n')
                    ? "application/octet-stream"
                    : entry.MimeType;
                var supportsRanges = totalLength >= 0 && remoteStream.CanSeek;

                long start = 0;
                long end = totalLength >= 0 ? totalLength - 1 : -1;
                var isPartial = false;

                if (headers.ContainsKey("Range") && !supportsRanges)
                {
                    // Range is optional in HTTP. Ignore it and return the complete
                    // representation rather than failing playback for pipe-backed REMOTE.
                    _provider.Log($"REMOTE HTTP range-ignored path='{safePathForLog}' reason=descriptor-not-seekable total={(totalLength >= 0 ? totalLength.ToString(CultureInfo.InvariantCulture) : "unknown")}");
                }

                if (headers.TryGetValue("Range", out var rangeHeader) &&
                    supportsRanges &&
                    TryParseRangeHeader(rangeHeader, totalLength, out var parsedStart, out var parsedEnd))
                {
                    if (parsedStart >= totalLength || parsedStart > parsedEnd)
                    {
                        responseStatus = 416;
                        _provider.Log($"REMOTE HTTP complete method={method} path='{safePathForLog}' status=416 bytes=0 total={totalLength} range={rangeHeader} elapsedMs={requestTimer.ElapsedMilliseconds}");
                        await WriteStatusAsync(
                            stream,
                            416,
                            "Range Not Satisfiable",
                            string.Empty,
                            serverToken,
                            $"Content-Range: bytes */{totalLength}\r\n").ConfigureAwait(false);
                        return;
                    }
                    start = parsedStart;
                    end = Math.Min(parsedEnd, totalLength - 1);
                    isPartial = true;
                }

                responseStatus = isPartial ? 206 : 200;
                var sb = new StringBuilder();
                if (isPartial)
                {
                    var contentLength = end - start + 1;
                    sb.Append("HTTP/1.1 206 Partial Content\r\n");
                    sb.Append($"Content-Range: bytes {start}-{end}/{totalLength}\r\n");
                    sb.Append($"Content-Length: {contentLength}\r\n");
                }
                else
                {
                    sb.Append("HTTP/1.1 200 OK\r\n");
                    if (totalLength >= 0)
                        sb.Append($"Content-Length: {totalLength}\r\n");
                }

                sb.Append($"Content-Type: {contentType}\r\n");
                if (supportsRanges)
                    sb.Append("Accept-Ranges: bytes\r\n");
                sb.Append("Connection: close\r\n\r\n");

                var headerBytes = Encoding.ASCII.GetBytes(sb.ToString());
                await stream.WriteAsync(headerBytes, serverToken).ConfigureAwait(false);

                if (isHead)
                {
                    var headContentRange = isPartial ? $"{start}-{end}/{totalLength}" : "none";
                    _provider.Log($"REMOTE HTTP complete method=HEAD path='{safePathForLog}' status={responseStatus} bytes=0 total={(totalLength >= 0 ? totalLength.ToString(CultureInfo.InvariantCulture) : "unknown")} contentRange={headContentRange} elapsedMs={requestTimer.ElapsedMilliseconds}");
                    return;
                }

                if (start > 0)
                    remoteStream.Seek(start, SeekOrigin.Begin);

                var remaining = isPartial ? (end - start + 1) : (totalLength >= 0 ? totalLength : long.MaxValue);
                var buffer = new byte[StreamBufferSize];
                while (remaining > 0 && !serverToken.IsCancellationRequested)
                {
                    var toRead = (int)Math.Min(buffer.Length, remaining);
                    var read = await remoteStream.ReadAsync(buffer.AsMemory(0, toRead), serverToken).ConfigureAwait(false);
                    if (read <= 0)
                    {
                        if (remaining != long.MaxValue && remaining > 0)
                            throw new EndOfStreamException("El servidor rclone terminó la respuesta antes del tamaño anunciado.");
                        break;
                    }
                    await stream.WriteAsync(buffer.AsMemory(0, read), serverToken).ConfigureAwait(false);
                    payloadBytes += read;
                    if (remaining != long.MaxValue)
                        remaining -= read;
                }

                var responseContentRange = isPartial ? $"{start}-{end}/{totalLength}" : "none";
                _provider.Log($"REMOTE HTTP complete method={method} path='{safePathForLog}' status={responseStatus} bytes={payloadBytes} total={(totalLength >= 0 ? totalLength.ToString(CultureInfo.InvariantCulture) : "unknown")} contentRange={responseContentRange} elapsedMs={requestTimer.ElapsedMilliseconds}");
            }
            catch (FileNotFoundException ex)
            {
                var canWriteErrorResponse = responseStatus == 0;
                if (canWriteErrorResponse) responseStatus = 404;
                _provider.Log($"REMOTE HTTP failed method={requestMethod ?? "?"} path='{safePathForLog}' status={(canWriteErrorResponse ? 404 : responseStatus)} bytes={payloadBytes} elapsedMs={requestTimer.ElapsedMilliseconds} error={ex.GetType().Name}");
                if (canWriteErrorResponse)
                {
                    try { await WriteStatusAsync(stream, 404, "Not Found", "Archivo remoto no encontrado.", serverToken).ConfigureAwait(false); } catch { }
                }
            }
            catch (IOException ex)
            {
                var canWriteErrorResponse = responseStatus == 0;
                if (canWriteErrorResponse) responseStatus = 503;
                _provider.Log($"REMOTE HTTP failed method={requestMethod ?? "?"} path='{safePathForLog}' status={(canWriteErrorResponse ? 503 : responseStatus)} bytes={payloadBytes} elapsedMs={requestTimer.ElapsedMilliseconds} error={ex.GetType().Name}");
                if (canWriteErrorResponse)
                {
                    try { await WriteStatusAsync(stream, 503, "Service Unavailable", "Servidor remoto no disponible.", serverToken).ConfigureAwait(false); } catch { }
                }
            }
            catch (OperationCanceledException ex)
            {
                _provider.Log($"REMOTE HTTP cancelled method={requestMethod ?? "?"} path='{safePathForLog}' status={responseStatus} bytes={payloadBytes} elapsedMs={requestTimer.ElapsedMilliseconds} error={ex.GetType().Name}");
            }
            catch (Exception ex)
            {
                var safeError = ex.Message.Replace(_token, "[REDACTED]", StringComparison.Ordinal);
                _provider.Log($"REMOTE HTTP failed method={requestMethod ?? "?"} path='{safePathForLog}' status={responseStatus} bytes={payloadBytes} elapsedMs={requestTimer.ElapsedMilliseconds} error={ex.GetType().Name}:{safeError}");
            }
        }
    }

    private static async Task<(string? Method, string? Path, Dictionary<string, string> Headers)> ReadRequestAsync(
        NetworkStream stream,
        CancellationToken token)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var buf = new byte[16 * 1024];
        var total = 0;
        var headerEnd = -1;
        while (total < buf.Length)
        {
            var read = await stream.ReadAsync(buf.AsMemory(total, buf.Length - total), token).ConfigureAwait(false);
            if (read <= 0)
                break;
            total += read;
            headerEnd = IndexOfHeaderEnd(buf.AsSpan(0, total));
            if (headerEnd >= 0)
                break;
        }

        if (headerEnd < 0)
            return (null, null, headers);

        var text = Encoding.ASCII.GetString(buf, 0, headerEnd);
        var lines = text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0)
            return (null, null, headers);

        var requestParts = lines[0].Split(' ', 3);
        if (requestParts.Length < 2)
            return (null, null, headers);

        for (var i = 1; i < lines.Length; i++)
        {
            var colon = lines[i].IndexOf(':');
            if (colon <= 0) continue;
            var name = lines[i].Substring(0, colon).Trim();
            var value = lines[i].Substring(colon + 1).Trim();
            headers[name] = value;
        }

        return (requestParts[0], requestParts[1], headers);
    }

    private static int IndexOfHeaderEnd(ReadOnlySpan<byte> span)
    {
        for (var i = 0; i <= span.Length - 4; i++)
        {
            if (span[i] == '\r' && span[i + 1] == '\n' && span[i + 2] == '\r' && span[i + 3] == '\n')
                return i;
        }
        return -1;
    }

    private static bool TryParseRangeHeader(string header, long totalLength, out long start, out long end)
    {
        start = 0;
        end = totalLength - 1;
        if (!header.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
            return false;

        var spec = header.Substring(6).Trim();
        // Multipart ranges are deliberately ignored; this bridge serves one range
        // per request and must not return a misleading partial response.
        if (spec.Contains(','))
            return false;
        var dash = spec.IndexOf('-');
        if (dash < 0)
            return false;

        var startStr = spec.Substring(0, dash).Trim();
        var endStr = spec.Substring(dash + 1).Trim();

        if (string.IsNullOrEmpty(startStr))
        {
            if (!long.TryParse(endStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var suffix) || suffix <= 0)
                return false;
            start = Math.Max(0, totalLength - suffix);
            end = totalLength - 1;
            return true;
        }

        if (!long.TryParse(startStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out start) || start < 0)
            return false;

        if (string.IsNullOrEmpty(endStr))
        {
            end = totalLength - 1;
            return true;
        }

        if (!long.TryParse(endStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out end) || end < 0)
            return false;

        if (end >= totalLength)
            end = totalLength - 1;
        return true;
    }

    private static async Task WriteStatusAsync(
        NetworkStream stream,
        int code,
        string reason,
        string body,
        CancellationToken token,
        string extraHeaders = "")
    {
        var bodyBytes = Encoding.UTF8.GetBytes(body);
        var header = $"HTTP/1.1 {code} {reason}\r\n{extraHeaders}Content-Type: text/plain; charset=utf-8\r\nContent-Length: {bodyBytes.Length}\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(header), token).ConfigureAwait(false);
        if (bodyBytes.Length > 0)
            await stream.WriteAsync(bodyBytes, token).ConfigureAwait(false);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _cts.Cancel(); } catch { }
        try { _listener.Stop(); } catch { }

        // Stop accepting before draining accepted sockets. The shared token cancels
        // both header reads and upstream Range reads.
        try { _acceptLoop.GetAwaiter().GetResult(); } catch { }
        while (!_clientTasks.IsEmpty)
        {
            var pending = _clientTasks.Values.ToArray();
            if (pending.Length == 0) break;
            try { Task.WhenAll(pending).GetAwaiter().GetResult(); } catch { }
        }

        _clientSlots.Dispose();
        _cts.Dispose();
    }
}
