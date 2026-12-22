# 阶段四集成验证（进行中）

## 独立审查

组合来源光标映射、展开后显式 undef、guard 结构识别三项发现已修复，定向复审 OK。此结论仅覆盖对应修复；watcher 协议随后独立定向复审也为 OK。

## 真实语料证据

可选测试 UnityIncludeAcceptanceTests 通过环境变量 SHADERLAB_TEST_UNITY_INCLUDE / SHADERLAB_TEST_UNITY_HEADER / SHADERLAB_TEST_UNITY_SYMBOL 配置，不硬编码机器路径。没有配置时测试不执行语料断言，普通全套测试计数不能当作真实语料通过证据。

- Core 10.5.1 ShaderLibrary/Random.hlsl，符号 JenkinsHash：配置语料后单独运行，通过，定义位置回到真实 header。
- Built-in CGIncludes/UnityShaderVariables.cginc，符号 unity_DeltaTime：默认开放环境失败，Unknown 分支候选预算耗尽。显式 `includes.undefinedMacrosAreZero=true`（测试环境变量 SHADERLAB_TEST_CLOSED_MACROS=1）后通过；该结果只适用于声明的封闭宏环境，不代表所有 Unity variant。过程中修复了顺序条件误消耗嵌套深度的问题，并加入100个顺序条件回归。默认开放环境不变。

最新全套378项测试通过（含未配置时不执行语料断言的可选项），上述真实语料均单独配置后运行通过；Neovim smoke通过。

用户已确认最新 EXE 本轮全部人工用例一次通过，覆盖宏路径/guard、成员功能、覆盖层生命周期、条件多候选过滤、共享与兄弟隔离、pragma once。native headless 脚本输出尚未单独确认。此证据完成有记录的集成人工验收，不自动关闭开放环境候选预算、条件相关性求解、外部根 watcher 等剩余需求。

## 阶段四收尾增量（18f9895之后）

- 386项测试通过；重复/否定/elif路径事实、有界安全合流、传递宏修改失效；同一物理头文件在不同Program宏环境返回不同声明位置。
- 新增宏生成声明端到端导航：参数落到调用参数，替换列表名称落到头文件定义，##名称落到调用宏token。该调用token不是可重命名的生成名称范围。
- include继承已有条件事实，内部define/undef后清除旧约束；测试已验证。
- 独立只读审查发现宏否定展开优先级P1，修复并增加if/elif回归后定向复审OK；审查人未独立运行测试。
- 实际重跑：Core Random.hlsl开放环境通过，Built-in UnityShaderVariables封闭环境通过；Built-in默认开放环境仍候选预算降级。未提高预算掩盖问题。
- 最小Neovim扩展smoke通过；本增量尚未经最新原生EXE人工验收，前轮人工证据不替代本轮。

## 后续有界布尔推理与来源快照

- 最新396项托管测试、最小/完整本地Neovim smoke通过。实际Core开放环境、Built-in封闭环境分别重跑通过。
- 布尔逻辑片段支持宏展开后的!、&&、||和括号，最多8原子/32事实；unsupported或超限保守退化。defined内部标记碰撞已修复。
- 精确来源/环境合流、选择性布尔事实失效、候选预算耗尽停止后续工作已通过独立只读审查（OK with notes）；测试由父会话运行。
- 跨文件导航只使用本次DependencySnapshot捕获的源码换算范围，不读更新后的磁盘。回归验证磁盘行偏移变化不会污染旧分析范围，并能判定快照过期。
- 默认开放Built-in仍失败，首个候选预算URI指向HLSLSupport.cginc，绝对UTF16偏移3952、第94行、33候选。这是失败定位，不是验收通过。
- 此增量native发布/自动化/人工验收尚未进行；前轮用户人工通过仅适用于前轮产物。

续行收尾：条件/include指令与整体guard按逻辑文本识别，执行和导航仍物理原文范围；399项测试通过。guard原有严格检查保留并增加负例；独立只读复审OK。预处理降级信息以去重8条/总长2048的stderr日志公开，不转为源码确定错误。用户随后确认本轮要求的测试全部人工验收通过、未发现异常，覆盖宏参数/拼接来源、续行声明导航及不可能条件分支过滤。用户未另贴headless原始输出，不将其表述为已独立复现的原生脚本证据。
