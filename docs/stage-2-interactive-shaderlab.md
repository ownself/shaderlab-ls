# 阶段 2：交互式 ShaderLab

范围：只分析已打开 shaderlab 文档；不解析内部 HLSL、不遍历 workspace/include；Neovim 优先，VS Code 暂缓；Windows win-x64 Native AOT 构建与本机 Neovim 人工集成验收已由用户完成。

## 公共契约

- `Analysis/DocumentAnalysis.cs`: 单个 immutable OpenDocument 快照，Source、可空 Parse、Limitation；过大或非 shaderlab 文档不解析。DocumentAnalysisStore 由串行 dispatch 访问；发布仍须 Documents.IsCurrent。
- `Protocol/LanguageTypes.cs`: 公共 LSP DTO 与 LanguageJsonContext，所有输出 source-generation；Range.From 使用 UTF-16。
- Providers 命名空间 `ShaderLab.LanguageServer.Features`，public static 方法，纯结果转换，不改文档、不做 IO、不注册协议处理器。父 agent 独占 LspServer.cs / 配置与公共 DTO / 入口注册。
- 沿用完整重解析，处理器在首次 await 前完成状态变更和分析；避免并发访问 store。诊断发送须在 write gate 内再次确认快照仍有效，关闭后无旧诊断。

## Lane board（multi-seam）

四个 provider 有独立可测试的输入/输出契约；各自隔离 worktree 从共同基础提交启动，不修改公共文件；每 lane 交付补丁与测试结果，主 agent 集成。

| lane | 独占文件/契约 | 隔离 | 验收 |
|---|---|---|---|
| diagnostics | Features/DiagnosticsProvider.cs、DiagnosticsProviderTests.cs；Build(DocumentAnalysis) -> PublishDiagnosticsParams | managed worktree | 诊断位置、severity、limitation、version；发布/清除由父集成 |
| outline | Features/DocumentSymbolProvider.cs、DocumentSymbolProviderTests.cs；Build(DocumentAnalysis) -> List<DocumentSymbol> | managed worktree | Shader/属性/SubShader/Pass/Program/Include，层级与 range |
| hover | Features/HoverProvider.cs、HoverProviderTests.cs；Build(DocumentAnalysis,int offset) -> HoverResult? | managed worktree | 常见命令、属性；注释/字符串/HLSL 拒绝 |
| completion | Features/CompletionProvider.cs、CompletionProviderTests.cs；Build(DocumentAnalysis,int offset) -> List<CompletionItem> | managed worktree | 合理上下文候选、注释/字符串/HLSL 拒绝、容错 |
| integration | LspServer.cs / protocol / analysis / 配置、日志、Neovim、文档和协议测试 | 主工作区 | source-gen JSON、版本保护、清除、capability、端到端 |
| review | 已集成结果只读审查 | 主工作区只读 | 有证据的问题与严重性，不自主扩大范围 |

## Todo

- [x] 公共分析和 DTO 契约。
- [x] 四个 provider 及单元测试。
- [x] 协议接入、配置校验、日志过滤。
- [x] 文档版本一致性、更新和关闭清除测试。
- [x] Neovim 自动化交互验收脚本与手动步骤。
- [x] 独立审查、修复与最终回归（首轮三项发现已修复，定向复审 Merge verdict: OK）。

## 集成验证

- Release 构建 0 警告/错误；254 项测试通过。
- Neovim 最小和本机完整配置 headless 覆盖大纲、悬停、补全、诊断产生/修复/关闭及退出。
- 诊断输出上限 200 条，另加一条 DiagnosticLimit 提示；避免合法大小源码产生超大传输帧。
- 发送诊断时使用处理器生命周期 token，输出阻塞仍能在连接取消时结束；写锁内检查快照身份及配置代次，存储支持该只读并发身份检查。
- 独立首轮审查发现的输出取消、诊断数量上限和 2/3 纹理类型前缀问题均已补测试修复。
- 用户人工验收通过：Windows win-x64 Native AOT 发布成功，`--version` 输出 `shaderlab-ls 0.1.0-dev`；Neovim 客户端 cmd 已确认为原生 EXE，而非 dotnet/DLL。
- 用户确认 AOT 下大纲、悬停、补全、诊断修复、UTF-16 位置、快速编辑及配置操作正常。注释/字符串补全直接请求返回空数组；blink 仍显示的单词候选来自其他补全源。
- 最初临时 setup 曾复用既有 DLL 客户端；停止旧客户端并重新配置后已确认 EXE。切换命令必须检查实际 client.config.cmd，不能只检查 setup 参数。
- 未执行：无 .NET Runtime 的干净机器部署验收；VS Code 按既定约定暂缓。人工结论来自用户报告，不标为 agent 自动执行。
