# ShaderLab LS — Neovim 开发测试插件

> 日常使用请安装 [`shaderlab.nvim`](https://github.com/ownself/shaderlab.nvim)，它会自动下载服务器，无需配置。本目录用于针对本地构建的开发和集成测试。

要求 Neovim 0.11+（当前实测 0.12.6）和 PATH 中的 .NET 10（或 Native AOT 二进制）。当前服务器支持 ShaderLab 与独立 `.hlsl`/`.cginc`/`.compute` 诊断、层级大纲（`documentSymbol`）、折叠（`foldingRange`）、`#include` 跳转链接（`documentLink`）、读写高亮（`documentHighlight`）、语义着色（`semanticTokens/full`）、工作区符号跳转（`workspace/symbol`）、Markdown 悬停（含约 100 个 HLSL 内置函数与结构体/宏文档）、补全（`CompletionList` + `isIncomplete`）、签名帮助、定义跳转、默认开箱单文档引用（`references`）及经等价认证的局部重命名（`rename`）。VS Code 用户可使用同仓 [`clients/vscode/`](../vscode/README.md)。

## 构建

从仓库根目录执行：

```sh
dotnet build ShaderLab.sln -c Release
```

插件默认通过 `dotnet <仓库>/src/ShaderLab.LanguageServer/bin/Release/net10.0/ShaderLab.LanguageServer.dll` 启动，不自动构建，不依赖 AOT。仓库路径从插件文件位置推导，无需硬编码。

## lazy.nvim 本地关联

在自己的插件 spec 目录中添加独立 Lua 文件，例如：

```lua
return {
  dir = '/path/to/shaderlab-ls/clients/neovim',
  name = 'shaderlab-ls-dev',
  lazy = false,
  config = function()
    require('shaderlab_ls').setup()
  end,
}
```

删除该 spec 即可取消关联。插件没有第三方 Lua 依赖，也不覆盖已有 LSP 配置；如果现有 HLSL 服务器也自动启动，会存在多个客户端，排查时可用 `:checkhealth vim.lsp` 和 `:lua vim.print(vim.lsp.get_clients({bufnr=0}))` 查看。

非 lazy.nvim 用户将本目录加入 runtimepath 后调用 `require('shaderlab_ls').setup()` 即可。

## 行为与可选配置

- 自动识别 `.shader` 为 shaderlab；`.hlsl`、`.cginc`、`.cg`、`.compute` 为 hlsl。
- FileType 触发时启动/复用 `shaderlab_ls`，按 Unity 项目标记或 Git/解决方案寻找根目录；无标记时以文件所在目录为根。
- 使用 Neovim 内建客户端完成打开、编辑、关闭同步及 UTF-16 协商。
- 可传 `init_options = { diagnostics = true, logLevel = 'warning' }` 或 `settings = { shaderlab = { diagnostics = true, logLevel = 'warning' } }`；logLevel 支持 off/warning/info，控制服务端功能日志（底层协议错误日志仍保留）。
- include 配置必须放在 `setup({ init_options = { includes = { projectRoot = '/absolute/project', includeDirectories = {}, unityIncludeDirectory = '/absolute/CGIncludes', undefinedMacrosAreZero = false } } })` 内，而非 lazy.nvim spec 顶层。`includes = vim.NIL` 可禁用；默认开放宏环境保留 Unknown，封闭环境必须显式选择。详见 [依赖生命周期](../../docs/dependency-lifecycle.md)。
- 服务器在客户端支持 dynamicRegistration / relativePatternSupport 时动态注册 workspace glob 和实际配置的外部 include 根（最多 64 根）；配置切换会协调旧注册清理和新注册。客户端接受注册不等于事件必达；插件另有 BufWritePost 通知兜底。不支持、拒绝注册、漏事件或疑似 overflow 时，对当前 client 请求 `workspace/executeCommand`，参数 `{ command = 'shaderlab.rescanDependencies', arguments = {} }`；响应 `{ publishedDocuments = N }`，按原宿主版本刷新陈旧消费者，不自动检测 overflow。详见 [watcher/恢复契约](../../docs/stage6-watcher-recovery.md)。
- `textDocument/references` 默认已启用（未配置 `workspaceIndex` 时提供单文档确定引用，预算 256 KB / 32K tokens）。跨文件工作区引用索引仍为显式 opt-in，默认策略已切换为 `"onDemand"`（仍支持显式指定 `strategy = 'legacy'`）。`workspaceIndex` 必须放在 `init_options` 内或 `settings.shaderlab` 内。下面的绝对路径示例不自动修改个人配置：

  ```lua
  require('shaderlab_ls').setup({
    init_options = {
      includes = { projectRoot = '/absolute/project' },
      workspaceIndex = {
        roots = { '/absolute/project/Assets' },
        excludedSubtrees = { '/absolute/project/Assets/Generated' },
        editableRoots = {}, -- 默认 navigation-only；不是 rename 授权
      },
    },
  })
  ```

  根和排除项为绝对目录子树，不是 glob；排除优先。包/引擎源码不自动加入扫描根，include 可提供根外导航，但不扩展消费者范围或编辑权限。关闭须显式 `workspaceIndex = vim.NIL`，省略配置保留原值。标准 `textDocument/references` 仅返回 `Location[]`；完整性另用 `workspace/executeCommand` 的 `shaderlab.referenceStatus`，`arguments` 是包含一个标准 references 参数对象的数组。状态包括 Disabled/Building/UnresolvedTarget/Stale/Partial/Complete；Complete 仅认证约定范围内有限直接名称语法与实际环境，不是所有 Unity 宏组合或 rename 授权。完整参数和边界见 [Stage 7 集成清单](../../docs/validation/stage7-integration.md)。
- 可传 `cmd = { '/path/to/ShaderLab.LanguageServer' }` 使用已发布程序；也可传 `on_exit` 观察退出结果。
- 可将光标放在调用括号内手动执行 `:lua vim.lsp.buf.signature_help()`。插件未配置自动签名弹窗或快捷键；候选标注未选择，客户端 UI 自行高亮首项不代表服务器选中重载。
- 修改服务端代码后先重新构建，再关闭/重启对应客户端；插件不会热替换运行中的服务端。

## 自动冒烟测试

在仓库根目录运行最小环境测试：

```sh
nvim --headless -u NONE -l clients/neovim/tests/smoke.lua
```

使用自己的完整配置运行：

```sh
nvim --headless "+lua dofile('clients/neovim/tests/smoke.lua')"
```

本机还可以检查 lazy.nvim 关联确实加载：

```sh
nvim --headless "+lua vim.g.shaderlab_ls_check_local_config=true; dofile('clients/neovim/tests/smoke.lua')"
```

可设置 `SHADERLAB_LS_TEST_EXE` 为最新原生程序绝对路径以替代 DLL。测试包含跨 include 定义/悬停和关闭组合配置的恢复，以及真实 Shader 完整签名 → `f(,)` → `f(1,)` → Unknown → 完整恢复、精确参数标签、activeParameter 的 0/省略及按同步版本等待诊断。这些空槽 fixture 的公开诊断数组为空；恢复内部保留的解析诊断不等于服务端公开发布的诊断。当前 Stage 5B 原生验证待执行，旧验收记录不代表本次通过。详见 [Stage 5B 清单](../../docs/validation/stage5b-integration.md)。

有界 5C 新增七组实际 Shader 场景、完整成员标识符补全、同一行 emoji 前缀的 UTF-16 查询、Unknown/恢复和依赖 overlay/close；同一命令现在还必须输出 `SHADERLAB_LS_5C_OK`。新场景尚待本次执行，旧 smoke/native 记录不算新功能验收；有限支持矩阵、原生最小/完整配置命令与手工位置见 [5C 集成清单](../../docs/validation/stage5c-integration.md)。

5D 整合包复用同一 smoke client，新增两条 Error 的完整 UTF-16 范围、按真实 didChange 版本逐项修复/清除、Unknown/恢复和无正文编辑的 includes 配置清除/恢复；还必须输出 `SHADERLAB_LS_5D_OK`。本包尚待新一轮托管双配置与新 native/手工执行，历史 5C 原生哈希不代表 5D。有限矩阵、外部合法语料配置与剩余门禁见 [5D 集成清单](../../docs/validation/stage5d-integration.md)。

Stage 6 复用同一 client/recorder，新增命令 capability 与真实 executeCommand 响应、两个宿主依赖真实空磁盘 header 的两条诊断 → 外部声明否决清空 → 空 header 恢复完整 UTF-16 范围，宿主版本不变；必须另见 `SHADERLAB_LS_6_OK`。不伪造 watched 通知，但允许客户端真实 watcher 抢先刷新，因此 editor 标记不是“独由命令恢复漏事件”的证明；确定性无事件证明由协议测试提供。本轮托管／原生／新增外部根交互门禁状态及一次性命令见 [Stage 6 集成清单](../../docs/validation/stage6-integration.md)，旧 5D 原生哈希不能代替。

Stage 8A（首个有限范围，未结项）helper 已接在 Stage 7 后：仅认证无共享/include/directive 的普通 HLSLPROGRAM 标量局部变量/参数，验证 prepareRename、原始 UTF-16 范围、实际打开版本的 documentChanges、双向捕获拒绝和服务端不应用编辑。预期标记 `SHADERLAB_LS_8A_OK`；父会话报告 reserved-name 修正前双配置 managed smoke 均通过全部六标记（非工作者执行）；修正后仍待父会话最终门禁，原生 NativeAOT 待验收，不把先前结果或脚本存在视为修正后通过。fixture 在失败时 didClose，目录由既有 smoke 的真实 client exit 清理。Standalone HLSL、CG、语义 annotation/数组/属性等保守拒绝，详见 [有限 rename 范围](../../docs/stage8a-local-rename.md)。

Stage 7 在 Stage 6 后复用同一 client，新增两个**未打开** Shader 消费者、共同磁盘 header、emoji 前缀后的精确 UTF-16 references 范围、includeDeclaration 开关及有限 Complete 状态；同会话修改一个消费者后显式 rescan 验证数量更新，未知 include 验证 Partial。此短暂确定性分支有界暂存该 client 的整个真实 watched 通知流（含混合/无关路径批次），重扫前/清理时按原批次与顺序转发，其它通知不变，避免晚到事件在状态与 references 请求间重启索引；不证明自动 watcher 送达。成功还须见 `SHADERLAB_LS_7_OK`。清理明确关闭 index/includes，watcher fixture 目录留至真实 client exit 后才删除。修正前首次最小配置因已证实的 watcher 重建竞态失败；修正后工作者一次最小 managed smoke 已通过，完整配置/父会话复核和 native 门禁仍待执行，不以脚本存在宣称通过；见 [Stage 7 集成清单](../../docs/validation/stage7-integration.md)。

成功输出 `SHADERLAB_LS_SMOKE_OK`，失败返回非零状态。测试创建临时 Shader，检查客户端附着、UTF-16、增量同步、大纲/悬停/补全真实请求、语法错误产生诊断以及修复后清除、didClose 与正常退出。同步正文的服务端最终状态由 .NET 协议测试验证；本插件不为测试添加私有读文档接口。

## 手动界面检查

1. 构建服务端，重启 Neovim。
2. 打开 `.shader`，运行 `:lua vim.print(vim.lsp.get_clients({bufnr=0}))`，确认 shaderlab_ls 已初始化。
3. 打开 `tests/ShaderLab.Tests/Fixtures/UrpStyle.shader`，执行 `:lua vim.lsp.buf.document_symbol()`，检查 Shader、Properties、Pass 与 HLSL 块层级和跳转范围。
4. 光标放在 Cull 或属性名上按 `K`；在 Pass 内新行输入 `Cu`，使用当前配置的 LSP 补全（内建 omnifunc 可用 `<C-x><C-o>`），应出现 Cull。在注释、字符串、HLSL 主体中不得出现 ShaderLab 候选。
5. 删除外层结束花括号，用 `:lua vim.diagnostic.open_float()` 查看诊断；补回后诊断应清除。快速修改数次，检查没有旧版本提示残留。
6. 输入中文、emoji，增加/删除多行文本；执行 `:bdelete` 关闭文档，确认诊断清除。正常退出 Neovim，检查 LSP 日志中是否有异常退出或同步错误。

需要调试时先运行 `:lua vim.lsp.set_log_level('debug')`，日志路径用 `:lua print(vim.lsp.log.get_filename())` 查询。日志可能包含完整源码，分享前脱敏，调试后恢复 warn 级别。

## 当前验证记录

- Windows / Neovim 0.12.6 / .NET 10：最小配置 headless 测试通过。
- 本机完整配置及 lazy.nvim 本地插件加载检查：headless 测试通过。
- 用户人工验收：Windows win-x64 AOT EXE 已用于真实 Neovim 客户端（检查 client.config.cmd），大纲、悬停、补全、诊断/修复、UTF-16、快速编辑与配置行为通过；注释/字符串直接补全请求返回空数组。blink 的其他来源单词候选不属于服务端误补全。
- 原生 EXE 在本机通过；未安装 .NET Runtime 的干净机器部署尚未验收，VS Code 按当前约定暂缓。

## 切换到 AOT 版本

先按仓库 README 发布服务器项目。建议在本地插件 spec 中配置绝对路径：

```lua
require('shaderlab_ls').setup({
  cmd = { '/absolute/path/to/artifacts/publish/win-x64/ShaderLab.LanguageServer.exe' },
})
```

若会话已有客户端，仅再次调用 setup 可能复用旧 DLL 进程。先执行 `:lua for _, c in ipairs(vim.lsp.get_clients({name='shaderlab_ls'})) do c:stop(true) end`，待停止后再次 setup，或修改 spec 后完全重启 Neovim。用 `:lua for _, c in ipairs(vim.lsp.get_clients({bufnr=0,name='shaderlab_ls'})) do vim.print(c.config.cmd) end` 确认实际命令是 EXE 而不是 dotnet。

### Unity environment discovery

The plugin selects the **nearest file ancestor** containing
`ProjectSettings/ProjectVersion.txt`, `Assets/`, and `Packages/`. It sends this
as the standard LSP root (Neovim supplies `rootUri`/`workspaceFolders`), not as
`includes.projectRoot`. Clients are reused only for the same root. An unrelated
Unity CWD never claims a file in another project. `setup({ root_dir = absolute_path })`
(or a function accepting the buffer number) explicitly overrides root selection.
Unowned HLSL/external headers are not auto-started; a header already attached to
its known owning client keeps that association. Non-Unity ShaderLab retains its
repository/directory single-file fallback. Do not configure a second automatic
HLSL client for these same Unity buffers.

Example (paths are examples, not scanned installation defaults):

```lua
require('shaderlab_ls').setup({
  init_options = {
    unity = { editorPaths = { 'C:/Program Files/Unity/Hub/Editor/2022.3.17f1' } },
  },
})
```

The server independently validates markers and reads `m_EditorVersion` and
`m_EditorVersionWithRevision`. `unity.editorPaths` accepts at most 32 absolute
installation **version roots**, each containing `Editor/Unity.exe` and
`Editor/Data/CGIncludes`. Windows executable `ProductVersion`, not directory
names, must match the full canonical version exactly. Revisions are compared
when both sources carry them. Multiple exact matches are ambiguous: configure
one path or use the existing explicit include configuration. No nearest-version
fallback, Unity process invocation, download, network lookup, or recursive
installation discovery is performed. macOS/Linux automatic editor metadata is
not supported; use explicit includes there. Stripped installations without
Unity.exe cannot be automatically verified even if CGIncludes exists.

Settings semantics (including `shaderlab`-nested settings):

* Initially absent `includes`: automatic Unity project environment.
* Omitted in later updates: retain the current mode/settings.
* `includes = vim.NIL` (JSON null): persistently disable include preprocessing.
* `includes = 'auto'`: explicitly reset to automatic discovery.
* An include object: existing absolute `projectRoot`, `includeDirectories`,
  `unityIncludeDirectory`, `undefinedMacrosAreZero` contract; fully authoritative,
  with **no** automatic filling of missing editor paths.

URP/Core packages still resolve from actual embedded packages, manifest/lock and
verified package metadata, never inferred from the editor version. Automatic
includes do not enable workspace indexing or enumerate all Library sources;
`workspaceIndex` remains independently opt-in.

Use `workspace/executeCommand` with command `shaderlab.environmentStatus` and
zero arguments (or one document URI string) for explicit JSON status: mode,
root/version/editor sources, selected paths, disabled/foreign-project flags and
reasons. A client owns at most one automatic Unity project; a foreign project's
auto includes are refused without disabling ordinary language features.
`shaderlab.rescanDependencies` refreshes environment metadata and diagnostics.
Watch notifications cover ProjectVersion.txt and Unity.exe as well as package
JSON; bounded metadata content is also checked on analysis requests. There is no
background polling. BCL executable metadata reads cannot be interrupted midway;
cancellation is checked before/after. ProjectVersion reads are limited to 16 KiB,
ancestor walks to 128 levels, and install paths to 32. Clients without watcher
coverage must rescan after saved environment changes.

Validation in this batch uses synthetic project fixtures and pure-Lua mocks.
The locally found Hub directories were stripped of Unity.exe; real executable
ProductVersion/revision validation remains a separate acceptance step, not a
claim made by these tests.

Environment freshness reads actual bounded ProjectVersion content and current
executable metadata, not only length/mtime. Same-length, preserved-mtime project
version edits therefore cannot silently reuse the old effective environment.
Auto mode also registers three precise directory membership patterns (`Assets`,
`Packages`, `ProjectSettings`) at its known project/workspace candidate. The
candidate remains watched after marker deletion without being reported as a
verified project. Clients/OSes that do not deliver directory membership events
still recover on the next request or explicit rescan. No ancestor-wide/all-file
watching is added. Watcher identity includes this auto-only coverage, including
when switching explicit/auto modes at the same root.

Targeted development checks:

```text
nvim --headless -u NONE -l clients/neovim/tests/unity_environment.lua
```

An additional opt-in **real Neovim/LSP** helper is provided, but execution requires
the broader-chain gate and a Release server build:

```text
nvim --headless -u NONE -l clients/neovim/tests/unity_environment_integration.lua
```

It creates temporary Unity markers, starts the repository plugin with no
explicit includes/projectRoot, verifies rootUri-derived status, same-project
client reuse/different-project separation despite unrelated CWD, and null,
explicit, and auto transitions. It does not select or validate any real installed
Unity editor and never modifies personal Neovim configuration.

### Session analysis API

`init_options.unity.analysisProfile` accepts `d3d11` (default), `vulkan`, `gles3`, or
`symbolic`. This is an API-only analysis assumption, not OS detection or Unity
compiler equivalence; shader targets and feature keywords are not supplied.
`:ShaderLabPlatform {profile}` switches the current buffer's sole attached
ShaderLab client only, with completion and server acknowledgement.
`:ShaderLabPlatform` prints server status. Ambiguous/unattached buffers are refused.
No personal/project/client configuration is modified. An explicit later configuration
profile replaces the session choice; omission retains it. Restart restores the
configured/default choice. See [full contract](../../docs/unity-environment.md).
