using System.Text.Json;
using ShaderLab.Protocol.JsonRpc;

namespace ShaderLab.Server.E2E;

public sealed class JsonRpcServerTranscriptTests
{
    private static readonly TimeSpan ProcessTimeout = TimeSpan.FromSeconds(10);
    private static readonly string[] CoalescedEchoMessages =
    {
        "{\"jsonrpc\":\"2.0\",\"id\":31,\"method\":\"shaderlab.test/echo\",\"params\":{\"value\":31}}",
        "{\"jsonrpc\":\"2.0\",\"id\":32,\"method\":\"shaderlab.test/echo\",\"params\":{\"value\":32}}",
    };
    private static readonly int[] ExpectedCoalescedValues = { 31, 32 };

    [Fact]
    public async Task LifecycleTranscriptSupportsBothIdKindsAndUnknownMethods()
    {
        await using ServerProcess server = ServerProcess.Start();

        await SendInitializeAsync(server, "1");
        JsonElement initialize = await ReadWithTimeoutAsync(server);
        Assert.Equal(1, initialize.GetProperty("id").GetInt32());
        Assert.Equal(
            "shaderlab-ls",
            initialize.GetProperty("result").GetProperty("serverInfo").GetProperty("name").GetString());
        Assert.Equal(
            0,
            initialize.GetProperty("result").GetProperty("capabilities")
                .GetProperty("textDocumentSync").GetInt32());

        await server.SendJsonAsync("{\"jsonrpc\":\"2.0\",\"method\":\"initialized\",\"params\":{}}");
        await server.SendJsonAsync("{\"jsonrpc\":\"2.0\",\"method\":\"unknown/notification\"}");
        await server.SendJsonAsync(
            "{\"jsonrpc\":\"2.0\",\"id\":\"missing\",\"method\":\"unknown/request\"}");
        JsonElement unknown = await ReadWithTimeoutAsync(server);
        Assert.Equal("missing", unknown.GetProperty("id").GetString());
        Assert.Equal(
            JsonRpcErrorCodes.MethodNotFound,
            unknown.GetProperty("error").GetProperty("code").GetInt32());

        await server.SendJsonAsync(
            "{\"jsonrpc\":\"2.0\",\"id\":\"shutdown\",\"method\":\"shutdown\"}");
        JsonElement shutdown = await ReadWithTimeoutAsync(server);
        Assert.Equal("shutdown", shutdown.GetProperty("id").GetString());
        Assert.Equal(JsonValueKind.Null, shutdown.GetProperty("result").ValueKind);

        await server.SendJsonAsync("{\"jsonrpc\":\"2.0\",\"method\":\"exit\"}");
        Assert.Equal(0, await server.WaitForExitAsync(ProcessTimeout));
        Assert.Equal(string.Empty, await server.ReadStderrAsync());
    }

    [Fact]
    public async Task ExitBeforeShutdownUsesFailureExitCodeWithoutStdout()
    {
        await using ServerProcess server = ServerProcess.Start();

        await server.SendJsonAsync("{\"jsonrpc\":\"2.0\",\"method\":\"exit\"}");

        Assert.Equal(1, await server.WaitForExitAsync(ProcessTimeout));
        using CancellationTokenSource timeoutSource = new(ProcessTimeout);
        Assert.Empty(await server.ReadRemainingStdoutAsync(timeoutSource.Token));
    }

    [Fact]
    public async Task LifecycleAdmissionRejectsRequestsBeforeInitializeAndAfterShutdown()
    {
        await using ServerProcess server = ServerProcess.Start();

        await server.SendJsonAsync(
            "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"shaderlab.test/echo\",\"params\":{}}");
        JsonElement beforeInitialize = await ReadWithTimeoutAsync(server);
        Assert.Equal(
            JsonRpcErrorCodes.ServerNotInitialized,
            beforeInitialize.GetProperty("error").GetProperty("code").GetInt32());

        await InitializeAndDiscardResponseAsync(server);
        await server.SendJsonAsync(
            "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"shutdown\"}");
        await ReadWithTimeoutAsync(server);
        await server.SendJsonAsync(
            "{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"shaderlab.test/echo\",\"params\":{}}");
        JsonElement afterShutdown = await ReadWithTimeoutAsync(server);
        Assert.Equal(
            JsonRpcErrorCodes.InvalidRequest,
            afterShutdown.GetProperty("error").GetProperty("code").GetInt32());

        await server.SendJsonAsync("{\"jsonrpc\":\"2.0\",\"method\":\"exit\"}");
        Assert.Equal(0, await server.WaitForExitAsync(ProcessTimeout));
    }

    [Fact]
    public async Task InvalidInitializeParametersDoNotAdvanceLifecycle()
    {
        await using ServerProcess server = ServerProcess.Start();

        await server.SendJsonAsync(
            "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":[]}");
        JsonElement invalid = await ReadWithTimeoutAsync(server);
        Assert.Equal(
            JsonRpcErrorCodes.InvalidParams,
            invalid.GetProperty("error").GetProperty("code").GetInt32());

        await InitializeAndDiscardResponseAsync(server);
        await ShutdownAndExitAsync(server);
    }

    [Fact]
    public async Task OneHundredConcurrentEchoRequestsProduceIndependentFrames()
    {
        await using ServerProcess server = ServerProcess.Start();
        await InitializeAndDiscardResponseAsync(server);

        for (int id = 1; id <= 100; id++)
        {
            await server.SendJsonAsync(
                $"{{\"jsonrpc\":\"2.0\",\"id\":{id},\"method\":\"shaderlab.test/echo\",\"params\":{{\"value\":{id}}}}}");
        }

        HashSet<int> responses = new();
        for (int count = 0; count < 100; count++)
        {
            JsonElement response = await ReadWithTimeoutAsync(server);
            int id = response.GetProperty("id").GetInt32();
            Assert.Equal(id, response.GetProperty("result").GetProperty("value").GetInt32());
            Assert.True(responses.Add(id), $"Duplicate response id {id}.");
        }

        Assert.Equal(100, responses.Count);
        await ShutdownAndExitAsync(server);
    }

    [Fact]
    public async Task ProcessHandlesFragmentedAndCoalescedFrames()
    {
        await using ServerProcess server = ServerProcess.Start();
        await InitializeAndDiscardResponseAsync(server);

        await server.SendFragmentedJsonAsync(
            "{\"jsonrpc\":\"2.0\",\"id\":30,\"method\":\"shaderlab.test/echo\",\"params\":{\"value\":30}}",
            fragmentSize: 1);
        JsonElement fragmented = await ReadWithTimeoutAsync(server);
        Assert.Equal(30, fragmented.GetProperty("result").GetProperty("value").GetInt32());

        await server.SendCoalescedJsonAsync(CoalescedEchoMessages);
        HashSet<int> values = new();
        values.Add((await ReadWithTimeoutAsync(server)).GetProperty("result").GetProperty("value").GetInt32());
        values.Add((await ReadWithTimeoutAsync(server)).GetProperty("result").GetProperty("value").GetInt32());
        Assert.Equal(ExpectedCoalescedValues, values.Order());

        await ShutdownAndExitAsync(server);
    }

    [Fact]
    public async Task CancellingLongRequestDoesNotAffectAnotherRequest()
    {
        await using ServerProcess server = ServerProcess.Start();
        await InitializeAndDiscardResponseAsync(server);

        await server.SendJsonAsync(
            "{\"jsonrpc\":\"2.0\",\"id\":10,\"method\":\"shaderlab.test/delay\",\"params\":{\"milliseconds\":5000}}");
        await server.SendJsonAsync(
            "{\"jsonrpc\":\"2.0\",\"id\":11,\"method\":\"shaderlab.test/echo\",\"params\":{\"value\":11}}");
        await server.SendJsonAsync(
            "{\"jsonrpc\":\"2.0\",\"method\":\"$/cancelRequest\",\"params\":{\"id\":10}}");

        Dictionary<int, JsonElement> responses = new();
        for (int count = 0; count < 2; count++)
        {
            JsonElement response = await ReadWithTimeoutAsync(server);
            responses.Add(response.GetProperty("id").GetInt32(), response);
        }

        Assert.Equal(
            JsonRpcErrorCodes.RequestCancelled,
            responses[10].GetProperty("error").GetProperty("code").GetInt32());
        Assert.Equal(11, responses[11].GetProperty("result").GetProperty("value").GetInt32());
        await ShutdownAndExitAsync(server);
    }

    [Fact]
    public async Task HandlerExceptionReturnsInternalErrorAndServerContinues()
    {
        await using ServerProcess server = ServerProcess.Start();
        await InitializeAndDiscardResponseAsync(server);

        await server.SendJsonAsync(
            "{\"jsonrpc\":\"2.0\",\"id\":20,\"method\":\"shaderlab.test/throw\"}");
        JsonElement failure = await ReadWithTimeoutAsync(server);
        Assert.Equal(
            JsonRpcErrorCodes.InternalError,
            failure.GetProperty("error").GetProperty("code").GetInt32());

        await server.SendJsonAsync(
            "{\"jsonrpc\":\"2.0\",\"id\":21,\"method\":\"shaderlab.test/echo\",\"params\":{\"ok\":true}}");
        JsonElement success = await ReadWithTimeoutAsync(server);
        Assert.True(success.GetProperty("result").GetProperty("ok").GetBoolean());

        await ShutdownAndExitAsync(server);
        Assert.Contains("Handler 'shaderlab.test/throw' failed", await server.ReadStderrAsync());
    }

    [Fact]
    public async Task MalformedFrameCausesControlledExitWithoutStdoutPollution()
    {
        await using ServerProcess server = ServerProcess.Start();
        await server.WriteRawAsync("Content-Length: 5\r\n\r\n{}");
        server.CloseInput();

        Assert.Equal(2, await server.WaitForExitAsync(ProcessTimeout));
        using CancellationTokenSource timeoutSource = new(ProcessTimeout);
        Assert.Empty(await server.ReadRemainingStdoutAsync(timeoutSource.Token));
        string stderr = await server.ReadStderrAsync();
        Assert.Contains("LSP framing error:", stderr);
        Assert.DoesNotContain("Unhandled exception", stderr, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task SendInitializeAsync(ServerProcess server, string id)
    {
        await server.SendJsonAsync(
            $"{{\"jsonrpc\":\"2.0\",\"id\":{id},\"method\":\"initialize\",\"params\":{{\"capabilities\":{{}}}}}}");
    }

    private static async Task InitializeAndDiscardResponseAsync(ServerProcess server)
    {
        await SendInitializeAsync(server, "1");
        await ReadWithTimeoutAsync(server);
        await server.SendJsonAsync("{\"jsonrpc\":\"2.0\",\"method\":\"initialized\",\"params\":{}}");
    }

    private static async Task ShutdownAndExitAsync(ServerProcess server)
    {
        await server.SendJsonAsync(
            "{\"jsonrpc\":\"2.0\",\"id\":1000,\"method\":\"shutdown\"}");
        JsonElement shutdown = await ReadWithTimeoutAsync(server);
        Assert.Equal(1000, shutdown.GetProperty("id").GetInt32());
        await server.SendJsonAsync("{\"jsonrpc\":\"2.0\",\"method\":\"exit\"}");
        Assert.Equal(0, await server.WaitForExitAsync(ProcessTimeout));
    }

    private static async Task<JsonElement> ReadWithTimeoutAsync(ServerProcess server)
    {
        using CancellationTokenSource timeoutSource = new(ProcessTimeout);
        return await server.ReadMessageAsync(timeoutSource.Token);
    }
}
