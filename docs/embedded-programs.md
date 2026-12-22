# 嵌入 HLSL/CG 块（阶段 1C）

## 模型与接口

ShaderLabLexer 在识别 HLSLPROGRAM、HLSLINCLUDE、CGPROGRAM、CGINCLUDE 后切换到原始正文扫描，产生一个 EmbeddedCodeToken。正文不运行 ShaderLab 的数字、字符串转义或字符合法性检查，因此内嵌 HLSL 不会产生 ShaderLab 词法误报。

解析器将起始 token、正文 token、结束 token 组合为 EmbeddedProgramNode。Kind 分别为 HlslProgram/HlslInclude/CgProgram/CgInclude，保留 Include 与 Program 的区别，但不实现可见性合并。

- ContentSpan：正文的文档绝对 UTF-16 范围，不含起始/结束标记，含其间全部换行、空白与注释。
- BodyToken.Text：原样正文，包括不完整或未知 HLSL。
- EndToken：实际结束标记；缺失时为 EOF 位置的零长度缺失 token。
- IsTerminated：是否有实际结束标记；HasMatchingEnd：实际标记是否匹配所属家族。
- Span/FullSpan 沿用节点范围约定，树中真实 token 仍恰好出现一次。

空正文也会产生 EmbeddedCodeToken，其长度可以为零。这是除 EOF 和缺失 token 外另一个允许零长度的 token；扫描进度由之前已消费的起始标记保证。

## 标记识别规则

- 起始标记仅在 ShaderLab 词法器识别出的完整关键字 token 上生效；外层字符串/注释中的相同文本不切换模式。
- 结束标记不区分大小写，必须是完整字母/数字/下划线词，不采用子串匹配。
- 原始正文扫描跳过双引号字符串、单引号字面量、单行注释和块注释中的标记，处理反斜杠转义与单行注释续行。
- 允许结束标记与其他内容在同一行，不要求标记独占一行；该宽容规则不等同于保证 Unity 编译接受该排版。
- 不计算宏或条件编译。注释/引号外出现的完整 ENDHLSL/ENDCG 即按宿主边界处理，不枚举预处理变体。
- 尚未模拟全部 C/HLSL 预处理词法阶段，例如任意 token 内的反斜杠续行拼接；遇到这类语料需新增明确测试后扩展。

## 异常策略

- 错误家族标记（例如 HLSLPROGRAM 后遇到 ENDCG）：以实际标记结束块，保留 token，报告 MismatchedProgramEnd，使后续 ShaderLab 可继续解析。
- 完全缺失标记：正文保留到 EOF，报告 UnterminatedProgram，不把 HLSL 花括号或类似 Pass 的文字猜测成 ShaderLab 恢复点；外层可能同时产生缺失括号诊断。
- 未结束的块注释/字符串可能隐藏剩余结束标记。块注释保持到 EOF；未结束字符串到未转义换行恢复扫描。HLSL 内部字符串/注释的合法性诊断留给未来 HLSL 前端。
- HLSL 内部嵌套的起始标记目前只是正文，不作为第二个块打开；宿主块不嵌套。
- 起始标记所在 ShaderLab 上下文的完整合法性验证仍待后续，不因能识别块就声称该位置可被 Unity 接受。

## 测试与后续

覆盖四种块、空/注释正文、大小写、标记词边界、引号/注释中的伪标记、注释续行、错误家族、缺失标记、未结束引号/注释、多块、绝对范围和逐位置截断。保持词法源码重建与树中 token 唯一性断言。

下一步为 1D 的真实语料与稳健性验收。本阶段不解析 HLSL 内部语法，不新增 LSP 功能，不保证已通过完整 Unity/URP 兼容性验收。
