using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Threading.Channels;

namespace ShaderLab.LanguageServer.Protocol
{
    public delegate Task<JsonElement> RpcHandler(JsonElement parameters, CancellationToken cancellationToken);

    public sealed class RpcException : Exception
    {
        public RpcException(int code, string message) : base(message) { Code = code; }
        public int Code { get; }
    }

    public sealed class RpcInvalidParamsException : Exception
    {
        public RpcInvalidParamsException() : base("Invalid params") { }
    }

    /// <summary>Independent frame ingestion, ordered dispatch, and atomic output writes.</summary>
    public sealed class JsonRpcConnection
    {
        private readonly Stream input;
        private readonly Stream output;
        private readonly TextWriter log;
        private readonly Dictionary<string, RpcHandler> handlers = new Dictionary<string, RpcHandler>(StringComparer.Ordinal);
        private readonly SemaphoreSlim writeGate = new SemaphoreSlim(1, 1);

        public JsonRpcConnection(Stream input, Stream output, TextWriter log)
        {
            this.input = input ?? throw new ArgumentNullException(nameof(input));
            this.output = output ?? throw new ArgumentNullException(nameof(output));
            this.log = log ?? throw new ArgumentNullException(nameof(log));
        }

        private readonly Dictionary<string, CancellationTokenSource> pending = new Dictionary<string, CancellationTokenSource>();
        private readonly object pendingGate = new object();
        private volatile bool stopRequested;
        private CancellationTokenSource? readerCancellation;
        public bool StopRequested
        {
            get { return stopRequested; }
            set { stopRequested = value; if (value) { readerCancellation?.Cancel(); } }
        }
        internal const int MaximumOutstandingFrames = 256;
        internal const long MaximumOutstandingBytes = 32 * 1024 * 1024;
        internal const int MaximumCoalescedWatchFrames = 16;
        internal const int MaximumCoalescedWatchInputBytes = 32 * 1024;
        internal const int MaximumCoalescedWatchBufferBytes = 256 * 1024;
        private sealed class Work
        {
            public required byte[] Body { get; init; }
            public string? Key { get; init; }
            public CancellationTokenSource? Cancellation { get; init; }
            public bool Duplicate { get; init; }
        }
        public Action<string, bool>? BeforeDispatch { get; set; }
        private Func<bool>? responseValidator;
        private bool responseValidationAllowed;
        internal void ValidateResponseAtCommit(Func<bool> validator)
        {
            if (!responseValidationAllowed) { throw new InvalidOperationException("No active request response."); }
            responseValidator = validator;
        }

        private readonly SemaphoreSlim dispatchWake = new SemaphoreSlim(0, 1);
        private Func<CancellationToken, Task<bool>>? deferredWork;
        private CancellationTokenSource? deferredStepCancellation;
        private IdleWork? idleWork;
        private bool idleStopped;
        // Dispatch-owned low-priority async step (e.g. deferred dependent diagnostics).
        // Always yields to already admitted wire frames, runs before idle indexing,
        // and drains before clean EOF unless StopRequested/Shutdown clears it.
        internal void SetDeferredWork(Func<CancellationToken, Task<bool>>? step)
        {
            deferredWork = step;
            if (step != null) { WakeDispatch(); }
        }
        internal void WakeDispatch()
        {
            try { dispatchWake.Release(); }
            catch (SemaphoreFullException) { } // One pending wake covers all newly available work.
        }
        private sealed class IdleWork : IDisposable
        {
            internal required Func<CancellationToken, bool> Step;
            internal required Action Retire;
            internal readonly CancellationTokenSource Cancellation = new CancellationTokenSource();
            public void Dispose() { Cancellation.Cancel(); Retire(); Cancellation.Dispose(); }
        }
        // Dispatch-owned, single optional transaction. Return true only when another bounded
        // step remains. Never await this work from a request occupying the dispatch pump.
        internal void SetIdleWork(Func<CancellationToken, bool>? step, Action? retire = null)
        {
            IdleWork? previous = idleWork;
            if (idleStopped) { step = null; }
            idleWork = step == null ? null : new IdleWork { Step = step, Retire = retire ?? (() => { }) };
            previous?.Dispose();
            WakeDispatch();
        }

        // Register before RunAsync.
        public void Register(string method, RpcHandler handler)
        {
            ArgumentException.ThrowIfNullOrEmpty(method);
            ArgumentNullException.ThrowIfNull(handler);
            handlers.Add(method, handler);
        }

        public Task NotifyAsync(string method, JsonElement parameters, CancellationToken cancellationToken, Func<bool>? isCurrent = null)
        {
            ArgumentException.ThrowIfNullOrEmpty(method);
            RpcNotification notification = new RpcNotification
            {
                Method = method,
                Parameters = parameters.ValueKind == JsonValueKind.Undefined ? NullElement() : parameters
            };
            if (notification.Parameters.ValueKind != JsonValueKind.Object && notification.Parameters.ValueKind != JsonValueKind.Array)
            {
                throw new ArgumentException("Notification parameters must be an object or array.", nameof(parameters));
            }

            return SendAsync(JsonSerializer.SerializeToUtf8Bytes(notification, ProtocolJsonContext.Default.RpcNotification), cancellationToken, isCurrent);
        }

        private readonly Dictionary<string, Func<bool, CancellationToken, Task>> outbound = new Dictionary<string, Func<bool, CancellationToken, Task>>(StringComparer.Ordinal);
        private int outboundId;
        // Nonblocking registration requests: never await a response inside serialized dispatch.
        public Task RequestClientAsync(string method, JsonElement parameters, Action<bool> completed, CancellationToken token)
        {
            return RequestClientAsync(method, parameters, (success, _) => { completed(success); return Task.CompletedTask; }, token);
        }

        // Completion is awaited on ordered dispatch, never on the frame reader.
        internal async Task RequestClientAsync(string method, JsonElement parameters, Func<bool, CancellationToken, Task> completed, CancellationToken token)
        {
            string id = "shaderlab-server-" + Interlocked.Increment(ref outboundId);
            lock (pendingGate)
            {
                if (outbound.Count >= 16) { throw new InvalidOperationException("Client request budget exceeded."); }
                outbound.Add(id, completed);
            }
            try
            {
                var request = new RpcRequest { Id = id, Method = method, Parameters = parameters.Clone() };
                await SendAsync(JsonSerializer.SerializeToUtf8Bytes(request, ProtocolJsonContext.Default.RpcRequest), token).ConfigureAwait(false);
            }
            catch { lock (pendingGate) { outbound.Remove(id); } throw; }
        }

        public async Task RunAsync(CancellationToken cancellationToken)
        {
            using var session = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            using var reader = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
            readerCancellation = reader;
            // Admission below bounds both active and queued raw frames. Never backpressure
            // the reader behind stateful work: overflow closes the session instead of hiding cancel.
            var queue = Channel.CreateUnbounded<Work>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
            int outstandingFrames = 0;
            long outstandingBytes = 0;
            void Release(Work work)
            {
                lock (pendingGate)
                {
                    if (work.Cancellation != null)
                    {
                        if (pending.TryGetValue(work.Key!, out var owner) && ReferenceEquals(owner, work.Cancellation))
                        { pending.Remove(work.Key!); }
                        work.Cancellation.Dispose();
                    }
                    outstandingFrames--;
                    outstandingBytes -= work.Body.Length;
                }
            }
            // One worker for the session, not a concurrent task per handler.
            Task dispatch = Task.Run(async () =>
            {
                try
                {
                    while (true)
                    {
                        // Already admitted wire work always wins; optional work cannot reorder FIFO.
                        if (queue.Reader.TryRead(out Work? work))
                        {
                            try
                            {
                                if (!StopRequested && !session.IsCancellationRequested)
                                { await ProcessQueuedAsync(work, queue.Reader, session.Token, Release).ConfigureAwait(false); }
                            }
                            finally { Release(work); }
                            continue;
                        }
                        if (StopRequested || session.IsCancellationRequested) { break; }
                        Func<CancellationToken, Task<bool>>? deferred = deferredWork;
                        if (deferred != null)
                        {
                            using var stepCts = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
                            bool preempted = false;
                            lock (pendingGate)
                            {
                                if (queue.Reader.TryPeek(out _)) { preempted = true; }
                                else { deferredStepCancellation = stepCts; }
                            }
                            if (preempted) { continue; }
                            bool moreDeferred = false;
                            try { moreDeferred = await deferred(stepCts.Token).ConfigureAwait(false); }
                            catch (OperationCanceledException) when (session.IsCancellationRequested) { throw; }
                            catch (OperationCanceledException) { continue; }
                            catch (Exception error)
                            { await log.WriteLineAsync("Deferred diagnostic publication stopped: " + error.Message).ConfigureAwait(false); }
                            finally
                            {
                                lock (pendingGate)
                                {
                                    if (ReferenceEquals(deferredStepCancellation, stepCts)) { deferredStepCancellation = null; }
                                }
                            }
                            if (moreDeferred) { continue; }
                            if (queue.Reader.TryPeek(out _)) { continue; }
                        }
                        if (StopRequested || session.IsCancellationRequested || queue.Reader.Completion.IsCompleted) { break; }
                        IdleWork? optional = idleWork;
                        if (optional != null)
                        {
                            bool more = false;
                            using var linked = CancellationTokenSource.CreateLinkedTokenSource(session.Token, optional.Cancellation.Token);
                            try { more = optional.Step(linked.Token); }
                            catch (OperationCanceledException) when (session.IsCancellationRequested) { throw; }
                            catch (Exception error)
                            { await log.WriteLineAsync("Optional workspace index stopped: " + error.Message).ConfigureAwait(false); }
                            if (!more && ReferenceEquals(idleWork, optional)) { SetIdleWork(null); }
                            continue;
                        }
                        await dispatchWake.WaitAsync(session.Token).ConfigureAwait(false);
                    }
                }
                catch { session.Cancel(); throw; }
                finally { idleStopped = true; SetIdleWork(null); reader.Cancel(); }
            });
            bool inputFailed = false;
            try
            {
                while (!StopRequested)
                {
                    byte[]? body = await MessageFraming.ReadAsync(input, reader.Token).ConfigureAwait(false);
                    // Clean EOF drains admitted work; it must not manufacture request cancellation.
                    if (body == null) { break; }
                    Work? work = Admit(body, session.Token);
                    if (work == null) { continue; }
                    bool overflow;
                    lock (pendingGate)
                    {
                        outstandingFrames++;
                        outstandingBytes += body.Length;
                        overflow = outstandingFrames > MaximumOutstandingFrames || outstandingBytes > MaximumOutstandingBytes;
                    }
                    if (overflow)
                    {
                        Release(work);
                        throw new InvalidDataException("JSON-RPC dispatch budget exceeded.");
                    }
                    if (!queue.Writer.TryWrite(work)) { Release(work); break; }
                    lock (pendingGate) { deferredStepCancellation?.Cancel(); }
                    WakeDispatch();

                }
            }
            catch (OperationCanceledException) when (reader.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            { if (!StopRequested && !session.IsCancellationRequested) { throw; } }
            catch { inputFailed = true; session.Cancel(); throw; }
            finally
            {
                queue.Writer.TryComplete();
                WakeDispatch();
                try { await dispatch.ConfigureAwait(false); }
                // Cancelling idle dispatch is cleanup after an input failure. Preserve the
                // original framing/IO exception rather than replacing it with this wake cancellation.
                catch (OperationCanceledException) when (inputFailed && session.IsCancellationRequested) { }
                finally
                {
                    while (queue.Reader.TryRead(out Work? abandoned)) { Release(abandoned); }
                    lock (pendingGate) { outbound.Clear(); }
                    readerCancellation = null;
                }
            }
        }

        private Work? Admit(byte[] body, CancellationToken token)
        {
            try
            {
                using JsonDocument document = JsonDocument.Parse(body);
                JsonElement root = document.RootElement;
                if (root.ValueKind == JsonValueKind.Object &&
                    root.TryGetProperty("jsonrpc", out JsonElement version) && version.ValueKind == JsonValueKind.String && version.GetString() == "2.0" &&
                    root.TryGetProperty("method", out JsonElement method) && method.ValueKind == JsonValueKind.String)
                {
                    bool hasId = root.TryGetProperty("id", out JsonElement id);
                    if (!hasId && method.GetString() == "$/cancelRequest")
                    {
                        if (root.TryGetProperty("params", out JsonElement parameters) && parameters.ValueKind == JsonValueKind.Object &&
                            parameters.TryGetProperty("id", out JsonElement target) &&
                            (target.ValueKind == JsonValueKind.String || target.ValueKind == JsonValueKind.Number || target.ValueKind == JsonValueKind.Null))
                        {
                            lock (pendingGate)
                            { if (pending.TryGetValue(RequestKey(target), out var source)) { source.Cancel(); } }
                        }
                        return null;
                    }
                    if (hasId && (id.ValueKind == JsonValueKind.String || id.ValueKind == JsonValueKind.Number || id.ValueKind == JsonValueKind.Null))
                    {
                        string key = RequestKey(id);
                        lock (pendingGate)
                        {
                            if (pending.ContainsKey(key)) { return new Work { Body = body, Duplicate = true }; }
                            var source = CancellationTokenSource.CreateLinkedTokenSource(token);
                            pending.Add(key, source);
                            return new Work { Body = body, Key = key, Cancellation = source };
                        }
                    }
                }
            }
            catch (JsonException) { } // Ordered dispatch emits protocol errors.
            return new Work { Body = body };
        }

        // Look only at already admitted consecutive notifications. Originals retain their
        // admission charges until the single awaited handler completes (including failure).
        private async Task ProcessQueuedAsync(Work first, ChannelReader<Work> queue, CancellationToken token, Action<Work> release)
        {
            if (first.Body.Length > MaximumCoalescedWatchInputBytes || !IsCoalescibleWatch(first))
            { await ProcessAsync(first, token).ConfigureAwait(false); return; }

            var batch = new List<Work> { first };
            int inputBytes = first.Body.Length;
            try
            {
                while (batch.Count < MaximumCoalescedWatchFrames && !token.IsCancellationRequested &&
                    queue.TryPeek(out Work? next) && next.Body.Length <= MaximumCoalescedWatchInputBytes - inputBytes &&
                    IsCoalescibleWatch(next))
                {
                    if (!queue.TryRead(out Work? taken)) { break; }
                    batch.Add(taken);
                    inputBytes += taken.Body.Length;
                }
                if (batch.Count == 1) { await ProcessAsync(first, token).ConfigureAwait(false); return; }

                // Fixed, non-expanding scratch buffer. The 32 KiB input cap also bounds
                // JSON escaping expansion (at most sixfold); no original frame is replaced.
                byte[] buffer = new byte[MaximumCoalescedWatchBufferBytes];
                using var stream = new MemoryStream(buffer, 0, buffer.Length, writable: true, publiclyVisible: true);
                stream.SetLength(0);
                using (var writer = new Utf8JsonWriter(stream))
                {
                    writer.WriteStartObject();
                    writer.WriteString("jsonrpc", "2.0");
                    writer.WriteString("method", "workspace/didChangeWatchedFiles");
                    writer.WriteStartObject("params");
                    writer.WriteStartArray("changes");
                    foreach (Work item in batch)
                    {
                        using JsonDocument document = JsonDocument.Parse(item.Body);
                        foreach (JsonElement change in document.RootElement.GetProperty("params").GetProperty("changes").EnumerateArray())
                        { change.WriteTo(writer); }
                    }
                    writer.WriteEndArray();
                    writer.WriteEndObject();
                    writer.WriteEndObject();
                }
                await ProcessAsync(first, token, buffer.AsMemory(0, checked((int)stream.Length))).ConfigureAwait(false);
            }
            finally
            {
                // The caller owns first, even if validation/building/dispatch throws.
                for (int i = 1; i < batch.Count; i++) { release(batch[i]); }
            }
        }

        private static bool IsCoalescibleWatch(Work work)
        {
            try
            {
                using JsonDocument document = JsonDocument.Parse(work.Body);
                JsonElement root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object || root.TryGetProperty("id", out _) ||
                    !root.TryGetProperty("jsonrpc", out var version) || version.ValueKind != JsonValueKind.String || version.GetString() != "2.0" ||
                    !root.TryGetProperty("method", out var method) || method.ValueKind != JsonValueKind.String || method.GetString() != "workspace/didChangeWatchedFiles" ||
                    !root.TryGetProperty("params", out var parameters) || parameters.ValueKind != JsonValueKind.Object ||
                    !parameters.TryGetProperty("changes", out var changes) || changes.ValueKind != JsonValueKind.Array || changes.GetArrayLength() == 0)
                { return false; }
                foreach (JsonElement change in changes.EnumerateArray())
                {
                    if (change.ValueKind != JsonValueKind.Object ||
                        !change.TryGetProperty("uri", out var uri) || uri.ValueKind != JsonValueKind.String ||
                        !change.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.Number || !type.TryGetInt32(out _))
                    { return false; }
                }
                return true;
            }
            catch (JsonException) { return false; }
        }

        private async Task ProcessAsync(Work work, CancellationToken cancellationToken, ReadOnlyMemory<byte>? mergedBody = null)
        {
            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(mergedBody ?? work.Body);
            }
            catch (JsonException)
            {
                await SendWorkErrorAsync(work, NullElement(), -32700, "Parse error", cancellationToken).ConfigureAwait(false);
                return;
            }

            using (document)
            {
                JsonElement root = document.RootElement;
                JsonElement id = NullElement();
                bool hasId = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("id", out id);
                bool validId = !hasId || id.ValueKind == JsonValueKind.String || id.ValueKind == JsonValueKind.Number || id.ValueKind == JsonValueKind.Null;
                if (root.ValueKind != JsonValueKind.Object || !validId ||
                    !root.TryGetProperty("jsonrpc", out JsonElement version) || version.ValueKind != JsonValueKind.String || version.GetString() != "2.0")
                {
                    await SendWorkErrorAsync(work, validId && hasId ? id : NullElement(), -32600, "Invalid Request", cancellationToken).ConfigureAwait(false);
                    return;
                }

                if (!root.TryGetProperty("method", out JsonElement method))
                {
                    // Responses never elicit responses; callbacks run on the same ordered
                    // worker as handlers, so callback state cannot race document mutations.
                    bool result = root.TryGetProperty("result", out _);
                    bool error = root.TryGetProperty("error", out JsonElement errorValue);
                    bool validError = error && errorValue.ValueKind == JsonValueKind.Object &&
                        errorValue.TryGetProperty("code", out JsonElement code) && code.ValueKind == JsonValueKind.Number && code.TryGetInt32(out _) &&
                        errorValue.TryGetProperty("message", out JsonElement message) && message.ValueKind == JsonValueKind.String;
                    if (hasId && (result && !error || !result && validError))
                    {
                        Func<bool, CancellationToken, Task>? callback = null;
                        if (id.ValueKind == JsonValueKind.String)
                        { lock (pendingGate) { outbound.Remove(id.GetString()!, out callback); } }
                        if (callback != null)
                        {
                            try { await callback(result, cancellationToken).ConfigureAwait(false); }
                            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                            catch (Exception)
                            { await log.WriteLineAsync("JSON-RPC client completion failed.").ConfigureAwait(false); }
                        }
                        else { await log.WriteLineAsync("Ignoring untracked JSON-RPC response.").ConfigureAwait(false); }
                        return;
                    }

                    await SendWorkErrorAsync(work, hasId ? id : NullElement(), -32600, "Invalid Request", cancellationToken).ConfigureAwait(false);
                    return;
                }

                if (method.ValueKind != JsonValueKind.String)
                {
                    await SendWorkErrorAsync(work, hasId ? id : NullElement(), -32600, "Invalid Request", cancellationToken).ConfigureAwait(false);
                    return;
                }

                JsonElement parameters = default;
                if (root.TryGetProperty("params", out parameters) && parameters.ValueKind != JsonValueKind.Object && parameters.ValueKind != JsonValueKind.Array &&
                    !(method.GetString() == "shutdown" && parameters.ValueKind == JsonValueKind.Null))
                {
                    if (hasId)
                    {
                        await SendWorkErrorAsync(work, id, -32602, "Invalid params", cancellationToken).ConfigureAwait(false);
                    }

                    return;
                }

                string methodName = method.GetString()!;
                if (work.Duplicate)
                {
                    await SendWorkErrorAsync(work, id, -32600, "Duplicate active request ID", cancellationToken).ConfigureAwait(false);
                    return;
                }
                if (work.Cancellation?.IsCancellationRequested == true)
                {
                    await SendWorkErrorAsync(work, id, -32800, "Request cancelled", cancellationToken).ConfigureAwait(false);
                    return;
                }

                try { BeforeDispatch?.Invoke(methodName, hasId); }
                catch (RpcException error)
                {
                    if (hasId) { await SendWorkErrorAsync(work, id, error.Code, error.Message, cancellationToken).ConfigureAwait(false); }
                    return;
                }

                if (!handlers.TryGetValue(methodName, out RpcHandler? handler))
                {
                    if (hasId)
                    {
                        await SendWorkErrorAsync(work, id, -32601, "Method not found", cancellationToken).ConfigureAwait(false);
                    }

                    return;
                }

                using CancellationTokenSource notificationCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                CancellationTokenSource requestCancellation = work.Cancellation ?? notificationCancellation;
                JsonElement response;
                Func<bool>? validator = null;
                responseValidator = null; responseValidationAllowed = hasId;
                try
                {
                    response = await handler(parameters, requestCancellation.Token).ConfigureAwait(false);
                    requestCancellation.Token.ThrowIfCancellationRequested();
                    validator = responseValidator;
                }
                catch (RpcException error)
                {
                    if (hasId) { await SendWorkErrorAsync(work, id, error.Code, error.Message, cancellationToken).ConfigureAwait(false); }
                    return;
                }
                catch (RpcInvalidParamsException)
                {
                    if (hasId)
                    {
                        await SendWorkErrorAsync(work, id, -32602, "Invalid params", cancellationToken).ConfigureAwait(false);
                    }

                    return;
                }
                catch (OperationCanceledException) when (requestCancellation.IsCancellationRequested)
                {
                    if (hasId && !cancellationToken.IsCancellationRequested)
                    {
                        await SendWorkErrorAsync(work, id, -32800, "Request cancelled", cancellationToken).ConfigureAwait(false);
                    }
                    return;
                }
                catch (Exception)
                {
                    await log.WriteLineAsync("JSON-RPC handler failed.").ConfigureAwait(false);
                    if (hasId)
                    {
                        await SendWorkErrorAsync(work, id, -32603, "Internal error", cancellationToken).ConfigureAwait(false);
                    }

                    return;
                }

                finally { responseValidator = null; responseValidationAllowed = false; }
                if (hasId)
                {
                    RpcSuccess success = new RpcSuccess { Id = id, Result = response.ValueKind == JsonValueKind.Undefined ? NullElement() : response };
                    RpcFailure cancelled = new RpcFailure { Id = id, Error = new RpcError { Code = -32800, Message = "Request cancelled" } };
                    await SendAsync(JsonSerializer.SerializeToUtf8Bytes(success, ProtocolJsonContext.Default.RpcSuccess), cancellationToken,
                        completing: work, cancelledBody: JsonSerializer.SerializeToUtf8Bytes(cancelled, ProtocolJsonContext.Default.RpcFailure),
                        responseCheck: validator, modifiedBody: JsonSerializer.SerializeToUtf8Bytes(new RpcFailure { Id = id, Error = new RpcError { Code = -32801, Message = "Content modified" } }, ProtocolJsonContext.Default.RpcFailure)).ConfigureAwait(false);
                    responseValidator = null; responseValidationAllowed = false;
                }
            }
        }

        private Task SendWorkErrorAsync(Work work, JsonElement id, int code, string message, CancellationToken token)
        {
            RpcFailure failure = new RpcFailure { Id = id, Error = new RpcError { Code = code, Message = message } };
            return SendAsync(JsonSerializer.SerializeToUtf8Bytes(failure, ProtocolJsonContext.Default.RpcFailure), token, completing: work);
        }

        private async Task SendAsync(byte[] body, CancellationToken cancellationToken, Func<bool>? isCurrent = null, Work? completing = null, byte[]? cancelledBody = null, Func<bool>? responseCheck = null, byte[]? modifiedBody = null)
        {
            await writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (responseCheck != null)
                {
                    bool valid;
                    try { valid = responseCheck(); }
                    catch (Exception) when (!cancellationToken.IsCancellationRequested) { valid = false; }
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!valid) { body = modifiedBody!; }
                }
                if (completing?.Cancellation != null)
                {
                    lock (pendingGate)
                    {
                        // The output gate and pending lock define the response commit point:
                        // cancellation before it wins; later cancellation cannot affect a reused ID.
                        if (cancelledBody != null && completing.Cancellation.IsCancellationRequested) { body = cancelledBody; }
                        if (pending.TryGetValue(completing.Key!, out var owner) && ReferenceEquals(owner, completing.Cancellation))
                        { pending.Remove(completing.Key!); }
                    }
                }
                if (isCurrent == null || isCurrent())
                {
                    await MessageFraming.WriteAsync(output, body, cancellationToken).ConfigureAwait(false);
                }
            }
            finally
            {
                writeGate.Release();
            }
        }

        private static string RequestKey(JsonElement id)
        {
            return id.ValueKind == JsonValueKind.String ? "s:" + id.GetString() :
                id.ValueKind == JsonValueKind.Undefined ? "null" : id.GetRawText();
        }

        private static JsonElement NullElement()
        {
            using JsonDocument document = JsonDocument.Parse("null");
            return document.RootElement.Clone();
        }
    }
}
