using System.Text.Json;
using ShaderLab.Protocol.JsonRpc;

namespace ShaderLab.Server.Routing;

internal static class Phase0TestRoutes
{
    public static void Register(JsonRpcRouter router)
    {
        router.RegisterRequest("shaderlab.test/echo", EchoAsync);
        router.RegisterRequest("shaderlab.test/delay", DelayAsync);
        router.RegisterRequest("shaderlab.test/throw", ThrowAsync);
    }

    private static ValueTask<JsonElement?> EchoAsync(
        JsonElement? parameters,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(parameters);
    }

    private static async ValueTask<JsonElement?> DelayAsync(
        JsonElement? parameters,
        CancellationToken cancellationToken)
    {
        if (!parameters.HasValue ||
            parameters.Value.ValueKind != JsonValueKind.Object ||
            !parameters.Value.TryGetProperty("milliseconds", out JsonElement delayElement) ||
            !delayElement.TryGetInt32(out int delay) ||
            delay < 0)
        {
            throw new JsonRpcHandlerException(
                JsonRpcErrorCodes.InvalidParams,
                "milliseconds must be a non-negative integer.");
        }

        await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
        return parameters;
    }

    private static ValueTask<JsonElement?> ThrowAsync(
        JsonElement? parameters,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        throw new InvalidOperationException("Phase 0 test exception.");
    }
}
