using ShaderlabLS.Models;

namespace ShaderlabLS.Services;

/// <summary>
/// Central data access coordinator for the LSP server.
/// Wraps IDataProvider (currently StaticBuiltinData) and exposes
/// unified lookups. In Phase 2, dynamic data sources can be added here.
/// Registered as a singleton in DI.
/// </summary>
public sealed class DataService
{
    private readonly IDataProvider _dataProvider;

    public DataService(IDataProvider dataProvider)
    {
        _dataProvider = dataProvider;
    }

    // ─── Direct lookups (O(1) dictionary access) ────────────────────────

    /// <summary>Look up a function by name (case-insensitive).</summary>
    public FunctionInfo? LookupFunction(string name)
    {
        _dataProvider.GetFunctions().TryGetValue(name, out var result);
        return result;
    }

    /// <summary>Look up a variable by name (case-insensitive).</summary>
    public VariableInfo? LookupVariable(string name)
    {
        _dataProvider.GetVariables().TryGetValue(name, out var result);
        return result;
    }

    /// <summary>Look up a macro by name (case-insensitive).</summary>
    public MacroInfo? LookupMacro(string name)
    {
        _dataProvider.GetMacros().TryGetValue(name, out var result);
        return result;
    }

    /// <summary>Look up a data type by name (case-insensitive).</summary>
    public DataTypeInfo? LookupDataType(string name)
    {
        _dataProvider.GetDataTypes().TryGetValue(name, out var result);
        return result;
    }

    /// <summary>Look up a keyword by name (case-insensitive).</summary>
    public KeywordInfo? LookupKeyword(string name)
    {
        _dataProvider.GetKeywords().TryGetValue(name, out var result);
        return result;
    }

    /// <summary>Look up a pragma directive by name (case-insensitive).</summary>
    public PragmaInfo? LookupPragma(string name)
    {
        _dataProvider.GetPragmas().TryGetValue(name, out var result);
        return result;
    }

    /// <summary>Get all ShaderLab property types (e.g., 2D, Color, Range).</summary>
    public IReadOnlyList<PropertyTypeInfo> GetPropertyTypes() =>
        _dataProvider.GetPropertyTypes();

    /// <summary>Get all functions from all categories.</summary>
    public IEnumerable<FunctionInfo> GetAllFunctions() =>
        _dataProvider.GetFunctions().Values;

    /// <summary>Get all variables.</summary>
    public IEnumerable<VariableInfo> GetAllVariables() =>
        _dataProvider.GetVariables().Values;

    /// <summary>Get all macros.</summary>
    public IEnumerable<MacroInfo> GetAllMacros() =>
        _dataProvider.GetMacros().Values;

    /// <summary>Get all keywords (HLSL + ShaderLab).</summary>
    public IEnumerable<KeywordInfo> GetAllKeywords() =>
        _dataProvider.GetKeywords().Values;

    /// <summary>Get all data types.</summary>
    public IEnumerable<DataTypeInfo> GetAllDataTypes() =>
        _dataProvider.GetDataTypes().Values;

    /// <summary>Get all pragma directives.</summary>
    public IEnumerable<PragmaInfo> GetAllPragmas() =>
        _dataProvider.GetPragmas().Values;

    // ─── Bulk access for completion ─────────────────────────────────────

    /// <summary>
    /// Collect all completion candidates filtered by ServerOptions toggles.
    /// Categories: HLSL basic, Unity built-in, URP.
    /// </summary>
    public IEnumerable<CompletionCandidate> GetAllCompletions(ServerOptions options)
    {
        var candidates = new List<CompletionCandidate>();

        // Data types (always included when Basic is on)
        if (options.Completion.Basic)
        {
            foreach (var dt in _dataProvider.GetDataTypes().Values)
            {
                candidates.Add(new CompletionCandidate
                {
                    Label = dt.Name,
                    Kind = 22, // Struct
                    Detail = $"(HLSL) {dt.Name}",
                    Documentation = dt.Description
                });
            }

            // HLSL keywords
            foreach (var kw in _dataProvider.GetKeywords().Values)
            {
                if (kw.Category != "ShaderLab")
                {
                    candidates.Add(new CompletionCandidate
                    {
                        Label = kw.Name,
                        Kind = 14, // Keyword
                        Detail = $"(HLSL) {kw.KeywordType}",
                        Documentation = kw.Description
                    });
                }
            }
        }

        // HLSL functions (always included when Basic is on, but separate from Unity)
        if (options.Completion.Basic)
        {
            foreach (var fn in _dataProvider.GetFunctions().Values.Where(f => f.Category == "HLSL"))
            {
                candidates.Add(FunctionToCandidate(fn));
            }
        }

        // Unity built-in (functions + variables + macros + ShaderLab keywords)
        if (options.Completion.Unity)
        {
            foreach (var fn in _dataProvider.GetFunctions().Values.Where(f => f.Category == "Unity"))
                candidates.Add(FunctionToCandidate(fn));

            foreach (var v in _dataProvider.GetVariables().Values)
                candidates.Add(VariableToCandidate(v));

            foreach (var m in _dataProvider.GetMacros().Values)
                candidates.Add(MacroToCandidate(m));

            foreach (var kw in _dataProvider.GetKeywords().Values.Where(k => k.Category == "ShaderLab"))
            {
                candidates.Add(new CompletionCandidate
                {
                    Label = kw.Name,
                    Kind = 14, // Keyword
                    Detail = "(ShaderLab)",
                    Documentation = kw.Description
                });
            }

            foreach (var pt in _dataProvider.GetPropertyTypes())
                candidates.Add(PropertyTypeToCandidate(pt));
        }

        // URP built-in
        if (options.Completion.Urp)
        {
            foreach (var fn in _dataProvider.GetFunctions().Values.Where(f => f.Category == "URP"))
                candidates.Add(FunctionToCandidate(fn));
        }

        return candidates;
    }

    // ─── Conversion helpers ─────────────────────────────────────────────

    private static CompletionCandidate FunctionToCandidate(FunctionInfo fn)
    {
        var detail = fn.Signatures.Length > 0 ? fn.Signatures[0] : fn.Name;
        var doc = fn.Description;
        if (fn.Signatures.Length > 1)
        {
            var overloads = string.Join("\n", fn.Signatures.Select(s => $"`{s}`"));
            doc += $"\n\n**重载**:\n{overloads}";
        }

        return new CompletionCandidate
        {
            Label = fn.Name,
            Kind = 3, // Function
            Detail = $"({fn.Category}) {detail}",
            Documentation = doc
        };
    }

    private static CompletionCandidate VariableToCandidate(VariableInfo v)
    {
        return new CompletionCandidate
        {
            Label = v.Name,
            Kind = 6, // Variable
            Detail = $"({v.Category}) {v.Type}",
            Documentation = v.Description
        };
    }

    private static CompletionCandidate MacroToCandidate(MacroInfo m)
    {
        var doc = m.Description;
        if (!string.IsNullOrEmpty(m.Synopsis))
            doc += $"\n\n**用法**: `{m.Synopsis}`";

        return new CompletionCandidate
        {
            Label = m.Name,
            Kind = 21, // Constant
            Detail = $"(Macro) {m.Category}",
            Documentation = doc
        };
    }

    private static CompletionCandidate PropertyTypeToCandidate(PropertyTypeInfo pt)
    {
        return new CompletionCandidate
        {
            Label = pt.Name,
            Kind = 7, // Property
            Detail = "(Property Type)",
            Documentation = pt.Description
        };
    }
}