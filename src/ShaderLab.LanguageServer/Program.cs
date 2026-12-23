using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ShaderLab.LanguageServer.Protocol;

namespace ShaderLab.LanguageServer
{
    internal static class Program
    {
        private static async Task<int> Main(string[] args)
        {
            if (args.Length == 1 && args[0] == "--version")
            {
                Console.Out.WriteLine("shaderlab-ls " + LspServer.Version);
                return 0;
            }

            // LSP clients such as vscode-languageclient pass --stdio to select the transport; stdio is the only one.
            if (args.Length != 0 && !(args.Length == 1 && args[0] == "--stdio"))
            {
                Console.Error.WriteLine("Usage: ShaderLab.LanguageServer [--version | --stdio]");
                return 1;
            }

            try
            {
                using var input = new ProcessStandardInput(Console.OpenStandardInput());
                JsonRpcConnection connection = new JsonRpcConnection(input, Console.OpenStandardOutput(), Console.Error);
                LspServer server = new LspServer(connection, Console.Error);
                await connection.RunAsync(CancellationToken.None).ConfigureAwait(false);
                return server.ExitCode;
            }
            catch (Exception error) when (error is IOException || error is InvalidDataException)
            {
                // A malformed frame cannot be safely resynchronized; terminate without
                // leaking partial protocol messages or input contents onto stdout.
                Console.Error.WriteLine("JSON-RPC transport failed: invalid/truncated frame or stream I/O error.");
                return 1;
            }
        }
    }
}
