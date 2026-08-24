namespace ShaderLab.Server;

internal static class Program
{
    public static int Main()
    {
        // The stdio protocol host is introduced by the next Phase 0 slice.
        // Until then the process must not emit non-LSP data to stdout.
        return 0;
    }
}
