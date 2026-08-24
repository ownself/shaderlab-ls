# Legacy 冻结策略

`Server/` 是 v1 legacy 实现。自 v2 工程基线建立后进入冻结状态，直到 v2 完成迁移。

## 可以接受的改动

- server 无法启动、崩溃或协议严重回归的阻塞性修复；
- 数据损坏、安全问题和发布链阻塞修复；
- 为迁移验证补充测试或文档，且不扩大 legacy 语义架构；
- 经过验证后把静态数据或测试夹具复制到 v2，legacy 原行为保持不变。

## 不再接受的改动

- 新增 Completion、Hover、Definition、References、Diagnostics 或 Rename 语义能力；
- 扩展正则 `SymbolParser`、文本同名搜索或 legacy 全局索引；
- 为 v2 添加对 OmniSharp/DryIoc/Newtonsoft 的依赖；
- 在 legacy 与 v2 之间共享可变运行时状态或建立双写路径。

例外必须在 PR 中说明用户阻塞、影响范围、为何不能在 v2 修复，以及移除/迁移计划。v2 成为默认可执行程序后，legacy 按发布计划移入 `legacy/` 或删除。
