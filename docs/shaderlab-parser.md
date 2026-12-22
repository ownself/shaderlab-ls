# ShaderLab 结构解析（阶段 1B）

入口：`ShaderLabParser.Parse(TextSnapshot, CancellationToken)`，返回原始词法结果、文档根节点及合并后的诊断。未接入 LSP，不新增 capability。

## 结构

`ShaderLabNode` 继承 `SyntaxNode`，包含 Kind 与只读 Elements。Elements 以源码顺序混排子节点和 token，包含括号、缺失 token 和未知内容；所有真实词法 token 在树中恰好出现一次。节点范围取全部子元素范围的包络，避免缺失 token 与后续 leading trivia 交叠时遗漏子范围；FullSpan 包含 trivia。缺失 token 为零长度。

目前节点种类：Document、Shader、Properties、SubShader、Pass、Tags、Stencil、GrabPass、Property、Attribute、PropertyType、PropertyDefault、Command、Tag、PropertyReference、Unknown。

属性节点保留修饰标记、名称、显示名称、类型（包括 Range 的括号参数）、默认值及纹理选项块。类型与默认值中的括号内容当前采用保留 token 的分组，不验证数值数量、属性类型合法性或默认值与类型匹配。

支持常用命令：Name、LOD、UsePass、Fallback、CustomEditor、Cull、ZWrite、ZTest、ColorMask、AlphaToMask、Blend、BlendOp、Offset，以及 Stencil 内的 Ref/ReadMask/WriteMask/Comp/Pass/Fail/ZFail 及前后面变体。命令参数保留原 token，`[_Property]` 单独表示为 PropertyReference。

命令以换行、结构边界或已知下一命令结束，可在同一行连续书写简单命令。检查基本缺失参数，不做完整参数语法、渲染目标序号或枚举合法性验证；多行命令续写暂不支持。ShaderLab 结构识别不等于完整语言合法性验证。

## 恢复与限制

- 缺失括号、名称等产生 ExpectedToken 并插入缺失 token，不吞掉当前位置 token。
- 对 Shader、SubShader、Pass 等明确的祖先/同级边界提前结束当前残缺块，例如缺少 Pass 结束括号时保留下一个 Pass。
- 同一个右花括号在严重缺损情况下可能无法唯一判断归属，采用保守结构恢复，不承诺重建作者意图。
- 属性分组允许多行；下一行出现新的“名称 + 左括号”时可恢复缺失分隔符。
- 暂不支持或无法归属的内容保留为 Unknown，提供 UnsupportedSyntax Warning，不伪装成成功解析；明确的错误块上下文产生 UnexpectedSyntax Error。
- 最大递归结构深度为 64，超过后局部保留并报告 NestingLimit；分组扫描用迭代方式。循环有前进保护和取消检查。
- 当前命令上下文检查仍是基础结构级，不是完整 ShaderLab 规则验证。
- 嵌入 HLSL/CG 边界已在 1C 实现，规则见 [embedded-programs.md](embedded-programs.md)。正文原样保留，不对内部 HLSL 作语法判断；真实语料覆盖仍待 1D。

## 验收覆盖

结构/命令、属性/标记/默认值、属性引用、缺损结构、缺少 Pass 结束括号、未知语法、多行属性、截断、随机输入和深嵌套测试。每份解析结果均检查真实 token 无丢失/重复、范围有界。1D 的实际语料报告与支持矩阵见 [validation/README.md](validation/README.md)，不将结构解析结果等同于完整 Built-in/URP 语义兼容性。
