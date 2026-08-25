namespace ShaderLab.Server;

internal static class Program
{
    public static Task<int> Main(string[] args)
    {
        // Test-only routes are never exposed unless the harness opts in explicitly.
        bool enablePhase0TestRoutes = args.Contains(
            "--phase0-test-mode",
            StringComparer.Ordinal);

        return ShaderLabServerHost.RunAsync(
            Console.OpenStandardInput(),
            Console.OpenStandardOutput(),
            enablePhase0TestRoutes,
            message => Console.Error.WriteLine(message));
    }
}
