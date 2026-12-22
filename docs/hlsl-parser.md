# HLSL 容错语法（3B）

## 模型

`HlslParser.Parse(HlslSource/TextSnapshot, CancellationToken)` 返回 HlslParseResult：Lex、Root 和聚合词法/语法诊断。HlslNode.Elements 按源码顺序混合 HlslNode/HlslToken，真实词法 token（包括 EOF）必须恰好出现一次。缺失标点以 IsMissing=true 的零长 token 表示，Text 保存预期拼写，不参与源码重建。

节点使用全部子元素范围包络，范围为宿主绝对 UTF-16。类型、参数、属性、标注等保留为结构节点，但不做类型解析。Parser 不访问磁盘、不执行宏、不选择条件分支；Directive 节点保留 3A 的分支身份。

## 当前支持矩阵

| 范围 | 支持 | 限制 |
|---|---|---|
| 声明 | 全局/局部变量、多 declarator、函数原型/定义、参数默认值、struct、cbuffer/tbuffer | 不验证重复声明、合法上下文或类型兼容 |
| 类型 | 标量/向量/矩阵拼写、用户类型、常见资源泛型、修饰符 | 类型名保留原文，不是完整 HLSL 类型系统；typedef 等高级声明尚未建模 |
| 后缀 | 数组、语义、register/packoffset 标注、属性 | 数组大小、属性参数保留 token，不绑定表达式 |
| 表达式 | 调用、成员、下标、前后缀、一元/二元、赋值、条件、括号、初始化列表、基础内置类型 cast | 用户定义类型 cast 与括号表达式歧义待语义阶段处理；泛型函数调用未完整覆盖 |
| 语句 | 块、声明、return、if/else、for/while/do、switch/case/default、break/continue/discard、空语句、语句属性 | 不检查控制流合法性；完整 HLSL 扩展语句尚未覆盖 |
| 宏与条件 | 指令节点、原始 token 及 Unknown 局部保留 | 不保证宏参数生成声明的结构，也不按分支构建虚拟变体 |

声明与表达式有意采用有限语法判别：连续两个 word 可作为 type/name；有配对泛型参数且后面为 name 时作为资源声明。宏包装函数签名、缺失整个函数右花括号、跨条件分支的花括号等仍可能降低局部结构质量。Unknown 不代表确定的编译错误。

## 恢复、进度与预算

- 缺少分号/右括号时插入零长 token，尽量留给下一条声明或所属块恢复；调用恢复止于分号/右花括号/指令。
- 未完成 input. 保留 MemberExpression 并补缺失 member，return 等后续语句仍可保留。
- 未知片段按当前 token 或平衡分组迭代保留，不试图展开宏。
- 递归预算 64，共用于语句和表达式；达到上限转 Unknown，不继续递归。未知分组、属性和类型泛型扫描为迭代实现。
- 沿用 3A 大小和条件深度预算，扫描过程检查取消。flat 操作链可能产生深树，消费者应使用迭代遍历，不能依赖树深等于 parser 递归深度。

## 分析入口

DocumentAnalysis 保留已有 ShaderLab Parse，并新增：

- Hlsl：独立 languageId=hlsl 文档的 HlslParseResult。
- EmbeddedHlsl：每个 EmbeddedProgramNode 对应一个独立结果，包含 Program/Include 原种类和正文范围。

不合并不同 Program，不把 Include 的声明注入 Program。输入超限时保留 ShaderLab 分析并设置 Limitation；取消继续传播。分析结果由原快照身份缓存管理。

**HLSL 诊断尚未接到 publishDiagnostics**，独立 HLSL 的大纲/悬停/补全仍为空，不增加 definition capability。这样避免当前未知宏语法产生编辑器级联误报。功能接入属于 3C/3D。

## 验证

新增 11 项测试：声明/资源/标注、控制流、运算符优先级/赋值结合性、内置 cast 与属性、缺失 token 恢复、宏/指令保留、独立/嵌入分析隔离、全截断/固定随机编辑、5000 层括号与花括号、取消。

每个结果检查真实 token 唯一性、源码还原、父子范围包含。Release 构建 0 警告/错误，283 项测试通过，Neovim 既有 smoke 通过。真实 Unity HLSL/cginc corpus 与精细支持矩阵在 3D 扩充；这里不声称完整 Unity HLSL 兼容。
