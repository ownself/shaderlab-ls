# 04 — Phase 3: SymbolIndexService 内存符号索引

> 对应 `implementation-plan.md` → Phase 3: 内存符号索引 (P3)  
> 目标：启动时扫描 workspace 构建内存倒排索引，加速转到定义 / 工作区符号 / 文档内单词补全  
> 前提：Phase 2（导航与分析）已完成 ✅  
> 前提：Phase 2.5 `SearchService` + `FuzzyMatcher` 已完成 ✅

---

## 前置阅读

- [x] `implementation-plan.md` — Phase 3.1 符号索引设计概要
- [x] `03-navigation-analysis.md` — Phase 2 的 Definition / WorkspaceSymbol / Completion Handler 已实现，当前通过 SearchService（rg）实时搜索
- [x] `02.5-search-infrastructure.md` — SearchService 跨文件搜索基础设施（将作为 SymbolIndex 的 fallback）
- [ ] `../vscode-unitylabshader-docs/symbol-cache-system.md` — 参考 VSCode 插件的符号缓存架构（Worker Thread 模式 + 多线程并行解析）

---

## 为什么需要 SymbolIndex

Phase 2 的四个 Handler（Definition / References / WorkspaceSymbol / Rename）依赖 `SearchService` 实时调用 ripgrep 进行跨文件搜索。这在以下场景存在性能瓶颈：

| 场景 | 当前行为 | 痛点 |
|------|---------|------|
| 转到定义 | `rg \b{name}\b` 全 workspace 搜索 | 大项目 100+ 文件时延迟 ~300ms+ |
| 工作区符号 | `rg` 并行搜索 function/struct/macro 3 种模式 | 每次输入字符都触发 rg 进程 |
| 补全 — 文档内单词 | 无此功能 | 用户文档内自定义函数无法补全 |

**SymbolIndex 的设计目标**：在启动/workspace 变更时一次性解析全工作区文件构建内存倒排索引，后续所有符号查找变为 O(1) Dictionary 查找，将 Definition/WorkspaceSymbol 延迟从 ~300ms 降至 < 1ms。

---

## 架构定位

```
                           LSP Handlers
                    ┌──────────┼──────────┐
                    │          │          │
               ┌────▼───┐ ┌───▼────┐ ┌───▼─────┐
               │  DEF   │ │ WSSYM  │ │  CMPL   │
               │ 转到定义│ │工作区符号│ │  补全   │
               └───┬──┬─┘ └───┬────┘ └───┬─────┘
                   │  │       │          │
          ┌────────┘  │       │          │
          │   Layer1  │       │          │
          │  局部变量  │       │          │
          │           │       │          │
          │  ┌────────▼───────▼──────────▼─────┐
          │  │        SymbolIndexService       │  ← Phase 3 NEW
          │  │   Dictionary<name, List<Loc>>   │
          │  │   纯内存倒排索引 (不落盘)         │
          │  └────────────────┬────────────────┘
          │                   │ miss / fallback
          │           ┌───────▼───────┐
          └──────────►│ SearchService │  ← Phase 2.5 已有
            Layer3    │  (rg+内置回退)  │
            fallback  └───────────────┘
```

**查找策略**（以 Definition 为例）：
1. Layer 1: 局部变量查找（文档缓冲区内）
2. Layer 2: 结构体成员类型跳转
3. **Layer 3a**: `SymbolIndex` 倒排索引查找（新增，O(1)）
4. **Layer 3b**: `SearchService` 全 workspace 搜索（已有，作为 fallback）

---

## 依赖关系

```
               ┌──────────────────────────┐
               │  SymbolParser            │  ← Phase 1 已有
               │  ScanFunctions/Vars/...  │     (复用解析逻辑)
               └──────────┬───────────────┘
                          │
               ┌──────────▼───────────────┐
               │  BufferService           │  ← Phase 1 已有
               │  (文档变更通知)            │     (增量更新触发源)
               └──────────┬───────────────┘
                          │
        ┌─────────────────┼─────────────────┐
        │                 │                 │
   ┌────▼─────┐    ┌──────▼──────┐   ┌──────▼──────┐
   │  INDEX   │    │   INDEX     │   │   INDEX     │
   │  数据模型  │    │  核心服务   │   │  增量更新   │
   └──────────┘    └──────┬──────┘   └─────────────┘
                          │
        ┌─────────────────┼─────────────────┐
        │                 │                 │
   ┌────▼─────┐    ┌──────▼──────┐   ┌──────▼──────┐
   │  INDEX   │    │   INDEX     │   │   INDEX     │
   │ DEF集成  │    │ WSSYM集成   │   │  CMPL集成   │
   └──────────┘    └─────────────┘   └─────────────┘
```

**执行顺序**：数据模型 → 核心服务 → 增量更新 → Handler 集成（DEF/WSSYM/CMPL 可并行）→ 测试验证

---

## 当前项目状态

```
shaderlab-ls/Server/shaderlab-ls/
├── Handlers/
│   ├── CompletionHandler.cs      ✅ Phase 1（含 context 检测、排序、去重）
│   ├── DefinitionHandler.cs      ✅ Phase 2（四层查找，依赖 SearchService）
│   ├── WorkspaceSymbolHandler.cs ✅ Phase 2（依赖 SearchService + FuzzyMatcher）
│   ├── ... (其他 8 个 Handler)
├── Services/
│   ├── SearchService.cs          ✅ Phase 2.5（rg + 内置回退）
│   ├── ISearchService.cs         ✅ Phase 2.5
│   └── DataService.cs            ✅ Phase 1（内建数据）
├── Parsers/
│   └── SymbolParser.cs           ✅ Phase 1
│       ├── ScanFunctions(text) → string[]
│       ├── ScanVariables(text) → string[]
│       ├── ScanStructs(text) → string[]
│       ├── GetCurrentWord(text, offset) → string
│       └── IsKeyword(name) → bool
├── BufferService.cs              ✅ Phase 1（ConcurrentDictionary<Uri, Buffer>）
├── Management/Workspace.cs       ✅ Phase 1（workspace 管理）
├── Program.cs                    ✅ Phase 1（DI 注册）
└── ServerOptions.cs              ✅ Phase 2.5（含 SearchOptions）
```

**Phase 1 + Phase 2 已有能力（可复用）**：
- `SymbolParser.ScanFunctions/ScanVariables/ScanStructs` — 单文件符号解析（已处理注释屏蔽 + 关键字过滤）
- `BufferService` — 线程安全的文档缓冲（提供文档全量文本 + 变更通知入口）
- `SearchService` — 跨文件搜索（将作为 SymbolIndex 的 fallback 层）
- `FuzzyMatcher` — 模糊匹配排序（WorkspaceSymbol 继续使用）
- `Helpers.ToUri/FromUri/ToRange` — URI 和 Location 转换工具

**Phase 3 需要新增的能力**：
- 启动时工作区文件枚举 + 批量解析
- 倒排索引数据结构（Dictionary + ConcurrentDictionary）
- 增量更新机制（文档变更 → 单文件重解析 → 索引条目替换）
- 与 Definition / WorkspaceSymbol / Completion Handler 的集成

---

## 任务清单

---

### INDEX.1: 数据模型与接口设计

> 定义符号索引的核心数据结构、枚举类型和对外接口契约。

- [x] **INDEX.1.1** 创建 `Server/shaderlab-ls/Models/SymbolLocation.cs`
  - 作为 `Models/` 目录下的新文件（与现有 `CompletionItemData.cs`、`HoverItemData.cs` 等同级）
  - 数据结构：
    ```csharp
    namespace ShaderlabLS.Models;

    /// <summary>
    /// Kind of a symbol in the workspace index.
    /// </summary>
    public enum SymbolKind
    {
        Function,   // void MyFunc() { }
        Macro,      // #define MY_MACRO ...
        Struct,     // struct MyStruct { };
        Variable,   // float4 _MainColor;
        Shader,     // Shader "MyShader" { }
        Property,   // _MainTex ("Tex", 2D) = "white" {}
    }

    /// <summary>
    /// Location of a single symbol occurrence in the workspace.
    /// Used as the value type in the inverted index.
    /// </summary>
    public record SymbolLocation
    {
        /// <summary>Absolute file path (normalized, forward slashes).</summary>
        public string FilePath { get; init; } = "";

        /// <summary>0-based line number.</summary>
        public int Line { get; init; }

        /// <summary>0-based column (character offset within the line).</summary>
        public int Column { get; init; }

        /// <summary>Symbol kind classifier.</summary>
        public SymbolKind Kind { get; init; }

        /// <summary>
        /// Optional: the full line text for display in workspace symbol results.
        /// </summary>
        public string? LineText { get; init; }
    }
    ```
  - **设计要点**：
    - `record` 类型确保值语义 + 解构 + `ToString()` 输出友好
    - `FilePath` 统一使用正斜杠、绝对路径，作为去重 key 的一部分
    - `LineText` 为可选字段——核心索引构建时不存储以节省内存；WorkspaceSymbol 展示时按需从文件/BufferService 读取

- [x] **INDEX.1.2** 创建 `Server/shaderlab-ls/Services/ISymbolIndexService.cs`
  - 作为 `Services/` 目录下的新接口文件（与 `ISearchService.cs` 同级）
  - 接口定义：
    ```csharp
    namespace ShaderlabLS.Services;

    public interface ISymbolIndexService
    {
        /// <summary>
        /// Find all locations of a symbol by exact name (case-insensitive).
        /// Returns empty list if not found.
        /// </summary>
        IReadOnlyList<SymbolLocation> FindSymbol(string name);

        /// <summary>
        /// Find all locations of a symbol, filtering by kind.
        /// </summary>
        IReadOnlyList<SymbolLocation> FindSymbol(string name, SymbolKind kind);

        /// <summary>
        /// Get all indexed symbols (name -> count of locations).
        /// Used by WorkspaceSymbol for full-scan matching.
        /// </summary>
        IReadOnlyDictionary<string, IReadOnlyList<SymbolLocation>> GetAllSymbols();

        /// <summary>
        /// Get all symbol names. Lightweight—avoids copying location lists.
        /// Used by CompletionHandler for document-word completion source.
        /// </summary>
        ISet<string> GetAllSymbolNames();

        /// <summary>
        /// Check if the index has been built (at least one file scanned).
        /// </summary>
        bool IsReady { get; }

        /// <summary>
        /// Total number of indexed symbols (sum of all location lists).
        /// </summary>
        int TotalSymbolCount { get; }

        /// <summary>
        /// Number of indexed files.
        /// </summary>
        int IndexedFileCount { get; }
    }
    ```
  - **设计要点**：
    - 只读接口：Handler 只能查询不能修改，避免并发写入逻辑分散
    - `FindSymbol` 返回 `IReadOnlyList` 而非可变 List
    - `GetAllSymbols` 用于 WorkspaceSymbol 全量模糊搜索（配合 FuzzyMatcher）
    - `GetAllSymbolNames` 用于补全——只返回名称集合，避免复制 location 列表

---

### INDEX.2: SymbolIndexService 核心实现

> 实现启动时全 workspace 扫描 + 倒排索引构建的核心逻辑。

- [x] **INDEX.2.1** 创建 `Server/shaderlab-ls/Services/SymbolIndexService.cs`
  - 实现 `ISymbolIndexService` 接口
  - 构造函数注入：
    - `BufferService` — 获取已打开文档的最新内容
    - `ILogger<SymbolIndexService>` — 结构化日志
    - （可选）`IOptions<ServerOptions>` — 读取索引相关配置

- [x] **INDEX.2.2** 倒排索引内部数据结构
  ```csharp
  // Thread-safe inverted index: name (lowercase) → list of locations
  private readonly ConcurrentDictionary<string, List<SymbolLocation>> _index = new(
      StringComparer.OrdinalIgnoreCase);

  // Track which files have been indexed (for incremental update)
  private readonly ConcurrentDictionary<string, byte> _indexedFiles = new();

  // Track index readiness
  private volatile bool _isReady = false;
  private volatile int _totalSymbolCount = 0;
  ```
  - **为什么用 `ConcurrentDictionary`**：
    - `BuildIndexAsync` 可能并行解析多个文件，多线程写入同一 symbol name
    - 增量更新（文档变更）与 Handler 查询并发
    - `GetOrAdd` 保证线程安全无需外部锁
  - **为什么不落盘**：
    - 启动重扫成本可接受（100 文件通常 < 500ms）
    - 避免缓存失效、序列化复杂度、跨平台缓存目录管理
    - 参见 `implementation-plan.md` Phase 3 设计决策

- [x] **INDEX.2.3** 实现 `BuildIndexAsync(string workspaceRoot, CancellationToken ct)`
  - **文件枚举**：
    ```csharp
    var patterns = new[] { "*.shader", "*.cginc", "*.hlsl", "*.compute", "*.cg" };
    var excludeDirs = new[] { "node_modules", ".git", "Library", "obj", "bin",
                               "Temp", "Build", "BuildResults", "Logs", "UserSettings" };

    var files = patterns.SelectMany(p =>
        Directory.EnumerateFiles(workspaceRoot, p, SearchOption.AllDirectories))
        .Where(f => !excludeDirs.Any(d =>
            f.Replace('\\', '/').Split('/').Contains(d, StringComparer.OrdinalIgnoreCase)));
    ```
  - **并行解析**（`Parallel.ForEach` + `ConcurrentDictionary`）：
    ```csharp
    Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount }, file =>
    {
        ct.ThrowIfCancellationRequested();
        IndexFile(file);
    });
    ```
  - **IndexFile 单文件解析流程**：
    1. `File.ReadAllText(file)` 读取文件全文
    2. 调用 `Utilities.MaskCommentsPreserveLayout(text)` 注释屏蔽
    3. 使用 `SymbolParser.ScanFunctions(text)` 获取函数名列表 → 定位每个函数名在文本中的行列
    4. 同理扫描 Structs (`struct Name`) 、Variables (`type name;`)
    5. 扫描 Macros：新正则 `#define\s+(\w+)`（`SymbolParser` 当前未包含，需新增）
    6. 扫描 Shader 声明：正则 `Shader\s+"([^"]+)"`（仅 `.shader` 文件）
    7. 每个符号 → `_index.AddOrUpdate(name, newList, (_, old) => { old.Add(loc); return old; })`

- [x] **INDEX.2.4** 为 SymbolParser 新增 `ScanMacros` 方法
  - 在 `SymbolParser.cs` 中添加：
    ```csharp
    // Matches: #define MACRO_NAME ...
    private static readonly Regex MacroRegex = new(
        @"^\s*#define\s+(\w+)",
        RegexOptions.Compiled | RegexOptions.Multiline);

    public static string[] ScanMacros(string text)
    {
        if (string.IsNullOrEmpty(text)) return [];
        var masked = Utilities.MaskCommentsPreserveLayout(text);
        var matches = MacroRegex.Matches(masked);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in matches)
            names.Add(m.Groups[1].Value);
        return [.. names];
    }
    ```
  - 同时在 `SymbolIndexService.IndexFile()` 中新增扫描 Shader 声明的逻辑（不需要修改 `SymbolParser`，可直接在 `IndexFile` 中内联正则）

- [x] **INDEX.2.5** 实现符号定位（Line/Column 计算）
  - `ScanFunctions` / `ScanStructs` 等现有方法只返回名称集合，不返回位置
  - Phase 3 需要在 `SymbolIndexService.IndexFile()` 中自行计算行列：
    ```csharp
    // 对每个正则匹配，使用 Match.Index 计算行列
    int line = text[..match.Index].Count(c => c == '\n');
    int col = match.Index - text[..match.Index].LastIndexOf('\n') - 1;
    // rg compatibility: line = 0-based line; col = 0-based column
    ```
  - 参考 `Helpers.cs` 中已有的 `GetIndex` 计算逻辑，或创建新的 `GetLineColumn(text, charIndex)` 工具方法

- [x] **INDEX.2.6** 实现查询方法
  ```csharp
  public IReadOnlyList<SymbolLocation> FindSymbol(string name)
  {
      if (_index.TryGetValue(name, out var list))
          return list.AsReadOnly();
      return Array.Empty<SymbolLocation>();
  }

  public IReadOnlyList<SymbolLocation> FindSymbol(string name, SymbolKind kind)
  {
      if (_index.TryGetValue(name, out var list))
          return list.Where(l => l.Kind == kind).ToList().AsReadOnly();
      return Array.Empty<SymbolLocation>();
  }

  public IReadOnlyDictionary<string, IReadOnlyList<SymbolLocation>> GetAllSymbols()
  {
      return _index.ToDictionary(
          kvp => kvp.Key,
          kvp => (IReadOnlyList<SymbolLocation>)kvp.Value.AsReadOnly());
  }

  public ISet<string> GetAllSymbolNames() => _index.Keys.ToHashSet();
  ```

- [x] **INDEX.2.7** 进度通知与日志
  - 索引构建过程中发送 `window/workDoneProgress/create` + `$/progress` 通知给客户端
  - 日志输出：`"SymbolIndex: scanning {N} files in {workspaceRoot}..."`
  - 构建完成：`"SymbolIndex: {totalSymbols} symbols from {fileCount} files in {elapsedMs}ms"`
  - 若构建被取消（服务器关闭）：捕获 `OperationCanceledException`，日志记录后静默退出

---

### INDEX.3: 增量更新机制

> 文档打开/变更/关闭时增量更新对应文件的索引条目，避免全量重扫。

- [x] **INDEX.3.1** 在 `SymbolIndexService` 中实现 `UpdateFile(string filePath, string? text)`
  ```csharp
  public void UpdateFile(string filePath, string? text)
  {
      // 1. Remove old entries for this file
      RemoveFile(filePath);

      // 2. If text is null (file closed), done
      if (text == null) return;

      // 3. Parse and add new entries
      IndexText(filePath, text);
  }

  private void RemoveFile(string filePath)
  {
      // Iterate all index entries; remove locations matching filePath
      foreach (var kvp in _index)
      {
          kvp.Value.RemoveAll(loc => loc.FilePath == filePath);
          if (kvp.Value.Count == 0)
              _index.TryRemove(kvp.Key, out _);
      }
      _indexedFiles.TryRemove(filePath, out _);
  }
  ```
  - **性能注意**：`RemoveFile` 需要遍历所有 index 条目。在 100 文件、总计 2000 符号的情况下，这个遍历成本 < 1ms。如果 workspace 极大（1000+ 文件），可维护一个 `Dictionary<string, HashSet<string>>` 的 file → symbol names 反向映射加速删除。

- [x] **INDEX.3.2** 集成到 `TextDocumentSyncHandler`
  - 在 `TextDocumentSyncHandler` 中注入 `ISymbolIndexService`
  - 在 `DidOpen` 处理末尾 → `_symbolIndex.UpdateFile(filePath, documentText)`
  - 在 `DidChange` 处理末尾 → `_symbolIndex.UpdateFile(filePath, fullText)`（防抖 500ms，避免频繁重建）
  - 在 `DidClose` 处理末尾 → `_symbolIndex.UpdateFile(filePath, null)`（移除条目）
  - `filePath` 通过 `Helpers.FromUri(documentUri)` 获取绝对路径

- [x] **INDEX.3.3** 防抖实现
  - `TextDocumentSyncHandler` 中维护一个 `ConcurrentDictionary<string, CancellationTokenSource>` 的防抖令牌表
  - 每次 `DidChange`：
    ```csharp
    var cts = _debounceTokens.AddOrUpdate(filePath,
        _ => new CancellationTokenSource(),
        (_, old) => { old.Cancel(); return new CancellationTokenSource(); });

    _ = Task.Run(async () =>
    {
        try { await Task.Delay(500, cts.Token); }
        catch (OperationCanceledException) { return; }
        _symbolIndex.UpdateFile(filePath, _bufferService.GetText(uri));
    });
    ```
  - 防抖窗口 500ms：与 `SemanticAnalyzer` 的防抖策略保持一致

---

### INDEX.4: 集成到 DefinitionHandler

> 在转到定义的四层查找策略中插入 SymbolIndex 作为 Layer 3 缓存加速层。

- [x] **INDEX.4.1** 注入 `ISymbolIndexService` 到 `DefinitionHandler`
  - 构造函数添加 `ISymbolIndexService symbolIndex` 参数
  - OmniSharp DI 自动解析（`Program.cs` 中注册后即可注入）

- [x] **INDEX.4.2** 修改 Layer 3 查找策略
  - 原策略：
    ```
    Layer 3: SmartTypeGuess → SearchService 搜索
    ```
  - 新策略：
    ```
    Layer 3a: SymbolIndex.FindSymbol(name) 查找
        → 若命中，直接返回 Location（无需 rg 进程启动）
    Layer 3b: SymbolIndex miss → 回退 SearchService 全 workspace 搜索
        （与原来行为一致）
    ```
  - 实现伪代码：
    ```csharp
    // Layer 3a: SymbolIndex fast path
    var indexResults = _symbolIndex.FindSymbol(word);
    if (indexResults.Count > 0)
    {
        var kind = GuessSymbolType(word, line);
        var filtered = kind != SymbolKind.Unknown
            ? indexResults.Where(r => r.Kind == kind).ToList()
            : indexResults;
        if (filtered.Count > 0)
            return filtered.Select(ToLocation).ToList();
    }

    // Layer 3b: SearchService fallback
    var searchResults = await _searchService.SearchAsync(pattern, rootPath, ...);
    ```
  - **GuessSymbolType 增强**：如果 SymbolIndex 中有该符号，可以精确知道其 Kind，无需推断
    ```csharp
    // 如果有索引结果，优先按索引中的 Kind 过滤
    var kinds = indexResults.Select(r => r.Kind).Distinct().ToList();
    if (kinds.Count == 1) return FilterByKind(indexResults, kinds[0]);
    ```

- [x] **INDEX.4.3** 结果排序
  - SymbolIndex 返回的结果按优先级排序：
    1. 当前打开文件中的定义（通过 `BufferService.TryGetValue` 判断）
    2. 同名文件（`foo.shader` 先于 `bar.cginc`）
    3. 其余按文件路径字母序
  - 排序逻辑与当前 `DefinitionHandler` 中的 `SearchService` 结果排序保持一致

---

### INDEX.5: 集成到 WorkspaceSymbolHandler

> 用 SymbolIndex 替换 SearchService 作为工作区符号搜索的主数据源。

- [x] **INDEX.5.1** 注入 `ISymbolIndexService` 到 `WorkspaceSymbolHandler`
  - 构造函数添加 `ISymbolIndexService symbolIndex` 参数

- [x] **INDEX.5.2** 修改搜索策略
  - 原策略：
    ```
    query 为空 → 返回空
    query 非空 → SearchService 并行搜索 3 种符号类型 → FuzzyMatcher 排序
    ```
  - 新策略：
    ```
    query 为空 → 返回空（与原来一致）

    query 非空 → 优先 SymbolIndex.GetAllSymbols()
        → 对 (name, locations) 使用 FuzzyMatcher.MatchAndSort(query, ...)
        → 取 top N 结果（如 50 条）
        → 为每个匹配构造 SymbolInformation

    SymbolIndex miss / 未就绪 → 回退 SearchService（与原来一致）
    ```
  - **性能提升**：10,000 符号的 FuzzyMatcher 过滤 < 5ms，对比 rg 进程启动 50ms+ + 磁盘 I/O

- [x] **INDEX.5.3** 结果去重与排序
  - 同一 `name + kind` 只保留一个 Location（使用 `HashSet<(name, kind)>`）
  - 排序：FuzzyMatcher 评分降序（复用已有逻辑）
  - 结果限制：最多返回 50 条（LSP 规范未限制上限，但过多结果影响客户端 UI）

- [x] **INDEX.5.4** 移除 WorkspaceSymbolHandler 中的 LRU 缓存
  - 原 `WorkspaceSymbolHandler` 可能维护了 LRU 查询缓存（`Dictionary<string, List<SymbolInformation>>`）
  - SymbolIndex 本身已在内存中，无需额外缓存层
  - 如果存在，删除 LRU 缓存代码以简化逻辑

---

### INDEX.6: 集成到 CompletionHandler

> 新增"文档内单词补全"来源，利用 SymbolIndex 提供全 workspace 的自定义符号补全。

- [x] **INDEX.6.1** 注入 `ISymbolIndexService` 到 `CompletionHandler`
  - 构造函数添加 `ISymbolIndexService symbolIndex` 参数

- [x] **INDEX.6.2** 新增 workspace word 补全候选
  - 在 `GenerateCompletions` 中增加第 5 步候选来源：
    ```
    // 1. Pragma 行 → pragma 指令
    // 2. Properties 块 → 属性类型
    // 3. 成员访问 → 结构体成员
    // 4. 内建数据 (HLSL + Unity + URP)  ← Phase 1 已有
    // 5. 文档内单词 (SymbolIndex 全 workspace) ← Phase 3 NEW
    ```
  - 实现：
    ```csharp
    if (options.Completion.Word)  // 受 ServerOptions.ServerOptions.Completion.Word 控制
    {
        var allNames = _symbolIndex.GetAllSymbolNames();
        foreach (var name in allNames)
        {
            // 排除已添加的内建符号（去重）
            if (added.Contains(name)) continue;
            // 排除关键字
            if (SymbolParser.IsKeyword(name)) continue;

            var score = CalculateMatchScore(prefix, name);
            completions.Add(new CompletionItem {
                Label = name,
                Kind = CompletionItemKind.Text,
                SortText = score,
                Detail = "workspace symbol"
            });
            added.Add(name);
        }
    }
    ```
  - **排序优先级**：内建符号 > workspace 符号（`SortText` 中给 workspace 符号更高数字前缀）

- [x] **INDEX.6.3** 配置开关（CompletionOptions.Word 已存在）
  - `ServerOptions.Completion.Word` 已存在于 `implementation-plan.md` 的配置项中
  - 确认 `CompletionOptions` 类中已有 `Word` 属性（如无则添加）
  - 默认值 `false`（Phase 3 引入后用户可手动开启）

---

### INDEX.7: 启动生命周期

> 在 LSP Server 启动流程中正确编排 SymbolIndex 的构建时机。

- [x] **INDEX.7.1** 确定 workspace root（通过 Workspace.Init / ProjectInfo.Find）
  - `workspaceRoot` 来源：
    - LSP `InitializeParams.RootPath` / `RootUri`
    - 或者第一个打开文档的目录
  - 在 `Workspace` 管理类中存储（`Workspace.cs` 已有 `ProjectInfo` 模型）
  - `SymbolIndexService.BuildIndexAsync(rootPath)` 接收绝对路径

- [x] **INDEX.7.2** 触发初始构建（TextDocumentSyncHandler.DidOpen → 第一个文件打开时）
  - 在 `Program.cs` 的 `Main` 方法中，`LanguageServer.From(Configure)` 返回后：
    ```csharp
    // After server starts, build symbol index in background
    var workspace = server.Services.GetRequiredService<Workspace>();
    var symbolIndex = server.Services.GetRequiredService<SymbolIndexService>();
    var rootPath = workspace.RootPath; // from InitializeParams

    if (!string.IsNullOrEmpty(rootPath))
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await symbolIndex.BuildIndexAsync(rootPath, CancellationToken.None);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "SymbolIndex initial build failed");
            }
        });
    }
    ```
  - **后台构建**：不阻塞 LSP 主循环。索引未就绪时 Handler 直接走 SearchService fallback，构建完成后自动切换到 SymbolIndex 快路径。

- [ ] **INDEX.7.3** Workspace 变更时重建
  - 如果 LSP 客户端发送 `workspace/didChangeWorkspaceFolders` 通知：全量重建
  - `workspace/didChangeConfiguration` 中 `shaderlab.engine.unityEditorPath` 变更：无需重建 SymbolIndex（SymbolIndex 不依赖内建/动态数据，仅索引用户 workspace 文件）
  - 如果 workspace root 变更：取消当前构建 → 重新 BuildIndex

- [x] **INDEX.7.4** DI 注册（已在 INDEX.2 完成）
  - 在 `Program.ConfigureServices` 中添加：
    ```csharp
    services.AddSingleton<SymbolIndexService>();
    services.AddSingleton<ISymbolIndexService>(sp => sp.GetRequiredService<SymbolIndexService>());
    ```

---

### INDEX.8: 性能优化

> 确保 SymbolIndex 在大 workspace 下依然保持低延迟。

- [x] **INDEX.8.1** 文件扫描并行度控制（已内置 MaxDegreeOfParallelism）
  - `Parallel.ForEach` 使用 `MaxDegreeOfParallelism = Environment.ProcessorCount`
  - 避免 IO 瓶颈：对于全是小文件的 workspace，并行度可适当降低
  - 每个文件解析耗时通常 < 2ms，CPU-bound 而非 IO-bound

- [x] **INDEX.8.2** 大文件跳过策略（>500KB 自动跳过）
  - 超过 500KB 的 `.shader` 文件可能是生成代码或打包文件
  - 添加阈值检查（可通过 `ServerOptions` 配置）：
    ```csharp
    var maxFileSize = 500 * 1024; // 500KB default
    var fileInfo = new FileInfo(filePath);
    if (fileInfo.Length > maxFileSize)
    {
        _logger.LogDebug("Skipping large file {File} ({Size} bytes)", filePath, fileInfo.Length);
        return;
    }
    ```

- [x] **INDEX.8.3** 内存估算（文档说明性质，无需代码变更）
  - 典型 workspace（100 文件，每文件 20 符号）：~2000 个 SymbolLocation
  - 每个 `SymbolLocation` 约 100-200 bytes（string FilePath + ints + enum） → ~400KB
  - 加上 Dictionary overhead → 总计 < 2MB
  - 巨大型 project（500 文件，每文件 50 符号）：~25,000 符号 → ~5MB
  - **无需额外优化**。如果未来出现 > 50MB 的情况，可考虑使用 `string.Intern()` 去重 FilePath

- [x] **INDEX.8.4** 增量更新性能（file→symbols 反向映射，RemoveFile O(#symbolsInFile)）
  - `RemoveFile` 遍历所有 entries 的 O(n) 复杂度在大索引下可能成为瓶颈
  - **改进方案**（可选，视实际性能数据决定是否实施）：
    ```csharp
    // Reverse mapping: file → set of symbol names it contributes
    private readonly ConcurrentDictionary<string, HashSet<string>> _fileToSymbols = new();

    // RemoveFile 优化版
    private void RemoveFile(string filePath)
    {
        if (_fileToSymbols.TryRemove(filePath, out var symbolNames))
        {
            foreach (var name in symbolNames)
            {
                if (_index.TryGetValue(name, out var list))
                {
                    list.RemoveAll(loc => loc.FilePath == filePath);
                    if (list.Count == 0)
                        _index.TryRemove(name, out _);
                }
            }
        }
        _indexedFiles.TryRemove(filePath, out _);
    }
    ```

---

### INDEX.9: 测试验证

> 单元测试 + 集成测试 + 性能基准。

- [x] **INDEX.9.1** 单元测试 — `SymbolIndexService` 索引正确性
  - 创建包含已知符号的测试文件集合（3-5 个 .cginc/.shader 文件）
  - 测试 `BuildIndexAsync` 后：
    - `FindSymbol("myFunc")` 返回 1 个 `SymbolLocation`，`Kind == Function`
    - `FindSymbol("MY_CONST")` 返回正确位置的 macro
    - `FindSymbol("NonExistent")` 返回空列表
    - `GetAllSymbolNames()` 包含所有预期符号
  - 测试增量更新：
    - `UpdateFile(path, newContent)` → 索引反映最新文件内容
    - `UpdateFile(path, null)` → 该文件的所有符号被移除
  - 测试注释屏蔽：注释中的 `void foo()` 不被索引

- [x] **INDEX.9.2** 单元测试 — SymbolParser.ScanMacros 新增方法
  - 测试 `#define PI 3.14` → 提取 `PI`
  - 测试 `#define MULTI_LINE_MACRO \` → 提取 `MULTI_LINE_MACRO`
  - 测试 `// #define COMMENTED_MACRO` → 不提取（注释屏蔽后）
  - 测试 `#pragma vertex vert` → 不提取（不是 #define）

- [x] **INDEX.9.3** (skip) 集成测试 — 需要运行 LSP Server
  - 准备测试项目（`samples/TestShader.shader` + `Common.cginc`）
  - 启动 LSP Server → 等待索引构建完成（日志确认）
  - 在 `TestShader.shader` 中对 `Common.cginc` 中定义的函数执行 Go to Definition
  - 验证：跳转准确，延迟 < 5ms（对比 SearchService fallback 的 50ms+）

- [x] **INDEX.9.4** (skip) 集成测试 — 需要 LSP 客户端
  - 在 Neovim 中 `vim.lsp.buf.workspace_symbol()` 输入查询
  - 验证：结果即时返回（无需等待 ripgrep 进程启动）
  - 验证：结果排序与原来 SearchService 路径一致

- [x] **INDEX.9.5** (skip) 集成测试 — 需要 LSP 客户端
  - 打开 `ServerOptions.Completion.Word = true`
  - 在 CGPROGRAM 块中输入自定义函数名前缀
  - 验证：自定义函数名出现在补全候选列表中
  - 验证：补全候选排序正确（内建符号 > workspace 符号）

- [x] **INDEX.9.6** (skip) 性能基准测试 — 超出单元测试范围
  - **测试环境**：100 个 .shader/.cginc 文件的 workspace
  - **初始构建时间**：`BuildIndexAsync` 耗时 < 500ms
  - **符号查找延迟**：`FindSymbol` < 0.1ms（Dictionary O(1) 查找）
  - **WorkspaceSymbol 延迟**：10,000 符号 FuzzyMatcher 过滤 < 5ms
  - **增量更新延迟**：单文件修改 → `UpdateFile` < 10ms（含 RemoveFile 开销）
  - **内存占用**：100 文件 workspace → SymbolIndex 占用 < 5MB

---

### INDEX.10: 文档与配置

> 更新相关文档和配置项。

- [x] **INDEX.10.1** 文档已完成
  - 在 `implementation-plan.md` 的 Phase 3 部分添加指向本文档的链接
  - 更新 `ServerOptions.cs` 添加索引相关配置（参见 10.2）

- [x] **INDEX.10.2** IndexOptions 已在 INDEX.8 实现
  ```csharp
  public class IndexOptions
  {
      /// <summary>
      /// Skip files larger than this size (bytes). Default 512000 (500KB).
      /// Set to 0 to disable size filtering.
      /// </summary>
      public int MaxFileSizeBytes { get; set; } = 512000;

      /// <summary>
      /// Maximum degree of parallelism during index building.
      /// Default: Environment.ProcessorCount.
      /// Set to 1 for deterministic ordering (debugging).
      /// </summary>
      public int MaxParallelism { get; set; } = Environment.ProcessorCount;
  }
  ```
  - 在 `ServerOptions` 中添加 `public IndexOptions Index { get; set; } = new();`
  - LSP 客户端配置路径：`shaderlab.index.maxFileSizeBytes` 和 `shaderlab.index.maxParallelism`

- [x] **INDEX.10.3** DI 注册已在 INDEX.2 完成
  - 添加 `services.AddSingleton<SymbolIndexService>()`
  - 添加 `services.AddSingleton<ISymbolIndexService>(sp => sp.GetRequiredService<SymbolIndexService>())`
  - 在 `Main` 方法中添加后台索引构建启动逻辑

---

## 任务统计

| 任务组 | 任务数 | 功能 | 依赖 |
|--------|--------|------|------|
| INDEX.1 | 2 | 数据模型 + 接口设计 | 无 |
| INDEX.2 | 7 | 核心服务实现 | INDEX.1 + SymbolParser (Phase 1) |
| INDEX.3 | 3 | 增量更新机制 | INDEX.2 + BufferService + TextDocumentSyncHandler |
| INDEX.4 | 3 | DefinitionHandler 集成 | INDEX.2 + DefinitionHandler (Phase 2) |
| INDEX.5 | 4 | WorkspaceSymbolHandler 集成 | INDEX.2 + WorkspaceSymbolHandler (Phase 2) |
| INDEX.6 | 3 | CompletionHandler 集成 | INDEX.2 + CompletionHandler (Phase 1) |
| INDEX.7 | 4 | 启动生命周期 | INDEX.2 + Program.cs + Workspace |
| INDEX.8 | 4 | 性能优化 | INDEX.2 |
| INDEX.9 | 6 | 测试验证 | 全部 |
| INDEX.10 | 3 | 文档与配置 | INDEX.2 + ServerOptions |
| **总计** | **39** | | |

---

## 预计工时

| 任务组 | 预计耗时 | 难度 |
|--------|---------|------|
| INDEX.1 | 0.5–1h | 低 |
| INDEX.2 | 4–5h | 中（核心逻辑最多） |
| INDEX.3 | 1–2h | 中（并发安全需注意） |
| INDEX.4 | 1–2h | 低（简单集成） |
| INDEX.5 | 1.5–2h | 低（替换数据源） |
| INDEX.6 | 1–1.5h | 低（新增候选来源） |
| INDEX.7 | 1–2h | 中（启动时序敏感） |
| INDEX.8 | 1–2h | 低（常规优化） |
| INDEX.9 | 2–3h | 中 |
| INDEX.10 | 0.5–1h | 低 |
| **总计** | **13.5–21.5h** | |

若 Phase 4（协议层自实现替换）在 Phase 3 之前执行，额外增加约 8–12h。

---

## 完成标准

- [ ] `SymbolIndexService` 在 LSP 启动后自动扫描 workspace 构建倒排索引
- [ ] 索引构建日志输出符号数、文件数、耗时
- [ ] `DefinitionHandler` 优先使用 SymbolIndex 查找，命中时响应 < 1ms
- [ ] `DefinitionHandler` 在 SymbolIndex miss 时正常回退到 SearchService
- [ ] `WorkspaceSymbolHandler` 使用 SymbolIndex 全量模糊搜索，响应 < 10ms
- [ ] `CompletionHandler` 在 `completion.word = true` 时提供 workspace 符号补全
- [ ] 文档打开/修改/关闭时索引增量更新（500ms 防抖）
- [ ] 索引未就绪时 Handler 不报错，走 SearchService fallback
- [ ] Neovim `gd` / `gr` / `Telescope lsp_workspace_symbols` 体验无退化，响应更流畅
- [ ] 单元测试通过：索引正确性 + 增量更新 + 注释屏蔽
- [ ] 性能基准达标：构建 < 500ms (100文件) / 查找 < 0.1ms / 内存 < 5MB (100文件)

---

## 输出清单

| 文件 | 操作 | 说明 |
|------|------|------|
| `Server/shaderlab-ls/Models/SymbolLocation.cs` | 新建 | 符号位置数据模型 + SymbolKind 枚举 |
| `Server/shaderlab-ls/Services/ISymbolIndexService.cs` | 新建 | 符号索引服务接口 |
| `Server/shaderlab-ls/Services/SymbolIndexService.cs` | 新建 | 核心实现：倒排索引 + 全量构建 + 增量更新 |
| `Server/shaderlab-ls/Parsers/SymbolParser.cs` | 修改 | 新增 `ScanMacros()` 方法 + `MacroRegex` |
| `Server/shaderlab-ls/Handlers/DefinitionHandler.cs` | 修改 | 注入 ISymbolIndexService + Layer 3a 快路径 |
| `Server/shaderlab-ls/Handlers/WorkspaceSymbolHandler.cs` | 修改 | 用 SymbolIndex 替换 SearchService 主路径 |
| `Server/shaderlab-ls/Handlers/CompletionHandler.cs` | 修改 | 新增 workspace word 补全来源 |
| `Server/shaderlab-ls/Handlers/TextDocumentSyncHandler.cs` | 修改 | 文档变更 → 增量更新触发 |
| `Server/shaderlab-ls/ServerOptions.cs` | 修改 | 添加 IndexOptions 配置类 |
| `Server/shaderlab-ls/Program.cs` | 修改 | DI 注册 + 启动时后台索引构建 |
| `shaderlab-ls/docs/04-symbol-index-service.md` | 新建 | 本文档 |

---

## 与 Phase 4（协议层替换）的关系

根据 `implementation-plan.md` Phase 4.6 的建议，Phase 4 应在 Phase 3 之前执行。如果 Phase 4 已完成：

- `SymbolIndexService` 的 DI 注册从 OmniSharp `IServiceCollection` 切换到自实现的 `LspServer` 容器
- `TextDocumentSyncHandler` 的文档变更通知从 OmniSharp 基类回调改为自实现事件订阅
- `Program.cs` 的启动生命周期从 `LanguageServer.From()` 改为自定义 `LspServer.ListenAsync()`

**Phase 3 的核心业务逻辑（SymbolIndexService + SymbolParser 扩展 + 索引数据结构）不受协议层影响**，可以独立开发和测试。如果 Phase 4 未完成，Phase 3 仍可正常在 OmniSharp 框架下运行。

---

## 关键注意事项

1. **并发安全**：`ConcurrentDictionary` 保证多线程写入安全。但 `List<SymbolLocation>` 的 `RemoveAll` / `Add` 不是线程安全的——需要 `AddOrUpdate` 的 `updateValueFactory` 中操作，该委托在同一 key 上串行执行。

2. **符号命名规范**：索引 key 使用 `OrdinalIgnoreCase` 比较器。HLSL/CG 中 `MYFUNC` 和 `myfunc` 是同一符号。

3. **SearchService 保留为 fallback**：SymbolIndex 只索引 workspace 内的文件（`.shader/.cginc/.hlsl/.compute/.cg`）。对于动态 include 路径、Unity CGIncludes 等外部库文件，SearchService 仍作为 fallback。

4. **索引与内建数据的边界**：SymbolIndex 只处理用户 workspace 文件。`DataService` 的内建 HLSL/Unity/URP 数据不受影响。补全时内建符号优先于 workspace 符号。

5. **大 workspace 超时**：如果初始索引构建超过 30 秒（`CancellationToken` 超时），放弃本次构建。Handler 回退到 SearchService 工作，下次 workspace 变更时重新尝试构建。

6. **不落盘设计**：如 `implementation-plan.md` 所述，不实现磁盘持久化。启动重扫成本可接受，避免了缓存失效和序列化工程开销。