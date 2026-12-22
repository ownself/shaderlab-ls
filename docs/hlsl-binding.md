# 单入口 HLSL 基础绑定（3C）

入口：`HlslBinder.Bind(HlslParseResult, CancellationToken)`，位于 Semantics 项目。输入仅包含一个独立文档或一个内嵌正文；不读取磁盘，不遍历 include，不执行宏。

## 输出契约

- HlslSemanticResult：原始 Parse、RootScope、Symbols、Bindings 与 ExpressionTypes。
- HlslSymbol：当前结果内唯一整数 Id、名称、Kind、宿主绝对声明范围、BranchPath、Type、所属 Scope，结构符号含 Members。
- HlslScope：父子关系、范围、声明集合；函数参数、函数块、嵌套块、for 初始化器建立独立作用域。
- HlslBinding：引用 token 范围、候选列表及原因。空列表明确表示未解析，多个结果保留候选，不擅自选择重载。
- HlslType：Unknown/Void/Scalar/Vector/Matrix/Structure/Resource/Array；数组保存元素类型及不可变 ArrayDimension 元数据（详见下文；不代表支持数组匹配），结构类型保存声明处解析到的结构候选，避免后续同名类型遮蔽改变已有变量身份。

所有范围沿用 parse 的宿主绝对 UTF-16。Id 不是跨快照、跨 Program 或持久 workspace 标识。集合只读；内部构建完成后使用，不支持外部修改或动态更新。

## 绑定规则

1. 按结构收集声明，再绑定表达式；函数/结构支持当前入口内前向候选，变量/参数按声明位置可见。
2. 从最内层向外层找大小写精确匹配；确定性内层声明遮蔽外层，不跨函数查局部变量。
3. 同一条件组的不同 alternative 互斥，不能在 sibling 分支内互见；不同条件组不因 ID 不同就错误排斥。
4. 条件外引用保留可能分支声明；不确定的内层遮蔽同时保留外层候选。这里只做分支身份兼容，不进行条件真值/可满足性求解。
5. 唯一可用类型传播至名称、调用返回、括号、一元、赋值、数组下标和已知 struct 字段。多个重载不选唯一返回类型；未知 owner 不按全文件字段名查找。
6. cbuffer 成员进入当前入口作用域；结构字段只能通过其结构类型访问。不同 Program 与 Include 分别绑定，不自动拼接可见性。

## 限制

不是完整 HLSL 类型系统：不做数值隐式转换、二元表达式类型统一、参数重载决议、资源方法/资源元素类型推导、向量 swizzle、typedef/用户 cast 或内置函数库。类型拼写是有限基线，不代表验证该类型在 Unity 版本中一定有效。

绑定表达式中的值引用/成员引用，以及类型节点中的用户类型名（含返回类型、参数和资源泛型参数）；语义标注和属性参数尚不建立引用条目。资源类型使用明确内置名称集合，不按 Texture 前缀或 Buffer 后缀猜测，避免误判用户结构类型。缺失或宏包装声明仍受 3B 结构恢复质量影响，不报告语义错误。分支完整组合与宏展开由阶段四处理。

DocumentAnalysis 新增独立 HlslSemantics；每个 EmbeddedHlslAnalysis 新增独立 Semantics。已有缓存/版本生命周期沿用，不添加 definition capability，不将未解析引用发布为诊断。用户可见 HLSL 导航/悬停/补全在 3D 接入。

## 验证

测试覆盖局部遮蔽、声明顺序、函数参数隔离、struct 嵌套字段/数组、未知 owner、重载和条件候选、独立条件组、条件遮蔽、for 生命周期、cbuffer、基础类型分类、类型身份、Program/Include 隔离、截断、长表达式与取消。

3C 补强回归覆盖返回/参数/资源参数类型引用、条件类型候选、未知类型以及 TextureCustom/MyBuffer 用户类型；当前 Release 构建 0 警告/错误，295 项测试通过。

平直长表达式采用迭代收集/后序绑定，避免语法树链长导致绑定器栈溢出。语句/作用域递归遵循现有 parser 的深度预算。当前未做全局缓存或大规模性能优化，作用域匹配仍为局部线性扫描。


## Bounded 5C array metadata (implementation pending validation)

Array extents are no longer wholly discarded: each wrapper retains an immutable `HlslArrayDimension` with source-suffix ordinal, the actual owned bracket annotation, extent classification and a positive nullable constant extent. Construction stays internal. Non-array types have null dimensions; structure-array element replacement preserves the same dimension objects. Existing names and wrapper/indexing order remain unchanged: `[2][3]` has outer ordinal 1 / extent 3 and inner ordinal 0 / extent 2; ascending ordinal reconstructs source order.

Recovery (missing/bad tokens or unbalanced groups) takes precedence over every prefix. Empty/trivia-only brackets are Unsized. Exactly one ASCII-decimal Number token in 1..Int32.MaxValue is KnownConstant, with leading-zero spelling preserved in Syntax. Zero/overflow and hex/suffix/fraction/exponent numbers are Unsupported; identifier/expression-shaped contents are NonConstant (not folded here, not proven nonconstant HLSL). Other unsupported syntax is Unsupported. Classification alone certifies neither generic element syntax nor declaration validity.

Syntax identity belongs to the owning parse; spans are absolute UTF-16 in `Parse.Lex.Source.Document`, including embedded input. Composed documents retain composed coordinates, not original URI/ranges; consumers must separately certify complete source mappings. There are no redundant spelling/span fields or new origin claims.

All array signatures remain incomplete. Array applicability, matching, decay, equality, overload ranking, resource generic arguments and new diagnostics remain unsupported; no parser expansion or editor behavior changes are included. This metadata increment is pending parent focused/full Release execution and independent review; historical 3C acceptance above is unchanged and does not validate this increment.

## Bounded 5C resource metadata (implementation pending validation)

Only source-owned `Texture2D`, `Texture2DArray`, `TextureCube` and `SamplerState` occurrences receive immutable `HlslType.ResourceSyntax`. Other recognized resource names retain null metadata. Null means no source evidence supplied (also valid for source-free classification); Omitted explicitly records a scoped source occurrence without a generic clause. The actual Type node includes modifiers, the actual name token is retained, and GenericTokens is a read-only copy of the full retained clause in source order, including punctuation. A nested `>>` remains one original token; no nodes, spans, or closing tokens are synthesized by this metadata layer. Comma declarators legitimately share their actual Type node, while array suffix ownership remains declaration-specific.

Classification checks the entire retained clause. Missing/bad tokens or malformed/unbalanced delimiters are Recovered before considering numeric prefixes. Balanced aliases, nested generics, multiple/empty arguments, and all SamplerState arguments are Unsupported. Exactly one plain token spelling `float`, `float1`–`float4`, `int`, or `int1`–`int4` on a scoped texture is CertifiedNumeric. NumericArgument retains its original token (including the distinction between `float` and `float1`), ordinal 0, numeric base and component count. This is finite spelling evidence only: it certifies neither HLSL resource argument validity nor semantic type matching. Omitted arguments never imply float4 or any other default. Parser recovery is unchanged; declarations or type nodes absent from a parse cannot acquire metadata.

Resource ElementType remains null, including CertifiedNumeric resources. Generic and array signatures remain incomplete; ordinary non-generic signature completeness, type display names, bindings, overload matching, return propagation, resource indexing and member behavior are unchanged. No alias resolution inside metadata, resource methods, implicit defaults, applicability rules or diagnostics are added. Evidence coordinates are absolute UTF-16 in the originating parse document, including embedded input, not certified original-file coordinates after document composition.

`HlslResourceMetadataTests` adds finite spelling/family tables, whole-clause recovery, token/node identity, declaration/signature ownership, array wrapping, independent analyses, embedded non-BMP offsets, cancellation and unchanged resource inference coverage. Semantics has no existing internal test-access seam, so constructor rejection is not tested through reflection or a new access grant. Focused/full Release execution and independent review remain pending with the parent; no native compiler or performance-validation claim is made.
