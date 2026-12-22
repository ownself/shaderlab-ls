# ShaderLab 前端约定（阶段 1A）

## 使用

```csharp
LexResult result = ShaderLabLexer.Lex(new TextSnapshot(sourceText, version));
```

前端仅依赖 Text，不引用 LSP、Workspace 或 Unity 安装。每次 Lex 独立创建扫描器，不共享可变状态，返回结果持有原始快照。公开 token/trivia/诊断集合为只读封装且复制输入列表。

## 源码与范围

- 范围均为文档绝对 UTF-16 偏移、左闭右开。
- `SyntaxNode.Span` 表示有效内容范围，`FullSpan` 包含所属 trivia。
- `SyntaxToken` 是当前第一个具体节点类型；复合节点在 1B 实现，不提前提供虚假解析树。
- trivia 全部附着到下一个 token 的 `LeadingTrivia`，没有 trailing trivia。EOF 接收文件剩余 trivia。
- EOF 始终且仅出现一次，Span 为 `[Length, Length)`；空文件也有 EOF。
- 原始大小写、换行、转义拼写均不归一化。顺序拼接每个 token 的 leading trivia 文本与 token 文本可精确重建原文。
- 缺失 token 使用 `SyntaxToken.Missing` 创建：IsMissing=true、空文本、零长度 Span/FullSpan，不由词法器产生。

## 词法范围

- 标识符：字母或下划线开头，后接字母/数字/下划线；2D、3D、2DArray 作为完整属性类型标识符识别。
- 命令关键字：显式表，OrdinalIgnoreCase 完整匹配，但保留原拼写。表仅覆盖当前基线命令，不包含所有状态值或 HLSL 关键字。后续解析器按上下文解释 KeywordToken，不能认为它永远不能作为名称。
- 数字：十进制整数、小数（含 `.5`、`1.`）及 e/E 指数，正负号是独立 token。缺失指数数字提供 InvalidNumber。十六进制、后缀及完整数值范围验证暂不支持；词法成功不代表数值语义合法。
- 字符串：双引号，支持转义引号、反斜杠及 n/r/t/0 的拼写，不计算 ValueText。其他转义暂报 InvalidEscape；此规则是当前支持子集，后续用真实 Unity 语料校正。
- 未结束字符串在 CR/LF 前终止，不吞掉下一行。未结束块注释消费到 EOF。注释不嵌套。
- 标点按单字符输出；复合运算符和 HLSL 语法不在本阶段范围。
- 未识别 UTF-16 单位产生 BadToken 和局部 UnexpectedCharacter 诊断，确保每轮前进；代理对出现在字符串中原样保留，在标识符等位置不承诺完整 Unicode 标识符规范。
- CRLF、LF、CR 作为 EndOfLine trivia；其他 `char.IsWhiteSpace` 字符作为 Whitespace。

## 诊断与终止

诊断包含独立于 LSP 的 DiagnosticCode、Severity、Span、Message。当前词法诊断均为 Error，代码包括 UnexpectedCharacter、UnterminatedString、UnterminatedComment、InvalidEscape、InvalidNumber。消息不拼接用户源码。

扫描无递归，每个非 EOF token 至少消费一个 UTF-16 单位。支持入口和 token/trivia 边界取消检查，长块注释也周期检查；超长单个标识符、字符串或单行注释的取消响应仍可能延迟，不声称实时中断。输入大小受调用方预算控制，阶段 1D 再补充整体资源约束。

## 验证

自动测试辅助断言每个 token/trivia 的连续覆盖、文本一致、EOF 唯一和诊断范围有界。包括合法/非法输入、大小写、精确范围、CRLF、注释与字符串中的括号、缺失 token、只读集合、逐位置截断及固定种子的随机 UTF-16 输入。

后续已实现 ShaderLab 结构解析（1B）与嵌入块边界（1C），分别见 shaderlab-parser.md 和 embedded-programs.md。EmbeddedCodeToken 允许零长度并原样保存正文；不会对其作 ShaderLab 词法诊断。HLSL 内部词法/语法与 LSP 诊断发布尚未实现。
