# 4B 入口与依赖生命周期

## 接入范围

服务器通过 `initializationOptions.includes` 或 `settings.shaderlab.includes` 启用依赖跟踪：

```json
{"includes":{"projectRoot":"D:/UnityProject","includeDirectories":["D:/SharedShaders"],"unityIncludeDirectory":"D:/Unity/CGIncludes"}}
```

路径必须绝对；整个配置更新原子校验，失败保留原值；includes=null 关闭。未配置时保持单文档分析，不猜 Unity 安装位置。

DocumentAnalysis.EntryPlans 为 Program 记录 Shader/SubShader 共享块及自身正文，家族隔离且保留原始位置。当前只建立来源计划，不合并 binder 结果，最终组合语义留待预处理/条件/LSP 适配。

EntryDependencies 对独立 HLSL 和计划中的正文递归收集字面量 #include/#include_with_pragmas。收集是保守失效依赖，不是语义执行：未知/关闭条件中的字面量 include 也可进入读取集，但不会使声明或宏可见。另外通过每入口独立的 PreprocessedEntry 执行无条件 define/undef/include，捕获可展开为字面路径的宏 include；依赖捕获共享同一读取集。未知条件处停止并记录 limitation，不宣称收集所有宏路径。循环用路径 visited 截止只适用于读取集，不用来判断合法重复 include 的预处理执行。

## 生命周期

- include、包元数据、缺失查找及 PackageCache 目录成员统一进入 DependencySnapshot，打开覆盖层优先。
- Analyze 在请求和发布前校验依赖；失效时重建主文档分析及捕获。
- didOpen/didChange/didClose 后，按读取路径查受影响的打开主文档并重新分析/发布；主文档版本可以不变。
- 配置变更清空入口登记和分析缓存，重新发布打开文档。
- workspace/didChangeWatchedFiles 通知触发已登记入口的失效检查，含目录变化/先前缺失文件；Neovim 插件已提供 BufWritePost 保存通知兜底，覆盖 shader/HLSL/CG/compute/JSON；外部工具修改、创建/删除仍需客户端 watcher，服务器已在客户端声明 dynamicRegistration 后通过 client/registerCapability 注册 workspace 文件 glob，创建/修改/删除均监听；只覆盖客户端 workspace 文件夹，外部搜索根仍依赖保存兜底或请求时校验，不启动服务器后台扫描。没有文件通知时，下一次主文档功能请求仍会检查内容。
- publishDiagnostics 的输出 gate 内校验主快照、配置代次和捕获依赖，过期结果丢弃。丢弃不会凭空推送新结果，需要变更通知或后续请求触发新分析。磁盘校验不是文件系统原子事务，不能排除检查后的外部写入。

## 预算与限制

每读取集最多 256 文件、16 Mi UTF-16，每文件 4 Mi；目录模式最多 256 项，每模式最多 256 目录；遍历深度 32、词法工作输入合计 16 Mi。取消传播，超限或错误记录内部 limitation，不伪装完整依赖图。同步磁盘单次读取仍不是可立即取消 IO。路径仅 GetFullPath 归一化，不做 symlink 身份解析。

PreprocessedEntry 已组合共享段/正文的宏环境，顺序执行 include 并保留 MacroToken 来源；未将其 token 适配到语义树。组合候选现已接入定义/悬停/补全及真实来源映射，依赖错误仍不发布编译器级诊断；条件候选和真实语料兼容仍在验收。未宣称完整 Unity 兼容或条件精确的读取集。4B 生命周期接入已实现，完整语义入口验收仍依赖后续阶段。

## 测试

临时目录测试验证：未保存依赖打开/编辑/关闭会使主文件重复发布且版本保持不变；递归循环与缺失文件创建可终止并失效；包元数据覆盖与目录歧义使快照失效；输出 gate 阻塞期间依赖改变会丢弃排队结果。共享范围/家族规则仍有自编测试，真实 Unity 对照尚待阶段四最终验收。
