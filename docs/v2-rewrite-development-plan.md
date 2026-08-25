# shaderlab-ls v2 从零重写开发计划

> 状态：提案（作为 v2 实现、验收和排期的基线）  
> 目标运行时：.NET 8 + NativeAOT  
> 目标协议：LSP 3.17 子集，stdio JSON-RPC 2.0  
> 目标语言：Unity ShaderLab、Unity HLSL/CG、`.compute`、`.hlsl`、`.cginc`  
> 最后更新：2026-08-24

---

## 1. 决策摘要

建议停止在现有正则、文本搜索和 OmniSharp Handler 架构上继续增加语义功能，在同一仓库中建立一套从零实现的 v2 工程。

这里的“从零重写”并不表示丢弃所有资产：

- **保留并验证后复用**：`Data/*.json`、`IDataProvider` 的数据内容、`FuzzyMatcher`、现有 UX 行为、样例 shader 和可转换的测试夹具；
- **不复用为语义基础**：正则 `SymbolParser`、基于同名文本的 References/Rename、当前全局内存索引、OmniSharp/DryIoc/Newtonsoft 协议层；
- **并行建设**：旧实现冻结为 legacy，v2 在新目录中开发，达到迁移门槛后再切换默认可执行程序；
- **核心原则**：所有 LSP 功能必须消费同一个协议无关、不可变、可版本化的语义快照。

### 1.1 为什么不在旧工程上原地继续改造

旧工程中的以下边界需要同时被替换：

1. 协议层不支持可运行的 NativeAOT；
2. ShaderLab/HLSL 没有真正的 Lexer、Parser 和 Preprocessor；
3. Definition、References、Rename 依赖文本同名搜索，无法保证绑定身份；
4. workspace 不是 multi-root，也没有可靠的 open-buffer overlay；
5. include、Package、Unity Editor 和 variant 没有进入统一 Compilation Context；
6. `.shader` 中多个 HLSL Program Region 被错误地视为单一文件语义环境。

如果逐个替换，旧接口会长期约束新设计，并产生两套事实来源。新建 v2 边界更容易保持语义一致性，也能让 NativeAOT 从第一阶段开始持续验收。

### 1.2 参考实现带来的设计约束

结合 ReSharper Unity 的实现，v2 必须从一开始支持以下模型：

- ShaderLab 是宿主语言，HLSL/CG 是独立解析的嵌入语言；
- 每个 `CGPROGRAM`/`HLSLPROGRAM` 是独立的 root program；
- `CGINCLUDE`/`HLSLINCLUDE`、Unity 隐式 include 和项目强制 include 都是有类型的依赖边；
- `multi_compile`/`shader_feature` 是 Program Region 级的互斥 keyword group，而不是布尔宏的笛卡尔积；
- 同一个 header 在不同 root program、API、platform 和 keyword 下可以拥有不同语义；
- 所有诊断、导航和编辑必须通过嵌入源码与宿主源码之间的双向 Source Map。

调研基线为本地 `../resharper-unity` 的 commit `a069a1f2e72401a701c16187fb6799f84d4d95de`。主要设计映射如下：

| 本计划约束 | ReSharper Unity 参考路径 | 采用方式 |
| --- | --- | --- |
| ShaderLab host + embedded HLSL | `ShaderLab.lex`、`ShaderLabPreProcessor.cs`、`InjectedHlslInjectionProvider.cs` | 采用语言分层思想，不采用 PSI/injection API |
| Program Region 级 metadata | `ShaderProgramCache.cs`、`ShaderFeature.cs` | 采用轻量 metadata 和互斥 group 模型 |
| Active variant UX | `ShaderVariantsManager.cs`、`ShaderVariantMacrosProvider.cs` | 采用默认 Active；本项目额外保留 Symbolic/Union |
| shared/implicit include | `InjectedHlslFileLocationTracker.cs` | 采用 typed edge、顺序和 source provenance |
| Package resolution | `UnityGameEngineDirectiveResolver.cs`、`PackageManager.cs` | 采用 package identity mapping，不照搬 JetBrains project model |
| binding-first rename tests | `CppHlslRenameTest.cs` 及对应 fixtures | 迁移测试思想，不采用 C++ PSI rename 实现 |

该上游插件大量依赖 JetBrains C++ PSI，且存在 TODO 和版本化静态表，因此只作为行为证据，不作为 Unity 编译器的完整规范。

---

## 2. 范围与非目标

### 2.1 v2 首个稳定版本范围

- LSP 生命周期和增量文档同步；
- ShaderLab lossless Lexer/Parser 和错误恢复；
- HLSL Lexer、Preprocessor、Parser；
- Program Region、Source Map、Compilation Context；
- Unity project、Packages 和 Editor built-in include 发现；
- Completion、Hover、Signature Help、Document Symbol；
- Definition、References、Workspace Symbol；
- 语法、预处理、绑定和部分类型诊断；
- 绑定准确的 Prepare Rename/Rename；
- Windows、Linux、macOS NativeAOT 发布；
- Unity Editor 不存在或不可发现时的静态数据降级。

### 2.2 首个稳定版本不追求

- 完全等价于 Unity Shader Compiler/DXC 的所有诊断；
- 枚举所有 shader variant 的笛卡尔积；
- 完整实现 Shader Graph、VFX Graph 或 Unity Material Inspector；
- 对 package/editor 内置文件默认执行重命名；
- GLSLPROGRAM 的完整 GLSL 语义分析；
- 首版提供完整 Formatter；
- 首版持久化整个语义数据库；
- Unreal Shader 支持。

对暂不支持的语法必须做到：可词法化、可恢复、不会崩溃，并尽量保留结构、位置和导航能力。

---

## 3. 目标工程结构

建议在仓库中新增 `src/` 和 `tests-v2/`，旧 `Server/` 暂时保留：

```text
shaderlab-ls/
├── src/
│   ├── ShaderLab.Core/
│   │   ├── Text/                 # SourceText、UTF-16、行映射、TextChange
│   │   ├── Syntax/               # 通用 token/node/diagnostic 基础设施
│   │   ├── ShaderLab/            # 宿主 Lexer/Parser、Program Region
│   │   ├── Hlsl/                 # Lexer/Preprocessor/Parser
│   │   ├── Semantics/            # 声明、作用域、类型、绑定、条件符号
│   │   └── Builtins/             # HLSL/Unity 数据模型与静态降级数据
│   ├── ShaderLab.Workspace/
│   │   ├── Documents/            # open-buffer overlay、不可变快照
│   │   ├── Discovery/            # Unity project/editor/package 发现
│   │   ├── Includes/             # typed include graph
│   │   ├── Compilation/          # CompilationContext、分析调度
│   │   └── Indexing/             # declaration/reference/reverse-dependency 索引
│   ├── ShaderLab.Features/
│   │   ├── Completion/
│   │   ├── Hover/
│   │   ├── SignatureHelp/
│   │   ├── Navigation/
│   │   ├── Diagnostics/
│   │   └── Rename/
│   ├── ShaderLab.Protocol/
│   │   ├── JsonRpc/              # Content-Length framing、request/response
│   │   ├── Lsp/                  # 实际使用的 LSP 3.17 DTO
│   │   └── Serialization/        # System.Text.Json Source Generation
│   └── ShaderLab.Server/
│       ├── Program.cs
│       ├── Routing/
│       ├── Handlers/
│       └── Configuration/
├── tests-v2/
│   ├── ShaderLab.Core.Tests/
│   ├── ShaderLab.Workspace.Tests/
│   ├── ShaderLab.Features.Tests/
│   ├── ShaderLab.Protocol.Tests/
│   ├── ShaderLab.Server.E2E/
│   └── Fixtures/
├── tools/
│   └── ShaderLab.DataGenerator/  # 可选：内置数据生成/验证工具
└── Server/                       # legacy，迁移完成前冻结保留
```

### 3.1 项目依赖方向

```text
ShaderLab.Core
      ↑
ShaderLab.Workspace
      ↑
ShaderLab.Features
      ↑
ShaderLab.Server  → ShaderLab.Protocol

ShaderLab.Protocol 不引用 Core/Workspace/Features
ShaderLab.Core 不引用 LSP DTO、文件系统服务或日志实现
```

必须通过架构测试或项目引用约束防止反向依赖。

### 3.2 编码约束

- 目标框架统一为 `net8.0`；
- 业务代码优先使用 C# 8.0 及以前直观语法；
- 禁止运行时 DI 容器、反射扫描 Handler、`dynamic` 和反射序列化；
- JSON 使用 `System.Text.Json` Source Generation；
- stdout 只用于 LSP 帧，日志只能写 stderr 或文件；
- 核心快照对象对外不可变；
- public API 使用明确的 `CancellationToken`；
- 所有源码位置以 LSP UTF-16 character 语义为基准，并集中转换。

---

## 4. 核心技术设计

### 4.1 文本和位置模型

首版使用不可变 `string` 加行起始偏移表，不立即实现 Rope/Piece Table。Shader 文件通常足够小，该方案更容易验证正确性。

```csharp
public sealed class SourceText
{
    public string Text { get; }
    public int Length { get; }
    public IReadOnlyList<int> LineStarts { get; }

    public int GetOffset(LinePosition position);
    public LinePosition GetLinePosition(int offset);
    public SourceText WithChanges(IReadOnlyList<TextChange> changes);
}
```

要求：

- 正确处理 LF、CRLF、CR；
- LSP `character` 按 UTF-16 code unit 计数；
- 非 BMP 字符、组合字符不改变 LSP 的 UTF-16 规则；
- incremental change 按 LSP 给出的顺序应用；
- 越界位置返回明确协议错误，不允许数组越界或静默截断。

### 4.2 ShaderLab 宿主语法

ShaderLab Parser 必须 lossless：token、空白、注释、未知 token、错误节点均可重新拼回原文。

主要语法范围：

- `Shader`、`Properties`、`SubShader`、`Pass`、`Category`；
- `Tags`、`Fallback`、`CustomEditor`、`Dependency`、`UsePass`、`GrabPass`；
- Render State commands；
- `CGPROGRAM`/`ENDCG`、`HLSLPROGRAM`/`ENDHLSL`；
- `CGINCLUDE`/`HLSLINCLUDE`；
- legacy `GLSLPROGRAM` 识别为 opaque region；
- 不完整 block、缺失引号/花括号/结束标记的错误恢复。

嵌入内容不由 ShaderLab Parser 解析，只产生 `EmbeddedRegionDescriptor`。

### 4.3 Embedded Region 与 Source Map

每个嵌入区域分配稳定的、只在文档版本内有效的 ID：

```csharp
public sealed class EmbeddedRegionDescriptor
{
    public ProgramRegionId Id { get; }
    public Uri HostUri { get; }
    public TextSpan FullHostSpan { get; }
    public TextSpan ContentHostSpan { get; }
    public EmbeddedRegionKind Kind { get; }
    public int Ordinal { get; }
}
```

Source Map 首版可以为未展开 region 使用单段平移映射；当加入共享 include block、隐式 include 和 forced include 后，预处理输入使用多段 `MappedSourceSegment`：

```text
Generated/Logical HLSL stream
├── Assets/ShaderConfig.hlsl
├── HLSLSupport.cginc
├── 当前作用域可见的 HLSLINCLUDE block
└── 当前 HLSLPROGRAM body
```

segment 保存来源 URI、来源 span、生成 span、host 层级、源码顺序和 editability。但 segment 只解决文件/include 拼接，不能表达宏展开。每个预处理 token 还必须保存 `TokenOrigin`：

```text
TokenOrigin
├── physical spelling location
├── logical #line location
├── macro invocation location
├── macro definition/parameter location
├── expansion parent chain
├── origin kind: physical/substitution/stringify/paste/synthetic
└── editable target policy
```

同一 token 可能是一对多、多对一或完全 synthetic。诊断默认映射到 invocation/spelling 中最可解释的位置；Definition 可沿 expansion chain 导航到宏定义；Rename 只能编辑 Binder 确认的 physical spelling/definition token，不能直接编辑 stringify/token-paste 产物。

### 4.4 HLSL Preprocessor

Preprocessor 必须独立于 Parser，并输出可查询的预处理快照：

```csharp
public sealed class PreprocessingSnapshot
{
    public ActivePreprocessingSnapshot Active { get; }
    public SymbolicPreprocessingSnapshot Symbolic { get; }
    public IReadOnlyList<CoreDiagnostic> Diagnostics { get; }
}

public sealed class ActivePreprocessingSnapshot
{
    public TokenStream Tokens { get; }
    public IReadOnlyDictionary<string, MacroDefinition> FinalMacros { get; }
    public IReadOnlyList<ResolvedInclude> Includes { get; }
}

public sealed class SymbolicPreprocessingSnapshot
{
    public ConditionalTokenTree Tokens { get; }
    public IReadOnlyList<ConditionalMacroBinding> MacroHistory { get; }
    public IReadOnlyList<ConditionalInclude> Includes { get; }
}
```

Symbolic 模型不能使用单值宏字典。它按源码顺序记录带条件的 `define/undef`、分支进入/合流和 include-site macro environment，从而表示条件重定义、条件 `#undef` 和分支合流后的宏展开。

首个稳定版本支持：

- `#define` 对象宏和函数宏；
- 参数替换、递归展开保护、line continuation；
- `#` stringify、`##` token paste、variadic/`__VA_ARGS__`；
- `#undef`；
- `#if/#ifdef/#ifndef/#elif/#else/#endif`；
- `defined(X)`、整数常量、`!`、`~`、算术/比较/位运算、`&&`、`||`；
- `#include`、Unity `#include_with_pragmas`、include guard、`#pragma once`；
- `#error/#warning/#line` 的结构保存和诊断；
- `__FILE__`、`__LINE__`；
- expansion depth、token count 和 include depth 限制。

必须同时提供：

1. **Active 模式**：按当前 Compilation Context 生成有效 token stream；
2. **Symbolic/Union 模式**：为分支和声明保留 `ConditionExpression`，不展开 variant 笛卡尔积。

三值条件求值：

```text
True     → 当前环境确定有效
False    → 当前环境确定无效
Unknown  → 外部 variant/profile 尚未指定；Union 查询保留，Active 诊断采用配置的默认 profile
```

Active 模式必须遵守 HLSL/C 预处理规则：普通未定义 identifier 在 `#if` 中按 `0` 求值。只有被 Compilation Context 注册为“外部但尚未选择”的 variant、platform、API 或 custom define 才能在 Symbolic 模式中产生 `Unknown`，不能把拼错的任意宏都视作 Unknown。

### 4.5 Variant 与 Compilation Context

```csharp
public sealed class KeywordGroup
{
    public KeywordGroupId Id { get; }
    public IReadOnlyList<string> Alternatives { get; }
    public bool AllowAllDisabled { get; }
    public KeywordScope Scope { get; }
    public ShaderStage Stage { get; }
    public TextSpan DeclarationSpan { get; }
}
```

需要识别：

- `multi_compile`、`shader_feature`；
- `_local` 形式；
- `_vertex/_fragment/...` stage suffix；
- `_` 和 `__` disabled alternative；
- renderer/platform 约束；
- 内建 shortcut pragma 先保留结构，逐项实现其展开表。

不计算全部组合。活动选择必须保证每个 group 至多选择一个 alternative。

Compilation Context 至少包含：

```text
ProjectId
SubShader/Pass identity
Root ProgramRegionId / Compute file
ShaderStage and EntryPoint
Dialect and ShaderTarget
Unity version and editor include identity
Package resolution version
Shader API
Shader Platform
Pipeline profile
Keyword selections
Custom defines
Forced/implicit include configuration
```

同一 Program Region 的 vertex/fragment 等 stage 必须产生不同 context，避免 stage-specific keyword 和 entry point 共用错误缓存。独立 `.hlsl/.cginc` 的上下文选择必须确定：从 `.shader` 映射而来的请求使用 owning root；standalone header 有用户显式 preferred root 时使用该 root；只有一个 reverse root 时直接使用；多个 reverse root 且未选择时，导航/补全使用带条件标记的 union-roots，诊断只发布 context-independent 结果并提示选择 root；完全不可达时使用不带 Unity 隐式输入的 synthetic fallback，并明确标记结果不完整。

### 4.6 HLSL Parser 与语义模型

Parser 采用手写 recursive descent + Pratt expression parser，避免运行时 parser generator，并方便错误恢复和 NativeAOT。

语法实现顺序：

1. token、trivia、identifier、literal；
2. type、declarator、array、semantic、register；
3. function prototype/definition；
4. struct、cbuffer/tbuffer、typedef；
5. block/if/for/while/do/switch/return/discard；
6. unary/binary/conditional/assignment/call/member/index expression；
7. template/resource types；
8. attributes、namespace 和 Unity 常见扩展。

语义层包含：

- lexical scope 和 declaration table；
- local、parameter、field、function、type、macro、cbuffer member；
- built-in scalar/vector/matrix/resource 类型；
- overload set 和转换排序；
- member lookup、swizzle、constructor；
- semantic/register 的结构模型；
- `ConditionalDeclaration` 和 `LogicalSymbol`；
- context-specific binding；
- 物理声明 ID 与 compilation-specific binding ID 分离。

### 4.7 Workspace 与缓存

Workspace 采用原子发布的不可变快照：

```text
WorkspaceSnapshot
├── WorkspaceFolders
├── Documents + open overlays
├── UnityProjects
├── PackageMappings
├── UnityEditorProfiles
├── ShaderLab syntax trees
├── Embedded regions + source maps
├── Typed include/reverse-include graph
├── Program metadata
├── Compilation snapshots
├── Declaration index
└── Confirmed reference index
```

失效规则必须显式化：

- 文档内容改变 → 当前文档 syntax/regions 失效；
- region 前方空白变化 → Source Map 失效，即使 HLSL 内容 hash 未变；
- include 改变 → reverse include closure 失效；
- keyword/profile 改变 → 受影响 Compilation Context 失效；
- Unity Editor identity 改变 → built-in include 依赖失效；
- package mapping 改变 → 相关 package include 依赖失效；
- didClose → 移除 overlay，恢复磁盘版本，不能删除磁盘文件索引。

### 4.8 协议层

协议层只实现使用到的 LSP 3.17 子集：

- `initialize/initialized/shutdown/exit`；
- `$/cancelRequest`；
- `textDocument/didOpen/didChange/didClose/didSave`；
- Completion、Hover、Signature Help、Document Symbol；
- Definition、References、Workspace Symbol；
- Prepare Rename/Rename；
- diagnostics publish；
- `workspace/didChangeConfiguration`、workspace folders。

传输要求：

- 字节级解析 `Content-Length`，不能使用按字符计数的 Reader；
- 支持 CRLF header、未知 header 和连续帧；
- 请求可并发执行，但所有 stdout 写入通过单一 writer queue 串行化；
- request id 同时支持 number/string；
- 取消和 server shutdown 可终止后台工作；
- 未知 request 返回标准 `MethodNotFound`；未知 notification 忽略且不得发送 response；
- Handler 显式注册，不使用反射扫描。

---

## 5. 测试与验收总策略

### 5.1 测试层次

| 层次 | 目的 | 运行频率 |
| --- | --- | --- |
| Unit | Lexer、Parser、Preprocessor、Binder 的局部规则 | 每次提交 |
| Golden | token/tree/diagnostic/symbol 输出稳定性 | 每次提交 |
| Integration | workspace、package、include、variant、overlay | 每次提交 |
| Transcript E2E | 对真实进程发送 LSP frame 并比较响应 | 每次提交 |
| NativeAOT smoke | 发布后验证 initialize 到 shutdown | CI |
| Corpus | Unity built-in、URP/HDRP、第三方 shader 不崩溃 | 每日或发布前 |
| Performance | 冷启动、增量分析、内存和索引时间 | 发布前 |

### 5.2 每个阶段统一完成定义

除阶段专属验收外，每个阶段都必须满足：

- [ ] `dotnet build` 零 error；新增代码零新增 compiler warning；
- [ ] `dotnet test` 全部通过，测试目标统一 `net8.0`；
- [ ] 新增 public 行为具有 unit/integration 测试；
- [ ] Windows NativeAOT smoke 至少在主开发 CI 运行；
- [ ] Linux/macOS AOT 由对应 CI runner 验证；
- [ ] 本阶段新增的每个公开 LSP method 都必须对 NativeAOT 发布物运行 raw transcript，并覆盖其请求、响应及 union DTO 的 source-generated JSON round-trip；
- [ ] 没有反射序列化和 trimming/AOT warning；
- [ ] 取消请求不会发布过期结果；
- [ ] 错误输入不会导致 server 进程退出；
- [ ] 文档和 ADR 随设计变化同步更新。

### 5.3 性能基线

先在固定 CI fixture 和 runner 记录基线，再以相对回归阈值验收，避免依赖开发机绝对速度。建议初始目标：

- NativeAOT 进程启动到读取首帧：不发生显著阻塞；
- `initialize` 在不等待全工作区索引的情况下 500ms 内响应；
- 2,000 行打开文档的前台语法分析 P95 小于 100ms；
- 单文件小改动不触发全工作区重建；
- 10,000 个源文件的 FileCatalog 建立可取消且不阻塞 LSP 主循环；
- 相对上一发布基线，关键场景时间/内存回归超过 20% 时 CI 报警。

绝对目标需以 CI 实测校准并写入 benchmark 配置，不能只写在文档中。

---

## 6. 开发阶段总览

| 阶段 | 里程碑 | 主要可交付物 | 迁移门槛 |
| --- | --- | --- | --- |
| 0 | 重写基线与 AOT Protocol Spike | 新 solution、NativeAOT JSON-RPC、E2E harness | AOT 进程完成 initialize/shutdown |
| 1 | 文本模型和 ShaderLab 宿主前端 | SourceText、lossless parser、Program Regions | 解析 fixture 且 exact round-trip |
| 2 | HLSL 前端和预处理器 | Lexer、macro、condition、parser、SourceMap | 单文件/嵌入 HLSL 可产生稳定 syntax |
| 3 | Unity Workspace 和 Compilation Context | multi-root、Packages、Editor、typed include graph、variant | 打开真实 Unity fixture 可解析 include closure |
| 4 | Binder 和类型系统 | scopes、symbols、overloads、conditional binding | 本地及 include 符号可准确绑定 |
| 5 | 第一批编辑功能 | Sync、Symbols、Completion、Hover、Signature | 日常只读编辑体验可用 |
| 6 | 导航、索引和诊断 | Definition、References、Workspace Symbol、Diagnostics | 跨文件及跨 region 导航可验收 |
| 7 | 安全 Rename | Prepare Rename、冲突检查、WorkspaceEdit | 官方关键 rename 场景通过 |
| 8 | 硬化、迁移和发布 | corpus、性能、跨平台 AOT、legacy 切换 | v2 成为默认可执行程序 |

建议设置三个可降级发布切线：

- **Preview（Phase 5）**：Active-only、只读编辑功能；Symbolic/Union 使用 feature gate；
- **Navigation Beta（Phase 6）**：开放 Definition/References/Diagnostics；后台索引不完整时明确等待或降级；
- **Stable（Phase 8）**：Rename 通过完整性屏障后解除 feature gate，完成四平台 AOT。

单个 Union、Package fallback 或 Rename 任务延期时，不应阻塞 Active-only dogfood。

---

## 7. 分阶段实施计划

## Phase 0：重写基线与 NativeAOT Protocol Spike

### 目标

在任何语言功能之前证明协议、序列化、并发和发布链可在 NativeAOT 下工作，避免最后再次遇到协议框架阻塞。

### ToDo

#### 工程和边界

- [x] 新建 `ShaderLab.V2.sln` 及五个生产项目；
- [x] 新建对应 `net8.0` 测试项目；
- [x] 添加 `Directory.Build.props`，统一 nullable、warnings、deterministic build；
- [x] 冻结 legacy：只接受阻塞性修复，不再添加语义功能；
- [x] 建立 ADR：重写决策、项目依赖、NativeAOT、snapshot 模型；
- [x] 添加架构测试，禁止 Core 引用 Protocol/Server。

#### JSON-RPC/LSP Spike

- [x] 实现 `Content-Length` frame reader/writer；
- [x] 实现 request、notification、response、error envelope；
- [x] 实现显式 method router；
- [x] 实现单 writer channel；
- [x] 实现 request cancellation map；
- [x] 实现 `initialize/initialized/shutdown/exit`；
- [x] 实现最小 server capabilities；
- [x] 配置 `JsonSerializerContext`；
- [x] 确保日志不写 stdout；
- [x] 添加异常边界，单个 Handler 失败只返回 JSON-RPC error。

#### E2E Harness 和 CI

- [x] 用 C# 测试进程启动 server 并发送 raw LSP frames；
- [x] 覆盖分片输入、粘包、连续帧、UTF-8 body、错误长度；
- [x] 覆盖 number/string id、未知 method、取消请求；
- [x] 添加 Windows/Linux/macOS build matrix；
- [x] 添加至少 `win-x64` 的 NativeAOT smoke，随后扩展全部 RID。

### 验收测试

- [x] `initialize → initialized → shutdown → exit` transcript 完整通过；
- [x] NativeAOT 二进制能响应 initialize，不发生反射/DryIoc 崩溃；
- [x] 100 个并发 echo 测试响应 JSON 不交叉；
- [x] 取消一个长请求不会影响其他请求；
- [x] stdout 中每个字节都属于合法 LSP frame；
- [x] malformed frame 产生受控退出或协议错误，不出现未处理异常堆栈污染 stdout。

### 阶段出口

只有 NativeAOT transcript 在 CI 中稳定通过后才进入 Phase 1。

---

## Phase 1：文本基础设施和 ShaderLab 宿主前端

### 目标

建立所有语言功能共享的文本、位置、token、诊断和宿主语法基础，并准确提取嵌入 Program/Include Region。

### ToDo

#### 最小文档纵向链路

- [ ] 在 Protocol/Server 中接入 `didOpen/didChange/didClose`；
- [ ] 将 document version 和 SourceText 原子存入最小 document store；
- [ ] 接入第一版 Document Symbol，只返回 ShaderLab 宿主结构；
- [ ] 添加真实进程的 open/change/documentSymbol E2E transcript。

#### SourceText

- [ ] 实现 immutable `SourceText` 和 line-start table；
- [ ] 实现 offset ↔ UTF-16 `LinePosition`；
- [ ] 实现 ordered incremental `TextChange`；
- [ ] 实现 `TextSpan`、`TextLocation`、`SourceRange`；
- [ ] 添加越界和 stale version 保护。

#### ShaderLab Lexer

- [ ] 定义 token/trivia/diagnostic 模型；
- [ ] 识别 identifier、number、string、brace、command keyword；
- [ ] 保留 whitespace、line ending、comment；
- [ ] 识别 Program/Include block 开始和结束；
- [ ] 对 unterminated string/comment/block 产生恢复 token；
- [ ] 允许未知 command 进入 syntax tree。

#### ShaderLab Parser

- [ ] 实现 Shader、Properties、SubShader、Pass 等核心结构；
- [ ] 实现 render-state command 的通用结构；
- [ ] 实现 Tags、Fallback、UsePass、CustomEditor；
- [ ] 实现 error node、missing token、同步点恢复；
- [ ] 实现 `EmbeddedRegionDescriptor`；
- [ ] 实现 syntax tree exact round-trip；
- [ ] 暴露 completion 所需的 expected token set。

### 验收测试

- [ ] LF/CRLF/CR 和非 BMP 字符位置映射测试通过；
- [ ] 多个 incremental edit 与最终 full text 相同；
- [ ] 所有 ShaderLab fixture 满足 `tree.ToFullString() == input`；
- [ ] 同一文件中的多个 Program Region 具有不同 ID、range 和 kind；
- [ ] 在 block 前插入空白后，内容不变但 host range/source-map version 更新；
- [ ] 不完整 Properties、Pass、HLSLPROGRAM 不崩溃并保留后续节点；
- [ ] Parser golden 测试覆盖正常、第三方和 malformed shader。

### 阶段出口

Document Symbol 可以只依赖 ShaderLab syntax tree 正确列出 Shader/SubShader/Pass/Property/Region，暂不要求 HLSL 语义。

---

## Phase 2：HLSL Lexer、Preprocessor、Parser 和 Source Map

### 目标

让单独 `.hlsl/.cginc/.compute` 和 `.shader` 内嵌 Program Region 都能形成可恢复的 HLSL syntax/preprocessing snapshot。

### ToDo

#### HLSL Lexer

- [ ] 实现 keyword、identifier、literal、operator、punctuation；
- [ ] 保留 trivia 和 directive line；
- [ ] 处理 numeric suffix、vector/matrix 类型名；
- [ ] 处理 line continuation；
- [ ] 添加错误 token 和进度保证，任何输入循环都必须推进。

#### Preprocessor

- [ ] 实现 directive parser；
- [ ] 实现对象宏和函数宏；
- [ ] 实现参数展开、`#`、`##`、variadic；
- [ ] 实现 expansion recursion/depth 限制；
- [ ] 实现条件表达式 parser 和三值 evaluator；
- [ ] 实现 include、include guard、pragma once；
- [ ] 实现 active/inactive/unknown region；
- [ ] 分离 Active snapshot 与 Symbolic conditional token/macro history；
- [ ] 实现 Source Map segment 和每 token expansion-origin chain 传播；
- [ ] 记录 macro definition/reference 位置；
- [ ] 未解析 include 产生可恢复诊断而不是终止。

#### HLSL Parser

- [ ] 实现 declaration/type/declarator；
- [ ] 实现 function、struct、cbuffer、typedef；
- [ ] 实现 statement；
- [ ] 实现 Pratt expression parser；
- [ ] 实现 semantic、register、attribute；
- [ ] 实现 resource/template type；
- [ ] 建立 syntax diagnostic 和错误恢复；
- [ ] 支持 completion speculative parse/expected syntax category。

### 验收测试

- [ ] 宏参数、嵌套展开、递归宏、`#`/`##` golden 测试通过；
- [ ] stringify、token-paste、重复参数替换和 synthetic token 的 origin/mapping 测试通过；
- [ ] 条件宏重定义、条件 `#undef`、分支内 include 和分支合流后展开测试通过；
- [ ] `#if/#elif/#else` 在 True/False/Unknown 环境下结果正确；
- [ ] malformed directive 和未闭合 conditional 不崩溃；
- [ ] include cycle、macro bomb 和超深 include 被限制并报告诊断；
- [ ] `.shader` 内 HLSL 诊断位置准确映射回 host；
- [ ] 同内容 region 前移后，新位置映射正确；
- [ ] HLSL parser 对选定 Unity/URP fixture 可生成稳定 golden tree；
- [ ] fuzz/property 测试保证任意输入可终止且不抛未处理异常。

### 阶段出口

可对打开文件发布词法、预处理和语法诊断，但还不发布“未定义符号”等语义诊断。

---

## Phase 3：Unity Workspace、Packages、Include Graph 和 Variant

### 目标

将物理文件、open buffer、Unity Project、Package 和 Editor built-in include 组合成可复现的 Compilation Context。

### ToDo

#### Workspace

- [ ] 使用 `initialize.workspaceFolders/rootUri` 建立 multi-root；
- [ ] 实现 FileCatalog，轻量枚举支持的扩展名；
- [ ] 实现 open-buffer overlay；
- [ ] didClose 后恢复磁盘版本；
- [ ] 实现 `workspace/didChangeWatchedFiles` 及文件创建、删除、重命名监听入口；
- [ ] 所有扫描支持取消和 ignore 规则。

#### Unity Project/Editor 发现

- [ ] 通过 `Assets/Packages/ProjectSettings` 识别 project root；
- [ ] 读取 `ProjectVersion.txt`；
- [ ] 配置的 `unityEditorPath` 优先；
- [ ] 可选探测 Unity Hub/常见安装位置；
- [ ] 定位 `CGIncludes` 和 `Resources/CGIncludes`；
- [ ] 找不到 Editor 时启用 static built-in fallback；
- [ ] 将 editor path/version/include fingerprint 纳入 cache key。

#### Package 发现

- [ ] 读取 companion-generated mapping（若存在）；
- [ ] 读取 `Library/PackageManager/projectResolution.json`；
- [ ] 解析 embedded package；
- [ ] 解析 `manifest.json` 和 `packages-lock.json`；
- [ ] 支持 registry/git/local/tarball/built-in/global-cache fallback；
- [ ] 支持 `package@version` 和 fingerprint 目录；
- [ ] 对 mapping 来源和失败原因可诊断。

#### Typed Include Graph

- [ ] 实现 relative/package include resolution；
- [ ] 实现 `#include_with_pragmas`，使 include 中允许的 pragma 参与 Program Metadata；
- [ ] 每条条件 include 保存 include-site macro environment；
- [ ] 实现 `CGINCLUDE/HLSLINCLUDE` 共享边，并保存 SubShader/Pass 作用域、源码顺序和适用 Program Region；
- [ ] 实现可配置 `Assets/ShaderConfig.hlsl` forced include；
- [ ] 实现 CGPROGRAM 常用 implicit includes；
- [ ] 实现 surface shader implicit includes；
- [ ] 保存 reverse edges、provenance 和 editability；
- [ ] 对 package/editor 文件标记 read-only/non-user；
- [ ] 实现 preferred root compilation context。

#### Program Metadata 和 Variant

- [ ] 从每个 Program Region 提取 `#pragma`、target、entry point、defines；
- [ ] 建立 `KeywordGroup` 和 disabled alternative；
- [ ] 识别 global/local/stage scope；
- [ ] 建立 keyword → Program Region 反向索引；
- [ ] 实现 active profile 默认值和 workspace 配置；
- [ ] 实现 `workspace/didChangeConfiguration` 后定向失效；
- [ ] 保留 Symbolic condition，不枚举组合。

### 验收测试

- [ ] 两个 workspace folder 中同名文件不互相污染；
- [ ] 未保存 overlay 优先于磁盘文件；didClose 后恢复磁盘定义；
- [ ] embedded、registry、git、local、tarball、built-in、global-cache 和 fingerprint package fixture 均能解析 `Packages/...`；
- [ ] Unity Editor 不存在时 server 正常运行并使用静态数据；
- [ ] Editor 目录改变后依赖 compilation 失效；
- [ ] 同一 `.shader` 的两个 Program Region 使用各自 pragma/keyword group；
- [ ] `multi_compile _ LOW HIGH` 正确表示三选一；
- [ ] 同组冲突产生 suppressed/conflict 状态；
- [ ] include cycle 可报告完整链路；
- [ ] shared/forced/implicit include 均在图中显示正确 edge kind；
- [ ] include 文件中的 keyword pragma、两个不同 host scope 的 shared block 和条件 include 均产生正确 metadata/反向失效；
- [ ] 同一 region 的 vertex/fragment context 因 stage keyword/entry point 得到不同结果；
- [ ] 同一 header 在两个 root 下具有不同宏时，preferred/union/synthetic 策略结果确定。

### 阶段出口

给定文件和光标位置，可以确定 Program Region，并构造可打印、可比较、可测试的完整 Compilation Context。

---

## Phase 4：声明、Binder 和类型系统

### 目标

建立 Completion、Hover、Definition、References 和 Rename 共用的符号身份与绑定事实来源。

### ToDo

#### Declaration/Scope

- [ ] 建立 global/function/block/struct/cbuffer scope；
- [ ] 收集 type、function、parameter、variable、field、macro declaration；
- [ ] 为物理 declaration 分配稳定 ID；
- [ ] 建立 overload set；
- [ ] 建立 ShaderLab property、Pass、UsePass 等宿主符号；
- [ ] 每个 declaration 保存 `ConditionExpression`。

#### 类型系统

- [ ] 标量/vector/matrix 类型；
- [ ] struct、array、function、resource/template 类型；
- [ ] alias/typedef；
- [ ] swizzle member；
- [ ] numeric conversion 和 rank；
- [ ] function overload resolution；
- [ ] error/unknown type 传播，避免级联诊断。

#### Binder

- [ ] lexical lookup；
- [ ] member/type/function lookup；
- [ ] include closure lookup；
- [ ] context-specific binding；
- [ ] macro definition/reference binding；
- [ ] Active 与 Union candidate query；
- [ ] ambiguous/unresolved result；
- [ ] 同一 header 在多 root context 的 binding 去重模型。

#### Built-in 数据

- [ ] 校验并迁移现有 JSON 数据；
- [ ] 区分 fallback documentation data 和真实 source declaration；
- [ ] HLSL identifier 和 macro 明确使用 `StringComparer.Ordinal`；ShaderLab keyword 的大小写规则单独建模；
- [ ] Unity/URP profile 决定哪些 built-in 可见；
- [ ] 建立数据版本和生成来源说明。

### 验收测试

- [ ] local shadowing、parameter、field、global lookup 正确；
- [ ] overload resolution 覆盖 exact、promotion、ambiguous、no-match；
- [ ] vector swizzle 和 constructor 类型正确；
- [ ] unrelated root 中同名函数不会被绑定为同一符号；
- [ ] common header declaration 可在多个 root context 中被引用；
- [ ] Active 模式排除 False，Union 模式保留 Unknown 并携带条件；
- [ ] 错误类型不会导致大量重复级联诊断；
- [ ] built-in fallback 在无 Editor 环境下可用于 Hover/Completion；
- [ ] `Foo` 与 `foo` 在 HLSL 中不绑定为同一符号，ShaderLab keyword 大小写行为有独立测试。

### 阶段出口

所有后续功能只能调用 Binder/Index API，不允许自行正则扫描同名文本。

---

## Phase 5：第一批编辑功能

### 目标

交付可日常试用的只读智能编辑体验，并用真实 LSP transcript 验证快照一致性。

### ToDo

#### Document Sync 和 Document Symbol

- [ ] 在 Phase 1 最小链路上补齐 didSave、multi-root snapshot 和取消传播；
- [ ] 忽略 stale document version；
- [ ] Document Symbol 返回 Shader/SubShader/Pass/Property；
- [ ] HLSL 文件返回 struct/function/cbuffer/global；
- [ ] 嵌入 HLSL symbol 的 range 映射回 host。

#### Completion

- [ ] Parser expected-token 驱动 ShaderLab keyword completion；
- [ ] HLSL scope symbol completion；
- [ ] member/swizzle completion；
- [ ] type/function/macro/built-in completion；
- [ ] pragma、keyword group 和 include path completion；
- [ ] fuzzy ranking 迁移并增加上下文权重；
- [ ] detail 中显示来源、条件和 active/suppressed 状态；
- [ ] incomplete/retrigger 支持。

#### Hover

- [ ] declaration/type/signature/documentation；
- [ ] macro replacement 和定义位置；
- [ ] 条件定义显示 condition；
- [ ] ShaderLab command/property/Pass hover；
- [ ] package/editor 来源标记。

#### Signature Help

- [ ] 基于 syntax tree 确定 invocation 和 active parameter；
- [ ] 展示 overload set；
- [ ] 根据已绑定参数选择 active signature；
- [ ] 支持嵌套调用和不完整表达式。

### 验收测试

- [ ] 每个功能有 Core service unit test 和 raw LSP E2E transcript；
- [ ] 光标在 Program Region 时使用该 region 的 Compilation Context；
- [ ] inactive/suppressed keyword 不伪装成普通 active symbol；
- [ ] ShaderLab completion 在 malformed 文件仍返回 expected keywords；
- [ ] 嵌套 `foo(bar(1, 2), baz())` active parameter 正确；
- [ ] 未保存文档修改立即反映在 Completion/Hover/Symbol；
- [ ] 响应取消或版本过期后不发布旧结果。

### 阶段出口

选择至少一个真实 Unity Built-in/URP 示例项目进行 dogfood，连续使用一周；同时运行固定操作脚本和请求 stress suite。验收记录必须包含项目 commit、请求数量、server crash/hang 为 0、Source Map 位置漂移为 0，以及已分类的非阻塞错误清单。

---

## Phase 6：Definition、References、Workspace Index 和 Diagnostics

### 目标

完成绑定准确的跨文件导航，并建立可增量失效的索引和诊断管线。

### ToDo

#### Declaration/Reference Index

- [ ] 启动只构建 FileCatalog，不阻塞 initialize；
- [ ] 优先分析打开文件及 include closure；
- [ ] 后台按优先级分析 project files；
- [ ] declaration name/kind → declaration IDs；
- [ ] declaration ID + context → confirmed references；
- [ ] reverse include 和 reverse context dependency；
- [ ] 文件更新时原子替换该文件索引贡献；
- [ ] didClose 不删除磁盘索引；
- [ ] 索引任务可取消并限制并发。

#### Definition

- [ ] local/member/function/macro definition；
- [ ] include file definition；
- [ ] ShaderLab property/Pass/UsePass definition；
- [ ] Active 默认返回有效候选；
- [ ] Union/Unknown 可返回多个 `LocationLink`；
- [ ] package/editor definition 允许导航但标记 read-only。

#### References/Workspace Symbol

- [ ] 只返回 confirmed bound references；
- [ ] 支持 declaration inclusion 选项；
- [ ] 多 root context 结果按物理 range 去重；
- [ ] Workspace Symbol 支持 name/kind/fuzzy ranking；
- [ ] 未分析文件通过按需分析或 LSP partial-result/work-done progress 完成；`WorkspaceSymbol` 响应本身不使用不存在的 incomplete 字段。

#### Diagnostics

- [ ] syntax/preprocessor/include diagnostics；
- [ ] duplicate/unresolved/ambiguous symbol；
- [ ] type mismatch、argument count、invalid member；
- [ ] variant group conflict；
- [ ] diagnostics debounce、version 和 cancellation；
- [ ] Active Context 发布确定性诊断；
- [ ] Unknown variant 不把可能有效的分支误报为错误；
- [ ] 跨 context 重复诊断按物理 range 和 code 去重。

### 验收测试

- [ ] Definition 覆盖 local、header、package、built-in、macro；
- [ ] Unknown variant 返回多个条件候选而不是随机一个；
- [ ] 同名无关符号的 References 不互相污染；
- [ ] common header 被多个 root 使用时引用完整且物理范围不重复；
- [ ] 修改 include 后只失效 reverse closure；
- [ ] didClose 后 Definition 恢复到磁盘内容；
- [ ] 快速连续输入只发布最后 document version 的 diagnostics；
- [ ] 10,000 文件 fixture 索引时 server 仍能响应 Hover/Completion；
- [ ] rg 不存在时功能不受影响，因为正确性不再依赖外部文本搜索。

### 阶段出口

现有 legacy Definition/References/Diagnostics 的核心用例全部迁移，并增加绑定准确性场景后，v2 才可进入 Rename。

---

## Phase 7：安全 Rename

### 目标

只对 Binder 确认属于同一逻辑符号族的可编辑引用生成 WorkspaceEdit。

### ToDo

#### Prepare Rename

- [ ] 拒绝 keyword、literal、inactive-only ambiguity；
- [ ] 拒绝不可重命名 built-in；
- [ ] 判断 package/editor/read-only declaration；
- [ ] 返回精确 identifier range 和 placeholder。

#### Rename Planning

- [ ] 在 rename request 中验证 `newName` 的 lexical legality；
- [ ] 解析目标 physical declaration/logical symbol；
- [ ] 建立索引完整性屏障：按需完成并锁定所有相关 reverse-root context snapshot；无法证明完整时拒绝 rename；
- [ ] 收集所有相关 Compilation Context；
- [ ] 收集 confirmed references；
- [ ] 按 URI/range 去重；
- [ ] 排除注释、字符串和不同绑定的同名 token；
- [ ] 对 shadowing、overload、macro 冲突做 preflight；
- [ ] 如果完整 logical rename 需要修改 package/editor/read-only 文件，默认整体拒绝，不静默生成部分 rename；
- [ ] 对 open overlay 使用对应 document version；
- [ ] 使用 `WorkspaceEdit.documentChanges` 和 `OptionalVersionedTextDocumentIdentifier`，不用无法携带版本的 `changes`；
- [ ] 返回前重新核对 snapshot/document version，发生竞态时取消并要求客户端重试；
- [ ] 生成按 URI 分组且 range 倒序安全应用的 WorkspaceEdit。

#### ShaderLab Rename

- [ ] property declaration 和同 shader property reference；
- [ ] Pass name/UsePass 的 Unity normalization 规则；
- [ ] Shader 名称引用按明确支持范围实现；
- [ ] 宿主和嵌入 HLSL 跨 Source Map 编辑。

### 验收测试

- [ ] 同文件 scope shadowing 只修改目标绑定；
- [ ] 不同 shader/compute 中同名定义互不修改；
- [ ] common header 场景跨 `.shader/.compute/.hlsl` 正确修改；
- [ ] 同一物理引用由多个 context 到达时只产生一次 edit；
- [ ] logical rename 涉及 package/editor read-only 文件时整体拒绝，并返回明确不可编辑原因；
- [ ] open unsaved buffer 使用 `documentChanges` 携带的精确版本；edit 计算期间再次修改文档时 rename 被拒绝而非返回 stale edit；
- [ ] 预处理 macro rename 不修改字符串、注释或非同一宏；
- [ ] 应用 WorkspaceEdit 后重新解析、绑定，无新增 syntax/binding error；
- [ ] 移植 ReSharper Unity 中 unrelated/common-header rename 测试思路。

### 阶段出口

Rename 只有在测试证明无文本同名替换路径后才能声明稳定。

---

## Phase 8：硬化、迁移和跨平台发布

### 目标

将 v2 变成默认 server，完成 corpus、性能、NativeAOT、文档和 legacy 迁移。

### ToDo

#### Corpus 和兼容性

- [ ] 建立 Unity Built-in、URP、HDRP、第三方 shader corpus；
- [ ] 引入/改写 ReSharper Unity fixture 类别并保留适用许可归属；
- [ ] no-crash corpus runner；
- [ ] 未支持 syntax 统计和优先级报告；
- [ ] 对多个 Unity LTS 版本验证 Editor include/package resolution；
- [ ] Windows 路径大小写、Linux/macOS 大小写和 symlink 测试。

#### 性能和稳定性

- [ ] startup、parse、preprocess、bind、index benchmark；
- [ ] bounded cache 和内存压力测试；
- [ ] 取消风暴、快速输入、文件批量变更 stress test；
- [ ] include/macro/variant complexity limit；
- [ ] 长时间 dogfood 和 crash dump 分类；
- [ ] 性能基线接入 CI 回归报警。

#### NativeAOT 和发布

- [ ] `win-x64`、`linux-x64`、`osx-x64`、`osx-arm64` 发布；
- [ ] 所有 RID 执行真实二进制 transcript smoke；
- [ ] 无 trimming/AOT warning；
- [ ] 生成 checksum 和版本信息；
- [ ] 发布包包含配置 schema、license、third-party notices；
- [ ] 验证无 .NET runtime 环境可运行。

#### Legacy 迁移

- [ ] 比较 v2 与 legacy 功能矩阵；
- [ ] 迁移仍有价值的 static data/fuzzy matcher/tests；
- [ ] README 和安装文档切换到 v2；
- [x] 旧 `implementation-plan.md` 标记 deprecated，并在迁移时再次确认链接和历史状态；
- [ ] 旧 Server 移入 `legacy/` 或在一个稳定版本后删除；
- [ ] 保留迁移说明和配置兼容表。

### 验收测试

- [ ] corpus runner 无 crash/hang；
- [ ] 四个 RID 对所有稳定公开 method（包括 references、rename、diagnostics）的 NativeAOT transcript 通过；
- [ ] 无 Unity Editor 的干净环境可运行；
- [ ] Unity 版本/Package mapping 改变后缓存正确失效；
- [ ] 关键性能指标不超过批准的基线阈值；
- [ ] 所有稳定功能都有 LSP E2E 测试；
- [ ] 安装文档可由一台新机器从零复现。

### 阶段出口

v2 成为仓库和 Release 的默认可执行程序；legacy 不再接收功能开发。

---

## 8. 配置模型草案

```json
{
  "shaderlab": {
    "unity": {
      "editorPath": null,
      "projectRoot": null,
      "packageResolutionFile": null
    },
    "analysis": {
      "mode": "active",
      "diagnostics": true,
      "maxIncludeDepth": 64,
      "maxMacroExpansionDepth": 128
    },
    "variant": {
      "shaderApi": "d3d11",
      "shaderPlatform": "desktop",
      "pipeline": "auto",
      "keywords": [],
      "customDefines": {}
    },
    "includes": {
      "additionalPaths": [],
      "shaderConfig": "Assets/ShaderConfig.hlsl",
      "enableShaderConfig": false
    },
    "completion": {
      "builtins": true,
      "wordCompletion": false
    }
  }
}
```

规则：

- 配置缺失时必须可运行；
- `editorPath` 不存在只产生 warning 并降级；
- active profile 必须内部一致，不允许同时选择互斥 API/platform；
- variant keyword 必须按 Program Region 的 group 校验；
- 影响 Compilation Context 的配置变更必须触发定向失效。

---

## 9. 风险登记与缓解措施

| 风险 | 影响 | 缓解 |
| --- | --- | --- |
| HLSL/Unity 宏复杂度高 | Parser/Binder 输入不准确 | Preprocessor 先行；复杂度上限；真实 CGIncludes corpus |
| Unity 内部 package 文件格式变化 | Packages include 失效 | 多来源 resolver；provenance；companion mapping 优先；降级 |
| 同一 header 多 context 导致索引膨胀 | 内存和重复结果 | 物理 syntax 共享，binding 按 context 缓存，引用按物理 range 去重 |
| Union 条件爆炸 | 查询延迟和内存增长 | 不枚举组合；规范化条件；节点/深度预算；默认 Active 模式 |
| Source Map 漂移 | 错误跳转和危险 rename | map version；host range 参与 cache key；whitespace-shift 测试 |
| NativeAOT 在末期才发现阻塞 | 重复协议层失败 | Phase 0 即 AOT；每阶段持续 smoke |
| Binder 不完整却过早开放 Rename | 误改代码 | Rename 放到 Phase 7；只接受 confirmed bindings |
| 全量索引阻塞 initialize | 编辑器启动差 | initialize 后台索引；打开文件/include closure 优先；可取消 |
| 静态 built-in 数据过时 | Hover/Completion 不准确 | 明确 fallback 身份；Editor/profile 动态数据优先；版本化生成 |

---

## 10. 建议的首批 ADR

- `ADR-0001-v2-rewrite.md`：为何并行重写而非原地扩展；
- `ADR-0002-nativeaot-protocol.md`：为何自实现有限 JSON-RPC/LSP；
- `ADR-0003-polyglot-source-map.md`：ShaderLab host + embedded HLSL；
- `ADR-0004-compilation-context.md`：Program Region 和 context identity；
- `ADR-0005-variant-model.md`：Active + Symbolic Union、互斥 keyword group；
- `ADR-0006-workspace-snapshots.md`：不可变 snapshot、取消和失效；
- `ADR-0007-symbol-identity.md`：physical declaration、logical symbol 和 binding identity。

---

## 11. 开始实施时的前 20 项任务

这是进入开发后的推荐执行顺序：

1. [x] 创建 `ShaderLab.V2.sln`；
2. [x] 创建五个生产项目和测试项目；
3. [x] 统一测试目标为 `net8.0`；
4. [x] 添加 build/analyzer/AOT 公共配置；
5. [x] 写 ADR-0001、0002、0003；
6. [x] 实现 byte-based `Content-Length` reader；
7. [x] 实现 single-writer response queue；
8. [x] 建立 `System.Text.Json` source-generated context；
9. [x] 实现 initialize/shutdown/exit；
10. [x] 建立 raw transcript E2E harness；
11. [x] 发布并运行第一个 NativeAOT smoke；
12. [ ] 实现 `SourceText` 和 UTF-16 line map；
13. [ ] 实现 incremental `TextChange`；
14. [ ] 定义通用 token/trivia/diagnostic；
15. [ ] 实现 ShaderLab block-aware lexer；
16. [ ] 提取 Embedded Program/Include Regions；
17. [ ] 实现 exact round-trip 测试；
18. [ ] 实现 ShaderLab Parser 最小 Shader/SubShader/Pass；
19. [ ] 实现 error recovery 和 malformed fixture；
20. [ ] 实现第一个 Document Symbol vertical slice。

完成前 20 项后，项目已经拥有一条真实可运行的纵向链路：

```text
NativeAOT process
→ LSP framing
→ document sync
→ SourceText
→ ShaderLab syntax
→ document symbols
→ LSP response
```

这条链路应作为后续每一阶段持续集成的基础，而不是等所有 Core 完成后再连接 Server。

---

## 12. 最终完成标准

v2 只有同时满足以下条件才视为重写完成：

- [ ] 所有公开 LSP 功能消费同一版本的 Workspace/Compilation Snapshot；
- [ ] 没有基于全局同名文本替换的 References/Rename；
- [ ] `.shader` 的每个 Program Region 都有独立 Compilation Context；
- [ ] Package、Editor、shared/implicit/forced include 都进入 typed include graph；
- [ ] Active variant 可配置，Unknown variant 导航可返回条件候选；
- [ ] Editor 不存在时可完整启动并提供降级功能；
- [ ] didClose、文件变化、package/editor/profile 变化均有明确失效测试；
- [ ] 所有目标平台的 NativeAOT 二进制通过真实进程 E2E；
- [ ] Rename 仅作用于 confirmed bound references，并通过跨 root/header 测试；
- [ ] legacy 可以被移除而不会丢失已声明的稳定功能。
