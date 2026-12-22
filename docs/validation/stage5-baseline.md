# Stage 5A: repeatable synthetic baseline harness

## Current native acceptance — passed at 6900200

User-executed --version (`shaderlab-ls 0.1.0-dev`), native Neovim `SHADERLAB_LS_SMOKE_OK`, and 3 fresh processes × 20 warm pairs passed. [Native report](stage5-native-6900200.json) records all three zero exits, exact positive answers, Unknown/restore controls and stdin-open process exits. Parent inspected the report and recomputed the local executable SHA-256: `895437b0db11780c853bea57bfdebfecaf4a4887ac83ce377b579849c5df820b` (4,391,424 bytes). Native SDK/build output was not supplied; execution is user evidence, not parent-reproduced publishing.

Spawn-to-initialize was 13.13–16.18 ms; first definition 3.54–3.72 ms. Per-process warm p95 was 0.68–0.77 ms for definition and 0.72–0.91 ms for hover. This is the same bounded synthetic workload, not general Unity performance or Stage 6 acceptance. The earlier agent-environment publish failure below is historical and does not override the successful user-terminal evidence. Together with the managed integration matrix, this closes bounded 5A, not all Stage 5.

`tools/measure_lsp.py` is a Python 3 standard-library-only measurement client. This document contains usage and limitations, **not measured results**. It does not build anything, choose an SDK, change server caches, or establish a Stage 6 acceptance/performance threshold.

## Run an already-built artifact

From the repository root, use an explicit argv after `--`. Paths containing spaces must be quoted for your command-line environment. The client uses `subprocess.Popen(..., shell=False)`; no shell commands, PowerShell profile, or command strings are interpreted by the client.

Managed example (replace artifact path, revision, configuration, and SDK with actual values):

```text
python tools/measure_lsp.py --output artifacts/stage5/managed.json --kind managed --artifact src/ShaderLab.LanguageServer/bin/Release/net10.0/ShaderLab.LanguageServer.dll --revision REVISION --configuration Release --sdk SDK_VERSION --metadata dirty=true --warm-samples 20 --cold-processes 3 -- dotnet src/ShaderLab.LanguageServer/bin/Release/net10.0/ShaderLab.LanguageServer.dll
```

Use the target framework/output directory actually produced by your build, not necessarily the example directory. Native example (only if a native artifact is available):

```text
python tools/measure_lsp.py --output artifacts/stage5/native.json --kind native --artifact artifacts/native/ShaderLab.LanguageServer.exe --revision REVISION --configuration Release-NativeAOT --metadata dirty=false --warm-samples 20 --cold-processes 3 -- artifacts/native/ShaderLab.LanguageServer.exe
```

`--artifact` must name the actual DLL/executable being launched; the tool records its byte size and streamed SHA-256. The launcher argv is recorded separately. It does not infer that the artifact matches a source revision. Supply the actual revision, configuration, optional `--sdk`, and repeatable `--metadata KEY=VALUE` for build flags, dirty state, CPU model when OS reporting is empty, power policy, or other external context. The tool records OS, machine, reported CPU, logical CPU count, requested counts, raw samples, and argv. No Git, SDK, or build commands are invoked. An unavailable native build must be reported as unavailable separately, not represented as a measured native run.

Use `--cold-processes 1` for a short baseline and `--timeout SECONDS` to change the default 30-second per-operation watchdog. Counts must be positive. Reports are JSON; a failed semantic/transport/timeout run exits nonzero and is marked failed, not a successful latency sample set. Child stderr is collected with a 64 KiB retained prefix and total byte count (including for failed sessions); stdout must contain only framed JSON-RPC. The output file is overwritten, so use distinct names for distinct configurations.

## Exact workload and checks

Each fresh process initializes with `initializationOptions.includes.projectRoot` pointing to a real temporary directory. Both `main.shader` and `calls.hlsl` are written there; the main document is opened over LSP. The shared HLSLINCLUDE contains a relative include and a supported zero-argument `make().field` use. Unknown FEATURE branches return Left/Right structs whose fields have float/int types. The fixture follows `ConditionalCallProtocolTests.SharedConditionalCallProtocolRefreshesHeaderOverlayWithoutChangingMainVersion` rather than claiming arbitrary language/corpus coverage.

Every positive definition response must have exactly two locations at the temporary header URI and exact ranges `(0,20)-(0,25)` and `(1,19)-(1,24)`, each selecting the literal text `field`. Every positive hover must contain the exact float/int field lines plus conditional and shared-source notices, with the expected zero range. Empty definitions or null hover cannot pass as fast positive answers. After measured samples, a header overlay changes one return type to Missing: definition must be empty and hover null. Those Unknown negative-control requests are not timed as successful feature samples. Closing the overlay must restore both exact positive answers.

A separate edit measurement appends one newline to the main document and waits for a matching URI/version-2 diagnostics notification. Its diagnostics payload must equal the version-1 payload. This is a small stable edit-to-publication probe, not a diagnostics debounce/stability window, meaningful-error recovery benchmark, or complete diagnostic correctness oracle. It waits for versioned diagnostics, not an arbitrary sleep or the next unrelated publication.

The client rejects malformed frames, JSON-RPC errors, unexpected response IDs, unexpected server requests, missing results, and semantic mismatches. Reads have deadlines and writes are covered by a process-killing watchdog. Shutdown is an explicit request followed by exit, with stdin intentionally left open until process termination; zero exit is required. It does not kill descendant process trees or implement general-purpose bidirectional LSP client features.

## Interpretation and limitations

- `spawn_to_initialize_ms`: timer begins immediately before process creation and ends when the initialize response is decoded. Includes startup, IPC, scheduling, and JSON parsing; excludes artifact hashing/fixture creation.
- `first_definition_ms` and `first_hover_ms`: first sequential feature calls after didOpen. Definition runs before hover, so hover is **not independently cold**. The first request can include open/analysis work. Fresh processes do not imply a cold OS file cache.
- Warm definition/hover pairs are sequential and checked individually, with 20 pairs per process by default; request/response timing includes transport and client parsing, not semantic validation. There is no concurrency or throughput claim. Reports keep per-process warm distributions rather than silently pooling them.
- Aggregate process-start, first-feature, and edit samples have median and nearest-rank p95 plus raw samples. With three cold processes the p95 is effectively the maximum; small-sample p95 is explicitly descriptive, not a stable tail estimate. No threshold is enforced.
- On Windows, isolated ctypes calls query the child process working set and peak working set just before shutdown. Peak covers the process lifetime; current working set is one snapshot after the semantic controls, not average memory or managed heap size. Query failure and non-Windows hosts explicitly report memory as not measured. Child-process/runtime-host memory aggregation is not provided.
- Artifact size is **single-file size**, not deployment size. A managed DLL excludes dependencies and the installed .NET runtime. A native executable excludes any sidecars. Compare deployment footprints separately; never compare DLL bytes to native executable bytes as equivalent deployment size.
- This bounded harness has no configurable Builtin/Core/URP targets and does not promise corpus-wide semantics or real Unity project performance. Broader targets require their own grounded symbol/range oracles. Temporary fixture paths are recorded for traceability but removed after the run.

Run managed and native under the same host conditions and counts when both exist. Retain complete reports and build metadata for review.

## Initial managed execution (parent runner; scoped review OK with notes)

Report: [stage5-managed-17e27a3.json](stage5-managed-17e27a3.json). Source revision `17e27a3`, Release, SDK 10.0.400, Windows 10 x64, 3 fresh processes × 20 warm pairs. All positive exact-answer, Unknown negative-control, restore and stdin-open exit checks passed. Spawn-to-initialize: 94.93–97.98 ms; first definition: 104.87–105.68 ms; subsequent first hover: 5.34–5.85 ms. Per-process warm p95: definition 0.76–0.96 ms, hover 0.71–0.78 ms. Working-set snapshot approximately 38.4 MB (decimal bytes), not a managed-heap or deployment-size measure. Small synthetic workload only; these figures do not establish Unity-project or stage-six performance acceptance.

The first run failed at shutdown because the client sent invalid `exit` params:null. The client now omits absent params except for shutdown; the complete rerun passed. No server production change was made for this harness correction.

The scoped review found only a non-finite timeout acceptance issue. The harness now rejects NaN/infinite/nonpositive timeouts; the parent verified rejection of nan, inf, -inf, 0 and -1 before launching a child. This does not invalidate the default-timeout report. The recorded revision is supplied build metadata, not cryptographic source provenance: the non-RID production DLL was last built during the preceding 586-test run, and source changes through 17e27a3 after that were test-only. Its file hash identifies the exact measured binary.

Current win-x64 Native AOT publish was attempted by the parent and failed in the agent environment: `vswhere.exe` unavailable, malformed linker command, MSB3073 exit 123. No toolchain changes were made; RID restore churn was removed by normal solution restore. Native measurements and current native smoke are **not available** from this attempt; historical native results are not substituted.
