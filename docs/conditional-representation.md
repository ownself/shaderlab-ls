# 阶段4F：条件化表示与guarded-first分析（约定有界范围已完成）

主计划见 `shaderlab-ls计划文档.md` §4F。以下当前状态优先于后文按时间保留的历史记录；历史中的“未提交／未接入默认LSP”仅描述当时检查点。

## 当前实现与证据

- 配置include的入口已由 `83b9cb3` 切换为guarded-first。Accepted不运行旧完整程序枚举；Unsupported/Incomplete及不支持查询按显式原因有界兼容。BudgetExceeded/DependencyFailure/取消不授权二次枚举，NoBinding不猜测兜底。
- 共享条件DAG、宏历史、条件输出、结构continuation、局部声明与条件查询已经接入定义/悬停/基础名称及简单成员补全；原语法树独立保留。声明顺序、Program/家族/兄弟SubShader隔离与原始UTF-16位置保留。
- 共享INCLUDE源码按实际消费入口独立查询，最多32入口；任何相关入口不支持则丢弃局部答案，预算保持typed失败。无消费入口保留source-only恢复。复杂跨入口语义不伪造统一作用域。
- 现有字段起点 `input.|field` 和非空前缀走新模型。`2902cf3` 另接入闭合函数内单个直接receiver的 `return input.|;` / `input.|;` 补全专用恢复：ordinary仍Unsupported，原诊断保留，查询不得作为通用Accepted分析使用。EOF/复杂receiver/多缺失不在支持范围。
- 声明收集累计200000解析token，在shell/字段/region列表复制前计费；结构1000000计费单位覆盖消费、continuation比较、状态复制和header匹配。单次provenance内部成本、逻辑求解、所有分配/总耗时不是该计数的完整保证。
- 最新491项托管测试通过。包含新旧小输入URI/范围对照、条件增长、跨include来源、协议overlay/config切换及共享查询、删除重建、确定性取消/发布保护、资源正反例；514df69下Release0警告/错误、最小/完整Neovim smoke及两个配置语料已重新通过。
- Builtin开放宏代表目标unity_DeltaTime与Core10.5.1 JenkinsHash通过，检查真实URI和符号原文范围，且未启动兼容枚举；不是全Unity编译等价证明。
- 用户主路径增量人工A/B/C正常，B修正unityIncludeDirectory配置后通过；141c61e后用户另确认共享双Program恢复/完整字段导航/删回恢复人工通过；用户已明确确认前述原生smoke通过，未附完整日志。
- scoped只读审查已通过上述已提交增量，测试由主会话运行。审查不等于全阶段验收。

## 剩余边界

- 复杂receiver、结构体方法/嵌套及未知成员类型等仍显式降级；严格单缺失成员范围外的共享缺失语法/未映射空白恢复、大头文件活动编辑仍待实现和验证。
- 全请求资源预算、provenance内部比较和完整取消响应边界仍待加强；同步IO/锁等待不保证即时取消。
- 磁盘删除/重建的watched-files通知协议回归5a8108e已通过并审查，验证通知驱动发布先于后续query；不等同OS事件投递。用户原生smoke已确认通过。
- 旧路径保留为对照/有界兼容，不可提高枚举上限或静默选首分支来掩盖未支持问题。4F及阶段四已按约定有界范围结项。

## 历史开发记录

以下内容按时间记录设计/修复过程，不作为当前完成清单。

## 初始数据链

- PresenceConditions：每次分析独立的共享布尔DAG；节点预算16384，条件身份不能跨arena使用；三值求值不是可满足性证明。
- ConditionalMacroBindings：一张条件宏表，写入只遮罩当前生效区域；显式undef与外部未知分开。有界顺序写入历史使片段按MacroVersion查询先前定义，不复制完整环境。
- GuardedPreprocessor：按条件遍历指令/源码，输出顺序片段。未展开的标识符条件不作确定折叠；宏写入使后续谓词身份换代，保守但尚不精确。
- ConditionalOutput：片段携带条件、原文token来源、include实例及宏版本，不是普通HLSL程序。
- GuardedDeclarationRegions：仅提出词法区域，条件切开语法时降级；宏可能改变括号结构，因此区域成功不代表声明完整。
- GuardedExpansion：对局部区域实际涉及的名称及替换依赖，按历史条件绑定展开，最多32局部替代、64已检查名称、256工作步；不枚举无关宏组合。paste生成新的已知条件宏尚降级。
- GuardedDeclarations：实验性局部声明集合，保存条件和来源映射；语法诊断/不闭合范围拒绝，不把恢复出的局部符号提升为全局。不是按名称搜索替代引用绑定。

## 当前证据

410项全套测试通过；包含100独立条件组线性片段增长、50无关宏不增加局部声明展开、历史float/int定义、条件同名声明2候选/公共声明1候选、foreign arena、名称扫描预算、宏生成作用域边界拒绝等。只读审查曾发现未展开条件错误折叠和历史缺失，均已修复；局部符号门禁最新复审进行中。

## 尚未接通

- 条件表达式实际读取历史宏绑定，精确条件相关性与不可行区域过滤。
- include递归共用条件宏历史、依赖快照、条件guard/once状态和实例身份。
- 条件作用域/声明顺序/遮蔽查询与跨声明类型关联。
- LSP定义/悬停/补全切换，真实Built-in开放环境及Core对照。
- 全局工作量/内存预算、完整取消边界、独立最终审查与原生产物验收。

现有默认路径保持不变。未完成项目不能通过静默选择第一宏、拼接互斥文本或提高旧候选预算解决。

## 工作区与局部条件增量

目前420项测试及现有Neovim smoke通过（默认LSP仍旧路径）。新路径已接入snapshot-aware include解析、条件once/规范guard、宏路径和共享历史、I/O降级、封闭策略，以及按历史宏值展开的普通条件；显式undef只在谓词求值规范为0，未知覆盖仍未知。相关小步只读复审通过，测试由父会话执行。

真实Core10.5.1 Random.hlsl新路径能收集JenkinsHash声明，尚不是LSP导航证据。Built-in UnityShaderVariables已完成条件化预处理，不再被旧完整路径32预算阻断，但局部声明区域在跨片段CBUFFER_START/END和GLOBAL_CBUFFER_END处降级，整体声明收集尚失败。不能忽略wrapper、硬编码宏名或当作所有字段无条件全局来伪装修复。

局部分析现保存每个区域/替代的ordinal、条件、include实例和composition，即使没有根声明也不丢弃；下一步需条件化作用域流，处理宏生成wrapper跨片段，再构建入口级有序根查询与局部遮蔽。当前仍未接入默认LSP，未提交。

## 条件结构流增量（仍未接入默认LSP）

GuardedStructure按展开后结构跨片段延续，frontier只保存作用域栈、待定token和括号/关闭模式，已输出声明不参与合流身份。cbuffer/struct使用通用HLSL关键字，不硬编码Unity wrapper名；struct缺失分号和尾随实例当前明确降级，cbuffer允许裸关闭。作用域和声明保存include实例，已输出声明有流序号。

423项测试通过：40个独立条件字段输出40字段+1后续声明，不乘成完整buffer变体；wrapper存在/空替换、struct关闭负例等。新结构流复审曾发现struct尾随上下文丢失，已修复，最新复审进行中。

真实Builtin结构试跑仍失败，首次未匹配关闭已定位到HLSLSupport偏移13099的GLOBAL_CBUFFER_END替换；尚未默认LSP接入、无真实Builtin通过声明。复杂条件当前作为带版本原子，局部绑定组合只以有界命题求解排除不可能；超出求解上限保留Unknown，不能将它当作确实可行。后续需要完善定义谓词关系和宏历史相关性后再进行条件查询。

当前425项测试通过，补充32原子范围的可满足/不可满足检查、参数/取消边界、defined布尔关系；结构流仍未交给符号收集器或默认LSP。Builtin仍在展开后的CBUFFER_END关闭遇到不匹配上下文，不能称验收通过。最新defined逻辑解析定向复审进行中。

## 结构与直接名字查询实验

最新427项托管测试通过。新增Tseitin CNF+有界单位传播求解（上限为传播子句访问数，非全操作数），独立只读审查OK；100个固定种子随机小DAG与穷举对照通过。Unknown不作为false。

真实Builtin开放环境：条件预处理→结构流→逐声明完整性解析→GuardedLookup直接引用→原始头文件URI链路单独配置测试通过（约701ms单测试，不是性能基准）。此结果尚不是LSP协议或用户AOT证据。默认LSP仍旧路径。

BuildStructural将cbuffer成员放在逻辑入口可见区域，但struct字段尚未支持跨区域类型连接；GuardedLookup只允许binder标记的直接未解析名称/类型查入口先前声明，优先保留本区域已有词法绑定，禁止未知成员转成同名全局查找。当前入口查询复审进行中，重载、struct遗漏与条件遮蔽完整性仍需核对，不能据Builtin单符号通过宣布默认切换。

## 上下文结构与查询修正

当前430项测试和既有Neovim smoke通过。struct用独立容器ID连接根类型声明与条件字段，字段逐个在真实header/closing上下文解析，不提升根；未知成员类型/方法查询暂显式降级。空struct顺序使用统一结构事件计数修复；同名条件float/int查询返回2个互斥定义，递归重载保留先前候选，局部参数仍遮蔽根，后续变量不绑定先前引用。最新空struct修复定向复审进行中。

前次真实Builtin开放查询通过发生在支持简单struct的原型阶段，严格安全门禁曾使其退回未支持；加入上下文结构后再次通过，但新增方法/未知类型门禁后的真实运行尚待重跑。不要把历史成功解释成当前默认LSP能力。所有4F改动仍未提交且未接入默认协议。

当前431项测试+既有smoke通过；unknown数组元素类型门禁已修复，真实Builtin开放collector/query在该门禁后重跑通过。新增受限直接接收者成员查询以容器ID连接字段，S/Other同名field测试通过；类型遮蔽/声明顺序/预算定向复审中。默认LSP仍未接入，此记录不是交付关闭。

## 独立HLSL协议桥接（审查中，尚未提交）

435项测试通过。独立HLSL旧平坦预处理明确预算失败时，尝试GuardedEntry并复用同一DependencySnapshot；只有结构/语法完整性无降级时附加新结果，用于定义与悬停。补全与嵌入Program尚未切换，旧预算限制保留在日志，不声称所有功能完整。查询预算异常/取消传播与生命周期最新复审进行中。

新增真实LSP协议测试：8独立分支include导致旧路径预算失败后，textDocument/definition返回头文件target位置；默认功能provider的Builtin开放环境unity_DeltaTime已单独配置重跑通过（约693ms单测试，非基准）。现有最小Neovim smoke通过，但新路径尚无最新原生EXE人工证据。

协议桥接修正：专用GuardedQueryBudgetException由handler日志+空/null响应处理，不捕获取消；request token已传入新lookup。声明位置跳转/悬停和映射Keyword内建类型悬停恢复。436项测试通过，含130候选耗尽协议响应不报内部错误、不返回截断候选，及预取消provider检查。最新复审进行中。

437项测试通过，新增真实协议覆盖：fallback主文件版本不变时，打开头文件未保存覆盖令定义行号移动，关闭覆盖后回到磁盘行号；130候选预算错误规范化回归通过。定义/悬停桥接修复的只读复审OK，补全安全桥接方案审查中。

当前440项测试通过+最小smoke；关键字补全遗漏已修复并复审OK。嵌入Program现也可按预算失败触发新路径：HlslEntryPlan有序共享片段保留原文位置，每plan新arena/宏状态，includedFile与hostSegment分开guard/once策略；按Program半开范围路由。两Pass共享include/宏及隔离、头文件定义/悬停/直接补全通过，最新独立审查中。GuardedView复用原始树/语义，不重复解析，不共享兄弟guarded入口集合。

当前441项测试、最小/完整本地Neovim smoke通过；ShaderLab真实协议覆盖两Program定义/第二Program悬停及补全/兄弟私有隔离。默认provider实际Builtin开放target与Core基线单独重跑通过。当前生产路径仍先运行旧预处理、预算失败才用新路径；这不是4F最终默认替换。活动编辑、点号补全、跨片段调用/复杂类型及总预算仍待补，最新协议增量审查中。

当前445项测试+最小smoke通过；新增4个bounded legacy/guarded对照用例，明确候选数1/1/2/2并比较完整URI+半开范围，非仅非空；Shader协议增量已只读复审OK with notes，精确行列/回退日志加强。内部Query显式Resolved/NoBinding/UnsupportedContext/BudgetExceeded正审查中；provider消费typed结果但尚无主路径默认切换。

446项测试通过。typed Query复审发现非空结果掩盖不支持的接收者替代，已去掉earlyResolved；当前凡映射到unknown-owner/member的查询保守返回Unsupported+空候选，低层Resolve简单成员原型不直接暴露。input/make()混合接收者反例通过。该安全限制不是成员查询完成，最新定向复审中。完整默认替换仍未实现。

最新446项测试+最小smoke通过；双Program协议生命周期覆盖同一header打开覆盖、仅header增量变更、关闭恢复，两入口原始行号40→41→42→40，URI/column6固定，宿主未编辑。Mixed query安全限制复审OK；成员逐替代coverage计划独立分析中。

447项测试+最小smoke通过。成员coverage按composition+binding span记录，只有每个receiver的生效区域均被声明位置可见的容器覆盖才Supported；字段不存在可NoBinding。正向simple Query和provider定义/悬停通过，input/make()混合两种顺序均Unsupported空结果。新coverage复审中，点号补全/未完成函数尚未支持。

当前449项测试通过；接收者整体存在区域+每类型容器覆盖检查复审OK。Neovim最小/完整扩展smoke已实际触发8组独立条件旧预算失败，新路径定义/精确原始行40/悬停/直接前缀补全通过。另有一Program因未知字段类型降级、兄弟Program仍正确跳转的回归。当前只是可用预算回退，不是默认优先路径，未完成活动编辑/成员补全/共享块查询等4F条目，新AOT验收尚未进行。

已提交改造检查点d0a1c35（非阶段关闭）。后续增量正开发：完整member token的前缀补全复用接收者/容器coverage，混合input/make()返回Unsupported空候选；provider input.fi可返回field且不提供float关键字。449测试+最小smoke通过，独立复审中。裸input.未完成语法尚不支持，不宣称已完成活动编辑。

成员前缀边界修复复审OK：非空前缀按offset-1半开映射保留同源全部替代、排除后继分号。实际input.fi末尾、完整field末尾、混合调用接收者末尾回归通过；449全套通过。裸点号仍明确Unsupported。

60ad73c已提交成员前缀补全+半开边界审查修复。当前450项测试；新协议回归验证guarded复杂头→普通int overlay→关闭恢复guarded float，宿主未编辑，行40→0→40且悬停类型int→float，无旧附件残留。默认优先路由方案只读分析中，不作为完成声明。

默认优先迁移准备：类型化GuardedAnalysisStatus由显式producer产生，修复nested budget传播/unterminated Incomplete；451项测试涵盖predicate/include/slice预算贯穿及IO分类。旧macro字符串限制仍保守Unsupported，依赖资源IOException目前DependencyFailure，不宣称所有失败已细分。RoutedHlslEntry原型拥有一次guarded分析及lazy兼容缓存（取消前不commit），尚未接到生产Capture，旧路由未改。类型传播最新复审中。

状态传播最新修复：明确非法macro/undef/alternate/unsupported directive和raw异常设Unsupported；lexer按诊断code报告Incomplete，不按文字猜测。451测试+smoke通过，最新复审中。RoutedHlslEntry的budget/dependency状态禁止兼容枚举（仍未wired），取消不缓存。当前默认生产路由仍保持旧预算回退。

452项测试：新增RoutedHlslEntry lazy兼容缓存与预取消不污染测试。状态审查连续发现拒绝后继续执行覆盖分类的路径，已统一词法拒绝return、Emit拒绝throw、子include拒绝return父执行、directive loop拒绝guard，子33层嵌套预算后宿主pragma不再覆盖。生产guarded-first尚未切换，复审进行中。

453项测试通过：局部展开首个BAD paste拒绝后立即中止兄弟分支，不会被后续名称预算覆盖。类型化失败与受控兼容原因仍在最后复审，RoutedHlslEntry未wire；当前生产仍legacy-first。

主路由迁移开发中：Capture统一AnalyzeEntry guarded-first，Accepted不构建legacy；Unsupported/Incomplete按显式原因兼容，Budget/Dependency拒绝二次枚举。definition/hover只UnsupportedContext可lazy兼容，NoBinding不重试。453全套+smoke通过，实际Builtin开放/Core已重跑通过；真实验收新增CompatibilityAttempted=false断言尚待重跑。主路由最新独立审查中，accepted completion unsupported兼容尚未接通，新native证据未有。

455项测试：主路由Accepted空白补全兼容、builtin hover不枚举、快照并发IsCurrent与read-set增长后新增依赖失效均通过。Capture异常缓存eviction、快照锁、补全typed兼容审查进行中。主切换代码尚未提交，最新AOT验收未进行。

459项最终回归：确定性第一Program准备后取消=>无附件发布，重试各plan唯一；发布门排队后增加依赖并修改=>丢弃旧结果；快照读集增长/校验并发无枚举异常。Builtin开放/Core实际primary目标通过且CompatibilityAttempted=false；最小/完整Neovim smoke通过。跨层最终只读审查进行中。新native验收未进行，主迁移尚未提交。

主路由跨层只读审查结论OK with notes，无具体阻塞。剩余测试边界：lazy兼容仅预取消非构建中取消；输出gate用直接快照测试非完整provider触发；mixed用户类型宏悬停仅验证compat触发；复杂编辑/shared查询仍缺。新原生验收见 [stage4f-native.md](validation/stage4f-native.md)。

用户增量人工验收反馈：A/C正常，B修正Neovim unityIncludeDirectory配置后也正常；保留开放宏策略。记录人工功能证据，不推断headless原生输出或4F整体关闭。真实样本定义断言加强为目标范围原文等于符号，用户Builtin目录托管测试通过。

共享INCLUDE查询增量：按ContainsSourceOffset找到消费入口，定义/悬停在独立guarded视图查询并去重；任一入口Unsupported拒绝部分输出，预算抛显式查询预算异常。无入口时保留原恢复路径。461项测试通过，覆盖shared定义去重、未来Program变量不回绑、一个消费入口不支持则无局部答案。共享补全未实现。待只读审查，尚未提交。

共享前缀补全已接入独立QueryNames/CompleteMembers universal gate，按label/kind聚合detail。不支持/未映射场景不启动旧枚举，不返回其他入口的部分答案；32消费入口上限。462项测试通过，补充共享条件字段float/int detail、注释抑制。定义/悬停审查OK，补全复审中。

共享补全复审OK with notes：发现词法抑制晚于消费上限，已统一CompletionSuppressed提前执行。464项测试通过，32入口去重/33入口预算/33入口注释直接空结果、已接受语法中bare-dot光标不产生全局补全。真正缺失字段的input.;可能使整入口Unsupported并预先尝试恢复，与已接受入口unsupported query严格区分。补充修复复核中。

共享查询增量最终源审查OK。最新465项测试通过（额外directive/行注释/块注释抑制），最小Neovim smoke通过。实现范围为有界、已映射的guarded消费入口查询；未支持共享未完成语法恢复，不声明native覆盖本次新功能。

共享查询已提交50671ca。追加边界测试：不同语言家族/兄弟SubShader不相关的失败入口不污染真实消费者；消费入口Analysis.BudgetExceeded对三功能抛typed预算异常，不静默吞成NoBinding且不兼容枚举。467项测试通过；该两行状态传播修复待复审。

共享消费入口typed预算传播及家族/兄弟隔离增量只读审查OK，无问题；467项托管测试证据由主会话执行。

共享查询协议/客户端闭环：468项测试通过，新增shared源码查询依赖overlay open/change/close后目标行0→1→2→0及int/float hover和completion刷新。最小Neovim smoke新增双消费入口共享源码查询，实际header行40定义去重/hover上下文/prefix去重通过。测试增量只读复审OK。

共享协议/Neovim测试已审查OK并提交74ba330。追加直接捕获/注册层回归：依赖删除时失效且无旧定义，重建新行/int后恢复；不可变include配置身份变化时旧注册失效，新search root目标URI/行不复用旧值。470项测试通过；非完整watcher/config JSON-RPC测试，增量源审查中。

生命周期测试加强：捕获每次断言两入口，分别查询两Program引用的删除/恢复URI、行、int hover，避免共享聚合掩盖单消费者缺失；新增配置协议first→second→first根切换URI/行及int hover。471项测试通过，增量复审OK。

生命周期增量复审OK，提交58e418a。下一有界补全增量：CompleteMembers空前缀仅允许现有成员identifier起点且前token为dot；映射offset非offset-1，不合成缺失syntax。共享和普通accepted入口input.|field不兼容枚举，内字符/点前偏移unsupported。472项测试通过，源审查中。

成员起点补全源审查OK，无问题。472项测试及最小Neovim通过。

成员起点增量提交915352b，新增共享条件成员JSON-RPC回归：field起点/fi前缀均唯一field项，field kind5、float/int details保留；定义原始行4/6两个候选不择首。473项测试通过，测试源审查中。

成员起点协议回归源审查OK，无问题；473项测试、用户Builtin目录开放环境真实目标及最小Neovim smoke通过。

无消费入口shared source恢复回归：空RoutedEntries/GuardedEntries，仍保留source-only定义原始范围/悬停/补全，不标记consuming入口成功。474项测试通过；测试源审查中。

无消费共享块恢复测试源审查OK，无问题。

声明局部解析累计token预算增量：200000计入shell/contextual字段/普通region，超限返回空BudgetExceeded。针对小预算先成功部分shell后拒绝字段的测试验证无部分decl/member/regions。475项测试、Builtin开放/Core、最小Neovim通过；不是所有操作总预算，源审查中。

累计声明解析token预算只读审查OK；边界明确不涵盖结构扩展、list物化、总操作/内存/耗时。

资源预算初版提交2eb8c00；后续将shell/contextual计费提前到list物化前，long计数求和，新增exact24/short23/预取消测试，475项通过；复审中。stage-4-preprocessing概要同步当前状态，避免遗留仅封闭Builtin通过的旧结论。

预分配计费补强复审OK，无问题；仍不覆盖结构分析已分配对象或全部操作数。

预分配计费提交e8d1545。结构work预算补强：continuation等价判断逐scope和pending provenance比较加入共享Tick，保留原标量/列表身份要求；475项测试通过，源审查中，尚非完整操作预算。

结构比较计费资源回归：长2000token共同pending前缀、末尾差异、100空宏片段accepted/3声明，600片段typed BudgetExceeded/无声明；两者预处理accepted。无计时断言。476项测试、Builtin开放目标与最小Neovim通过；代码审查OK with notes，补充测试复核中。计费仍非constant-cost总CPU保证，SameProvenance内部比较/复制等另有边界。

结构continuation比较预算专项回归最终审查OK，无问题。

结构continuation比较预算提交5e26c6f。后续state Fork列表复制提前计费（1+scope/pending长度）、容器header匹配逐元素计费，仍保留单次provenance内部成本边界。单frontier无alternative比较情况下100空宏accepted/2声明，600空宏预算拒绝/空声明，477项测试及Builtin/最小Neovim通过，源审查中。

结构复制/header计费源审查通过；477项测试证据由主会话执行。

缺失成员恢复设计：保留ordinary拒绝状态，拟单独completion-only payload，不忽略诊断或修补源。第一步MissingMemberRecovery仅分类单个闭合direct receiver return/expression成员缺失，missing/semicolon/唯一ExpectedToken诊断一一对应，迭代有预算取消；未接路由。478项测试通过，分类器源审查中。

恢复分类器接入前review两项BLOCK已修：拒绝关键字receiver、逐Elements扫描计费取消后入栈，parent扫描同样计费。100001 sibling预算/预取消/if.;反例通过，479项测试；复审中。仍仅分类器、非恢复交付。

分类器两阻塞修复复审OK；额外call/index/chain/initializer反例通过，479项测试。

completion-only恢复数据/查询开发中：BuildStructural保留ordinary Unsupported空结果，whole-entry验证成功后独立payload保存原组合及site，所有诊断不删除；CompleteMissingMember literal source dot必须精确map/site匹配且无macro origin，复用覆盖证明。481项测试通过含后续失败不发布/多缺失/receiver存在性不完整拒绝；未接feature路由，源审查中。

恢复payload预算异常接入BLOCK已修，classification查询预算转analysis BudgetExceeded空数据；小预算测试不逃异常。482项通过，新增条件field双类型及expression statement/cancel；feature路由仍未接入，修复复审中。

恢复payload预算修复复审OK，feature路由开发中：capture跳过eagerlegacy，literal dot补全单独消费payload并保持shared allconsumer gate；其他普通入口feature通过显式UnsupportedAnalysis compatibility，非payload视图。484项测试通过；路由源审查中，未提交/未原生验收。

恢复路由ownership补强：避免任意dot拦截，以classified dot composition span及sourceURI/end精确预判，非该点放行普通路由。485项测试通过，two-function regression恢复点无compat/已有成员兼容不失效。修复复审中。

缺失成员补全payload/query/路由最终修复源审查OK，无剩余阻塞；485项测试主会话证据，不宣称native。

恢复核心提交2902cf3，协议回归standalone+shared双入口8独立宏组header的input.|;返回唯一field；最小Neovim新增shared缺失恢复通过。486项测试，测试源审查中。仅严格闭合直接receiver单缺失范围，不代表EOF/复杂编辑普遍支持。

恢复协议/Neovim smoke测试增量源审查OK，无问题；完整配置smoke亦由主会话运行通过。

恢复负向覆盖：R条件宏input/make()两顺序均拒绝payload；shared之一consumer坏结构时字段空且良好入口不兼容。487项测试，源审查中；协议smoke增量提交c8a6a4e。

恢复负向测试源审查OK，无问题。

恢复活动编辑协议回归：原文v1 input.;→v2 input.field;→v3 input.;，两文档类型补全均唯一field且v2定义真实头文件行40，487项通过，测试源审查中。

活动编辑gate区分：shared v1/v3接收者普通定义为空检测staleAccepted；standalone原树能合法绑定参数，不强制空且不拿结果一致冒充stale检测。487项通过，补强复审中。

协议行为门禁复审OK；为standalone补独立缓存附件回归，真实Change v1/2/3令cache新分析且Guarded/payload互斥切换。488项测试通过，缓存测试待审查。

缓存附件回归源审查OK，仅证明snapshot替换后的内部附件，不冒充协议/发布freshness证据。

恢复状态依赖刷新：同一host缺失成员v3不修改，header overlay open→field detail int，close→float，standalone/shared两路径通过，488项测试；增量待源审查。

恢复依赖overlay协议回归源审查OK，无问题。

整合checkpoint0d290a5：Release0警告/错误，488项全套、最小/完整Neovim smoke、Builtin开放目标/Core均重新通过；跨层源审查中。更新原生清单后续增量，尚未取得新原生结果。

整合审查OK with notes：P2 impossible receiver false-negative修复，仅跳过proven-unsat接收者；defined条件互补分支正反序的普通/恢复补全及定义回归通过，489项。raw外部整数FEATURE跨region相关性仍可能降级，未宣称全解决。修复复审中。

不可行receiver跳过修复复审OK，无阻塞；native新增共享/恢复验证清单已就绪，等待用户执行，不复用旧A/B/C证据。
