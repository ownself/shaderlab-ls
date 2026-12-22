# 阶段 1D：语料与支持矩阵

## 可复现工具

`tools/ShaderLab.Corpus` 是独立控制台检查工具，接受一个或多个源码目录，按相对路径排序扫描所有 `.shader`。不扫描 HLSL/cginc 的内部语法，也不解析 include 依赖。

```sh
dotnet run --project tools/ShaderLab.Corpus -c Release -- --strict tests/ShaderLab.Tests/Fixtures
dotnet run --project tools/ShaderLab.Corpus -c Release -- <Built-in源码目录> <URP包目录> <Core包目录>
```

路径由命令行传入，不依赖开发机路径或 Unity 安装。缺失目录打印 Missing corpus directory 并返回 2；零 Shader 文件返回 1。默认发现模式允许已记录的语法诊断，但校验范围和 token 完整性，**退出 0 不表示没有诊断**。`--strict` 对任何 Error/Warning 返回 1。未处理异常、预算超限或取消会导致非零退出，不作为通过。

每个文件使用 10 秒协作式取消预算；解析器最大输入为 4 Mi UTF-16 单位，最大结构递归深度 64，未知嵌套块和属性分组迭代扫描。超长单 token 的取消仍可能延迟，不是硬实时超时或沙箱；限制输入大小防止无限增长。后续接入 LSP 时需将超限转为明确降级，不能让参数异常终止连接。

工具验证：树中真实 token 与词法结果一一对应、范围有界、源码连续覆盖、token/trivia 原文一致。基础测试不加载外部语料，缺少 Unity 资源不会影响 `dotnet test`。

## 本机实测结果

原始汇总报告见 [unity-2020.3-corpus.txt](unity-2020.3-corpus.txt)，三段依次对应下表。只记录相对路径和诊断计数，不分发 Unity 源码。

| 输入 | Shader 数 | 无诊断文件 | Error | Warning |
|---|---:|---:|---:|---:|
| 官方 Built-in 2020.3.13f1 下载包 | 286 | 209 | 0 | 572 |
| Universal RP 10.5.1 包 | 49 | 49 | 0 | 0 |
| Core RP 10.5.1 包 | 3 | 2 | 0 | 6 |

所有 Warning 为 UnsupportedSyntax。以上说明当前**结构前端**在这批语料上的结果，不表示已理解内部 HLSL、命令参数合法性或与 Unity 编译器等价。Surface Shader 主体被保留不等于支持其代码生成。报告可作为回归比较基线，外部包变化后需重新生成审查。

## 代表样本（相对各自根目录）

| 根 | 样本 | 覆盖/结果 |
|---|---|---|
| Built-in | `DefaultResourcesExtra/Standard.shader` | Properties、CGINCLUDE、多 Pass；Fog 等旧式块仍保留，4 Warning |
| Built-in | `DefaultResourcesExtra/UI/UI-Default.shader` | 属性驱动 Stencil、Lighting、UI Pass；无诊断 |
| Built-in | `DefaultResourcesExtra/Particle Standard Surface.shader` | GrabPass Tags、Surface Program、多 Pass；外层无诊断 |
| Built-in | `DefaultResourcesExtra/Mobile/Mobile-Skybox.shader` | 固定管线遗留语法；31 Warning，明确未覆盖 |
| URP | `Shaders/Lit.shader` | 多 Pass、属性及 HLSL；无诊断 |
| URP | `Shaders/Terrain/TerrainLit.shader` | Dependency 与地形属性；无诊断 |
| URP | `Shaders/Utils/StencilDeferred.shader` | ZClip、Stencil 前后面命令、多 Pass；无诊断 |
| Core | `Editor/LookDev/Compositor.shader` | 嵌入程序与渲染状态；无诊断 |
| Core | `Editor/Gizmo/UnlitGizmo.shader` | 旧式命令；6 Warning |

## 支持矩阵

| 特性 | 当前状态 |
|---|---|
| Shader/Properties/SubShader/Pass/Tags/Stencil/GrabPass | 结构支持，包括 GrabPass 内 Tags |
| 属性标记、Range/纹理类型、默认值 | 结构支持；不验证类型与默认值匹配 |
| Cull/ZWrite/ZTest/ZClip/Blend/BlendOp/ColorMask/Offset 等 | 命令与参数 token 保留，有限缺参检查 |
| Name/LOD/UsePass/Fallback/CustomEditor/Dependency | 结构支持；不解析引用目标或编辑器类型 |
| Lighting/AlphaTest | 命令保留；不验证旧式渲染语义 |
| HLSL/CG Program/Include | 边界与正文保留，非内部语义支持 |
| Fog/Material/SetTexture/BindChannels 等固定管线 | 局部 Unknown + Warning；未知花括号块整体保留 |
| GLSL/平台专属嵌入语法 | 未覆盖，可产生多个 Unknown 警告 |
| 命令完整上下文/参数合法性、多行命令续写 | 未完整覆盖 |
| 宏展开、include 依赖、HLSL 类型与符号 | 未实现，后续阶段 |

## 稳健性与回归

- 自编 BuiltinStyle/UrpStyle fixtures，不复制 Unity 源码；断言 Pass/Program 数量和零诊断。
- 对两份 fixture 每个 UTF-16 截断点解析，并各进行 300 次固定种子随机编辑。
- 每份结果断言父子范围包含、源码还原和真实 token 不丢失/重复。
- 测试 10000 层未知括号、长注释、64 层结构上限以及输入大小预算。
- 修复并回归：未知旧式块关闭外层 Pass、GrabPass Tags 误报、ZClip/Dependency 缺失、缺失 token 锚点与后续 trivia 交叠时父节点范围不包含子节点。

阶段 1D 验收的是边界明确、结果可复现的当前范围，不要求消除所有旧语法 Warning。下一阶段可将已支持结构接到 LSP 大纲和诊断，但必须继续区分 UnsupportedSyntax 与确定性语法错误，避免误报。
