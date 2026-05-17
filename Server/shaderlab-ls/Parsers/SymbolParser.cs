using System.Text.RegularExpressions;
using ShaderlabVS;

namespace ShaderlabLS.Parsers;

/// <summary>
/// Lightweight ShaderLab/HLSL context-aware text parser.
/// Provides line-level detection, block-level brace-matching, member-access extraction,
/// word boundary scanning, and document-level symbol scanning.
///
/// All position-based methods take an int offset into the raw text.
/// Comment masking uses Utilities.MaskCommentsPreserveLayout to avoid false positives.
/// </summary>
public static class SymbolParser
{
    // ─── Line-level context detection ───────────────────────────────────

    /// <summary>Check if the trimmed line starts with "#pragma".</summary>
    public static bool IsPragmaLine(string line)
    {
        var trimmed = line.AsSpan().TrimStart();
        return trimmed.StartsWith("#pragma", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Check if the trimmed line starts with "#include".</summary>
    public static bool IsIncludeLine(string line)
    {
        var trimmed = line.AsSpan().TrimStart();
        return trimmed.StartsWith("#include", StringComparison.OrdinalIgnoreCase);
    }

    // ─── Block-level context detection (position-based) ─────────────────

    /// <summary>
    /// Check if the given offset is inside a Properties { ... } block.
    /// Uses simple brace counting on comment-masked text.
    /// </summary>
    public static bool IsInsideProperties(string text, int offset)
    {
        if (offset < 0 || offset > text.Length) return false;
        var masked = Utilities.MaskCommentsPreserveLayout(text);

        // Scan for "Properties" followed by '{'
        int depth = 0;
        bool inProperties = false;
        int propsBraceStart = -1;
        int i = 0;

        while (i < masked.Length)
        {
            if (masked[i] == '{')
            {
                depth++;
                if (depth == 1 && propsBraceStart >= 0 && !inProperties)
                {
                    // Opening brace for Properties found
                    if (offset >= propsBraceStart && offset < i)
                    {
                        // offset is between "Properties" keyword and its '{'
                        return true;
                    }
                    inProperties = true;
                }
            }
            else if (masked[i] == '}')
            {
                depth--;
                if (depth == 0 && inProperties)
                {
                    // Properties block ended
                    if (offset >= propsBraceStart && offset <= i)
                        return true;
                    inProperties = false;
                    propsBraceStart = -1;
                }
            }
            else if (!inProperties && depth == 0 &&
                     i + 10 < masked.Length && masked[i..].StartsWith("Properties"))
            {
                // Check this isn't part of a larger identifier
                if (i == 0 || !IsIdentifierChar(masked[i - 1]))
                {
                    int after = i + 10;
                    if (after < masked.Length && !IsIdentifierChar(masked[after]))
                    {
                        propsBraceStart = i;
                    }
                }
            }

            i++;
        }

        // Still inside Properties block at end of text
        if (inProperties && offset >= propsBraceStart)
            return true;

        return false;
    }

    /// <summary>
    /// Check if the given offset is inside a CGPROGRAM / HLSLPROGRAM ... ENDCG / ENDHLSL block.
    /// </summary>
    public static bool IsInsideCgProgram(string text, int offset)
    {
        if (offset < 0 || offset > text.Length) return false;
        var masked = Utilities.MaskCommentsPreserveLayout(text);

        return IsInsideProgramBlock(masked, offset, "CGPROGRAM", "ENDCG")
            || IsInsideProgramBlock(masked, offset, "HLSLPROGRAM", "ENDHLSL");
    }

    /// <summary>
    /// Check if the offset is inside a program block delimited by startTag/endTag.
    /// Handles nested CGPROGRAM…ENDCG by matching innermost pair.
    /// </summary>
    private static bool IsInsideProgramBlock(string masked, int offset, string startTag, string endTag)
    {
        var starts = FindAllKeywords(masked, startTag);
        var ends = FindAllKeywords(masked, endTag);

        // Pair start/end positions (stack-based)
        int si = 0, ei = 0;
        var intervals = new List<(int start, int end)>();

        while (si < starts.Count)
        {
            int depth = 1;
            int blockStart = starts[si] + startTag.Length;
            while (depth > 0 && ei < ends.Count)
            {
                if (ei < ends.Count && ends[ei] > starts[si])
                {
                    depth--;
                    if (depth == 0)
                    {
                        intervals.Add((blockStart, ends[ei] + endTag.Length - 1));
                        ei++;
                        break;
                    }
                    ei++;
                }
                else if (si + 1 < starts.Count)
                {
                    si++;
                    depth++;
                }
                else
                {
                    break;
                }
            }
            si++;
            if (si >= starts.Count) break;
            // Reset: find the next start that's after the current end
            while (si < starts.Count && ei < ends.Count && starts[si] < ends[ei - 1])
                si++;
        }

        // Check if offset falls in any interval
        foreach (var (s, e) in intervals)
        {
            if (offset >= s && offset <= e)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Check if the offset is inside an HLSL code block:
    /// inside CGPROGRAM/HLSLPROGRAM block, or the file is a .hlsl/.cg/.compute file.
    /// </summary>
    public static bool IsInsideHlslBlock(string text, int offset, string filePath)
    {
        if (IsInsideCgProgram(text, offset))
            return true;

        // If not in a program block, check if the file itself is HLSL
        return Utilities.IsInCGOrHLSLFile(filePath);
    }

    // ─── Member access extraction ────────────────────────────────────────

    /// <summary>
    /// Extract the object name before a dot at the given column.
    /// Example: "float4 result = View." with column at dot → ("View", dotIndex).
    /// Returns (null, -1) if no dot is found or no valid identifier precedes it.
    /// </summary>
    public static (string? ObjectName, int DotIndex) GetMemberAccessObject(string line, int column)
    {
        if (string.IsNullOrEmpty(line) || column <= 0 || column > line.Length)
            return (null, -1);

        // Walk backwards from column-1 to find the dot
        int dotIndex = -1;
        for (int i = column - 1; i >= 0; i--)
        {
            if (line[i] == '.')
            {
                dotIndex = i;
                break;
            }
            if (char.IsWhiteSpace(line[i]))
                return (null, -1); // whitespace before dot: not a member access context
        }

        if (dotIndex < 0)
            return (null, -1);

        // Extract identifier before the dot
        int idStart = dotIndex - 1;
        while (idStart >= 0 && IsIdentifierChar(line[idStart]))
            idStart--;
        idStart++; // move past the non-identifier char

        int idLength = dotIndex - idStart;
        if (idLength <= 0)
            return (null, -1);

        string objectName = line.Substring(idStart, idLength);
        return (objectName, dotIndex);
    }

    // ─── Word extraction ─────────────────────────────────────────────────

    /// <summary>
    /// Extract the complete word under the cursor at the given offset.
    /// Word boundaries are defined by ShaderLab/HLSL delimiter characters.
    /// </summary>
    public static string GetCurrentWord(string text, int offset)
    {
        if (string.IsNullOrEmpty(text) || offset < 0 || offset >= text.Length)
            return string.Empty;

        // Expand left
        int start = offset;
        while (start > 0 && IsIdentifierChar(text[start - 1]))
            start--;

        // Expand right
        int end = offset;
        while (end < text.Length && IsIdentifierChar(text[end]))
            end++;

        return text[start..end];
    }

    // ─── Document-level scanning ─────────────────────────────────────────

    // Matches: [return_type] [function_name]( [params] ) {
    // Examples: "float4 frag(v2f i) : SV_Target {", "void vert(inout appdata v) {"
    private static readonly Regex FunctionRegex = new(
        @"\b(\w+(?:[<>,]\s*\w+)?)\s+(\w+)\s*\([^)]*\)",
        RegexOptions.Compiled);

    // Matches: [type] [name] [optional array/initializer] ;
    private static readonly Regex VariableRegex = new(
        @"\b(\w+(?:[<>,]\s*\w+)?)\s+(\w+)\s*(?:\[[^\]]*\])?\s*;",
        RegexOptions.Compiled);

    // Matches: struct Name [optional : BaseType] {
    private static readonly Regex StructRegex = new(
        @"\bstruct\s+(\w+)",
        RegexOptions.Compiled);

    // Matches: #define MACRO_NAME [value]
    private static readonly Regex MacroRegex = new(
        @"^\s*#define\s+(\w+)",
        RegexOptions.Compiled | RegexOptions.Multiline);

    /// <summary>
    /// Scan text for function definitions. Returns function names found.
    /// Used as a fallback for hover/completion when built-in data lookup fails.
    /// </summary>
    public static string[] ScanFunctions(string text)
    {
        if (string.IsNullOrEmpty(text)) return [];

        var masked = Utilities.MaskCommentsPreserveLayout(text);
        var matches = FunctionRegex.Matches(masked);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (Match m in matches)
        {
            var name = m.Groups[2].Value;
            // Skip keywords and common noise
            if (IsKeyword(name)) continue;
            names.Add(name);
        }

        return [.. names];
    }

    /// <summary>
    /// Scan text for variable declarations. Returns variable names found.
    /// </summary>
    public static string[] ScanVariables(string text)
    {
        if (string.IsNullOrEmpty(text)) return [];

        var masked = Utilities.MaskCommentsPreserveLayout(text);
        var matches = VariableRegex.Matches(masked);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (Match m in matches)
        {
            var name = m.Groups[2].Value;
            if (IsKeyword(name)) continue;
            names.Add(name);
        }

        return [.. names];
    }

    /// <summary>
    /// Scan text for struct definitions. Returns struct names found.
    /// </summary>
    public static string[] ScanStructs(string text)
    {
        if (string.IsNullOrEmpty(text)) return [];

        var masked = Utilities.MaskCommentsPreserveLayout(text);
        var matches = StructRegex.Matches(masked);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (Match m in matches)
        {
            names.Add(m.Groups[1].Value);
        }

        return [.. names];
    }

    /// <summary>
    /// Scan text for preprocessor macro definitions. Returns macro names found.
    /// Matches: #define IDENTIFIER [optional replacement text]
    /// </summary>
    public static string[] ScanMacros(string text)
    {
        if (string.IsNullOrEmpty(text)) return [];

        var masked = Utilities.MaskCommentsPreserveLayout(text);
        var matches = MacroRegex.Matches(masked);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (Match m in matches)
        {
            var name = m.Groups[1].Value;
            if (IsKeyword(name)) continue;
            names.Add(name);
        }

        return [.. names];
    }

    // ─── Internal helpers ─────────────────────────────────────────────────

    /// <summary>
    /// Check if a character can be part of a ShaderLab/HLSL identifier.
    /// Includes a-z, A-Z, 0-9, and underscore.
    /// </summary>
    private static bool IsIdentifierChar(char c)
    {
        return char.IsLetterOrDigit(c) || c == '_';
    }

    /// <summary>
    /// Find all occurrences of a keyword in text (not as part of a larger identifier).
    /// Returns the start indices of each occurrence.
    /// </summary>
    private static List<int> FindAllKeywords(string text, string keyword)
    {
        var indices = new List<int>();
        int i = 0;
        int kwLen = keyword.Length;

        while (i <= text.Length - kwLen)
        {
            if (text[i..].StartsWith(keyword, StringComparison.OrdinalIgnoreCase))
            {
                // Verify word boundary
                bool leftOk = i == 0 || !IsIdentifierChar(text[i - 1]);
                bool rightOk = i + kwLen >= text.Length || !IsIdentifierChar(text[i + kwLen]);
                if (leftOk && rightOk)
                {
                    indices.Add(i);
                }
            }
            i++;
        }

        return indices;
    }

    /// <summary>
    /// Check if a name is a C/HLSL language keyword that should be filtered from scan results.
    /// </summary>
    internal static bool IsKeyword(string name)
    {
        return name.ToLowerInvariant() switch
        {
            "if" or "else" or "for" or "while" or "do" or "switch" or "case" or "default"
                or "return" or "break" or "continue" or "goto"
                or "struct" or "class" or "enum" or "union" or "namespace"
                or "const" or "static" or "extern" or "inline" or "volatile"
                or "void" or "bool" or "int" or "uint" or "float" or "half" or "fixed" or "double"
                or "true" or "false" or "NULL" or "nullptr"
                or "in" or "out" or "inout" or "uniform" or "varying"
                or "sampler" or "sampler1D" or "sampler2D" or "sampler3D" or "samplerCUBE"
                or "float2" or "float3" or "float4" or "float4x4"
                or "half2" or "half3" or "half4"
                or "fixed2" or "fixed3" or "fixed4"
                or "int2" or "int3" or "int4"
                or "uint2" or "uint3" or "uint4"
                or "bool2" or "bool3" or "bool4"
                or "double2" or "double3" or "double4"
                or "Pass" or "SubShader" or "Shader" or "Properties" or "FallBack"
                or "CGPROGRAM" or "ENDCG" or "HLSLPROGRAM" or "ENDHLSL"
                => true,
            _ => false
        };
    }
}