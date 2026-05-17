# shaderlab-ls

**ShaderLab Language Server** — 为 Unity ShaderLab 文件（`.shader`, `.cginc`, `.hlsl`, `.compute`, `.cg`）提供智能编辑支持。

基于 LSP (Language Server Protocol) 协议，可被 Neovim、VSCode、Emacs 等任意 LSP 客户端集成。

## 功能

| 功能 | 状态 |
|------|------|
| 文档同步 (打开/变更/关闭) | ✅ Phase 1 |
| 代码补全 (HLSL/Unity/URP) | 🚧 Phase 1.2 |
| 悬停提示 | 🚧 Phase 1.2 |
| 签名帮助 | 🚧 Phase 1.2 |
| 文档符号 / 大纲 | 📋 Phase 2 |
| 转到定义 / 查找引用 | 📋 Phase 2 |
| 语义分析 / 诊断 | 📋 Phase 2 |
| 重命名 | 📋 Phase 2 |
| 代码格式化 | 📋 Phase 2 |

## 构建

### 开发构建

```bash
cd Server
dotnet build
dotnet run
```

### 发布 (自包含独立二进制)

```bash
# Windows
dotnet publish -c Release -r win-x64

# Linux
dotnet publish -c Release -r linux-x64

# macOS Apple Silicon
dotnet publish -c Release -r osx-arm64

# macOS Intel
dotnet publish -c Release -r osx-x64
```

产物位于 `Server/shaderlab-ls/bin/Release/net8.0/{RID}/publish/`，为不依赖运行时的独立可执行文件（约 70MB）。

> **注**: NativeAOT (`PublishAot=true`) 暂不可用，因为 OmniSharp 0.19.x 依赖的 DryIoc 容器使用运行时反射。待 OmniSharp 升级 AOT 兼容的 DI 后可切换。

### 依赖

- .NET 8 SDK
- NuGet: `OmniSharp.Extensions.LanguageServer`, `Serilog`

## 配置

### Neovim (lspconfig)

```lua
require('lspconfig').shaderlab_ls.setup {
  cmd = { '/path/to/shaderlab-ls' },
  filetypes = { 'shaderlab', 'shader', 'hlsl', 'cg', 'compute' },
  settings = {
    shaderlab = {
      completion = {
        basic = true,
        unity = true,
        urp = true,
        word = false,
      },
      analysis = {
        semantic = true,
      },
      engine = {
        unityEditorPath = nil,  -- 设置以启用 CGIncludes 动态解析
      },
    },
  },
}
```

### VSCode

安装后配置 `shaderlab-ls` 作为 `.shader` / `.cginc` / `.hlsl` 文件的 Language Server。

## 文档

| 文档 | 说明 |
|------|------|
| [docs/implementation-plan.md](docs/implementation-plan.md) | 整体实现计划与架构设计 |
| [docs/01-basic-foundation-setup.md](docs/01-basic-foundation-setup.md) | 基础工程框架搭建任务清单 |

## 技术栈

- C# (.NET 8) + NativeAOT
- OmniSharp.Extensions.LanguageServer (LSP 框架)
- Serilog (结构化日志)

## 许可

MIT