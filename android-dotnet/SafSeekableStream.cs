using Android.OS;
using Android.Systems;

namespace KiwaFish.AndroidHost;

/// <summary>
/// Read-only stream backed by an Android ParcelFileDescriptor.
/// Uses positional reads when supported and falls back to sequential reads for
/// pipe-backed SAF providers, without downloading the file locally.
/// </summary>
internal sealed class SafSeekableStream : Stream
{
    private readonly ParcelFileDescriptor _pfd;
    private readonly Java.IO.FileDescriptor _fd;
    private readonly long _length;
    private long _position;
    private bool _disposed;
    private bool _sequentialOnly;
    private readonly Action<string>? _diagnostics;
    private long _bytesRead;
    private long _lastLoggedBytes;
    private int _seekCount;

    public SafSeekableStream(ParcelFileDescriptor pfd, long knownLength, Action<string>? diagnostics = null)
    {
        _pfd = pfd ?? throw new ArgumentNullException(nameof(pfd));
        _fd = pfd.FileDescriptor ?? throw new IOException("El descriptor SAF no contiene un FileDescriptor válido.");
        _length = knownLength >= 0 ? knownLength : TryDetermineLength(pfd);
        _sequentialOnly = !CanUseRandomAccess(_fd);
        _diagnostics = diagnostics;
        EmitDiagnostic($"open knownLength={(_length >= 0 ? _length.ToString(System.Globalization.CultureInfo.InvariantCulture) : "unknown")} canSeek={_length >= 0 && !_sequentialOnly}");
    }

    public override bool CanRead => !_disposed;
    // Range-capable consumers require both a verified length and a descriptor
    // that supports random access. Other descriptors remain readable sequentially.
    public override bool CanSeek => !_disposed && _length >= 0 && !_sequentialOnly;
    public override bool CanWrite => false;
    public long? KnownLength => _length >= 0 ? _length : null;
    public override long Length => _length >= 0 ? _length : throw new NotSupportedException("El proveedor SAF no informó el tamaño del archivo.");

    public override long Position
    {
        get => _position;
        set
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!CanSeek)
                throw new NotSupportedException("El descriptor SAF no admite posicionamiento aleatorio.");
            if (value < 0)
                throw new ArgumentOutOfRangeException(nameof(value));
            _position = value;
        }
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(buffer);
        if (offset < 0 || count < 0 || offset > buffer.Length || count > buffer.Length - offset)
            throw new ArgumentOutOfRangeException(nameof(count));
        if (count == 0)
            return 0;

        if (_length >= 0 && _position >= _length)
            return 0;

        var toRead = _length >= 0 ? (int)Math.Min(count, _length - _position) : count;
        if (_sequentialOnly)
            return ReadSequential(buffer, offset, toRead);

        try
        {
            var readOffset = _position;
            var read = Os.Pread(_fd, buffer, offset, toRead, readOffset);
            if (read <= 0)
                return 0;
            _position += read;
            RecordRead(readOffset, read);
            return read;
        }
        catch (ErrnoException ex) when (IsRandomAccessUnsupported(ex))
        {
            // Fallback for descriptors that require lseek + read.
            try
            {
                var readOffset = _position;
                Os.Lseek(_fd, readOffset, OsConstants.SeekSet);
                var read = Os.Read(_fd, buffer, offset, toRead);
                if (read <= 0)
                    return 0;
                _position += read;
                RecordRead(readOffset, read);
                return read;
            }
            catch (ErrnoException seekEx) when (IsRandomAccessUnsupported(seekEx))
            {
                // Some SAF providers expose a pipe rather than a seekable descriptor.
                // It can still be streamed from offset zero, but must never advertise Range.
                if (_position != 0)
                    throw new IOException($"El descriptor SAF no permite seek hasta el offset {_position}.", seekEx);
                _sequentialOnly = true;
                return ReadSequential(buffer, offset, toRead);
            }
            catch (Exception fallbackEx)
            {
                throw new IOException($"Error leyendo descriptor SAF en offset {_position}: {fallbackEx.Message}", fallbackEx);
            }
        }
        catch (ErrnoException ex)
        {
            throw new IOException($"Error SAF pread en offset {_position} (errno={ex.Errno}): {ex.Message}", ex);
        }
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
            return Task.FromCanceled<int>(cancellationToken);
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Read(buffer, offset, count);
        }, cancellationToken);
    }

    private int ReadSequential(byte[] buffer, int offset, int count)
    {
        var readOffset = _position;
        try
        {
            var read = Os.Read(_fd, buffer, offset, count);
            if (read <= 0)
                return 0;
            _position += read;
            RecordRead(readOffset, read);
            return read;
        }
        catch (ErrnoException ex)
        {
            throw new IOException($"Error leyendo secuencialmente el descriptor SAF en offset {readOffset} (errno={ex.Errno}): {ex.Message}", ex);
        }
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!CanSeek)
            throw new NotSupportedException("El descriptor SAF no admite seek aleatorio.");
        var next = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => checked(_position + offset),
            SeekOrigin.End => checked((_length >= 0 ? _length : throw new NotSupportedException("Tamaño SAF desconocido.")) + offset),
            _ => throw new ArgumentOutOfRangeException(nameof(origin))
        };
        if (next < 0)
            throw new IOException("No se puede hacer seek antes del inicio del archivo.");
        var previous = _position;
        _position = next;
        _seekCount++;
        EmitDiagnostic($"seek origin={origin} from={previous} to={next} length={_length}");
        return _position;
    }

    private void EmitDiagnostic(string message)
    {
        try { _diagnostics?.Invoke(message); } catch { }
    }

    private void RecordRead(long offset, int count)
    {
        _bytesRead += count;
        if (_bytesRead <= 64 * 1024 || _bytesRead - _lastLoggedBytes >= 16 * 1024 * 1024)
        {
            _lastLoggedBytes = _bytesRead;
            EmitDiagnostic($"read offset={offset} bytes={count} totalBytes={_bytesRead}");
        }
    }

    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException("Los archivos SAF son de solo lectura.");
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException("Los archivos SAF son de solo lectura.");

    protected override void Dispose(bool disposing)
    {
        if (!_disposed)
        {
            _disposed = true;
            EmitDiagnostic($"close bytesRead={_bytesRead} seeks={_seekCount} knownLength={(_length >= 0 ? _length.ToString(System.Globalization.CultureInfo.InvariantCulture) : "unknown")}");
            if (disposing)
            {
                try { _pfd.Close(); } catch { }
                try { _pfd.Dispose(); } catch { }
            }
        }
        base.Dispose(disposing);
    }

    private static bool IsRandomAccessUnsupported(ErrnoException ex) =>
        ex.Errno == OsConstants.Espipe ||
        ex.Errno == OsConstants.Einval ||
        ex.Errno == OsConstants.Enotsup ||
        ex.Errno == OsConstants.Eopnotsupp ||
        ex.Errno == OsConstants.Enosys;

    private static bool CanUseRandomAccess(Java.IO.FileDescriptor descriptor)
    {
        try
        {
            // Probe without changing the descriptor position. Pipes and sockets reject
            // lseek with ESPIPE; they must be exposed as sequential HTTP streams.
            _ = Os.Lseek(descriptor, 0, OsConstants.SeekCur);
            return true;
        }
        catch (ErrnoException ex) when (ex.Errno == OsConstants.Espipe || ex.Errno == OsConstants.Einval)
        {
            return false;
        }
    }

    private static long TryDetermineLength(ParcelFileDescriptor pfd)
    {
        try
        {
            var size = pfd.StatSize;
            return size >= 0 ? size : -1;
        }
        catch
        {
            return -1;
        }
    }
}
