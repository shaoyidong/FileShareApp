using System.Globalization;
using System.Text;

namespace LocalSend.Core.Http.Server;

/// <summary>
/// 定长 HTTP 请求体流：先返回与请求头一起预读的字节，其余按需从网络流读取，
/// 避免把整个上传文件缓冲进内存。
/// </summary>
internal sealed class ContentLengthBodyStream : Stream
{
    private readonly Stream _inner;
    private readonly byte[] _prefix;
    private int _prefixOffset;
    private int _prefixRemaining;
    private long _remaining;

    public ContentLengthBodyStream(
        Stream inner, byte[] prefixBuffer, int prefixOffset, int prefixCount, long length)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(prefixBuffer);
        ArgumentOutOfRangeException.ThrowIfNegative(length);

        _inner = inner;
        _prefix = prefixBuffer;
        _prefixOffset = prefixOffset;
        _prefixRemaining = (int)Math.Min(prefixCount, length);
        _remaining = length;
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count)
        => ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();

    public override async ValueTask<int> ReadAsync(
        Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (_remaining <= 0 || buffer.Length == 0)
        {
            return 0;
        }

        var want = (int)Math.Min(buffer.Length, _remaining);
        int read;
        if (_prefixRemaining > 0)
        {
            read = Math.Min(want, _prefixRemaining);
            _prefix.AsSpan(_prefixOffset, read).CopyTo(buffer.Span);
            _prefixOffset += read;
            _prefixRemaining -= read;
        }
        else
        {
            read = await _inner.ReadAsync(buffer[..want], cancellationToken).ConfigureAwait(false);
        }

        _remaining -= read;
        return read;
    }

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

/// <summary>
/// chunked HTTP 请求体流：按需解码分块，不再整包缓冲到 <see cref="MemoryStream"/>。
/// 支持 chunk-ext 与尾随 header；非法分块格式或意外 EOF 抛 <see cref="IOException"/>。
/// </summary>
internal sealed class ChunkedBodyStream : Stream
{
    private const int BufferSize = 8192;
    private const int MaxLineBytes = 8192;

    private enum ParseState
    {
        SizeLine,
        Data,
        DataCrlf,
        Done
    }

    private readonly Stream _inner;
    private readonly byte[] _buffer;
    private int _pos;
    private int _len;
    private ParseState _state = ParseState.SizeLine;
    private long _chunkRemaining;

    public ChunkedBodyStream(Stream inner, byte[] prefixBuffer, int prefixOffset, int prefixCount)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(prefixBuffer);

        _inner = inner;
        // 预读字节最多可达整个请求头缓冲区（64KB），按需扩展内部缓冲以容纳前缀。
        _buffer = new byte[Math.Max(BufferSize, prefixCount)];
        if (prefixCount > 0)
        {
            Buffer.BlockCopy(prefixBuffer, prefixOffset, _buffer, 0, prefixCount);
            _len = prefixCount;
        }
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count)
        => ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();

    public override async ValueTask<int> ReadAsync(
        Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (buffer.Length == 0)
        {
            return 0;
        }

        while (true)
        {
            switch (_state)
            {
                case ParseState.Done:
                    return 0;

                case ParseState.SizeLine:
                {
                    var line = await ReadLineAsync(cancellationToken).ConfigureAwait(false);
                    var sizePart = line.Split(';', 2)[0].Trim();
                    if (sizePart.Length == 0
                        || !long.TryParse(sizePart, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var size)
                        || size < 0)
                    {
                        throw new IOException("Invalid chunk size in chunked transfer-encoding");
                    }

                    if (size == 0)
                    {
                        // 消费可选 trailer，直到遇到空行
                        while (true)
                        {
                            var trailer = await ReadLineAsync(cancellationToken).ConfigureAwait(false);
                            if (trailer.Length == 0)
                            {
                                break;
                            }
                        }

                        _state = ParseState.Done;
                        return 0;
                    }

                    _chunkRemaining = size;
                    _state = ParseState.Data;
                    break;
                }

                case ParseState.Data:
                {
                    var want = (int)Math.Min(buffer.Length, _chunkRemaining);
                    int read;
                    if (_pos < _len)
                    {
                        read = Math.Min(want, _len - _pos);
                        _buffer.AsSpan(_pos, read).CopyTo(buffer.Span);
                        _pos += read;
                    }
                    else
                    {
                        read = await _inner.ReadAsync(buffer[..want], cancellationToken).ConfigureAwait(false);
                        if (read == 0)
                        {
                            throw new IOException("Unexpected EOF in chunked transfer-encoding data");
                        }
                    }

                    _chunkRemaining -= read;
                    if (_chunkRemaining == 0)
                    {
                        _state = ParseState.DataCrlf;
                    }

                    return read;
                }

                case ParseState.DataCrlf:
                {
                    var cr = await ReadByteAsync(cancellationToken).ConfigureAwait(false);
                    var lf = cr < 0 ? -1 : await ReadByteAsync(cancellationToken).ConfigureAwait(false);
                    if (cr != '\r' || lf != '\n')
                    {
                        throw new IOException("Malformed chunk delimiter in chunked transfer-encoding");
                    }

                    _state = ParseState.SizeLine;
                    break;
                }
            }
        }
    }

    private async ValueTask<int> ReadByteAsync(CancellationToken ct)
    {
        if (_pos >= _len)
        {
            _len = await _inner.ReadAsync(_buffer, ct).ConfigureAwait(false);
            _pos = 0;
            if (_len == 0)
            {
                return -1;
            }
        }

        return _buffer[_pos++];
    }

    private async ValueTask<string> ReadLineAsync(CancellationToken ct)
    {
        var sb = new StringBuilder();
        while (true)
        {
            var b = await ReadByteAsync(ct).ConfigureAwait(false);
            if (b < 0)
            {
                throw new IOException("Unexpected EOF in chunked transfer-encoding line");
            }

            if (b == '\r')
            {
                var lf = await ReadByteAsync(ct).ConfigureAwait(false);
                if (lf != '\n')
                {
                    throw new IOException("Malformed line ending in chunked transfer-encoding");
                }

                return sb.ToString();
            }

            if (sb.Length >= MaxLineBytes)
            {
                throw new IOException("Line too long in chunked transfer-encoding");
            }

            sb.Append((char)b);
        }
    }

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
