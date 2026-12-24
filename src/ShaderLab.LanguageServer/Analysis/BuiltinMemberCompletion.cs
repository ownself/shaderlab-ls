using System;
using System.Collections.Generic;
using ShaderLab.LanguageServer.Protocol;

namespace ShaderLab.LanguageServer.Analysis
{
    /// <summary>
    /// Built-in HLSL / Unity type parsing, swizzle/matrix/index projection, and member completion
    /// for vectors, matrices, textures, buffers, geometry streams, and raytracing built-ins.
    /// </summary>
    internal static class BuiltinMemberCompletion
    {
        private static readonly string[] BuiltinScalars =
        {
            "float", "half", "double", "int", "uint", "bool",
            "fixed", "real",
            "min16float", "min10float", "min16int", "min16uint", "min12int",
            "float16_t", "int16_t", "uint16_t", "int64_t", "uint64_t",
            "dword"
        };

        private static readonly string[] SwizzleAlphabets = { "xyzw", "rgba", "stpq" };

        private sealed record BuiltinMember(string Name, int Kind, string Detail);

        private static readonly BuiltinMember[] SampledTextureCommon =
        {
            new("Sample", 2, "Sample(SamplerState s, floatN location [, intN offset])"),
            new("SampleLevel", 2, "SampleLevel(SamplerState s, floatN location, float lod [, intN offset])"),
            new("SampleBias", 2, "SampleBias(SamplerState s, floatN location, float bias [, intN offset])"),
            new("SampleGrad", 2, "SampleGrad(SamplerState s, floatN location, floatN ddx, floatN ddy [, intN offset])"),
            new("SampleCmp", 2, "SampleCmp(SamplerComparisonState s, floatN location, float compareValue [, intN offset])"),
            new("SampleCmpLevelZero", 2, "SampleCmpLevelZero(SamplerComparisonState s, floatN location, float compareValue [, intN offset])"),
            new("CalculateLevelOfDetail", 2, "float CalculateLevelOfDetail(SamplerState s, floatN x)"),
            new("CalculateLevelOfDetailUnclamped", 2, "float CalculateLevelOfDetailUnclamped(SamplerState s, floatN x)"),
            new("GetDimensions", 2, "void GetDimensions(...)"),
        };

        private static readonly BuiltinMember[] TextureLoadMember =
        {
            new("Load", 2, "Load(intN location [, intN offset])"),
        };

        private static readonly BuiltinMember[] TextureGatherMembers =
        {
            new("Gather", 2, "float4 Gather(SamplerState s, floatN location [, intN offset])"),
            new("GatherRed", 2, "float4 GatherRed(SamplerState s, floatN location [, intN offset])"),
            new("GatherGreen", 2, "float4 GatherGreen(SamplerState s, floatN location [, intN offset])"),
            new("GatherBlue", 2, "float4 GatherBlue(SamplerState s, floatN location [, intN offset])"),
            new("GatherAlpha", 2, "float4 GatherAlpha(SamplerState s, floatN location [, intN offset])"),
            new("GatherCmp", 2, "float4 GatherCmp(SamplerComparisonState s, floatN location, float compareValue [, intN offset])"),
            new("GatherCmpRed", 2, "float4 GatherCmpRed(SamplerComparisonState s, floatN location, float compareValue [, intN offset])"),
            new("GatherCmpGreen", 2, "float4 GatherCmpGreen(SamplerComparisonState s, floatN location, float compareValue [, intN offset])"),
            new("GatherCmpBlue", 2, "float4 GatherCmpBlue(SamplerComparisonState s, floatN location, float compareValue [, intN offset])"),
            new("GatherCmpAlpha", 2, "float4 GatherCmpAlpha(SamplerComparisonState s, floatN location, float compareValue [, intN offset])"),
        };

        private static readonly BuiltinMember[] TextureMsMembers =
        {
            new("Load", 2, "Load(intN location, int sampleIndex [, intN offset])"),
            new("GetSamplePosition", 2, "float2 GetSamplePosition(int sampleIndex)"),
            new("GetDimensions", 2, "void GetDimensions(out uint width, out uint height, [out uint elements,] out uint numberOfSamples)"),
        };

        private static readonly BuiltinMember[] RwTextureMembers =
        {
            new("Load", 2, "Load(intN location)"),
            new("GetDimensions", 2, "void GetDimensions(...)"),
        };

        private static readonly BuiltinMember[] FeedbackTextureMembers =
        {
            new("WriteSamplerFeedback", 2, "void WriteSamplerFeedback(Texture2D t, SamplerState s, float2 location [, float clamp])"),
            new("WriteSamplerFeedbackBias", 2, "void WriteSamplerFeedbackBias(Texture2D t, SamplerState s, float2 location, float bias [, float clamp])"),
            new("WriteSamplerFeedbackGrad", 2, "void WriteSamplerFeedbackGrad(Texture2D t, SamplerState s, float2 location, float2 ddx, float2 ddy [, float clamp])"),
            new("WriteSamplerFeedbackLevel", 2, "void WriteSamplerFeedbackLevel(Texture2D t, SamplerState s, float2 location, float lod)"),
        };

        private static readonly BuiltinMember[] SubpassInputMembers =
        {
            new("SubpassLoad", 2, "float4 SubpassLoad()"),
        };

        private static readonly BuiltinMember[] ReadOnlyBufferMembers =
        {
            new("Load", 2, "Load(int location)"),
            new("GetDimensions", 2, "void GetDimensions(out uint numStructs, out uint stride)"),
        };

        private static readonly BuiltinMember[] RwStructuredBufferMembers =
        {
            new("Load", 2, "Load(int location)"),
            new("GetDimensions", 2, "void GetDimensions(out uint numStructs, out uint stride)"),
            new("IncrementCounter", 2, "uint IncrementCounter()"),
            new("DecrementCounter", 2, "uint DecrementCounter()"),
        };

        private static readonly BuiltinMember[] AppendBufferMembers =
        {
            new("Append", 2, "void Append(T value)"),
            new("GetDimensions", 2, "void GetDimensions(out uint numStructs, out uint stride)"),
        };

        private static readonly BuiltinMember[] ConsumeBufferMembers =
        {
            new("Consume", 2, "T Consume()"),
            new("GetDimensions", 2, "void GetDimensions(out uint numStructs, out uint stride)"),
        };

        private static readonly BuiltinMember[] ByteAddressBufferMembers =
        {
            new("Load", 2, "uint Load(uint address)"),
            new("Load2", 2, "uint2 Load2(uint address)"),
            new("Load3", 2, "uint3 Load3(uint address)"),
            new("Load4", 2, "uint4 Load4(uint address)"),
            new("GetDimensions", 2, "void GetDimensions(out uint dim)"),
        };

        private static readonly BuiltinMember[] RwByteAddressBufferMembers =
        {
            new("Load", 2, "uint Load(uint address)"),
            new("Load2", 2, "uint2 Load2(uint address)"),
            new("Load3", 2, "uint3 Load3(uint address)"),
            new("Load4", 2, "uint4 Load4(uint address)"),
            new("Store", 2, "void Store(uint address, uint value)"),
            new("Store2", 2, "void Store2(uint address, uint2 value)"),
            new("Store3", 2, "void Store3(uint address, uint3 value)"),
            new("Store4", 2, "void Store4(uint address, uint4 value)"),
            new("GetDimensions", 2, "void GetDimensions(out uint dim)"),
            new("InterlockedAdd", 2, "void InterlockedAdd(uint dest, uint value [, out uint originalValue])"),
            new("InterlockedAnd", 2, "void InterlockedAnd(uint dest, uint value [, out uint originalValue])"),
            new("InterlockedCompareExchange", 2, "void InterlockedCompareExchange(uint dest, uint compareValue, uint value, out uint originalValue)"),
            new("InterlockedCompareStore", 2, "void InterlockedCompareStore(uint dest, uint compareValue, uint value)"),
            new("InterlockedExchange", 2, "void InterlockedExchange(uint dest, uint value, out uint originalValue)"),
            new("InterlockedMax", 2, "void InterlockedMax(uint dest, uint value [, out uint originalValue])"),
            new("InterlockedMin", 2, "void InterlockedMin(uint dest, uint value [, out uint originalValue])"),
            new("InterlockedOr", 2, "void InterlockedOr(uint dest, uint value [, out uint originalValue])"),
            new("InterlockedXor", 2, "void InterlockedXor(uint dest, uint value [, out uint originalValue])"),
        };

        private static readonly BuiltinMember[] StreamMembers =
        {
            new("Append", 2, "void Append(T value)"),
            new("RestartStrip", 2, "void RestartStrip()"),
        };

        private static readonly BuiltinMember[] RayDescMembers =
        {
            new("Origin", 5, "float3 Origin"),
            new("TMin", 5, "float TMin"),
            new("Direction", 5, "float3 Direction"),
            new("TMax", 5, "float TMax"),
        };

        private static readonly BuiltinMember[] BuiltInTriangleIntersectionAttributesMembers =
        {
            new("barycentrics", 5, "float2 barycentrics"),
        };

        private static readonly BuiltinMember[] RayQueryMembers =
        {
            new("TraceRayInline", 2, "void TraceRayInline(RaytracingAccelerationStructure accelerationStructure, uint rayFlags, uint instanceInclusionMask, RayDesc ray)"),
            new("Proceed", 2, "bool Proceed()"),
            new("Abort", 2, "void Abort()"),
            new("CommittedStatus", 2, "uint CommittedStatus()"),
            new("CandidateType", 2, "uint CandidateType()"),
            new("CandidateProceduralPrimitiveNonOpaque", 2, "bool CandidateProceduralPrimitiveNonOpaque()"),
            new("CommitNonOpaqueTriangleHit", 2, "void CommitNonOpaqueTriangleHit()"),
            new("CommitProceduralPrimitiveHit", 2, "void CommitProceduralPrimitiveHit(float t)"),
            new("RayFlags", 2, "uint RayFlags()"),
            new("WorldRayOrigin", 2, "float3 WorldRayOrigin()"),
            new("WorldRayDirection", 2, "float3 WorldRayDirection()"),
            new("RayTMin", 2, "float RayTMin()"),
            new("CandidateTriangleRayT", 2, "float CandidateTriangleRayT()"),
            new("CommittedRayT", 2, "float CommittedRayT()"),
            new("CandidateInstanceIndex", 2, "uint CandidateInstanceIndex()"),
            new("CandidateInstanceID", 2, "uint CandidateInstanceID()"),
            new("CandidateInstanceContributionToHitGroupIndex", 2, "uint CandidateInstanceContributionToHitGroupIndex()"),
            new("CandidateGeometryIndex", 2, "uint CandidateGeometryIndex()"),
            new("CandidatePrimitiveIndex", 2, "uint CandidatePrimitiveIndex()"),
            new("CandidateObjectRayOrigin", 2, "float3 CandidateObjectRayOrigin()"),
            new("CandidateObjectRayDirection", 2, "float3 CandidateObjectRayDirection()"),
            new("CandidateObjectToWorld3x4", 2, "float3x4 CandidateObjectToWorld3x4()"),
            new("CandidateObjectToWorld4x3", 2, "float4x3 CandidateObjectToWorld4x3()"),
            new("CandidateWorldToObject3x4", 2, "float3x4 CandidateWorldToObject3x4()"),
            new("CandidateWorldToObject4x3", 2, "float4x3 CandidateWorldToObject4x3()"),
            new("CandidateTriangleBarycentrics", 2, "float2 CandidateTriangleBarycentrics()"),
            new("CandidateTriangleFrontFace", 2, "bool CandidateTriangleFrontFace()"),
            new("CommittedInstanceIndex", 2, "uint CommittedInstanceIndex()"),
            new("CommittedInstanceID", 2, "uint CommittedInstanceID()"),
            new("CommittedInstanceContributionToHitGroupIndex", 2, "uint CommittedInstanceContributionToHitGroupIndex()"),
            new("CommittedGeometryIndex", 2, "uint CommittedGeometryIndex()"),
            new("CommittedPrimitiveIndex", 2, "uint CommittedPrimitiveIndex()"),
            new("CommittedObjectRayOrigin", 2, "float3 CommittedObjectRayOrigin()"),
            new("CommittedObjectRayDirection", 2, "float3 CommittedObjectRayDirection()"),
            new("CommittedObjectToWorld3x4", 2, "float3x4 CommittedObjectToWorld3x4()"),
            new("CommittedObjectToWorld4x3", 2, "float4x3 CommittedObjectToWorld4x3()"),
            new("CommittedWorldToObject3x4", 2, "float3x4 CommittedWorldToObject3x4()"),
            new("CommittedWorldToObject4x3", 2, "float4x3 CommittedWorldToObject4x3()"),
            new("CommittedTriangleBarycentrics", 2, "float2 CommittedTriangleBarycentrics()"),
            new("CommittedTriangleFrontFace", 2, "bool CommittedTriangleFrontFace()"),
        };

        private static readonly Dictionary<string, BuiltinMember[]> ObjectMembers = BuildObjectMembers();

        private static Dictionary<string, BuiltinMember[]> BuildObjectMembers()
        {
            var map = new Dictionary<string, BuiltinMember[]>(StringComparer.Ordinal);
            var tex1d = Concat(SampledTextureCommon, TextureLoadMember);
            var tex2d = Concat(SampledTextureCommon, TextureLoadMember, TextureGatherMembers);
            var texCube = Concat(SampledTextureCommon, TextureGatherMembers);

            map["Texture1D"] = tex1d;
            map["Texture1DArray"] = tex1d;
            map["Texture2D"] = tex2d;
            map["Texture2DArray"] = tex2d;
            map["Texture3D"] = tex1d;
            map["TextureCube"] = texCube;
            map["TextureCubeArray"] = texCube;
            map["Texture2DMS"] = TextureMsMembers;
            map["Texture2DMSArray"] = TextureMsMembers;

            map["RWTexture1D"] = RwTextureMembers;
            map["RWTexture1DArray"] = RwTextureMembers;
            map["RWTexture2D"] = RwTextureMembers;
            map["RWTexture2DArray"] = RwTextureMembers;
            map["RWTexture3D"] = RwTextureMembers;

            map["FeedbackTexture2D"] = FeedbackTextureMembers;
            map["FeedbackTexture2DArray"] = FeedbackTextureMembers;
            map["SubpassInput"] = SubpassInputMembers;
            map["SubpassInputMS"] = SubpassInputMembers;

            map["Buffer"] = ReadOnlyBufferMembers;
            map["RWBuffer"] = ReadOnlyBufferMembers;
            map["StructuredBuffer"] = ReadOnlyBufferMembers;
            map["RWStructuredBuffer"] = RwStructuredBufferMembers;
            map["AppendStructuredBuffer"] = AppendBufferMembers;
            map["ConsumeStructuredBuffer"] = ConsumeBufferMembers;
            map["ByteAddressBuffer"] = ByteAddressBufferMembers;
            map["RWByteAddressBuffer"] = RwByteAddressBufferMembers;

            map["PointStream"] = StreamMembers;
            map["LineStream"] = StreamMembers;
            map["TriangleStream"] = StreamMembers;

            map["RayDesc"] = RayDescMembers;
            map["BuiltInTriangleIntersectionAttributes"] = BuiltInTriangleIntersectionAttributesMembers;
            map["RayQuery"] = RayQueryMembers;

            return map;
        }

        private static BuiltinMember[] Concat(params BuiltinMember[][] groups)
        {
            int total = 0;
            foreach (var g in groups) { total += g.Length; }
            var result = new BuiltinMember[total];
            int idx = 0;
            foreach (var g in groups)
            {
                Array.Copy(g, 0, result, idx, g.Length);
                idx += g.Length;
            }
            return result;
        }

        internal static bool IsBuiltinScalar(string typeName)
        {
            if (string.IsNullOrEmpty(typeName)) { return false; }
            foreach (string s in BuiltinScalars)
            {
                if (string.Equals(typeName, s, StringComparison.Ordinal)) { return true; }
            }
            return false;
        }

        internal static bool IsBuiltinNumericType(string typeName)
            => IsBuiltinScalar(typeName) || TryParseVectorType(typeName, out _, out _) || TryParseMatrixType(typeName, out _, out _, out _);

        internal static bool TryParseVectorType(string typeName, out string scalar, out int width)
        {
            scalar = "";
            width = 0;
            if (string.IsNullOrEmpty(typeName)) { return false; }
            string trimmed = typeName.Trim();

            // vector<float, 3>
            if (trimmed.StartsWith("vector<", StringComparison.Ordinal) && trimmed.EndsWith(">", StringComparison.Ordinal))
            {
                string inner = trimmed.Substring(7, trimmed.Length - 8);
                int comma = inner.IndexOf(',');
                if (comma > 0)
                {
                    string elem = inner.Substring(0, comma).Trim();
                    string dimStr = inner.Substring(comma + 1).Trim();
                    if (IsBuiltinScalar(elem) && dimStr.Length == 1 && dimStr[0] is >= '1' and <= '4')
                    {
                        scalar = elem;
                        width = dimStr[0] - '0';
                        return true;
                    }
                }
                return false;
            }

            foreach (string s in BuiltinScalars)
            {
                if (trimmed.Length == s.Length + 1 && trimmed.StartsWith(s, StringComparison.Ordinal))
                {
                    int w = trimmed[^1] - '0';
                    if (w is >= 1 and <= 4)
                    {
                        scalar = s;
                        width = w;
                        return true;
                    }
                }
            }
            return false;
        }

        internal static bool TryParseMatrixType(string typeName, out string scalar, out int rows, out int cols)
        {
            scalar = "";
            rows = 0;
            cols = 0;
            if (string.IsNullOrEmpty(typeName)) { return false; }
            string trimmed = typeName.Trim();

            // matrix<float, 4, 4>
            if (trimmed.StartsWith("matrix<", StringComparison.Ordinal) && trimmed.EndsWith(">", StringComparison.Ordinal))
            {
                string inner = trimmed.Substring(7, trimmed.Length - 8);
                string[] parts = inner.Split(',');
                if (parts.Length == 3)
                {
                    string elem = parts[0].Trim();
                    string rStr = parts[1].Trim();
                    string cStr = parts[2].Trim();
                    if (IsBuiltinScalar(elem) && rStr.Length == 1 && cStr.Length == 1 &&
                        rStr[0] is >= '1' and <= '4' && cStr[0] is >= '1' and <= '4')
                    {
                        scalar = elem;
                        rows = rStr[0] - '0';
                        cols = cStr[0] - '0';
                        return true;
                    }
                }
                return false;
            }

            foreach (string s in BuiltinScalars)
            {
                if (trimmed.Length == s.Length + 3 && trimmed.StartsWith(s, StringComparison.Ordinal) && trimmed[s.Length + 1] == 'x')
                {
                    int r = trimmed[s.Length] - '0';
                    int c = trimmed[s.Length + 2] - '0';
                    if (r is >= 1 and <= 4 && c is >= 1 and <= 4)
                    {
                        scalar = s;
                        rows = r;
                        cols = c;
                        return true;
                    }
                }
            }
            return false;
        }

        /// <summary>
        /// Validates an HLSL matrix element swizzle: 1..4 components of either 0-based _mRC
        /// or 1-based _RC (never mixed), with indices in bounds for rows x cols.
        /// </summary>
        internal static int MatrixSelectionCount(string text, int rows, int cols)
        {
            if (string.IsNullOrEmpty(text) || text[0] != '_') { return 0; }
            int pos = 0;
            int count = 0;
            bool? zeroBased = null;
            while (pos < text.Length)
            {
                if (count >= 4 || text[pos] != '_') { return 0; }
                if (pos + 3 < text.Length && text[pos + 1] == 'm')
                {
                    if (zeroBased == false) { return 0; }
                    zeroBased = true;
                    int r = text[pos + 2] - '0';
                    int c = text[pos + 3] - '0';
                    if (r < 0 || r >= rows || c < 0 || c >= cols) { return 0; }
                    pos += 4;
                    count++;
                }
                else if (pos + 2 < text.Length && text[pos + 1] is >= '1' and <= '4' && text[pos + 2] is >= '1' and <= '4')
                {
                    if (zeroBased == true) { return 0; }
                    zeroBased = false;
                    int r = text[pos + 1] - '0';
                    int c = text[pos + 2] - '0';
                    if (r < 1 || r > rows || c < 1 || c > cols) { return 0; }
                    pos += 3;
                    count++;
                }
                else
                {
                    return 0;
                }
            }
            return count;
        }

        internal static int VectorSwizzleCount(string text, int width)
        {
            if (string.IsNullOrEmpty(text) || text.Length > 4) { return 0; }
            string? alphabet = null;
            foreach (char c in text)
            {
                string? current = null;
                foreach (string alpha in SwizzleAlphabets)
                {
                    if (alpha.IndexOf(c) >= 0) { current = alpha; break; }
                }
                if (current == null || (alphabet != null && alphabet != current) || current.IndexOf(c) >= width)
                {
                    return 0;
                }
                alphabet = current;
            }
            return text.Length;
        }

        internal static string? DescribeElementSelection(string typeName, string selection)
        {
            if (TryParseVectorType(typeName, out string vScalar, out int width) &&
                VectorSwizzleCount(selection, width) > 0)
            {
                return typeName + "." + selection + " -> " + (selection.Length == 1 ? vScalar : vScalar + selection.Length);
            }
            if (TryParseMatrixType(typeName, out string mScalar, out int rows, out int cols))
            {
                int count = MatrixSelectionCount(selection, rows, cols);
                if (count > 0)
                {
                    return typeName + "." + selection + " -> " + (count == 1 ? mScalar : mScalar + count);
                }
            }
            return null;
        }

        internal static bool TryProjectMemberType(string receiverType, string memberName, out string projectedType)
        {
            projectedType = "";
            if (string.IsNullOrEmpty(receiverType) || string.IsNullOrEmpty(memberName)) { return false; }

            if (TryParseVectorType(receiverType, out string vScalar, out int width))
            {
                int len = VectorSwizzleCount(memberName, width);
                if (len > 0)
                {
                    projectedType = len == 1 ? vScalar : vScalar + len;
                    return true;
                }
                return false;
            }

            if (TryParseMatrixType(receiverType, out string mScalar, out int rows, out int cols))
            {
                int count = MatrixSelectionCount(memberName, rows, cols);
                if (count > 0)
                {
                    projectedType = count == 1 ? mScalar : mScalar + count;
                    return true;
                }
                return false;
            }

            string baseName = StripGenericArgs(receiverType);
            if (ObjectMembers.TryGetValue(baseName, out var members))
            {
                foreach (var m in members)
                {
                    if (m.Kind == 5 && string.Equals(m.Name, memberName, StringComparison.Ordinal))
                    {
                        int sp = m.Detail.IndexOf(' ');
                        if (sp > 0)
                        {
                            projectedType = m.Detail.Substring(0, sp);
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        internal static bool TryProjectIndexType(string receiverType, out string elementType)
        {
            elementType = "";
            if (string.IsNullOrEmpty(receiverType)) { return false; }
            string trimmed = receiverType.Trim();

            if (trimmed.EndsWith("[]", StringComparison.Ordinal))
            {
                elementType = trimmed.Substring(0, trimmed.Length - 2).Trim();
                return elementType.Length > 0;
            }

            if (TryParseMatrixType(trimmed, out string mScalar, out _, out int cols))
            {
                elementType = cols == 1 ? mScalar : mScalar + cols;
                return true;
            }

            if (TryParseVectorType(trimmed, out string vScalar, out _))
            {
                elementType = vScalar;
                return true;
            }

            // Generic containers like StructuredBuffer<MyData>, RWTexture2D<float4>, InputPatch<Vertex, 3>
            int lt = trimmed.IndexOf('<');
            int gt = trimmed.LastIndexOf('>');
            if (lt > 0 && gt > lt)
            {
                string outer = trimmed.Substring(0, lt).Trim();
                if (outer is "StructuredBuffer" or "RWStructuredBuffer" or "Buffer" or "RWBuffer"
                    or "RWTexture1D" or "RWTexture1DArray" or "RWTexture2D" or "RWTexture2DArray" or "RWTexture3D"
                    or "Texture1D" or "Texture1DArray" or "Texture2D" or "Texture2DArray" or "Texture2DMS" or "Texture2DMSArray" or "Texture3D"
                    or "InputPatch" or "OutputPatch")
                {
                    string inner = trimmed.Substring(lt + 1, gt - lt - 1).Trim();
                    int comma = inner.IndexOf(',');
                    if (comma > 0) { inner = inner.Substring(0, comma).Trim(); }
                    if (inner.Length > 0)
                    {
                        elementType = inner;
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>
        /// Attempts to produce member completions for a built-in HLSL/Unity type.
        /// Returns null if the type is not a recognized built-in type (e.g. a user struct).
        /// Returns an empty CompletionList if the type IS a built-in type but no members match (e.g. scalar float or invalid swizzle prefix).
        /// </summary>
        internal static CompletionList? TryComplete(string typeName, string prefix)
        {
            if (string.IsNullOrEmpty(typeName)) { return null; }
            string trimmed = typeName.Trim();

            if (TryParseVectorType(trimmed, out string vScalar, out int width))
            {
                return CompleteVector(trimmed, vScalar, width, prefix);
            }

            if (TryParseMatrixType(trimmed, out string mScalar, out int rows, out int cols))
            {
                return CompleteMatrix(trimmed, mScalar, rows, cols, prefix);
            }

            string baseName = StripGenericArgs(trimmed);
            if (ObjectMembers.TryGetValue(baseName, out var members))
            {
                var items = new List<CompletionItem>();
                foreach (var m in members)
                {
                    if (string.IsNullOrEmpty(prefix) || MatchesMemberPrefix(m.Name, prefix))
                    {
                        items.Add(new CompletionItem
                        {
                            Label = m.Name,
                            Kind = m.Kind,
                            Detail = m.Detail
                        });
                    }
                }
                return new CompletionList { IsIncomplete = false, Items = items };
            }

            if (IsBuiltinScalar(baseName) || baseName is "void" or "SamplerState" or "SamplerComparisonState"
                or "sampler" or "sampler1D" or "sampler2D" or "sampler3D" or "samplerCUBE"
                or "RaytracingAccelerationStructure" or "ConstantBuffer")
            {
                return new CompletionList { IsIncomplete = false };
            }

            return null;
        }

        private static CompletionList CompleteVector(string typeName, string scalar, int width, string prefix)
        {
            var items = new List<CompletionItem>();
            var seen = new HashSet<string>(StringComparer.Ordinal);

            void AddSwizzle(string swizzle)
            {
                if (!seen.Add(swizzle)) { return; }
                string resultType = swizzle.Length == 1 ? scalar : scalar + swizzle.Length;
                items.Add(new CompletionItem
                {
                    Label = swizzle,
                    Kind = 5,
                    Detail = typeName + "." + swizzle + " -> " + resultType
                });
            }

            if (string.IsNullOrEmpty(prefix))
            {
                // Single components + common combinations (concise, no combinatorial explosion).
                string xyzw = "xyzw".Substring(0, width);
                string rgba = "rgba".Substring(0, width);

                foreach (char c in xyzw) { AddSwizzle(c.ToString()); }
                if (width >= 2) { AddSwizzle("xy"); }
                if (width >= 3) { AddSwizzle("xz"); AddSwizzle("yz"); AddSwizzle("xyz"); }
                if (width >= 4) { AddSwizzle("zw"); AddSwizzle("xyzw"); }

                foreach (char c in rgba) { AddSwizzle(c.ToString()); }
                if (width >= 2) { AddSwizzle("rg"); }
                if (width >= 3) { AddSwizzle("rgb"); }
                if (width >= 4) { AddSwizzle("rgba"); }

                return new CompletionList { IsIncomplete = true, Items = items };
            }

            // Explicit prefix: validate against a single swizzle alphabet and dynamically expand valid continuations.
            if (VectorSwizzleCount(prefix, width) == 0)
            {
                return new CompletionList { IsIncomplete = false };
            }

            string alphabet = "xyzw".Contains(prefix[0]) ? "xyzw"
                : "rgba".Contains(prefix[0]) ? "rgba"
                : "stpq";
            string allowed = alphabet.Substring(0, width);

            AddSwizzle(prefix);

            if (prefix.Length < 4)
            {
                foreach (char c in allowed)
                {
                    AddSwizzle(prefix + c);
                }
            }

            if (prefix.Length == 1 && width >= 3)
            {
                if (prefix == "x") { AddSwizzle("xyz"); if (width == 4) { AddSwizzle("xyzw"); } }
                else if (prefix == "y" && width == 4) { AddSwizzle("yzw"); }
                else if (prefix == "r") { AddSwizzle("rgb"); if (width == 4) { AddSwizzle("rgba"); } }
                else if (prefix == "g" && width == 4) { AddSwizzle("gba"); }
                else if (prefix == "s") { AddSwizzle("stp"); if (width == 4) { AddSwizzle("stpq"); } }
            }
            else if (prefix.Length == 2 && width == 4)
            {
                if (prefix == "xy") { AddSwizzle("xyzw"); }
                else if (prefix == "rg") { AddSwizzle("rgba"); }
                else if (prefix == "st") { AddSwizzle("stpq"); }
            }

            return new CompletionList { IsIncomplete = prefix.Length < 4, Items = items };
        }

        private static CompletionList CompleteMatrix(string typeName, string scalar, int rows, int cols, string prefix)
        {
            var items = new List<CompletionItem>();
            var seen = new HashSet<string>(StringComparer.Ordinal);

            void AddMatrixMember(string member, int components)
            {
                if (!seen.Add(member)) { return; }
                string resultType = components == 1 ? scalar : scalar + components;
                items.Add(new CompletionItem
                {
                    Label = member,
                    Kind = 5,
                    Detail = typeName + "." + member + " -> " + resultType
                });
            }

            if (string.IsNullOrEmpty(prefix))
            {
                for (int r = 0; r < rows; r++)
                {
                    for (int c = 0; c < cols; c++)
                    {
                        AddMatrixMember($"_m{r}{c}", 1);
                    }
                }
                for (int r = 1; r <= rows; r++)
                {
                    for (int c = 1; c <= cols; c++)
                    {
                        AddMatrixMember($"_{r}{c}", 1);
                    }
                }
                return new CompletionList { IsIncomplete = true, Items = items };
            }

            if (prefix[0] != '_')
            {
                return new CompletionList { IsIncomplete = false };
            }

            // First try matching single elements (e.g. "_", "_m", "_m0", "_1", "_m03").
            for (int r = 0; r < rows; r++)
            {
                for (int c = 0; c < cols; c++)
                {
                    string m = $"_m{r}{c}";
                    if (m.StartsWith(prefix, StringComparison.Ordinal)) { AddMatrixMember(m, 1); }
                }
            }
            for (int r = 1; r <= rows; r++)
            {
                for (int c = 1; c <= cols; c++)
                {
                    string m = $"_{r}{c}";
                    if (m.StartsWith(prefix, StringComparison.Ordinal)) { AddMatrixMember(m, 1); }
                }
            }

            // Also support multi-component chained matrix swizzles like _m00_m11 or _11_22 (up to 4 components).
            int completeCount = MatrixSelectionCount(prefix, rows, cols);
            if (completeCount > 0)
            {
                AddMatrixMember(prefix, completeCount);
                if (completeCount < 4)
                {
                    bool zeroBased = prefix.Length >= 2 && prefix[1] == 'm';
                    if (zeroBased)
                    {
                        for (int r = 0; r < rows; r++)
                        {
                            for (int c = 0; c < cols; c++)
                            {
                                AddMatrixMember($"{prefix}_m{r}{c}", completeCount + 1);
                            }
                        }
                    }
                    else
                    {
                        for (int r = 1; r <= rows; r++)
                        {
                            for (int c = 1; c <= cols; c++)
                            {
                                AddMatrixMember($"{prefix}_{r}{c}", completeCount + 1);
                            }
                        }
                    }
                }
                return new CompletionList { IsIncomplete = completeCount < 4, Items = items };
            }

            // Partial trailing component after a valid prefix: e.g. "_m00_", "_m00_m", "_m00_m1", "_11_", "_11_2"
            int lastUnderscore = prefix.LastIndexOf('_');
            if (lastUnderscore > 0)
            {
                string head = prefix.Substring(0, lastUnderscore);
                string tail = prefix.Substring(lastUnderscore);
                int headCount = MatrixSelectionCount(head, rows, cols);
                if (headCount is >= 1 and < 4)
                {
                    bool zeroBased = head.Length >= 2 && head[1] == 'm';
                    if (zeroBased)
                    {
                        for (int r = 0; r < rows; r++)
                        {
                            for (int c = 0; c < cols; c++)
                            {
                                string next = $"_m{r}{c}";
                                if (next.StartsWith(tail, StringComparison.Ordinal))
                                {
                                    AddMatrixMember(head + next, headCount + 1);
                                }
                            }
                        }
                    }
                    else
                    {
                        for (int r = 1; r <= rows; r++)
                        {
                            for (int c = 1; c <= cols; c++)
                            {
                                string next = $"_{r}{c}";
                                if (next.StartsWith(tail, StringComparison.Ordinal))
                                {
                                    AddMatrixMember(head + next, headCount + 1);
                                }
                            }
                        }
                    }
                    return new CompletionList { IsIncomplete = headCount + 1 < 4, Items = items };
                }
            }

            return new CompletionList { IsIncomplete = items.Count > 0, Items = items };
        }

        internal static string StripGenericArgs(string typeName)
        {
            int lt = typeName.IndexOf('<');
            return lt > 0 ? typeName.Substring(0, lt).Trim() : typeName.Trim();
        }

        private static bool MatchesMemberPrefix(string label, string prefix)
        {
            if (label.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) { return true; }
            int pi = 0;
            for (int li = 0; li < label.Length && pi < prefix.Length; li++)
            {
                if (char.ToLowerInvariant(label[li]) == char.ToLowerInvariant(prefix[pi])) { pi++; }
            }
            return pi == prefix.Length;
        }
    }
}
