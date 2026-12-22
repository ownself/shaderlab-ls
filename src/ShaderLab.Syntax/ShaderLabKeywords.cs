using System;
using System.Collections.Generic;

namespace ShaderLab.Syntax
{
    /// <summary>ShaderLab command recognition only; not a table of HLSL keywords or state values.</summary>
    public static class ShaderLabKeywords
    {
        private static readonly HashSet<string> Words = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ZClip", "Dependency", "Shader", "Properties", "SubShader", "Pass", "Tags", "Name", "LOD", "UsePass",
            "Fallback", "CustomEditor", "CustomEditorForRenderPipeline", "PackageRequirements", "GrabPass", "Cull", "ZWrite", "ZTest", "Blend", "BlendOp",
            "ColorMask", "Offset", "Stencil", "Ref", "ReadMask", "WriteMask", "Comp", "Fail",
            "ZFail", "CompFront", "CompBack", "PassFront", "PassBack", "FailFront", "FailBack",
            "ZFailFront", "ZFailBack", "AlphaToMask", "AlphaTest", "Lighting", "Material", "Fog",
            "Color", "SetTexture", "BindChannels", "SeparateSpecular", "ColorMaterial",
            "HLSLPROGRAM", "HLSLINCLUDE", "ENDHLSL", "CGPROGRAM", "CGINCLUDE", "ENDCG",
            "GLSLPROGRAM", "GLSLINCLUDE", "ENDGLSL"
        };

        public static bool IsKeyword(string text)
        {
            ArgumentNullException.ThrowIfNull(text);
            return Words.Contains(text);
        }
    }
}
