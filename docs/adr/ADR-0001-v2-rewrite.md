# ADR-0001：并行重写与项目边界

- 状态：Accepted
- 日期：2026-08-24

## 背景

legacy `Server/` 同时耦合 OmniSharp/DryIoc、协议 DTO、正则语义分析和全局索引。原地替换会让新旧事实来源长期并存，也无法持续证明 NativeAOT 兼容性。

## 决策

在同一仓库中以 `ShaderLab.V2.sln` 并行建设 v2，legacy 保留到迁移门槛通过。生产项目固定为以下五层：

```text
ShaderLab.Core
      ↑
ShaderLab.Workspace
      ↑
ShaderLab.Features
      ↑
ShaderLab.Server  → ShaderLab.Protocol
```

职责和依赖约束如下：

- `ShaderLab.Core`：文本、语法、预处理和语义基础；不引用其他生产项目，不感知 LSP、文件系统和日志实现。
- `ShaderLab.Workspace`：文档、发现、include、compilation 和索引；只引用 Core。
- `ShaderLab.Features`：协议无关的编辑功能；只引用 Workspace。
- `ShaderLab.Protocol`：JSON-RPC framing 和实际使用的 LSP DTO；不引用 Core、Workspace 或 Features。
- `ShaderLab.Server`：composition root、routing、handlers 和配置；只引用 Features 与 Protocol。

每个生产项目有对应的 `net8.0` 测试项目。`ShaderLab.Core.Tests` 中的架构测试读取项目文件，要求引用图与上述白名单完全一致，并校验生产项目的 TFM/AOT 声明。

legacy 进入冻结状态：只接受导致现有用户无法启动、数据损坏、安全问题或发布阻塞的修复，不再增加语义功能。

## 后果

- 可以独立测试协议与语言核心，避免 LSP DTO 进入语义 API。
- 新功能可能需要跨层定义协议无关模型，初期文件数量会增加。
- 临时绕过依赖方向也会使架构测试失败；需要通过接口或 composition root 解决，而不是添加反向引用。
- v2 达到迁移门槛前需要同时维护两个可执行入口，但不双写语义功能。
