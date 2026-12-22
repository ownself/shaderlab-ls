# Rider / ReSharper Unity ShaderLab 架构调查

只读研究公开仓库 JetBrains/resharper-unity，commit 614f9f28232c0058542d96365748c5fe4be108bb。未运行Rider性能基准、未构建该仓库、不修改其文件。以下源路径相对于resharper/resharper-unity/src，测试另标。仅列实际可验证的实现，不推断未公开平台内部算法；不是完整平台源码审计。

## 核心结论

该插件不是单独实现完整HLSL语言服务，也不能证实其仅建include图。ShaderLab外壳有自己的lexer/parser/PSI，嵌入内容作为带物理范围的CppFileLocation接入ReSharper C++/HLSL平台。Unity层负责项目源文件、Program元数据、HLSL方言、编译环境、隐式依赖、变体和失效。CppGlobalSymbolCache、CppRootInclusionContext、CppHLSLDialect以及通用搜索实现不在本仓库内，无法在此还原全部索引调度/内存/按需解析策略。

## 1 文件发现与项目身份

Unity.Shaders/HlslSupport/Integration/Cpp/UnityShaderModuleProvider.cs：UnityShaderModule + project handler将shader/compute/hlsl项目文件投影为独立PSI源；OnProjectFileChanged按Added/Removed/Modified增量发出模块变化。ShaderFilesProperties区别用户和package文件，ShaderLab/compute参与ICache，HLSL属性不参与同一个ICache（不是“没有任何索引”）。

Integration/Cpp/HlslInShaderLabFilesProvider.cs：InjectedHlslInitialFilesProvider遍历已有PSI source modules，提取ShaderLab内CppFileLocation，逐文件检查Interruption；不是自行对磁盘无限递归扫描。

## 2 外壳解析与嵌入

Unity.Shaders/ShaderLab/Psi/ShaderLabLanguageService.cs创建ShaderLabParser及lexer；Parsing/ShaderLab.lex提供词法定义。Integration/Injections/InjectedHlslInjectionProvider.cs适用于ICgContent，派生CppInjectionProviderBase；以sourceFile + 原始TextRange构建CppFileLocation，IncludeBlock标记为injected header，并在重生成时替换原始CgContent。

这是按区域身份集成平台，不是把多个Pass代码拼成一个无上下文文本。不能直接从这一点认证所有Unity可见性与编译器完全一致。

## 3 两类持久化元数据缓存

ShaderLab/Psi/Caches/ShaderLabCache.cs：保存Shader名字和声明offset，用于ShaderLab声明层。不要将其误认为HLSL函数索引。

ShaderProgramCache.cs：派生SimplePsiSourceFileCacheWithLocalCache，使用IPersistentIndexManager和marshaller；持久项保存每个区域range及ShaderProgramInfo，局部表保存location→info、path→locations及keyword→locations。

BuildForShaderLabFile遍历CgContent，ReadProgramInfo调用CppLexer扫描，读取pragma/target/features及派生宏，而非在该方法里执行完整语义绑定。TryGetOrReadUpToDateProgramInfo在缓存未更新时直接读取当前document buffer，并明确记录PSI未commit的边界。路径多source冲突、旧location移除均显式处理。

通用本地包装实现位于Unity/Common/Psi/Caches/SimplePsiSourceFileCacheWithLocalCache.cs；持久索引基类PsiSourceFileCacheWithLocalCache在平台依赖，不在这里。

## 4 include与编译环境

Integration/Cpp/InjectedHlslInclusionContextProvider.cs：验证location；取得当前ShaderProgramInfo；生成编译属性；调用CppRootInclusionContext.Create；PushInclude后通过CppGlobalSymbolCache.LookupAndProcessTableForFile处理隐式前置区域/依赖，再PopInclude。可验证是复用文件表/上下文接口，不能断言其内部只建图、不建AST或如何并发。

Integration/Injections/InjectedHlslFileLocationTracker.cs：持久记录嵌入range和ProgramType，HLSLPROGRAM配HLSLINCLUDE，CGPROGRAM配CGINCLUDE；CG自动引入HLSLSupport、UnityShaderVariables、UnityCG，Surface再增加Lighting/UnityPBSLighting/AutoLight；同时添加ShaderConfig。它不是显式#include全工作区图的完整实现。

Integration/Cpp/UnityHlslCppCompilationPropertiesProvider.cs：设置HLSL方言、CGIncludes及solution搜索路径、强制ShaderConfig、UNITY_VERSION、custom providers、Surface宏及program宏。

UnityGameEngineDirectiveResolver.cs：Packages路径若磁盘下不存在，通过PackageManager把package id映射到真实PackageFolder，并为路径补全提供package列表。

## 5 方言、语义、变体

ShaderLab/Language/UnityHlslDialectBase.cs继承平台CppHLSLDialect；UnityShaderLabHlslDialect增加Unity pragma和semantic清单。并非把HLSL当普通C++硬解析。

HlslSupport/ShaderVariants/ShaderVariantsManager.cs使用设置中的ShaderApi/Platform/keywords，通过change provider与ShaderProgramCache联动；ShaderVariantMacrosProvider提供环境宏。这是可选择分析环境，不是穷举所有变体后把结果无条件合并。

## 6 References / Rename / 补全

ShaderLab/Psi/Search/ShaderLabUsageSearchFactory.cs只为IShaderLabDeclaredElement提供自定义searcher；Property搜索域限源文件，其他ShaderLab元素可到solution。ShaderLabReferenceSearcher.cs将名字与目标交给平台ReferenceSearchSourceFileProcessor；不能把此实现当作HLSL函数Find Usages。

测试test/src/Unity.Tests/Unity/ShaderLab/Feature/Services/References/CppUnityHlslReferenceTest.cs接受CppQualifiedReferenceSimpleReference，解析到CppResolveEntityDeclaredElement/CppPreprocessorDeclaredElement/CppPathDeclaredElement。这证实HLSL引用绑定走Cpp平台；该测试主要验证reference resolve，不能等同于完整Find Usages性能证明。Refactorings/Rename/CppHlslRenameTest.cs亦为平台集成测试入口。

HlslSupport/Feature/Services/CodeCompletion/HlslSemanticItemsProvider.cs基于CppCodeCompletionContext/Cpp类型为semantic提供补全；主要符号补全与函数类型能力来自平台，Unity层补充语义项。不能简单移植这些provider就得到完整语言服务。

## 7 编辑与缓存失效

InjectedHlslCachingService.cs明确覆写默认注入缓存：空白变化也必须重新计算，因为原始绝对offset会变化。module文件事件、location移除、program cache UpToDate、多source路径身份都显式参与。说明范围映射和缓存正确性不是可省略成本。

## 8 诊断体验边界

UnityHlslAllErrorsPredicate.cs按配置抑制未解析名字错误，支持对render-pipelines包的抑制。因此“IDE看起来没有报错”不能直接视为全语义正确；也不能据此断言其引用搜索是文本匹配。

## 与shaderlab-ls对照

| 层 | 本项目现状 | 借鉴方向 |
|---|---|---|
| 启动索引 | 可选事务内逐文件预处理/绑定，重启重建 | 元数据与重语义分离、持久化摘要 |
| Program身份 | 已有segment/entry及原始坐标 | 作为一等cache key，带配置/依赖generation |
| 消费者发现 | 严格全域posting索引或开放宿主发现 | 轻量include反向图 + 名字候选索引；仅是候选筛选 |
| 局部References | 依赖workspace索引 | 独立当前owner闭包路径，避免等待全域构建 |
| 全域查询 | QueryRouted逐一验证inventory与全部依赖，扫描postings | 目标索引、增量失效generation，避免每请求全域IO |
| 调度 | idle同步步骤，大文件可占用dispatcher | 可取消分片或隔离工作线程、优先交互；不共享可变AST |
| 保守闭包 | 全域gaps令Complete不可得，仍可能返回部分 | 对目标报告覆盖、Unknown与真空分开；不能掩盖缺口 |

当前64秒且References空：不能据Rider源码认定仅预算不足。我们的RoutedReferencePostings有成员、未闭合语法、条件可判定等支持门禁；具体billboard符号为何未入posting还须逐目标status与阶段计数追踪。查询几秒也可能受全inventory/依赖一致性重读影响，但未做profile不能称已证实瓶颈。

## 可追踪实施计划

见[References与工作区索引改造计划](../plans/reference-index-modernization.md)，包含RI-01～13任务、依赖、验收和性能目标；目前只规划，未开始实施。

## 建议分步方向（未实现）

1. 先记录失败目标的身份/拒绝原因与查询阶段耗时，避免盲目改预算。
2. 当前函数参数/局部References不依赖全工作区，严格闭包返回。
3. 建轻量文件/Program/include图及标识符候选摘要，按需解析目标相关上下文；不要常驻全工程AST/postings。
4. 分离不可变语义缓存、generation失效、请求优先级，再考虑持久化摘要。
5. 用同一商业只读锚点比较启动/峰值内存/交互P50-P95/结果集合，而非仅非空。

这是架构建议，不是Rider内部所有算法的还原。没有直接拷贝第三方代码；若将来复用应另审license。
