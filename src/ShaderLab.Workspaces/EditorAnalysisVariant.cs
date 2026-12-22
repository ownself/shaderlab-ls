using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using ShaderLab.Preprocessing;

namespace ShaderLab.Workspaces
{
    /// <summary>Bounded editor assumptions, never a Unity build configuration.</summary>
    public sealed class EditorAnalysisVariant
    {
        private EditorAnalysisVariant(string mode, string platform, InitialMacroSeed[] overrides)
        { Mode = mode; Platform = platform; Overrides = Array.AsReadOnly(overrides); Identity = mode + ":" + platform + ":" + string.Join(",", overrides.Select(s => s.Name + "=" + (s.State == InitialMacroState.Undefined ? "u" : s.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)))); }
        public string Mode { get; }
        public string Platform { get; }
        public string Identity { get; }
        public IReadOnlyList<InitialMacroSeed> Overrides { get; }
        public static EditorAnalysisVariant Symbolic { get; } = new EditorAnalysisVariant("symbolic", "symbolic", Array.Empty<InitialMacroSeed>());
        public static EditorAnalysisVariant Editor { get; } = new EditorAnalysisVariant("editor", "symbolic", Array.Empty<InitialMacroSeed>());
        public EditorAnalysisVariant WithMode(string mode)
        {
            if (mode is not ("editor" or "symbolic")) { throw new ArgumentException("Invalid analysis mode.", nameof(mode)); }
            return new EditorAnalysisVariant(mode, Platform, Overrides.ToArray());
        }
        public static EditorAnalysisVariant Parse(JsonElement value)
        {
            if (value.ValueKind == JsonValueKind.Null) { return Editor; }
            if (value.ValueKind != JsonValueKind.Object) { throw new ArgumentException("analysisVariant must be an object or null."); }
            string mode = "editor", platform = "symbolic";
            var seeds = new Dictionary<string, InitialMacroSeed>(StringComparer.Ordinal);
            void Add(string name, InitialMacroSeed seed)
            {
                if (name == "SHADER_TARGET" && (seed.State == InitialMacroState.Undefined || seed.Value is not (20 or 25 or 30 or 35 or 40 or 45 or 46 or 50))) { throw new ArgumentException("SHADER_TARGET override must be a supported numeric editor assumption."); }
                if (name.Length > 128 || name.StartsWith("SHADER_API_", StringComparison.Ordinal) || seeds.Count >= 128 || !seeds.TryAdd(name, seed)) { throw new ArgumentException("Conflicting, reserved or excessive macro overrides."); }
            }
            var properties = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in value.EnumerateObject())
            {
                if (!properties.Add(p.Name)) { throw new ArgumentException("Duplicate analysisVariant property."); }
                switch (p.Name)
                {
                    case "mode": mode = p.Value.GetString()!; break;
                    case "platform": platform = p.Value.GetString()!; break;
                    case "definedMacros":
                        foreach (var s in p.Value.EnumerateObject()) { Add(s.Name, new InitialMacroSeed(s.Name, s.Value.GetInt32())); }
                        break;
                    case "undefinedMacros":
                        foreach (var s in p.Value.EnumerateArray())
                        {
                            if (s.ValueKind != JsonValueKind.String) { throw new ArgumentException("undefinedMacros entries must be non-null strings."); }
                            string n = s.GetString()!;
                            Add(n, new InitialMacroSeed(n, InitialMacroState.Undefined));
                        }
                        break;
                    default: throw new ArgumentException("Unknown analysisVariant setting.");
                }
            }
            if (mode is not ("editor" or "symbolic") || platform is not ("symbolic" or "desktop" or "mobile")) { throw new ArgumentException("Invalid analysis mode/platform."); }
            return new EditorAnalysisVariant(mode, platform, seeds.Values.OrderBy(s => s.Name, StringComparer.Ordinal).ToArray());
        }
        public IReadOnlyList<InitialMacroSeed> InitialMacros()
        {
            var seeds = new Dictionary<string, InitialMacroSeed>(StringComparer.Ordinal);
            if (Mode == "editor")
            {
                // Base variant only, not a claim about the current Unity material/build.
                foreach (string name in new[] { "INSTANCING_ON", "DOTS_INSTANCING_ON", "PROCEDURAL_INSTANCING_ON", "STEREO_INSTANCING_ON", "STEREO_MULTIVIEW_ON" }) { seeds[name] = new InitialMacroSeed(name, InitialMacroState.Undefined); }
            }
            if (Platform != "symbolic")
            {
                seeds["SHADER_API_DESKTOP"] = new InitialMacroSeed("SHADER_API_DESKTOP", Platform == "desktop" ? InitialMacroState.DefinedOne : InitialMacroState.Undefined);
                seeds["SHADER_API_MOBILE"] = new InitialMacroSeed("SHADER_API_MOBILE", Platform == "mobile" ? InitialMacroState.DefinedOne : InitialMacroState.Undefined);
            }
            foreach (var seed in Overrides) { seeds[seed.Name] = seed; }
            return seeds.Values.ToArray();
        }
    }
}
