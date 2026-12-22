# References 与工作区索引改造计划

状态：M0/M1部分实施，尚未通过里程碑验收；证据与未完成项见[检查点](../validation/reference-modernization-m0-m1.md)。任务ID作为后续提交、报告和验收的追踪键。

依据：[Rider源码调查](../validation/rider-shaderlab-investigation.md)、大型工作区索引性能基准试验、用户实测约64秒后billboard函数References仍为空。可借鉴的是分层、Program身份、增量失效和轻量元数据，不是未公开平台算法。

独立审查修复检查点：[局部构建中提交、发现终止状态及客户端回归](../validation/reference-modernization-review-fixes.md)。已重跑全产品测试、Release及Native AOT窄烟测；不代表RI任务或里程碑验收，原架构/测量门禁仍保留。

## 目标与边界

1. 当前函数内References无需等待工作区索引；已支持的同Program函数引用应能按请求获得。
2. 后台启动只做有界轻量发现，不默认绑定整个工程；跨文件查询只分析必要候选上下文。
3. 依赖/文档/配置变化后不提交过期结果；内存有界、交互优先。
4. 结果区分确定引用、候选发现与覆盖缺口。名字匹配和potential Definition不得冒充绑定，也不得供Rename使用。
5. 保留现有Definition/Hover/Completion行为；不扩大Rename、安全诊断或一般重载推断。
6. 商业工程只读；变更序列使用合成隔离项目。公开报告仅位置、哈希、计数和必要摘要。个人Neovim配置后续变更另行征得同意。

## 目标结构

```text
当前文档/Program严格局部查询 ──────────────────> 确定引用
工作区清单 + Program摘要 + include正反图 + 名字候选摘要
                         ↓ 筛选候选，不认证语义
                请求优先的按需语义上下文
                         ↓
          不可变有界缓存 + generation失效 + 结果覆盖状态
```

轻量层不建立完整HLSL AST；既有打开文档解析可复用。共享HLSLINCLUDE等区域可以服务多个Program，不能强制归属单一Pass。首轮可先使用按文档版本的区域ID并整体失效，不要求编辑后身份永久稳定。

## 里程碑与推进门禁

| 里程碑 | 任务 | 用户可感知成果 | 推进条件 |
|---|---|---|---|
| M0 证据基线 | RI-01～02 | 明确空结果与延迟原因 | 可复现目标、分阶段计时和确定性测试 |
| M1 局部可用 | RI-03～04 | 不开索引也可查明确局部引用 | 精确集合及隔离反例通过 |
| M2 轻量发现 | RI-05～07 | 启动不再预建全工程语义 | 图/摘要增量正确，不误报完整覆盖 |
| M3 按需跨文件 | RI-08～09 | 候选相关文件按需分析、热查询复用 | 结果与关闭/编辑/配置失效回归通过 |
| M4 调度与体验 | RI-10～12 | 构建不明显阻塞交互、状态可解释 | 延迟/内存及真实Neovim验收 |
| M5 可选持久化 | RI-13 | 后续启动复用轻量摘要 | 仅在M2～4测量证明有收益后实施 |

M0后复核方案；各里程碑独立提交与验收。不因单个场景通过将后续任务勾选。现有performanceTest索引作为对照保留，不作为新架构默认路径；新路径先显式开关，验收后再讨论默认值。

## 可追踪任务

### RI-01 基线及拒绝原因观测 — P0
- [ ] 固定billboard函数定义/调用、局部变量、共享头全局等商业只读锚点；记录源/配置/exe哈希。
- [x] 配套公开合成锚点：局部遮蔽、同名不同Pass、重载、条件分支、宏、缺失include。（CurrentDocumentReferencesTests，公开合成测试通过；不代表商业验收。）
- [ ] 记录清单、预处理、结构、绑定、postings、freshness校验、结果投影耗时及拒绝原因计数；默认不记录源码正文。
- [ ] 为References空结果附可查询状态：Disabled/Building/Unresolved/Partial/Complete及原因，区分真正无引用与未覆盖。
- 验收：能解释至少一个billboard空结果；几秒延迟有阶段占比而非推测；观测开关关闭不改变结果。
- 入口：WorkspaceIndexing.cs、WorkspaceReferenceIndex.cs、RoutedReferencePostings.cs。

### RI-02 正确性与性能基准工具 — P0；依赖RI-01
- [ ] 建独立索引/References suite，精确比较URI、range和无序去重集合，不以非空通过。
- [ ] 分离冷进程、冷语义、热查询、编辑后及依赖变化后；记录首结果与覆盖完成时间。
- [ ] 记录wall time、峰值/结束工作集、缓存量、超时、取消，以及交互探针延迟。
- [ ] 固定硬件/构建/范围；每类预热后至少30个样本报告P50/P95/max；P99仅样本足够时报告。
- 验收：可重复运行，隔离进程清理，商业原文不进入可提交产物；64秒/577MiB仅历史单次参照，重新测同条件基线。

### RI-03 严格函数内参数/局部References — P0；依赖RI-01～02
- [ ] 在当前确定owner内复用严格绑定，支持声明或使用处查询；与workspaceIndex开关解耦。
- [ ] 支持includeDeclaration，正确处理遮蔽、先后声明、嵌套作用域及UTF-16。
- [x] 证据不足显式拒绝/Partial，不调用Written* potential来源反向找引用。（CurrentDocumentReferences及条件/宏/缺失include/共享owner反例。）
- [ ] 编辑、关闭重开、配置/依赖变化和响应提交前取消回归。
- 验收：索引关闭时精确返回局部黄金集合；同名外部/其他Pass不混入；不改变Rename；取消和陈旧结果门禁通过。

### RI-04 同Program函数References — P1；依赖RI-03
- [ ] 当前Program及实际可见共享区域内识别确定函数目标和调用；复用现有严格语义来源。
- [ ] 对重载/条件/宏引入的不确定性保留候选与缺口，不靠名字或arity单独认证。
- [x] 只认证当前上下文结果；可能有外部消费者时不能称工作区Complete。（局部路径函数固定Partial；跨Pass及共享owner反例通过。）
- 验收：公开普通函数及商业适用锚点精确集合；跨Pass、同名重载和共享区反例通过。若billboard受现有binder限制，记录独立阻碍，不扩大本任务成通用编译器。

### RI-05 文件/Program轻量摘要 — P1；依赖RI-02
- [ ] 有界后台发现配置根内Shader/HLSL族文件，复用路径规范化、排除、package解析及重解析点策略。
- [ ] 扫描Shader区域、include指令、必要配置指纹；正确跳过注释与续行，不使用裸正则替代指令扫描。
- [ ] 未打开文件不生成完整HLSL AST，不进行全域绑定；文件读取、条目、内存、时间预算可观测。
- [ ] 文件/Program版本及共享区域关系作为缓存身份；同物理头不同消费者不共享可变语义。
- 验收：与合成/商业现有结构清单对照；记录跳过原因；计数证明启动阶段没有全工程语义构建。

### RI-06 include正反图及增量事件 — P1；依赖RI-05
- [ ] 保存literal include书写位置、解析目标、缺失路径以及潜在条件边；宏include记录Unknown。
- [ ] 支持相对/项目/package/Unity路径，配置身份隔离；隐式依赖单独表示。
- [ ] 创建、删除、改名、overlay优先、关闭恢复及配置变化更新图；反向闭包支持循环与预算。
- 验收：直接/间接/循环/缺失恢复、跨Program共享反例精确通过；未知边阻止错误Complete；发现新消费者有对应generation更新。

### RI-07 名字候选摘要 — P1；依赖RI-05
- [ ] 记录轻量标识符→文件/区域候选，排除注释/普通字符串；宏、token paste及生成标识符保留Unknown。
- [ ] 与include图组合裁剪分析域；没有名字命中仅在扫描充分的范围内作为排除证据。
- [ ] 维护有界摘要和更新计数，不把摘要作为引用结果。
- 验收：相同名字不同符号不会直接返回；宏无法确定时不漏候选后宣称完整；对照未裁剪方案验证必要候选不丢失。

### RI-08 按需跨文件References — P1；依赖RI-04、06、07
- [ ] 从确定声明沿反向依赖发现消费者，只分析与目标相关的真实Program上下文。
- [ ] 复用现有预处理/绑定，按原始声明身份投影、去重引用；未知配置或缺依赖明确Partial。
- [ ] 设置单请求工作预算；可取消，失败保留原因而非伪装“无引用”。
- [ ] 与旧索引黄金集合比较；不将旧索引当复杂商业场景唯一oracle。
- 验收：跨include精确引用集、独立头多消费者、重载及宏反例通过；无关Program分析数可观测减少；缺口不转移给Rename。

### RI-09 有界语义缓存与失效 — P1；依赖RI-06、08
- [ ] 缓存不可变上下文；key含owner/源版本、Program、profile、include配置、依赖指纹。
- [ ] 依赖正反图驱动generation失效；全域清单重新验证改为对应发现generation，而非简单删除freshness检查。
- [ ] watcher事件丢失/恢复、未保存overlay、配置与包映射变化有保守恢复；无关编辑不清空全部缓存。
- [ ] LRU或等价有界淘汰，统计命中/构建/淘汰；不保留过期AST无限增长。
- 验收：94类既有response guard门禁不退化；加入新路径屏障测试；依赖变化后与新进程一致；缓存上限可验证。

### RI-10 调度、取消与请求优先级 — P1；依赖RI-05；与RI-08～09协调

M4部分检查点：已实现请求间协作预算、候选轮转、generation提交门禁与阶段状态；仍存在不可抢占单上下文及全清单IO阻碍，未验收。RI-10～13测量、测试、架构后续入口见[公开合成M4/M5报告](../validation/reference-modernization-m4-m5.md)。RI-13因收益/安全失效前提未满足而明确延期；不是已完成持久化。
- [ ] 先测最长不可中断步骤，再选细粒度分片或隔离worker；不未经测量假定线程池即可解决。
- [ ] 后台发现让位交互；语义计算使用不可变快照，结果回提交时复核generation。
- [ ] 单飞合并相同计算，限制并发/队列，取消、重启、shutdown不泄漏进程或任务。
- 验收：受控屏障证明不阻塞协议处理/不提交过期结果；并发压力与长文件交互延迟过门禁。

### RI-11 状态与Neovim体验 — P1；依赖RI-01、08、10
- [ ] 区分discovery ready、query analysis、Partial、Complete、cancelled，不把finished显示为“引用完整”。
- [ ] 开始/结束/耗时提示有generation、节流和重建合并，避免每次编辑刷屏；保留可关闭选项。
- [ ] References空集合时提供可诊断状态，不混淆“No references”与“不支持”。不自行改变原生LSP结果类型。
- [ ] 真实Neovim测首次打开、索引期间请求、编辑后查询、关闭退出；个人配置修改另行授权。
- 验收：无需等待全域语义即可用RI-03；消息准确，不依赖测试脚本代替客户端验收。

### RI-12 集成性能/正确性与默认策略 — P0发布门禁；依赖RI-03～11
- [ ] 复跑阶段1结构、阶段2导航、阶段3功能与阶段4编辑矩阵及全产品测试；补齐此前全前序重跑待办。
- [ ] 同硬件与旧实验索引比较冷启动、交互延迟、热/冷References、峰值内存和编辑后增量成本。
- [ ] 长循环打开/查询/变更/关闭，无单调缓存增长；全部临时进程/文件清理。
- [ ] 用户实际体验后决定新索引是否默认开启、预算和旧实验模式去留；不自动更改个人配置。
- 验收：精确集合无退化且有可复现实测收益，发布构建验收而非只Debug单测。

### RI-13 可选持久化轻量摘要 — P2，条件任务；依赖RI-12
- [ ] 仅在冷扫描测量显示值得时设计；不先持久化AST/完整语义对象。
- [ ] schema/构建/配置身份、文件指纹、原子写入、损坏恢复、磁盘配额与清理策略。
- [ ] 商业工程派生摘要默认只在本地受控缓存保存，禁止随仓库提交；明确清理入口。
- 验收：温启动摘要复用收益显著、过期/损坏不会返回错误结果；若无收益，记录延期而非勉强实施。

## 本轮路线 A 优先级（用户授权更新）

Program 身份、共享可见性、依赖失效、稳定有界聚合与精确集合优先；允许偶发数秒同步分析。100ms 交互目标及可抢占分片不是本轮验收门禁，保留为后续测量目标。取消、有界工作、输出 freshness 屏障与不得误报 Complete 仍是硬约束。本轮实现证据见 `docs/validation/reference-modernization-program-incremental.md`；尚未以部分回归替代 RI 任务整体验收。

## 初始性能目标（实验目标，不是已达承诺）

在当前204文件范围、相同机器和Release AOT下，M0后确认或调整：

- 热局部References端到端P95 ≤100ms；不得等待工作区建索引。
- 后台发现期间普通Hover/Definition P95增量 ≤50ms，避免单次停顿>200ms；与禁用后台基线成对比较。
- 轻量发现目标≤5秒，结束工作集明显低于旧约577MiB；整体峰值暂定≤256MiB，M0记录平台基线后再锁定。
- 首次跨文件References暂定P95≤1秒、热查询≤200ms；超预算要可取消且状态可解释，不能为了指标返回错误Complete。
- 正确性优先于性能；超目标先定位，不以加大预算或减少验证掩盖。

## 暂不纳入

- 完整复制Rider/闭源Cpp平台；通用HLSL重载排名或完整编译器。
- 所有宏变体穷举、把potential来源变成安全Rename。
- 初始阶段持久化商业源码或AST、无界全盘扫描、默认无限缓存。
- 自动切换用户编辑器配置；第三方源码复制需单独审查许可。

## 跟踪规则

每个RI任务的提交/报告引用ID，附证据路径、失败反例、性能样本量、残留限制。完成实施不等于验收：只在任务验收满足后勾选相应子项。发现未知宏/语义阻碍新增任务，不隐含扩展本计划范围。M0/M1部分实施见检查点；未勾选项仍待证据或完整实施。既有实验实现与历史测试仅作输入，不计作本计划完成。


## Route A audit-fix evidence (RI-03/04/08/09 partial)

See [final corrective checkpoint](../validation/reference-modernization-program-audit-fixes.md): opened multi-Pass protocol isolation, authenticated conditional-header aggregate selection, and LRU-independent dependency retention have exact regressions. Thirty controlled unrelated-edit cycles prove zero new builds; thirty repeated thirteen-site queries prove stable aggregation. Full suite 2630 and focused Release 37 pass; new-directory native AOT smoke passes. This is not latency acceptance or task-wide completion; all remaining unchecked gates and independent review remain required.
