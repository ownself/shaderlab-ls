# 4F guarded-first 原生增量验收

## 最终验收状态

用户在收官文档a877966后明确反馈“前面的冒烟测试是OK的”，结合已通过的共享双Program人工恢复/导航流程，补齐原生smoke门禁，阶段四按约定有界范围正式结项。代码基线：生产修复141c61e、回归514df69。原生证据为用户确认，未附完整原始日志、退出码或产物哈希，不声称主会话独立复现。托管整合为491项全套、Release0警告/错误、最小/完整Neovim及Builtin开放目标/Core通过。

以下旧时间点“未回传/待验收”仅保留为历史记录，由本节最终状态替代。


托管459项测试、配置后的Builtin开放环境UnityShaderVariables/unity_DeltaTime、Core10.5.1 Random/JenkinsHash、最小/完整Neovim smoke通过。跨层只读审查OK with notes；审查未运行测试。用户已反馈最新增量人工用例A、C正常；B初次失败是Neovim配置未启用unityIncludeDirectory，修正配置后B也正常。该反馈确认人工A/B/C功能，不单独声称用户已回传原生headless smoke输出，也不代表4F整体验收完成。

## 发布并执行脚本

退出使用EXE的Neovim，在仓库根目录PowerShell：

```powershell
dotnet publish src/ShaderLab.LanguageServer/ShaderLab.LanguageServer.csproj -c Release -r win-x64 -p:PublishAot=true -o artifacts/publish/win-x64
$env:SHADERLAB_LS_TEST_EXE = (Resolve-Path .\artifacts\publish\win-x64\ShaderLab.LanguageServer.exe).Path
nvim --headless -u NONE -l clients/neovim/tests/smoke.lua
Remove-Item Env:SHADERLAB_LS_TEST_EXE
```

最新smoke已包含8独立条件组header导航/原始行40/悬停/直接前缀补全，以及关闭include后恢复普通编辑补全。

## 人工增量用例

保持setup内includes配置、undefinedMacrosAreZero=false，重启客户端确认最新EXE。

### 1. 条件字段与宏类型

```hlsl
#if FEATURE
#define T float
#else
#define T int
#endif
T value;
struct S { float field; };
float Test(S input) { return value + input.field; }
```

- value引用跳到声明，悬停保留float/int候选。
- T value中的T悬停包含float/int，不静默选第一组。
- input.field跳到struct字段；将引用改成input.fi（保留分号和右括号），前缀补全出现field，不混入类型关键字。

### 2. 真实Builtin开放环境

配置unityIncludeDirectory为已有CGIncludes绝对路径。在独立hlsl文件中：

```hlsl
#include "UnityShaderVariables.cginc"
float4 Test() { return unity_DeltaTime; }
```

- unity_DeltaTime定义跳入真实头文件，悬停有符号信息。
- 在完整unity_DeltaTime引用中光标移到unity_Del后请求补全，应有unity_DeltaTime。
- 保持undefinedMacrosAreZero=false，不用封闭配置掩盖候选问题。

### 3. 活动编辑兼容

小型用例中把函数改为未完成的 `float Test(S input) { input. }`，点号补全仍应可用。该场景可能使用明确的旧路径兼容，不算新模型完整变分语句解析。

## 本轮人工结果

- A 条件类型/成员：用户确认正常。
- B 开放宏环境真实Builtin：首次失败；检查发现unityIncludeDirectory被注释。用户修正配置后确认正常，未切换为封闭宏策略。
- C 小输入活动编辑兼容：用户确认正常。
- 真实样本托管测试已加强目标范围断言：URI位于真实头文件目录，且返回范围原文必须等于查询符号；用户所用Builtin目录配置测试通过。个人Neovim配置未由助手修改。

## 后续共享查询／恢复增量（人工用例已通过，headless结果未回传）

旧A/B/C人工反馈不覆盖此处新增代码。最新smoke现已包括双消费入口共享源码导航/悬停/补全去重，以及8独立条件组include下闭合函数 `return input.;` 的补全专用恢复。请用本文件发布命令生成最新EXE后运行同一smoke；原生headless结果尚待用户回传。

可选集中人工用例：

```shaderlab
Shader "Recovery" {
HLSLINCLUDE
struct S { float field; };
float helper(S input) { return input.; }
ENDHLSL
SubShader {
    Pass { HLSLPROGRAM
    float a;
    ENDHLSL
    }
    Pass { HLSLPROGRAM
    float b;
    ENDHLSL
    }
}
}
```

在 `input.` 后、分号前请求成员补全，应仅返回field。将其补全为input.field后跳转应到共享S字段；删回空字段后补全应恢复。必须保留分号和闭合函数体，这不是EOF/任意未完成语法恢复。

用户在 `141c61e` 后反馈此人工用例测试通过。该反馈覆盖上述共享双Program恢复/完整成员导航/删回恢复的人工流程；不据此推断原生headless smoke输出已回传，也不代表整个4F结项。

## 仍有边界

复杂大头文件下未完成语法/裸点号可能因兼容预算耗尽而降级；shared INCLUDE已有实际消费入口隔离查询，但未映射空白和更广泛未完成语法仍有边界；复杂接收者、struct方法/未知成员类型仍有明确未支持范围；依赖锁等待和同步IO不能保证即时取消。预算和未知不作确定性编译错误。此验收不自动关闭4F所有清单。
