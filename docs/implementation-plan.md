# shaderlab-ls — ShaderLab Language Server 实现计划

**Legacy notice：** 本文档描述的是现有实现路线，已不再作为新增语义功能的开发基线。新的从零重写架构、阶段任务和验收标准请参见 [v2 从零重写开发计划](v2-rewrite-development-plan.md)。

> 独立可执行 LSP Server，使用 .NET 8+ 开发  
> 设计参考:
>
> - VSCode 插件分析: `../vscode-unitylabshader-docs/`（算法 spec）
> - 参考 LSP 实现: `../shader-language-server/`（C# 骨架）
> - 参考实现拆解文档: `../shader-language-server-docs/`（架构分析 + 源码说明 + 设计评价）

---

## 整体架构

```
shaderlab-ls (Phase 1-2: 自包含单文件; Phase 5: NativeAOT ~15MB)

┌──────────────────────────────────────────────────────────┐
│  LSP Protocol Layer                                   │
│  Phase 1-2: OmniSharp.Extensions.LanguageServer (0.19.7)│
│  Phase 5:   自实现 JSON-RPC + LSP 类型 (System.Text.Json)│
│  ├── textDocument/completion                             │
│  ├── textDocument/hover                                  │
│  ├── textDocument/definition                             │
│  ├── textDocument/references                             │
│  ├── textDocument/rename                                 │
│  ├── textDocument/documentSymbol                         │
│  ├── textDocument/signatureHelp                          │
│  ├── textDocument/formatting                             │
│  ├── workspace/symbol                                    │
│  └── textDocument/publishDiagnostics                     │
├──────────────────────────────────────────────────────────┤
│  Core Services                                           │
│  ┌───────────────┐ ┌──────────────┐ ┌────────────────┐  │
│  │ DataLayer     │ │ SymbolIndex  │ │ SearchService  │  │
│  │ (分层数据源)   │ │ (内存索引)    │ │ (rg+内置回退)   │  │
│  └───────────────┘ └──────────────┘ └────────────────┘  │
├──────────────────────────────────────────────────────────┤
│  Analysis Engine                                         │
│  ┌────────────────────────────────────────────────────┐  │
│  │ Semantic Analyzer                                  │  │
│  │ (类型推断 + 未使用检测 + 诊断)                       │  │
│  └────────────────────────────────────────────────────┘  │
├──────────────────────────────────────────────────────────┤
│  Data Sources (条件启用)                                  │
│  ┌────────────────────────────────────────────────────┐  │
│  │ Layer 1: 解析 Unity CGIncludes (动态，条件启用)      │  │
│  │   → 收到 engine.unityEditorPath → 运行时解析        │  │
│  │   → 未收到 → 跳过，回退到 Layer 2 内建数据           │  │
│  │ Layer 2: 内建语义数据 (静态 JSON EmbeddedResource)   │  │
│  │   → HLSL 内置 / Unity 内置 / URP                   │  │
│  │ Layer 3: HLSL 语言规范 (关键字/类型系统)             │  │
│  └────────────────────────────────────────────────────┘  │
└──────────────────────────────────────────────────────────┘
    ▲ stdio / TCP
    │
Neovim / VSCode / Emacs / ...  (任何 LSP 客户端)
```

---

## 技术栈

| 组件 | 选型 | 说明 |
| ------ | ------ | ------ |
| 语言 | C# (.NET 8+) | |
| LSP 框架 (Phase 1-2) | `OmniSharp.Extensions.LanguageServer` 0.19.7 | 临时方案：成熟稳定，提供 Handler 基类和 JSON-RPC 传输，但依赖 DryIoc + Newtonsoft.Json，不支持 NativeAOT |
| LSP 框架 (Phase 5 目标) | 自实现 JSON-RPC + LSP 类型 | 约 600 行代码替换 OmniSharp，基于 System.Text.Json + System.IO.Pipelines，完全 AOT 兼容 |
| 日志 | `Serilog` | 结构化日志 |
| 序列化 | `System.Text.Json` | .NET 原生，零依赖。Phase 1-2 通过 Newtonsoft.Json 间接使用（OmniSharp 传递依赖）；Phase 5 后直接使用 |
| 编译目标 (Phase 1-2) | 自包含单文件 (`PublishSingleFile=true`) | 独立二进制 ~70MB，无运行时依赖 |
| 编译目标 (Phase 5 目标) | NativeAOT (`PublishAot=true`) | 独立二进制 ~10-15MB，零依赖 |
| 跨文件搜索 | 优先 `Process.Start("rg")` 调用 ripgrep | 无 rg 时回退内置文件遍历+正则 |

---

## 代码结构

```
shaderlab-ls/
├── Server/
│   ├── Program.cs                    ← 入口：启动 LSP Server
│   ├── ServerOptions.cs              ← LSP settings 模型
│   ├── shader-ls.csproj              ← .NET 项目文件
│   │
│   ├── Handlers/
│   │   ├── TextDocumentSyncHandler.cs   ← 文档同步 (Full/Incremental)
│   │   ├── CompletionHandler.cs         ← 代码补全
│   │   ├── HoverHandler.cs              ← 悬停提示
│   │   ├── DefinitionHandler.cs         ← 转到定义
│   │   ├── ReferenceHandler.cs          ← 查找引用
│   │   ├── RenameHandler.cs             ← 重命名
│   │   ├── SignatureHelpHandler.cs      ← 签名帮助
│   │   ├── DocumentSymbolHandler.cs     ← 文档符号
│   │   ├── WorkspaceSymbolHandler.cs    ← 工作区符号
│   │   └── FormattingHandler.cs         ← 代码格式化
│   │
│   ├── Services/
│   │   ├── BufferService.cs             ← 文档缓冲管理 (已有)
│   │   ├── DataService.cs               ← 分层数据源管理 (内建 + 动态)
│   │   ├── SymbolIndexService.cs        ← 启动时扫描工作区构建内存索引
│   │   ├── SearchService.cs             ← 跨文件搜索 (rg 优先，内置回退)
│   │   └── ProjectService.cs            ← Unity 项目环境检测
│   │
│   ├── Parsers/
│   │   ├── SymbolParser.cs              ← 函数/宏/结构体/变量解析 (已有)
│   │   └── UnityIncludeParser.cs        ← CGIncludes 批量解析 (条件启用)
│   │
│   ├── Analysis/
│   │   └── SemanticAnalyzer.cs          ← 语义分析: 类型推断 + 未使用检测
│   │
│   └── Data/
│       ├── hlsl_functions.json           ← HLSL 160+ 内置函数 (含重载)
│       ├── hlsl_datatypes.json           ← HLSL 数据类型
│       ├── unity_variables.json          ← Unity 50+ 内置变量
│       ├── unity_functions.json          ← Unity 100+ 内置函数
│       ├── unity_macros.json             ← Unity 宏
│       └── urp_functions.json            ← URP 专有函数
│
├── docs/
│   └── implementation-plan.md            ← 本文档
│
└── README.md
```

---

## 实现优先级

| 优先级 | 功能 | 难度 | 依赖 |
| -------- | ------ | ------ | ------ |
| **P0** | 代码补全 | 中 | 内建数据 JSON |
| **P0** | 悬停提示 | 中 | 内建数据 JSON |
| **P0** | 签名帮助 | 低 | 函数重载签名数据 |
| **P0** | 动态 Unity Include 解析 | 中 | UnityIncludeParser (条件启用) |
| **P1** | 文档符号 (大纲) | 低 | SymbolParser |
| **P1** | 转到定义 | 高 | SearchService + SymbolIndex |
| **P1** | 查找引用 | 中 | SearchService |
| **P1** | 工作区符号 | 中 | SearchService + SymbolIndex |
| **P2** | 语义分析 | 中 | SymbolParser 两遍扫描 |
| **P2** | 重命名 | 中 | SearchService + 去重 |
| **P2** | 代码格式化 | 低 | 大括号缩进算法 |
| **P3** | 内存符号索引 | 中 | 启动时扫描工作区构建 |
| **P3** | 协议层自实现替换 | 中 | Phase 2 完成后执行，约 600 行新代码 + 迁移 |

---

## Phase 1: 核心智能体验 (P0)

> 目标：可独立运行、可被 Neovim 调用、补全/悬停/签名帮助可用

### 1.1 项目骨架

复用 `shader-language-server` 的结构作为起点（详见 [参考实现拆解文档](../shader-language-server-docs/index.md)）：

```
Program.cs:           LanguageServer.From(Configure) 启动
ConfigureServices:    注册 BufferService, Workspace
TextDocumentSyncHandler: 文档打开/变更/关闭
```

**可直接复用的组件**：

- `BufferService` — 线程安全的 ConcurrentDictionary 缓冲管理（参考 [缓冲区系统](../shader-language-server-docs/buffer-system.md)）
- OmniSharp Handler 注册模式（参考 [Handler 详解](../shader-language-server-docs/handlers.md)）
- `Workspace` / `ProjectInfo` 管理模型（参考 [入口与服务](../shader-language-server-docs/entry-and-services.md)）

**需要重新设计的部分**：

- 数据层：`.def` 自定义格式 → JSON EmbeddedResource（AOT 友好，参考 [数据层详解](../shader-language-server-docs/data-layer.md) 中的设计评价）
- 模型映射：反射 `[DefinationKey]` → Source Generator 或手动映射
- .NET 7 → .NET 8 + NativeAOT
- 搜索：`RipgrepService` → `SearchService`（rg 优先，无 rg 时内置遍历+正则）

**改动项**：

- 升级到 .NET 8
- 文档 selector 覆盖 `.shader`, `.cginc`, `.hlsl`, `.compute`, `.cg`
- LanguageId 统一为 `shaderlab`

### 1.2 数据层设计

**关键决策：内建 JSON + 动态解析 条件启用**

```
IDataProvider 接口
    ├── GetFunctions() → IReadOnlyDictionary<string, FunctionInfo>
    ├── GetVariables() → IReadOnlyDictionary<string, VariableInfo>
    └── GetMacros()    → IReadOnlyDictionary<string, MacroInfo>

实现类:
    StaticBuiltinData  ← 始终加载 (从 JSON EmbeddedResource)
    ParsedIncludeData  ← 条件加载 (收到 engine.unityEditorPath 时启用)
                        解析结果覆盖同名静态条目

启动流程:
    1. 加载 StaticBuiltinData (内建 JSON)
    2. 读取 LSP settings → engine.unityEditorPath
    3. 有路径 → UnityIncludeParser 解析 CGIncludes → 合并到 DataService
    4. 无路径 → 跳过，仅使用内建数据
```

**内建 JSON 数据来源**：

- HLSL 函数：`shader-language-server` 的 `.def` 文件 → 工具转 JSON（已有完整重载）
- Unity 变量/函数/宏：`vscode-unitylabshader` 的 `unityGlobals.ts` → 转 JSON
- URP：同上

**JSON 通过 EmbeddedResource 嵌入到编译产物中**，无需外部文件。

### 1.3 代码补全 (CompletionHandler)

**参考**：`vscode-unitylabshader` 的 `completionProvider.ts`

核心功能：

```csharp
public CompletionList GenerateCompletions(CompletionParams request, ServerOptions options)
{
    // 1. 获取当前行文本和前缀
    // 2. 判断上下文: Pragma 行? Properties 块? 成员访问?
    
    // 3. 从 DataService 获取候选列表
    //    - HLSL 内置 (datatypes + functions + semantics + keywords)
    //    - Unity 内置 (variables + functions + macros + ShaderLab keywords)
    //    - URP 内置
    
    // 4. 排序: calculateMatchScore()
    //    完全匹配 > 前缀匹配 > 驼峰匹配 > 包含匹配
    
    // 5. 去重: 通过 HashSet<string> added
    
    // 6. 上下文过滤:
    //    - Pragma 行 → 只显示 pragma 指令
    //    - Properties 块 → 额外显示属性类型
    //    - 成员访问 . → 只显示成员
}
```

**排序算法**（移植自 VSCode 插件的 `calculateMatchScore`）:

```
优先级: sortKey 格式 {score}_{length}_{name}
  00_: 完全匹配（大小写一致）
  01_: 完全匹配（忽略大小写）
  10_: 前缀匹配（大小写一致）
  20_: 前缀匹配（忽略大小写）
  30_: 驼峰匹配 (gmp → GetMaterialParameter)
  40_: 包含匹配 (位置越靠前越优先)
  50_: 无输入默认排序
```

### 1.4 悬停提示 (HoverHandler)

**参考**：`vscode-unitylabshader` 的 `hoverProvider.ts`

```csharp
public Hover? GenerateHover(HoverParams request)
{
    // 1. 注释检测 → 跳过
    // 2. #pragma 行 → 显示 pragma 指令说明
    
    // 3. 获取光标处单词
    // 4. 优先级查找:
    //    (a) 语义分析 → 变量类型推断
    //    (b) 预处理器 #
    //    (c) Unity 内置 (Map 查找)
    //    (d) URP 内置
    //    (e) HLSL 内置
    //    (f) 文档内符号
    
    // 5. 返回 MarkupContent (Markdown 格式)
}
```

**数据查找优化**：所有内建数据在启动时构建 `Dictionary<string, T>`，保证 O(1) 查找。

### 1.5 签名帮助 (SignatureHelpHandler)

触发字符：`(`, `,`

```csharp
public SignatureHelp? GenerateSignatureHelp(SignatureHelpParams request)
{
    // 1. 从光标向前扫描
    //    - readArguments(): 遍历字符，解析当前参数位置
    //    - readIdent(): 提取函数名
    
    // 2. 在 DataService 中查找函数
    //    HLSL 函数有完整重载 → 显示所有匹配的重载签名
    
    // 3. 返回 SignatureHelp:
    //    - Signatures: 所有匹配的签名变体
    //    - ActiveParameter: 当前参数位置
    //    - ActiveSignature: 0
}
```

**优势**：HLSL 函数数据包含完整重载（如 `abs` 有 12 个变体），签名帮助能展示所有变体。

---

## Phase 2: 导航与分析 (P1 + P2)

### 2.1 转到定义 (DefinitionHandler)

**四层查找策略**：

```
1. 局部变量查找 (函数参数 → 缓存 → 文档正则)
2. 结构体成员类型跳转 (foo.bar → 跳转到 struct foo 定义)
3. SymbolIndex 查找 (内存倒排索引，启动时构建)
4. SearchService 全工作区搜索 (rg 优先，无 rg 时内置遍历+正则)
    ├── 智能类型推断: function | macro | struct | variable
    └── 按推断类型优先搜索对应模式
```

### 2.2 查找引用 (ReferenceHandler)

```
SearchService: rg \b{name}\b 或内置正则搜索
→ 去重 (filePath:line:column)
→ 排序 (当前文件优先)
```

### 2.3 语义分析 (SemanticAnalyzer)

**参考**：`vscode-unitylabshader` 的 `semanticAnalyzer.ts`

两遍扫描算法 → 通过 `textDocument/publishDiagnostics` 发布 Hint

### 2.4 重命名 (RenameHandler)

```
prepareRename:  拒绝关键字和内置函数
provideEdits:   SearchService 搜索所有引用 → WorkspaceEdit
```

---

## Phase 3: 内存符号索引 (P3)

### 3.1 符号索引 (SymbolIndexService)

```
启动时构建: 扫描 workspace 所有 .shader/.cginc/.hlsl/.cg 文件
索引结构:   Dictionary<string, List<SymbolLocation>> 倒排索引 (纯内存，不落盘)
更新策略:   TextDocumentSyncHandler 收到变更时增量更新对应文件的条目

数据结构:
    SymbolLocation { FilePath, Line, Column, Kind (function|macro|struct|variable) }

用途:
    → 转到定义 (Phase 2.1 第3层)
    → 工作区符号搜索 (workspace/symbol)
    → 补全中的文档内单词候选
```

> 不实现磁盘持久化：启动时重扫构建成本可接受（通常 < 1 秒），避免了缓存失效、
> 序列化/反序列化复杂度、跨平台缓存目录管理等工程开销。

---

## Phase 4: 动态 Unity CGIncludes 解析

> 目标：当用户配置 `engine.unityEditorPath` 后，启用动态 CGIncludes 解析，
> 获得真实完整的 Unity 内置函数签名（含重载）和宏定义，替代/扩展静态内建 JSON 数据。

### 背景

当前 `DataService` 通过 `StaticBuiltinData : IDataProvider` 从内嵌 JSON 加载约 400 个 HLSL/Unity/URP 内建函数和宏。
这些数据是手动整理的子集，**不覆盖 Unity CGIncludes 的全部函数签名**。

Unity 编辑器的内置 CGIncludes 目录（`{Editor}/Data/CGIncludes/`）包含 ~100 个 `.cginc` 文件，
定义了 Unity 渲染管线的全部内置函数（`UnityCG.cginc`、`UnityStandardCore.cginc`、
`Lighting.cginc` 等），这些是 Unity Shader 开发的实际函数来源。

### 架构

```
                      IDataProvider
                     ┌──────┴──────┐
               StaticBuiltinData  UnityCgIncludesProvider  ← NEW
               (JSON 内建数据)      (动态解析 .cginc 文件)
                         │              │
                         └──────┬───────┘
                         CompositeDataProvider          ← NEW
                         (合并两层数据，动态覆盖静态)
                               │
                          DataService
```

### 4.1 UnityCgIncludesProvider 实现

```csharp
/// <summary>
/// Parses Unity built-in CGIncludes at startup from the Unity Editor installation.
/// Replaces/extends StaticBuiltinData with real function signatures from the engine.
/// </summary>
public sealed class UnityCgIncludesProvider : IDataProvider
{
    private readonly string _cgIncludesPath;
    private readonly ILogger _logger;

    // Results cached after one-time parsing
    private Dictionary<string, FunctionInfo>? _functions;
    private Dictionary<string, VariableInfo>? _variables;
    private Dictionary<string, MacroInfo>? _macros;
    // ... other IDataProvider members left to StaticBuiltinData fallback

    public UnityCgIncludesProvider(string unityEditorPath, ILogger logger)
    {
        _cgIncludesPath = Path.Combine(unityEditorPath, "Data", "CGIncludes");
        _logger = logger;
    }

    /// <summary>
    /// Parse all .cginc files in CGIncludes directory.
    /// Called once during DataService initialization.
    /// Typical: ~100 files, ~2000 functions, parse time < 500ms.
    /// </summary>
    public void Initialize()
    {
        if (!Directory.Exists(_cgIncludesPath))
        {
            _logger.LogWarning("CGIncludes path not found: {Path}", _cgIncludesPath);
            return;
        }

        var files = Directory.EnumerateFiles(_cgIncludesPath, "*.cginc");
        _functions = new(StringComparer.OrdinalIgnoreCase);
        _variables = new(StringComparer.OrdinalIgnoreCase);
        _macros = new(StringComparer.OrdinalIgnoreCase);

        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            var masked = Utilities.MaskCommentsPreserveLayout(text);
            var fileName = Path.GetFileName(file);

            // Parse functions: [return_type] [name]([params])
            foreach (Match m in FunctionRegex.Matches(masked))
            {
                var retType = m.Groups[1].Value;
                var name = m.Groups[2].Value;
                if (IsBuiltinType(retType))
                {
                    _functions[name] = new FunctionInfo
                    {
                        Name = name,
                        Category = "Unity",
                        Description = $"From {fileName}",
                        Signatures = [ ExtractSignature(m) ]
                    };
                }
            }

            // Parse macros: #define NAME ...
            foreach (Match m in MacroRegex.Matches(masked))
            {
                var name = m.Groups[1].Value;
                _macros[name] = new MacroInfo
                {
                    Name = name,
                    Category = "Unity",
                    Description = $"From {fileName}"
                };
            }
        }

        _logger.LogInformation("CGIncludes: parsed {Funcs} functions, {Macros} macros from {Path}",
            _functions.Count, _macros.Count, _cgIncludesPath);
    }

    public IReadOnlyDictionary<string, FunctionInfo> GetFunctions() => _functions ?? new();
    public IReadOnlyDictionary<string, MacroInfo> GetMacros() => _macros ?? new();
    public IReadOnlyDictionary<string, VariableInfo> GetVariables() => _variables ?? new();
    // DataTypes / Keywords / Pragmas / PropertyTypes — not in CGIncludes, return empty
}
```

### 4.2 CompositeDataProvider 合并策略

```csharp
/// <summary>
/// Merges multiple IDataProvider sources.
/// Dynamic sources override static ones (same-name entry → dynamic wins).
/// </summary>
public sealed class CompositeDataProvider : IDataProvider
{
    private readonly IDataProvider[] _providers; // [0] = dynamic (higher priority)

    public CompositeDataProvider(params IDataProvider[] providers)
    {
        _providers = providers;
    }

    public IReadOnlyDictionary<string, FunctionInfo> GetFunctions()
    {
        var merged = new Dictionary<string, FunctionInfo>(StringComparer.OrdinalIgnoreCase);
        // Lower priority first, then higher priority overwrites
        for (int i = _providers.Length - 1; i >= 0; i--)
        {
            foreach (var kvp in _providers[i].GetFunctions())
                merged[kvp.Key] = kvp.Value;
        }
        return merged;
    }
    // ... same pattern for other data types
}
```

### 4.3 启动流程（DataService 改造）

```csharp
// Program.cs ConfigureServices 中：
services.AddSingleton<IDataProvider>(sp =>
{
    var options = sp.GetRequiredService<IOptions<ServerOptions>>();
    var logger = sp.GetRequiredService<ILogger<UnityCgIncludesProvider>>();

    var staticData = new StaticBuiltinData(sp.GetRequiredService<ILogger<StaticBuiltinData>>());

    var unityPath = options.Value.Engine.UnityEditorPath;
    if (!string.IsNullOrEmpty(unityPath) && Directory.Exists(unityPath))
    {
        var dynamicData = new UnityCgIncludesProvider(unityPath, logger);
        dynamicData.Initialize();
        return new CompositeDataProvider(dynamicData, staticData);
    }

    return staticData;
});
```

**要点**：

- `UnityEditorPath` 未设置 → 仅使用 `StaticBuiltinData`（当前行为不变）
- `UnityEditorPath` 设置了但路径不存在 → 日志 warning + 回退到 `StaticBuiltinData`
- 动态数据同名字段覆盖静态数据（如 `UnityCG.cginc` 版的 `UnityObjectToClipPos` 函数签名比静态 JSON 更准确/完整）

### 4.4 性能考虑

| 指标 | 预估 |
| ------ | ------ |
| CGIncludes 文件数 | ~100 个 `.cginc` |
| 解析出的函数 | ~1500–2500 个 |
| 解析出的宏 | ~500–1000 个 |
| 解析耗时 | ~200–500ms |
| 内存占用 | ~2–5 MB（Dictionary） |

解析在 `IDataProvider` 首次访问时执行（懒加载）或 `Program.cs` 启动时执行。
耗时在 LSP initialize 阶段完成，不阻塞后续 Handler 请求。

### 4.5 与现有功能的配合

解析出的 CGIncludes 函数自动集成到：

- **CompletionHandler** → 补全列表（Unity 类别，与静态 JSON 数据同优先级）
- **HoverHandler** → hover 显示函数签名 + 来源文件
- **SignatureHelpHandler** → 参数位置提示（含完整重载签名）
- **DefinitionHandler** → 暂不处理（CGIncludes 非 workspace 文件，无需跳转到引擎内部）

### 4.6 配置

```lua
-- Neovim lspconfig 示例
require('lspconfig').shaderlab_ls.setup {
  settings = {
    shaderlab = {
      engine = {
        unityEditorPath = "C:/Program Files/Unity/Hub/Editor/2022.3.0f1/Editor/Data"
        -- 或 macOS: "/Applications/Unity/Hub/Editor/2022.3.0f1/Unity.app/Contents"
      }
    }
  }
}
```

---

## Phase 5: 协议层自实现替换

> 目标：移除 OmniSharp + Newtonsoft.Json + DryIoc + MediatR + System.Reactive 依赖，
> 获得 NativeAOT 能力，二进制从 ~70MB 降至 ~10-15MB。

### 背景

Phase 1-2 使用 OmniSharp 0.19.7 作为 LSP 协议层，但存在以下问题...

| 问题 | 影响 |
| ------ | ------ |
| DryIoc 使用运行时反射 | 无法 NativeAOT（`UndefinedMethodWhenGettingTheSingleMethod` 崩溃） |
| Newtonsoft.Json 11.0.2 传递依赖 | 15 万行额外代码，AOT 不兼容 |
| System.Reactive + MediatR 传递依赖 | 增大二进制体积 |
| 自包含单文件 ~70MB | 分发不便，冷启动 ~300ms |

OmniSharp 实际承担的工作量很小：

- **JSON-RPC 传输**（stdio + Content-Length 帧）— 约 120 行
- **LSP 类型模型**（Position、Range、CompletionItem 等 ~30 个类型）— 约 300 行
- **消息分发**（根据 method 路由到 Handler）— 约 200 行

三者合计约 600 行代码即可替换。

### 4.1 自实现 JSON-RPC 传输层

```
Transport/
└── LspTransport.cs          (~120 行)  stdio + Content-Length 帧读写
```

基于 `System.IO.Pipelines` 或简单 `StreamReader`/`StreamWriter`：

```csharp
// 读：解析 Content-Length 头 + 读 body
async Task<JsonDocument> ReadMessageAsync(CancellationToken ct);

// 写：序列化 + Content-Length 头
async Task WriteMessageAsync(object content, CancellationToken ct);
```

技术要点：

- 使用 `System.Text.Json` 进行序列化/反序列化
- 通过 Source Generator (`JsonSerializerContext`) 获得 AOT 安全
- `PipeReader`/`PipeWriter` 实现高效异步 I/O

### 4.2 自实现 LSP 类型模型

```
Protocol/
└── LspTypes.cs              (~300 行)  仅定义实际使用的 ~30 个类型
```

策略：

- **不**实现完整的 LSP 规范所有类型
- 仅定义 `shaderlab-ls` 实际使用的类型（Position、Range、CompletionItem、Hover、Location 等）
- 类型按 LSP 规范 3.17 版本定义，根据需要逐步扩充
- 使用 `System.Text.Json` Source Generator：

```csharp
[JsonSerializable(typeof(RequestMessage))]
[JsonSerializable(typeof(ResponseMessage))]
[JsonSerializable(typeof(InitializeParams))]
// ... 按需添加
internal partial class LspJsonContext : JsonSerializerContext { }
```

### 4.3 消息分发器

```
Server/
└── LspServer.cs             (~200 行)  消息分发 + 生命周期
```

```csharp
public class LspServer
{
    private readonly Dictionary<string, Delegate> _handlers = new();

    public void OnRequest<TParams, TResult>(string method,
        Func<TParams, CancellationToken, Task<TResult>> handler);

    public void OnNotification<TParams>(string method,
        Action<TParams> handler);

    public async Task ListenAsync(CancellationToken ct);
}
```

- 维护 `id → TaskCompletionSource` 映射处理请求/响应匹配
- 服务端 → 客户端请求（如 `window/showMessage`）通过 `SendRequestAsync<T>()`
- 服务端 → 客户端通知（如 `textDocument/publishDiagnostics`）通过 `SendNotificationAsync<T>()`

### 4.4 迁移现有 Handler

现有 Handler 与 OmniSharp 的耦合点极少：

```
现有耦合                          → 自实现后
──────────────────────────────────────────────────
TextDocumentSyncHandlerBase       → 调用 lspServer.OnNotification("textDocument/didOpen", ...)
CompletionHandlerBase             → 调用 lspServer.OnRequest("textDocument/completion", ...)
ILanguageServerConfiguration      → 直接用 ServerOptions（配置在 Initialize 时一次性读取）
DocumentSelector                  → 自维护 file extension set
Unit (MediatR)                   → void / object?
```

核心业务逻辑（`BufferService`、`Helpers`、`Utilities`、`DataService`、排序算法等）完全不受影响，直接复用。

### 4.5 替换后的依赖对比

```
Phase 1-2 依赖树           →  Phase 5 依赖树
─────────────────────────────────────────────────
OmniSharp.LanguageServer       (删除)
├── DryIoc                     (删除)
├── Newtonsoft.Json 11.0.2    (删除)
├── MediatR                    (删除)
├── System.Reactive            (删除)
└── ... (~20 传递依赖)         (删除)

保留:
Serilog                        Serilog
Serilog.Sinks.File             Serilog.Sinks.File

新增:
                                System.IO.Pipelines (BCL 内置)
                                System.Text.Json    (BCL 内置)

二进制: ~70MB                  → ~10-15MB (AOT)
```

### 4.6 执行时机

在 **Phase 2 所有导航/分析功能完成后、Phase 3 符号索引之前** 执行。

理由：

- Phase 1-2 的 Handler 业务逻辑与 OmniSharp 基类耦合度最低（仅同步/补全/悬停/签名 4 个 Handler）
- 此时我们对 LSP 协议的实际需求已充分暴露，自实现时可按需精确建模
- Phase 3（符号索引 等）可受益于更轻量的协议层和可选 AOT

---

## Phase 6: 暂不考虑的功能

以下功能当前不在实现计划中，留待未来有实际需求时再评估：

### 变体分析 (VariantAnalyzer)
>
> 专项功能，需要深入理解 Unity Shader 变体机制（`#pragma multi_compile` / `shader_feature`），
> 变体数的计算和阈值设定与实际项目结构高度相关，后续需进一步分析再做计划和实现。

### 移动端分析 (MobileAnalyzer)
>
> 专项功能，需要梳理各移动平台（ES3.0/3.1、Metal、Vulkan）的 API 支持矩阵，
> 规则数据量大且需持续维护，后续进一步分析后再做计划和实现。

### Unreal Shader 支持
>
> 很长一段时间不会用到 Unreal 材质系统（`.usf`/`.ush`），且 Unreal 的 Shader 编译管线与 Unity 差异较大，
> 未来需要时再独立调研和开发。

---

## 配置项 (LSP Settings)

```json
{
    "shaderlab": {
        "completion": {
            "basic": true,    // HLSL 基础补全
            "unity": true,    // Unity 内置补全
            "urp": true,      // URP 补全
            "word": false     // 文档内单词补全
        },
        "analysis": {
            "semantic": true
        },
        "engine": {
            "unityEditorPath": null   // 设置后启用 CGIncludes 动态解析
        }
    }
}
```

---

## 编译与分发

### 开发构建

```bash
dotnet build
dotnet run
```

### 发布构建 (Phase 1-2: 自包含单文件)

```bash
# Windows
dotnet publish -c Release -r win-x64

# Linux
dotnet publish -c Release -r linux-x64

# macOS
dotnet publish -c Release -r osx-arm64
# macOS Intel
dotnet publish -c Release -r osx-x64
```

产物 `~70MB`，无运行时依赖。

> **NativeAOT 暂不可用**：OmniSharp 0.19.x 依赖的 DryIoc DI 容器使用运行时反射，
> 与 AOT trimming 不兼容（`UndefinedMethodWhenGettingTheSingleMethod` 运行时崩溃）。
> 待 Phase 5 协议层自实现替换后切换 NativeAOT，届时二进制约 10-15MB。

### 发布构建 (Phase 5 目标: NativeAOT)

```bash
# Windows
dotnet publish -c Release -r win-x64 -p:PublishAot=true

# Linux
dotnet publish -c Release -r linux-x64 -p:PublishAot=true

# macOS
dotnet publish -c Release -r osx-arm64 -p:PublishAot=true
```

产物 `~10-15MB`，零运行时依赖。

### CI/CD 自动构建矩阵

`.github/workflows/release.yml`:

```yaml
strategy:
  matrix:
    runtime: [win-x64, linux-x64, osx-arm64, osx-x64]
steps:
  - run: dotnet publish -c Release -r ${{ matrix.runtime }}
  - uses: actions/upload-artifact
```

---

## 设计参考

| 参考资料 | 路径 | 用途 |
| --------- | ------ | ------ |
| VSCode 插件分析文档 | `../vscode-unitylabshader-docs/` | 每个功能的算法 spec: 补全排序、语义分析、Hover、导航、重命名等 |
| VSCode 插件源码 | `../vscode-unitylabshader/src/` | 原始 TypeScript 实现 |
| 参考 LSP 实现源码 | `../shader-language-server/` | 原始 C# 源码 |
| 参考实现拆解文档 | `../shader-language-server-docs/` | 结构化分析文档，推荐阅读顺序： |
| 　├ 架构总览 | `../shader-language-server-docs/architecture.md` | 整体设计、技术栈、数据流、局限性 |
| 　├ 项目结构 | `../shader-language-server-docs/project-structure.md` | 完整目录树、模块职责、.def 数据文件清单 |
| 　├ Handler 详解 | `../shader-language-server-docs/handlers.md` | 5 个 Handler 的注册方式、核心逻辑、局限性分析 |
| 　├ 缓冲区系统 | `../shader-language-server-docs/buffer-system.md` | Buffer/BufferService 设计、线程安全机制、可优化点 |
| 　├ 数据层详解 | `../shader-language-server-docs/data-layer.md` | .def 格式、反射映射、Model 层次、设计评价 |
| 　└ 入口与服务 | `../shader-language-server-docs/entry-and-services.md` | Program.cs 启动流程、DI 注册、Workspace/ProjectInfo |

具体功能的算法细节参见对应分析文档：

- 补全排序 + 上下文感知: `../vscode-unitylabshader-docs/code-completion.md`
- 悬停提示 + 类型推断: `../vscode-unitylabshader-docs/hover-provider.md`
- 定义跳转 + 引用查找: `../vscode-unitylabshader-docs/symbol-navigation.md`
- 语义分析 (两遍扫描): `../vscode-unitylabshader-docs/semantic-variant-analysis.md`
- 重命名 + 格式化: `../vscode-unitylabshader-docs/refactoring-formatting.md`
- 引擎检测: `../vscode-unitylabshader-docs/unreal-support-engine-detection.md`

---

## 关键注意事项

1. **跨文件搜索**：Phase 1 不需要；Phase 2 开始通过 `SearchService` 搜索。优先调用外部 `rg`（可通过环境变量 `RG_PATH` 配置路径），未找到 `rg` 时回退内置实现（遍历文件 + 正则匹配）。

2. **注释屏蔽**：所有分析功能在解析前必须 `MaskCommentsPreserveLayout()` 将注释替换为空格。

3. **NativeAOT 限制**：OmniSharp 的 DryIoc 依赖在 AOT trimming 下崩溃，当前使用自包含单文件发布（~70MB）。Phase 5 将自实现 JSON-RPC + LSP 类型以启用 NativeAOT（~10-15MB）。数据加载已按 `EmbeddedResource` + 编译时生成代码设计，为 AOT 做好准备。

4. **性能**：大文件诊断通过 `Task.Run` 异步执行，防抖 500ms。

5. **数据格式**：JSON 文件作为 `EmbeddedResource` 嵌入编译，不需要额外的数据目录。动态 CGIncludes 解析在启动时（如果收到路径配置）一次性完成，结果驻留内存。

6. **协议层替换时间点**：Phase 2 所有导航/分析功能完成后，在进入 Phase 3（符号索引）之前执行协议层替换。此时所有业务逻辑已沉淀在自有代码中，Handler 与 OmniSharp 基类的耦合度最低，替换纯粹是通信层切换。替换方案详见 Phase 5。
