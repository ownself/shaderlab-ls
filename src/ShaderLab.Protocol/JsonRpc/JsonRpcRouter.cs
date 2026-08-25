using System.Text.Json;

namespace ShaderLab.Protocol.JsonRpc;

public delegate ValueTask<JsonElement?> JsonRpcRequestHandler(
    JsonElement? parameters,
    CancellationToken cancellationToken);

public delegate ValueTask JsonRpcNotificationHandler(
    JsonElement? parameters,
    CancellationToken cancellationToken);

public delegate JsonRpcHandlerException? JsonRpcRequestAdmissionHandler(string method);

public sealed class JsonRpcRouter
{
    private readonly Dictionary<string, JsonRpcRequestHandler> _requestHandlers =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, JsonRpcNotificationHandler> _notificationHandlers =
        new(StringComparer.Ordinal);
    private JsonRpcRequestAdmissionHandler? _requestAdmissionHandler;
    private bool _sealed;

    public void RegisterRequest(string method, JsonRpcRequestHandler handler)
    {
        EnsureCanRegister(method, handler);
        if (!_requestHandlers.TryAdd(method, handler))
        {
            throw new InvalidOperationException($"A request handler is already registered for '{method}'.");
        }
    }

    public void RegisterNotification(string method, JsonRpcNotificationHandler handler)
    {
        EnsureCanRegister(method, handler);
        if (!_notificationHandlers.TryAdd(method, handler))
        {
            throw new InvalidOperationException($"A notification handler is already registered for '{method}'.");
        }
    }

    public void SetRequestAdmissionHandler(JsonRpcRequestAdmissionHandler handler)
    {
        EnsureCanRegister("request admission", handler);
        if (_requestAdmissionHandler is not null)
        {
            throw new InvalidOperationException("A request admission handler is already registered.");
        }

        _requestAdmissionHandler = handler;
    }

    internal void Seal()
    {
        _sealed = true;
    }

    internal bool TryGetRequestHandler(string method, out JsonRpcRequestHandler handler)
    {
        return _requestHandlers.TryGetValue(method, out handler!);
    }

    internal bool TryGetNotificationHandler(string method, out JsonRpcNotificationHandler handler)
    {
        return _notificationHandlers.TryGetValue(method, out handler!);
    }

    internal JsonRpcHandlerException? GetRequestRejection(string method)
    {
        return _requestAdmissionHandler?.Invoke(method);
    }

    private void EnsureCanRegister(string method, Delegate handler)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(method);
        ArgumentNullException.ThrowIfNull(handler);
        if (_sealed)
        {
            throw new InvalidOperationException("The JSON-RPC router is sealed.");
        }
    }
}
