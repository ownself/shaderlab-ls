using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ShaderLab.LanguageServer.Protocol;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class IdleIndexDispatchTests
    {
        [Fact]
        public async Task IdleSlotWakesReplacesRecoversFromFailureAndRetiresOnStop()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var input = new OrderedDispatchProtocolTests.Wire(); using var output = new OrderedDispatchProtocolTests.Wire();
            var log = new StringWriter(); var connection = new JsonRpcConnection(input, output, log);
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var replaced = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var retired = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int oldRetired = 0, newRetired = 0, oldSteps = 0;
            connection.Register("hold", async (_, token) =>
            {
                connection.SetIdleWork(_ => { oldSteps++; return true; }, () => oldRetired++);
                entered.SetResult(); await Task.Delay(Timeout.Infinite, token); return default;
            });
            connection.Register("replace", (_, _) =>
            {
                connection.SetIdleWork(token => { replaced.SetResult(); return false; }, () => { newRetired++; retired.SetResult(); });
                return Task.FromResult(default(System.Text.Json.JsonElement));
            });
            connection.Register("fail", (_, _) =>
            {
                connection.SetIdleWork(_ => throw new IOException("test optional failure"), () => failed.SetResult());
                return Task.FromResult(default(System.Text.Json.JsonElement));
            });
            connection.Register("stop", (_, _) => { connection.StopRequested = true; return Task.FromResult(default(System.Text.Json.JsonElement)); });
            async Task Send(string method) => await MessageFraming.WriteAsync(input,
                Encoding.UTF8.GetBytes("{\"jsonrpc\":\"2.0\",\"method\":\"" + method + "\",\"params\":{}}"), timeout.Token);
            // Seed the slot before starting; the held wire frame below replaces it before any continuation.
            Task run = connection.RunAsync(timeout.Token);
            try
            {
                await MessageFraming.WriteAsync(input, Encoding.UTF8.GetBytes("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"hold\",\"params\":{}}"), timeout.Token);
                await entered.Task.WaitAsync(timeout.Token);
                await Send("replace");
                // In-order ingestion of cancel proves replace was admitted before hold exits.
                await MessageFraming.WriteAsync(input, Encoding.UTF8.GetBytes("{\"jsonrpc\":\"2.0\",\"method\":\"$/cancelRequest\",\"params\":{\"id\":1}}"), timeout.Token);
                await replaced.Task.WaitAsync(timeout.Token);
                await retired.Task.WaitAsync(timeout.Token);
                Assert.Equal(1, oldRetired); Assert.Equal(1, newRetired);
                Assert.Equal(0, oldSteps); // admitted replacement takes priority over the old idle slot.
                int stoppedAt = oldSteps;
                await Send("fail"); await failed.Task.WaitAsync(timeout.Token);
                Assert.Equal(stoppedAt, oldSteps);
                await Send("stop"); await run.WaitAsync(timeout.Token);
                Assert.Contains("test optional failure", log.ToString());
            }
            finally { timeout.Cancel(); input.Complete(); try { await run; } catch (OperationCanceledException) { } }
        }
        [Fact]
        public async Task SessionCancellationCancelsActiveStepAndRetiresSlot()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var session = new CancellationTokenSource();
            using var input = new OrderedDispatchProtocolTests.Wire(); using var output = new OrderedDispatchProtocolTests.Wire();
            var connection = new JsonRpcConnection(input, output, TextWriter.Null);
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); int retired = 0;
            connection.SetIdleWork(token => { entered.SetResult(); token.WaitHandle.WaitOne(); token.ThrowIfCancellationRequested(); return false; }, () => retired++);
            Task run = connection.RunAsync(session.Token);
            await entered.Task.WaitAsync(timeout.Token); session.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await run.WaitAsync(timeout.Token));
            Assert.Equal(1, retired);
        }
    }
}
