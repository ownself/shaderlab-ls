# 03 — Phase 2: 导航与分析 (P1 + P2)

> 对应 `implementation-plan.md` → Phase 2  
> 目标：转到定义、查找引用、文档符号、工作区符号、语义分析、重命名、代码格式化 七大功能  
> 前提：Phase 1（P0 核心智能体验）已完成 ✅  
> 前提：Phase 2.5 `SearchService` + `FuzzyMatcher` 已完成 👉 `02.5-search-infrastructure.md`

---

## 前置阅读

- [x] `implementation-plan.md` — Phase 2.1 ~ 2.4 设计
- [x] `02.5-search-infrastructure.md` — SearchService 跨文件搜索基础设施（Phase 2 前置依赖）
- [ ] `../vscode-unitylabshader-docs/symbol-navigation.md` — 符号导航（DocumentSymbol / WorkspaceSymbol / Definition / References）
- [ ] `../vscode-unitylabshader-docs/semantic-variant-analysis.md` — 语义分析两遍扫描算法 + 诊断发布
- [ ] `../vscode-unitylabshader-docs/refactoring-formatting.md` — 重命名两阶段 + 大括号缩进格式化
- [ ] `../vscode-unitylabshader-docs/symbol-cache-system.md` — 符号缓存架构参考（完整符号索引为 Phase 3，本期仅依赖 SearchService）

---

## 依赖关系总览

```
               ┌──────────────────────┐
               │  SRCH                │  ← Phase 2.5 已完成 ✅
               │  SearchService       │     ISearchService 注入即可
               │  + FuzzyMatcher      │
               └──────────┬───────────┘
                          │
        ┌─────────────────┼─────────────────┐
        │                 │                 │
   ┌────▼─────┐    ┌──────▼──────┐   ┌──────▼──────┐
   │  DEF     │    │    REF      │   │   WSSYM     │
   │转到定义   │    │  查找引用    │   │ 工作区符号   │
   └──────────┘    └─────────────┘   └─────────────┘

┌──────────┐  ┌──────────┐  ┌──────────┐  ┌──────────┐
│  DOCSYM  │  │   SEM    │  │   RNM    │  │   FMT    │
│ 文档符号  │  │ 语义分析  │  │  重命名   │  │  格式化   │
└──────────┘  └──────────┘  └─────┬────┘  └──────────┘
     独立           独立      依赖 SRCH        独立
     纯文档解析   两遍扫描    的 rg 搜索
```

**执行顺序**：SRCH(Phase 2.5) 已完成 → (DEF ∥ REF ∥ WSSYM ∥ DOCSYM ∥ SEM ∥ FMT) 可并行 → RNM 最后（需要 SearchService 成熟 + DEF 经验）

---

## 当前项目状态

```
shaderlab-ls/Server/shaderlab-ls/
├── Handlers/
│   ├── CompletionHandler.cs      ✅ Phase 1
│   ├── HoverHandler.cs           ✅ Phase 1
│   ├── SignatureHelpHandler.cs   ✅ Phase 1
│   └── TextDocumentSyncHandler.cs ✅ Phase 1
├── Services/
│   ├── DataService.cs            ✅ Phase 1
│   ├── IDataProvider.cs          ✅ Phase 1
│   ├── StaticBuiltinData.cs      ✅ Phase 1
│   └── SearchService.cs          ✅ Phase 2.5
├── Parsers/
│   └── SymbolParser.cs           ✅ Phase 1（基础扫描 + 上下文检测）
├── Utilities/
│   └── FuzzyMatcher.cs           ✅ Phase 2.5
├── Models/                       ✅ Phase 1（8 个模型类）
├── BufferService.cs              ✅ Phase 1
├── Helpers.cs                    ✅ Phase 1
├── Program.cs                    ✅ Phase 1
└── ServerOptions.cs              ✅ Phase 2.5（已添加 SearchOptions）
```

**Phase 1 + Phase 2.5 已有能力**（可复用）：
- `SymbolParser.GetCurrentWord()` — 光标处单词提取
- `SymbolParser.ScanFunctions/ScanVariables/ScanStructs()` — 文档内符号扫描
- `SymbolParser.IsInsideCgProgram()` / `IsInsideHlslBlock()` — 上下文判断
- `SymbolParser.GetMemberAccessObject()` — `foo.bar` 成员访问解析
- `Helpers.GetWords()` / `ToUri()` / `FromUri()` / `ToRange()` — 工具方法
- `Utilities.MaskCommentsPreserveLayout()` — 注释屏蔽（所有分析的前置步骤）
- `DataService` — 内建数据查找（悬停的 fallback 层、补全候选列表）
- `ISearchService` — 跨文件搜索（rg 优先 + 内置回退）👈 Phase 2.5
- `FuzzyMatcher` — 子序列模糊匹配 👈 Phase 2.5

---

## 任务清单

> 公共基础设施 `SearchService` + `FuzzyMatcher` 已在 [Phase 2.5](./02.5-search-infrastructure.md) 独立完成，  
> 以下 Handler 直接注入 `ISearchService` 即可，无需在本 Phase 重复实现。

---

### DOCSYM: DocumentSymbol — 文档大纲

> 实现 `textDocument/documentSymbol`，提供 ShaderLab 文件的符号大纲（函数/结构体/变量/Shader 块）。  
> 两层架构：ShaderLab 符号 + HLSL/CG 符号。  
> 参考：`../vscode-unitylabshader-docs/symbol-navigation.md` — 一、文档符号

- [x] **DOCSYM.1** 创建 `Server/shaderlab-ls/Handlers/DocumentSymbolHandler.cs`
  - 继承 OmniSharp 的 `DocumentSymbolHandlerBase`
  - 注册 `[OmniSharp.Extensions.LanguageServer.Protocol.DocumentSelector]` 到 `.shader/.cginc/.hlsl/.compute/.cg`

- [x] **DOCSYM.2** 实现 ShaderLab 符号识别（仅 `.shader` 文件）
  | 符号类型 | 正则模式 | SymbolKind |
  |----------|---------|-----------|
  | Shader 声明 | `^Shader\s+"([^"]+)"` | Module |
  | Properties 属性 | `(\w+)\s*\("([^"]*)"\s*,\s*(2D\|Color\|...)` | Property |
  | SubShader | `\bSubShader\b` | Namespace |
  | Pass | `\bPass\b` | Method |
  | Pragma 入口函数 | `#pragma\s+(vertex\|fragment\|geometry\|hull\|domain)\s+(\w+)` | Event |

- [x] **DOCSYM.3** 实现 HLSL/CG 符号识别（所有支持文件类型）
  | 符号类型 | 正则模式 | SymbolKind |
  |----------|---------|-----------|
  | 函数定义 | `^\s*\w+[\w:<>,]*\s+(\w+)\s*\(` | Function |
  | 结构体 | `\bstruct\s+(\w+)` | Struct |
  | cbuffer/tbuffer | `\b(cbuffer\|tbuffer)\s+(\w+)` | Struct |
  | 全局变量 | `^\s*(sampler\|SamplerState\|Texture2D\|...)\s+(\w[\w\[\]]*)` | Variable |
  | 字段声明 | 同上（sampler/纹理类型声明的成员） | Field |

- [x] **DOCSYM.4** 解析细节
  - 按行扫描文档全文（`document.GetTextAsync` 或 `BufferService`）
  - 对每一行应用正则匹配（`RegexOptions.Compiled`）
  - 注释屏蔽：解析前调用 `Utilities.MaskCommentsPreserveLayout()`
  - Position 计算：将字符偏移转换为 `(line, column)`
  - Range 策略：简单符号 range = 行首到行尾；有 `{...}` 块的符号 = 从行首到匹配的 `}` 行尾

- [x] **DOCSYM.5** 符号层级关系
  - `Shader` 是顶层容器 → 所有其他符号嵌套在其下
  - `Properties` 下的 Property 符号 → 嵌套在 Properties 下
  - `SubShader` 下的 Pass + CGPROGRAM 内函数 → 嵌套关系
  - 使用 `DocumentSymbol.Children` 属性构建树形结构

- [x] **DOCSYM.6** 在 `Program.Configure()` 中注册 Handler
  - `.WithHandler<DocumentSymbolHandler>()`

---

### WSSYM: WorkspaceSymbol — 工作区符号搜索

> 实现 `workspace/symbol`，提供全局符号模糊搜索（类似 Ctrl+T / Telescope）。  
> 使用 SearchService（rg）并行搜索多种符号类型，经 FuzzyMatcher 过滤排序。  
> 参考：`../vscode-unitylabshader-docs/symbol-navigation.md` — 二、工作区符号

- [x] **WSSYM.1** 创建 `Server/shaderlab-ls/Handlers/WorkspaceSymbolHandler.cs`
  - 继承 OmniSharp 的 `WorkspaceSymbolHandlerBase`
  - 实现 `Handle(WorkspaceSymbolParams request, CancellationToken ct)` → `Container<SymbolInformation>`

- [x] **WSSYM.2** 实现并行搜索策略
  - 当 `query` 为空时：跳过（避免全量返回，LSP 规范允许返回空）
  - 当 `query` 非空时：并行搜索 3 种符号类型
    | 符号类型 | rg 正则模式 |
    |----------|-----------|
    | Function | `^\s*\w+[\w:<>,]*\s+([\w:]*)` |
    | Struct | `\b(struct\|cbuffer\|tbuffer)\s+(\w*)` |
    | Shader Module | `^Shader\s+"([^"]+)"` |

- [x] **WSSYM.3** 结果过滤与排序
  - 使用 `FuzzyMatcher.MatchAndSort(query, results, s => s.Name)` 过滤并排序
  - 匹配度高的排前面
  - 去重：同一 `name + kind` 只保留一个（保留第一个遇到的 location）

- [x] **WSSYM.4** 实现 LRU 查询缓存
  - 缓存结构：`Dictionary<string, List<SymbolInformation>>` 或 LRU 容器
  - 容量 50 条，TTL 30 秒
  - 查询时先检查缓存 → 命中则直接返回（仍需用 FuzzyMatcher 重新排序，因为相同缓存应对不同 query）
  - 注意：先按 query 精确匹配缓存 key，未命中再触发搜索

- [x] **WSSYM.5** 在 `Program.Configure()` 中注册 Handler
  - `.WithHandler<WorkspaceSymbolHandler>()`

---

### DEF: Definition — 转到定义

> 实现 `textDocument/definition`，让用户 F12 跳转到符号的声明位置。  
> 四层查找策略，逐层回退。  
> 参考：`../vscode-unitylabshader-docs/symbol-navigation.md` — 三、转到定义

- [x] **DEF.1** 创建 `Server/shaderlab-ls/Handlers/DefinitionHandler.cs`
  - 继承 OmniSharp 的 `DefinitionHandlerBase`
  - 注入 `BufferService`、`ISearchService`、`DataService`

- [x] **DEF.2** Layer 0: 注释检测 + 早期退出
  - 获取光标所在行文本
  - 调用 `Utilities.MaskCommentsPreserveLayout` 检查光标位置是否在注释中
  - 是则直接返回空 `LocationOrLocationLinks`

- [x] **DEF.3** Layer 1: 局部变量查找
  - 获取光标处单词 → `SymbolParser.GetCurrentWord()`
  - 查找顺序（在同一个文档缓冲区中）：
    1. **函数参数**：在 CGPROGRAM/HLSLPROGRAM 块内，向前查找最近的函数定义，解析其参数列表
    2. **文档符号扫描**：`SymbolParser.ScanVariables()` + `SymbolParser.ScanFunctions()`
    3. **正则匹配**：在光标之前的文本中搜索 `\b类型\s+变量名\b` 声明模式
  - 找到后返回文档内的 Location

- [x] **DEF.4** Layer 2: 结构体成员类型跳转
  - 调用 `SymbolParser.GetMemberAccessObject(line, column)` 获取 `foo.bar` 中的 `foo`
  - 在文档中查找 `foo` 的类型声明（`struct foo` / `cbuffer foo` / 变量类型 `fooType fooVar`）
  - 如果 `foo` 是结构体类型 → 跳转到 `struct foo` 定义位置
  - 如果 `foo` 是 cbuffer → 跳转到 `cbuffer foo` 定义位置
  - 如果找到则返回 Location，否则继续 Layer 3

- [x] **DEF.5** Layer 3: SearchService 全工作区搜索
  - 实现智能类型推断 `GuessSymbolType()`：
    | 上下文线索 | 推断类型 |
    |-----------|---------|
    | 单词后紧跟 `(` | function |
    | 单词全大写 | macro |
    | 前文有 `struct\|typedef\|cbuffer` | type (struct) |
    | 默认 | unknown |
  - 按推断类型优先搜索对应模式：
    | 推断类型 | 搜索正则 |
    |----------|---------|
    | function | `^\s*\w+\s+{name}\s*\(` |
    | macro | `#define\s+{name}\b` |
    | type | `\bstruct\s+{name}\b` |
    | unknown | `\b{name}\b`（最宽泛匹配，可能返回多个结果） |

- [x] **DEF.6** 结果排序
  - 已打开/当前文件优先
  - 同名文件优先（如 `foo.shader` 优先于 `bar.cginc` 中的同名符号）
  - 其余按文件路径字母序排列
  - 返回第一个结果作为跳转目标（有多结果时可选返回 LocationLink 数组供客户端展示）

- [x] **DEF.7** 在 `Program.Configure()` 中注册 Handler
  - `.WithHandler<DefinitionHandler>()`

---

### REF: References — 查找引用

> 实现 `textDocument/references`，查找指定符号的所有使用位置。  
> 通过 SearchService 跨文件搜索 `\b{name}\b`，去重排序后返回。  
> 参考：`../vscode-unitylabshader-docs/symbol-navigation.md` — 四、查找引用

- [x] **REF.1** 创建 `Server/shaderlab-ls/Handlers/ReferenceHandler.cs`
  - 继承 OmniSharp 的 `ReferenceHandlerBase`
  - 注入 `ISearchService`、`BufferService`

- [x] **REF.2** 实现搜索
  - 获取光标处单词 → `SymbolParser.GetCurrentWord()`
  - 注释检测 → 早期退出（光标在注释中则返回空）
  - 构建搜索模式：`\b{name}\b`（单词边界匹配所有引用位置）
  - 调用 `ISearchService.SearchAsync(pattern, workspaceRoot)` 跨文件搜索

- [x] **REF.3** 去重
  - 以 `filePath:line:column` 为 key，使用 `HashSet<string>` 去重
  - 排除当前光标位置自身（排除定义位置）

- [x] **REF.4** 结果排序
  - 当前文件的结果优先
  - 同文件内按行号升序
  - 跨文件按文件路径字母序

- [x] **REF.5** 在 `Program.Configure()` 中注册 Handler
  - `.WithHandler<ReferenceHandler>()`

---

### SEM: SemanticAnalyzer — 语义分析

> 实现两遍扫描算法，提供变量类型推断（用于悬停增强）和未使用警告（通过 `textDocument/publishDiagnostics` 发布 Hint）。  
> 作为 `BufferService` 文档变更的后处理触发，而非 Handler。  
> 参考：`../vscode-unitylabshader-docs/semantic-variant-analysis.md` — 一、语义分析器

- [x] **SEM.1** 创建 `Server/shaderlab-ls/Analysis/SemanticAnalyzer.cs`
  - 作为单例服务注册到 DI（`services.AddSingleton<SemanticAnalyzer>()`）
  - 构造函数注入 `BufferService`、`ILanguageServerFacade`（用于 `publishDiagnostics`）

- [x] **SEM.2** 数据结构定义
  - `VariableInfo { Name, Type, Line, Column, IsUsed, IsParameter, Scope }`
  - `FunctionInfo { Name, ReturnType, ParameterList, Line, IsUsed }`
  - `StructInfo { Name, Line }`

- [x] **SEM.3** Pass 1: 收集定义 (`CollectDefinitions`)
  - 从 `BufferService` 获取文档全文
  - 调用 `Utilities.MaskCommentsPreserveLayout()` 注释屏蔽
  - 按行扫描，维护 `braceDepth` 确定当前作用域：
    1. `CGPROGRAM` / `HLSLPROGRAM` 块检测 → 只在块内分析
    2. ShaderLab 关键字行（`Shader`, `Properties`, `SubShader`, `Pass`, `Tags`, ...）→ 跳过
    3. 结构体检测：`^\s*struct\s+(\w+)` → 进入结构体模式，记录 struct 名
    4. **函数定义**：`^\s*(\w+[\w:<>,]*)\s+(\w+)\s*\(([^)]*)\)` → 提取返回类型 + 函数名 + 参数列表，参数添加到局部作用域
    5. **变量声明**：`^\s*(\w+(?:<\w+>)?)\s+(\w+)(?:\s*=|\s*;|\s*\[|\s*\()` → 类型 + 变量名
    6. **多变量声明**：`^\s*(\w+)\s+([\w\s,]+);` → `float a, b, c;` 拆分为三个变量
    7. `}` 匹配 → `braceDepth--`，深度归零时退出函数作用域
  - 排除关键字（复用 `SymbolParser` 中已有的 `IsKeyword` 检查逻辑）

- [x] **SEM.4** Pass 2: 检查使用 (`CheckUsage`)
  - 遍历 Pass 1 收集的所有变量和函数
  - 对文档每一行应用 `\b{name}\b` 正则
  - 变量：如果匹配行 ≠ 定义行 → `isUsed = true`；如果在定义行 → 检查 `=` 右侧是否有自引用
  - 函数：如果匹配行包含 `{name}\s*\(` 且 ≠ 定义行 → `isUsed = true`

- [x] **SEM.5** 生成诊断 (`GenerateDiagnostics`)
  - **未使用变量**：`!isUsed && !isParameter` → 生成 Hint 诊断
    ```csharp
    Diagnostic {
        Severity = DiagnosticSeverity.Hint,
        Message = "变量 '{name}' 已声明但未使用",
        Tags = [ DiagnosticTag.Unnecessary ],
        Source = "shaderlab-semantic"
    }
    ```
    - 排除规则：以下划线开头的变量（`_foo` 通常表示有意忽略）
    - 排除全局作用域的变量
  - **未使用函数**：`!isUsed` → 生成 Hint 诊断
    ```csharp
    Diagnostic {
        Message = "函数 '{name}' 已声明但未使用",
        ...
    }
    ```
    - 排除入口函数：`vert`, `frag`, `surf`, `main`, `vertex`, `fragment`

- [x] **SEM.6** 类型推断 API（供 HoverHandler 使用）
  - 暴露方法 `GetVariableType(string documentPath, string variableName, int line)`: string?
  - 在 Pass 1 收集的变量列表中查找：找到 `line` 之前最近的定义 → 返回其 `Type`
  - 由 `HoverHandler` 在查完内建数据 fallback 后调用，增强悬停提示的类型显示

- [x] **SEM.7** 防抖触发 + 诊断发布
  - 订阅 `TextDocumentSyncHandler` 的文档变更事件（或直接在 `BufferService` 中触发）
  - 500ms 防抖：使用 `CancellationTokenSource` + `Task.Delay(500, ct)`
  - 防抖结束后 → `AnalyzeDocument()` → `publishDiagnostics`
  - 可选：如果 `ServerOptions.Analysis.Semantic == false` → 跳过

- [x] **SEM.8** 在 `Program.Configure()` 中注册
  - `services.AddSingleton<SemanticAnalyzer>()`
  - 在 `Workspace` 或 `TextDocumentSyncHandler` 中触发分析调用

---

### RNM: Rename — 符号重命名

> 实现 `textDocument/rename` + `textDocument/prepareRename`。  
> 两阶段流程：验证阶段（拒绝关键字/内置） + 执行阶段（SearchService 搜索 → WorkspaceEdit）。  
> 参考：`../vscode-unitylabshader-docs/refactoring-formatting.md` — 一、符号重命名

- [x] **RNM.1** 创建 `Server/shaderlab-ls/Handlers/RenameHandler.cs`
  - 继承 OmniSharp 的 `RenameHandlerBase`（需同时实现 `PrepareRename` 和 `HandleRename`）
  - 注入 `ISearchService`、`BufferService`、`DataService`

- [x] **RNM.2** `PrepareRename` — 验证阶段
  - 获取光标处单词 → `SymbolParser.GetCurrentWord()`
  - **拒绝条件**：
    - 关键字（复用 `SymbolParser` 的 `IsKeyword` 检查 + 扩展 ShaderLab 关键字）
    - 内建函数（`DataService` 中查找：HLSL 内置函数 / Unity 内置函数 / URP 函数）
    - 光标在注释中
  - 返回 `PrepareRenameResult`：
    ```csharp
    new PrepareRenameResult {
        Range = 单词的Range,
        Placeholder = 当前单词文本
    }
    ```

- [x] **RNM.3** `HandleRename` — 符号类型推断
  - 实现 `DetermineSymbolType(document, position)`:
    | 上下文 | 推断类型 |
    |--------|---------|
    | 所在行匹配 `#define\s+` | Macro |
    | 所在行匹配 `(struct\|cbuffer\|tbuffer)\s+` | Struct |
    | 光标后紧邻 `(` | Function |
    | default | Variable |

- [x] **RNM.4** 按类型搜索所有引用
  | 符号类型 | 搜索正则 |
  |----------|---------|
  | Macro | `\b{name}\b` |
  | Function | `\b{name}\s*\(` |
  | Struct | `\b{name}\b` |
  | Variable | `\b{name}\b` |
  - 调用 `ISearchService.SearchAsync(pattern, workspaceRoot)`
  - 结果去重（`filePath:line` 作为 key）

- [x] **RNM.5** 构建 WorkspaceEdit
  - 按文件路径分组引用 → `Dictionary<DocumentUri, List<TextEdit>>`
  - 每个引用位置创建 `TextEdit { Range = 单词Range, NewText = newName }`
  - 返回 `WorkspaceEdit { Changes = groupedEdits }`

- [x] **RNM.6** 在 `Program.Configure()` 中注册 Handler
  - `.WithHandler<RenameHandler>()`

---

### FMT: Formatting — 代码格式化

> 实现 `textDocument/formatting`，基于大括号缩进算法的简单格式化器。  
> 独立功能，不依赖 SearchService 或其他 Handler。  
> 参考：`../vscode-unitylabshader-docs/refactoring-formatting.md` — 二、代码格式化

- [x] **FMT.1** 创建 `Server/shaderlab-ls/Handlers/FormattingHandler.cs`
  - 继承 OmniSharp 的 `DocumentFormattingHandlerBase`（或 `DocumentRangeFormattingHandlerBase`）
  - 支持 `textDocument/formatting`（全文档）和 `textDocument/rangeFormatting`（选区）

- [x] **FMT.2** 实现大括号缩进算法
  - 读取文档文本 → 按行分割
  - 读取客户端提供的 `FormattingOptions`（`tabSize`, `insertSpaces`）
  - 遍历每一行：
    1. 跳过空行 → 保持原样（不添加缩进空格）
    2. 跳过仅含注释的行 → 保持原样
    3. 如果行以 `}` 开头 → `indentLevel--`，然后应用缩进
    4. `formattedLine = indentString + trimmedLine`
    5. 如果行以 `{` 结尾 → `indentLevel++`
    6. 其他行 → 应用当前 `indentLevel`
  - `indentChar = insertSpaces ? ' ' : '\t'`
  - `indentString = indentChar.Repeat(indentLevel * (insertSpaces ? tabSize : 1))`

- [x] **FMT.3** ShaderLab 关键字特殊处理
  - 以下关键字行保持原缩进逻辑（不额外增加/减少缩进）：
    `Shader`, `Properties`, `SubShader`, `Pass`, `Cull`, `ZWrite`, `ZTest`,
    `Blend`, `Tags`, `LOD`, `ColorMask`, `Stencil`, `Fallback`, `CustomEditor`,
    `CGPROGRAM`, `ENDCG`, `HLSLPROGRAM`, `ENDHLSL`
  - 这些关键字出现在独立行时，维持当前缩进级别不变

- [x] **FMT.4** ShaderLab Properties 特殊格式化
  - 检测 Properties 块内的属性行：`_PropName("DisplayName", Type) = defaultValue {}`
  - 标准化空格：`_MainTex("Texture", 2D) = "white" {}` → `_MainTex ("Texture", 2D) = "white" {}`
  - 在属性名和括号之间插入一个空格

- [x] **FMT.5** 在 `Program.Configure()` 中注册 Handler
  - `.WithHandler<FormattingHandler>()`

---

### INT: 集成测试 & 验证

> 在所有 Handler 开发完成后，进行端到端的集成测试和性能验证。

- [x] **INT.1** 集成测试 — SearchService + FuzzyMatcher 端到端验证（15 单元测试通过）
  - 验证 Phase 2.5 产出的 `ISearchService` 在真实 workspace 中正确工作
  - 验证 `FuzzyMatcher` 排序在 WorkspaceSymbol 场景中符合预期
  - （详细单元测试见 `02.5-search-infrastructure.md` SRCH.6）

- [x] **INT.2** 单元测试 — SemanticAnalyzer（11 单元测试：类型推断/未使用变量/入口函数排除/下划线前缀）
  - 测试变量类型推断：声明 `float3 color;` → 之后引用 `color` 推断为 `float3`
  - 测试未使用变量检测：声明但未引用的变量 → 生成 Hint
  - 测试入口函数排除：`vert`, `frag` 即使未被调用也不报未使用
  - 测试下划线前缀排除：`_unused` 不报未使用

- [x] **INT.3** 集成测试 — 准备测试项目（`samples/TestShader.shader` + `Common.cginc` + `Helper.hlsl`）
  - 在 `samples/` 目录创建包含多个文件的 ShaderLab 测试项目：
    - `TestShader.shader` — 完整 Shader（Properties + SubShader + Pass + CGPROGRAM）
    - `Common.cginc` — 共享工具函数（包含辅助函数和结构体）
    - `Helper.hlsl` — 纯 HLSL 文件（独立函数和结构体）
  - 覆盖场景：跨文件定义跳转、跨文件引用查找、工作区符号搜索

- [~] **INT.4** 集成测试 — 端到端验证（测试指南已完成 → `docs/INT.4-e2e-verification.md`，待手动执行）
  - 启动 LSP Server，连接 Neovim 测试客户端
  - 验证 DocumentSymbol 在大纲中正确显示层级
  - 验证 Go to Definition：定义在同一个文件 / 定义在另一个文件
  - 验证 Find References：列出所有引用位置
  - 验证 WorkspaceSymbol：模糊搜索找到跨文件符号
  - 验证 Rename：跨文件重命名后所有引用更新
  - 验证 Formatting：缩进调整正确，Properties 块空格标准化
  - 验证 Semantic Analysis：未使用变量出现 Hint 诊断（灰色虚线）

- [~] **INT.5** 性能测试（workspaceSymbol 101ms ✅ / 文档级功能待测 → `docs/INT.5-perf-guide.md`）
  - 测试大文件（>5000 行 .shader）的文档符号解析时间 < 200ms
  - 测试 workspace 包含 100+ .shader/.cginc 文件时的：
    - 工作区符号搜索响应 < 3s（rg 路径）
    - 工作区符号搜索响应 < 10s（内置回退路径）
  - 测试语义分析 500ms 防抖 + 大文件分析时间 < 500ms

---

## 任务统计

| 任务组 | 任务数 | 功能 | 依赖 |
|--------|--------|------|------|
| DOCSYM | 6 | 文档大纲 | FuzzyMatcher（Phase 2.5） |
| WSSYM | 5 | 工作区符号搜索 | ISearchService + FuzzyMatcher（Phase 2.5） |
| DEF | 7 | 转到定义 | ISearchService（Phase 2.5） |
| REF | 5 | 查找引用 | ISearchService（Phase 2.5） |
| SEM | 8 | 语义分析 | 无 |
| RNM | 6 | 符号重命名 | ISearchService（Phase 2.5） |
| FMT | 5 | 代码格式化 | 无 |
| INT | 5 | 集成测试 & 验证 | 全部 |
| **总计** | **47** | | |

---

## 预计工时

| 任务组 | 预计耗时 | 难度 |
|--------|---------|------|
| DOCSYM | 3–4h | 低 |
| WSSYM | 3–4h | 中 |
| DEF | 4–6h | 高 |
| REF | 2–3h | 低 |
| SEM | 5–8h | 中 |
| RNM | 3–4h | 中 |
| FMT | 2–3h | 低 |
| INT | 3–4h | 中 |
| **总计** | **25–36h** | |
| *(加上 Phase 2.5 SRCH 的 4–6h，全 Phase 2 总计 29–42h)* | | |

---

## 完成标准

- [x] Phase 2.5 (`02.5-search-infrastructure.md`) 的 SRCH.1 ~ SRCH.6 全部完成
- [x] 本 Phase 7 个任务组（DOCSYM/WSSYM/DEF/REF/SEM/RNM/FMT）所有 checkbox 全部勾选
- [~] Neovim `vim.lsp.buf.definition()` (gd) 可跨文件跳转到函数/结构体定义（代码已实现，待手动 E2E 验证）
- [~] Neovim `vim.lsp.buf.references()` (gr) 可列出所有引用位置（代码已实现，待手动 E2E 验证）
- [~] Neovim `vim.lsp.buf.document_symbol()` 显示正确的大纲层级（代码已实现，待手动 E2E 验证）
- [~] Neovim `vim.lsp.buf.workspace_symbol()` 模糊搜索到工作区符号（代码已实现，Python 测试 101ms 返回结果）
- [~] Neovim `vim.lsp.buf.rename()` 跨文件重命名生效（代码已实现，待手动 E2E 验证）
- [~] Neovim `vim.lsp.buf.format()` 正确调整缩进（代码已实现，待手动 E2E 验证）
- [~] 未使用变量/函数出现 Hint 诊断（代码已实现，单元测试通过，待 Neovim 中验证）
- [~] 性能指标达到 INT.5 标准（workspaceSymbol 101ms ✅，其余待测）