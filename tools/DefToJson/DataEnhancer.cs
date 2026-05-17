using System.Text.Json;

namespace DefToJson;

/// <summary>
/// DA2: Enhances JSON data files with richer data from the VSCode plugin reference.
/// Merges .def-derived data with unityGlobals.ts and urpGlobals.ts content.
/// </summary>
internal static class DataEnhancer
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static void EnhanceAll(string outDir)
    {
        Console.WriteLine("\n=== DA2: Enhancing JSON data with VSCode plugin data ===\n");
        EnhanceUnityVariables(outDir);
        EnhanceUnityFunctions(outDir);
        EnhanceUnityMacros(outDir);
        EnhanceUnityKeywords(outDir);
        CreateUrpData(outDir);
        CreatePragmaKeywords(outDir);
        EnhancePropertyTypes(outDir);
        Console.WriteLine("\nDA2 enhancement complete.");
    }

    // ─── DA2.4: Unity variables (merge .def + VSCode plugin) ──────────

    private static void EnhanceUnityVariables(string outDir)
    {
        Console.Write("Enhancing unity_variables.json ... ");
        var existing = LoadJson<List<Dictionary<string, string>>>(outDir, "unity_variables.json") ?? [];

        // VSCode plugin variable data (55 entries, richer descriptions)
        var pluginVars = new (string name, string type, string desc)[]
        {
            ("UNITY_MATRIX_MVP", "float4x4", "当前模型视图投影矩阵"),
            ("UNITY_MATRIX_MV", "float4x4", "当前模型视图矩阵"),
            ("UNITY_MATRIX_V", "float4x4", "当前视图矩阵"),
            ("UNITY_MATRIX_P", "float4x4", "当前投影矩阵"),
            ("UNITY_MATRIX_VP", "float4x4", "当前视图投影矩阵"),
            ("UNITY_MATRIX_T_MV", "float4x4", "模型视图矩阵的转置"),
            ("UNITY_MATRIX_IT_MV", "float4x4", "模型视图矩阵的逆转置（用于法线变换）"),
            ("UNITY_MATRIX_M", "float4x4", "当前模型矩阵"),
            ("UNITY_MATRIX_I_M", "float4x4", "当前模型矩阵的逆矩阵"),
            ("UNITY_MATRIX_I_V", "float4x4", "当前视图矩阵的逆矩阵"),
            ("unity_ObjectToWorld", "float4x4", "模型空间到世界空间的变换矩阵"),
            ("unity_WorldToObject", "float4x4", "世界空间到模型空间的变换矩阵"),
            ("unity_MatrixVP", "float4x4", "视图投影矩阵"),
            ("unity_MatrixV", "float4x4", "视图矩阵"),
            ("unity_MatrixInvV", "float4x4", "视图矩阵的逆矩阵"),
            ("_WorldSpaceCameraPos", "float3", "相机的世界空间位置"),
            ("_ProjectionParams", "float4", "投影参数: x=1.0/-1.0, y=near, z=far, w=1/far"),
            ("_ScreenParams", "float4", "屏幕参数: x=width, y=height, z=1+1/width, w=1+1/height"),
            ("_ZBufferParams", "float4", "Z缓冲参数，用于线性化深度"),
            ("unity_OrthoParams", "float4", "正交相机参数: x=width, y=height, z=unused, w=1(正交)/0(透视)"),
            ("unity_CameraProjection", "float4x4", "相机投影矩阵"),
            ("unity_CameraInvProjection", "float4x4", "相机投影矩阵的逆矩阵"),
            ("unity_CameraWorldClipPlanes", "float4[6]", "相机的世界空间裁剪平面"),
            ("_Time", "float4", "时间变量: (t/20, t, t*2, t*3)"),
            ("_SinTime", "float4", "sin(时间): (t/8, t/4, t/2, t)"),
            ("_CosTime", "float4", "cos(时间): (t/8, t/4, t/2, t)"),
            ("unity_DeltaTime", "float4", "增量时间: (dt, 1/dt, smoothDt, 1/smoothDt)"),
            ("_WorldSpaceLightPos0", "float4", "主光源的世界空间位置/方向（w=0为方向光，w=1为点光源）"),
            ("_LightPositionRange", "float4", "光源位置和范围"),
            ("_LightColor0", "fixed4", "主光源颜色"),
            ("unity_4LightPosX0", "float4", "前4个非重要点光源的X坐标"),
            ("unity_4LightPosY0", "float4", "前4个非重要点光源的Y坐标"),
            ("unity_4LightPosZ0", "float4", "前4个非重要点光源的Z坐标"),
            ("unity_4LightAtten0", "float4", "前4个非重要点光源的衰减"),
            ("unity_LightColor", "half4[4]", "前4个非重要点光源的颜色"),
            ("unity_WorldToShadow", "float4x4[4]", "世界空间到阴影空间的变换矩阵"),
            ("_LightShadowData", "float4", "阴影数据"),
            ("unity_ShadowFadeCenterAndType", "float4", "阴影淡出中心和类型"),
            ("unity_AmbientSky", "fixed4", "天空环境光颜色"),
            ("unity_AmbientEquator", "fixed4", "赤道环境光颜色"),
            ("unity_AmbientGround", "fixed4", "地面环境光颜色"),
            ("UNITY_LIGHTMODEL_AMBIENT", "fixed4", "环境光颜色（旧版）"),
            ("unity_SHAr", "half4", "球谐系数 Ar"),
            ("unity_SHAg", "half4", "球谐系数 Ag"),
            ("unity_SHAb", "half4", "球谐系数 Ab"),
            ("unity_SHBr", "half4", "球谐系数 Br"),
            ("unity_SHBg", "half4", "球谐系数 Bg"),
            ("unity_SHBb", "half4", "球谐系数 Bb"),
            ("unity_SHC", "half4", "球谐系数 C"),
            ("unity_FogColor", "fixed4", "雾颜色"),
            ("unity_FogParams", "float4", "雾参数: (density/sqrt(ln(2)), density/ln(2), -1/(end-start), end/(end-start))"),
            ("unity_Lightmap", "sampler2D", "光照贴图"),
            ("unity_LightmapST", "float4", "光照贴图的缩放和偏移"),
            ("unity_DynamicLightmap", "sampler2D", "动态光照贴图"),
            ("unity_DynamicLightmapST", "float4", "动态光照贴图的缩放和偏移"),
        };

        // Deduplicate merge: existing entries from .def + plugin entries
        var merged = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in existing)
        {
            if (e.TryGetValue("name", out var n) && n.Length > 0)
                merged[n] = e;
        }
        foreach (var (name, type, desc) in pluginVars)
        {
            merged[name] = new Dictionary<string, string>
            {
                ["name"] = name, ["type"] = type, ["description"] = desc, ["category"] = "Unity"
            };
        }

        // Also add the .def entries that describe category differently
        foreach (var e in existing)
        {
            if (e.TryGetValue("name", out var n) && n.Length > 0 && !merged.ContainsKey(n))
                merged[n] = e;
        }

        SaveJson(outDir, "unity_variables.json", merged.Values.ToList());
        Console.WriteLine($"{merged.Count} variables written.");
    }

    // ─── DA2.5: Unity functions (replace with VSCode plugin data) ─────

    private static void EnhanceUnityFunctions(string outDir)
    {
        Console.Write("Enhancing unity_functions.json ... ");

        // VSCode plugin: 31 Unity built-in functions with full parameter docs
        var functions = new List<Dictionary<string, object>>();

        AddFunc(functions, "UnityObjectToClipPos",
            "float4 UnityObjectToClipPos(float3 pos)",
            "将顶点从模型空间变换到裁剪空间", "Transform");
        AddFunc(functions, "UnityObjectToViewPos",
            "float3 UnityObjectToViewPos(float3 pos)",
            "将顶点从模型空间变换到视图空间", "Transform");
        AddFunc(functions, "UnityWorldToClipPos",
            "float4 UnityWorldToClipPos(float3 pos)",
            "将顶点从世界空间变换到裁剪空间", "Transform");
        AddFunc(functions, "UnityViewToClipPos",
            "float4 UnityViewToClipPos(float3 pos)",
            "将顶点从视图空间变换到裁剪空间", "Transform");
        AddFunc(functions, "UnityObjectToWorldNormal",
            "float3 UnityObjectToWorldNormal(float3 norm)",
            "将法线从模型空间变换到世界空间", "Transform");
        AddFunc(functions, "UnityObjectToWorldDir",
            "float3 UnityObjectToWorldDir(float3 dir)",
            "将方向向量从模型空间变换到世界空间", "Transform");
        AddFunc(functions, "UnityWorldToObjectDir",
            "float3 UnityWorldToObjectDir(float3 dir)",
            "将方向向量从世界空间变换到模型空间", "Transform");
        AddFunc(functions, "UnityWorldSpaceViewDir",
            "float3 UnityWorldSpaceViewDir(float4 worldPos)",
            "计算从顶点到相机的世界空间方向（未归一化）", "Transform");
        AddFunc(functions, "UnityWorldSpaceLightDir",
            "float3 UnityWorldSpaceLightDir(float4 worldPos)",
            "计算从顶点到光源的世界空间方向（未归一化）", "Transform");
        AddFunc(functions, "ObjSpaceViewDir",
            "float3 ObjSpaceViewDir(float4 v)",
            "计算从顶点到相机的模型空间方向", "Transform");
        AddFunc(functions, "ObjSpaceLightDir",
            "float3 ObjSpaceLightDir(float4 v)",
            "计算从顶点到光源的模型空间方向", "Transform");
        AddFunc(functions, "ComputeScreenPos",
            "float4 ComputeScreenPos(float4 pos)",
            "计算屏幕空间位置（用于屏幕空间效果）", "Screen");
        AddFunc(functions, "ComputeGrabScreenPos",
            "float4 ComputeGrabScreenPos(float4 pos)",
            "计算抓取纹理的屏幕坐标", "Screen");
        AddFunc(functions, "LinearEyeDepth",
            "float LinearEyeDepth(float z)",
            "将深度缓冲值转换为线性视图空间深度", "Depth");
        AddFunc(functions, "Linear01Depth",
            "float Linear01Depth(float z)",
            "将深度缓冲值转换为0-1范围的线性深度", "Depth");
        AddFunc(functions, "COMPUTE_EYEDEPTH",
            "float COMPUTE_EYEDEPTH(float4 pos)",
            "计算视图空间深度（宏）", "Depth");
        AddFunc(functions, "DECODE_EYEDEPTH",
            "float DECODE_EYEDEPTH(float z)",
            "解码视图空间深度（宏）", "Depth");
        AddFunc(functions, "Shade4PointLights",
            "float3 Shade4PointLights(...)",
            "计算4个点光源的光照", "Lighting");
        AddFunc(functions, "ShadeSH9",
            "half3 ShadeSH9(half4 normal)",
            "使用球谐函数计算环境光照", "Lighting");
        AddFunc(functions, "ShadeSH3Order",
            "half3 ShadeSH3Order(half4 normal)",
            "使用3阶球谐函数计算环境光照", "Lighting");
        AddFunc(functions, "ShadeVertexLights",
            "float3 ShadeVertexLights(float4 vertex, float3 normal)",
            "在顶点着色器中计算顶点光照", "Lighting");
        AddFunc(functions, "tex2D",
            "half4 tex2D(sampler2D s, float2 uv)",
            "2D纹理采样", "Texture");
        AddFunc(functions, "tex2Dlod",
            "half4 tex2Dlod(sampler2D s, float4 uv)",
            "2D纹理采样（指定LOD级别）", "Texture");
        AddFunc(functions, "tex2Dproj",
            "half4 tex2Dproj(sampler2D s, float4 uv)",
            "2D纹理投影采样", "Texture");
        AddFunc(functions, "texCUBE",
            "half4 texCUBE(samplerCUBE s, float3 dir)",
            "立方体纹理采样", "Texture");
        AddFunc(functions, "GammaToLinearSpace",
            "half3 GammaToLinearSpace(half3 sRGB)",
            "将颜色从 Gamma 空间转换到线性空间", "Color");
        AddFunc(functions, "LinearToGammaSpace",
            "half3 LinearToGammaSpace(half3 linRGB)",
            "将颜色从线性空间转换到 Gamma 空间", "Color");
        AddFunc(functions, "UnpackNormal",
            "half3 UnpackNormal(half4 packednormal)",
            "从法线贴图解码法线", "Normal");
        AddFunc(functions, "UnpackNormalWithScale",
            "half3 UnpackNormalWithScale(half4 packednormal, half scale)",
            "从法线贴图解码法线并应用缩放", "Normal");
        AddFunc(functions, "DecodeHDR",
            "half3 DecodeHDR(half4 data, half4 decodeInstructions)",
            "解码HDR颜色数据", "Color");
        AddFunc(functions, "EncodeFloatRGBA",
            "float4 EncodeFloatRGBA(float v)",
            "将浮点数编码为RGBA", "Color");
        AddFunc(functions, "DecodeFloatRGBA",
            "float DecodeFloatRGBA(float4 enc)",
            "从RGBA解码浮点数", "Color");
        AddFunc(functions, "DecodeFloatRG",
            "float DecodeFloatRG(float2 enc)",
            "从RG解码浮点数", "Color");
        AddFunc(functions, "EncodeFloatRG",
            "float2 EncodeFloatRG(float v)",
            "将浮点数编码为RG", "Color");

        SaveJson(outDir, "unity_functions.json", functions);
        Console.WriteLine($"{functions.Count} functions written.");
    }

    private static void AddFunc(List<Dictionary<string, object>> list,
        string name, string signature, string desc, string category)
    {
        list.Add(new Dictionary<string, object>
        {
            ["name"] = name,
            ["signatures"] = new[] { signature },
            ["description"] = desc,
            ["category"] = "Unity"
        });
    }

    // ─── DA2.6: Unity macros (merge .def + VSCode plugin) ─────────────

    private static void EnhanceUnityMacros(string outDir)
    {
        Console.Write("Enhancing unity_macros.json ... ");
        var existing = LoadJson<List<Dictionary<string, string>>>(outDir, "unity_macros.json") ?? [];

        // Plugin macros with richer descriptions
        var pluginMacros = new (string name, string desc, string usage, string cat)[]
        {
            ("TRANSFORM_TEX", "应用纹理的缩放和偏移", "TRANSFORM_TEX(uv, _MainTex)", "Texture"),
            ("SAMPLE_TEXTURE2D", "SRP兼容的2D纹理采样", "SAMPLE_TEXTURE2D(tex, sampler, uv)", "Texture"),
            ("SAMPLE_TEXTURE2D_LOD", "SRP兼容的2D纹理LOD采样", "SAMPLE_TEXTURE2D_LOD(tex, sampler, uv, lod)", "Texture"),
            ("SAMPLE_TEXTURECUBE", "SRP兼容的立方体纹理采样", "SAMPLE_TEXTURECUBE(tex, sampler, dir)", "Texture"),
            ("SAMPLE_TEXTURE3D", "SRP兼容的3D纹理采样", "SAMPLE_TEXTURE3D(tex, sampler, uvw)", "Texture"),
            ("UNITY_DECLARE_TEX2D", "声明2D纹理", "UNITY_DECLARE_TEX2D(_MainTex)", "Texture"),
            ("UNITY_DECLARE_TEX2D_NOSAMPLER", "声明不带采样器的2D纹理", "UNITY_DECLARE_TEX2D_NOSAMPLER(_MainTex)", "Texture"),
            ("UNITY_DECLARE_TEXCUBE", "声明立方体纹理", "UNITY_DECLARE_TEXCUBE(_CubeMap)", "Texture"),
            ("UNITY_SAMPLE_TEX2D", "Unity兼容的2D纹理采样", "UNITY_SAMPLE_TEX2D(_MainTex, uv)", "Texture"),
            ("UNITY_SAMPLE_TEX2D_SAMPLER", "使用指定采样器的2D纹理采样", "UNITY_SAMPLE_TEX2D_SAMPLER(_MainTex, sampler_MainTex, uv)", "Texture"),
            ("UNITY_FOG_COORDS", "声明雾效坐标", "UNITY_FOG_COORDS(1)", "Fog"),
            ("UNITY_TRANSFER_FOG", "传递雾效数据", "UNITY_TRANSFER_FOG(o, o.vertex)", "Fog"),
            ("UNITY_APPLY_FOG", "应用雾效", "UNITY_APPLY_FOG(i.fogCoord, col)", "Fog"),
            ("SHADOW_COORDS", "声明阴影坐标", "SHADOW_COORDS(1)", "Shadow"),
            ("TRANSFER_SHADOW", "传递阴影数据", "TRANSFER_SHADOW(o)", "Shadow"),
            ("SHADOW_ATTENUATION", "获取阴影衰减", "SHADOW_ATTENUATION(i)", "Shadow"),
            ("UNITY_SHADOW_COORDS", "声明Unity阴影坐标", "UNITY_SHADOW_COORDS(1)", "Shadow"),
            ("UNITY_TRANSFER_SHADOW", "传递Unity阴影数据", "UNITY_TRANSFER_SHADOW(o, v.texcoord)", "Shadow"),
            ("UNITY_SHADOW_ATTENUATION", "获取Unity阴影衰减", "UNITY_SHADOW_ATTENUATION(i, worldPos)", "Shadow"),
            ("UNITY_LIGHT_ATTENUATION", "获取光照衰减（包含阴影）", "UNITY_LIGHT_ATTENUATION(atten, i, worldPos)", "Shadow"),
            ("UNITY_VERTEX_INPUT_INSTANCE_ID", "声明顶点实例ID", "UNITY_VERTEX_INPUT_INSTANCE_ID", "Instancing"),
            ("UNITY_VERTEX_OUTPUT_STEREO", "声明立体渲染输出", "UNITY_VERTEX_OUTPUT_STEREO", "Instancing"),
            ("UNITY_SETUP_INSTANCE_ID", "设置实例ID", "UNITY_SETUP_INSTANCE_ID(v)", "Instancing"),
            ("UNITY_TRANSFER_INSTANCE_ID", "传递实例ID", "UNITY_TRANSFER_INSTANCE_ID(v, o)", "Instancing"),
            ("UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX", "设置立体眼睛索引", "UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i)", "Instancing"),
            ("UNITY_INITIALIZE_OUTPUT", "初始化输出结构", "UNITY_INITIALIZE_OUTPUT(v2f, o)", "Instancing"),
            ("UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO", "初始化立体渲染输出", "UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o)", "Instancing"),
        };

        var merged = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in existing)
        {
            if (e.TryGetValue("name", out var n) && n.Length > 0)
                merged[n] = e;
        }
        foreach (var (name, desc, usage, cat) in pluginMacros)
        {
            merged[name] = new Dictionary<string, string>
            {
                ["name"] = name,
                ["synopsis"] = usage,
                ["description"] = desc,
                ["category"] = "Unity"
            };
        }

        SaveJson(outDir, "unity_macros.json", merged.Values.ToList());
        Console.WriteLine($"{merged.Count} macros written.");
    }

    // ─── DA2.7: Unity/ShaderLab keywords (merge .def + VSCode plugin) ─

    private static void EnhanceUnityKeywords(string outDir)
    {
        Console.Write("Enhancing unity_keywords.json ... ");
        var existing = LoadJson<List<Dictionary<string, string>>>(outDir, "unity_keywords.json") ?? [];

        // Plugin ShaderLab keywords (richer with snippets)
        var pluginKeywords = new (string name, string desc, string snippet)[]
        {
            ("Shader", "Shader 声明", "Shader \"${1:Custom/MyShader}\" {\n\t$0\n}"),
            ("Properties", "属性块", "Properties {\n\t$0\n}"),
            ("SubShader", "子着色器", "SubShader {\n\tTags { ${1:\"RenderType\"=\"Opaque\"} }\n\t$0\n}"),
            ("Pass", "渲染通道", "Pass {\n\t$0\n}"),
            ("Category", "类别", "Category {\n\t$0\n}"),
            ("CGPROGRAM", "CG程序块开始", "CGPROGRAM\n$0\nENDCG"),
            ("ENDCG", "CG程序块结束", ""),
            ("CGINCLUDE", "CG包含块开始", "CGINCLUDE\n$0\nENDCG"),
            ("HLSLPROGRAM", "HLSL程序块开始", "HLSLPROGRAM\n$0\nENDHLSL"),
            ("ENDHLSL", "HLSL程序块结束", ""),
            ("HLSLINCLUDE", "HLSL包含块开始", "HLSLINCLUDE\n$0\nENDHLSL"),
            ("Blend", "混合模式", "Blend ${1:SrcAlpha} ${2:OneMinusSrcAlpha}"),
            ("BlendOp", "混合操作", "BlendOp ${1:Add}"),
            ("Cull", "剔除模式", "Cull ${1|Off,Front,Back|}"),
            ("ZWrite", "深度写入", "ZWrite ${1|On,Off|}"),
            ("ZTest", "深度测试", "ZTest ${1|LEqual,Less,Greater,GEqual,Equal,NotEqual,Always|}"),
            ("ColorMask", "颜色遮罩", "ColorMask ${1|RGBA,RGB,A,0|}"),
            ("Offset", "深度偏移", "Offset ${1:-1}, ${2:-1}"),
            ("Stencil", "模板测试", "Stencil {\n\tRef ${1:1}\n\tComp ${2:Always}\n\tPass ${3:Replace}\n}"),
            ("Tags", "标签块", "Tags { ${1:\"RenderType\"=\"${2:Opaque}\"} }"),
            ("LOD", "细节层次", "LOD ${1:200}"),
            ("FallBack", "回退着色器", "FallBack \"${1:Diffuse}\""),
            ("CustomEditor", "自定义编辑器", "CustomEditor \"${1:MyShaderEditor}\""),
            ("UsePass", "使用其他Shader的Pass", "UsePass \"${1:Legacy Shaders/VertexLit/SHADOWCASTER}\""),
            ("GrabPass", "抓取屏幕内容", "GrabPass { \"${1:_GrabTexture}\" }"),
        };

        var merged = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in existing)
        {
            if (e.TryGetValue("name", out var n) && n.Length > 0)
                merged[n] = e;
        }
        foreach (var (name, desc, snippet) in pluginKeywords)
        {
            merged[name] = new Dictionary<string, string>
            {
                ["name"] = name,
                ["description"] = desc,
                ["category"] = "ShaderLab"
            };
        }

        SaveJson(outDir, "unity_keywords.json", merged.Values.ToList());
        Console.WriteLine($"{merged.Count} ShaderLab keywords written.");
    }

    // ─── DA2.8: URP functions ─────────────────────────────────────────

    private static void CreateUrpData(string outDir)
    {
        Console.Write("Creating urp_functions.json ... ");

        var functions = new List<Dictionary<string, object>>();

        // URP Transform functions
        AddUrpFunc(functions, "TransformObjectToHClip",
            "float4 TransformObjectToHClip(float3 positionOS)",
            "将顶点从模型空间变换到齐次裁剪空间", "Transform");
        AddUrpFunc(functions, "TransformObjectToWorld",
            "float3 TransformObjectToWorld(float3 positionOS)",
            "将顶点从模型空间变换到世界空间", "Transform");
        AddUrpFunc(functions, "TransformWorldToHClip",
            "float4 TransformWorldToHClip(float3 positionWS)",
            "将顶点从世界空间变换到齐次裁剪空间", "Transform");
        AddUrpFunc(functions, "TransformWorldToView",
            "float3 TransformWorldToView(float3 positionWS)",
            "将顶点从世界空间变换到视图空间", "Transform");
        AddUrpFunc(functions, "TransformObjectToWorldNormal",
            "float3 TransformObjectToWorldNormal(float3 normalOS)",
            "将法线从模型空间变换到世界空间", "Transform");
        AddUrpFunc(functions, "TransformObjectToWorldDir",
            "float3 TransformObjectToWorldDir(float3 dirOS)",
            "将方向向量从模型空间变换到世界空间", "Transform");
        AddUrpFunc(functions, "TransformWorldToObjectDir",
            "float3 TransformWorldToObjectDir(float3 dirWS)",
            "将方向向量从世界空间变换到模型空间", "Transform");
        AddUrpFunc(functions, "TransformTangentToWorld",
            "real3 TransformTangentToWorld(real3 dirTS, real3x3 tangentToWorld)",
            "将方向从切线空间变换到世界空间", "Transform");
        AddUrpFunc(functions, "GetVertexPositionInputs",
            "VertexPositionInputs GetVertexPositionInputs(float3 positionOS)",
            "获取顶点位置输入结构体（包含各空间位置）", "Transform");
        AddUrpFunc(functions, "GetVertexNormalInputs",
            "VertexNormalInputs GetVertexNormalInputs(float3 normalOS, float4 tangentOS)",
            "获取顶点法线输入结构体", "Transform");

        // URP Lighting functions
        AddUrpFunc(functions, "GetMainLight",
            "Light GetMainLight()",
            "获取主光源信息", "Lighting");
        AddUrpFunc(functions, "GetAdditionalLightsCount",
            "int GetAdditionalLightsCount()",
            "获取附加光源数量", "Lighting");
        AddUrpFunc(functions, "GetAdditionalLight",
            "Light GetAdditionalLight(uint i, float3 positionWS)",
            "获取指定索引的附加光源", "Lighting");
        AddUrpFunc(functions, "LightingLambert",
            "half3 LightingLambert(half3 lightColor, half3 lightDir, half3 normal)",
            "Lambert 漫反射光照计算", "Lighting");
        AddUrpFunc(functions, "LightingSpecular",
            "half3 LightingSpecular(half3 lightColor, half3 lightDir, half3 normal, half3 viewDir, half4 specular, half smoothness)",
            "Blinn-Phong 高光计算", "Lighting");
        AddUrpFunc(functions, "UniversalFragmentPBR",
            "half4 UniversalFragmentPBR(InputData inputData, SurfaceData surfaceData)",
            "URP PBR 光照计算", "Lighting");
        AddUrpFunc(functions, "UniversalFragmentBlinnPhong",
            "half4 UniversalFragmentBlinnPhong(InputData inputData, SurfaceData surfaceData)",
            "URP Blinn-Phong 光照计算", "Lighting");

        // URP Shadow functions
        AddUrpFunc(functions, "GetShadowCoord",
            "float4 GetShadowCoord(VertexPositionInputs vertexInput)",
            "获取阴影坐标", "Shadow");
        AddUrpFunc(functions, "TransformWorldToShadowCoord",
            "float4 TransformWorldToShadowCoord(float3 positionWS)",
            "将世界空间位置变换到阴影坐标", "Shadow");
        AddUrpFunc(functions, "MainLightRealtimeShadow",
            "half MainLightRealtimeShadow(float4 shadowCoord)",
            "计算主光源实时阴影衰减", "Shadow");
        AddUrpFunc(functions, "AdditionalLightRealtimeShadow",
            "half AdditionalLightRealtimeShadow(int lightIndex, float3 positionWS)",
            "计算附加光源实时阴影衰减", "Shadow");

        // URP GI functions
        AddUrpFunc(functions, "SampleSH",
            "half3 SampleSH(half3 normalWS)",
            "采样球谐光照", "GI");
        AddUrpFunc(functions, "GlossyEnvironmentReflection",
            "half3 GlossyEnvironmentReflection(half3 reflectVector, half perceptualRoughness, half occlusion)",
            "采样光泽环境反射", "GI");
        AddUrpFunc(functions, "SampleLightmap",
            "half3 SampleLightmap(float2 lightmapUV, half3 normalWS)",
            "采样光照贴图", "GI");

        // URP Depth functions
        AddUrpFunc(functions, "LinearEyeDepth",
            "real LinearEyeDepth(real depth, float4 zBufferParam)",
            "将深度缓冲值转换为线性视图空间深度（URP版本）", "Depth");
        AddUrpFunc(functions, "Linear01Depth",
            "real Linear01Depth(real depth, float4 zBufferParam)",
            "将深度缓冲值转换为0-1范围的线性深度（URP版本）", "Depth");

        // URP Normal functions
        AddUrpFunc(functions, "UnpackNormal",
            "real3 UnpackNormal(real4 packedNormal)",
            "从法线贴图解压法线（URP版本）", "Normal");
        AddUrpFunc(functions, "UnpackNormalScale",
            "real3 UnpackNormalScale(real4 packedNormal, real scale)",
            "从法线贴图解压法线并应用缩放", "Normal");
        AddUrpFunc(functions, "NormalizeNormalPerPixel",
            "half3 NormalizeNormalPerPixel(half3 normalWS)",
            "逐像素归一化法线", "Normal");

        // URP Fog functions
        AddUrpFunc(functions, "ComputeFogFactor",
            "real ComputeFogFactor(float z)",
            "计算雾效因子", "Fog");
        AddUrpFunc(functions, "MixFog",
            "half3 MixFog(half3 fragColor, half fogFactor)",
            "混合雾效颜色", "Fog");

        SaveJson(outDir, "urp_functions.json", functions);
        Console.WriteLine($"{functions.Count} URP functions written.");
    }

    private static void AddUrpFunc(List<Dictionary<string, object>> list,
        string name, string signature, string desc, string category)
    {
        list.Add(new Dictionary<string, object>
        {
            ["name"] = name,
            ["signatures"] = new[] { signature },
            ["description"] = desc,
            ["category"] = "URP"
        });
    }

    // ─── DA2.9: Pragma keywords ───────────────────────────────────────

    private static void CreatePragmaKeywords(string outDir)
    {
        Console.Write("Creating pragma_keywords.json ... ");

        var pragmas = new (string name, string desc)[]
        {
            ("vertex", "指定顶点着色器函数（例: #pragma vertex vert）"),
            ("fragment", "指定片元着色器函数（例: #pragma fragment frag）"),
            ("geometry", "指定几何着色器函数（例: #pragma geometry geom）"),
            ("hull", "指定 Hull 着色器函数（例: #pragma hull hull）"),
            ("domain", "指定 Domain 着色器函数（例: #pragma domain domain）"),
            ("surface", "指定表面着色器函数（例: #pragma surface surf Standard fullforwardshadows）"),
            ("target", "指定着色器目标级别（例: #pragma target 3.0）"),
            ("multi_compile", "多编译变体-全局（例: #pragma multi_compile _ _KEYWORD_ON）"),
            ("multi_compile_local", "多编译变体-本地（例: #pragma multi_compile_local _ _KEYWORD_ON）"),
            ("shader_feature", "着色器特性-全局（例: #pragma shader_feature _NORMALMAP）"),
            ("shader_feature_local", "着色器特性-本地（例: #pragma shader_feature_local _NORMALMAP）"),
            ("multi_compile_fog", "雾效变体（例: #pragma multi_compile_fog）"),
            ("multi_compile_instancing", "GPU实例化变体（例: #pragma multi_compile_instancing）"),
            ("multi_compile_shadowcaster", "阴影投射变体（例: #pragma multi_compile_shadowcaster）"),
            ("multi_compile_fwdbase", "前向基础光照变体（例: #pragma multi_compile_fwdbase）"),
            ("multi_compile_fwdadd", "前向附加光照变体（例: #pragma multi_compile_fwdadd）"),
            ("multi_compile_fwdadd_fullshadows", "前向附加光照变体带阴影（例: #pragma multi_compile_fwdadd_fullshadows）"),
            ("only_renderers", "限制渲染器（例: #pragma only_renderers d3d11 vulkan metal）"),
            ("exclude_renderers", "排除渲染器（例: #pragma exclude_renderers gles）"),
            ("enable_d3d11_debug_symbols", "启用D3D11调试符号（例: #pragma enable_d3d11_debug_symbols）"),
            ("instancing_options", "GPU实例化选项（例: #pragma instancing_options assumeuniformscaling）"),
        };

        var list = pragmas.Select(p => new Dictionary<string, string>
        {
            ["name"] = p.name,
            ["description"] = p.desc
        }).ToList();

        SaveJson(outDir, "pragma_keywords.json", list);
        Console.WriteLine($"{list.Count} pragmas written.");
    }

    // ─── DA2.10: ShaderLab property types ──────────────────────────────

    private static void EnhancePropertyTypes(string outDir)
    {
        Console.Write("Enhancing shaderlab_property_types.json ... ");

        var types = new (string name, string desc)[]
        {
            ("2D", "2D纹理, 例: _MainTex (\"Texture\", 2D) = \"white\" {}"),
            ("3D", "3D纹理, 例: _Volume (\"Volume\", 3D) = \"\" {}"),
            ("Cube", "立方体贴图, 例: _Cube (\"Cubemap\", Cube) = \"_Skybox\" {}"),
            ("CubeArray", "立方体贴图数组, 例: _CubeArray (\"Cube Array\", CubeArray) = \"\" {}"),
            ("2DArray", "2D纹理数组, 例: _TexArray (\"Texture Array\", 2DArray) = \"\" {}"),
            ("Color", "颜色, 例: _Color (\"Color\", Color) = (1,1,1,1)"),
            ("Vector", "向量, 例: _Vector (\"Vector\", Vector) = (0,0,0,0)"),
            ("Float", "浮点数, 例: _Float (\"Float\", Float) = 1.0"),
            ("Int", "整数, 例: _Int (\"Int\", Int) = 1"),
            ("Integer", "整数（新版）, 例: _Integer (\"Integer\", Integer) = 1"),
            ("Range", "范围滑块, 例: _Range (\"Range\", Range(0, 1)) = 0.5"),
        };

        var list = types.Select(t => new Dictionary<string, string>
        {
            ["name"] = t.name,
            ["description"] = t.desc
        }).ToList();

        SaveJson(outDir, "shaderlab_property_types.json", list);
        Console.WriteLine($"{list.Count} property types written.");
    }

    // ─── Helpers ────────────────────────────────────────────────────────

    private static T? LoadJson<T>(string dir, string file) where T : class
    {
        var path = Path.Combine(dir, file);
        if (!File.Exists(path)) return null;
        var json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<T>(json, JsonOpts);
    }

    private static void SaveJson<T>(string dir, string file, T data)
    {
        var path = Path.Combine(dir, file);
        var json = JsonSerializer.Serialize(data, JsonOpts);
        File.WriteAllText(path, json);
    }
}