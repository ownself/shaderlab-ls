# Stage 5B integration acceptance

## Closure — bounded scope accepted

Following fix `2fc37b7`, the user confirmed signature display in insert mode and manual Normal-mode help at the comma of `f(,)` and the closing parenthesis of `f(1,)`. Normal-mode positions on `1` or comma in `f(1,)` are outside the certified trailing slot; no help there is expected. This completes the finite interactive gate together with parent managed/Unity regression results and scoped reviews. Stage 5B is closed for the declared bounded scope, not all Stage 5.

Evidence qualification: the updated pre-fix native smoke/hash was supplied earlier; post-fix native/editor behavior is user confirmation, without a new hash or separate post-fix smoke log. The parent does not claim reproduced native publishing or execution. Automatic insert-mode popup behavior belongs to the user's existing client configuration, not a newly configured plugin feature. Historical pending statements below describe their checkpoints and are superseded by this closure.

Scope: tests/docs/editor integration over base `a677aac`; no production analysis changes. Parent execution at the `a677aac` production baseline plus this tests/docs/editor increment: Release build zero warnings/errors; all 684 tests passed; minimal and full/local-plugin configured managed Neovim smoke passed. Configured Builtin open target (`UnityShaderVariables.cginc`, `unity_DeltaTime`) and Core (`Random.hlsl`, `JenkinsHash`) each passed. Existing synthetic baseline 3×20 passed; raw report [stage5b-managed-a677aac.json](stage5b-managed-a677aac.json) retains binary hash and supplied revision/SDK metadata. The baseline still measures the original zero-argument workload, not signature-help latency. Independent source review: OK with notes, no execution reproduced by reviewer. Current native and interactive checks remain pending; Stage 5A evidence is not substituted.

## Real include interactive follow-up

User-native `f4b2fba` smoke passed, and complete-call UI showed the expected candidate; balanced slots in the real Unity include file failed. Parent reproduced this using native overlay probes, with disk unchanged. Cause: incomplete candidates unnecessarily required proven satisfiability of their availability condition, despite complete signatures and a separately provable empty coverage residual. The scoped fix retains conditional candidates on SAT Unknown without declaring that condition true, and still rejects unknown target/type knowledge and unproven coverage gaps. Independent fix review: OK.

Parent validation of the fix: 701 Release tests passed (five optional unconfigured corpus cases are not corpus evidence); separately configured actual Unity include five-case regression passed; minimal managed Neovim smoke and 15 managed exact-position overlay probes passed. Native/user interactive evidence for the **fix** is still pending. Previous native hash `5A402AE2BE1EFB2659335B0E0FB62591636DF997F9B5E734DA5905C72CABFC5C` identifies the pre-fix binary, not the corrected artifact. The probe tool is diagnostic, not an exact semantic acceptance oracle or production dependency.

## Bounded automated oracles

- [x] `BalancedSignatureSlotsRetainDiagnosticsAndRestoreCompleteWireResult`: framed real LspServer, real Shader Program; complete → `f(,)` (both slots) → `f(1,)` → unsupported Unknown → complete → zero-argument call. Exact parameter strings, explicit unselected candidate labels, no activeSignature; activeParameter 0/1 versus omitted for zero parameters. Unknown is null, not first-candidate fallback. Public diagnostic arrays are empty for these fixtures, including both balanced edits and complete restoration. Internal parser diagnostics retained by recovery are distinct from the public DiagnosticsProvider, which does not publish those parser diagnostics. Publications carry expected versions and occur between the preceding and following responses. Restored complete wire result is identical.
- [x] `SignatureIntegrationArgumentCallFieldUsesExactProductionDefinitionsAndHover`: argument-bearing conditional call field uses exact original field ranges and exact hover candidates; Unknown removes results and restoration restores them.
- [x] `IncludedSignatureRefreshesThroughRealShaderProtocol`: complete and balanced-slot cases use disk include → opened overlay → mismatching overlay → close/disk restoration. Entry version stays unchanged. No stale signature or first-candidate fallback.
- [x] Neovim smoke: actual attached Shader buffer, negotiated UTF-16 position conversion, request_sync synchronization, captured didChange versions and asynchronous publishDiagnostics wait by exact version (no fixed sleeps). Composition is explicitly enabled before the signature workflow. Complete → balanced empty/prefix slots → Unknown → exact complete restoration; zero-argument activeParameter omitted. The prefix candidate is requested after the comma; the position before its known prefix is outside the certified empty slot and returns null. Public diagnostic arrays remain empty for these fixtures and are awaited by exact version. Candidate labels and each parameter label are checked, not inferred from a UI popup. Existing editor workflows remain exercised.

The bounded fixture is not proof of arbitrary overload resolution, implicit conversions, nested incomplete calls, arbitrary malformed programs, macro-generated arguments, or all editor UI behavior. Candidate order is not best-overload ranking. Unknown's null signature and empty public diagnostic publication for this fixture are checked. Include-overlay invalidation is covered by protocol tests, not duplicated in the signature smoke.

## Commands to execute from repository root

Commands are reusable recipes; the parent executed the combined full suite and the minimal/full-local-plugin smoke variants above. No separate filtered execution is claimed.

```sh
dotnet build ShaderLab.sln -c Release
dotnet test tests/ShaderLab.Tests/ShaderLab.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~SignatureHelp|FullyQualifiedName~SignatureIntegrationArgumentCallField"
dotnet test ShaderLab.sln -c Release --no-build
nvim --headless -u NONE -l clients/neovim/tests/smoke.lua
nvim --headless "+lua dofile('clients/neovim/tests/smoke.lua')"
nvim --headless "+lua vim.g.shaderlab_ls_check_local_config=true; dofile('clients/neovim/tests/smoke.lua')"
git diff --check
git diff --cached --name-only
```

Expected smoke marker: `SHADERLAB_LS_SMOKE_OK`; any timeout or assertion must fail nonzero, not be skipped. Managed launch remains default. Full-config checks depend on the user's existing plugin association; this task does not change personal configuration.

For a freshly published native executable, use PowerShell (replace the absolute path with the actual current publish output):

```powershell
$env:SHADERLAB_LS_TEST_EXE = 'C:\absolute\current-publish\ShaderLab.LanguageServer.exe'
nvim --headless -u NONE -l clients/neovim/tests/smoke.lua
Remove-Item Env:SHADERLAB_LS_TEST_EXE
```

- [ ] Current native publish, actual command provenance, smoke result captured (pending; do not reuse Stage 5A).
- [x] Parent's current baseline/corpus commands and outputs attached per [validation README](README.md) and [baseline guidance](stage5-baseline.md).
- [x] Independent source reviewer acceptance (OK with notes); parent-reported executions are separate. Worker made no commits/staging or personal configuration edits. Parent performed final diff-check and selected staging for publication.

## Manual finite support check

Place the cursor inside a supported Shader HLSL call and execute `:lua vim.lsp.buf.signature_help()`. Inspect explicit candidate/unselected wording and parameter labels; edit to balanced empty slots and restore. Do not expect public parser diagnostics for these empty-slot fixtures: the existing public diagnostics provider does not publish the internal parser recovery diagnostics. Separately use the smoke's existing syntax/lexical error and repair workflows to inspect public diagnostic production and clearing. Automatic signature popups are not configured by this plugin. Native/interactive manual acceptance remains pending; headless success alone does not establish UI behavior or clean-machine native deployment.
