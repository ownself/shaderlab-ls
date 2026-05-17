using System.Text.Json;
using System.Text.RegularExpressions;

namespace DefToJson;

/// <summary>
/// One-time conversion tool: parses .def files from shader-language-server reference project
/// and outputs corresponding JSON files to Server/shaderlab-ls/Data/.
/// </summary>
internal class Program
{
    /// <summary>
    /// Path to the reference .def files directory.
    /// </summary>
    private static readonly string DefDir = Path.Combine(
        AppContext.BaseDirectory, "..", "..", "..", "..", "..",
        "..", "shader-language-server", "Server", "ShaderlabVS", "Data");

    /// <summary>
    /// Output directory for JSON files.
    /// </summary>
    private static readonly string OutDir = Path.Combine(
        AppContext.BaseDirectory, "..", "..", "..", "..", "..",
        "Server", "shaderlab-ls", "Data");

    // Regex: match a section block {% ... %}
    private static readonly Regex SectionRegex = new(
        @"\{%(.*?)%\}", RegexOptions.Singleline);

    // Regex: match a key-value pair within a section %$ Key = { Value } $%
    private static readonly Regex KvRegex = new(
        @"%\$\s*(\w+)\s*=\s*\{(.*?)\}\s*\$%", RegexOptions.Singleline);

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    static void Main()
    {
        Console.WriteLine("=== DefToJson: .def → JSON conversion tool ===\n");

        Directory.CreateDirectory(OutDir);

        ConvertHlslDatatypes();
        ConvertHlslKeywords();
        ConvertHlslFunctions();
        ConvertUnityVariables();
        ConvertUnityMacros();
        ConvertUnityKeywords();
        ConvertUnityFunctions();
        ConvertUnityPropertyTypes();

        Console.WriteLine("\n.def conversion done. Output files in: " + Path.GetFullPath(OutDir));

        // DA2: Enhance with VSCode plugin data
        DataEnhancer.EnhanceAll(OutDir);

        Console.WriteLine("\nAll done. Output files in: " + Path.GetFullPath(OutDir));
    }

    /// <summary>
    /// Parse a .def file and return all sections as a list of dictionaries (key→value).
    /// </summary>
    private static List<Dictionary<string, string>> ParseDefFile(string defPath)
    {
        var text = File.ReadAllText(defPath);
        var sections = new List<Dictionary<string, string>>();

        foreach (Match secMatch in SectionRegex.Matches(text))
        {
            var kv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match kvMatch in KvRegex.Matches(secMatch.Groups[1].Value))
            {
                var key = kvMatch.Groups[1].Value;
                var value = kvMatch.Groups[2].Value.Trim();
                kv[key] = value;
            }
            if (kv.Count > 0)
                sections.Add(kv);
        }

        return sections;
    }

    /// <summary>
    /// Clean up multi-line Synopsis: split by newline, trim each line, skip empties.
    /// </summary>
    private static string[] ParseSynopsisLines(string synopsis)
    {
        return synopsis
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .ToArray();
    }

    // ─── HLSL datatypes ────────────────────────────────────────────────

    private static void ConvertHlslDatatypes()
    {
        Console.WriteLine("Converting HLSL_CG_datatype.def → hlsl_datatypes.json ...");
        var sections = ParseDefFile(Path.Combine(DefDir, "HLSL_CG_datatype.def"));

        var types = new List<string>();
        foreach (var kv in sections)
        {
            if (kv.TryGetValue("Alltypes", out var alltypes))
            {
                types.AddRange(alltypes
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                    .Select(l => l.Trim())
                    .Where(l => l.Length > 0));
            }
        }

        var output = new { types };
        WriteJson("hlsl_datatypes.json", output);
        Console.WriteLine($"  → {types.Count} types written.");
    }

    // ─── HLSL keywords ─────────────────────────────────────────────────

    private static void ConvertHlslKeywords()
    {
        Console.WriteLine("Converting HLSL_CG_Keywords.def → hlsl_keywords.json ...");
        var sections = ParseDefFile(Path.Combine(DefDir, "HLSL_CG_Keywords.def"));

        var keywords = new List<Dictionary<string, string>>();
        foreach (var kv in sections)
        {
            var type = kv.GetValueOrDefault("Type", "NonBlock");
            if (kv.TryGetValue("AllKeywords", out var allKeywords))
            {
                foreach (var name in allKeywords
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                    .Select(l => l.Trim())
                    .Where(l => l.Length > 0))
                {
                    keywords.Add(new Dictionary<string, string>
                    {
                        ["name"] = name,
                        ["keywordType"] = type,
                        ["description"] = "",
                        ["category"] = "HLSL"
                    });
                }
            }
        }

        WriteJson("hlsl_keywords.json", new { keywords });
        Console.WriteLine($"  → {keywords.Count} keywords written.");
    }

    // ─── HLSL functions ────────────────────────────────────────────────

    private static void ConvertHlslFunctions()
    {
        Console.WriteLine("Converting HLSL_CG_functions.def → hlsl_functions.json ...");
        var sections = ParseDefFile(Path.Combine(DefDir, "HLSL_CG_functions.def"));

        var functions = new List<Dictionary<string, object>>();
        foreach (var kv in sections)
        {
            if (!kv.TryGetValue("Name", out var name) || string.IsNullOrEmpty(name))
                continue;

            string[] signatures = [];
            if (kv.TryGetValue("Synopsis", out var synopsis))
                signatures = ParseSynopsisLines(synopsis);

            functions.Add(new Dictionary<string, object>
            {
                ["name"] = name,
                ["signatures"] = signatures,
                ["description"] = kv.GetValueOrDefault("Description", ""),
                ["category"] = "HLSL"
            });
        }

        WriteJson("hlsl_functions.json", functions);
        Console.WriteLine($"  → {functions.Count} functions written.");
    }

    // ─── Unity variables ───────────────────────────────────────────────

    private static void ConvertUnityVariables()
    {
        Console.WriteLine("Converting Unity3D_values.def → unity_variables.json ...");
        var sections = ParseDefFile(Path.Combine(DefDir, "Unity3D_values.def"));

        var variables = new List<Dictionary<string, string>>();
        foreach (var kv in sections)
        {
            if (!kv.TryGetValue("Name", out var name) || string.IsNullOrEmpty(name))
                continue;

            variables.Add(new Dictionary<string, string>
            {
                ["name"] = name,
                ["type"] = kv.GetValueOrDefault("Type", ""),
                ["description"] = kv.GetValueOrDefault("Value", ""),
                ["category"] = "Unity"
            });
        }

        WriteJson("unity_variables.json", variables);
        Console.WriteLine($"  → {variables.Count} variables written.");
    }

    // ─── Unity macros ──────────────────────────────────────────────────

    private static void ConvertUnityMacros()
    {
        Console.WriteLine("Converting Unity3D_macros.def → unity_macros.json ...");
        var sections = ParseDefFile(Path.Combine(DefDir, "Unity3D_macros.def"));

        var macros = new List<Dictionary<string, string>>();
        foreach (var kv in sections)
        {
            if (!kv.TryGetValue("Name", out var name) || string.IsNullOrEmpty(name))
                continue;

            macros.Add(new Dictionary<string, string>
            {
                ["name"] = name,
                ["synopsis"] = kv.GetValueOrDefault("Synopsis", ""),
                ["description"] = kv.GetValueOrDefault("Description", ""),
                ["category"] = "Unity"
            });
        }

        WriteJson("unity_macros.json", macros);
        Console.WriteLine($"  → {macros.Count} macros written.");
    }

    // ─── Unity ShaderLab keywords ──────────────────────────────────────

    private static void ConvertUnityKeywords()
    {
        Console.WriteLine("Converting Unity3D_keywords.def → unity_keywords.json ...");
        var sections = ParseDefFile(Path.Combine(DefDir, "Unity3D_keywords.def"));

        var keywords = new List<Dictionary<string, string>>();
        foreach (var kv in sections)
        {
            if (!kv.TryGetValue("Name", out var name) || string.IsNullOrEmpty(name))
                continue;

            keywords.Add(new Dictionary<string, string>
            {
                ["name"] = name,
                ["description"] = kv.GetValueOrDefault("Description", ""),
                ["category"] = "ShaderLab"
            });
        }

        WriteJson("unity_keywords.json", keywords);
        Console.WriteLine($"  → {keywords.Count} ShaderLab keywords written.");
    }

    // ─── Unity functions ───────────────────────────────────────────────

    private static void ConvertUnityFunctions()
    {
        Console.WriteLine("Converting Unity3D_functions.def → unity_functions.json ...");
        var sections = ParseDefFile(Path.Combine(DefDir, "Unity3D_functions.def"));

        var functions = new List<Dictionary<string, object>>();
        foreach (var kv in sections)
        {
            if (!kv.TryGetValue("Name", out var name) || string.IsNullOrEmpty(name))
                continue;

            string[] signatures = [];
            if (kv.TryGetValue("Synopsis", out var synopsis))
                signatures = ParseSynopsisLines(synopsis);

            functions.Add(new Dictionary<string, object>
            {
                ["name"] = name,
                ["signatures"] = signatures,
                ["description"] = kv.GetValueOrDefault("Description", ""),
                ["category"] = "Unity"
            });
        }

        WriteJson("unity_functions.json", functions);
        Console.WriteLine($"  → {functions.Count} Unity functions written.");
    }

    // ─── Unity property types (from Unity3D_datatype.def) ──────────────

    private static void ConvertUnityPropertyTypes()
    {
        Console.WriteLine("Converting Unity3D_datatype.def → shaderlab_property_types.json ...");
        var sections = ParseDefFile(Path.Combine(DefDir, "Unity3D_datatype.def"));

        var propTypes = new List<Dictionary<string, string>>();
        foreach (var kv in sections)
        {
            if (!kv.TryGetValue("Name", out var name) || string.IsNullOrEmpty(name))
                continue;

            propTypes.Add(new Dictionary<string, string>
            {
                ["name"] = name,
                ["description"] = kv.GetValueOrDefault("Description", "")
            });
        }

        WriteJson("shaderlab_property_types.json", propTypes);
        Console.WriteLine($"  → {propTypes.Count} property types written.");
    }

    // ─── Helpers ────────────────────────────────────────────────────────

    private static void WriteJson(string fileName, object data)
    {
        var path = Path.Combine(OutDir, fileName);
        var json = JsonSerializer.Serialize(data, JsonOpts);
        File.WriteAllText(path, json);
    }
}