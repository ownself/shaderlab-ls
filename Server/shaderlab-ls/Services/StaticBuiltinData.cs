using System.Collections.Frozen;
using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using ShaderlabLS.Models;

namespace ShaderlabLS.Services;

/// <summary>
/// Static built-in data provider that loads all shader intrinsic data
/// from EmbeddedResource JSON files at startup. Data is frozen (immutable)
/// for O(1) thread-safe lookups.
/// </summary>
public sealed class StaticBuiltinData : IDataProvider
{
    private const string ResourcePrefix = "ShaderlabLS.Data.";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip
    };

    private readonly IReadOnlyDictionary<string, FunctionInfo> _functions;
    private readonly IReadOnlyDictionary<string, VariableInfo> _variables;
    private readonly IReadOnlyDictionary<string, MacroInfo> _macros;
    private readonly IReadOnlyDictionary<string, DataTypeInfo> _dataTypes;
    private readonly IReadOnlyDictionary<string, KeywordInfo> _keywords;
    private readonly IReadOnlyDictionary<string, PragmaInfo> _pragmas;
    private readonly IReadOnlyList<PropertyTypeInfo> _propertyTypes;

    public StaticBuiltinData(ILogger<StaticBuiltinData> logger)
    {
        _functions = LoadFunctions(logger);
        _variables = LoadVariables(logger);
        _macros = LoadMacros(logger);
        _dataTypes = LoadDataTypes(logger);
        _keywords = LoadKeywords(logger);
        _pragmas = LoadPragmas(logger);
        _propertyTypes = LoadPropertyTypes(logger);
    }

    // ─── IDataProvider members ──────────────────────────────────────────

    public IReadOnlyDictionary<string, FunctionInfo> GetFunctions() => _functions;
    public IReadOnlyDictionary<string, VariableInfo> GetVariables() => _variables;
    public IReadOnlyDictionary<string, MacroInfo> GetMacros() => _macros;
    public IReadOnlyDictionary<string, DataTypeInfo> GetDataTypes() => _dataTypes;
    public IReadOnlyDictionary<string, KeywordInfo> GetKeywords() => _keywords;
    public IReadOnlyDictionary<string, PragmaInfo> GetPragmas() => _pragmas;
    public IReadOnlyList<PropertyTypeInfo> GetPropertyTypes() => _propertyTypes;

    // ─── Load helpers ───────────────────────────────────────────────────

    /// <summary>
    /// Load functions from hlsl_functions.json + unity_functions.json + urp_functions.json.
    /// Merged into a single dictionary; URP > Unity > HLSL priority on name collision.
    /// </summary>
    private static FrozenDictionary<string, FunctionInfo> LoadFunctions(ILogger logger)
    {
        var dict = new Dictionary<string, FunctionInfo>(StringComparer.OrdinalIgnoreCase);

        // Load HLSL functions (lowest priority)
        LoadArray<FunctionInfo>(logger, "hlsl_functions.json", items =>
        {
            foreach (var f in items)
                dict[f.Name] = f;
        });

        // Load Unity functions (overwrites HLSL on collision)
        LoadArray<FunctionInfo>(logger, "unity_functions.json", items =>
        {
            foreach (var f in items)
                dict[f.Name] = f;
        });

        // Load URP functions (highest priority)
        LoadArray<FunctionInfo>(logger, "urp_functions.json", items =>
        {
            foreach (var f in items)
                dict[f.Name] = f;
        });

        return dict.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }

    private static FrozenDictionary<string, VariableInfo> LoadVariables(ILogger logger)
    {
        var dict = new Dictionary<string, VariableInfo>(StringComparer.OrdinalIgnoreCase);
        LoadArray<VariableInfo>(logger, "unity_variables.json", items =>
        {
            foreach (var v in items)
                dict[v.Name] = v;
        });
        return dict.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }

    private static FrozenDictionary<string, MacroInfo> LoadMacros(ILogger logger)
    {
        var dict = new Dictionary<string, MacroInfo>(StringComparer.OrdinalIgnoreCase);
        LoadArray<MacroInfo>(logger, "unity_macros.json", items =>
        {
            foreach (var m in items)
                dict[m.Name] = m;
        });
        return dict.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }

    private static FrozenDictionary<string, DataTypeInfo> LoadDataTypes(ILogger logger)
    {
        var dict = new Dictionary<string, DataTypeInfo>(StringComparer.OrdinalIgnoreCase);

        // hlsl_datatypes.json uses wrapper: { "types": ["float4x4", ...] }
        var wrapper = LoadJson<DataTypeListWrapper>(logger, "hlsl_datatypes.json");
        if (wrapper?.Types is not null)
        {
            foreach (var typeName in wrapper.Types)
            {
                var info = new DataTypeInfo { Name = typeName, Category = "HLSL" };
                dict[typeName] = info;
            }
        }

        return dict.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }

    private static FrozenDictionary<string, KeywordInfo> LoadKeywords(ILogger logger)
    {
        var dict = new Dictionary<string, KeywordInfo>(StringComparer.OrdinalIgnoreCase);

        // hlsl_keywords.json uses wrapper: { "keywords": [...] }
        var wrapper = LoadJson<KeywordListWrapper>(logger, "hlsl_keywords.json");
        if (wrapper?.Keywords is not null)
        {
            foreach (var kw in wrapper.Keywords)
                dict[kw.Name] = kw;
        }

        // unity_keywords.json is a flat array
        LoadArray<KeywordInfo>(logger, "unity_keywords.json", items =>
        {
            foreach (var kw in items)
                dict[kw.Name] = kw;
        });

        return dict.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }

    private static FrozenDictionary<string, PragmaInfo> LoadPragmas(ILogger logger)
    {
        var dict = new Dictionary<string, PragmaInfo>(StringComparer.OrdinalIgnoreCase);
        LoadArray<PragmaInfo>(logger, "pragma_keywords.json", items =>
        {
            foreach (var p in items)
                dict[p.Name] = p;
        });
        return dict.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }

    private static IReadOnlyList<PropertyTypeInfo> LoadPropertyTypes(ILogger logger)
    {
        var list = new List<PropertyTypeInfo>();
        LoadArray<PropertyTypeInfo>(logger, "shaderlab_property_types.json", items =>
        {
            list.AddRange(items);
        });
        return list.AsReadOnly();
    }

    // ─── Core JSON loading ──────────────────────────────────────────────

    /// <summary>
    /// Load a JSON EmbeddedResource and deserialize as a flat array of T.
    /// </summary>
    private static void LoadArray<T>(ILogger logger, string fileName, Action<T[]> onLoaded)
    {
        try
        {
            var items = LoadJson<T[]>(logger, fileName);
            if (items is not null)
                onLoaded(items);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to load built-in data: {FileName}", fileName);
            throw;
        }
    }

    /// <summary>
    /// Load and deserialize a single EmbeddedResource JSON file.
    /// Throws if the resource is missing or malformed — built-in data is mandatory.
    /// </summary>
    private static T? LoadJson<T>(ILogger logger, string fileName)
    {
        var resourceName = ResourcePrefix + fileName;
        var assembly = Assembly.GetExecutingAssembly();

        using var stream = assembly.GetManifestResourceStream(resourceName);
        if (stream is null)
        {
            logger.LogError("Embedded resource not found: {ResourceName}", resourceName);
            throw new FileNotFoundException(
                $"Built-in data resource '{resourceName}' not found. " +
                "Ensure Data/*.json files are marked as EmbeddedResource.");
        }

        using var reader = new StreamReader(stream);
        var json = reader.ReadToEnd();

        var result = JsonSerializer.Deserialize<T>(json, JsonOpts);
        if (result is null)
        {
            logger.LogError("Failed to deserialize JSON: {ResourceName}", resourceName);
            throw new InvalidDataException($"Failed to deserialize built-in data: {resourceName}");
        }

        logger.LogDebug("Loaded {ResourceName} ({ByteCount} bytes)", resourceName, json.Length);
        return result;
    }

    // ─── JSON wrapper DTOs (private, only for deserialization) ──────────

    private sealed class DataTypeListWrapper
    {
        public string[] Types { get; set; } = [];
    }

    private sealed class KeywordListWrapper
    {
        public KeywordInfo[] Keywords { get; set; } = [];
    }
}