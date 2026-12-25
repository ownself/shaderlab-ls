# ShaderLab LS

面向 Unity ShaderLab/HLSL 的独立语言服务器，支持 VS Code、Neovim 与其他标准 LSP 客户端（Native AOT 零反射构建）。

**当前状态（2026-12-22）：已完成 M1～M5 商业项目适配与核心能力建设，覆盖 ShaderLab（`.shader`）与独立 HLSL/Cg/Compute（`.hlsl`/`.hlsli`/`.cginc`/`.cg`/`.compute`）。** 已完成 3,000+ 项单测、Windows `win-x64` Native AOT 发布烟测以及大型商业 Unity URP 工程只读对比验证；详见 [开发计划](shaderlab-ls计划文档.md) 与 [商业项目适配与质量改进计划](docs/plans/commercial-readiness-and-quality-improvements.md)。

## 当前能力矩阵

| 类别 | 支持范围 |
|---|---|
| 语言与语法 | ShaderLab（含 UTF-8 BOM、`[Header(...)]` 嵌套、Unity 6 变体、`GLSLPROGRAM`/`GLSLINCLUDE` 识别）、HLSL/Cg/Compute（含 `UNITY_BRANCH`/`UNITY_UNROLL` 等控制语句属性宏） |
| 预处理与依赖 | Unity 项目与 `Packages/` 自动解析（含 `file://` 本地包与 SemVer 预发布版本）、`#pragma kernel`/`surface`/`instancing_options` 等高频指令、`editor`/`symbolic` 分析配置切换、跨平台 Unity 编辑器探测（Windows/macOS/Linux + 可选 Hub 目录） |
| 导航与理解 | `documentSymbol`（ShaderLab + 独立/嵌入式 HLSL 层级）、`definition`（含物理声明与宏回退）、`documentLink`（`#include` 跳转）、`references`（默认开箱单文档 + 可选 On-Demand 工作区索引）、`documentHighlight`、`workspace/symbol` |
| 悬停与补全 | Markdown `hover`（符号/结构体/宏 + 约 100 个 HLSL 内置函数文档）、`completion`（超限返回 `CompletionList` + `isIncomplete: true`）、`signatureHelp` |
| 编辑与可视化 | 经假设快照重解析+重绑定认证的 `prepareRename`/`rename`（支持向量/矩阵/成员/swizzle/`#pragma`/独立 `.hlsl` 封闭函数局部重命名）、`foldingRange`、`semanticTokens/full` |
| 客户端 | Neovim 插件（[`shaderlab.nvim`](https://github.com/ownself/shaderlab.nvim)）、VS Code 扩展（[`clients/vscode/`](clients/vscode/README.md)） |

## 开发环境

- .NET 10 SDK；`global.json` 固定 10.0.405，并允许同 feature band 的补丁更新。
- Native AOT 发布还需要平台原生工具链。Windows 安装 Visual Studio Build Tools 的“使用 C++ 的桌面开发”和 Windows SDK。
- Unity 仅用于后续集成验证，构建及基础测试不依赖 Unity 安装。

手写代码保持直观的 C# 7.x 风格，但不限制现代 SDK/源生成器所需的语言版本。

## 构建与测试

在仓库根目录运行：

```sh
dotnet restore ShaderLab.sln --locked-mode
dotnet build ShaderLab.sln -c Release --no-restore
dotnet test ShaderLab.sln -c Release --no-build
dotnet run --project src/ShaderLab.LanguageServer -- --version
```

NuGet 锁文件提交到 Git。主动更新依赖时先修改版本，再运行 `dotnet restore ShaderLab.sln --force-evaluate`，审查锁文件差异。

入口支持 `--version`；不带参数时运行 stdio JSON-RPC 消息循环，EOF 后正常退出。已注册初始化、关闭、退出及打开/变更/关闭文档方法。正常关闭需要 `shutdown` 请求后发送 `exit` 通知；提前 exit 或仅 EOF 退出状态码为 1。

## Physical navigation evidence

`shaderlab.definitionStatus` explains definition-only fallback as **potential written declarations**, not semantic bindings. `Macro` / `sourceKind: Define` selects a physical `#define`; `ShaderKeyword` / `sourceKind: Pragma` selects an exact identifier in genuine `#pragma multi_compile` alternatives (excluding `_` and `__`). Supported directive references include `#if`, `#elif`, `#ifdef`, `#ifndef`, and macro replacement-list identifiers, not strings, comments, declaration names or formal parameters.

Complete sibling conditional function heads may be reported independently as `Function` / `ownerKind: AlternativeHeader`; shared-body ownership remains uncertain. Split headers are not stitched into functions. Macro-formed body parameters remain unsupported unless ownership can be independently proved.

For an open HLSL header, its own literal graph is preferred. Only if it yields no candidates may one actual open shader host supply a navigation-only literal graph proving reachability of that exact header snapshot. `contextSource: OpenShaderHostLiteralGraph` and `contextHostUri` identify this potential context; `ContextAmbiguous` and bounded `contextHostUris` explain multiple hosts without pooling candidates. This is not consumer selection for semantic features. Request-local graphs share physical snapshots/tokens, with unchanged 100000 token/work budgets, eight host and 32 open-document inspection limits; exhaustion discards staged candidates. Both queried and consumer snapshots/configuration/read sets are checked before output.

A missing semantic hover may show **Possible HLSL intrinsic** Markdown documentation for ~100 common written HLSL intrinsic calls (e.g. `normalize`, `saturate`, `dot`, `lerp`, `mul`, `InterlockedAdd`), with published Microsoft documentation links. Known local declarations/macros suppress this spelling-based fallback; unseen shadows remain explicitly possible. It creates no definition Location or overload/binding claim. Signature help, completion, references and rename do not consume these results.

## Native AOT 验证

```sh
dotnet publish src/ShaderLab.LanguageServer -c Release -r win-x64 \
  -p:PublishAot=true -p:NuGetLockFilePath=obj/aot.packages.lock.json \
  -o artifacts/publish/win-x64
./artifacts/publish/win-x64/ShaderLab.LanguageServer.exe --version
```

按目标平台替换 RID（`win-x64` / `osx-arm64` / `osx-x64` / `linux-x64`）。传入 `-p:NuGetLockFilePath=obj/aot.packages.lock.json` 可隔离 AOT 发布临时锁文件，避免污染 Git 追踪的 `src/*/packages.lock.json`（从而保证常规 `dotnet restore ShaderLab.sln --locked-mode` 始终干净通过）。默认开发构建不启用 AOT；生产模块启用 AOT 兼容分析与 `TreatWarningsAsErrors`。测试框架不进入服务器发布依赖。请只发布服务器项目，不要对整个解决方案设置 `PublishAot`。

## 发布

推送版本 tag 即可发布：GitHub Actions 先运行全部测试并构建各平台程序，全部通过后才创建 Release。

```sh
git tag v0.1.0-beta.1
git push origin v0.1.0-beta.1
```

- tag 格式为 `v主.次.修订`，可带后缀；带后缀的（如 `v0.1.0-beta.1`）自动标记为预发布。
- 程序版本号（`--version` 与 LSP `serverInfo`）取自 tag。非发布构建使用 `ShaderLab.LanguageServer.csproj` 中 `ServerVersion` 的默认值，CI 会在其后附加运行编号。
- 手动指定版本时传入 `-p:ServerVersion=1.2.3`，不要传 `-p:Version`：后者会改变锁文件中的项目版本，导致 `--locked-mode` 还原失败。

## 结构

| 项目 | 职责 |
|---|---|
| `src/ShaderLab.Text` | UTF-16 源码范围，后续文本快照与行表 |
| `src/ShaderLab.Syntax` | ShaderLab 前端及嵌入块边界；独立 HLSL 无损词法、预处理分支标记及容错语法（3A/3B，尚未提供 HLSL LSP 功能） |
| `src/ShaderLab.Preprocessing` | 宏、条件分支与来源映射 |
| `src/ShaderLab.Semantics` | 已实现单入口 HLSL 作用域、基础类型与候选符号绑定（3C） |
| `src/ShaderLab.Workspaces` | 文档、配置、依赖及后续索引 |
| `src/ShaderLab.LanguageServer` | 程序入口，后续 JSON-RPC/LSP 服务 |
| `tests/ShaderLab.Tests` | 当前基础单元测试，随模块复杂度增长再拆分 |

当前 Text 模块已实现 `TextSpan`、`TextPosition` 和 `TextSnapshot`；LanguageServer 已实现协议基础；Syntax 已完成阶段 1A–1D，包括词法、结构解析、[嵌入块边界](docs/embedded-programs.md)与[语料/稳健性验收](docs/validation/README.md)，约定见 [`docs/syntax-conventions.md`](docs/syntax-conventions.md) 与 [`docs/shaderlab-parser.md`](docs/shaderlab-parser.md)；Workspace 提供打开文档管理，Preprocessing 仍仅建立依赖边界；Semantics 已实现单入口 HLSL 基础绑定。依赖方向见开发计划。

### 文本 API 约定

- `TextSnapshot(string text, int version)` 保存不可变字符串、调用方提供的版本及行起点索引。版本顺序由后续 Workspace 管理，文本层不强制递增（同一通知内的多次编辑可以共享版本）。
- `TextSpan` 是 UTF-16 偏移的左闭右开区间；`TextPosition` 是从 0 开始的行号和 UTF-16 列号，不依赖 LSP DTO。
- `GetLineStart` / `GetLineSpan` 查询行，行内容不含换行符；支持 CRLF、LF 和独立 CR。空文件有一行，末尾换行后有空行。
- `GetOffset` 严格拒绝超出行内容的列；后续 LSP 适配层根据协议执行必要的列号截断，不在文本层静默纠正非法位置。
- `GetPosition` 接受 `[0, Length]`（含 EOF）。CRLF 内部，即 CR 后、LF 前的偏移，归一到上一行内容末尾，所以这个偏移不保证往返相等；所有合法行列位置均可往返。
- UTF-16 单位允许定位到代理对内部，不自动调整 Unicode 边界。
- `GetText` 提取范围；`Replace` 接受偏移范围或起止行列，返回新快照并重建行表，原快照不变。插入、删除、跨行及全文替换使用同一接口；连续编辑必须依次应用到上一份结果。
- 无效范围/位置抛出参数异常；空替换字符串合法，null 不合法。目前每次替换为 O(n)，尚无增量行表或语法解析。

后续验证基线为 Unity 2020.3.13f1、URP/Core 10.5.1；开发计划中的本机路径不进入运行时默认值。阶段二支持 initializationOptions 与 workspace/didChangeConfiguration 配置，见下文。

## stdio / JSON-RPC 约定

- 使用 UTF-8 正文与 ASCII 头部，`Content-Length` 按字节数计算。头部最大 8 KiB，正文最大 16 MiB；支持分片读取、多消息连续读取与未知扩展头。
- JSON 内容错误返回 Parse error（-32700），信封错误返回 Invalid Request（-32600），未知方法返回 -32601，非法参数返回 -32602，处理器异常返回 -32603。JSON-RPC batch 不支持。
- 入站信封使用 `JsonDocument` 验证，响应/错误/出站通知通过源生成 DTO 序列化，不使用反射回退。注册的处理器后续按方法增加强类型参数 DTO。
- `Register` 显式注册处理器；处理器按输入顺序进入；异步处理器挂起后可继续读取通知。`$/cancelRequest` 取消对应活动请求并返回 -32800，不取消连接。生命周期/文档处理器同步提交状态，保证输入顺序。通知不产生响应；合法但未跟踪的响应忽略并记录日志，尚不支持服务器主动发起请求。
- `NotifyAsync` 可发送对象/数组参数通知；出站消息通过写锁保证完整帧不交错。处理器如保留入站 `JsonElement` 超过调用生命周期，必须先 Clone。
- 无法可靠恢复的分帧错误（缺失/重复/非法长度、超限、截断等）终止连接，程序状态码 1；完整帧中的 JSON 错误不影响下一条消息。
- 协议模式 stdout 仅含帧，日志写 stderr。独立子进程测试覆盖真实 stdin/stdout；`--version` 是非协议模式。

## LSP 生命周期与文档同步

- 状态为 Created → AwaitingInitialized → Running → Shutdown → Exited；初始化前的请求返回 -32002，重复初始化及关闭后请求返回 -32600。除 exit 外，初始化前文档通知被忽略。
- 声明 UTF-16、增量同步（change=2）、documentSymbol、hover 与 completion（无 resolve）；语法诊断通过 publishDiagnostics 推送。initialize/shutdown 必须为请求，initialized/exit/文档同步必须为通知。
- `DocumentStore` 保存 URI、languageId 与不可变快照，接受 file 和 untitled 等绝对 URI；当前以 URI 字符串精确匹配，不进行磁盘路径别名归并。
- didChange 接受完整文本替换与范围替换，一条通知内的编辑按顺序使用上一次结果的坐标；列号超出行尾按 LSP 截断到行尾，负数/越界行/反向范围拒绝。
- 版本必须严格递增（不要求连续）；重复打开、修改未打开文档、陈旧版本、非法编辑与重复关闭均保留旧状态，不响应通知，仅记录不含源码的诊断日志。多编辑通知原子提交，失败不会留下部分编辑。
- didClose 移除编辑器覆盖层；磁盘文件/依赖读取尚未实现。`IsCurrent(uri, snapshot)` 提供结果发布前的快照身份检查；诊断携带文档版本，发送写锁内再次检查快照身份与配置代次。
- 文档存储要求协议调度上下文串行访问；异步分析应先捕获不可变快照，完成后回到调度上下文检查是否仍为当前版本，不直接从后台线程修改存储。
- 目前不声明 didSave 能力、不监听客户端进程 PID。支持 initializationOptions / workspace/didChangeConfiguration 设置 diagnostics(boolean) 与 logLevel(off/warning/info)，无磁盘配置扫描。入站参数使用显式 JsonElement 校验，后续复杂方法可增加源生成强类型 DTO。

## 语料检查工具

`tools/ShaderLab.Corpus` 按传入目录扫描 Shader，校验 token/范围完整性并汇总诊断；无 Unity 源码时基础单元测试仍可运行。用法、当前支持矩阵和 Built-in/URP/Core 实测报告见 [`docs/validation/README.md`](docs/validation/README.md)。

## 配置、命令与已知边界

- `initializationOptions` / `workspace/didChangeConfiguration`（`settings.shaderlab`）支持：
  - `diagnostics`（`boolean`，默认 `true`）、`logLevel`（`"off"` / `"warning"` / `"info"`）
  - `includes`（`"auto"`、显式对象或 `null`）
  - `unity`: `{ analysisProfile: "d3d11" | "vulkan" | "gles3" | "symbolic", analysisVariant, editorPaths }`
  - `workspaceIndex`: `{ roots, excludedSubtrees, editableRoots, strategy: "onDemand" | "legacy" }`（默认 `"onDemand"`；未配置时 `textDocument/references` 仍默认提供单文档确定引用）
- 自定义命令（`workspace/executeCommand`）：`shaderlab.rescanDependencies`、`shaderlab.referenceStatus`、`shaderlab.definitionStatus`、`shaderlab.environmentStatus`、`shaderlab.setAnalysisProfile`、`shaderlab.setAnalysisVariant`。
- 仍遵守 Fail-Closed 原则：不猜测未选定的宏变体或重载；`UnsupportedSyntax` 保持 Warning 而非 Unity 编译错误；`LocalRename` 仅在通过假设快照全量重解析与重绑定等价证明时返回编辑，对函数体内嵌 `#ifdef`/跨文件符号保守拒绝。单次诊断发布上限 200 条；单文档上限 4 Mi UTF-16 单位。
- 不直接支持 `.shadergraph` / `.shadersubgraph` 图形资产的文本编辑，边界说明与后续 Custom Function 联动方向见 [`docs/shadergraph-boundary.md`](docs/shadergraph-boundary.md)。

## 客户端与规划文档

- Neovim 插件：[`shaderlab.nvim`](https://github.com/ownself/shaderlab.nvim)；仓库内的 [`clients/neovim/`](clients/neovim/README.md) 仅用于开发测试
- VS Code 扩展：[`clients/vscode/README.md`](clients/vscode/README.md)
- 商业项目适配与质量改进计划（M1～M5）：[`docs/plans/commercial-readiness-and-quality-improvements.md`](docs/plans/commercial-readiness-and-quality-improvements.md)
- 历史阶段设计文档：[`docs/stage-2-interactive-shaderlab.md`](docs/stage-2-interactive-shaderlab.md)、[`docs/stage-3-hlsl-frontend.md`](docs/stage-3-hlsl-frontend.md)、[`docs/hlsl-editor-features.md`](docs/hlsl-editor-features.md)、[`docs/validation/README.md`](docs/validation/README.md)。

## 许可证

[MIT](LICENSE)
