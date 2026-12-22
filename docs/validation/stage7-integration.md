# Stage 7 editor integration package — bounded stage closed

## 权威结项状态

用户在新原生双配置smoke通过后，确认关闭有界阶段七并继续推进。有限支持范围获接受；重复手工语义路径不再阻塞，UI呈现／交互跳转体验与真实项目规模留作后续试用，未执行项不记为通过。源码`48135bc0b2b9efbddb8ad339b644db8d8fec0401`、用户EXE SHA256 `5728DD12FD23AEA3E9C6FCB3FC91A680A6DC41F12E23242C225BDAF61CF7B906`、版本`shaderlab-ls 0.1.0-dev`。主会话1649项回归、双配置managed及用户双配置native五标记，独立最终审查均通过。下文pending／待结项文字保留为历史流程，由本状态取代。阶段七不授权rename；后续8A另立局部闭包／可编辑来源／版本化编辑证明。

## 用户原生证据与交互门禁调整

用户提供发布来源`48135bc0b2b9efbddb8ad339b644db8d8fec0401`，win-x64 NativeAOT发布成功，版本`shaderlab-ls 0.1.0-dev`，SHA256 `5728DD12FD23AEA3E9C6FCB3FC91A680A6DC41F12E23242C225BDAF61CF7B906`；最小／完整配置均提供5C／5D／6／7／原smoke五成功标记。这是用户执行证据，不冒称主会话原生复现。

用户尚未进行新增手工交互，并指出原说明不够清晰。门禁重新评估：既有真实Neovim原生smoke已覆盖协议引用列表、精确位置、声明过滤、未打开消费者、显式重扫及Partial；不再要求立即重复这些语义路径的手工验证。可视引用列表呈现、交互跳转体验和真实项目规模／响应性未验证，作为后续真实项目试用项，不混入自动验收成功声明。此调整不等于通用Unity兼容性或完整HLSL认证；有界范围最终结项仍须明确记录确认。

## 最终托管与审查门禁

生产语义／覆盖及调度／资源／生命周期两路独立静态复审均OK；客户端包及通知队列失败路径最终复审OK，无剩余问题。主会话完整Release 1649项通过、双配置managed smoke退出0且五标记齐全。随后仅补客户端通知队列失败路径，工作者确定性helper测试通过；未以静态审查冒称执行证据，也未为纯helper修正重复整套生产回归。

当前为可提交的有限阶段七实现，等待用户新原生、必要交互及有限支持范围确认后结项。未承诺完整HLSL／全宏变体索引或rename。通知队列即使转发失败，也按原顺序尝试全部已捕获批次后报告；保证调用尝试不丢失，不保证失败传输实际送达。

## 当前状态与证据边界

本包增加 Neovim 集成夹具和文档，不修改生产实现。父会话已报告完整 Release **1649通过、0失败、0跳过**。首次最小 managed smoke 在 Partial 状态后失败；日志明确显示状态请求 Partial/count=2，下一 references 请求因真实 watcher 再次失效已是 Building/count=0，不是稳定 Partial 丢结果。修正为下述显式重扫确定性分支后，工作者获授权运行一次最小 managed smoke，退出0且五标记齐全；独立协议测试补充稳定 Partial 的声明开关验证并通过。随后父会话遇到真实混合 watched 批次，原夹具明确拒绝而失败；按批准方向改为短暂排队整个 watched 流后，工作者一次最小 managed smoke 再次退出0、五标记齐全，确定性队列 helper 测试通过。父会话随后已执行最终最小／完整配置managed smoke：均退出0、五标记齐全，无本轮错误。最终整套生产Release回归1649通过，之后仅新增协议断言／Lua与文档调整；不机械重跑同一生产回归。原生和人工UI门禁仍待执行，不能以托管结果替代。旧 Stage6 native 哈希与 smoke 不能证明 Stage7。

## 自动 editor gate

`clients/neovim/tests/stage7.lua` 接在原 smoke 的 Stage6 之后、shutdown 之前，共用 client/通知 recorder。原 5C/5D/6 断言不变：

1. 新建独立临时目录，写一个 plain shared header 和两个引用它的 Shader；全部不打开、不 attach。
2. 显式配置 includes 与 workspaceIndex。通过有上限的状态条件等待 (`vim.wait` 让出事件循环，不紧密发送请求占满 FIFO) 等待有限 `Complete`、count=3。
3. 真正请求标准 `textDocument/references`，逐项校验三个 URI 和原始 UTF-16 范围。header 和 use 行均有 emoji 前缀；includeDeclaration=false 必须恰好两个 use，status count=2。
4. 直接改写第二个磁盘消费者为不引用 sharedValue，执行 `shaderlab.rescanDependencies`；同会话重新 Complete，use 只剩第一消费者。不以 publishedDocuments 数量证明完成。此短暂阶段临时排队该 client 的整个真实 `didChangeWatchedFiles` 流（包括混合批次和无关目录事件），保持批次内容及 watched 流 FIFO，不拆分、不丢弃。重扫前按原顺序转发已捕获通知，断言期间暂存晚到重复事件，清理前全部转发并恢复 notify；配置和其它通知不拦截。上限128通知/4096事件，超限按序转发队列及溢出原批次后显式失败。该分支不证明自动 watcher 送达，不是未修改 wire 的测试，也不重试已稳定的错误结果。
5. 添加缺失 include 的独立消费者并 rescan；必须 Partial/UnknownDependency，仍返回已确认的第一处 use。
6. 验证整个阶段未对 header/两消费者发送 didOpen。清理显式 `workspaceIndex = vim.NIL` 和 `includes = vim.NIL`，状态 Disabled；沿用 Stage6 的真实 watcher handler/请求 barrier 清理。目录交给原 smoke 的延迟清理 helper，真实客户端退出前不删。

成功标记：`SHADERLAB_LS_7_OK`，内容明确记录 queued real watch notifications 的显式 rescan 分支。集成 smoke 应包含 `SHADERLAB_LS_5C_OK`、`SHADERLAB_LS_5D_OK`、`SHADERLAB_LS_6_OK`、`SHADERLAB_LS_7_OK`、`SHADERLAB_LS_SMOKE_OK`，退出0。脚本失败非零；不要用重复重试替代定位。

父会话最终双配置已执行如下命令并通过；工作者此前另行执行过获授权的最小配置排查，不混同为父会话证据：

```powershell
nvim --headless -u NONE -l clients/neovim/tests/smoke.lua
nvim --headless "+lua vim.g.shaderlab_ls_check_local_config=true; dofile('clients/neovim/tests/smoke.lua')"
```

## 配置与状态协议

索引默认关闭。客户端例子见 [Neovim README](../../clients/neovim/README.md)。`workspaceIndex` 支持绝对目录数组 roots、excludedSubtrees、editableRoots。排除优先，不识别 glob；editableRoots 不可扩展扫描范围，省略为空（navigation-only）。用户须自行选择源码根/排除缓存生成目录，包与引擎目录不自动包含。根外 include 是导航依赖，不自动变成完整消费者范围或编辑权限。显式 null 禁用；省略字段保留旧配置。初始化 opt-in 才广告 references；运行中改变不动态注册 capability。

标准 `textDocument/references` 参数与 `Location[]` 不加自定义字段。独立状态请求：

```lua
client:request_sync('workspace/executeCommand', {
  command = 'shaderlab.referenceStatus',
  arguments = {{
    textDocument = { uri = 'file:///absolute/project/shared.hlsl' },
    position = { line = 0, character = 8 }, -- UTF-16
    context = { includeDeclaration = false },
  }},
}, 5000)
```

响应 `{ scope='agreed', state='Complete', gaps='None', count=2 }`。状态区分 Disabled、Building、UnresolvedTarget、Stale、Partial、Complete；count 是对应 declaration 开关的显示位置数，不是上下文数。日志提供同一查询状态；logLevel=off 仅关闭日志。若响应提交前源/依赖已变，返回 -32801 Content modified；取消为 -32800。Building 不等待后台任务，不允许请求占着 dispatch 自等。

Complete 仅为明确范围内实际消费者逐一认证的有限闭包：所有目录成员、原始源/overlay、配置/代次与依赖均新鲜，无可能相关的 Unknown/unsupported/budget gap；直接原始位置/单一明确 binding。不是完整 HLSL/Unity 编译环境，不枚举全部宏组合，不按同路径合并 Program 语义身份，不授权 rename。

## 有限支持/排除项

- 本 gate 覆盖真实 Shader Program include、两个未打开消费者、同名/遮蔽边界的生产协议测试补证，以及直接全局变量引用。精确位置使用原始 UTF-16，而非展开代码位置。
- 未知条件/缺失 include、宏生成或混合来源、模糊绑定、member/call/index 以及原始 Annotation/Attribute/结构体成员等尚未封闭认证语法都会保留 gap；已确认位置仍可作为 Partial 返回。
- 用户选择范围之外的消费者不在 Complete 承诺内。未知的 Unity 外部宏环境不能被默认为 true/false。
- 有界同步步骤、串行 idle-priority 调度，持续 wire 请求可以饿死构建。不能从个别响应时长承诺性能。文件系统最终检查仍存在外部 TOCTOU；不承诺原子磁盘快照。

## 审查/托管通过后的单次用户原生与人工清单（待执行，不在此发起请求）

1. 从父会话确认的最终源码发布一次 win-x64 NativeAOT；保存源码 commit/dirty 状态、完整命令、EXE 路径、`--version` 和 SHA256。使用既有 native toolchain，不修改个人配置。
2. 临时设置 `SHADERLAB_LS_TEST_EXE` 指向新 EXE，运行上述最小/完整配置 smoke 各一次；保存退出码及五个标记，finally 恢复原环境变量。旧 native 结果不得代替。
3. 在已确认使用新 EXE 的现有 Neovim client 中做一次合并手工检查：显式小源码根与 includes；打开一消费者，引用列表跳转到共享 header/另一消费者的准确位置；用 referenceStatus 确认相同查询的 Complete/count。改第二消费者后保存并 rescan，确认同会话数量/位置更新；制造一个缺失 include 确认 Partial 不冒称完整。确认原始文件内容/emoji列未被改写。
4. 恢复会话原有实际 includes/workspaceIndex（不要从 client.config 猜测运行中配置），关闭临时 buffers；客户端退出后再删测试目录。反馈版本/哈希、退出码/标记和一次手工结果即可，不要求重复5C/5D/6人工交互。

上述任何一步尚未执行；待父会话审查与托管 gate 通过后统一给用户，不提前宣称 Stage7 结项。
