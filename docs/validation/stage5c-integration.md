# 阶段 5C——有界整合验收包

## 当前状态与证据归属

**阶段 5C 已按本文有限支持矩阵结项。** 托管整合通过，独立验收包审查为 OK with notes；用户已确认新原生产物、最小／完整配置 headless smoke 及本文手工正向／Unknown／恢复检查全部通过。结项仅覆盖本文冻结的有限范围，不表示完整 HLSL 或阶段五整体完成。

主会话针对生产检查点 `425641d` 执行验收包：1451 项 Release 测试通过，Release 构建零警告、零错误，最小及完整配置的托管 Neovim 均输出 `SHADERLAB_LS_5C_OK` 和 `SHADERLAB_LS_SMOKE_OK`。另行显式配置的 Builtin/Core include 目标各自通过，实际 Unity 五场景签名回归与未改动的 5A 3×20 基线也通过。本地报告为 `artifacts/stage5/stage5c-integration-managed.json`；其中版本元数据标明运行时存在编辑器／文档工作区改动。全套测试中未配置而直接返回的可选用例不算语料执行证据。工作者／审查者的源码检查与主会话实际执行分别记录。

验收包提交为 `d701537`。用户随后提供以下原生执行证据：

- 产物路径：`<repo>\artifacts\publish\win-x64\ShaderLab.LanguageServer.exe`
- `--version` 输出：`shaderlab-ls 0.1.0-dev`
- SHA256：`E34C5B88FD8D0F4AE7C4C942358A9B17107E9F695E7AF7BB47C35D837AC4CE35`
- 最小配置和完整本地配置的两次 headless smoke 均输出 `SHADERLAB_LS_5C_OK` 与 `SHADERLAB_LS_SMOKE_OK`。

以上为用户执行并反馈的证据，不冒称主会话独立发布／复现原生运行；本次反馈未单独提供退出码、SDK 或发布时源码版本输出。用户随后确认本文手工验收描述均已验证，包括补全、外层签名、字段定义／悬停及 Unknown／恢复。`normalize` 本身不能跳转定义符合当前契约：它只提供经验证的嵌套返回类型规则，没有伪造源码声明位置。阶段五整体及 5D 诊断均未结项。

本次增量仅涉及整合测试、编辑器测试和文档。[阶段五类型](../stage-5-types.md)、[资源输入](../stage-5c-resource-inputs.md)及[调用结果补全](../stage5c-call-completion-contract.md)中的时序性契约保留原有实现证据。本矩阵取代其中旧的“待验收”状态，但不取消技术限制。

## 冻结的有限公共功能支持矩阵

证据列中的测试路径位于 `tests/ShaderLab.Tests/`；链接指向源文件，必要时附代表性测试名称。检查测试定义不等于新执行证据。所有规则组都保留原始源码归属、条件／覆盖证明和保守 Unknown 行为；这不是完整 HLSL 支持矩阵。

| 规则组 | 已验收的有限能力及公共功能 | 源码／测试证据 | 不支持项 |
|---|---|---|---|
| 标量／转换 | 精确 int/float 与 int→float 输入转换；完整调用及允许的平衡前缀；字段定义／悬停、补全和候选签名 | [SignatureHelpProtocolTests](../../tests/ShaderLab.Tests/SignatureHelpProtocolTests.cs) 中的标量转换协议测试；[SupportedArgumentRules](../../src/ShaderLab.LanguageServer/Analysis/SupportedArgumentRules.cs) | 无 float→int、广播、输出实参可写性证明或最佳重载排名 |
| 向量 | 精确 int2–4/float2–4 命名输入，以及已有的一层声明返回值嵌套；公共成员查询／签名功能 | [GuardedConditionalArgumentCallTests](../../tests/ShaderLab.Tests/GuardedConditionalArgumentCallTests.cs)；[SignatureHelpProtocolTests](../../tests/ShaderLab.Tests/SignatureHelpProtocolTests.cs) 中的 `VectorCallProtocolUnknownEditAndRestorationKeepMemberAndSignatureProvenance` | 无一般向量转换／构造器或向量 out/inout |
| 只读 swizzle | 直接命名向量接收者，使用 xyzw 或 rgba 中的一组，读取 1–4 个有效分量；用于完整调用实参 | 同上实参测试；[SignatureHelpProtocolTests](../../tests/ShaderLab.Tests/SignatureHelpProtocolTests.cs) 中的 `SwizzleCallProtocolUnknownEditAndRestorationKeepMemberAndSignatureProvenance` | 无 swizzle 前缀恢复、任意接收者推导或可写 swizzle 分析 |
| 矩阵 | 九种精确 floatRxC 身份（行列各 2–4），命名输入／声明返回值嵌套；原始字段 URI／范围和签名 | [ConditionalCallProtocolTests](../../tests/ShaderLab.Tests/ConditionalCallProtocolTests.cs) 中的 `MatrixCallProtocolVersionsDiscardUnknownAndRestoreExactDefinitionsAndHover`、`SharedMatrixCallProtocolRefreshesHeaderOverlayWithoutChangingMainVersion`；[SignatureHelpProviderTests](../../tests/ShaderLab.Tests/SignatureHelpProviderTests.cs) | 无矩阵运算／索引／构造；81 个匹配器组合不等于 81 次端到端验收 |
| 数组 | 有真实归属的一维正固定长度普通 float/int 输入；完整／数组名称前缀签名，标签显示维数 | [GuardedFixedArrayCallTests](../../tests/ShaderLab.Tests/GuardedFixedArrayCallTests.cs)；[SignatureHelpProtocolTests](../../tests/ShaderLab.Tests/SignatureHelpProtocolTests.cs) 中的 `FixedArrayProtocolUnknownExtentEditAndRestorationKeepMemberAndSignatureProvenance` | 无数组衰减、逐元素提升转换、未指定／非常量／多维匹配或数组返回推导 |
| 结构体 | 按入口所有的规范声明身份处理完整输入调用，包括声明上下文解析；成员查询／签名功能 | [StructureArgumentBudgetTests](../../tests/ShaderLab.Tests/StructureArgumentBudgetTests.cs)、[GuardedConditionalArgumentCallTests](../../tests/ShaderLab.Tests/GuardedConditionalArgumentCallTests.cs)、[ConditionalCallProtocolTests](../../tests/ShaderLab.Tests/ConditionalCallProtocolTests.cs) | 不按名称相同判等；不扩展结构体前缀或 out/inout |
| 资源 | **仅两种输入身份：**显式 Texture2D<float4> 与普通 SamplerState；有真实归属的变量／输入参数；完整／前缀签名和成员查询 | [GuardedResourceCallTests](../../tests/ShaderLab.Tests/GuardedResourceCallTests.cs)；[ConditionalCallProtocolTests](../../tests/ShaderLab.Tests/ConditionalCallProtocolTests.cs) 中的 `ResourceCallProtocolVersionsDiscardUnknownAndRestoreExactDefinitionsAndHover` 及共享 overlay 测试 | 四种元数据资源族（Texture2D/Texture2DArray/TextureCube/SamplerState）**不等于**四种匹配身份。无省略纹理参数默认值、采样／方法／索引或资源返回推导 |
| 运算 | 一个直接标量二元 +、−、*、/，两侧均为 Simple 操作数，得到有限 int/float 结果；供外层源码调用使用 | [GuardedConditionalArgumentCallTests](../../tests/ShaderLab.Tests/GuardedConditionalArgumentCallTests.cs)；[SignatureHelpProtocolTests](../../tests/ShaderLab.Tests/SignatureHelpProtocolTests.cs) 中的 `ArithmeticCallProtocolUnknownEditAndRestorationKeepMemberAndSignatureProvenance` | 无常量求值、嵌套／一般算术、算术前缀或向量／矩阵运算 |
| 经验证的内建规则 | 嵌套 normalize(float2/3/4) 为外层源码调用提供同宽、只读、无源码声明身份的结果；存在源码绑定时禁止内建回退 | [BuiltinRuleIdentity](../../src/ShaderLab.LanguageServer/Analysis/BuiltinRuleIdentity.cs) 的稳定 ID／版本／Microsoft URL；[SignatureHelpProtocolTests](../../tests/ShaderLab.Tests/SignatureHelpProtocolTests.cs) 中的 `NormalizeCallProtocolUnknownEditAndRestorationKeepMemberAndSignatureProvenance` | 不承诺直接 normalize 签名／定义／补全，也不生成 Unity 全局符号；规则依据不是源码声明 |
| 复杂接收者／多候选返回 | 直接命名的完整调用，且具有**已有的完整成员标识符**；支持起点／内部／终点补全、标签去重及条件类型 Detail | [GuardedCallCompletionTests](../../tests/ShaderLab.Tests/GuardedCallCompletionTests.cs) 中的 `CompleteCallIdentifierOffersPrefixSiblingsAtBothEndpoints`、`CompleteConditionalFieldsPreserveTypesAndUseDeclarationContext`；[CallCompletionProtocolTests](../../tests/ShaderLab.Tests/CallCompletionProtocolTests.cs) | 无空点号 `make(args).|;`、EOF／缺失 token、任意链式表达式或宏生成成员 |
| 横向门禁 | 原始 URI／完整字段范围、条件事实、实际共享消费者门禁、累计预算／取消下的原子失败；5A 工作负载不变 | 上述测试、[GuardedCallCompletionTests](../../tests/ShaderLab.Tests/GuardedCallCompletionTests.cs)、[基线](stage5-baseline.md) | 合成测量不构成通用性能保证。实际 Unsupported 消费者的单元证据不能替换成伪造编辑器上下文 |

## 新编辑器验收断言（托管与用户原生运行已通过）

[smoke.lua](../../clients/neovim/tests/smoke.lua) 按 harness 路径加载相邻的 [stage5c.lua](../../clients/neovim/tests/stage5c.lua)，复用已附加的客户端、原生产物选择方式和有界请求，不引入新的传输／配置架构。测试创建隔离的临时 `.shader`／头文件夹具，并启用 `includes.projectRoot`；即使场景失败，也会清理缓冲区和目录。

场景表包含七组：向量、float[2]、Texture2D<float4> + SamplerState、嵌套 normalize、有真实归属的结构体、单层算术、float2x3。每组均使用实际 Shader Program，并在**每个被查询表达式之前的同一行**放置非 BMP 字符注释。UTF-16 位置由实际缓冲区字节转换得到。每次“已知→缺失名称 Unknown→恢复”编辑均先刷新 didChange，捕获其版本，并在语义查询**之前**等待该精确版本的公开诊断通知；允许空诊断列表，这不代表发布了内部 parser 错误。

每组断言：完整标识符起点／内部／终点的补全标签精确为 `field`、`fields`，无重复，且 `field.detail == "float | int"`；定义 URI 和完整字段范围精确；条件悬停文本逐行精确；外层只有预期的一个 `R pick(...)` 候选标签，结构化参数标签全部一致，省略 activeSignature，activeParameter 为 0。normalize 场景查询外层实参起点，而不是 normalize 内部。Unknown 时成员／定义为空、悬停／签名为 null；恢复结果与原已知结果深度相等。本测试不验收直接内建函数签名 UI。

固定磁盘夹具 `calls.hlsl` 参照 `SharedCallCompletionOverlayChangesLabelsUnknownAndRestores`：共享 Shader 源具有两个 Program 消费者，依次验证磁盘标签→打开依赖 overlay→改成 `fieldNew` 标签→缺失返回类型导致 Unknown→关闭依赖并恢复磁盘结果。每次依赖变化后，均等待主文档版本不变的新诊断通知再查询。不改写磁盘头文件，也不改动仓库或用户 Unity 源文件。

成功要求同时出现 `SHADERLAB_LS_5C_OK` 与原有最终 `SHADERLAB_LS_SMOKE_OK`，且进程正常退出；仅旧 smoke 标记不能证明新功能验收。

## 主会话托管命令与门禁

从 `<repo>` 运行，记录实际源码版本、SDK、配置、命令、输出和更新后的测试数量。以下执行证据由主会话产生，不是工作者代跑：

```powershell
git rev-parse HEAD
dotnet --info
dotnet build ShaderLab.sln -c Release
dotnet test ShaderLab.sln -c Release --no-build
nvim --headless -u NONE -l clients/neovim/tests/smoke.lua
nvim --headless "+lua dofile('clients/neovim/tests/smoke.lua')"
nvim --headless "+lua vim.g.shaderlab_ls_check_local_config=true; dofile('clients/neovim/tests/smoke.lua')"
git diff --check
git diff --cached --name-only
```

还需使用实际外部根目录，复跑主会话已配置的 Unity 五场景命令，以及[基线说明](stage5-baseline.md)中的**未改动** 5A 3×20 命令。未配置的可选用例不算语料证据。保存实际调用和结果，不虚构个人路径、不修改基线工具，也不把它改称新功能延迟测量。

- [x] 主会话新一轮 Release 构建零警告／错误，1451 项测试通过；另行配置的 Unity 五场景及 Builtin/Core 目标通过。
- [x] 主会话未改动的 3×20 基线及托管最小／完整配置 smoke 通过，均有两个标记。
- [x] 验收包与断言的独立静态审查：OK with notes；不冒称独立执行。
- [x] 用户提供新原生产物版本／SHA256，原生最小／完整配置 smoke 均有两个标记。
- [x] 用户确认下文手工交互门禁全部通过；结合原生／托管执行和独立审查，有限 5C 结项。

## 用户原生命令（必须使用新产物）

以下命令保留供复跑；用户已反馈本轮版本、哈希及两次 smoke 输出，见文首记录。

```powershell
Set-Location <repo>
dotnet publish src/ShaderLab.LanguageServer -c Release -r win-x64 -p:PublishAot=true -o artifacts/publish/win-x64
$exe = (Resolve-Path artifacts/publish/win-x64/ShaderLab.LanguageServer.exe).Path
& $exe --version
Get-FileHash $exe -Algorithm SHA256
$env:SHADERLAB_LS_TEST_EXE = $exe
nvim --headless -u NONE -l clients/neovim/tests/smoke.lua
nvim --headless "+lua vim.g.shaderlab_ls_check_local_config=true; dofile('clients/neovim/tests/smoke.lua')"
Remove-Item Env:SHADERLAB_LS_TEST_EXE
```

记录每个进程的退出状态、输出、产物路径、SHA256 和实际源码版本；失败时也应清理原生产物选择环境变量。历史原生证据不能替代本次门禁。本次不宣称已完成干净机器部署验收。

## 手工验收夹具与光标位置

在仓库和 Unity Assets 之外创建临时目录，将以下内容保存为 `manual.shader`。通过现有插件选项，把该目录配置为 `includes.projectRoot`，并把新 EXE 配置为 cmd，然后重启客户端。检查 `vim.lsp.get_clients({bufnr=0,name='shaderlab_ls'})` 和 `client.config.cmd`，不要只确认磁盘上存在某个 EXE。

```shaderlab
Shader "Manual5C" { SubShader { Pass {
HLSLPROGRAM
struct R {
#if FEATURE
float field;
#else
int field;
#endif
int fields; };
R pick(float3 x);
float3 v; /*😀*/ float use(){return pick(normalize(v)).field;}
ENDHLSL
} } }
```

### 位置说明

LSP 行列均从 **0** 开始。第 **10** 行：

- 外层实参起点为 UTF-16 第 **41** 列，即 `normalize` 的起点。
- 成员标识符的起点／内部／终点分别为第 **55／57／60** 列。
- emoji 之后，字节列与 UTF-16 列相差 2；应像 harness 一样按协商的 UTF-16 编码转换，不能直接使用字节列。
- Normal 模式可把光标放在标识符起点或内部；标识符终点可用显式请求位置或插入模式端点测试。
- **不要删除 `field` 留下空点号语法**，那不属于本轮支持范围。

### 正向检查

1. 在已有完整成员标识符处，手工触发补全（`vim.lsp.buf.completion()` 或当前配置的 LSP 补全源）：应精确出现 `field`、`fields`，各一次；`field` 的 Detail 为 `float | int`。其他补全源的结果不算服务端证据。
2. 在 `field` 内触发悬停／定义：应有两个条件声明，指向当前夹具 URI 的原始完整名称范围：第 4 行第 6–11 列，以及第 6 行第 4–9 列。
3. 在第 10 行 UTF-16 第 41 列请求外层签名：标签为 `R pick(float3 x) — candidate; overload/variant not selected`，参数为 `float3 x`，activeParameter 为 0，不设置选定的 activeSignature。客户端 UI 高亮不等于服务端选定重载。

**不要求自动弹窗，手动触发即可。**

### Unknown 与恢复检查

把 `normalize(v)` 改为 `normalize(q)`，同步后按新文本重新计算查询位置：签名／悬停应为 null，定义／补全应为空。恢复为 `v` 后，应返回与原先精确一致的结果。

如需额外抽查，可重复 harness 中的向量／数组／资源夹具；`Texture2D<float3>` 为 Unknown，不是第三种资源匹配身份。确认 emoji 仍位于查询位置之前。保存实际命令／版本／哈希、观察到的标签／Detail／签名、Unknown／恢复及 UI 结果。

**用户已确认本节手工检查全部通过。** 这是用户执行反馈，不冒称主会话独立复现 UI。`normalize` 名称无定义跳转是明确排除项，不是验收失败；该内建规则没有源码声明，不能把官方文档 URL 冒充定义位置。有限 5C 据此完成最终交互门禁，阶段五整体仍待后续 5D。
