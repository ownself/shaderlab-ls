# ADR-0003：ShaderLab host 与 embedded HLSL

- 状态：Accepted
- 日期：2026-08-24

## 背景

`.shader` 是 ShaderLab 宿主文档，其中每个 `CGPROGRAM`/`HLSLPROGRAM` 都是独立 HLSL root program。把整份文件当作单一 HLSL 环境会混淆 pragma、entry point、keyword 和 include 上下文。

## 决策

- ShaderLab 与 HLSL 使用独立 lexer/parser；宿主 parser 只产出 embedded region descriptor，不解析 region 内容。
- 每个 Program Region 在当前文档版本内有独立稳定 ID、host span、content span、kind 和 ordinal。
- 所有嵌入语言结果通过双向 Source Map 映射，不允许 feature 自行做 offset 加减。
- include/拼接位置由 mapped source segment 表达；宏展开额外保存 token-origin chain。
- 诊断优先映射到可解释的 invocation/spelling；definition 可以沿 origin chain；rename 只编辑 binder 确认可编辑的物理 token。

## 后果

- host syntax 与 HLSL syntax 可以独立缓存和恢复错误。
- region 前方空白变化也会使 Source Map 版本失效，即使 region 内容哈希未变。
- Source Map 和 token origin 成为后续导航、诊断和重命名的强制公共基础设施。
