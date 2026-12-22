# HLSL 词法基础（3A）

实现位于 `src/ShaderLab.Syntax/Hlsl/`，与 ShaderLab lexer 独立。当前不接入 LSP、语法树或语义绑定。

## 模型与范围

- HlslToken 复用 SyntaxNode 范围基类，不复用 ShaderLab token kind。
- token 分为标识符、基础关键字、数字、字符串、字符、操作符、标点、原始预处理指令、Bad 和唯一 EOF。float4、Texture2D 等类型名暂保留为标识符，后续语法/类型层识别，不枚举全部类型拼写。
- trivia 全挂到下一 token；结尾 trivia 挂 EOF。token/trivia 原文连接必须等于输入内容。
- HlslSource 保存原始 TextSnapshot 和 ContentSpan；所有输出 span 为宿主文档绝对 UTF-16 范围。FromEmbedded 只切定正文范围，不复制/修改宿主文本；ToDocumentOffset/ToRelativeOffset 执行显式边界检查。
- 词法结果与集合只读，不做宏执行，不访问磁盘。

## 预处理保留

逻辑行前只有空白/注释时的 # 启动 Directive token，保留原始行（包括反斜杠续行，不含最终换行）。HlslDirective 暴露指令名、参数原始范围和可空 BranchId。未知指令照样保留，不报“不支持指令”错误。

#if/#ifdef/#ifndef 建立新分支，#elif/#else 建立同级不同身份；正文 token 的 BranchPath 从外到内记录分支 ID。ID 仅在当前结果中唯一，不代表真值或跨快照稳定符号身份。指令 token 的路径代表执行指令前的词法上下文，BranchId 表示该指令引入的新分支。#endif 后恢复父路径。

不配对/重复 else/else 后 elif 报局部诊断；缺失 endif 在 EOF 报一条诊断。超过 64 层条件嵌套直接拒绝输入，不丢弃祖先后伪造条件路径。

## 恢复和预算

- 未闭合块注释保留到内容 EOF；引号遇未转义换行恢复，后续声明仍可继续扫描。
- Bad token 至少消费一个 UTF-16 单位，不阻塞进度；数字先保留形状，不在词法阶段检查完整数值合法性。
- 最大正文 4 Mi UTF-16 单位；超限和超过条件深度预算抛 ArgumentException。取消在扫描循环中检查，包括长 token/comment。
- 对源码各截断位置、固定随机文本、长注释、深条件、空输入、CRLF/非 BMP 及内嵌范围有测试。

## 明确限制

这是 raw-source 前端，不是完整 C/HLSL 预处理翻译阶段：不进行任意标识符内部反斜杠拼接；指令参数保留为不透明原文，不对其中的注释/字符串做完整词法解释。下一阶段在处理跨行指令注释与续行语义时需完善该层，不能用当前 BranchPath 当成完整条件语义求解结果。

未实现数值字面量完整验证、宏替换/拼接、include 加载、条件求值、完整关键字表、HLSL 声明/表达式或 LSP 诊断。词法层局部诊断尚不对编辑器发布。阶段四之前不得将未知宏/类型自动当成语义错误。
