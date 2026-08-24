# ADR-0002：NativeAOT 与有限协议层

- 状态：Accepted
- 日期：2026-08-24

## 背景

legacy 使用的 OmniSharp/DryIoc 和反射式注册、序列化无法形成可靠的 NativeAOT 发布链。等待上游替换会把发布风险推迟到重写末期。

## 决策

- `ShaderLab.Protocol` 只实现服务器实际使用的 JSON-RPC 2.0 与 LSP 3.17 子集。
- framing 按字节处理 `Content-Length`，不得以字符数计算 UTF-8 body。
- DTO 使用 `System.Text.Json` source generation；禁止反射序列化、`dynamic` 和反射扫描 handler。
- handler 在 `ShaderLab.Server` 显式注册；stdout 只允许完整 LSP frame，日志写 stderr 或文件。
- response 经单 writer queue 串行输出；请求执行可并发，并由 request-id cancellation map 管理生命周期。
- 单个 handler 的异常在请求边界转换为 JSON-RPC error，不得终止进程或把堆栈写入 stdout。
- 所有生产项目声明 `IsAotCompatible=true`，Server 默认 `PublishAot=true`。每个新增公开 LSP method 都必须对 NativeAOT 产物运行 raw transcript。

## 后果

- 协议 DTO 和路由需要自行维护，但范围可控、行为可精确测试。
- 不采用完整 LSP 框架提供的自动注册和扩展点。
- 引入依赖时必须同时检查 trimming/AOT analyzer；不能用 suppression 代替可达性证明。
