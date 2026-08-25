using System.Text;
using ShaderLab.Protocol.JsonRpc;

namespace ShaderLab.Protocol.Tests;

public sealed class ContentLengthFrameTests
{
    [Fact]
    public async Task ReaderHandlesFragmentedHeadersUnknownHeadersAndUtf8Bodies()
    {
        const string json = "{\"jsonrpc\":\"2.0\",\"method\":\"测试\"}";
        byte[] payload = Encoding.UTF8.GetBytes(json);
        byte[] frame = Encoding.ASCII.GetBytes(
                $"Content-Length: {payload.Length}\r\nContent-Type: application/vscode-jsonrpc; charset=utf-8\r\n\r\n")
            .Concat(payload)
            .ToArray();
        await using ChunkedReadStream stream = new(frame, maximumChunkSize: 2);
        ContentLengthFrameReader reader = new(stream);

        byte[]? actual = await reader.ReadAsync();

        Assert.NotNull(actual);
        Assert.Equal(payload, actual);
        Assert.Null(await reader.ReadAsync());
    }

    [Fact]
    public async Task ReaderHandlesConsecutiveFrames()
    {
        await using MemoryStream stream = new();
        await ContentLengthFrameWriter.WriteAsync(stream, "first"u8.ToArray());
        await ContentLengthFrameWriter.WriteAsync(stream, "second"u8.ToArray());
        stream.Position = 0;
        ContentLengthFrameReader reader = new(stream);

        Assert.Equal("first", Encoding.UTF8.GetString((await reader.ReadAsync())!));
        Assert.Equal("second", Encoding.UTF8.GetString((await reader.ReadAsync())!));
        Assert.Null(await reader.ReadAsync());
    }

    [Theory]
    [InlineData("Content-Length: nope\r\n\r\n")]
    [InlineData("Content-Length: -1\r\n\r\n")]
    [InlineData("X-Test: value\r\n\r\n")]
    [InlineData("Content-Length: 1\r\nContent-Length: 1\r\n\r\nx")]
    public async Task ReaderRejectsMalformedHeaders(string frame)
    {
        await using MemoryStream stream = new(Encoding.ASCII.GetBytes(frame));
        ContentLengthFrameReader reader = new(stream);

        await Assert.ThrowsAsync<LspFrameException>(() => reader.ReadAsync().AsTask());
    }

    [Fact]
    public async Task ReaderRejectsTruncatedBodies()
    {
        await using MemoryStream stream = new(Encoding.ASCII.GetBytes(
            "Content-Length: 5\r\n\r\nabc"));
        ContentLengthFrameReader reader = new(stream);

        await Assert.ThrowsAsync<LspFrameException>(() => reader.ReadAsync().AsTask());
    }

    [Fact]
    public async Task MessageWriterSerializesConcurrentWritesWithoutInterleavingFrames()
    {
        await using MemoryStream output = new();
        await using (JsonRpcMessageWriter writer = new(output))
        {
            Task[] writes = Enumerable.Range(0, 100)
                .Select(index => writer.WriteAsync(
                    Encoding.UTF8.GetBytes(index.ToString(System.Globalization.CultureInfo.InvariantCulture)))
                    .AsTask())
                .ToArray();
            await Task.WhenAll(writes);
        }

        output.Position = 0;
        ContentLengthFrameReader reader = new(output);
        HashSet<string> payloads = new(StringComparer.Ordinal);
        byte[]? payload;
        while ((payload = await reader.ReadAsync()) is not null)
        {
            payloads.Add(Encoding.UTF8.GetString(payload));
        }

        Assert.Equal(100, payloads.Count);
        for (int index = 0; index < 100; index++)
        {
            Assert.Contains(index.ToString(System.Globalization.CultureInfo.InvariantCulture), payloads);
        }
    }

    private sealed class ChunkedReadStream : Stream
    {
        private readonly byte[] _bytes;
        private readonly int _maximumChunkSize;
        private int _position;

        public ChunkedReadStream(byte[] bytes, int maximumChunkSize)
        {
            _bytes = bytes;
            _maximumChunkSize = maximumChunkSize;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _bytes.Length;
        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int available = Math.Min(_bytes.Length - _position, Math.Min(count, _maximumChunkSize));
            if (available <= 0)
            {
                return 0;
            }

            _bytes.AsSpan(_position, available).CopyTo(buffer.AsSpan(offset, available));
            _position += available;
            return available;
        }

        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int read = Read(buffer.ToArray(), 0, buffer.Length);
            if (read > 0)
            {
                _bytes.AsMemory(_position - read, read).CopyTo(buffer);
            }

            return ValueTask.FromResult(read);
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
