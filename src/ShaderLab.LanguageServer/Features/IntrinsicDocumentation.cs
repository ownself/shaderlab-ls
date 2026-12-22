using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.LanguageServer.Protocol;
using ShaderLab.Syntax.Hlsl;

namespace ShaderLab.LanguageServer.Features
{
    // Documentation, not overload resolution, binding, or a source declaration.
    internal static class IntrinsicDocumentation
    {
        private readonly struct IntrinsicInfo
        {
            public readonly string Signature;
            public readonly string Summary;
            public readonly string Slug;
            public IntrinsicInfo(string signature, string summary, string slug)
            { Signature = signature; Summary = summary; Slug = slug; }
        }

        private static readonly Dictionary<string, IntrinsicInfo> Intrinsics = new Dictionary<string, IntrinsicInfo>(StringComparer.Ordinal)
        {
            ["abs"] = new("T abs(T x)", "Returns the absolute value of the specified value.", "abs"),
            ["acos"] = new("T acos(T x)", "Returns the arccosine of each component of x.", "acos"),
            ["all"] = new("bool all(T x)", "Determines if all components of the specified value are non-zero.", "all"),
            ["AllMemoryBarrier"] = new("void AllMemoryBarrier()", "Blocks execution of all threads in a group until all memory accesses have been completed.", "allmemorybarrier"),
            ["AllMemoryBarrierWithGroupSync"] = new("void AllMemoryBarrierWithGroupSync()", "Blocks execution of all threads in a group until all memory accesses have been completed and all threads in the group have reached this call.", "allmemorybarrierwithgroupsync"),
            ["any"] = new("bool any(T x)", "Determines if any components of the specified value are non-zero.", "any"),
            ["asdouble"] = new("double asdouble(uint lowbits, uint highbits)", "Reinterprets two 32-bit unsigned integers as a double.", "asdouble"),
            ["asfloat"] = new("T asfloat(T x)", "Interprets the bit pattern of x as floating-point numbers.", "asfloat"),
            ["asin"] = new("T asin(T x)", "Returns the arcsine of each component of x.", "asin"),
            ["asint"] = new("T asint(T x)", "Interprets the bit pattern of x as signed integers.", "asint"),
            ["asuint"] = new("T asuint(T x)", "Interprets the bit pattern of x as unsigned integers.", "asuint"),
            ["atan"] = new("T atan(T x)", "Returns the arctangent of each component of x.", "atan"),
            ["atan2"] = new("T atan2(T y, T x)", "Returns the arctangent of two values (y / x).", "atan2"),
            ["ceil"] = new("T ceil(T x)", "Returns the smallest integer value that is greater than or equal to the specified value.", "ceil"),
            ["clamp"] = new("T clamp(T x, T min, T max)", "Clamps the specified value to the specified minimum and maximum range.", "clamp"),
            ["clip"] = new("void clip(T x)", "Discards the current pixel if any component of x is less than zero.", "clip"),
            ["cos"] = new("T cos(T x)", "Returns the cosine of x (in radians).", "cos"),
            ["cosh"] = new("T cosh(T x)", "Returns the hyperbolic cosine of x.", "cosh"),
            ["countbits"] = new("uint countbits(uint value)", "Counts the number of set bits in the input integer.", "countbits"),
            ["cross"] = new("float3 cross(float3 x, float3 y)", "Returns the cross product of two 3D vectors.", "cross"),
            ["ddx"] = new("T ddx(T value)", "Returns the partial derivative of the specified value with respect to the screen-space x-coordinate.", "ddx"),
            ["ddx_coarse"] = new("T ddx_coarse(T value)", "Computes a low-precision partial derivative with respect to the screen-space x-coordinate.", "ddx-coarse"),
            ["ddx_fine"] = new("T ddx_fine(T value)", "Computes a high-precision partial derivative with respect to the screen-space x-coordinate.", "ddx-fine"),
            ["ddy"] = new("T ddy(T value)", "Returns the partial derivative of the specified value with respect to the screen-space y-coordinate.", "ddy"),
            ["ddy_coarse"] = new("T ddy_coarse(T value)", "Computes a low-precision partial derivative with respect to the screen-space y-coordinate.", "ddy-coarse"),
            ["ddy_fine"] = new("T ddy_fine(T value)", "Computes a high-precision partial derivative with respect to the screen-space y-coordinate.", "ddy-fine"),
            ["degrees"] = new("T degrees(T x)", "Converts the specified value from radians to degrees.", "degrees"),
            ["determinant"] = new("float determinant(floatNxN m)", "Returns the determinant of the specified floating-point square matrix.", "determinant"),
            ["DeviceMemoryBarrier"] = new("void DeviceMemoryBarrier()", "Blocks execution of all threads in a group until all device memory accesses have been completed.", "devicememorybarrier"),
            ["DeviceMemoryBarrierWithGroupSync"] = new("void DeviceMemoryBarrierWithGroupSync()", "Blocks execution of all threads in a group until all device memory accesses have been completed and all threads in the group have reached this call.", "devicememorybarrierwithgroupsync"),
            ["distance"] = new("float distance(T x, T y)", "Returns the Euclidean distance between two points.", "distance"),
            ["dot"] = new("scalar dot(vector x, vector y)", "Returns the dot product of two vectors.", "dot"),
            ["exp"] = new("T exp(T x)", "Returns the base-e exponential (e^x) of the specified value.", "exp"),
            ["exp2"] = new("T exp2(T x)", "Returns the base-2 exponential (2^x) of the specified value.", "exp2"),
            ["f16tof32"] = new("float f16tof32(uint value)", "Converts the float16 stored in the low-half of the uint to a float.", "f16tof32"),
            ["f32tof16"] = new("uint f32tof16(float value)", "Converts an input float into a float16 type stored in the low-half of a uint.", "f32tof16"),
            ["faceforward"] = new("T faceforward(T n, T i, T ng)", "Flips the surface-normal (if needed) to face in a direction opposite to i; returns -n * sign(dot(i, ng)).", "faceforward"),
            ["firstbithigh"] = new("int firstbithigh(int value)", "Gets the location of the first set bit starting from the highest order bit and working downward.", "firstbithigh"),
            ["firstbitlow"] = new("int firstbitlow(int value)", "Returns the location of the first set bit starting from the lowest order bit and working upward.", "firstbitlow"),
            ["floor"] = new("T floor(T x)", "Returns the largest integer that is less than or equal to the specified value.", "floor"),
            ["fma"] = new("T fma(T a, T b, T c)", "Returns the double-precision fused multiply-addition of a * b + c.", "fma"),
            ["fmod"] = new("T fmod(T x, T y)", "Returns the floating-point remainder of x / y.", "fmod"),
            ["frac"] = new("T frac(T x)", "Returns the fractional (or decimal) part of x; which is greater than or equal to 0 and less than 1.", "frac"),
            ["frexp"] = new("T frexp(T x, out T exp)", "Returns the mantissa and exponent of the specified floating-point value.", "frexp"),
            ["fwidth"] = new("T fwidth(T value)", "Returns the absolute value of the partial derivatives of the specified value: abs(ddx(x)) + abs(ddy(x)).", "fwidth"),
            ["GroupMemoryBarrier"] = new("void GroupMemoryBarrier()", "Blocks execution of all threads in a group until all group shared accesses have been completed.", "groupmemorybarrier"),
            ["GroupMemoryBarrierWithGroupSync"] = new("void GroupMemoryBarrierWithGroupSync()", "Blocks execution of all threads in a group until all group shared accesses have been completed and all threads in the group have reached this call.", "groupmemorybarrierwithgroupsync"),
            ["InterlockedAdd"] = new("void InterlockedAdd(inout T dest, T value[, out T original_value])", "Performs a guaranteed atomic add of value to the dest resource variable.", "interlockedadd"),
            ["InterlockedAnd"] = new("void InterlockedAnd(inout T dest, T value[, out T original_value])", "Performs a guaranteed atomic AND.", "interlockedand"),
            ["InterlockedCompareExchange"] = new("void InterlockedCompareExchange(inout T dest, T compare_value, T value, out T original_value)", "Atomically compares the input to the comparison value and exchanges the result.", "interlockedcompareexchange"),
            ["InterlockedCompareStore"] = new("void InterlockedCompareStore(inout T dest, T compare_value, T value)", "Atomically compares the input to the comparison value and stores the result.", "interlockedcomparestore"),
            ["InterlockedExchange"] = new("void InterlockedExchange(inout T dest, T value, out T original_value)", "Assigns value to dest and returns the original value.", "interlockedexchange"),
            ["InterlockedMax"] = new("void InterlockedMax(inout T dest, T value[, out T original_value])", "Performs a guaranteed atomic max.", "interlockedmax"),
            ["InterlockedMin"] = new("void InterlockedMin(inout T dest, T value[, out T original_value])", "Performs a guaranteed atomic min.", "interlockedmin"),
            ["InterlockedOr"] = new("void InterlockedOr(inout T dest, T value[, out T original_value])", "Performs a guaranteed atomic OR.", "interlockedor"),
            ["InterlockedXor"] = new("void InterlockedXor(inout T dest, T value[, out T original_value])", "Performs a guaranteed atomic XOR.", "interlockedxor"),
            ["isfinite"] = new("bool isfinite(T x)", "Determines if the specified floating-point value is finite.", "isfinite"),
            ["isinf"] = new("bool isinf(T x)", "Determines if the specified value is infinite.", "isinf"),
            ["isnan"] = new("bool isnan(T x)", "Determines if the specified value is NAN or QNAN.", "isnan"),
            ["ldexp"] = new("T ldexp(T x, T exp)", "Returns the result of multiplying the specified value by two, raised to the power of the specified exponent (x * 2^exp).", "ldexp"),
            ["length"] = new("float length(T x)", "Returns the length of the specified floating-point vector.", "length"),
            ["lerp"] = new("T lerp(T x, T y, T s)", "Performs a linear interpolation: x + s * (y - x).", "lerp"),
            ["lit"] = new("float4 lit(float n_dot_l, float n_dot_h, float m)", "Returns a lighting coefficient vector (ambient, diffuse, specular, 1).", "lit"),
            ["log"] = new("T log(T x)", "Returns the base-e logarithm of the specified value.", "log"),
            ["log10"] = new("T log10(T x)", "Returns the base-10 logarithm of the specified value.", "log10"),
            ["log2"] = new("T log2(T x)", "Returns the base-2 logarithm of the specified value.", "log2"),
            ["mad"] = new("T mad(T mvalue, T avalue, T bvalue)", "Performs an arithmetic multiply/add operation on three values: mvalue * avalue + bvalue.", "mad"),
            ["max"] = new("T max(T x, T y)", "Selects the greater of x and y.", "max"),
            ["min"] = new("T min(T x, T y)", "Selects the lesser of x and y.", "min"),
            ["modf"] = new("T modf(T x, out T ip)", "Splits the value x into fractional and integer parts.", "modf"),
            ["mul"] = new("R mul(X x, Y y)", "Multiplies x and y using matrix/vector math.", "mul"),
            ["normalize"] = new("vector<float, N> normalize(vector<float, N> x)", "Returns a normalized vector in the direction of its input. Published component type: float; input/output template: vector.", "normalize"),
            ["pow"] = new("T pow(T x, T y)", "Returns the specified value raised to the specified power (x^y).", "pow"),
            ["radians"] = new("T radians(T x)", "Converts the specified value from degrees to radians.", "radians"),
            ["rcp"] = new("T rcp(T x)", "Calculates a fast, approximate, per-component reciprocal (1 / x).", "rcp"),
            ["reflect"] = new("T reflect(T i, T n)", "Returns a reflection vector using an incident ray and a surface normal: i - 2 * n * dot(i, n).", "reflect"),
            ["refract"] = new("T refract(T i, T n, float eta)", "Returns a refraction vector using an entering ray, a surface normal, and a refraction index.", "refract"),
            ["reversebits"] = new("uint reversebits(uint value)", "Reverses the order of the bits, per component.", "reversebits"),
            ["round"] = new("T round(T x)", "Rounds the specified value to the nearest integer (halfway cases round to even).", "round"),
            ["rsqrt"] = new("T rsqrt(T x)", "Returns the reciprocal of the square root of the specified value (1 / sqrt(x)).", "rsqrt"),
            ["saturate"] = new("T saturate(T x)", "Clamps the specified value within the range of 0 to 1.", "saturate"),
            ["sign"] = new("T sign(T x)", "Returns the sign of x (-1, 0, or 1).", "sign"),
            ["sin"] = new("T sin(T x)", "Returns the sine of x (in radians).", "sin"),
            ["sincos"] = new("void sincos(T x, out T s, out T c)", "Returns the sine and cosine of x.", "sincos"),
            ["sinh"] = new("T sinh(T x)", "Returns the hyperbolic sine of the specified value.", "sinh"),
            ["smoothstep"] = new("T smoothstep(T min, T max, T x)", "Returns a smooth Hermite interpolation between 0 and 1, if x is in the range [min, max].", "smoothstep"),
            ["sqrt"] = new("T sqrt(T x)", "Returns the square root of the specified floating-point value, per component.", "sqrt"),
            ["step"] = new("T step(T y, T x)", "Compares two values, returning 0 or 1 based on which value is greater (x >= y ? 1 : 0).", "step"),
            ["tan"] = new("T tan(T x)", "Returns the tangent of x (in radians).", "tan"),
            ["tanh"] = new("T tanh(T x)", "Returns the hyperbolic tangent of the specified value.", "tanh"),
            ["tex1D"] = new("float4 tex1D(sampler1D s, float t)", "Samples a 1D texture.", "tex1d"),
            ["tex2D"] = new("float4 tex2D(sampler2D s, float2 t)", "Samples a 2D texture.", "tex2d"),
            ["tex2Dbias"] = new("float4 tex2Dbias(sampler2D s, float4 t)", "Samples a 2D texture after biasing the mip level by t.w.", "tex2dbias"),
            ["tex2Dgrad"] = new("float4 tex2Dgrad(sampler2D s, float2 t, float2 ddx, float2 ddy)", "Samples a 2D texture using a gradient to select the mip level.", "tex2dgrad"),
            ["tex2Dlod"] = new("float4 tex2Dlod(sampler2D s, float4 t)", "Samples a 2D texture with explicit mipmaps (LOD in t.w).", "tex2dlod"),
            ["tex2Dproj"] = new("float4 tex2Dproj(sampler2D s, float4 t)", "Samples a 2D texture using a projective divide (t.xy / t.w).", "tex2dproj"),
            ["tex3D"] = new("float4 tex3D(sampler3D s, float3 t)", "Samples a 3D texture.", "tex3d"),
            ["tex3Dlod"] = new("float4 tex3Dlod(sampler3D s, float4 t)", "Samples a 3D texture with explicit mipmaps (LOD in t.w).", "tex3dlod"),
            ["texCUBE"] = new("float4 texCUBE(samplerCUBE s, float3 t)", "Samples a cube texture.", "texcube"),
            ["texCUBElod"] = new("float4 texCUBElod(samplerCUBE s, float4 t)", "Samples a cube texture with explicit mipmaps (LOD in t.w).", "texcubelod"),
            ["transpose"] = new("floatMxN transpose(floatNxM m)", "Transposes the specified input matrix.", "transpose"),
            ["trunc"] = new("T trunc(T x)", "Truncates a floating-point value to the integer component.", "trunc"),
        };

        internal static bool IsKnownIntrinsic(string name) => Intrinsics.ContainsKey(name);

        internal static IEnumerable<(string Name, string Signature)> AllIntrinsics()
        {
            foreach (var kv in Intrinsics)
            {
                yield return (kv.Key, kv.Value.Signature);
            }
        }

        internal static bool TryGetSignature(string name, out string signature, out string summary)
        {
            if (Intrinsics.TryGetValue(name, out IntrinsicInfo info))
            {
                signature = info.Signature;
                summary = info.Summary;
                return true;
            }
            signature = "";
            summary = "";
            return false;
        }

        internal static HoverResult? Hover(DocumentAnalysis analysis, int offset, CancellationToken cancellation)
        {
            var parse = analysis.Hlsl ?? analysis.EmbeddedHlsl.FirstOrDefault(e => e.Program.ContentSpan.Contains(offset))?.Parse;
            if (parse == null) { return null; }
            var tokens = parse.Lex.Tokens;
            var budget = new WorkBudget(100000, "Intrinsic documentation work limit.", cancellation);
            void Tick() => budget.Tick();
            int selected = HlslTokenLookup.FindIndex(tokens, offset, tick: Tick);
            if (selected < 0 || tokens[selected].Kind != HlslTokenKind.Identifier || selected + 1 >= tokens.Count || tokens[selected + 1].Text != "(") { return null; }
            string name = tokens[selected].Text;
            if (!Intrinsics.TryGetValue(name, out IntrinsicInfo info)) { return null; }
            string previous = selected == 0 ? "" : tokens[selected - 1].Text;
            if (previous == "." || previous == "->" || previous == "::" || selected > 0 && tokens[selected - 1].Kind == HlslTokenKind.Directive) { return null; }
            // Known written local declarations/macros suppress spelling-based documentation.
            var parses = analysis.Hlsl != null ? new[] { analysis.Hlsl! } : analysis.EmbeddedHlsl.Select(e => e.Parse).OfType<HlslParseResult>();
            foreach (var physical in parses)
            {
                foreach (var directive in physical.Lex.Directives)
                {
                    Tick(); if (directive.Name != "define") { continue; }
                    var parts = PhysicalDirectiveIdentifiers.Tokens(physical.Lex.Source, directive, cancellation, Tick, count => { for (int i = 0; i < count; i++) { Tick(); } });
                    if (parts.Count != 0 && parts[0].Text == name) { return null; }
                }
                bool Shadow(HlslNode node)
                {
                    Tick();
                    if ((node.Kind == HlslNodeKind.Function || node.Kind == HlslNodeKind.Declarator || node.Kind == HlslNodeKind.Parameter) && node.Elements.OfType<HlslToken>().Any(t => { Tick(); return t.Text == name; })) { return true; }
                    foreach (var child in node.Elements.OfType<HlslNode>()) { if (Shadow(child)) { return true; } }
                    return false;
                }
                if (Shadow(physical.Root)) { return null; }
            }
            return new HoverResult
            {
                Range = LspRange.From(analysis.Source, tokens[selected].Span),
                Contents = new MarkupContent
                {
                    Kind = "markdown",
                    Value = "```hlsl\n" + info.Signature + "\n```\nPossible HLSL intrinsic: `" + name + "`\n\n" + info.Summary +
                        "\n\nDocumentation by written call spelling only; not a binding or selected overload. Unseen declarations or macros may shadow this name.\nhttps://learn.microsoft.com/en-us/windows/win32/direct3dhlsl/dx-graphics-hlsl-" + info.Slug
                }
            };
        }
    }
}
