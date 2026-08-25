using System.Diagnostics;
using System.Text;
using System.Text.Json;
using ShaderLab.Protocol.JsonRpc;

namespace ShaderLab.Server.E2E;

internal sealed class ServerProcess : IAsyncDisposable
{
    private readonly Process _process;
    private readonly ContentLengthFrameReader _reader;
    private readonly Task<string> _stderrTask;
    private bool _inputClosed;

    private ServerProcess(Process process)
    {
        _process = process;
        _reader = new ContentLengthFrameReader(process.StandardOutput.BaseStream);
        _stderrTask = process.StandardError.ReadToEndAsync();
    }

    public static ServerProcess Start()
    {
        string? nativeExecutable = Environment.GetEnvironmentVariable("SHADERLAB_SERVER_EXECUTABLE");
        ProcessStartInfo startInfo;
        if (!string.IsNullOrWhiteSpace(nativeExecutable))
        {
            if (!File.Exists(nativeExecutable))
            {
                throw new FileNotFoundException(
                    "SHADERLAB_SERVER_EXECUTABLE does not exist.",
                    nativeExecutable);
            }

            startInfo = new ProcessStartInfo(nativeExecutable);
        }
        else
        {
            string serverAssembly = typeof(ShaderLabServerHost).Assembly.Location;
            startInfo = new ProcessStartInfo("dotnet");
            startInfo.ArgumentList.Add(serverAssembly);
        }

        startInfo.CreateNoWindow = true;
        startInfo.RedirectStandardError = true;
        startInfo.RedirectStandardInput = true;
        startInfo.RedirectStandardOutput = true;
        startInfo.UseShellExecute = false;
        startInfo.ArgumentList.Add("--phase0-test-mode");

        Process process = new() { StartInfo = startInfo };
        if (!process.Start())
        {
            process.Dispose();
            throw new InvalidOperationException("Failed to start the v2 server process.");
        }

        return new ServerProcess(process);
    }

    public async Task SendJsonAsync(string json, CancellationToken cancellationToken = default)
    {
        await ContentLengthFrameWriter.WriteAsync(
            _process.StandardInput.BaseStream,
            Encoding.UTF8.GetBytes(json),
            cancellationToken);
    }

    public async Task SendFragmentedJsonAsync(
        string json,
        int fragmentSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(fragmentSize);
        byte[] frame = CreateFrame(json);
        for (int offset = 0; offset < frame.Length; offset += fragmentSize)
        {
            int length = Math.Min(fragmentSize, frame.Length - offset);
            await _process.StandardInput.BaseStream.WriteAsync(
                frame.AsMemory(offset, length),
                cancellationToken);
            await _process.StandardInput.BaseStream.FlushAsync(cancellationToken);
        }
    }

    public async Task SendCoalescedJsonAsync(
        IReadOnlyList<string> messages,
        CancellationToken cancellationToken = default)
    {
        byte[] frames = messages.SelectMany(CreateFrame).ToArray();
        await _process.StandardInput.BaseStream.WriteAsync(frames, cancellationToken);
        await _process.StandardInput.BaseStream.FlushAsync(cancellationToken);
    }

    public async Task WriteRawAsync(string text, CancellationToken cancellationToken = default)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(text);
        await _process.StandardInput.BaseStream.WriteAsync(bytes, cancellationToken);
        await _process.StandardInput.BaseStream.FlushAsync(cancellationToken);
    }

    public async Task<JsonElement> ReadMessageAsync(CancellationToken cancellationToken = default)
    {
        byte[]? payload = await _reader.ReadAsync(cancellationToken);
        if (payload is null)
        {
            throw new EndOfStreamException("The server closed stdout before sending a response.");
        }

        using JsonDocument document = JsonDocument.Parse(payload);
        return document.RootElement.Clone();
    }

    public void CloseInput()
    {
        if (_inputClosed)
        {
            return;
        }

        _process.StandardInput.Close();
        _inputClosed = true;
    }

    public async Task<int> WaitForExitAsync(TimeSpan timeout)
    {
        using CancellationTokenSource timeoutSource = new(timeout);
        await _process.WaitForExitAsync(timeoutSource.Token);
        return _process.ExitCode;
    }

    public async Task<byte[]> ReadRemainingStdoutAsync(CancellationToken cancellationToken = default)
    {
        using MemoryStream bytes = new();
        await _process.StandardOutput.BaseStream.CopyToAsync(bytes, cancellationToken);
        return bytes.ToArray();
    }

    public Task<string> ReadStderrAsync()
    {
        return _stderrTask;
    }

    public async ValueTask DisposeAsync()
    {
        CloseInput();
        if (!_process.HasExited)
        {
            try
            {
                using CancellationTokenSource timeoutSource = new(TimeSpan.FromSeconds(2));
                await _process.WaitForExitAsync(timeoutSource.Token);
            }
            catch (OperationCanceledException)
            {
                _process.Kill(entireProcessTree: true);
                await _process.WaitForExitAsync();
            }
        }

        _process.Dispose();
    }

    private static byte[] CreateFrame(string json)
    {
        byte[] payload = Encoding.UTF8.GetBytes(json);
        byte[] header = Encoding.ASCII.GetBytes($"Content-Length: {payload.Length}\r\n\r\n");
        return header.Concat(payload).ToArray();
    }
}
