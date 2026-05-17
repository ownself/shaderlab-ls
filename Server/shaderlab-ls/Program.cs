using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using OmniSharp.Extensions.LanguageServer.Server;
using Serilog;
using ShaderlabLS.Analysis;
using ShaderlabLS.Handlers;
using ShaderlabLS.Management;
using ShaderlabLS.Services;
using ILogger = Serilog.ILogger;

namespace ShaderlabLS;

/// <summary>
/// Entry point for shaderlab-ls LSP server.
/// Starts a stdio-based Language Server for Unity ShaderLab files.
/// </summary>
internal class Program
{
    static async Task Main(string[] args)
    {
        // Optional: attach debugger on startup
        if (args.Any(a => a.Equals("launchDebugger", StringComparison.OrdinalIgnoreCase)))
        {
            System.Diagnostics.Debugger.Launch();
        }

        // Initialize structured logging
        Prepare();

        // Start LSP server over stdio
        var server = await LanguageServer.From(Configure);

        // SRCH.4.3: Startup self-check — probe rg availability and log the result
        var searchService = server.Services.GetRequiredService<SearchService>();
        await searchService.CheckAvailabilityAsync();

        // Block until server exits
        await server.WaitForExit;
    }

    /// <summary>
    /// Initialize Serilog logging to rolling file.
    /// Log path: {working directory}/.log/shaderlab-ls-{date}.log
    /// </summary>
    private static void Prepare()
    {
        Log.Logger = new LoggerConfiguration()
            .Enrich.FromLogContext()
            .WriteTo.File(
                path: ".log/shaderlab-ls-.log",
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 7,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] {Message:lj}{NewLine}{Exception}")
            .MinimumLevel.Verbose()
            .CreateLogger();
    }

    /// <summary>
    /// Configure the LSP server: transport, logging, handlers, and DI services.
    /// </summary>
    private static void Configure(LanguageServerOptions options)
    {
        options
            .WithInput(Console.OpenStandardInput())
            .WithOutput(Console.OpenStandardOutput())
            .ConfigureLogging(builder => builder
                .AddSerilog(Log.Logger)
                .AddLanguageProtocolLogging()
                .SetMinimumLevel(LogLevel.Debug))
            .WithHandler<TextDocumentSyncHandler>()
            .WithHandler<CompletionHandler>()
            .WithHandler<HoverHandler>()
            .WithHandler<SignatureHelpHandler>()
            .WithHandler<DocumentSymbolHandler>()
            .WithHandler<WorkspaceSymbolHandler>()
            .WithHandler<DefinitionHandler>()
            .WithHandler<ReferenceHandler>()
            .WithHandler<RenameHandler>()
            .WithHandler<FormattingHandler>()
            .WithServices(ConfigureServices);
    }

    /// <summary>
    /// Register DI services: configuration section, document selector, workspace.
    /// </summary>
    private static void ConfigureServices(IServiceCollection services)
    {
        // LSP configuration section name (matches client settings key)
        services.AddSingleton(new ConfigurationItem { Section = "shaderlab" });

        // Document selector: only handle ShaderLab-related file types
        services.AddSingleton(new DocumentSelector(
            new DocumentFilter { Pattern = "**/*.shader" },
            new DocumentFilter { Pattern = "**/*.cginc" },
            new DocumentFilter { Pattern = "**/*.hlsl" },
            new DocumentFilter { Pattern = "**/*.compute" },
            new DocumentFilter { Pattern = "**/*.cg" }
        ));

        // Built-in data layer (IDataProvider + DataService)
        services.AddSingleton<IDataProvider, StaticBuiltinData>();
        services.AddSingleton<DataService>();

        // Cross-file search engine (rg + built-in fallback)
        services.AddSingleton<SearchService>();
        services.AddSingleton<ISearchService>(sp => sp.GetRequiredService<SearchService>());

        // Thread-safe document buffer (used by Handlers and Workspace)
        services.AddSingleton<BufferService>();

        // In-memory symbol index (startup scan → O(1) lookup for Definition / WorkspaceSymbol / Completion)
        services.AddSingleton<SymbolIndexService>();
        services.AddSingleton<ISymbolIndexService>(sp => sp.GetRequiredService<SymbolIndexService>());

        // Semantic analyzer (two-pass: collects definitions, checks usage, publishes diagnostics)
        services.AddSingleton<SemanticAnalyzer>();

        // Workspace aggregates buffer management and project info
        services.AddSingleton<Workspace>();
    }
}