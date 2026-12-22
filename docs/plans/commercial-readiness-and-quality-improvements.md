# ShaderLab LS 质量审查与商业项目适配改进计划

状态：M1～M5（`IMP-01`～`IMP-18`）已全部完成并验证通过（2026-12-22，全量 3,014 项测试 + Windows `win-x64` Native AOT 实测 + 大型商业 Unity 项目只读前后对比全绿）。
任务 ID（`IMP-01`～`IMP-18`）作为后续 PR、测试回归、性能对比与文档同步的追踪键。

> 注：本计划独立于历史 [shaderlab-ls计划文档.md](../../shaderlab-ls计划文档.md) 与 [References 与工作区索引改造计划](reference-index-modernization.md)。每完成一个里程碑后，按 `IMP-18` 的清单同步更新既有文档中的状态、能力矩阵与限制说明。

---

## 一、背景与实测基线

在代码全量 Review 及大型商业 Unity 工程（711 个 `.shader`、197 个 `.hlsl`、70 个 `.cginc`、32 个 `.compute`）只读验证中，确认当前架构基础扎实（Native AOT 兼容、0 警告、2,969 项单测、不可变快照 + 提交门禁一致性模型），但在真实商业 Shader 场景下存在以下突出瓶颈：

1. **性能与调度**：`ComposedHlsl` 对每个区域做双倍 Parse/Bind；`didChange` 在单调度线程上同步全量重算本文件与所有已打开依赖方（实测单次编辑阻塞后续 Hover 达 ~3.5s）；`SignatureCallSiteLocator.Anchor` 对 `composition.Map` 做 O(Calls × MapSize) 线性扫描，在 URP 头文件上高频打爆预算。
2. **商业项目兼容性**：`IncludeResolver` 对 `file://` 相对包路径和 SemVer 预发布版本解析失败，且反复 JSON 解析包清单；`GuardedPreprocessor` 遗漏 `#pragma kernel`/`surface`/`instancing_options` 等高频指令，导致 Compute Shader 100% 降级；词法/语法器在 UTF-8 BOM（实测 94 个文件）、`[Header(Properties ...)]`、以及独立宏 `UNITY_BRANCH` 后接 `if` 处报错或降级。
3. **日常编辑体验**：Completion 超 512 候选直接抛异常返回空；`.hlsl`/`.cginc`/`.compute` 的 `DocumentSymbol` 恒为空；内置函数文档仅包含 `normalize` 一个函数；`LocalRename` 在真实 Unity Shader 中可用率接近 0%；References 默认关闭或易卡在 `Building`。
4. **工程卫生与文档**：`src/*/packages.lock.json` 残留 AOT `win-x64` 状态导致 `--locked-mode` 还原失败；部分单测存在并发负载 5s 超时抖动；`README.md` 与 `HoverProvider.cs` 部分文案滞后于当前能力。

---

## 二、约束与非目标

1. **保持既有工程不变量**：全部生产项目继续保持 `IsAotCompatible=true`、`TreatWarningsAsErrors=true`、零反射（`JsonSerializerContext` 源生成），以及输出写锁内的快照/配置/依赖新鲜度提交校验。
2. **保持 Fail-Closed 语义原则**：不猜测未选定的宏变体或重载，不做伪语义绑定；降级与截断必须通过标准 LSP 字段（如 `isIncomplete: true`）或明确提示告知用户。
3. **商业工程严格只读**：所有变更类、编辑类、文件监听类验证必须在隔离合成项目中完成；公开报告仅记录路径/计数/耗时/哈希摘要，不提交商业源码正文。
4. **分阶段可独立验收**：每个里程碑独立提交与验收，通过全量单测、Release 构建、Native AOT 发布烟测及商业项目只读对比门禁。

---

## 三、里程碑总览

| 里程碑 | 包含任务 | 核心目标与用户可感知收益 | 退出门禁 |
|---|---|---|---|
| **M1 工程基线与性能热路径** | `IMP-01`～`IMP-04` | 构建还原恢复绿灯；大文件打开/分析耗时与内存显著下降；`SignatureHelp` 摆脱预算耗尽 | `--locked-mode` 通过；全单测稳定 0 失败；商业大文件 `didOpen` 与 `signatureHelp` 对比基准显著提升 |
| **M2 商业 Unity 兼容性修复** | `IMP-05`～`IMP-08` | Compute Shader、URP 包依赖、BOM 文件、`[Header(...)]` 与 `UNITY_BRANCH` 均正常解析与预处理 | 新增合成回归全通过；商业项目 Corpus 错误/警告与不完整预处理日志大幅下降 |
| **M3 交互响应与核心编辑体验** | `IMP-09`～`IMP-12` | 编辑不卡顿；Completion 不再因超限返空；`.hlsl` 大纲可用；常用 HLSL 内置函数与结构体 Hover 可用（Markdown 渲染） | 编辑后交互延迟 P95 达标；大纲/补全/悬停协议测试与 Neovim 验收通过 |
| **M4 References、Rename 与扩展 LSP** | `IMP-13`～`IMP-15` | 开箱可用单文档 References；`LocalRename` 覆盖真实 Shader 局部变量；新增 DocumentLink/Folding/Highlight/SemanticTokens | 回归测试 + 商业只读 References 命中率与耗时验证通过 |
| **M5 生态扩展、架构收敛与文档同步** | `IMP-16`～`IMP-18` | 跨平台 Unity 探测与 VS Code 扩展；`Analysis/` 公共基础设施收敛；全仓库历史文档与文案同步一致 | 跨平台单测 + AOT 发布验收 + `README.md`/计划文档一致性复核 |

---

## 四、详细任务清单

### Milestone 1：工程基线与核心性能热路径（P0）— 已完成（2026-12-22）

#### `IMP-01` 修复 NuGet 锁文件状态与并发测试超时抖动 — P0
- [x] 将 `src/*/packages.lock.json` 恢复为与 `tests`/`tools` 一致的无 RID 常规开发基线，验证 `dotnet restore ShaderLab.sln --locked-mode` 干净通过。
- [x] 验证 Native AOT 发布使用 `-p:NuGetLockFilePath=obj/aot.packages.lock.json` 隔离临时锁文件，不再污染 Git 追踪的 `packages.lock.json`（待 M5 `IMP-18` 同步写入 `README.md`）。
- [x] 修复 `tests/ShaderLab.Tests/HlslParserTests.cs` 中 `MissingMemberClassificationBoundsWideTreesAndHonorsCancellation` 在并发测试负载下偶发 5s 超时的问题（参数化 `Check(..., timeoutSeconds: 30)`）。
- **入口**：`src/*/packages.lock.json`、`Directory.Build.props`、`tests/ShaderLab.Tests/HlslParserTests.cs`。
- **验收**：`dotnet restore --locked-mode`、Release 构建（0 警告 0 错误）、连续全量 2,972 项测试均全绿，Native AOT `win-x64` 发布烟测（`shaderlab-ls 0.1.0-dev`）通过且不污染锁文件。

#### `IMP-02` 消除 `ComposedHlsl` 双重 Parse/Bind 与取消令牌缺失 — P0
- [x] 审查 `ComposedHlsl` 构造函数中 `FeatureDocument` 的真实消费者（确认仅限 `HlslFeatureProvider.cs:248,407` 兼容回退路径）。
- [x] 为 `DocumentAnalysis` 新增内部复用构造器 `DocumentAnalysis(SourceDocument, HlslSemanticResult)`，`ComposedHlsl.FeatureDocument` 改为按需懒创建并直接复用已完成的 `Semantics` 与 `Parse`，零二次词法/语法/绑定。
- [x] 确保取消异常按既有契约正确传播，不保留半成品缓存。
- **入口**：`src/ShaderLab.LanguageServer/Analysis/ComposedHlsl.cs`、`src/ShaderLab.LanguageServer/Analysis/DocumentAnalysis.cs`、`src/ShaderLab.Workspaces/Properties/AssemblyInfo.cs`。
- **验收**：新增单测 `ComposedHlslReusesExistingSemanticsWithoutReparsing` 断言 `ReferenceEquals`；商业项目热缓存实测 `didOpen` 耗时整体下降 8%～33%（如 大型通用函数头文件 2,185ms→1,474ms，`-32.5%`；典型多 Pass 地表 PBR Shader 2,110ms→1,707ms，`-19.1%`；典型 VFX 着色器 3,136ms→2,685ms，`-14.4%`）。

#### `IMP-03` 为 `ComposedHlsl.Map` 建立有序索引并修复 `SignatureCallSiteLocator` 线性退化 — P0
- [x] 利用 `ComposedHlsl.Map` 按 `Span.Start` 单调有序的性质，提取 `FindOriginToken` / `LowerBoundBySpanStart` 二分查找，替换 `ComposedHlsl.Original`、`SignatureCallSiteLocator.Anchor`、`SignatureCallSiteLocator.Validate` 与 `SignatureHelpProvider` 的线性遍历。
- [x] 为 `ComposedHlsl` 维护零分配单 URI 边界（`singleUri` + `minStart/maxEnd`）与多 URI 集合（`MayContainSourceOffset`），使 `Offsets` 与 `SignatureCallSiteLocator.Run` O(1) 跳过不相关 Region。
- [x] 将 `HlslFeatureProvider.TokenAt` 改为二分查找。
- **入口**：`src/ShaderLab.LanguageServer/Analysis/ComposedHlsl.cs`、`src/ShaderLab.LanguageServer/Analysis/SignatureCallSiteLocator.cs`、`src/ShaderLab.LanguageServer/Features/SignatureHelpProvider.cs`、`src/ShaderLab.LanguageServer/Features/HlslFeatureProvider.cs`。
- **验收**：新增单测 `SignatureLocatorSkipsUnrelatedRegionsAndUsesLogarithmicAnchorLookup`（900+ 调用、`workLimit: 5000` 通过）；商业 URP 头文件实测 `Signature help budget exceeded` 从 **5/5 降至 0/5**，Hover 延迟下降 29%～40%（`GetMainLight` 53ms→32ms，`-39.6%`；`GetQuality` 43ms→28ms，`-34.9%`）。

#### `IMP-04` `IncludeResolver` 快照内缓存包清单 JSON 解析 — P0
- [x] 在 `DependencySnapshot` 中新增线程安全、严格绑定 `TextSnapshot` 引用的 `GetOrParsePackageMetadata<T>` 缓存，`IncludeResolver` 复用已解析的 `manifest.json`、`packages-lock.json` 与 `package.json` 元数据并保持错误语义一致。
- [x] 保持 `DependencySnapshot.Read` / `attempts` / `IsCurrent()` 完整依赖失效语义不变。
- **入口**：`src/ShaderLab.Workspaces/IncludeResolver.cs`、`src/ShaderLab.Workspaces/DependencySnapshot.cs`。
- **验收**：新增单测 `PackageMetadataJsonIsParsedOncePerDependencySnapshot` 验证同一快照解析 20 次同包 include 仅执行 3 次 JSON 解析（manifest/lock/package.json 各 1 次），且 `package.json` 变更后 `IsCurrent()` 正确失效。

---

### Milestone 2：商业 Unity 项目兼容性修复（P0）— 已完成（2026-12-22）

#### `IMP-05` 修复 `IncludeResolver` 的 `file://` 本地包路径与 SemVer 预发布版本解析 — P0
- [x] 修复 `IncludeResolver.TryResolveLocalPackagePath`：支持本地包 `file:`、`file://../...`（显式相对路径）与 `file:///...`（绝对 URI），同时保留 embedded 锁映射与 UNC 主机路径的 fail-closed 拦截。
- [x] 替换 `Version.TryParse` 为 `IsSupportedPackageVersion`，支持 Unity UPM SemVer 预发布与构建标签（如 `1.0.0-exp.4`、`2.2.4-preview.1`、`3.30.2-xd.2+build.7`），同时继续拒绝 git URL 与裸哈希。
- [x] 同步覆盖 `Packages/<name>@<version>/...` 精确版本目录与 `Library/PackageCache` 注册表包校验。
- **入口**：`src/ShaderLab.Workspaces/IncludeResolver.cs`、`tests/ShaderLab.Tests/IncludeResolverTests.cs`。
- **验收**：新增 `SupportsFileDoubleSlashLocalPackagesAndSemVerPrereleaseVersions` 单测全通过，既有 embedded/UNC 负向测试全部通过。

#### `IMP-06` 消除 `EntryDependencies` 对确定死分支平台包的误报解析 — P0
- [x] 在 `EntryDependencies.CaptureCore` 中区分词法扫描 `lexicalLimitations` 与路由预处理 `routedLimitations`：保留完整保守失效读集（`DependencySnapshot`），当全部 `RoutedHlslEntry` 均 `Accepted` 且无 `DependencyGaps` 时，不再将确定被当前 Profile/Variant 剪枝的死分支缺包记录输出为 `Incomplete preprocessing` 警告。
- [x] 当存在活跃分支缺失 include 时继续完整上报局限性。
- **入口**：`src/ShaderLab.LanguageServer/Analysis/EntryDependencies.cs`、`tests/ShaderLab.Tests/EntryDependencyTests.cs`。
- **验收**：新增 `PrunedPlatformDeadBranchIncludeDoesNotReportIncompletePreprocessing` 单测通过；商业项目 典型自定义光照头文件 在 `d3d11` Profile 下打开不再产生 `Package has no supported exact registry version or local mapping.` 误报日志。

#### `IMP-07` 补齐 `GuardedPreprocessor` 常用 Unity `#pragma` 支持 — P0
- [x] 扩充 `GuardedPreprocessor.IsShaderMetadataPragma` 白名单：新增 `kernel`、`surface`、`raytracing`、`skip_variants`、`editor_sync_compilation`、`enable_cbuffer`、`use_dxc`、`disable_fastmath`、`warning`/`warning(...)`、`hardware_tier_variants`、`metal_use_pointsize`、`glsl`/`glsl_es2`、`dynamic_branch*` 家族，以及内置 `multi_compile_shadowcaster`/`fwdbase`/`fwdbasealpha`/`fwdadd`/`fwdadd_fullshadows`/`particles`/`shadowcollector`/`prepassfinal`/`lightpass` 快捷变体。
- [x] 保持既有语义契约：`instancing_options` 与 `require` 继续保持 `Unsupported`（满足 `ShaderMetadataPragmaTests` 与 `ProgramTargetEnvironmentTests` 负向门禁）；`ProgramTargetEnvironment` 对 `surface` 继续保持 `SHADER_TARGET` 不猜测。
- **入口**：`src/ShaderLab.Preprocessing/GuardedPreprocessor.cs`、`tests/ShaderLab.Tests/ShaderMetadataPragmaTests.cs`。
- **验收**：新增 12 组 pragma 用例全通过；商业项目 典型 Compute 着色器 不再报 `Guarded directive not yet integrated: #pragma`。

#### `IMP-08` 词法与语法器真实商业 Shader 容错补齐 — P0
- [x] **UTF-8 BOM 支持**：`ShaderLabLexer` 与 `HlslLexer` 在文件起始偏移将 `\uFEFF` 作为前导 `Whitespace` trivia 无损消费。
- [x] **`[Header(...)]` 属性定界修复**：`ShaderLabParser.ReadDelimited` 在 `Attribute` 节点同行圆括号内（`parenDepth > 0 && !HasNewline(Current)`）不再因 `Properties`/`Pass`/`Stencil` 等结构关键字提前中断，保留跨行/未闭合括号恢复能力。
- [x] **ShaderLab 块/命令补齐**：支持 `GLSLPROGRAM`/`GLSLINCLUDE`/`ENDGLSL`（作为不透明非 HLSL 块，由 `HlslEntryPlan` 与 `DocumentAnalysis` 跳过 HLSL 解析，并在大纲与悬停中展示）、`CustomEditorForRenderPipeline`（2 参命令）与 `PackageRequirements { ... }`；保留 `Fog { ... }` 的 `UnsupportedSyntax` 警告（符合 `CorpusTests` 既有契约）。
- [x] **HLSL Unity 控制语句属性宏恢复**：`HlslParser` 对紧邻控制语句（`if`/`for`/`while`/`do`/`switch`）前的 `UNITY_BRANCH`/`UNITY_FLATTEN`/`UNITY_UNROLL`/`UNITY_LOOP`/`UNITY_FASTOPT`/`UNITY_FORCECASE`/`UNITY_CALL` 包装为 `AttributedStatement` + `Attribute` 节点，与 `OwnedFunctionDefinition` 与 `GuardedDeclarations` 完整兼容。
- **入口**：`src/ShaderLab.Syntax/ShaderLabLexer.cs`、`src/ShaderLab.Syntax/ShaderLabParser.cs`、`src/ShaderLab.Syntax/EmbeddedMarkers.cs`、`src/ShaderLab.Syntax/ShaderLabKeywords.cs`、`src/ShaderLab.Syntax/ShaderLabTree.cs`、`src/ShaderLab.Syntax/Hlsl/HlslLexer.cs`、`src/ShaderLab.Syntax/Hlsl/HlslParser.cs`、`src/ShaderLab.LanguageServer/Analysis/HlslEntryPlan.cs`、`src/ShaderLab.LanguageServer/Analysis/DocumentAnalysis.cs`、`src/ShaderLab.LanguageServer/Features/DocumentSymbolProvider.cs`、`src/ShaderLab.LanguageServer/Features/HoverProvider.cs`。
- **验收**：商业项目全量 661 个 `.shader` 的 `ShaderLab.Corpus` 错误由 **26 → 0（-100%）**、警告由 **798 → 417（-47.7%）**；`DefaultWebShader.shader`（16→0）、`AndroidWebShader.shader`（172→0）、大型通用函数头文件（`ExpectedToken=4`→`0`，LSP 零预处理警告）均完全恢复正常；全量 2,988 项测试与 Native AOT `win-x64` 烟测全绿。

---

### Milestone 3：交互延迟治理与核心编辑器体验完善（P0/P1）— 已完成（2026-12-22）

#### `IMP-09` `didChange` 诊断防抖与交互优先调度 — P0；依赖 `IMP-02`
- [x] 将 `LspServer.Apply` 在 `didChange` 路径下的已打开依赖方级联重发布解耦至低优先级去重队列（`deferredDiagnostics` + `deferredDiagnosticSet`），`didOpen`/`didClose` 保持同步重发布语义；新增 `JsonRpcConnection.SetDeferredWork` 支持“已入队帧优先、新帧到达即时抢占取消并重新入队、空闲时自动补发、关闭时安全清空”。
- [x] 将 `JsonRpcConnection.MaximumOutstandingFrames` 从 `64` 提升至 `256`（仍保持 `32 MiB` 字节上限与严格越界拒绝），避免连续高频敲键触发断连。
- **入口**：`src/ShaderLab.LanguageServer/LspServer.cs`、`src/ShaderLab.LanguageServer/LanguageFeatures.cs`、`src/ShaderLab.LanguageServer/Protocol/JsonRpcConnection.cs`、`tests/ShaderLab.Tests/M3InteractiveExperienceTests.cs`。
- **验收**：协议测试验证连续发送 100 次 `didChange` 零断连且依赖方诊断自动合并，且 `didChange` 后紧跟 `hover` 优先于依赖方诊断返回；商业 65KB 典型自定义光照头文件 + 已打开 典型多 Pass 地表 PBR Shader 场景下，`didChange + hover` 端到端耗时由 **3,761 ms → 1,150 ms（-69.4%）**，已打开的依赖方 Shader 诊断完全延后至 Hover 之后发布。

#### `IMP-10` `Completion` 超限时返回标准 `CompletionList (isIncomplete: true)` — P1；依赖 `IMP-03`
- [x] 在 `LanguageTypes.cs` 新增源生成 `CompletionList { isIncomplete, items }`（`LanguageJsonContext` AOT 兼容）；`LanguageFeatures.Completion` 在结果截断时返回 `CompletionList (isIncomplete: true)`，完整结果保持返回 `CompletionItem[]` 以兼容全部既有客户端与测试契约。
- [x] 在 `GuardedLookup.CompleteNamesCore` 与 `CompleteMembers` 中改为达到 512 唯一名（或 2,048 原始候选）时优雅停止采集并设置 `Truncated = true`，不再抛出 `GuardedQueryBudgetException` 丢弃全部候选；同时消除 `HlslFeatureProvider.CompletionWithStatus` 在 `Accepted` 路径下的重复 `GuardedLookup` 调用。
- **入口**：`src/ShaderLab.LanguageServer/Protocol/LanguageTypes.cs`、`src/ShaderLab.LanguageServer/Analysis/GuardedLookup.cs`、`src/ShaderLab.LanguageServer/Features/HlslFeatureProvider.cs`、`src/ShaderLab.LanguageServer/LanguageFeatures.cs`。
- **验收**：在商业 典型自定义光照头文件 活跃分支中，无前缀补全由 **0 项（抛预算异常）→ 527 项（`isIncomplete: true`）**，单字母 `"G"` 返回 88 项、`"Get"` 返回 71 项、`"GetMain"` 返回 4 项（均 `isIncomplete: false`），stderr 零预算超限日志。

#### `IMP-11` 补齐 `.hlsl` / `.cginc` / `.compute` 及嵌入式 HLSL 块的 `DocumentSymbol` — P1
- [x] 扩展 `DocumentSymbolProvider.Build`：支持独立 HLSL（`analysis.Hlsl != null`）以及 `.shader` 中 `HLSLPROGRAM`/`HLSLINCLUDE`/`CGPROGRAM`/`CGINCLUDE` 的嵌入式 HLSL 子符号树（`struct` 含字段子符号、`cbuffer`/`tbuffer` 含成员子符号、函数、顶层单/多声明变量），`GLSLPROGRAM`/`GLSLINCLUDE` 保持不透明；内置 4,096 符号工作上限与严格 `SelectionRange ⊆ Range ⊆ parent.Range` 校验。
- **入口**：`src/ShaderLab.LanguageServer/Features/DocumentSymbolProvider.cs`、`tests/ShaderLab.Tests/DocumentSymbolProviderTests.cs`。
- **验收**：商业实测全部零 LSP range 违规：典型自定义光照头文件 **0 → 52 顶层 / 89 总符号**（18 ms）、大型通用函数头文件 **0 → 37 顶层 / 45 总符号**（2 ms）、典型 Compute 着色器 **0 → 9 符号**（1 ms）、典型 VFX 着色器 嵌入式 HLSL 子符号 **0 → 338**（总计 505 符号，14 ms）。

#### `IMP-12` `Hover` 体验升级：扩充 HLSL 内置函数库、补齐 Struct/Macro 悬停与 Markdown 渲染 — P1
- [x] 扩充 `IntrinsicDocumentation`：以零反射静态字典覆盖约 100 个常用 HLSL 内置函数（数学/三角/向量/矩阵/导数/位运算/传统 `tex*`/Compute 屏障与 `Interlocked*` 原子操作），Token 定位改用 O(log N) 二分查找，保留本地 `#define`/声明遮蔽抑制与保守拼写提示。
- [x] 扩展 `LanguageFeatures.Hover`：将探索式 Hover 从仅 `Function` 拓宽为全部带签名的物理声明候选（含 `Struct`/`ConstantBuffer`/`Macro`/`ShaderKeyword`/`Variable`）。
- [x] 将 `HlslFeatureProvider`、`IntrinsicDocumentation` 与 `LanguageFeatures` 的 HLSL Hover 统一升级为 `"markdown"` + ` ```hlsl ` 代码块（保留 `HoverProvider` ShaderLab 关键字既有 `"plaintext"` 契约）。
- **入口**：`src/ShaderLab.LanguageServer/Features/IntrinsicDocumentation.cs`、`src/ShaderLab.LanguageServer/Features/HlslFeatureProvider.cs`、`src/ShaderLab.LanguageServer/LanguageFeatures.cs`、`tests/ShaderLab.Tests/IntrinsicDocumentationTests.cs`。
- **验收**：商业 典型自定义光照头文件 实测 `InputData`、`saturate(`、`dot(`、`lerp(`、`normalize(`、`GetMainLight(` 命中率 **6/6（100%）**，全部返回 `kind: "markdown"` 与 ` ```hlsl ` 代码块；本地遮蔽单测通过；全量 **3,003** 项单测与 Native AOT `win-x64` 烟测全绿。

---

### Milestone 4：References、Rename 与高价值增量 LSP 能力（P1）— 已完成（2026-12-22）

#### `IMP-13` `References` 默认可用性与 On-Demand 索引体验调优 — P1；依赖 `IMP-02`、`IMP-09`
- [x] `initialize` 能力始终声明 `referencesProvider: true`：未配置 `workspaceIndex` 时，直接通过 `CurrentDocumentReferences` 提供单文档确定引用，且单文档默认预算提升至 `256 KB / 32,768 tokens`（适配真实 URP 头文件与大型 `.shader`）。
- [x] `WorkspaceIndexing` 将 `workspaceIndex.strategy` 默认值切换为 `"onDemand"`（仍保留 `"legacy"` 显式配置），`OnDemand` 默认单文件上限提升至 `256 KB / 32,768 tokens`（保留 `legacy` 既有 32 KB 契约与全量防溢出保护）。
- [x] 新增 `OnDemandReferenceIndex.IsUnaffectedBy(path)`，打开/编辑工作区范围与依赖闭包之外的无关文档不再重置已完成的 `OnDemandReferenceIndex`；同时修复 `WorkspaceFileProvider` 在 Windows 下以 `FileShare.ReadWrite | FileShare.Delete` 只读打开文件，消除后台索引与编辑器/测试并发写删锁冲突。
- **入口**：`src/ShaderLab.LanguageServer/LspServer.cs`、`src/ShaderLab.LanguageServer/WorkspaceIndexing.cs`、`src/ShaderLab.LanguageServer/Analysis/WorkspaceReferenceIndex.cs`、`src/ShaderLab.LanguageServer/Analysis/OnDemandReferenceIndex.cs`、`src/ShaderLab.LanguageServer/Analysis/CurrentDocumentReferences.cs`、`src/ShaderLab.Workspaces/WorkspaceFiles.cs`。
- **验收**：默认配置（无 `workspaceIndex`）下实测商业工程：`referencesProvider` 由 `false` → `true`，典型自定义光照头文件（64 KB）单文档引用命中 **4/5（8 处）**、典型多 Pass 地表 PBR Shader 命中 **4/5（13 处）**、典型 Compute 着色器 命中 **5/5（38 处，5 ms）**；协议测试验证无关文档 `didOpen` 不再打断已完成索引。

#### `IMP-14` 放宽 `LocalRename` 门控以覆盖真实 Unity Shader 局部变量与参数 — P1
- [x] 在完整保留 `LocalRenameProvider.ValidateProposal`（假设快照全量重解析 + 重绑定等价性证明）及全部防捕获/防误改负向测试的前提下，安全放宽前置门控：
  - 支持全部 HLSL 标量/向量/矩阵类型（`float2/3/4`、`half2/3/4`、`int2/3/4`、`uint2/3/4`、`bool2/3/4`、`float3x3`/`float4x4`、声明内结构体类型及常用修饰符）与向量/矩阵构造调用。
  - 支持函数体内成员访问（已绑定字段与向量 swizzle `.xyz`/`.rgb`，仍拒绝标量 `.x`）、数组下标、`struct`/`cbuffer`、`switch`/`case`、初始化列表与不引用目标变量的语句属性（`[unroll]` 等）。
  - 支持纯元数据 `#pragma`（`vertex`/`fragment`/`kernel`/`target`/`fragmentoption`/`multi_compile*`/`shader_feature*` 等）、常见 HLSL 内置函数调用、文件级 `#ifndef/#define` 头文件保护宏与纯数值常量 `#define`；并允许在封闭、无内部指令的函数体内对独立 `.hlsl` 及含 `HLSLINCLUDE`/`CGPROGRAM` 的 Shader 局部变量与参数进行经证明的局部重命名（自动忽略函数体外的无关 `#if`/`UnsupportedSyntax` 并在 `ValidateProposal` 中验证诊断数零变化）。
- **入口**：`src/ShaderLab.LanguageServer/Features/LocalRenameProvider.cs`、`src/ShaderLab.LanguageServer/Features/IntrinsicDocumentation.cs`、`tests/ShaderLab.Tests/LocalRenameProviderTests.cs`、`tests/ShaderLab.Tests/M4CapabilitiesAndRenameTests.cs`。
- **验收**：全部防捕获/防误改负向测试全绿；商业 大型通用函数头文件 局部变量 `prepareRename` + `rename` 由 **0% → 48%（82/170 全部通过等价性验证）**，典型自定义光照头文件 无内嵌 `#ifdef` 函数局部变量命中 **8/8**（含函数内 `#ifdef` 的函数按 Fail-Closed 原则保持拒绝）。

#### `IMP-15` 增量高价值 LSP 能力（按投入产出比排序） — P1
- [x] **`textDocument/documentLink`**：[DocumentLinkProvider.cs](../../src/ShaderLab.LanguageServer/Features/DocumentLinkProvider.cs) 复用 `IncludeResolver` 解析 `#include "..."`/`#include <...>`/`#include_with_pragmas`，附带依赖快照提交新鲜度校验。
- [x] **`textDocument/foldingRange`**：[FoldingRangeProvider.cs](../../src/ShaderLab.LanguageServer/Features/FoldingRangeProvider.cs) 支持 ShaderLab 块、HLSL `struct`/`cbuffer`/函数/代码块/`switch`、`#if..#else..#endif`、`#region..#endregion` 与多行/连续注释折叠。
- [x] **`textDocument/documentHighlight`**：[DocumentHighlightProvider.cs](../../src/ShaderLab.LanguageServer/Features/DocumentHighlightProvider.cs) 区分声明/赋值（`Write`）与读取（`Read`），支持 HLSL 绑定符号、ShaderLab Properties 及同单元外部符号保守高亮（`Text`）。
- [x] **`textDocument/semanticTokens/full`**：[SemanticTokensProvider.cs](../../src/ShaderLab.LanguageServer/Features/SemanticTokensProvider.cs) 提供标准 LSP delta 编码语义着色（`struct`/`cbuffer`/资源类型/函数与内置函数/参数/变量/属性/宏/语义修饰符 `SV_Target`/`POSITION` 等，及已求值路由下的非活跃条件分支置灰）。
- [x] **`workspace/symbol`**：[WorkspaceSymbolProvider.cs](../../src/ShaderLab.LanguageServer/Features/WorkspaceSymbolProvider.cs) 复用已打开文档与工作区索引文件（含 512 文件 / 250 ms 有界工作区回退扫描），支持不区分大小写子串与模糊子序列跳转。
- **入口**：`src/ShaderLab.LanguageServer/LspServer.cs`、`src/ShaderLab.LanguageServer/LanguageFeatures.cs`、`src/ShaderLab.LanguageServer/Protocol/LanguageTypes.cs`、`src/ShaderLab.LanguageServer/Features/{DocumentLink,FoldingRange,DocumentHighlight,SemanticTokens,WorkspaceSymbol}Provider.cs`。
- **验收**：全部 DTO 接入 `LanguageJsonContext` 源生成（Native AOT 零警告）；商业工程实测全部 5 项端点零报错、零畸形区间/增量编码：`documentLink` 最高 15 条（≤17 ms）、`foldingRange` 最高 241 段（≤26 ms）、`semanticTokens` 最高 2,906 令牌（≤37 ms）、`documentHighlight` 最高 15 处（≤14 ms）、`workspace/symbol` 有界返回（≤253 ms）；全量 **3,007** 项测试与 Native AOT `win-x64` 烟测全绿。

---

### Milestone 5：生态扩展、架构收敛与文档同步（P1/P2）— 已完成（2026-12-22）

#### `IMP-16` 跨平台 Unity 环境探测与 VS Code 扩展交付 — P1/P2
- [x] 扩展 `UnityEnvironment` 支持 macOS（`Unity.app/Contents/Info.plist` + `Contents/CGIncludes`）与 Linux（`Editor/Unity` + `Data/Version.txt` 元数据 + `Data/CGIncludes`）编辑器版本探测，新增 `DefaultHubEditorRoots` / `ProbeHubEditorPaths` / `DiscoverWithHubFallback` 支持可选 Unity Hub 默认安装目录探测（仍坚持严格版本/修订号元数据校验与显式 `editorPaths` 优先，绝不凭文件夹名猜测）。
- [x] 在 `clients/vscode/` 下交付最小可用 VS Code 扩展：`package.json`（语言注册 `.shader`/`.hlsl`/`.hlsli`/`.cginc`/`.cg`/`.compute`、配置项与命令）、`language-configuration.json`、`syntaxes/shaderlab.tmLanguage.json`、`src/extension.js`（LSP stdio 启动 + 状态栏 Profile 快捷切换与命令）及 `README.md`。
- **入口**：`src/ShaderLab.Workspaces/UnityEnvironment.cs`、`clients/vscode/`、`tests/ShaderLab.Tests/M5CrossPlatformAndInfrastructureTests.cs`。
- **验收**：跨平台单测覆盖 Windows/macOS/Linux 路径与元数据解析及 Hub 回退；VS Code 扩展全部 JSON 配置与 `src/extension.js` 语法校验通过；Native AOT `win-x64` 二进制直接对接商业 Unity 工程实测全部核心 LSP 端点零报错（启动初始化 15 ms）。

#### `IMP-17` `ShaderLab.LanguageServer/Analysis/` 公共基础设施收敛 — P2
- [x] 抽离统一 O(log N) 二分查找原语 `HlslTokenLookup`（覆盖 `HlslToken` 与 ShaderLab `SyntaxToken`），替换散布在 `HlslFeatureProvider`、`HoverProvider`、`LocalRenameProvider`、`DocumentHighlightProvider`、`IntrinsicDocumentation`、`WrittenValueNavigation`、`WrittenMacroParameter` 中的重复实现与 O(N) 线性扫描。
- [x] 抽离统一有界取消感知工作预算器 `WorkBudget`，收敛 `IntrinsicDocumentation`、`GuardedReferenceArity`、`MissingFieldDiagnostics`、`OwnedFunctionDefinition`、`WrittenValueNavigation`、`WrittenMacroParameter` 中的手写 `int work / Tick()` 样板。
- **入口**：`src/ShaderLab.LanguageServer/Analysis/HlslTokenLookup.cs`、`src/ShaderLab.LanguageServer/Analysis/WorkBudget.cs` 及上述调用点、`tests/ShaderLab.Tests/M5CrossPlatformAndInfrastructureTests.cs`。
- **验收**：全量 3,014 项测试零回归，语义契约与异常消息完全一致，热路径查询与 Native AOT 二进制零性能退化。

#### `IMP-18` 既有文档与静态提示文案同步更新 — P2（随各里程碑滚动执行，M5 收口）
- [x] 修正 `src/ShaderLab.LanguageServer/Features/HoverProvider.cs` 中 `HLSLPROGRAM`/`HLSLINCLUDE`/`CGPROGRAM`/`CGINCLUDE` 的过时阶段二文案（移除 `"HLSL semantics are not analyzed"`、`"Includes are not resolved"`），保留既有 `"plaintext"` 契约。
- [x] 更新仓库根目录 `README.md`：同步 M1–M5 真实能力矩阵、配置项与命令清单、以及使用 `-p:NuGetLockFilePath=obj/aot.packages.lock.json` 隔离 AOT 锁文件的发布指引，移除过时阶段二限制段落。
- [x] 更新 `shaderlab-ls计划文档.md` 顶部执行看板及 `clients/neovim/README.md`、`clients/vscode/README.md` 的最新能力与配置说明。
- **入口**：`README.md`、`shaderlab-ls计划文档.md`、`clients/neovim/README.md`、`clients/vscode/README.md`、`src/ShaderLab.LanguageServer/Features/HoverProvider.cs`。
- **验收**：文档所述命令、配置键、支持矩阵与当前代码 100% 一致；商业项目 Native AOT 实测 `HLSLPROGRAM` 悬停输出更新文案；全量 `ShaderLab.Corpus` 维持 661 文件 0 错误 / 417 警告，全量 3,014 项测试与 `--locked-mode` 全绿。

---

## 五、统一验证与回归矩阵

每个里程碑合并前均需通过以下检查：

1. **构建与单测**：
   - `dotnet restore ShaderLab.sln --locked-mode`
   - `dotnet build ShaderLab.sln -c Release --no-restore`（0 警告 0 错误）
   - `dotnet test ShaderLab.sln -c Release --no-build`（全绿，无超时抖动）
2. **Native AOT 烟测**：
   - 发布 `ShaderLab.LanguageServer` 原生二进制并验证 `--version` 及核心 LSP 协议烟测。
3. **商业项目只读对比（本地大型 Unity URP 工程）**：
   - `ShaderLab.Corpus`（`.shader` 与 `--hlsl` 模式）clean/error/warning 统计对比。
   - 固定代表文件组（大型 `.shader`、URP 核心 `.hlsl`、`.compute`、BOM/Header 文件）的 `didOpen` / `didChange+hover` / `definition` / `completion` / `signatureHelp` / `documentSymbol` / `references` 耗时与命中率对比，只输出脱敏汇总指标。
