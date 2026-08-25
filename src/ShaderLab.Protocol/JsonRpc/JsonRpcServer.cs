using System.Collections.Concurrent;
using System.Text.Json;
using ShaderLab.Protocol.Serialization;

namespace ShaderLab.Protocol.JsonRpc;

public sealed class JsonRpcServer : IAsyncDisposable
{
    public const int DefaultMaximumConcurrentRequests = 256;

    private readonly ContentLengthFrameReader _reader;
    private readonly JsonRpcMessageWriter _writer;
    private readonly JsonRpcRouter _router;
    private readonly Action<string> _logError;
    private readonly ConcurrentDictionary<JsonRpcId, CancellationTokenSource> _requests = new();
    private readonly CancellationTokenSource _stopSource = new();
    private readonly SemaphoreSlim _requestSlots;
    private readonly object _tasksGate = new();
    private readonly HashSet<Task> _activeTasks = new();
    private bool _started;

    public JsonRpcServer(
        Stream input,
        Stream output,
        JsonRpcRouter router,
        Action<string>? logError = null,
        int maximumConcurrentRequests = DefaultMaximumConcurrentRequests,
        int writerCapacity = JsonRpcMessageWriter.DefaultCapacity)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(router);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumConcurrentRequests);
        _reader = new ContentLengthFrameReader(input);
        _writer = new JsonRpcMessageWriter(output, writerCapacity);
        _router = router;
        _logError = logError ?? (_ => { });
        _requestSlots = new SemaphoreSlim(maximumConcurrentRequests, maximumConcurrentRequests);
    }

    public void RequestStop()
    {
        _stopSource.Cancel();
    }

    public async Task<JsonRpcServerRunResult> RunAsync(CancellationToken cancellationToken = default)
    {
        if (_started)
        {
            throw new InvalidOperationException("The JSON-RPC server can only be run once.");
        }

        _started = true;
        _router.Seal();
        using CancellationTokenSource runSource =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stopSource.Token);
        JsonRpcServerRunResult result = JsonRpcServerRunResult.EndOfStream;

        try
        {
            while (!runSource.IsCancellationRequested)
            {
                byte[]? payload;
                try
                {
                    payload = await _reader.ReadAsync(runSource.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (runSource.IsCancellationRequested)
                {
                    result = JsonRpcServerRunResult.Stopped;
                    break;
                }
                catch (LspFrameException exception)
                {
                    _logError("LSP framing error: " + exception.Message);
                    result = JsonRpcServerRunResult.ProtocolError;
                    break;
                }

                if (payload is null)
                {
                    break;
                }

                await DispatchAsync(payload, runSource.Token).ConfigureAwait(false);
            }
        }
        finally
        {
            await WaitForDispatchedTasksAsync().ConfigureAwait(false);
            await _writer.CompleteAsync().ConfigureAwait(false);
        }

        return result;
    }

    public async ValueTask DisposeAsync()
    {
        _stopSource.Cancel();
        foreach (CancellationTokenSource request in _requests.Values)
        {
            request.Cancel();
        }

        if (!_started)
        {
            await _writer.CompleteAsync().ConfigureAwait(false);
        }

        _requestSlots.Dispose();
        _stopSource.Dispose();
    }

    private async ValueTask DispatchAsync(
        ReadOnlyMemory<byte> payload,
        CancellationToken serverCancellationToken)
    {
        JsonRpcInboundMessage message;
        try
        {
            message = JsonRpcInboundMessage.Parse(payload);
        }
        catch (JsonException)
        {
            await SendErrorAsync(null, JsonRpcErrorCodes.ParseError, "Parse error.").ConfigureAwait(false);
            return;
        }
        catch (JsonRpcMessageException exception)
        {
            await SendErrorAsync(null, exception.Code, exception.Message).ConfigureAwait(false);
            return;
        }

        if (message.IsRequest)
        {
            await DispatchRequestAsync(message, serverCancellationToken).ConfigureAwait(false);
            return;
        }

        if (string.Equals(message.Method, "$/cancelRequest", StringComparison.Ordinal))
        {
            CancelRequest(message.Params);
            return;
        }

        if (_router.TryGetNotificationHandler(message.Method, out JsonRpcNotificationHandler handler))
        {
            await HandleNotificationAsync(handler, message.Params, serverCancellationToken)
                .ConfigureAwait(false);
        }
    }

    private async ValueTask DispatchRequestAsync(
        JsonRpcInboundMessage message,
        CancellationToken serverCancellationToken)
    {
        JsonRpcId id = message.Id!.Value;
        JsonRpcHandlerException? rejection = _router.GetRequestRejection(message.Method);
        if (rejection is not null)
        {
            await SendErrorAsync(id, rejection.Code, rejection.Message, rejection.ErrorData)
                .ConfigureAwait(false);
            return;
        }

        if (!_requestSlots.Wait(0, CancellationToken.None))
        {
            await SendErrorAsync(id, JsonRpcErrorCodes.ServerOverloaded, "Server request limit reached.")
                .ConfigureAwait(false);
            return;
        }

        CancellationTokenSource requestSource =
            CancellationTokenSource.CreateLinkedTokenSource(serverCancellationToken);
        if (!_requests.TryAdd(id, requestSource))
        {
            requestSource.Dispose();
            _requestSlots.Release();
            await SendErrorAsync(id, JsonRpcErrorCodes.InvalidRequest, "Duplicate active request id.")
                .ConfigureAwait(false);
            return;
        }

        Track(Task.Run(
            () => HandleRequestAsync(message, id, requestSource),
            CancellationToken.None));
    }

    private async Task HandleRequestAsync(
        JsonRpcInboundMessage message,
        JsonRpcId id,
        CancellationTokenSource requestSource)
    {
        try
        {
            if (!_router.TryGetRequestHandler(message.Method, out JsonRpcRequestHandler handler))
            {
                await SendErrorAsync(id, JsonRpcErrorCodes.MethodNotFound, "Method not found.")
                    .ConfigureAwait(false);
                return;
            }

            JsonElement? result = await handler(message.Params, requestSource.Token).ConfigureAwait(false);
            await _writer.WriteAsync(
                ProtocolJsonSerializer.SerializeResponse(id, result),
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (requestSource.IsCancellationRequested)
        {
            await SendErrorAsync(id, JsonRpcErrorCodes.RequestCancelled, "Request cancelled.")
                .ConfigureAwait(false);
        }
        catch (JsonRpcHandlerException exception)
        {
            await SendErrorAsync(id, exception.Code, exception.Message, exception.ErrorData)
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            _logError($"Handler '{message.Method}' failed: {exception.Message}");
            await SendErrorAsync(id, JsonRpcErrorCodes.InternalError, "Internal error.")
                .ConfigureAwait(false);
        }
        finally
        {
            _requests.TryRemove(id, out _);
            requestSource.Dispose();
            _requestSlots.Release();
        }
    }

    private async Task HandleNotificationAsync(
        JsonRpcNotificationHandler handler,
        JsonElement? parameters,
        CancellationToken cancellationToken)
    {
        try
        {
            await handler(parameters, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            _logError("Notification handler failed: " + exception.Message);
        }
    }

    private void CancelRequest(JsonElement? parameters)
    {
        if (!parameters.HasValue ||
            parameters.Value.ValueKind != JsonValueKind.Object ||
            !parameters.Value.TryGetProperty("id", out JsonElement idElement) ||
            !JsonRpcId.TryRead(idElement, out JsonRpcId id))
        {
            return;
        }

        if (_requests.TryGetValue(id, out CancellationTokenSource? request))
        {
            try
            {
                request.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The request completed between the dictionary lookup and cancellation.
            }
        }
    }

    private Task SendErrorAsync(
        JsonRpcId? id,
        int code,
        string message,
        JsonElement? data = null)
    {
        return _writer.WriteAsync(
            ProtocolJsonSerializer.SerializeError(id, code, message, data),
            CancellationToken.None).AsTask();
    }

    private void Track(Task task)
    {
        lock (_tasksGate)
        {
            _activeTasks.Add(task);
        }

        _ = task.ContinueWith(
            static (completedTask, state) => ((JsonRpcServer)state!).OnTaskCompleted(completedTask),
            this,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private void OnTaskCompleted(Task task)
    {
        lock (_tasksGate)
        {
            _activeTasks.Remove(task);
        }

        if (task.IsFaulted)
        {
            _logError("JSON-RPC dispatch failed: " + task.Exception!.GetBaseException().Message);
        }
    }

    private async Task WaitForDispatchedTasksAsync()
    {
        Task[] tasks;
        lock (_tasksGate)
        {
            tasks = _activeTasks.ToArray();
        }

        if (tasks.Length > 0)
        {
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
    }
}

public enum JsonRpcServerRunResult
{
    EndOfStream,
    Stopped,
    ProtocolError,
}
