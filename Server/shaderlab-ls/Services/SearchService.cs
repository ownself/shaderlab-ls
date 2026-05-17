using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace ShaderlabLS.Services;

/// <summary>
/// Cross-file text search engine for ShaderLab workspace navigation.
///
/// Two-tier architecture:
///   1. External ripgrep (rg) — fast, the preferred backend when available.
///   2. Built-in fallback  — Directory.EnumerateFiles + per-line Regex,
///      used when rg is not installed or fails.
///
/// File extension filtering is baked in: only *.shader, *.cginc, *.hlsl,
/// *.compute, and *.cg files are searched. Common non-code directories
/// (node_modules, .git, Library, obj, bin, Temp, Build) are excluded.
///
/// Registered as a singleton; consumed via ISearchService.
/// </summary>
public sealed class SearchService : ISearchService
{
    // ─── File extension filter ──────────────────────────────────────────

    /// <summary>
    /// File extensions searched by this service.
    /// </summary>
    public static readonly string[] ShaderLabExtensions =
    [
        ".shader",
        ".cginc",
        ".hlsl",
        ".compute",
        ".cg"
    ];

    /// <summary>
    /// Directory names excluded from recursive file traversal
    /// (applies to the built-in fallback engine; rg uses --glob which naturally
    /// excludes hidden dirs unless explicitly included).
    /// </summary>
    public static readonly HashSet<string> ExcludedDirectoryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", "node_modules", "Library", "obj", "bin", "Temp", "Build", ".vs"
    };

    // ─── rg output regex ────────────────────────────────────────────────

    /// <summary>
    /// Matches the rg --no-heading output format: {path}:{line}:{column}:{matchText}
    /// The pattern looks for ":<digits>:<digits>:" which uniquely identifies
    /// the line:column delimiter regardless of colons in the file path or match text.
    /// Group 1: line number (1-based).  Group 2: column number (1-based).  Group 3: match text.
    /// </summary>
    private static readonly Regex RgOutputLineRegex = new(
        @":(\d+):(\d+):(.*)",
        RegexOptions.Compiled);

    // ─── Timeout ────────────────────────────────────────────────────────

    /// <summary>
    /// Maximum duration for a single rg invocation before forcing cancellation.
    /// </summary>
    private static readonly TimeSpan SearchTimeout = TimeSpan.FromSeconds(30);

    // ─── Fields ─────────────────────────────────────────────────────────

    private readonly ILogger<SearchService> _logger;
    private string? _rgPath;
    private string? _customRgPath; // set via SetRgPathOverride (from ServerOptions.Search.RgPath)
    private bool _rgChecked;
    private bool _rgAvailable;

    // ─── Constructor ────────────────────────────────────────────────────

    public SearchService(ILogger<SearchService> logger)
    {
        _logger = logger;
    }

    // ─── ISearchService ─────────────────────────────────────────────────

    /// <inheritdoc />
    public async Task<List<SearchMatch>> SearchAsync(
        string pattern,
        string rootPath,
        bool useRegex = false,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(pattern))
            return [];

        if (string.IsNullOrWhiteSpace(rootPath) || !Directory.Exists(rootPath))
        {
            _logger.LogWarning("SearchAsync: rootPath '{RootPath}' does not exist or is empty", rootPath);
            return [];
        }

        // Only try rg for literal searches; regex searches go through
        // SearchWithRetry which handles the regex→literal fallback.
        var results = await TryRgSearchAsync(pattern, rootPath, useRegex, ct);

        if (results != null)
        {
            _logger.LogDebug(
                "rg search completed: pattern='{Pattern}', matches={Count}",
                pattern, results.Count);
            return results;
        }

        // rg unavailable or failed — fall back to built-in engine
        _logger.LogDebug(
            "rg unavailable or failed for pattern='{Pattern}'; falling back to built-in search",
            pattern);

        return await RunBuiltinSearchAsync(pattern, rootPath, useRegex, ct);
    }

    // ─── SRCH.2: ripgrep integration ────────────────────────────────────

    /// <summary>
    /// Try to search using ripgrep. Returns null if rg is unavailable.
    /// When useRegex=true, implements retry logic: first attempt with regex,
    /// if that fails → retry with --fixed-strings (literal).
    /// </summary>
    private async Task<List<SearchMatch>?> TryRgSearchAsync(
        string pattern,
        string rootPath,
        bool useRegex,
        CancellationToken ct,
        int retryCount = 0)
    {
        var rgPath = await ResolveRgAsync();
        if (rgPath == null)
            return null;

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linkedCts.CancelAfter(SearchTimeout);

        try
        {
            var args = BuildRgArguments(pattern, useRegex);
            var results = await RunRgProcessAsync(rgPath, args, rootPath, linkedCts.Token);

            // rg exit code 0 = matches found, 1 = no matches, 2 = error
            if (results != null)
                return results;

            // rg returned null → process error
            // If this was a regex search, retry as literal
            if (useRegex && retryCount < 2)
            {
                _logger.LogDebug(
                    "rg regex search failed for '{Pattern}', retrying as literal (attempt {Retry})",
                    pattern, retryCount + 1);
                return await TryRgSearchAsync(pattern, rootPath, useRegex: false, ct, retryCount + 1);
            }

            // Literal search failed → return null so caller can fall back to built-in
            return null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Our own timeout fired
            _logger.LogWarning(
                "rg search timed out ({Timeout}s) for pattern='{Pattern}'",
                SearchTimeout.TotalSeconds, pattern);

            if (useRegex && retryCount < 2)
                return await TryRgSearchAsync(pattern, rootPath, useRegex: false, ct, retryCount + 1);

            return null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "rg search failed for pattern='{Pattern}'", pattern);

            if (useRegex && retryCount < 2)
                return await TryRgSearchAsync(pattern, rootPath, useRegex: false, ct, retryCount + 1);

            return null;
        }
    }

    /// <summary>
    /// Lazy one-shot detection of the ripgrep executable.
    /// Priority: ServerOptions.Search.RgPath (via SetRgPathOverride) →
    ///           RG_PATH env var → PATH lookup.
    /// </summary>
    private async Task<string?> ResolveRgAsync()
    {
        if (_rgChecked)
            return _rgAvailable ? _rgPath : null;

        _rgChecked = true;

        // 0. Custom path from ServerOptions.Search.RgPath
        if (!string.IsNullOrEmpty(_customRgPath))
        {
            if (File.Exists(_customRgPath))
            {
                _rgPath = _customRgPath;
                _rgAvailable = true;
                _logger.LogInformation("SearchService: using rg at '{RgPath}' (from config)", _rgPath);
                return _rgPath;
            }
            _logger.LogWarning("ServerOptions.Search.RgPath set to '{RgPath}' but file not found; falling back", _customRgPath);
        }
        // 1. RG_PATH environment variable
        var envPath = Environment.GetEnvironmentVariable("RG_PATH");
        {
            if (File.Exists(envPath))
            {
                _rgPath = envPath;
                _rgAvailable = true;
                _logger.LogInformation("SearchService: using rg at '{RgPath}' (from RG_PATH env)", _rgPath);
                return _rgPath;
            }
            _logger.LogWarning("RG_PATH set to '{RgPath}' but file not found", envPath);
        }

        // 2. Try "rg" on PATH
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "rg",
                Arguments = "--version",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var proc = Process.Start(psi);
            if (proc != null)
            {
                await proc.WaitForExitAsync();
                if (proc.ExitCode == 0)
                {
                    _rgPath = "rg";
                    _rgAvailable = true;
                    _logger.LogInformation("SearchService: using rg from PATH");
                    return _rgPath;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "rg not found on PATH");
        }

        _logger.LogInformation("SearchService: rg not found; workspace search will use built-in fallback (SRCH.3)");
        _rgAvailable = false;
        return null;
    }

    /// <summary>
    /// Build rg command-line arguments.
    /// </summary>
    private static string BuildRgArguments(string pattern, bool useRegex)
    {
        // Build argument list manually to avoid shell-escaping issues.
        // rg [options] pattern [path]
        var sb = new StringBuilder();

        sb.Append("--no-heading --line-number --column --no-config ");
        sb.Append("--glob *.shader --glob *.cginc --glob *.hlsl ");
        sb.Append("--glob *.compute --glob *.cg ");

        if (!useRegex)
            sb.Append("--fixed-strings ");

        // Append the pattern (quoted to handle spaces / special chars)
        AppendQuotedArg(sb, pattern);

        return sb.ToString();
    }

    /// <summary>
    /// Launch rg as a child process, capture stdout, and parse output lines into SearchMatch records.
    /// Returns null on any error (including rg exit code 2).
    /// Returns empty list when rg exits with code 1 (no matches).
    /// </summary>
    private async Task<List<SearchMatch>?> RunRgProcessAsync(
        string rgPath,
        string args,
        string rootPath,
        CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = rgPath,
            Arguments = args,
            WorkingDirectory = rootPath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        using var proc = new Process { StartInfo = psi };

        // Capture stderr for diagnostics
        var stderrBuilder = new StringBuilder();
        proc.ErrorDataReceived += (_, e) =>
        {
            if (e.Data != null)
                stderrBuilder.AppendLine(e.Data);
        };

        try
        {
            proc.Start();
            proc.BeginErrorReadLine();

            // Read all stdout lines asynchronously
            var stdout = await proc.StandardOutput.ReadToEndAsync(ct);

            await proc.WaitForExitAsync(ct);

            // Exit code 2 = fatal error
            if (proc.ExitCode == 2)
            {
                _logger.LogWarning(
                    "rg exited with code 2: {Stderr}",
                    stderrBuilder.ToString().TrimEnd());
                return null;
            }

            // Exit code 1 = no matches found (this is normal)
            if (proc.ExitCode == 1 || string.IsNullOrWhiteSpace(stdout))
                return [];

            // Parse output lines
            return ParseRgOutput(stdout, rootPath);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "rg process failed: {Message}", ex.Message);
            return null;
        }
    }

    /// <summary>
    /// Parse rg --no-heading output into SearchMatch records.
    /// Output format: {filePath}:{line}:{column}:{matchText}
    /// Uses RgOutputLineRegex which finds the unique ":<digits>:<digits>:" delimiter
    /// that separates line:column from the surrounding text.
    /// </summary>
    private List<SearchMatch> ParseRgOutput(string stdout, string rootPath)
    {
        var results = new List<SearchMatch>();

        using var reader = new StringReader(stdout);
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;

            var match = RgOutputLineRegex.Match(line);
            if (!match.Success)
            {
                _logger.LogDebug("rg output line could not be parsed: '{Line}'", line);
                continue;
            }

            // Group 1: line number (1-based)
            // Group 2: column number (1-based)
            // Group 3: match text (everything after the second colon)
            if (!int.TryParse(match.Groups[1].Value, out int lineNum) ||
                !int.TryParse(match.Groups[2].Value, out int colNum))
            {
                _logger.LogDebug("rg output line had non-numeric line/column: '{Line}'", line);
                continue;
            }

            // Everything before the regex match is the file path
            var filePath = line[..match.Index];

            // Normalize to absolute path if relative
            if (!Path.IsPathRooted(filePath))
                filePath = Path.GetFullPath(filePath, rootPath);

            var matchText = match.Groups[3].Value;

            results.Add(new SearchMatch(
                FilePath: filePath,
                Line: lineNum - 1,     // convert to 0-based
                Column: colNum - 1,     // convert to 0-based
                LineText: matchText,
                MatchLength: matchText.Length
            ));
        }

        return results;
    }

    // ─── SRCH.3: Built-in fallback search engine ───────────────────────

    /// <summary>
    /// Enumerate ShaderLab files recursively, filtering by extension and
    /// skipping excluded directories. Runs on a background thread.
    /// </summary>
    private static string[] EnumerateShaderLabFiles(string rootPath)
    {
        var files = new List<string>();
        var dirsToProcess = new Queue<string>();
        dirsToProcess.Enqueue(rootPath);

        while (dirsToProcess.Count > 0)
        {
            var currentDir = dirsToProcess.Dequeue();

            // Enqueue subdirectories (skip excluded ones)
            try
            {
                foreach (var subDir in Directory.EnumerateDirectories(currentDir))
                {
                    var dirName = Path.GetFileName(subDir);
                    if (!ExcludedDirectoryNames.Contains(dirName))
                        dirsToProcess.Enqueue(subDir);
                }
            }
            catch (UnauthorizedAccessException) { /* skip inaccessible dirs */ }
            catch (DirectoryNotFoundException) { }

            // Collect matching files
            try
            {
                foreach (var file in Directory.EnumerateFiles(currentDir))
                {
                    if (IsShaderLabFile(file))
                        files.Add(file);
                }
            }
            catch (UnauthorizedAccessException) { }
            catch (DirectoryNotFoundException) { }
        }

        return files.ToArray();
    }

    /// <summary>
    /// Built-in fallback search: enumerate all ShaderLab files under rootPath
    /// and apply per-line regex matching. Runs on a background thread via Task.Run.
    /// </summary>
    private async Task<List<SearchMatch>> RunBuiltinSearchAsync(
        string pattern,
        string rootPath,
        bool useRegex,
        CancellationToken ct)
    {
        return await Task.Run(() =>
        {
            var results = new List<SearchMatch>();

            // Prepare the search regex (or null for fixed-string mode)
            Regex? searchRegex = null;
            if (useRegex)
            {
                try
                {
                    searchRegex = new Regex(pattern,
                        RegexOptions.Compiled | RegexOptions.CultureInvariant,
                        TimeSpan.FromSeconds(5)); // per-line timeout
                }
                catch (ArgumentException ex)
                {
                    _logger.LogWarning(ex, "Invalid regex pattern '{Pattern}'; falling back to literal search", pattern);
                    // Fall through — searchRegex stays null, we'll use literal matching
                }
            }

            // Otherwise, use OrdinalIgnoreCase Contains for fixed-string
            var comparison = StringComparison.Ordinal;

            var files = EnumerateShaderLabFiles(rootPath);

            _logger.LogDebug(
                "Built-in search: scanning {FileCount} files for pattern='{Pattern}'",
                files.Length, pattern);

            int processedCount = 0;
            foreach (var filePath in files)
            {
                ct.ThrowIfCancellationRequested();

                // Periodic yield to avoid blocking the thread pool for too long
                processedCount++;
                if (processedCount % 100 == 0)
                {
                    _logger.LogDebug("Built-in search progress: {Processed}/{Total} files",
                        processedCount, files.Length);
                }

                string[] lines;
                try
                {
                    lines = File.ReadAllLines(filePath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _logger.LogDebug(ex, "Skipping file (I/O error): '{FilePath}'", filePath);
                    continue;
                }

                for (int lineIdx = 0; lineIdx < lines.Length; lineIdx++)
                {
                    var line = lines[lineIdx];

                    if (searchRegex != null)
                    {
                        // Regex mode
                        Match m;
                        try
                        {
                            m = searchRegex.Match(line);
                        }
                        catch (RegexMatchTimeoutException)
                        {
                            // Line too complex for regex — skip this line
                            _logger.LogDebug(
                                "Regex timeout on line {LineNum} in '{FilePath}'",
                                lineIdx + 1, filePath);
                            continue;
                        }

                        if (!m.Success)
                            continue;

                        results.Add(new SearchMatch(
                            FilePath: filePath,
                            Line: lineIdx,
                            Column: m.Index,
                            LineText: line,
                            MatchLength: m.Length
                        ));
                    }
                    else
                    {
                        // Fixed-string mode (literal)
                        int col = line.IndexOf(pattern, comparison);
                        if (col < 0)
                            continue;

                        results.Add(new SearchMatch(
                            FilePath: filePath,
                            Line: lineIdx,
                            Column: col,
                            LineText: line,
                            MatchLength: pattern.Length
                        ));
                    }
                }
            }

            _logger.LogInformation(
                "Built-in search completed: pattern='{Pattern}', {MatchCount} matches in {FileCount} files",
                pattern, results.Count, files.Length);

            return results;
        }, ct);
    }

    // ─── SRCH.4: Configuration & diagnostics ───────────────────────────

    /// <summary>
    /// Override the rg path from ServerOptions.Search.RgPath.
    /// Called after the LSP client sends workspace configuration.
    /// Resets the cached availability check so the new path takes effect
    /// on the next SearchAsync call.
    /// </summary>
    public void SetRgPathOverride(string? path)
    {
        if (!string.IsNullOrEmpty(path) && !File.Exists(path))
        {
            _logger.LogWarning("SetRgPathOverride: path '{RgPath}' does not exist", path);
        }
        _customRgPath = path;
        _rgChecked = false; // force re-check on next search
        _rgAvailable = false;
    }

    /// <summary>
    /// Probe rg availability and log the result.
    /// Called once at startup (SRCH.4.3) so the LSP log shows which
    /// search backend is active before any search request is made.
    /// </summary>
    public async Task CheckAvailabilityAsync()
    {
        var rgPath = await ResolveRgAsync();
        if (rgPath != null)
        {
            _logger.LogInformation(
                "SearchService initialized: rg available at '{RgPath}'", rgPath);
        }
        else
        {
            _logger.LogInformation(
                "SearchService initialized: rg not found, using built-in fallback");
        }
    }

    // ─── Static helpers ─────────────────────────────────────────────────

    /// <summary>
    /// Append a quoted argument to a StringBuilder for use in a process command line.
    /// Wraps the value in double-quotes and escapes any embedded double-quotes.
    /// </summary>
    private static void AppendQuotedArg(StringBuilder sb, string value)
    {
        sb.Append('"');
        // Escape embedded double-quotes: " → \" (Windows) or \" (Unix)
        // For Cross-platform safety, use \"
        foreach (var c in value)
        {
            if (c == '"')
                sb.Append("\\\"");
            else if (c == '\\')
                sb.Append("\\\\");
            else
                sb.Append(c);
        }
        sb.Append('"');
    }

    /// <summary>
    /// Check whether a file has a ShaderLab-related extension.
    /// </summary>
    public static bool IsShaderLabFile(string filePath)
    {
        var ext = Path.GetExtension(filePath);
        foreach (var allowed in ShaderLabExtensions)
        {
            if (string.Equals(ext, allowed, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Check whether a directory should be skipped during traversal.
    /// </summary>
    public static bool ShouldExcludeDirectory(string dirName)
    {
        return ExcludedDirectoryNames.Contains(dirName);
    }
}