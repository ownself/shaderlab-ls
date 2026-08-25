using System.Buffers;
using System.Globalization;
using System.Text;

namespace ShaderLab.Protocol.JsonRpc;

public sealed class ContentLengthFrameReader
{
    public const int DefaultMaximumHeaderBytes = 8 * 1024;
    public const int DefaultMaximumContentBytes = 16 * 1024 * 1024;

    private static readonly byte[] HeaderTerminator = "\r\n\r\n"u8.ToArray();
    private readonly Stream _stream;
    private readonly int _maximumHeaderBytes;
    private readonly int _maximumContentBytes;

    public ContentLengthFrameReader(
        Stream stream,
        int maximumHeaderBytes = DefaultMaximumHeaderBytes,
        int maximumContentBytes = DefaultMaximumContentBytes)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumHeaderBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(maximumContentBytes);
        _stream = stream;
        _maximumHeaderBytes = maximumHeaderBytes;
        _maximumContentBytes = maximumContentBytes;
    }

    public async ValueTask<byte[]?> ReadAsync(CancellationToken cancellationToken = default)
    {
        byte[] rentedHeader = ArrayPool<byte>.Shared.Rent(_maximumHeaderBytes);
        try
        {
            int headerLength = await ReadHeaderAsync(rentedHeader, cancellationToken).ConfigureAwait(false);
            if (headerLength < 0)
            {
                return null;
            }

            int contentLength = ParseContentLength(rentedHeader.AsSpan(0, headerLength));
            if (contentLength > _maximumContentBytes)
            {
                throw new LspFrameException(
                    $"Content-Length {contentLength} exceeds the {_maximumContentBytes}-byte limit.");
            }

            byte[] payload = GC.AllocateUninitializedArray<byte>(contentLength);
            await ReadExactlyAsync(payload, cancellationToken).ConfigureAwait(false);
            return payload;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rentedHeader);
        }
    }

    private async ValueTask<int> ReadHeaderAsync(byte[] buffer, CancellationToken cancellationToken)
    {
        int length = 0;
        while (length < _maximumHeaderBytes)
        {
            int read = await _stream.ReadAsync(
                buffer.AsMemory(length, 1),
                cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                if (length == 0)
                {
                    return -1;
                }

                throw new LspFrameException("Unexpected end of stream while reading LSP headers.");
            }

            length += read;
            if (length >= HeaderTerminator.Length &&
                buffer.AsSpan(length - HeaderTerminator.Length, HeaderTerminator.Length)
                    .SequenceEqual(HeaderTerminator))
            {
                return length - HeaderTerminator.Length;
            }
        }

        throw new LspFrameException($"LSP headers exceed the {_maximumHeaderBytes}-byte limit.");
    }

    private static int ParseContentLength(ReadOnlySpan<byte> headerBytes)
    {
        foreach (byte value in headerBytes)
        {
            if (value > 0x7f)
            {
                throw new LspFrameException("LSP headers must be ASCII.");
            }
        }

        string headers = Encoding.ASCII.GetString(headerBytes);
        int? contentLength = null;
        foreach (string header in headers.Split("\r\n", StringSplitOptions.None))
        {
            int separator = header.IndexOf(':');
            if (separator <= 0)
            {
                throw new LspFrameException($"Malformed LSP header '{header}'.");
            }

            string name = header[..separator].Trim();
            string value = header[(separator + 1)..].Trim();
            if (!string.Equals(name, "Content-Length", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (contentLength.HasValue)
            {
                throw new LspFrameException("Duplicate Content-Length header.");
            }

            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed) || parsed < 0)
            {
                throw new LspFrameException("Content-Length must be a non-negative decimal integer.");
            }

            contentLength = parsed;
        }

        return contentLength ?? throw new LspFrameException("Missing Content-Length header.");
    }

    private async ValueTask ReadExactlyAsync(byte[] payload, CancellationToken cancellationToken)
    {
        int offset = 0;
        while (offset < payload.Length)
        {
            int read = await _stream.ReadAsync(payload.AsMemory(offset), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                throw new LspFrameException("Unexpected end of stream while reading the LSP payload.");
            }

            offset += read;
        }
    }
}

public sealed class LspFrameException : Exception
{
    public LspFrameException(string message)
        : base(message)
    {
    }

    public LspFrameException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
