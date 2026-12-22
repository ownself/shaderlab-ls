# 阶段四集成 AOT 定向验收

状态：托管379项测试、最小/完整Neovim扩展smoke通过；集成修复、watcher及验收测试的定向独立审查均OK。用户已确认最新 EXE 下本轮全部人工用例一次通过：有效 includes 配置、宏 include/guard/成员导航补全、未保存覆盖及关闭恢复、未知条件双定义与 #if 0/1 过滤、共享声明和兄弟 Program 隔离、pragma once 自递归及重复包含。尚未收到本轮 native headless 脚本的单独输出确认，不将人工通过等同于脚本证据。不是阶段四全部要求完成的声明。

## 发布与自动化（仓库根目录PowerShell）

退出使用EXE的Neovim，再执行：

```powershell
dotnet publish src/ShaderLab.LanguageServer/ShaderLab.LanguageServer.csproj -c Release -r win-x64 -p:PublishAot=true -o artifacts/publish/win-x64
$env:SHADERLAB_LS_TEST_EXE = (Resolve-Path .\artifacts\publish\win-x64\ShaderLab.LanguageServer.exe).Path
nvim --headless -u NONE -l clients/neovim/tests/smoke.lua
Remove-Item Env:SHADERLAB_LS_TEST_EXE
```

预期SHADERLAB_LS_SMOKE_OK。脚本已覆盖跨include定义真实URI、悬停及关闭composition回到单文件功能。不要用旧native或默认DLL测试冒充新native证据。

## 交互检查

重启Neovim，确认client.config.cmd为新EXE。向现有shaderlab_ls配置的init_options或settings.shaderlab增加：

```lua
includes = {
  projectRoot = 'D:/YourUnityProject',
  includeDirectories = {},
  -- unityIncludeDirectory = 'D:/Unity/CGIncludes',
  undefinedMacrosAreZero = false,
}
```

只填写实际绝对路径；默认开放环境可能因复杂Unity宏环境降级，不把false改true来隐瞒未知variant。

同目录common.hlsl：

```hlsl
#ifndef LOCAL_COMMON_INCLUDED
#define LOCAL_COMMON_INCLUDED
struct InputData { float member; };
float includedValue;
#endif
```

main.hlsl：

```hlsl
#define HEADER "common.hlsl"
#include HEADER
#include HEADER
float Test(InputData input) { return input.member + includedValue; }
```

- includedValue定义跳到common.hlsl，悬停正常；input.有member补全。
- 打开common.hlsl，未保存地将includedValue和主文件引用改为renamedValue，跳转仍正常；放弃header修改并关闭，主文件恢复includedValue后跳转恢复磁盘声明。
- 两个header分别定义float choice;，使用#if UNCONFIGURED/#else引用它们，末尾引用choice应返回两个来源定义；改为#if 0后仅返回else来源。
- Shader共享HLSLINCLUDE中的声明在两个HLSLPROGRAM中均可定位；第一个Program私有局部/全局声明不能在第二个Program解析。
- 有条件时检查日志中的client/registerCapability，确认Neovim未拒绝；外部修改workspace内header后再次请求功能应反映新内容。请求时检查本身也可刷新，因此只观察最终结果不能单独证明watcher事件送达；需LSP日志确认workspace/didChangeWatchedFiles。

## 仍保留的边界

外部搜索根不在原生workspace watcher覆盖内；跨条件约束求解/等价环境合流、条件指令名跨续行、完整整数/宏编译器语义尚未实现。Built-in代表样本仅在明确封闭宏环境通过；Core代表样本开放环境通过。此轮验收只确认有记录的集成交付，不自动关闭所有剩余需求。

验收更新（3c9e7e0之后）：用户确认本轮要求的测试全部人工验收通过、未发现异常，含宏参数/##来源、续行导航及布尔互斥过滤。前文“本增量native人工验收待做”的时间状态由本记录替代。未附headless原始输出，不记为独立复现的脚本证据；默认开放复杂Built-in预算限制仍保留，不声明全部Unity变体支持。
