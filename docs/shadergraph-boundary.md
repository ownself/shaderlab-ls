# Shader Graph（`.shadergraph` / `.shadersubgraph`）支持边界说明

## 结论

`shaderlab-ls` **暂不计划**将 `.shadergraph` / `.shadersubgraph` 作为一等源码语言来提供编辑期 LSP 支持，核心精力继续聚焦在手写的 `.shader`、`.hlsl`、`.hlsli`、`.cginc`、`.cg`、`.compute` 文件上。

## 原因

1. **非面向手写的序列化格式**：`.shadergraph` / `.shadersubgraph` 本质上是多段拼接的 JSON 资产文件，用于存储 Unity Shader Graph 图形化编辑器的节点、GUID、连线和画布坐标，开发者日常在 Unity 图形界面中编辑，几乎不会在文本编辑器中直接修改。
2. **代码生成强耦合 Unity 包实现**：最终参与编译的 ShaderLab/HLSL 代码由 Unity 在导入阶段通过具体版本的 `com.unity.shadergraph` / URP / HDRP C# 节点生成器动态拼装。在语言服务器中复刻并长期跟进各版本代码生成器的维护成本极高，收益很低。

## 后续可能的联动方向（按需评估）

虽然不直接编辑 `.shadergraph` 本身，但在重度使用 Shader Graph 的 Unity 项目中，复杂着色逻辑通常会通过 `CustomFunctionNode`（File 模式）引用外部 `.hlsl` 文件。如果后续有明确业务需求，可围绕“Shader Graph ↔ 外部 Custom Function `.hlsl`”考虑以下轻量联动：

1. **为 Custom Function `.hlsl` 补齐隐式 URP/SRP 上下文**：
   - Shader Graph 在生成代码时会自动在 Custom Function `.hlsl` 之前插入管线公共头文件，因此这类 `.hlsl` 文件本身往往不写 `#include`（常见命名约定为 `Foo_float(...)` / `Foo_half(...)`，并使用 `SHADERGRAPH_PREVIEW` 宏）。
   - 后续可通过扫描 `.shadergraph` / `.shadersubgraph` 中 `CustomFunctionNode` 的 `m_FunctionSource` 引用关系，为这类独立 `.hlsl` 自动提供对应的管线头文件上下文，改善跳转、补全与悬停体验。
2. **跨资产引用索引与重命名保护**：
   - 解析 `CustomFunctionNode` 的 `m_FunctionSource` 与 `m_FunctionName`，在 `.hlsl` 中执行 `textDocument/references` 或 `prepareRename` 时提示或拦截被 Shader Graph 节点引用的函数，避免重命名后导致图节点断开。
