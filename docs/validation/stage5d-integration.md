# 5D 两条保守诊断：整合验收包（有界范围已结项）

## 权威结项记录

用户已同意两条诊断的有限范围，确认本文手工交互均如预期，并反馈新原生产物与两次headless smoke成功输出。有界5D正式结项；阶段五按已约定有限矩阵完成，未解析名称诊断延期，不代表完整HLSL／Unity编译器兼容。

- 原生版本：`shaderlab-ls 0.1.0-dev`
- 产物：`<repo>\artifacts\publish\win-x64\ShaderLab.LanguageServer.exe`
- SHA256：`602D77EB1FC36B0882E446DD51D1945097B00D5C6B6CEEB460A039E5B2AD50B1`
- 用户最小／完整配置两次均输出`SHADERLAB_LS_5C_OK`、`SHADERLAB_LS_5D_OK`、`SHADERLAB_LS_SMOKE_OK`；手工交互已另行确认。
- 主会话1541项完整托管回归、显式Builtin／Core各13项、最小／完整配置托管Neovim通过；依赖生命周期补证及既有真实wire分析取消共89项相关测试通过，独立审查OK。
- 生产整合`6a5694a`、验收包`04c432b`、依赖补证`70abf76`。用户未另附发布源码版本／退出码输出，记录为用户原生证据，不冒称主会话独立发布复现或哈希包含源码版本。

本记录取代下文历史“待原生／手工／未结项”文字；下文执行步骤和证据边界继续有效。未配置的可选目录语料不算验收，不宣称header字段语义诊断或wire取消新语义publication。

基线 `6a5694a`，不是新语言特性批次。仅冻结 `HlslMissingField` 和 `HlslArgumentCount`；完整证书、全部实际消费者归约、来源否决及两规则共享的累计事务见 [诊断契约](../stage5d-diagnostics.md)。历史主会话 683 项选定回归、首片 1479 项完整回归和 5C 原生记录均不能替代本批门禁。

## 当前执行记录

主会话初轮完整Release回归1541项通过（0失败／0跳过）；此轮可选外部目标未配置，不据此声称语料验收。随后测试夹具修正，没有生产改动，主会话分别显式配置Builtin UnityShaderVariables.cginc／unity_DeltaTime及Core Random.hlsl／JenkinsHash，各13项通过，包含每组两种真实Shader目标的定义URI根目录及完整范围文本校验。最小和完整本地配置的托管Neovim均输出SHADERLAB_LS_5C_OK、SHADERLAB_LS_5D_OK、SHADERLAB_LS_SMOKE_OK。独立最终静态复审OK、P1／P2均关闭且无新问题；新原生／手工交互与下文范围决策尚未完成。初次外部调用缺少HEADER／SYMBOL而失败，已补齐配置，不计为通过证据。工作者执行与主会话执行分别记录，不冒称审查者独立复现。

## 有限矩阵与排除项

| 输入/操作 | 承诺 | 证据位置 |
|---|---|---|
| 直接局部/参数结构体接收者、完整字面字段 | 全部可行结构均确定缺失才报 `HlslMissingField` Error；完整字段 UTF-16 范围 | MissingFieldDiagnosticsTests；stage5d.lua |
| 完整源码函数调用 | 每个可行完整签名参数数均不符才报 `HlslArgumentCount` Error；完整被调名称范围；不诊断类型不符 | ArgumentCountDiagnosticsTests；stage5d.lua |
| 同宿主共享、多个实际 Program | 每个真实消费者分别证明，最终原始位置只发布一次；任一 Unknown/Unsupported/缺失路由则抑制 | 两规则既有共享测试和 v1错→v2修→v3错协议 |
| 两条错误在 emoji 后同一行 | 恰好两个 code/severity=1/完整范围；只修字段剩数量，再修调用为空，恢复相同诊断 | Stage5dIntegrationTests；stage5d.lua |
| 同行 Unknown 返回类型和接收者类型 | 两条均抑制，恢复后重现；不把未知名称升级为 Error | stage5d.lua |
| float、struct、固定数组、显式资源合法数量 | 无未解释 Error（不是证明全部 HLSL 合法） | 固定 managed 矩阵 |
| 未知 Unity 隐式名字、未知宏/类型、残缺编辑 | 不产生级联确定错误 | 固定 managed 矩阵 |
| includes 配置关闭→开启 | 无 host didChange，原版本清除→恢复两条 | stage5d.lua，主会话最小／完整配置通过 |
| 显式真实 Builtin/Core header + 两种 Shader 目标 | 真实 include 定义可解析，无未解释 Error；并非完整语义理解 | 可选外部测试，必须配置后单独记录 |

外部 include 的 **foreign provenance veto** 仍然有效。成功解析 header 不表示逐字段验证 header、Unity 编译兼容或语义诊断已支持 header；包括宏在内的非字面来源可使整入口两条诊断诚实地抑制。未知函数/名字、builtin/构造器、调用/全局/数组接收者、一般类型错配/排名、复杂推导、不完整签名与一般恢复均不在两条证书的承诺内。任一同数量签名已足以抑制数量错误，不要求参数适用性相同。预算/候选/事实耗尽丢弃整个两规则事务；原 parser/lexical 诊断不受影响。

**用户已明确同意本次5D以两条有限诊断结项，未解析名称诊断延期。** 待已知／Unity隐式符号安全政策完善后，另行决定名称诊断范围；不将未知名称当作确定错误，不宣称该功能已经实现。此范围决策不取消两条现有证书的证明要求，也不自动替代原生／手工验收。

## 运行与记录（仓库根目录）

工作者只运行新类和既有诊断测试，不运行完整 suite、Neovim、性能或 native。可选测试沿用既有测试的无配置返回约定，**通过数不等于配置语料通过**。

```powershell
dotnet test tests/ShaderLab.Tests/ShaderLab.Tests.csproj -c Release --filter 'FullyQualifiedName~Stage5dIntegrationTests|FullyQualifiedName~MissingFieldDiagnosticsTests|FullyQualifiedName~ArgumentCountDiagnosticsTests|FullyQualifiedName~DiagnosticsProviderTests' --logger 'console;verbosity=minimal'
```

外部语料不写入仓库，不需要新锁文件。为已知合法 `.shader` 文件准备独立固定目录（包括所需相对 includes），记录目录身份、文件清单/哈希；该测试递归检查所有 `.shader`，空目录失败，任何 Error 均失败，无宽泛白名单：

```powershell
$env:SHADERLAB_TEST_VALID_CORPUS = '<absolute-fixed-valid-corpus-root>'
dotnet test tests/ShaderLab.Tests/ShaderLab.Tests.csproj -c Release --filter FullyQualifiedName~ConfiguredExternalValidShaderCorpusHasNoUnexplainedErrors
Remove-Item Env:SHADERLAB_TEST_VALID_CORPUS
```

真实 Unity 两目标沿用 `UnityIncludeAcceptanceTests` 的路径变量：先 Builtin，再 Core 各运行一次（每次两个目标均带真实 symbol probe；第二个另加 POSITION/SV_POSITION 恒等入口参数函数）。本有界夹具仅接受既有两组选择：Builtin `UnityShaderVariables.cginc` / `unity_DeltaTime` 使用 `float use(){return unity_DeltaTime.x;}`；Core `Random.hlsl` / `JenkinsHash` 使用 `uint use(){return JenkinsHash(1u);}`。其他 symbol 显式失败，不以泛型拼接把向量或函数组当标量。定义断言逐项检查 URI 位于实际配置根下、目标完整范围精确拼写 symbol；不猜机器路径或伪造注入定义：

```powershell
$env:SHADERLAB_TEST_UNITY_INCLUDE = '<absolute-Builtin-or-Core-root>'
$env:SHADERLAB_TEST_UNITY_HEADER = '<relative-header>'
$env:SHADERLAB_TEST_UNITY_SYMBOL = '<existing-known-source-symbol>'
dotnet test tests/ShaderLab.Tests/ShaderLab.Tests.csproj -c Release --filter FullyQualifiedName~ConfiguredRealUnityHeaderShaderTargetsHaveNoUnexplainedErrors
Remove-Item Env:SHADERLAB_TEST_UNITY_INCLUDE,Env:SHADERLAB_TEST_UNITY_HEADER,Env:SHADERLAB_TEST_UNITY_SYMBOL
```

这些检查无 Error 不意味着 include 成功时所有字段都被验证。真实 symbol 定义的非空、配置根 URI 和目标原文范围断言用于区分成功 include 与缺失依赖否决（也排除误命中 host-local 声明）；依赖/宏/不支持来源仍可抑制语义诊断。两个目标的真实定义证明都只针对上述 probe；第二目标的 vertex 函数直接返回 position，不调用 UnityObjectToClipPos，不声称该 Unity 隐式 helper 已绑定，也不以 no-Error 作为 Unity 编译器合法性证明。无配置运行不是外部语料证据。主会话另按授权执行完整回归、现有 Unity 场景与未改动的 [5A 基线](stage5-baseline.md)，不把基线改称 5D 诊断延迟。

## 真实客户端与原生门禁（托管客户端已通过，新原生待用户执行）

`stage5d.lua` 由既有 smoke 同一 client/recorder/check 调用；没有第二套 LSP setup。每次编辑从真实 didChange 读取版本，等待该 URI/版本 publication；断言整个数组恰好为预期 code/Error/完整 UTF-16 范围，不凭旧诊断数量判断成功。包括配置刷新原版本清除/恢复，不声称自动弹窗。

```powershell
dotnet build ShaderLab.sln -c Release
nvim --headless -u NONE -l clients/neovim/tests/smoke.lua
nvim --headless "+lua vim.g.shaderlab_ls_check_local_config=true; dofile('clients/neovim/tests/smoke.lua')"
```

两种配置都必须看到 `SHADERLAB_LS_5D_OK`、既有 `SHADERLAB_LS_5C_OK`、`SHADERLAB_LS_SMOKE_OK`，并记录退出状态。5C 原生 SHA256 `E34C5B88FD8D0F4AE7C4C942358A9B17107E9F695E7AF7BB47C35D837AC4CE35` **仅属历史 5C，不是 5D**。本轮须新产物：

```powershell
dotnet publish src/ShaderLab.LanguageServer -c Release -r win-x64 -p:PublishAot=true -o artifacts/publish/win-x64
$exe = (Resolve-Path artifacts/publish/win-x64/ShaderLab.LanguageServer.exe).Path
& $exe --version
Get-FileHash $exe -Algorithm SHA256
$env:SHADERLAB_LS_TEST_EXE = $exe
try {
  nvim --headless -u NONE -l clients/neovim/tests/smoke.lua
  nvim --headless "+lua vim.g.shaderlab_ls_check_local_config=true; dofile('clients/neovim/tests/smoke.lua')"
} finally { Remove-Item Env:SHADERLAB_LS_TEST_EXE }
```

保存源码 commit、新 EXE 路径/version/hash、每个进程退出码及完整标记；不修改个人配置或宣称干净机器部署。

### 手工交互（用户已确认通过；原生产物身份与smoke输出待记录）

用户已反馈本节手工交互全部完成、均如预期，作为用户UI执行证据记录，包括两条诊断的完整范围、逐项修复清除、Unknown／恢复及配置刷新等本节检查。不冒称主会话独立复现；本反馈未附新原生产物版本／SHA256及两种headless smoke输出，不能仅凭手工确认代替产物对应门禁。

在项目/Assets 外的临时目录保存 `manual.shader`，现有插件配置 includes.projectRoot 为该目录，cmd 为新 EXE，重启并核对实际 client.config.cmd：

```shaderlab
Shader "Manual5D" { SubShader { Pass {
HLSLPROGRAM
struct S {float field;}; float f(int a);
float use(S value){/*😀*/ return value.fielx+f(1,2);}
ENDHLSL
} } }
```

零基行 3：`fielx` UTF-16 **39–44**；`f` UTF-16 **45–46**。手动 `:lua vim.diagnostic.open_float()` 或 `vim.diagnostic.get(0)` 检查 code、Error 及下划线完整标识符（客户端内部列为字节，wire range 才是 UTF-16）。不要求自动浮窗。

1. 恰好两条：`HlslMissingField` 与 `HlslArgumentCount`，不得把 emoji 后字节列当 UTF-16 列。
2. 只将 `fielx` 改为 `field`：只剩数量错误；再将 `f(1,2)` 改为 `f(1)`：为空。
3. 恢复原文：两条恢复；将 `S value` 改为 `Missing value` 且声明 `float f` 改为 `Missing f`：两条均消失；恢复声明再现两条。
4. 快速重复修改与恢复；关文档后清除，不得残留旧版本标记。配置 includes 禁用应清除，重新启用应在无正文编辑时恢复。

红旗：Unknown 出 Error、字段修好后仍留字段错误、只有数量正确但 code/range 错误、恢复后遗漏、配置切换需编辑正文才刷新、旧 EXE 冒充新产物。任一出现记录失败，不强行勾选。

## 取消、依赖生命周期与未完成门禁

- 既有 `OrderedDispatchProtocolTests.WireCancelInterruptsActualHlslAnalysisThenQueuedEditsResolveOnlyVersionThreeWithInputOpen` 证明真实 wire 取消中断实际 HLSL 分析。两规则现有单元用例证明诊断内部 mid-work 取消及预算整轮回滚。两类证据不能拼成“wire 取消了新的语义 publication”；didChange 发布不是带请求 id 的分析请求。本包没有新增生产 hook 来制造此声明。
- 新配置清除/恢复已由主会话最小／完整配置托管客户端实际执行通过。新增[依赖生命周期证据](stage5d-dependencies.md)：实际空磁盘header基线可发布两条宿主诊断；依赖didOpen／didChange引入外部来源时两条抑制，didClose回到空磁盘header时恢复原code／Error／完整UTF-16范围，主文档版本始终7，响应边界区分各发布区间。主会话相关89项测试通过，包括既有真实wire分析取消；新增协议证据独立静态审查OK、无问题发现。此为诊断抑制／恢复，不宣称header字段诊断已支持，不改foreign provenance veto。
- 新语义诊断的真实 wire in-flight cancellation publication 专项未执行/未证明；本有限范围采用既有真实分析wire取消＋诊断内部取消／事务回滚作为取消证据，主会话本轮已复跑对应wire测试；不另造didChange请求id或宣称wire已中断语义publication。更强的publication专项不属于本轮有限支持承诺。
- 当前已有主会话1541项完整托管回归、显式Builtin／Core各13项、双配置托管editor和独立审查OK，详见文首；不要把以下工作者历史记录误作当前未执行状态。性能基线按风险／最终门禁另行判断，不为文档确认重复测量。新native与UI待用户执行，5D未最终关闭。

### 配置目标修正执行记录

独立审查 P1（入口目标缺少配置 symbol）与 P2（仅非空定义不足以证明 header 来源）已在测试局部修正，最终独立复核OK；以下为工作者历史执行记录，主会话另行复跑结果见文首。工作者显式设置完整 INCLUDE/HEADER/SYMBOL 三元组后，Builtin `UnityShaderVariables.cginc` / `unity_DeltaTime`：Stage5dIntegrationTests **13 通过、0 失败、0 跳过 / 报告 1 s**；Core 10.5.1 `Random.hlsl` / `JenkinsHash`：同类 **13 通过、0 失败、0 跳过 / 184 ms**。每次含两个配置 bool 目标，四个真实 header 来源及精确 symbol 范围断言均实际执行。其余 optional 外部目录测试未配置，不算固定目录语料验收；未跑完整 suite、新 editor/native/performance。没有设置 closed-macro 环境变量，仍为默认开放宏环境。
