using System;
using System.Collections.Generic;
using System.Linq;
using ShaderLab.Preprocessing;

namespace ShaderLab.Workspaces
{
    /// <summary>Bounded non-console API assumptions, not Unity compiler input reproduction.</summary>
    public sealed class AnalysisProfile
    {
        private static readonly string[] Selectors = { "SHADER_API_D3D11", "SHADER_API_VULKAN", "SHADER_API_GLES3", "SHADER_API_XBOXONE", "SHADER_API_PSSL", "SHADER_API_METAL", "SHADER_API_SWITCH", "SHADER_API_GLCORE", "SHADER_API_GLES", "SHADER_API_N3DS" };
        private AnalysisProfile(string name, string? selected)
        {
            Name = name;
            InitialMacros = Array.AsReadOnly(selected == null ? Array.Empty<InitialMacroSeed>() : Selectors.Select(s => new InitialMacroSeed(s, s == selected ? InitialMacroState.DefinedOne : InitialMacroState.Undefined)).ToArray());
        }
        public string Name { get; }
        public IReadOnlyList<InitialMacroSeed> InitialMacros { get; }
        public static AnalysisProfile D3D11 { get; } = new AnalysisProfile("d3d11", "SHADER_API_D3D11");
        public static AnalysisProfile Vulkan { get; } = new AnalysisProfile("vulkan", "SHADER_API_VULKAN");
        public static AnalysisProfile GLES3 { get; } = new AnalysisProfile("gles3", "SHADER_API_GLES3");
        public static AnalysisProfile Symbolic { get; } = new AnalysisProfile("symbolic", null);
        public static AnalysisProfile? Parse(string? name) => name switch { "d3d11" => D3D11, "vulkan" => Vulkan, "gles3" => GLES3, "symbolic" => Symbolic, _ => null };
    }
}
