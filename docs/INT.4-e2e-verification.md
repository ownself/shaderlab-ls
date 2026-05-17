# INT.4: 端到端验证指南

> 在 Neovim 中使用 `shaderlab-ls` 手动验证 Phase 2 全部 7 大功能。

## 前置条件

1. 已编译 Release 版本：`cd Server/shaderlab-ls && dotnet publish -c Release`
2. Neovim 已配置 LSP（使用 `nvim-lspconfig` 或手动配置）
3. 测试工程：`E:\Projects\Unities\UnitySpriteGPUInstancing`
4. 测试文件：`Assets/Resources/BlinnPhong.shader`（94 行完整 Shader）

## LSP 配置参考 (Neovim)

```lua
local lspconfig = require('lspconfig')
lspconfig.shaderlabls = {
  -- 如果未安装，手动配置 cmd
}
-- 或手动配置:
vim.lsp.start({
  name = 'shaderlab-ls',
  cmd = { 'H:/Projects/ShaderLab/shaderlab-ls/Server/shaderlab-ls/bin/Release/net8.0/win-x64/publish/shaderlab-ls.exe' },
  root_dir = 'E:/Projects/Unities/UnitySpriteGPUInstancing',
})
```

---

## 验证清单

打开 `BlinnPhong.shader`，按以下顺序逐一验证：

### 1. DocumentSymbol（文档大纲）

| 操作 | 预期结果 |
|------|---------|
| `:lua vim.lsp.buf.document_symbol()` 或 Telescope `:Telescope lsp_document_symbols` | 显示层级大纲：`Shader "ShaderLabLS/TestShader"` → `Properties` → `_MainTex`/`_Color`/... → `SubShader` → `Pass` → `vert`/`frag`/`appdata`/`v2f`/... |

**检查点**：
- [ ] Shader 声明为顶层 Module
- [ ] Properties 下有 8 个属性符号
- [ ] SubShader → Pass 嵌套正确
- [ ] CGPROGRAM 内的函数 (vert/frag/ShadowVert/ShadowFrag)、结构体 (appdata/v2f/ShadowInput) 正确显示
- [ ] `#pragma vertex vert` / `#pragma fragment frag` 显示为 Event 符号

---

### 2. WorkspaceSymbol（工作区符号搜索）

| 操作 | 预期结果 |
|------|---------|
| 光标在任意位置，执行 `:Telescope lsp_workspace_symbols` 或 `:lua vim.lsp.buf.workspace_symbol("vert")` | 列出工作区所有匹配 "vert" 的符号，包含 `BlinnPhong.shader` 中的 vert 函数 |

**检查点**：
- [ ] 搜索结果包含跨文件符号（如果有其他 .shader 文件也定义了 vert）
- [ ] 搜索 "frag" 能找到 fragment shader 函数
- [ ] 搜索 "ComputeSimpleLighting" 能跨文件找到 `Common.cginc` 中的函数
- [ ] 结果按模糊匹配度排序（精确匹配优先）

---

### 3. Definition（转到定义）

| 操作 | 预期结果 |
|------|---------|
| 光标放在 `frag` 函数的第 53 行 `tex2D` 上，按 `gd` | 跳转无反应（`tex2D` 是内建函数） |
| 光标放在第 53 行 `_MainTex` 上，按 `gd` | 跳转到该文档内的 `sampler2D _MainTex` 声明处 |
| 在 CGPROGRAM 内，光标放在 `ComputeSimpleLighting` 调用上，按 `gd` | **跨文件跳转**到 `Common.cginc` 中的函数定义 |
| 光标放在 `v2f` 类型上，按 `gd` | 跳转到 `struct v2f` 定义 |

**检查点**：
- [ ] 同一文件内变量声明可跳转
- [ ] 跨文件函数定义可跳转（需 `Common.cginc` 在工作区中）
- [ ] 结构体类型可跳转
- [ ] 注释中的单词不触发跳转

---

### 4. References（查找引用）

| 操作 | 预期结果 |
|------|---------|
| 光标放在 `_MainTex` 上，按 `gr` | 显示所有 `_MainTex` 使用位置的 QuickFix 列表 |
| 光标放在 `vert` 函数名上，按 `gr` | 列出 `#pragma vertex vert` 和函数定义等引用位置 |

**检查点**：
- [ ] 当前文件引用排在前面
- [ ] 引用位置包含声明行本身
- [ ] 注释中的同名单词不产生误报

---

### 5. Rename（重命名）

| 操作 | 预期结果 |
|------|---------|
| 光标放在局部变量 `tempColor` 上，按 `:lua vim.lsp.buf.rename()` → 输入新名称 `adjustedColor` | 该函数内所有 `tempColor` 引用被替换为 `adjustedColor` |
| 光标放在 HLSL 关键字 `float` 上，尝试重命名 | 被拒绝（prepareRename 返回 nil） |
| 光标放在内建函数 `tex2D` 上，尝试重命名 | 被拒绝 |
| 光标放在 `_MainTex` 上，重命名为 `_BaseMap` | 所有 `_MainTex` 引用跨文件更新 |

**检查点**：
- [ ] 局部变量重命名仅影响当前作用域
- [ ] 关键字和内建函数被正确拒绝
- [ ] uniform 变量可跨文件重命名

---

### 6. Formatting（格式化）

| 操作 | 预期结果 |
|------|---------|
| 在文件中故意打乱缩进（随机添加/删除前导空格和 Tab），然后按 `=G` 或 `:lua vim.lsp.buf.format()` | 文件按 brace-depth 重新缩进 |
| 选中一段代码，按 `=` 执行范围格式化 | 仅选区被格式化 |

**检查点**：
- [ ] `{` 后的行缩进增加一级
- [ ] `}` 开头的行缩进减少一级
- [ ] ShaderLab 关键字（Shader/Properties/SubShader/Pass/CGPROGRAM 等）维持当前缩进
- [ ] Properties 属性行空格标准化：`_Name("Disp",Type)` → `_Name ("Disp", Type)`
- [ ] 空行和纯注释行保持原样

---

### 7. Semantic Analysis（语义诊断）

| 操作 | 预期结果 |
|------|---------|
| 打开 `samples/TestShader.shader`（或 `BlinnPhong.shader`），等待约 1 秒 | 未使用的变量/函数出现 Hint 诊断（灰色虚线） |
| 检查 `_UnusedProp` 属性 | **不应**出现诊断（全局作用域排除） |
| 检查 `_ignoredValue`（下划线前缀） | **不应**出现诊断（下划线前缀排除） |
| 检查 `tempColor`（声明但未使用） | 出现 "declared but never used" Hint |
| 检查 `vert` / `frag`（入口函数） | **不应**出现 "never used" 诊断 |
| 检查 `UnusedHelperFunction`（在 Common.cginc） | 出现 "declared but never used" Hint |

**检查点**：
- [ ] 局部未使用变量产生 Hint 诊断
- [ ] 参数不被标记为未使用
- [ ] 以下划线开头的变量被排除
- [ ] 全局作用域变量被排除
- [ ] 入口函数 (vert/frag/main/surf/vertex/fragment) 被排除
- [ ] 诊断来源标记为 "shaderlab-semantic"

---

## 验证结果记录

| 功能 | 状态 | 备注 |
|------|------|------|
| DocumentSymbol | ⬜ | |
| WorkspaceSymbol | ⬜ | |
| Definition | ⬜ | |
| References | ⬜ | |
| Rename | ⬜ | |
| Formatting | ⬜ | |
| SemanticAnalysis | ⬜ | |

---

## 已知注意事项

1. **WorkspaceSymbol 首次查询较慢**：首次搜索会触发 SearchService 的 rg 可用性检测，后续查询使用 LRU 缓存（TTL 30s）
2. **跨文件 Definition**：需要 `Common.cginc` 和 `Helper.hlsl` 在 workspace 中可被搜索到
3. **SemanticAnalysis 有 500ms 防抖**：修改代码后等待约 1 秒才会更新诊断
4. **Rename 跨文件**：WorkspaceEdit 同时在所有文件生效，注意保存