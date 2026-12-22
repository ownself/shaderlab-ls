using System;

namespace ShaderLab.Syntax
{
    internal static class EmbeddedMarkers
    {
        public static bool TryGetEnd(string start, out string end)
        {
            if (start.Equals("HLSLPROGRAM", StringComparison.OrdinalIgnoreCase) || start.Equals("HLSLINCLUDE", StringComparison.OrdinalIgnoreCase))
            {
                end = "ENDHLSL";
                return true;
            }
            if (start.Equals("CGPROGRAM", StringComparison.OrdinalIgnoreCase) || start.Equals("CGINCLUDE", StringComparison.OrdinalIgnoreCase))
            {
                end = "ENDCG";
                return true;
            }
            if (start.Equals("GLSLPROGRAM", StringComparison.OrdinalIgnoreCase) || start.Equals("GLSLINCLUDE", StringComparison.OrdinalIgnoreCase))
            {
                end = "ENDGLSL";
                return true;
            }
            end = "";
            return false;
        }

        public static bool IsEnd(string text)
        {
            return text.Equals("ENDHLSL", StringComparison.OrdinalIgnoreCase) || text.Equals("ENDCG", StringComparison.OrdinalIgnoreCase) ||
                text.Equals("ENDGLSL", StringComparison.OrdinalIgnoreCase);
        }
    }
}
