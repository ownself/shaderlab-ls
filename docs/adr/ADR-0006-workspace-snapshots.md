# ADR-0006：不可变 Workspace Snapshot

- 状态：Accepted
- 日期：2026-08-24

## 背景

LSP 请求、文档更新和后台索引会并发发生。若服务直接读取可变全局容器，同一响应可能混用多个文档版本，并发布过期诊断或编辑。

## 决策

- Workspace 只向读取方发布不可变、带版本的 snapshot；更新先在私有 builder/state 中完成，再原子替换已发布实例。
- snapshot 聚合 workspace folders、磁盘文档与 open overlay、Unity/package/editor identity、syntax/regions/source maps、typed include graph、compilation snapshots 和索引贡献。
- 请求开始时捕获一个 snapshot，并显式接收 `CancellationToken`；不能在执行中偷偷切换到新版本。
- 文档、include closure、profile、package mapping 和 editor identity 的失效规则必须显式编码和测试。
- 发布诊断或 WorkspaceEdit 前重新核对文档/snapshot 版本；过期结果取消，不静默发布。
- didClose 只移除 overlay 并恢复磁盘版本，不删除磁盘文件的索引事实。

## 后果

- 读路径无须围绕每个集合加锁，响应具有一致版本语义。
- 更新会产生短生命周期对象，需要结构共享和有界缓存控制内存。
- 所有公共分析 API 都必须传递 snapshot/context 和 cancellation，不能依赖隐藏全局状态。
