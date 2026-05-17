# 02 — P0 核心智能体验

> 对应 `implementation-plan.md` → Phase 1.2 ~ 1.5  
> 目标：补全、悬停提示、签名帮助三大核心功能可用  
> 前提：Phase 1.1 基础工程框架已完成 ✅

---

## 前置阅读

- [x] `implementation-plan.md` — Phase 1.2 ~ 1.5 设计
- [ ] `../vscode-unitylabshader-docs/code-completion.md` — 补全排序算法 + 上下文感知
- [ ] `../vscode-unitylabshader-docs/hover-provider.md` — 悬停多层查找 + Markdown 格式
- [ ] `../shader-language-server-docs/data-layer.md` — .def 格式解析模式（供参考，我们将用 JSON 替代）
- [ ] `../shader-language-server-docs/handlers.md` — CompletionHandler / HoverHandler / SignatureHelpHandler 参考实现

---

## 执行顺序

```
DA1 → DA4 → DA2 → DA3 → CP1 → (CP2 ∥ CP3 ∥ CP4) → INT
 模型   转换   数据   数据层   解析    三个Handler并行    集成
```

每个任务组的编号反映的是逻辑分组，文档按推荐执行顺序排列。

---

## 任务清单

---

### DA1: 数据模型定义

> 定义所有内建数据使用的 C# 模型类。这是后续所有任务的前置依赖——JSON 反序列化、IDataProvider 接口、以及各 Handler 都基于这些模型。

- [x] **DA1.1** 创建 `Server/shaderlab-ls/Models/` 目录及基础模型类
  - `FunctionInfo` — 函数名、重载签名列表（多行 Synopsis 拆分为 `string[] Signatures`）、描述、类别
  - `VariableInfo` — 变量名、类型（如 `float4x4`）、描述
  - `MacroInfo` — 宏名、Synopsis（用法示例）、描述
  - `DataTypeInfo` — 类型名称（如 `float3`、`sampler2D`）
  - `KeywordInfo` — 关键字名、关键字类别（Block / NonBlock / Special）、描述
  - `PragmaInfo` — Pragma 指令名、描述
  - `PropertyTypeInfo` — Properties 块属性类型名（如 `2D`、`Color`）

- [x] **DA1.2** 补充辅助模型
  - `CompletionCandidate` — 被 CompletionHandler 使用的统一候选结构（`Label`、`Kind`、`Detail`、`Documentation`、`SortScore`）

---

### DA4: .def → JSON 转换工具（一次性脚本）

> 参考项目的 8 个 `.def` 文件格式特殊（`{% ... %$ Name = {...} $% ... %}`），需要一个转换脚本。
> 产出物是 DA2 的 JSON 文件。如果数据量不大或格式简单，也可以手动编写 JSON 跳过此工具。

- [x] **DA4.1** 创建 C# 控制台项目 `tools/DefToJson/`
  - 或使用 C# Script（`dotnet-script`）或手动转换
  - 读取 `.def` 文件 → 正则匹配 `{% ... %}` section → 正则匹配 `%$ key = { value } $%` 键值对
  - 按 DA1 定义的模型结构输出对应 JSON 文件到 `Server/shaderlab-ls/Data/`

- [x] **DA4.2** 运行转换工具，验证产出的 JSON 文件
  - 可被 `System.Text.Json` 正确反序列化为 DA1 模型
  - 数据量与 `.def` 源一致

---

### DA2: JSON 数据文件创建

> 将参考项目中的 8 个 `.def` 文件，结合 VSCode 插件的更完整数据，转换为 JSON 格式，放入 `Server/shaderlab-ls/Data/`。
> 参考项目 `.def` 数据量统计见 `shader-language-server-docs/project-structure.md` 的表格。

- [x] **DA2.1** 创建 `Data/hlsl_functions.json`
  - 来源：`HLSL_CG_functions.def`（2637 行，~100+ 函数，含完整重载）
  - 格式：`[{ "name": "abs", "signatures": ["float abs(float a)", ...], "description": "..." }]`
  - 数据量：约 100+ 函数，每个函数有 12~15 个重载变体

- [x] **DA2.2** 创建 `Data/hlsl_datatypes.json`
  - 来源：`HLSL_CG_datatype.def`（94 行，~85 种类型）
  - 格式：`{ "types": [ "float4x4", "sampler2D", ... ] }`

- [x] **DA2.3** 创建 `Data/hlsl_keywords.json`
  - 来源：`HLSL_CG_Keywords.def`（359 行，按 Block/NonBlock/Special 分组）
  - 格式：`{ "keywords": [{ "name": "if", "type": "Block" }, ...] }`
  - 数据量：Block 12 + NonBlock ~58 + Special ~220

- [x] **DA2.4** 创建 `Data/unity_variables.json`
  - 来源：`Unity3D_values.def`（223 行，~40 个变量，数据严重不完整）
  - **扩充**：参考 VSCode 插件 `unityGlobals.ts` 中的更完整变量列表（50+ 个，含 `_Time`, `_SinTime`, `_WorldSpaceCameraPos` 等）
  - 格式：`[{ "name": "_WorldSpaceCameraPos", "type": "float3", "description": "..." }]`

- [x] **DA2.5** 创建 `Data/unity_functions.json`
  - 来源：`Unity3D_functions.def`（仅 1 个函数 `UnpackNormal`，数据极不完整）
  - **扩充**：参考 VSCode 插件 `unityGlobals.ts` 中的 100+ 函数（`UnityObjectToClipPos`, `UnityWorldSpaceViewDir`, `UnpackNormal` 等，含多参数签名、返回类型、描述）
  - 格式：同 hlsl_functions.json

- [x] **DA2.6** 创建 `Data/unity_macros.json`
  - 来源：`Unity3D_macros.def`（322 行，~50 个宏）
  - 格式：`[{ "name": "UNITY_PASS_FORWARDBASE", "synopsis": "...", "description": "..." }]`

- [x] **DA2.7** 创建 `Data/unity_keywords.json` (ShaderLab 关键字)
  - 来源：`Unity3D_keywords.def`（421 行，~70 个 Unity ShaderLab 关键字）
  - 格式：`[{ "name": "Shader", "description": "..." }]`

- [x] **DA2.8** 创建 `Data/urp_functions.json`（URP 专有函数）
  - 来源：VSCode 插件 `urpGlobals.ts`
  - 内容：`GetMainLight`, `TransformObjectToHClip`, `SAMPLE_TEXTURE2D` 等 URP 专用函数/宏

- [x] **DA2.9** 创建 `Data/pragma_keywords.json`（Pragma 指令列表）
  - 来源：VSCode 插件 `unityGlobals.ts` 中的 `pragmaDirectives`
  - 内容：`vertex`, `fragment`, `surface`, `multi_compile`, `shader_feature`, `target`, `only_renderers` 等

- [x] **DA2.10** 创建 `Data/shaderlab_property_types.json`（Properties 块属性类型）
  - 内容：`Int`, `Float`, `Range`, `Color`, `Vector`, `2D`, `3D`, `Cube`, `CubeArray`

---

### DA3: 数据层架构

> 设计 IDataProvider 接口、实现 StaticBuiltinData（从 EmbeddedResource 加载 JSON），以及 DataService 协调器。
> 依赖 DA1（模型）+ DA2（JSON 文件）。

- [x] **DA3.1** 定义 `IDataProvider` 接口
  - 路径：`Server/shaderlab-ls/Services/IDataProvider.cs`
  - 成员：
    - `IReadOnlyDictionary<string, FunctionInfo> GetFunctions()`
    - `IReadOnlyDictionary<string, VariableInfo> GetVariables()`
    - `IReadOnlyDictionary<string, MacroInfo> GetMacros()`
    - `IReadOnlyDictionary<string, DataTypeInfo> GetDataTypes()`
    - `IReadOnlyDictionary<string, KeywordInfo> GetKeywords()`
    - `IReadOnlyDictionary<string, PragmaInfo> GetPragmas()`
    - `IReadOnlyList<PropertyTypeInfo> GetPropertyTypes()`

- [x] **DA3.2** 实现 `StaticBuiltinData` — 从 JSON EmbeddedResource 加载
  - 路径：`Server/shaderlab-ls/Services/StaticBuiltinData.cs`
  - 实现 `IDataProvider` 接口
  - 构造函数中加载所有 10 个 JSON 文件（DA2.1~DA2.10）
  - 使用 `Assembly.GetExecutingAssembly().GetManifestResourceStream()`
  - 每个 JSON 文件反序列化后构建 `Dictionary<string, T>` 用于 O(1) 查找
  - 加载失败 → 记录日志 + 抛出（内建数据是必须的）

- [x] **DA3.3** 实现 `DataService` — 分层数据源协调器
  - 路径：`Server/shaderlab-ls/Services/DataService.cs`
  - 持有 `StaticBuiltinData`（始终加载）+ 可选的动态数据源（Phase 2）
  - 公共方法：
    - `GetAllCompletions(ServerOptions)` — 按配置开关过滤并合并所有补全候选
    - `LookupFunction(string name)` / `LookupVariable(string name)` / `LookupMacro(string name)` / `LookupKeyword(string name)`
    - `LookupPragma(string name)` / `GetPropertyTypes()`
  - 在 `ConfigureServices` 中注册为 Singleton：`services.AddSingleton<DataService>()`

---

### CP1: 基础解析能力 (SymbolParser)

> Completion 和 Hover 需要基础的上下文感知能力：检测当前在哪个 ShaderLab 块中、识别光标处单词。
> 依赖 DA3（通过 DataService 获取文档缓冲）。

- [x] **CP1.1** 实现 `SymbolParser` — 行级上下文检测
  - 路径：`Server/shaderlab-ls/Parsers/SymbolParser.cs`
  - `IsPragmaLine(string line)` → 当前行是否以 `#pragma` 开头
  - `IsIncludeLine(string line)` → 当前行是否以 `#include` 开头
  - `IsInsideProperties(text, position)` → 光标是否在 `Properties { ... }` 块内
  - `IsInsideCgProgram(text, position)` → 光标是否在 `CGPROGRAM ... ENDCG` 块内
  - `IsInsideHlslBlock(text, position)` → 是否在 HLSL/CG 代码块中（CGPROGRAM 内或 .hlsl/.cg 文件）
  - `GetMemberAccessObject(line, position)` → 如 `View.xxx` 返回 `"View"` 和 dot 位置
  - `GetCurrentWord(text, position)` → 获取光标处的完整单词
  - 注：Block 块匹配用简单的栈计数（计数 `{` 和 `}`），不引入完整 AST

- [x] **CP1.2** 实现 `SymbolParser` — 文档级扫描
  - `ScanFunctions(text)` → 匹配 `\w+\s+\w+\s*\([^)]*\)\s*\{` 模式返回函数名列表
  - `ScanVariables(text)` → 匹配 `\w+\s+\w+\s*;` 模式的变量声明
  - `ScanStructs(text)` → 匹配 `struct \w+` 的结构体定义
  - 用于文档内符号补全和悬停的最后层级回退

---

### CP2: 代码补全 (CompletionHandler)  ⟐ 可并行

> 参考：VSCode 插件 `completionProvider.ts`，算法 spec 见 `vscode-unitylabshader-docs/code-completion.md`

- [x] **CP2.1** 实现 `CompletionHandler` 骨架
  - 路径：`Server/shaderlab-ls/Handlers/CompletionHandler.cs`
  - 继承 `CompletionHandlerBase`（OmniSharp）
  - 构造函数注入：`ILogger<CompletionHandler>`, `DataService`, `BufferService`, `Workspace`
  - 注册触发字符：`.`（成员访问补全）
  - 在 `Program.Configure()` 中注册：`.WithHandler<CompletionHandler>()`

- [x] **CP2.2** 实现上下文检测逻辑
  - `DetectContext(documentUri, position)` → 返回 `CompletionContext` 枚举/结构
  - 上下文类型：
    - `PragmaLine` — `#pragma ` 之后
    - `IncludeLine` — `#include ` 之后
    - `PropertiesBlock` — Properties 块内
    - `MemberAccess` — `xxx.` 之后
    - `General` — 通用代码区
  - 通过 `BufferService` 获取已缓冲的文档文本，调用 `SymbolParser` 做块检测

- [x] **CP2.3** 实现候选收集逻辑
  - `CollectCandidates(context, prefix, options)` → `List<CompletionCandidate>`
  - 按上下文过滤：
    - Pragma 行 → 仅 Pragma 指令（`DataService.LookupPragma`）
    - Properties 块 → 额外属性类型（`DataService.GetPropertyTypes()`）
    - 通用 → HLSL 内置 + Unity 内置 + URP 内置 + ShaderLab 关键字 + 数据类型
  - 按 `ServerOptions.Completion` 开关过滤（Basic/Unity/Urp/Word）

- [x] **CP2.4** 实现匹配排序算法 `CalculateMatchScore`
  - 移植 VSCode 插件的排序逻辑
  - 优先级（sortKey 格式 `{score}_{length}_{name}`）：
    ```
    00_: 完全匹配（大小写一致）
    01_: 完全匹配（忽略大小写）
    10_: 前缀匹配（大小写一致）
    20_: 前缀匹配（忽略大小写）
    30_: 驼峰匹配（如 gmp → GetMaterialParameter）
    40_: 包含匹配（出现位置越靠前越优先）
    50_: 无输入时默认排序
    ```
  - `IsCamelCaseMatch(name, prefix)` — 驼峰匹配实现：检查 prefix 字符是否按顺序匹配 name 中的大写字母/下划线后字符

- [x] **CP2.5** 实现去重逻辑
  - `HashSet<string> added` 跟踪已添加的 Label
  - 同名符号仅保留最高 sortScore 的候选

- [x] **CP2.6** 生成 LSP CompletionList
  - 将 `CompletionCandidate` 映射为 `CompletionItem`
  - 设置 `Kind`（Function=3, Variable=6, Keyword=14, Struct=22 等）
  - 设置 `Detail`（签名或类型信息）
  - 设置 `Documentation`（MarkupContent，Markdown 格式）
  - 设置 `SortText`（排序键）
  - 设置 `InsertText` / `TextEdit`（必要时带 Snippet 占位符）

- [x] **CP2.7** 注释屏蔽
  - 调用 `Utilities.IsCommentLine()` 和 `Utilities.IsInBlockComment()`
  - 在注释中返回空 `CompletionList`

---

### CP3: 悬停提示 (HoverHandler)  ⟐ 可并行

> 参考：VSCode 插件 `hoverProvider.ts`

- [x] **CP3.1** 实现 `HoverHandler` 骨架
  - 路径：`Server/shaderlab-ls/Handlers/HoverHandler.cs`
  - 继承 `HoverHandlerBase`（OmniSharp）
  - 构造函数注入：`ILogger<HoverHandler>`, `DataService`, `BufferService`, `SymbolParser`
  - 在 `Program.Configure()` 中注册：`.WithHandler<HoverHandler>()`

- [x] **CP3.2** 实现多层查找逻辑
  - 优先级（从高到低）：
    1. **注释/字符串检测** → 在注释/字符串中不显示
    2. **`#pragma` 行** → 显示 pragma 指令说明（`DataService.LookupPragma`）
    3. **Unity 内置** → 从 `DataService.LookupVariable/Function/Macro()` O(1) 查找
    4. **URP 内置** → 同上（通过 DataService 按 category 区分）
    5. **HLSL 内置** → 从 DataService 查找
    6. **文档内符号** → 通过 `SymbolParser.ScanFunctions/Variables()` 查找

- [x] **CP3.3** 实现 Markdown 文档生成
  - 函数悬停：
    ```markdown
    *(Unity Transform)* **UnityObjectToClipPos**
    将物体空间坐标转换到裁剪空间
    **参数**:
    - `float3` **pos**: 物体空间位置
    **返回**: `float4` 裁剪空间坐标
    ```
  - 变量悬停：
    ```markdown
    *(Unity)* `float3` **_WorldSpaceCameraPos**
    相机在世界空间的位置
    ```
  - 使用 `MarkupContent` (Kind=Markdown) 返回

- [x] **CP3.4** 实现注释/字符串检测
  - 使用 `Utilities.IsCommentLine()` 和 `Utilities.IsInBlockComment()`
  - 在注释中返回 `null`

---

### CP4: 签名帮助 (SignatureHelpHandler)  ⟐ 可并行

> 触发字符：`(`, `,`

- [x] **CP4.1** 实现 `SignatureHelpHandler` 骨架
  - 路径：`Server/shaderlab-ls/Handlers/SignatureHelpHandler.cs`
  - 继承 `SignatureHelpHandlerBase`（OmniSharp）
  - 构造函数注入：`ILogger<SignatureHelpHandler>`, `DataService`, `BufferService`
  - 触发字符：`(` 和 `,`
  - 在 `Program.Configure()` 中注册：`.WithHandler<SignatureHelpHandler>()`

- [x] **CP4.2** 实现参数位置检测 `ReadArguments`
  - 从光标向前扫描文本
  - 统计 `(` 和 `)` 的配对深度（跳过字符串内容）
  - 统计 `,` 的数量（仅在当前配对层级 deep=1 时计入）
  - 返回当前在函数的第几个参数位（0-indexed）

- [x] **CP4.3** 实现函数名提取 `ReadIdent`
  - 在参数检测的基础上，继续向前扫描
  - 跳过空白、找到函数名起始位置
  - 提取完整函数名

- [x] **CP4.4** 实现重载签名匹配
  - 在 `DataService` 中查找函数名
  - 获取该函数的所有重载签名（如 `abs` 有 12 个变体）
  - 返回所有重载的 `SignatureInformation` 列表

- [x] **CP4.5** 生成 LSP SignatureHelp 响应
  - `Signatures`：所有匹配的重载变体
  - `ActiveSignature`：0（默认第一个）
  - `ActiveParameter`：当前参数位置（0-indexed）

---

### INT: 集成与测试

> 所有 Handler 开发完成后，统一注册、编译验证、LSP 客户端手动测试。

- [x] **INT.1** 在 `Program.Configure()` 中注册三个 Handler
  - `.WithHandler<CompletionHandler>()`
  - `.WithHandler<HoverHandler>()`
  - `.WithHandler<SignatureHelpHandler>()`

- [x] **INT.2** 编译验证
  - `dotnet build` → 0 错误 0 警告

- [x] **INT.3** 自包含发布验证
  - `dotnet publish -c Release -r win-x64`
  - 确认二进制正常启动

- [x] **INT.4** LSP 客户端手动验证
  - 补全：输入函数名前缀 → 弹出补全列表，含 HLSL/Unity/URP 函数
  - 悬停：K 键悬停内置函数 → 显示 Markdown 文档
  - 签名帮助：输入 `max(` → 显示重载签名，输入 `,` → 切换活动参数
  - 上下文感知：`#pragma ` 后只显示 pragma 指令；Properties 块显示属性类型

---

## 依赖关系图

```
DA1 (模型定义)
  │
  ├── DA4 (转换工具: .def → JSON)
  │     │
  │     └── DA2 (JSON 数据文件)
  │           │
  │           └── DA3 (数据层: IDataProvider + StaticBuiltinData + DataService)
  │                 │
  │                 ├── CP1 (SymbolParser: 上下文检测)
  │                 │     │
  │                 │     ├── CP2 (CompletionHandler) ──────────┐
  │                 │     ├── CP3 (HoverHandler) ───────────────┤ ⟐ 可并行
  │                 │     └── CP4 (SignatureHelpHandler) ────────┤
  │                 │                                            │
  │                 └──────────────────────────────────── INT (集成注册 + 测试)
```

> **串行路径**：DA1 → DA4 → DA2 → DA3 → CP1  
> **并行区**：CP2 ∥ CP3 ∥ CP4 可在 CP1 完成后同时开发  
> **收尾**：INT 在所有 Handler 完成后执行

---

## 完成标准

| 检查项 | 状态 |
|--------|:--:|
| 10 个 JSON 数据文件创建完毕、格式正确 | ☐ |
| `StaticBuiltinData` 能从 EmbeddedResource 正确加载所有数据 | ☐ |
| `DataService` DI 注册，`dotnet run` 启动时自动加载数据 | ☐ |
| `dotnet build` 0 错误 0 警告（含三个新 Handler） | ☐ |
| 补全功能：输入前缀 → 匹配列表（含排序、去重、上下文过滤） | ☐ |
| 悬停功能：悬停内置函数/变量 → Markdown 文档显示 | ☐ |
| 签名帮助：`func(` → 显示重载签名，`,` → 切换参数 | ☐ |
| `dotnet publish -c Release -r win-x64` 二进制正常启动 | ☐ |

---

## 下一步

完成后进入 **Phase 2: 导航与分析**（对应 `implementation-plan.md` → Phase 2）：
- 转到定义 / 查找引用 / 重命名 / 文档符号 / 工作区符号 / 语义分析 / 代码格式化