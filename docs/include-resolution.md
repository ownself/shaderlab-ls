# include 文件定位（4A）

WorkspaceFileProvider 只读取请求的文件，不扫描工作区。返回 WorkspaceFile（规范绝对 Path、URI、不可变 TextSnapshot、IsOverlay）。file URI 的打开快照优先于磁盘，即使文件尚未保存；关闭覆盖层后恢复磁盘内容。磁盘读入版本为 0，内容快照不可变，但不承诺磁盘文件在读取时被外部修改的原子性。磁盘依赖有效性和重分析在 4B 实现。

路径通过 GetFullPath 归一化 . / ..，Windows 按不区分大小写匹配，其他系统按大小写匹配；不解析符号链接/硬链接或 URI 编码别名。不支持 untitled 文件作为磁盘依赖。文件大小上限默认 4 Mi UTF-16 单位，超限报 IOException。

## 配置和优先级

IncludeConfiguration 保存 projectRoot、includeDirectories、unityIncludeDirectory（均为绝对路径）；构造时校验并按平台路径规则去重。TryParse 接收 JsonElement，失败返回错误和 null，不修改已有对象；后续 LSP 集成应只在解析成功时替换配置。目前这是 Workspace 层 API，尚未新增 LSP 设置项。

IncludeResolver.Resolve(includingFile, include, angled, configuration) 返回文件/空结果、Attempts 和 Problem。

- 普通引号 include：包含文件所在目录 → 配置目录顺序 → Unity include 目录。
- 普通尖括号 include：配置目录 → Unity include 目录，不搜索包含文件目录。
- Assets/ 显式路径：仅从项目 Assets 定位，不回退普通搜索目录，不允许 .. 逃逸 Assets。
- Packages/ 显式路径：映射目标包，不回退其他搜索目录，不允许逃逸包根。
- 拒绝绝对 include 和带冒号的 include。相对普通 include 允许 ../（常见源码用途），不是磁盘访问沙箱。
- 按顺序首个命中；配置目录间同名文件不是歧义，优先级决定。包多目录匹配同一版本则报歧义，不随意选择。

Attempts 记录已尝试文件路径；包定位还记录元数据路径与 cache 搜索模式。IO/JSON/权限失败转显式 Problem，不抛到服务连接。这里不提供文件系统权限绕过或安全隔离。

## Unity 包映射

1. Packages/<name>/package.json 名称匹配的嵌入包优先。
2. manifest 的 file: 本地包，或锁文件 local 来源，按 Packages 目录解析相对路径并检查包名。
3. registry 包优先使用 packages-lock.json 精确版本（允许传递依赖），无 lock 条目时使用 manifest 精确数字版本；校验 cache 目录 package.json 的名称和版本。
4. 多个匹配 cache 目录报告歧义；无匹配报告失败。Git/hash 和非精确版本尚不支持，不猜缓存目录。

不读取第三方 package.json 代码、不执行 UPM、不修改包配置。元数据通过文件提供器读取，支持未保存 manifest/package.json 覆盖。Resolve 可传入 DependencySnapshot，同时捕获文件与包目录成员以校验变化；完整 UPM 解析不在当前范围。

## 验收与边界

8 项临时目录测试覆盖搜索优先级/尖括号、路径去重、未保存覆盖/关闭恢复、Assets/包逃逸防护、锁版本选择、缓存歧义、嵌入/本地包、错误元数据和大小预算、配置失败。无需 Unity 安装。

4A 仅提供依赖读取/定位 API；未展开 #include、未加载其符号、未监听依赖更新。入口组合/依赖快照身份在 4B 接入，宏/条件在 4C/4D，跨文件 LSP 跳转在 4E。不将定位 API 完成等同于跨文件语言功能完成。
