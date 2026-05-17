# INT.5: 性能测试指南

> 在真实 Unity 工程上测量 shaderlab-ls 各功能的响应时间。

## 测试环境

| 项目 | 值 |
|------|-----|
| 测试工程 | `E:\Projects\Unities\UnitySpriteGPUInstancing` |
| Shader 文件数 | 210 (.shader/.cginc/.hlsl/.compute) |
| 大文件 | `Lit.shader`（570 行，Library/PackageCache/.../URP/Shaders/） |
| 中文件 | `BlinnPhong.shader`（94 行） |
| 搜索后端 | ripgrep（PATH 中有 `rg`） |

## 性能目标

| 测试项 | 目标 | 条件 |
|--------|------|------|
| DocumentSymbol 大文件 | < 200ms | 570 行 .shader |
| DocumentSymbol 中文件 | < 200ms | 94 行 .shader |
| WorkspaceSymbol | < 3s | rg 后端，210 文件 |
| WorkspaceSymbol | < 10s | 内置回退后端 |
| SemanticAnalysis | < 500ms | 570 行文件 |

---

## 测试步骤

### 1. DocumentSymbol 性能

在 Neovim 中打开目标文件，测量 `document_symbol` 响应时间。

**方法 A**：使用 `:checkhealth` 或 LSP 日志时间戳：
```vim
" 打开日志
:lua vim.lsp.set_log_level("debug")
:lua print(vim.lsp.get_log_path())

" 打开测试文件后，在另一个终端 tail 日志
" 搜索 "DocumentSymbol:" 查看处理时间
```

**方法 B**：通过 LSP 日志查看（推荐）：
```bash
# 在 .log/ 目录中查看最新日志
cd shaderlab-ls/.log
tail -f $(ls -t | head -1) | grep -i "DocumentSymbol:\|Finished.*documentSymbol"
```

**预期**：`Finished: Processing request textDocument/documentSymbol` 的耗时 < 200ms

**测试文件**：
| 文件 | 行数 | 实际耗时 | 状态 |
|------|------|---------|------|
| BlinnPhong.shader | 94 | ms | |
| Lit.shader | 570 | ms | |

---

### 2. WorkspaceSymbol 性能

在包含 210 个 shader 文件的 workspace 中测试模糊搜索。

**测试方法**：
在 Neovim 中打开任意 .shader 文件（确保 root_dir 指向工程根目录），然后：

```vim
" 记录开始时间
:lua vim.g.ws_start = vim.loop.now()

" 执行工作区符号搜索
:lua vim.lsp.buf.workspace_symbol("vert")

" 等待结果返回后，计算耗时
:lua print("WorkspaceSymbol: " .. (vim.loop.now() - vim.g.ws_start) .. "ms")
```

或者通过 LSP 日志：
```bash
tail -f .log/shaderlab-ls-*.log | grep -i "workspace.*symbol\|rg search completed"
```

**查询测试**：
| 查询 | 预期结果数 | 实际耗时 | 状态 |
|------|-----------|---------|------|
| vert | > 0 | ms | |
| frag | > 0 | ms | |
| ComputeSimpleLight | > 0 | ms | |
| UnusedHelper | > 0 | ms | |

---

### 3. SemanticAnalysis 性能

打开 Lit.shader（570 行），触发语义分析，查看耗时。

**通过日志验证**：
```bash
tail -f .log/shaderlab-ls-*.log | grep -i "Semantic analysis"
```

**预期**：
- `Semantic analysis complete for {Path}: X vars, Y funcs, Z diagnostics` 的耗时 < 500ms
- （日志中没有直接显示耗时，但从 `starting` 和 `complete` 的时间戳可计算）

---

### 4. Definition 跨文件性能

```bash
tail -f .log/shaderlab-ls-*.log | grep -i "definition\|SearchAsync.*completed"
```

---

## 性能结果记录

| 测试项 | 目标 | 实际 | 状态 |
|--------|------|------|------|
| DocSym 94行 | < 200ms | | |
| DocSym 570行 | < 200ms | | |
| WSSym "vert" (rg) | < 3s | | |
| WSSym "frag" (rg) | < 3s | | |
| WSSym (built-in) | < 10s | | |
| Semantic 570行 | < 500ms | | |

---

## 自动化基准测试脚本

也提供了 Python 自动化测试脚本 `test-phase2.py`，可通过以下方式运行：

```bash
cd shaderlab-ls
python test-phase2.py
```

**注意**：该脚本在 Windows 上可能因管道 I/O 问题需要多次尝试。如果失败，请使用上述手动方法。