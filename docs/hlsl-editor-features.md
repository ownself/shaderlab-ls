# HLSL 编辑器功能（3D 首轮）

## 已接入

- definition capability 与 textDocument/definition：独立 HLSL 或嵌入正文中的声明/引用返回当前入口候选位置，宿主绝对 UTF-16，返回数组且保留多候选。
- hover：变量、参数、函数、字段及类型的名称、Kind、基础类型；多候选明确提示。内置 bool/int/uint/half/float/double 及 1–4 维向量/矩阵、void 提供类型形状说明，不猜未知类型拼写。函数悬停保留声明签名（修饰符、参数默认值、语义，不含函数体），重载逐条显示；不提供 Unity 内置库说明。
- completion：声明 `.` 为 LSP triggerCharacters，客户端可在成员点号后主动请求；作用域内声明、基础关键字和已知 struct 的成员；支持未完成 input. 与前缀。未知 owner 不猜成员，注释/字符串/指令不提供候选。
- HLSL 诊断只发布未闭合注释/引号这两类词法确定性问题。语法 ExpectedToken/Unknown 和未知引用暂不发布，避免宏造成级联错误；数量上限、版本保护、配置开关和关闭清除沿用已有机制。

所有结果使用 LanguageJsonContext source-generation，无反射 fallback。不同 Program、Include 仍不共享声明，不读取 include。

## 真实语料检查

```sh
dotnet run --project tools/ShaderLab.Corpus -c Release -- --hlsl <源码目录>
```

扫描 hlsl/cginc/cg/compute，验证源码重建与真实 token 在树中一一对应，并汇总内部 parser 诊断（不是发布给用户的错误数）。默认发现模式允许诊断；--strict 对诊断返回非零。

| 范围 | 文件 | 无内部诊断 | 内部诊断总数 |
|---|---:|---:|---:|
| Built-in 引擎 CGIncludes | 50 | 21 | 391 |
| Core 10.5.1 ShaderLibrary | 50 | 33 | 687 |
| URP 10.5.1 ShaderLibrary | 20 | 7 | 202 |

相对路径报告：validation/builtin-hlsl.txt、validation/core-10.5.1-hlsl.txt、validation/urp-10.5.1-hlsl.txt。不分发 Unity 源码。主要未覆盖范围仍是宏包装、复杂泛型/类型 cast 和条件跨结构，不把发现模式退出 0 当作 HLSL 编译兼容。

## 验证与未完成项

- Release 构建 0 警告/错误，303 项测试通过；provider 与协议测试涵盖局部跳转、悬停、成员/局部补全、注释/字符串过滤、嵌入入口隔离和保守诊断。
- Neovim 最小配置 smoke 已增加独立 HLSL 的真实定义跳转；原有 ShaderLab 场景通过。
- 用户已反馈本轮 3D 在本地终端 win-x64 AOT 发布成功（指定服务器项目，0 构建错误）。agent shell 的 vswhere.exe 发现失败仅记录为该进程环境问题；确切环境差异未定位，未修改系统工具链。构建成功不等于新功能原生 EXE 人工验收通过。
- 用户已确认 3D 首轮 AOT EXE 的人工功能复验通过：实际客户端命令为原生 EXE，跳转、基础悬停、成员补全、入口隔离及诊断生命周期正常。
- 后续修复内置类型悬停和 `.` 触发声明后，Release 构建 0 警告/错误，314 项测试通过，Neovim smoke 通过；用户已反馈重新发布后的内置类型悬停和 `.` 自动触发补全初步测试均正常，本轮人工复验通过。
- 当前里程碑：核心交互功能、本机 AOT 构建与用户人工验收通过，本轮修复可收尾。
- 收尾自动化：323 项测试通过；Neovim 最小/本机完整配置覆盖函数签名悬停、编辑后点号补全、注释诊断/修复、同 URI 关闭重开后跳转。脚本支持 SHADERLAB_LS_TEST_EXE 环境变量指定 AOT EXE。
- 独立审查发现的指令跨行注释产生 ghost 符号、结束作用域局部补全泄漏及嵌套未完成作用域判断均已修复并增加回归。定向复审结论为 OK，附带的非阻塞 for 结束作用域建议也已修复，并补齐完整块/单语句/未闭合循环三项测试；最终 Release 与 smoke 回归通过。用户已执行最新 AOT headless 脚本，返回 SHADERLAB_LS_SMOKE_OK，并确认签名多候选、指令注释 ghost 隔离及循环作用域等人工复验均正常。阶段三按约定范围完成验收。
- 诊断范围按收尾约定收窄为未闭合注释/引号；依赖宏/条件/include 的语法错误留待后续阶段，不宣称完成全面 HLSL 语法检查。
- completion 目前为基础候选集合：没有参数提示、向量 swizzle 或资源方法补全，条件路径/不完整上下文仍需后续回归扩充。

## 人工验证

新建 .hlsl：

```hlsl
struct Input { float2 uv; };
float value;
float f(Input input) {
    float local;
    return value;
}
```

在 return value 上执行 gd，目标应为全局 value；悬停应显示 float value。在函数体新行补全应包含 local/input，在 input. 后应有 uv。注释/字符串不应收到该 LSP 候选。另在 ShaderLab HLSLPROGRAM 放入同一段正文检查跳转位置；第二个 Program 不应访问第一个的局部声明。删除块注释结束符应出现诊断，修复后消失。

AOT 请用仓库 README 的指定服务器项目发布命令，并检查 Neovim client.config.cmd 指向刚发布的 EXE，而非已有 DLL 客户端。
