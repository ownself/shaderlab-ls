using System.Text.Json;
using ShaderLab.Protocol.JsonRpc;
using ShaderLab.Protocol.Lsp;
using ShaderLab.Protocol.Serialization;

namespace ShaderLab.Server.Handlers;

internal sealed class LspLifecycleService
{
    private readonly Action _requestStop;
    private readonly object _gate = new();
    private LifecycleState _state;
    private bool _initializedNotificationReceived;

    public LspLifecycleService(Action requestStop)
    {
        _requestStop = requestStop;
    }

    public bool ExitRequested { get; private set; }

    public int ExitCode { get; private set; } = 1;

    public void Register(JsonRpcRouter router)
    {
        // Lifecycle admission is centralized so unknown methods obey LSP state rules too.
        router.SetRequestAdmissionHandler(AdmitRequest);
        router.RegisterRequest("initialize", InitializeAsync);
        router.RegisterNotification("initialized", InitializedAsync);
        router.RegisterRequest("shutdown", ShutdownAsync);
        router.RegisterNotification("exit", ExitAsync);
    }

    private ValueTask<JsonElement?> InitializeAsync(
        JsonElement? parameters,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        InitializeParams? initializeParams;
        try
        {
            initializeParams = parameters.HasValue && parameters.Value.ValueKind == JsonValueKind.Object
                ? JsonSerializer.Deserialize(
                    parameters.Value,
                    ProtocolJsonSerializerContext.Default.InitializeParams)
                : null;
        }
        catch (JsonException)
        {
            throw new JsonRpcHandlerException(
                JsonRpcErrorCodes.InvalidParams,
                "Invalid initialize parameters.",
                null);
        }

        if (initializeParams is null || initializeParams.Capabilities.ValueKind != JsonValueKind.Object)
        {
            throw new JsonRpcHandlerException(
                JsonRpcErrorCodes.InvalidParams,
                "initialize params.capabilities must be an object.");
        }

        lock (_gate)
        {
            if (_state != LifecycleState.Created)
            {
                throw new JsonRpcHandlerException(
                    JsonRpcErrorCodes.InvalidRequest,
                    "The server has already been initialized.");
            }

            _state = LifecycleState.Initialized;
        }

        InitializeResult result = new()
        {
            Capabilities = new ServerCapabilities
            {
                TextDocumentSync = 0,
            },
            ServerInfo = new ServerInfo
            {
                Name = "shaderlab-ls",
                Version = "2.0.0-phase0",
            },
        };

        return ValueTask.FromResult<JsonElement?>(ProtocolJsonSerializer.ToElement(
            result,
            ProtocolJsonSerializerContext.Default.InitializeResult));
    }

    private ValueTask InitializedAsync(JsonElement? parameters, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!parameters.HasValue || parameters.Value.ValueKind != JsonValueKind.Object)
        {
            throw new JsonRpcHandlerException(
                JsonRpcErrorCodes.InvalidParams,
                "initialized params must be an object.");
        }

        lock (_gate)
        {
            if (_state != LifecycleState.Initialized || _initializedNotificationReceived)
            {
                throw new JsonRpcHandlerException(
                    JsonRpcErrorCodes.InvalidRequest,
                    "Unexpected initialized notification.");
            }

            _initializedNotificationReceived = true;
        }

        return ValueTask.CompletedTask;
    }

    private ValueTask<JsonElement?> ShutdownAsync(
        JsonElement? parameters,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (_state == LifecycleState.Created)
            {
                throw new JsonRpcHandlerException(
                    JsonRpcErrorCodes.ServerNotInitialized,
                    "The server has not been initialized.");
            }

            if (_state == LifecycleState.Shutdown)
            {
                throw new JsonRpcHandlerException(
                    JsonRpcErrorCodes.InvalidRequest,
                    "The server has already shut down.");
            }

            _state = LifecycleState.Shutdown;
        }

        return ValueTask.FromResult<JsonElement?>(null);
    }

    private JsonRpcHandlerException? AdmitRequest(string method)
    {
        lock (_gate)
        {
            if (string.Equals(method, "initialize", StringComparison.Ordinal))
            {
                return null;
            }

            if (_state == LifecycleState.Created)
            {
                return new JsonRpcHandlerException(
                    JsonRpcErrorCodes.ServerNotInitialized,
                    "The server has not been initialized.");
            }

            if (_state == LifecycleState.Shutdown)
            {
                return new JsonRpcHandlerException(
                    JsonRpcErrorCodes.InvalidRequest,
                    "The server has shut down.");
            }

            return null;
        }
    }

    private ValueTask ExitAsync(JsonElement? parameters, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            ExitRequested = true;
            ExitCode = _state == LifecycleState.Shutdown ? 0 : 1;
        }

        _requestStop();
        return ValueTask.CompletedTask;
    }

    private enum LifecycleState
    {
        Created,
        Initialized,
        Shutdown,
    }
}
