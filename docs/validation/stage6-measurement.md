# Stage 6 coverage audit and reproducible managed measurement

Stage 6 remains **open**. This package adds no production features and does not change `tools/measure_lsp.py` or its historical 5A defaults. Timed synthetic sanity is not benchmark acceptance, a native result, or a Unity-project performance claim.

## Coverage audit at production HEAD 720318d

“Tested” below means concrete existing source coverage, not a claim that those suites were rerun for this tool-only package. Consult the five [reuse](../stage6-analysis-reuse.md), [index](../stage6-dependency-index.md), [watched invalidation](../stage6-watch-invalidation.md), [retention](../stage6-cache-retention.md), and [queued coalescing](../stage6-watched-coalescing.md) contracts.

| Area | Implemented / concrete source | Tested source | Measured here / not claimed |
|---|---|---|---|
| Host/environment identity and reuse | `src/ShaderLab.LanguageServer/Analysis/DocumentAnalysisStore.cs`; `EntryDependencies.cs` fresh attachments | `DocumentAnalysisStoreTests.cs`, `EntryDependencyTests.cs` | Public responses after dependency overlays; no internal parser-count or reuse-speedup measurement |
| Actual read reverse edges including lazy growth | `src/ShaderLab.Workspaces/EntryDependencyStore.cs`, `DependencySnapshot.cs` | `EntryDependencyStoreIndexTests.cs` | Shared fixture dependencies exercised; no graph-size/read-count claim |
| File change/delete/recreate | `EntryDependencyStore.CaptureStaleAffectedBy`, server watched handler | `DependencyProtocolTests.SharedSourceQueriesRefreshAcrossWatchedDependencyDeleteRecreate`; `EntryDependencyTests.SharedDependencyDeletionAndRecreationInvalidateCapturedEntries` | Overlay open/change/close only in driver, not disk-event timing |
| Package metadata/version and directory membership | workspace include resolver and snapshot file/directory observations | `IncludeResolverTests.PackageMetadataOverlaysAndCacheMembershipParticipateInCapture`, `EmbeddedAndLocalPackagesAreVerifiedByName`; `WatchedDependencyInvalidationTests.LiveDirectoryObservationsCoverPackageMembershipAndRespectPathBoundaries` | Not timed; no promise arbitrary package events reach client watcher |
| Watcher registration / external roots | `src/ShaderLab.LanguageServer/Watchers.cs:RegisterWatchers`: one dynamic registration if supported and root exists; string glob `**/*.{shader,hlsl,cginc,cg,compute,json}`, kind 7 | existing `LspServerTests`, watched protocol tests | Glob evaluated under client workspace folders; configured roots outside folders not separately watched. Reconfiguration does not rebuild registration; registration rejection logs saved-file fallback, not reliable external-root delivery |
| Empty/uncertain watched events | watched handler validates atomically; empty/unknown-type/non-file/ambiguous URI falls back to full freshness scan | `WatchedNotificationProtocolTests.cs` | No standardized overflow event or client recovery handshake. Empty changes provides a conservative rescan **if delivered**; cannot claim recovery from undelivered client overflow |
| FIFO, cancellation, stale output | `Protocol/JsonRpcConnection.cs`, existing capture/publication guards | `OrderedDispatchProtocolTests`, `WatchedCoalescingProtocolTests`, `Stage5dDependencyProtocolTests` | Ordered response intervals observed; not cancellation-throughput or background scheduling measurement |
| Queued burst coalescing | `JsonRpcConnection.ProcessQueuedAsync`: adjacent already-admitted legal nonempty notifications only; max 16 originals/32 KiB; fixed 256 KiB scratch; original 64-frame/32 MiB admission and 16 MiB single-frame bounds unchanged | `WatchedCoalescingProtocolTests` (barriers, invalid/empty fallback, retained charging, overflow cancellation) | No timer debounce, no waiting for future input, no background semantic parallelism. Burst blocking not measured by this driver; timer debounce stays unchecked pending measurement/decision |
| Retention / close | `DocumentAnalysisStore`: 64 entries / 16 Mi UTF-16 host units; mandatory open docs/dependency registrations outside budget | `DocumentAnalysisRetentionTests`, `DocumentAnalysisStoreTests` | 80 simultaneous analyzed opens per round, then closes; actual private/working-set observations, **not** internal cache occupancy or whole-heap bound |
| Search root/config changes | existing configure/capture invalidation path | `DependencyProtocolTests.SharedSourceQueriesSwitchSearchRootsOverConfigurationProtocol` | Not timed; no new environment-key/content-addressed cache, incremental parser, or persistent cache |

Source path note: workspace dependency types can be located by their exact class names if organizational folders change; audit is of current code, not a new contractual API.

## Parent fixed-size execution

Independent static review: **OK with notes**. The report-only Git porcelain whitespace note was corrected (`rstrip` line endings instead of `strip`) and a leading unstaged-column regression added; parent **8 pure tests passed**. No production changes were needed.

Parent executed the documented 3-process / 20-hot-sample / 3-warmup / 10-cycle / 80-document command successfully; raw report: `artifacts/stage6/managed-720318d.json`. All feature and diagnostic oracles passed; all three children exited 0. This is a fixed-size synthetic managed measurement, not Builtin/Core acceptance or stable population-tail evidence.

| Metric | Observed across three processes |
|---|---|
| Hot completion p95, 20 samples per process | 0.968–1.125 ms |
| Hot hover p95 | 0.847–0.991 ms |
| Hot definition p95 | 0.935–1.092 ms |
| Spawn → initial publication | 209.05–223.21 ms |
| Open → initial publication | 98.19–99.67 ms |
| Edit → matching-version publication | 3.27–4.26 ms |

After ten 80-document open/query/close rounds, private bytes increased **38.16–43.75 million bytes** from initial observations, with full-run linear slopes **1.63–2.30 million bytes/round**. Values fluctuate with collection, but these observations do **not** establish a plateau or satisfy the sustained-memory-stability gate. Follow up with a longer bounded run and post-warmup trend inspection before diagnosing a leak or declaring stability. Burst blocking and representative Builtin/Core measurements remain outstanding. No timer-debounce decision follows from the hot synthetic timings.

## Execute

From repository root, Python 3 stdlib and installed .NET 10 only:

```text
dotnet build src/ShaderLab.LanguageServer/ShaderLab.LanguageServer.csproj -c Release --no-restore
python -m unittest discover -s tools -p test_measure_stage6.py -v
python tools/measure_stage6.py --help
python tools/measure_stage6.py --output artifacts/stage6/sanity.json --cold-processes 1 --hot-samples 3 --cycles 2
```

After independent tool review, parent-owned fixed-size run (not executed by this worker):

```text
python tools/measure_stage6.py --output artifacts/stage6/managed-720318d.json --cold-processes 3 --hot-samples 20 --warmup 3 --cycles 10 --pressure-documents 80
```

`--server` selects a built managed DLL; `--dotnet` selects launcher. Default server is `src/ShaderLab.LanguageServer/bin/Release/net10.0/ShaderLab.LanguageServer.dll`. No build/publish or historical 5A run occurs implicitly. Finite positive timeout and positive operation counts are mandatory; pressure count must exceed 64. Per-operation watchdog inherited from `measure_lsp.Client` bounds writes and reads; overall work is bounded by explicit counts, not a global runtime limit. Native EXEs are deliberately rejected. Do not substitute the user's historical native executable.

## Oracles and timing definitions

- Reuse only the historical framing/transport and exact definition/hover validators. New fixture inserts an emoji comment before the source use; source-word positions independently encode the prefix as UTF-16. Completion must include exactly one `field` with `float | int` detail. Definition must return two exact `calls.hlsl` field locations; hover must match exact conditional/shared float/int text. Empty/null positive results fail the run; no latency threshold is evaluated for a failed semantic run.
- Each fresh `dotnet DLL` child initializes, opens the host and waits for its actual version-1 diagnostic publication. Record spawn-to-initialize, open-to-publication, spawn-to-open-publication separately. Fresh process is not cold OS disk cache. The diagnostic barrier precedes feature queries, so first feature timing is not cold dependency analysis. First completion/hover/definition are sequential, not independently cold.
- Exclude first sequential features and three warmup rounds by default; retain 20 completion/hover/definition samples per process. Timers stop when response is decoded, before oracle validation. Report milliseconds, raw arrays, median p50, nearest-rank p95 (`ceil(.95*n)-1`); small-count tails are descriptive only. No pooling hot distributions across processes.
- Diagnostic fixture mirrors `Stage5dDependencyProtocolTests` with a real empty include, local missing-field and arity errors after an emoji. Both codes, severity 1, full original UTF-16 token ranges and exact count are checked. `didChange` v7→v8 trailing newline waits for actual matching URI/version-8 publication, not request reply; checks both payloads. This is publication latency, not an arbitrary quiet/stability window or a debounce proof.
- Reopen diagnostic host v7 before dependency rounds. For **each** header didOpen/didChange/didClose, consume a documentSymbol response barrier before sending it and read through another barrier after it. Require exactly one host publication strictly inside that response sequence interval, v7 unchanged, with expected errors→empty→empty→errors. Old notifications cannot satisfy by version alone. Store before/publication/after sequence and publication latency. Header overlay is closed; disk stays empty. These timings include public notification processing/IPC, not private cache instrumentation.
- Each round opens/analyzes 80 unique host URIs simultaneously using the positive definition oracle, then closes all and consumes a response barrier. With 190 UTF-16 units each this pressures entry count, not the 16 Mi-unit weight limit. Only actual opens are counted; no claim that 64 cache entries were inspected. Dependency modifications happen each round. Snapshots are taken after closes; no forced GC, reflection, or managed allocation counters.

## Memory and identity

On Windows, Python ctypes `GetProcessMemoryInfo` queries the actual `Popen` child PID hosting the managed DLL (not parent Python/CLI), using PROCESS_MEMORY_COUNTERS_EX. Private bytes and working-set bytes are distinct raw byte observations. Observer calls occur outside request/publication timings; they can still influence later scheduling/cache behavior. Unsupported platform/API access emits `unsupported`, never zero. Linux /proc support is not implemented. Report initial and all round observations, linear regression slope bytes/round and last-minus-first deltas; do not automatically label a plateau. Bounded growth can reflect JIT, runtime pools, GC reservation or mandatory workspace state. Neither a positive slope nor an apparent plateau alone proves leak/no-leak or measures exact cache heap size.

Reports record UTC, Python/platform/CPU, installed runtime inventory, resolved launcher argv, actual child PID, artifact SHA-256/size, Git HEAD, complete tracked status and source-scoped tracked status (including lockfile changes), plus full status. No `source clean` inference is made. Binary hash does not prove its source provenance: retain the build command/result separately. Fixture file manifests hash exact selected bytes and embed only synthetic text; temp files disappear. Tool and inherited transport manifests identify driver version. No Unity source is copied or redistributed.

## External representative targets: mandatory remaining measurement, not claimed done

This package deliberately calibrates only the synthetic three-feature oracle. Builtin/Core timings remain **not measured**, not an optional-empty pass. Existing `Stage5dIntegrationTests.cs` defines bounded real-header expressions: Builtin `unity_DeltaTime.x`, Core `JenkinsHash(1u)`, with actual header URI and full symbol range checks. Configure the existing external acceptance tests with explicit nonempty roots/header/symbol values (see their environment names and [5D integration](stage5d-integration.md)); record selected root/header manifests, exact versions and environment provenance without copying corpus. Unconfigured tests do not count as external evidence.

A follow-up measurement driver extension must first calibrate those exact imported-symbol hover/definition answers against selected header bytes and expected URI/text, not guess a foreign struct-field completion. Current guarded foreign-entry vetoes may make some full routes unsupported while compatibility queries succeed. Unsupported/empty real-header features must be reported explicitly and excluded from target-threshold evidence, not invented as successful fast answers. Fixed real Builtin/Core roots, valid per-feature oracles and actual measurements remain necessary before representative Stage 6 performance acceptance. This driver has no unverified external-root flags.

Parent must compare reviewed fixed-machine representative samples against plan suggestions (hot completion p95 ≤150 ms, hover/definition ≤100 ms, edit publication ≤500 ms), with cold costs separate. This synthetic sanity does **not** establish those targets. Decisions still open: reliable external-root watcher registration and client overflow/recovery contract; whether measured burst blocking warrants timer debounce; any controlled background scheduler; memory plateau interpretation after sufficient rounds. Correctness gaps take priority over speculative scheduling features.

## Worker execution (sanity only)

Release build succeeded, 0 warnings/errors (5.17 s reported). Seven pure Python tests passed in 0.001 s. One fresh process, 3 hot samples after 3 warmups, 2 rounds ×80 analyzed opens passed; zero server exit. Local `artifacts/stage6/sanity.json` is ignored/untracked evidence, not committed benchmark data.

Observed ms: spawn→initialize 116.49; open→v1 publication 108.56; edit→v8 publication 3.51. Hot p50/p95: completion 0.903/1.091, hover 0.776/0.953, definition 0.814/0.863. Private bytes: 15,282,176 →43,352,064 →58,195,968; working set: 38,858,752 →67,477,504 →82,530,304. Private slope 21,456,896 bytes/round over this tiny initial sample; **no plateau or no-leak conclusion**. Six dependency operations all passed ordered intervals and payload checks. Binary/runtime/dirty status/full raw arrays reside in that JSON. A later metadata-only addition records tool hashes; the initial sanity JSON predates that addition. No heavy suite/editor/corpus/native/historical-5A rerun was performed.
