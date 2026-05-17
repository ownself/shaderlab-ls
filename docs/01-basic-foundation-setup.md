# 01 — 基础工程框架搭建

> 对应 `implementation-plan.md` → Phase 1.1 项目骨架  
> 目标：搭建可编译、可启动、可被 LSP 客户端连接的最小骨架工程  
> 参考实现：`../shader-language-server/`（C# OmniSharp LSP 骨架，详细分析见 `../shader-language-server-docs/`）

---

## 前置阅读

在开始本阶段任务前，务必阅读以下参考文档（按推荐顺序）：

- [ ] `../shader-language-server-docs/index.md` — 参考项目速览
- [ ] `../shader-language-server-docs/architecture.md` — 整体架构设计
- [ ] `../shader-language-server-docs/project-structure.md` — 目录树与模块职责
- [ ] `../shader-language-server-docs/entry-and-services.md` — Program.cs 启动流程、DI 注册、配置系统
- [ ] `../shader-language-server-docs/buffer-system.md` — BufferService 线程安全设计
- [ ] `../shader-language-server-docs/handlers.md` — Handler 注册模式（重点关注 TextDocumentSyncHandler）

---

## 任务清单

### T1: 创建 .NET 项目结构

- [x] **T1.1** 创建解决方案和项目文件
  - 输出目录：`shaderlab-ls/Server/`
  - 解决方案：`shaderlab-ls/Server/shaderlab-ls.sln`
  - 项目文件：`shaderlab-ls/Server/shaderlab-ls.csproj`
  - 目标框架：`net8.0`
  - 输出类型：`Exe`（控制台应用程序）
  - Nullable 启用：`<Nullable>enable</Nullable>`
  - 语言版本：`<LangVersion>latest</LangVersion>`
  - 隐式 using：`<ImplicitUsings>enable</ImplicitUsings>`

- [x] **T1.2** 配置 NuGet 依赖
  - `OmniSharp.Extensions.LanguageServer` — LSP 协议框架（最新稳定版）
  - `Serilog` + `Serilog.Extensions.Logging` — 结构化日志（不需要 Serilog.AspNetCore 全量包）
  - `Microsoft.Extensions.Logging` — 日志抽象
  - 注：无需 `Microsoft.CodeAnalysis.Workspaces.Common`（参考项目依赖但未充分使用）
  - 注：无需 `GuiLabs.Language.Xml`（参考项目依赖但未用于核心功能）

- [x] **T1.3** 创建基础目录结构
  ```
  Server/
  ├── shaderlab-ls.sln
  ├── shaderlab-ls.csproj
  ├── Program.cs
  ├── ServerOptions.cs
  ├── Buffer.cs
  ├── BufferService.cs
  ├── Helpers.cs
  ├── Handlers/
  │   └── TextDocumentSyncHandler.cs
  ├── Management/
  │   ├── Workspace.cs
  │   └── ProjectInfo.cs
  └── ShaderlabVS/
      └── Utilities.cs
  ```

---

### T2: 入口与服务注册（Program.cs）

- [x] **T2.1** 实现 `Program.Main()` 入口
  - `static async Task Main(string[] args)`
  - 可选：`launchDebugger` 参数支持（调试用）
  - 调用 `Prepare()` → 初始化日志
  - 调用 `LanguageServer.From(Configure)` → 启动 LSP Server
  - `await server.WaitForExit` → 阻塞等待退出

- [x] **T2.2** 实现 `Prepare()` — Serilog 日志初始化
  - 日志输出路径：`{工作目录}/.log/shaderlab-ls-{日期}.log`
  - 滚动策略：按天 (`RollingInterval.Day`)
  - 日志级别：开发期 `Verbose`，可后续改为通过配置控制
  - 格式：包含时间戳、级别、上下文

- [x] **T2.3** 实现 `Configure(LanguageServerOptions)` — Server 配置
  - 传输层：`WithInput(Console.OpenStandardInput())` + `WithOutput(Console.OpenStandardOutput())`
  - 日志集成：`ConfigureLogging` → `AddSerilog()` + `AddLanguageProtocolLogging()`
  - 注册 `TextDocumentSyncHandler`（Phase 1 最小的 Handler）
  - 调用 `WithServices(ConfigureServices)` 注册 DI 服务

- [x] **T2.4** 实现 `ConfigureServices(IServiceCollection)` — DI 注册
  - `ConfigurationItem` → `Section = "shaderlab"`（配置 Section 名称）
  - `DocumentSelector` → 覆盖 5 种文件：
    - `**/*.shader`
    - `**/*.cginc`
    - `**/*.hlsl`
    - `**/*.compute`
    - `**/*.cg`
  - `Workspace` → Singleton（聚合 BufferService + ProjectInfo）
  - 注：`BufferService` 通过 `Workspace` 访问，不直接注册到 DI

---

### T3: 文档缓冲系统（Buffer.cs + BufferService.cs）

- [x] **T3.1** 实现 `Buffer` — 单个文档的内存表示
  - 属性：`string Text` — 文档全文
  - 属性：`string[] Tokens` — 预分割的单词集合（用于快速定位）
  - 方法：`GetWordAtPosition(int line, int column)` → 返回光标处单词
  - 方法：`GetLineSplit()` → 返回按行分割的字符串数组
  - 构造函数：`Buffer(string text)` → 初始化文本并分词
  - 注：直接复用参考项目的 Buffer 设计（`shader-language-server` 的 `Buffer.cs`）

- [x] **T3.2** 实现 `BufferService` — 线程安全的缓冲管理
  - 内部存储：`ConcurrentDictionary<DocumentUri, Buffer>`
  - 方法：`Add(DocumentUri, string text)` → 添加/更新文档缓冲
  - 方法：`Remove(DocumentUri)` → 移除文档缓冲
  - 方法：`TryGetValue(DocumentUri)` → 获取缓冲（线程安全）
  - 方法：`FullChange(DocumentUri, string newText)` → 全文替换
  - 方法：`IncrementalChange(DocumentUri, Range, string newText)` → 增量更新（可 Phase 2 再实现）
  - 注：直接复用参考项目的 `BufferService.cs` 设计

---

### T4: 文档同步 Handler（TextDocumentSyncHandler）

- [x] **T4.1** 实现 `TextDocumentSyncHandler` 类
  - 继承：`TextDocumentSyncHandlerBase`
  - 构造函数注入：`ILogger<TextDocumentSyncHandler>`, `Workspace`
  - 实现 `TextDocumentSyncKind` → 返回 `TextDocumentSyncKind.Full`（Phase 1 用 Full sync 简化实现）

- [x] **T4.2** 实现 `OnDidOpen(TextDocumentItem)` — 文档打开
  - 调用 `BufferService.Add(uri, text)` → 添加缓冲
  - 调用 `Workspace.Init(uri)` → 初始化项目信息（检测根目录）

- [x] **T4.3** 实现 `OnDidChange(TextDocumentChangeParams)` — 文档变更
  - Full sync 模式：直接 `BufferService.FullChange(uri, newText)`
  - Incremental sync 留空（后续 Phase 实现）

- [x] **T4.4** 实现 `OnDidClose(TextDocumentIdentifier)` — 文档关闭
  - 调用 `BufferService.Remove(uri)` → 移除缓冲

- [x] **T4.5** 实现 `OnDidSave(TextDocumentIdentifier)` — 文档保存
  - Phase 1: 空实现（占位），后续可触发增量解析/诊断

---

### T5: 配置模型（ServerOptions.cs）

- [x] **T5.1** 定义 `ServerOptions` 类
  - `Completion` 子配置：
    - `bool Basic` (默认 `true`) — HLSL 基础补全
    - `bool Unity` (默认 `true`) — Unity 内置补全
    - `bool Urp` (默认 `true`) — URP 补全
    - `bool Word` (默认 `false`) — 文档内单词补全
  - `Analysis` 子配置：
    - `bool Semantic` (默认 `true`) — 语义分析
  - `Engine` 子配置：
    - `string? UnityEditorPath` (默认 `null`) — Unity 编辑器路径（设置后启用 CGIncludes 动态解析）
  - 注：参考 `implementation-plan.md` 中的 LSP Settings 设计

---

### T6: 工作区管理（Workspace.cs + ProjectInfo.cs）

- [x] **T6.1** 实现 `ProjectInfo` — 项目根目录检测
  - 静态方法：`Find(DocumentUri uri)` → 从文件目录向上查找项目根目录
  - 检测策略：向上查找包含 `.shader` 或 `.cginc` 文件的目录（不再依赖 `.csproj`，因为 ShaderLab 不一定在 C# 项目内）
  - 或者：直接使用 LSP 客户端的 `rootUri` / `workspaceFolders`
  - Phase 1 可简化：接收 LSP 的 `workspaceFolders` 作为根目录
  - 注：参考实现依赖 `.csproj`，但 shaderlab-ls 应改为更通用的检测方式

- [x] **T6.2** 实现 `Workspace` — 工作区聚合
  - 属性：`BufferService BufferService` — 文档缓冲服务
  - 属性：`string? RootPath` — 工作区根目录
  - 方法：`Init(DocumentUri uri)` → 初始化工作区根路径
  - 属性：`ProjectInfo? Info`（可 Phase 2 再完善）

---

### T7: 工具方法（Helpers.cs + Utilities.cs）

- [x] **T7.1** 实现 `Helpers` — 通用工具类
  - `GetWords(string text, char[]? delimiters)` → 按分隔符分割单词
  - `ToUri(string path)` / `FromUri(DocumentUri uri)` → URI/文件路径互转
  - `ToPosition(int line, int column)` → 创建 Position 对象
  - `ToRange(int startLine, int startCol, int endLine, int endCol)` → 创建 Range 对象
  - 注：直接复用参考项目的 `Helpers.cs`

- [x] **T7.2** 实现 `ShaderlabVS.Utilities` — ShaderLab 专用工具
  - `IsCommentLine(string line)` → 判断是否为注释行（`//` 或 `/*`）
  - `IsInBlockComment(string text, int position)` → 判断位置是否在块注释内
  - `IndexOfNonWhitespaceCharacter(string line)` → 获取首非空白字符位置
  - `MaskCommentsPreserveLayout(string text)` → 将注释替换为等长空格（保留行列位置对应）
  - `IsInCGOrHLSLFile(string path)` → 判断文件是否为 CG/HLSL 文件（非 Properties/SubShader/Tags 块）
  - 注：参考实现位于 `shader-language-server/Server/ShaderlabVS/Utilities.cs`

---

### T8: 项目文件配置（shaderlab-ls.csproj）

- [x] **T8.1** 配置基础属性
  - `OutputType`: `Exe`
  - `TargetFramework`: `net8.0`
  - `Nullable`: `enable`
  - `ImplicitUsings`: `enable`
  - `LangVersion`: `latest`
  - `AssemblyName`: `shaderlab-ls`
  - `RootNamespace`: `ShaderlabLS`

- [x] **T8.2** 配置 NativeAOT 发布
  - `<PublishAot>true</PublishAot>`（条件：Release 配置）
  - `<StripSymbols>true</StripSymbols>`
  - `<InvariantGlobalization>true</InvariantGlobalization>`（AOT 要求）
  - 注：`System.Text.Json` 需配置 Source Generator 以避免 AOT 反射问题，参见 MS Learn NativeAOT 指南

- [x] **T8.3** 配置 EmbeddedResource（为 Phase 2 准备）
  - 在 `Server/Data/` 目录预创建位置（数据文件后续任务创建）
  - `<EmbeddedResource Include="Data\*.json" />`（预留，Phase 1.2 数据层任务再实际使用）

- [x] **T8.4** 配置发布 Profile
  - 创建 `Properties/PublishProfiles/` 目录
  - 或直接在 csproj 中配置 Condition-based 发布
  - RID 目标：`win-x64`, `linux-x64`, `osx-arm64`, `osx-x64`

---

### T9: 确保项目可编译

- [x] **T9.1** 在 Windows 上验证 Debug 编译
  - `dotnet build` — 确保 0 错误
  - `dotnet run` — 应在控制台输出 LSP 启动日志（stdio 模式等待客户端连接）

- [x] **T9.2** 验证 NativeAOT Release 发布
  - `dotnet publish -c Release -r win-x64 -p:PublishAot=true`
  - 确认产出单个 `.exe` 文件，无额外依赖
  - 检查文件大小（目标 ~15MB）

- [x] **T9.3** 验证 LSP 客户端连接
  - 使用 Neovim 或 VSCode 配置 LSP 客户端指向编译产物
  - 发送 `initialize` → 收到 `capabilities` 响应
  - 打开 `.shader` 文件 → 收到 `textDocument/didOpen` 通知
  - 编辑文件 → 收到 `textDocument/didChange` 通知

---

### T10: 工程配置与辅助文件

- [x] **T10.1** 创建 `.gitignore`
  - 忽略 `bin/`, `obj/`, `.log/`, `.vs/`, `*.user`
  - 忽略发布产物目录 `publish/`
  - 参考：`dotnet new gitignore` 模板 + 补充

- [x] **T10.2** 创建 `.editorconfig`（可选，推荐）
  - 编码：UTF-8
  - 缩进：4 空格
  - 换行：LF
  - 文件末尾空行

- [x] **T10.3** 创建 `README.md`
  - 项目简介
  - 构建命令（Debug / Publish）
  - 配置示例（Neovim / VSCode）
  - 文档索引

- [x] **T10.4** 创建 `Directory.Build.props`（可选）
  - 统一配置：`<AccelerateBuildsInVisualStudio>true</AccelerateBuildsInVisualStudio>`
  - 统一 Warning 级别

---

### T11: CI/CD 基础配置

- [x] **T11.1** 创建 `.github/workflows/ci.yml`
  - 触发：Push master / PR / Manual
  - 矩阵构建：
    ```yaml
    strategy:
      matrix:
        runtime: [win-x64, linux-x64, osx-arm64, osx-x64]
    ```
  - 步骤：
    - `actions/checkout`
    - `setup-dotnet` (.NET 8)
    - `dotnet restore`
    - `dotnet build`（Debug）
    - `dotnet publish -c Release -r ${{ matrix.runtime }} -p:PublishAot=true`
    - `upload-artifact`（发布产物）

- [x] **T11.2** 创建 `.github/workflows/release.yml`（注：仅占位，正式 release 流程后续再完善）
  - 基于 tag 触发
  - 矩阵构建 + Release Assets 上传

---

### T12: 最终检查

- [x] **T12.1** 对照 `implementation-plan.md` Phase 1.1 逐项核对
  - [x] 可独立运行 ✓
  - [x] 可被 Neovim/VSCode 调用 ✓
  - [x] 文档打开/变更/关闭 ✓
  - [x] 文档 selector 覆盖 `.shader/.cginc/.hlsl/.compute/.cg` ✓
  - [x] LanguageId 统一为 `shaderlab` ✓
  - [x] .NET 8 + NativeAOT ✓

- [x] **T12.2** 代码质量检查
  - 无 `TODO` / `FIXME` 残留（除非明确标记 Phase 后续实现）
  - 公共 API 有基本 XML 文档注释
  - 日志覆盖关键路径（启动/文档打开/错误）

---

## 完成标准

完成本阶段后，项目应达到以下状态：

| 检查项 | 状态 |
|--------|------|
| `dotnet build` 0 错误 0 警告 | ☑ |
| `dotnet run` 启动，stdio 等待 LSP 客户端连接 | ☑ |
| `dotnet publish -c Release -r win-x64` 产生独立二进制 | ☑ |
| 能被 LSP 客户端连接，返回 `initialize` 响应 | ☑ |
| 打开 `.shader` 文件时触发 `textDocument/didOpen` | ☑ |
| 编辑文件时触发 `textDocument/didChange` | ☑ |
| 关闭文件时触发 `textDocument/didClose` | ☑ |
| CI 在所有目标平台通过 | ☑ |

---

## 下一步

完成后进入 **Phase 1.2: 数据层设计**（对应 `implementation-plan.md` → Phase 1.2）：
- JSON 数据文件创建（HLSL 内置函数/类型/关键字、Unity 内置、URP）
- `EmbeddedResource` 嵌入与运行时加载
- `IDataProvider` 接口设计
- `StaticBuiltinData` 实现
- `DataService` 启动时加载流程