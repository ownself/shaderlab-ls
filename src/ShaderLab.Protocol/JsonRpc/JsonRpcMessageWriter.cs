using System.Threading.Channels;

namespace ShaderLab.Protocol.JsonRpc;

public sealed class JsonRpcMessageWriter : IAsyncDisposable
{
    public const int DefaultCapacity = 256;

    private readonly Channel<ReadOnlyMemory<byte>> _messages;
    private readonly Task _writerTask;
    private bool _completed;

    public JsonRpcMessageWriter(Stream output, int capacity = DefaultCapacity)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _messages = Channel.CreateBounded<ReadOnlyMemory<byte>>(new BoundedChannelOptions(capacity)
        {
            AllowSynchronousContinuations = false,
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false,
        });
        _writerTask = PumpAsync(output);
    }

    public ValueTask WriteAsync(ReadOnlyMemory<byte> payload, CancellationToken cancellationToken = default)
    {
        if (_completed)
        {
            throw new InvalidOperationException("The JSON-RPC writer has completed.");
        }

        return _messages.Writer.WriteAsync(payload, cancellationToken);
    }

    public async ValueTask CompleteAsync()
    {
        if (!_completed)
        {
            _completed = true;
            _messages.Writer.TryComplete();
        }

        await _writerTask.ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await CompleteAsync().ConfigureAwait(false);
    }

    private async Task PumpAsync(Stream output)
    {
        await foreach (ReadOnlyMemory<byte> payload in _messages.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            await ContentLengthFrameWriter.WriteAsync(output, payload).ConfigureAwait(false);
        }
    }
}
