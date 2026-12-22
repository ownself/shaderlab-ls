# Stage 6 最终集成验收包（用户确认的有界范围已结项）

## 权威最终状态

用户已明确确认正式关闭有界阶段六。生产基线`cccadd4`，原生发布来源`aa0171bd0ab467603d6a3edcc62a9eba9450ce55`，版本`shaderlab-ls 0.1.0-dev`，SHA256 `2DBD6F54BF25FB2F59F4FDF7E8B7DB5FB0B81EC741C467C02F9A04A197FD57BB`。用户双配置smoke四标记齐全；手工显式恢复分支的非空／空header均rescan=1，诊断清空／精确恢复，用户接受调度及恢复的有限范围。原生／UI为用户执行证据，不冒称主会话复现；客户端声明相对watch能力不等于自动事件送达，本轮未认定自动交付通过。

主会话1608项完整Release、显式Builtin／Core各13项、最小／完整托管Neovim与独立最终审查均通过。缓存、读取图、条件身份／来源和取消约束保持不变。用户明确接受FIFO／有界通知合并、取消／过期保护，不追加计时去抖或后台语义并行；漏报显式恢复，不自动检测未送达溢出。外部completion未测，100轮趋势不代表普遍无泄漏。本状态取代下文历史待确认／尚未结项描述，历史证据与失败过程保留。

手工辅助脚本在定位过程中曾遗漏filetype，修正后用户确认shaderlab／attached与正确诊断；跨会话临时状态丢失不是服务端故障。清理步骤已提供，尚未反馈其执行，不宣称临时夹具已释放。无需重复原生或5C／5D手工验收。

生产基线 `cccadd4`；本包仅增加真实客户端验收和说明，不新增语言、缓存、watcher 或调度功能。主计划仅由主会话维护。本页不以历史测试数、旧原生哈希或脚本存在宣称完成；最终源码 commit、执行输出和用户反馈须在审查后补记。

## 用户原生执行记录（手工交互尚未完成）

用户提供发布源码`aa0171bd0ab467603d6a3edcc62a9eba9450ce55`、发布成功、版本`shaderlab-ls 0.1.0-dev`，EXE SHA256 `2DBD6F54BF25FB2F59F4FDF7E8B7DB5FB0B81EC741C467C02F9A04A197FD57BB`，路径`artifacts/publish/win-x64/ShaderLab.LanguageServer.exe`。用户最小／完整配置均提供5C／5D／6／原smoke四成功标记，未报告失败。记录为用户执行，不冒称主会话原生复现。手工显式恢复分支现已由用户确认通过：同一夹具buf55，非空外部header重扫publishedDocuments=1、诊断清空；恢复空文件后重扫publishedDocuments=1，恢复恰好HlslMissingField／HlslArgumentCount两条Error，行4本地字节列41–46／47–48，随后inspect一致。客户端声明dynamicRegistration及relativePatternSupport，但本次不宣称自动外部事件送达通过。此前辅助脚本遗漏filetype与跨会话临时状态问题属于验收辅助代码问题，修正后filetype=shaderlab、attached=true，未修改生产或重发原生。有限调度范围现已获用户明确确认，详见文首权威最终状态。

## 主会话最终托管记录（权威当前状态）

主会话完整Release **1608通过、0失败、0跳过**；显式Builtin UnityShaderVariables.cginc／unity_DeltaTime及Core Random.hlsl／JenkinsHash各 **13项通过**。生命周期修正后主会话最小／完整配置托管smoke均 **exit 0**，四标记齐全、无ENOENT或resource-busy警告。此前首次完整editor失败为已修复历史，不从记录中抹去。最终独立静态复审 **OK、无问题发现**，两项手工清理P2已关闭；审查未执行测试，以上为主会话单独执行证据。

本验收包可合入；待用户明确有限调度范围、新原生及唯一新增交互反馈后才可关闭阶段六。下表早期待执行文字由本段托管记录取代，不代表当前未跑；用户侧门禁仍未通过。

## 门禁与证据边界

| 门禁 | 证据 / 当前状态 |
|---|---|
| watcher 注册/重配置/失败清理、64 根上限、晚响应、命令参数 | `WatcherRecoveryProtocolTests.cs`（实际为 `LspServerTests` partial）；工作者 focused gate 结果见下文，主会话最终完整回归待执行 |
| 无 watched 事件的真实外部磁盘修改/删除/重建，命令响应及原版本发布 | `RescanCommandRefreshesExternalSavedDependenciesWithoutHostEditsOrFakeEvents`：无动态 watcher 的协议测试，不借 editor watcher 竞态冒称独立命令证明 |
| 真实 editor capability + executeCommand + 两宿主诊断抑制/恢复 | `clients/neovim/tests/stage6.lua`，由原 smoke 同一 client/recorder 调用；工作者修正生命周期后最小/完整配置各一次 exit 0，四标记齐全且无 ENOENT/resource-busy；主会话最终复核另记 |
| 完整 Release、显式 Builtin/Core 语料 | 主会话审查后统一运行；沿用 [5D 配置三元组](stage5d-integration.md)，未配置 optional tests 不算语料通过 |
| 新 native 双配置、外部根交互 | 用户一次性执行下文；旧 5D SHA256 `602D77EB…` 不覆盖 Stage 6 |
| 独立最终审查、范围确认、主计划更新 | 待主会话；未收到新 native/交互结果前不得结项 |

Editor gate：临时 project 和 external 目录均在原 smoke workspace 外；真实磁盘空 header 被两个真实 Shader 引入，先等每个 URI/实际 didOpen 版本的恰好两条 Error，再磁盘写入 foreign 声明、执行标准命令、等两宿主空数组；恢复空磁盘 header、执行命令、等原 code/severity/完整 UTF-16 范围。emoji 在同一诊断行。每次操作前记录 publication 下标，旧的同版本空数组不能满足新操作；无正文编辑，清理时关闭 buffers、恢复前一条配置通知、通过真实 capability handlers 和有界响应 barrier 排空注册协调、还原 handler。Stage 6 放在旧 include 写入断言全部完成且 includes 已禁用之后；5D/6 临时目录统一保留到 client 真实退出并从客户端表移除后才删除，失败时也先停止并确认退出，否则保留目录报告。5D 仅增加可选延迟清理回调，不变诊断断言。

参数为 `{command='shaderlab.rescanDependencies', arguments={}}` 的真实 **request**，不是 notification。必须在 server capabilities 中广告该命令且响应为整数 `publishedDocuments`（本夹具 0–2）。真实客户端可能已经通过新 relative watcher 刷新：0 本身不是通过证据，两个宿主的新 publication 和精确 payload 才是。该竞态意味着此标记只证明 editor 功能路径，不独自证明“漏事件仅由命令恢复”，也不证明自动 watcher delivery。foreign 声明导致保守 provenance veto，不代表原两处错误已修复或支持 header 语义诊断。

## 已有测量及有限范围（不是本包重测）

[测量审计](stage6-measurement.md) 与 [后续报告](stage6-followup.md) 为历史证据，早期 watcher 缺口描述已由 [当前 watcher/恢复契约](../stage6-watcher-recovery.md) 更新；不要倒改历史数据。100 轮尾部无持续增长只说明该有界样本，不证明全项目无泄漏；burst queue-inclusive p95 约 7.35/4.64 ms 不是 handler 独占时间或内部合并次数。显式真实 Builtin/Core definition/hover 的有限样本已测，external completion **未测**；不能转用 synthetic completion 的结果宣称完整 Unity 性能达标。

本包不加入 timer debounce、后台语义并行、增量 parser 或自动 overflow 检测。现有 FIFO、有界相邻队列合并与取消不等于 timer debounce。基于已有 burst 数据建议有限 Stage 6 不追加 timer/background 调度，但该范围取舍仍须主会话取得用户确认并明确更新计划，不可悄悄勾选未实现项。用户此前选择的显式 rescan 恢复不承诺自动发现 overflow；客户端拒绝、不支持 relative patterns、丢事件或超 64 根时走显式恢复分支。注册被接受也不等于操作系统事件必达。watcher 审计改动不要求重新跑 100 轮纯缓存测量；若生产核心另有变化，由主会话重新评估。

## 工作者窄验证 / 主会话门禁

工作者初轮仅运行 watcher recovery focused tests、Lua 静态加载和 diff 检查；后续经授权为生命周期修正运行有限 editor smoke（记录见下），不运行完整 suite/native/perf。主会话审查后一次性跑完整回归、显式语料与双配置托管 smoke，并保存退出码和四个标记。

```powershell
dotnet test tests/ShaderLab.Tests/ShaderLab.Tests.csproj -c Release --no-restore --filter 'FullyQualifiedName~LspServerTests.Watcher|FullyQualifiedName~LspServerTests.RescanCommand' --logger 'console;verbosity=minimal'
nvim --headless -u NONE '+lua assert(loadfile("clients/neovim/tests/stage6.lua")); assert(loadfile("clients/neovim/tests/smoke.lua"))' +qa
# 以下由主会话最终运行，不是工作者执行记录：
dotnet test ShaderLab.sln -c Release --no-restore
nvim --headless -u NONE -l clients/neovim/tests/smoke.lua
nvim --headless "+lua vim.g.shaderlab_ls_check_local_config=true; dofile('clients/neovim/tests/smoke.lua')"
```

工作者本轮：上述修正后的 watcher/rescan filter **15 通过、0 失败、0 跳过**；Neovim `loadfile` 两文件静态加载通过，未启动 LSP。最初按文件名 `FullyQualifiedName~WatcherRecoveryProtocolTests` 过滤未匹配测试（不是通过证据），因为源码类为 `LspServerTests` partial，已改为上述实际方法前缀并重跑。`git diff --check` 通过。该初轮未跑 editor smoke、完整 suite、外部 corpus、native 或性能；后续生命周期修正的 editor 执行见文末，其他门禁仍另行记录。

## 用户一次性新原生包（审查与托管门禁通过后）

仓库根目录 PowerShell；不改个人配置，不重复 5C/5D 手工检查。两次 smoke 内仍会保留旧回归标记。使用已安装 native toolchain；任一命令失败停止并保存日志。

```powershell
$source = git rev-parse HEAD
$source
git status --short
dotnet publish src/ShaderLab.LanguageServer -c Release -r win-x64 -p:PublishAot=true -o artifacts/publish/win-x64
if ($LASTEXITCODE -ne 0) { throw 'publish failed' }
$exe = (Resolve-Path artifacts/publish/win-x64/ShaderLab.LanguageServer.exe).Path
& $exe --version
if ($LASTEXITCODE -ne 0) { throw 'version failed' }
Get-FileHash $exe -Algorithm SHA256
$priorExe = $env:SHADERLAB_LS_TEST_EXE
$env:SHADERLAB_LS_TEST_EXE = $exe
try {
  nvim --headless -u NONE -l clients/neovim/tests/smoke.lua
  $minimalExit = $LASTEXITCODE
  if ($minimalExit -ne 0) { throw "minimal smoke failed: $minimalExit" }
  nvim --headless "+lua vim.g.shaderlab_ls_check_local_config=true; dofile('clients/neovim/tests/smoke.lua')"
  $configuredExit = $LASTEXITCODE
  if ($configuredExit -ne 0) { throw "configured smoke failed: $configuredExit" }
  "minimal=$minimalExit configured=$configuredExit"
} finally { $env:SHADERLAB_LS_TEST_EXE = $priorExe }
```

每次须见 `SHADERLAB_LS_5C_OK`、`SHADERLAB_LS_5D_OK`、`SHADERLAB_LS_6_OK`、`SHADERLAB_LS_SMOKE_OK`。反馈源码 commit/dirty status、新 EXE 路径/version/SHA256、两退出码及四标记。哈希不自行证明源码对应关系；本步骤记录 publish 来源。不宣称无 .NET 的干净机器部署。

### 唯一新增交互：外部根实际保存刷新 / 显式恢复分支

使用已启动的新 native **现有** client（先打印 `client.config.cmd` 核对），不要增加第二套 setup 或改 dotfiles。以下 Lua 块必须从**已有shaderlab_ls附着的Shader缓冲区**启动。可把脚本保存到普通临时Lua文件，但保存后应切回该Shader缓冲区，再用绝对路径执行，例如`:luafile <unity-samples>/OriginUnityURP/luatest.lua`。**不要在Lua文件缓冲区执行`:luafile %`**：脚本用`bufnr=0`选择当前缓冲区的客户端，Lua缓冲区通常没有shaderlab_ls，首个assert会失败。若出现错误，请保留`:messages`中的完整错误和行号；不要重复执行已部分建立的夹具。不保存到个人配置。先确定该会话**实际生效的 includes**：初始化 init_options 提供初值，后续 settings / didChangeConfiguration 中显式 includes 才替换；省略 includes 不会清除当前值。`client.config` 不记录后续手动通知，不能自动推导服务端实际状态。下方 `restoreIncludes = vim.NIL` 仅适用于你已确认原来没有启用 includes 的会话；若原来启用，必须替换为该会话当前实际 includes 完整表。无法确定时不要执行夹具，先明确原配置；不得使用空 settings 或 truthy `settings or init_options` 猜测。保留 `_G.stage6manual` 只用于此次临时交互。

```lua
-- 在实际附着的 Shader buffer 执行；若有多个客户端，先核对实际 ID。
local c = assert(vim.lsp.get_clients({bufnr=0, name='shaderlab_ls'})[1])
vim.print(c.id, c.config.cmd)
local restoreIncludes = vim.NIL -- 仅在已确认原 includes 禁用时；否则填实际完整表
local d = vim.fn.tempname()
vim.fn.mkdir(d .. '/external', 'p')
vim.fn.mkdir(d .. '/project', 'p')
local h = d .. '/external/shared.hlsl'
vim.fn.writefile({}, h)
vim.fn.writefile({ 'Shader "Manual6" { SubShader { Pass {', 'HLSLPROGRAM',
  '#include <shared.hlsl>', 'struct S {float field;}; float f(int a);',
  'float use(S value){/*😀*/ return value.fielx+f(1,2);}', 'ENDHLSL', '} } }' }, d .. '/project/main.shader')
_G.stage6manual = { c=c, d=d, h=h,
  saved={shaderlab={includes=vim.deepcopy(restoreIncludes)}} }
c:notify('workspace/didChangeConfiguration', {settings={shaderlab={includes={
  projectRoot=d .. '/project', includeDirectories={d .. '/external'},
}}}})
-- Avoid FileType autostart of a second client for the temp project.
vim.cmd('noautocmd edit ' .. vim.fn.fnameescape(d .. '/project/main.shader'))
vim.cmd('noautocmd setfiletype shaderlab')
stage6manual.buf = vim.api.nvim_get_current_buf()
assert(vim.lsp.buf_attach_client(stage6manual.buf, c.id))
```

1. 等待 `vim.diagnostic.get(stage6manual.buf)` 恰好 `HlslMissingField` / `HlslArgumentCount` 两条 Error。查看 `c.capabilities.workspace.didChangeWatchedFiles` 和 LSP 日志中的实际注册/拒绝；无 relative 支持不得称外部根自动覆盖。
2. 从 **另一个 PowerShell** 用该 `stage6manual.h` 的实际路径写 `float foreignValue;`（`Set-Content -LiteralPath '<header>' -Value 'float foreignValue;'`）。不要在 Neovim 打开/保存 header，避免插件 BufWritePost 兜底。不要编辑宿主，也不发 hover/definition 等可能触发 freshness 的查询；只查看本地 `vim.diagnostic.get(stage6manual.buf)`。若自动变为空，记录确有自动 publication；这才是本次实际外部根交付证据。
3. 若未自动清空，记录 capability/日志并走允许的显式分支，不把等待超时称自动通过：
   `:lua vim.print(stage6manual.c:request_sync('workspace/executeCommand', {command='shaderlab.rescanDependencies', arguments={}}, 10000, stage6manual.buf))`
   必须无 RPC error、有整数 publishedDocuments，之后本地诊断为空。不是查询到空就假定命令起效。
4. 另一 PowerShell 用 `[System.IO.File]::WriteAllText('<header>', '')` 恢复真正空文件。不编辑宿主，观察自动恢复；如未交付，再执行同一命令。最终必须恢复两条原 code/Error/范围，宿主无正文改动。反馈“自动两次交付”或“显式恢复分支 + 实际 capability/警告/响应”，不要强行合并为自动通过。零基行 4 的 UTF-16 范围与 5D fixture 一致：字段 39–44、调用 45–46；客户端本地字节列不是 wire UTF-16 列。
5. 无论成功失败都运行下方清理块。各步骤独立尝试；先恢复显式原 includes，再停止**所选测试 client**，等待其实际退出/从客户端表移除后删除目录（`is_stopped()` 只表示正在停止，不是退出确认）。若超时则保留目录并打印路径，不盲删 watcher 根。此操作停止该 client 的其他附着 buffers；结束后按原有正常启动方式重新打开/附着，不修改 dotfiles，也不另加 setup。

```lua
local m = assert(stage6manual)
local function attempt(label, fn)
  local ok, err = pcall(fn)
  if not ok then vim.notify(label .. ': ' .. tostring(err), vim.log.levels.ERROR) end
end
attempt('buffer cleanup', function()
  if m.buf and vim.api.nvim_buf_is_valid(m.buf) then
    vim.api.nvim_buf_delete(m.buf, {force=true})
  end
end)
attempt('restore actual includes', function()
  assert(m.c:notify('workspace/didChangeConfiguration', {settings=m.saved}))
  local r = m.c:request_sync('shaderlab/test-unregistered', {}, 3000)
  assert(r and r.err and r.err.code == -32601, 'restore ordering barrier failed')
end)
attempt('stop selected test client', function() m.c:stop() end)
local retired = vim.wait(10000, function()
  return vim.lsp.get_client_by_id(m.c.id) == nil
end, 20)
if retired then
  attempt('directory cleanup', function() assert(vim.fn.delete(m.d, 'rf') == 0) end)
  _G.stage6manual = nil
else
  vim.notify('Client exit not confirmed; retain fixture: ' .. m.d, vim.log.levels.ERROR)
end
```

工作者生命周期修正验证：最初移动 Stage 6/延迟自身目录清理后，完整配置仍在 5D 后输出 ENOENT（exit 0），定位到 5D 自身删除尚被 relative watcher 使用的根。经授权只给 5D 增加可选延迟清理回调、统一 exit-owned 目录生命周期后，最小和完整配置各重跑一次，均 exit 0、四标记齐全、无 ENOENT 或 resource-busy。旧 smoke 各 include 内容/定义/hover/completion 断言未删改，未禁用 watcher、未加重试或任意 sleep。本修正未重跑完整 managed suite；主会话此前报告 1608 通过，不冒称工作者复现。

不要求重复旧 UI、大纲/签名/5C/5D 手工，也不要求本包新增 native 性能测试。失败、版本错配、仅旧 publication 或新标记缺失均保留未通过状态；完整闭环仍待上述实测反馈及范围确认。
