using ShaderLab.Protocol.JsonRpc;
using ShaderLab.Server.Handlers;
using ShaderLab.Server.Routing;

namespace ShaderLab.Server;

public static class ShaderLabServerHost
{
    public static async Task<int> RunAsync(
        Stream input,
        Stream output,
        bool enablePhase0TestRoutes = false,
        Action<string>? logError = null,
        CancellationToken cancellationToken = default)
    {
        JsonRpcRouter router = new();
        await using JsonRpcServer server = new(input, output, router, logError);
        LspLifecycleService lifecycle = new(server.RequestStop);
        lifecycle.Register(router);

        if (enablePhase0TestRoutes)
        {
            Phase0TestRoutes.Register(router);
        }

        JsonRpcServerRunResult result = await server.RunAsync(cancellationToken).ConfigureAwait(false);
        if (result == JsonRpcServerRunResult.ProtocolError)
        {
            return 2;
        }

        return lifecycle.ExitRequested ? lifecycle.ExitCode : 0;
    }
}
