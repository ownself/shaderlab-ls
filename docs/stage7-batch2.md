# Stage 7 batch 2: serialized optional build and unopened local reference path

This is an incremental implementation, not final stage7 scope acceptance. No public references capability or completeness claim is advertised.

## Explicit configuration

Opt in via `shaderlab.workspaceIndex` (also accepted in initializationOptions under the existing optional `shaderlab` wrapper):

```json
{"workspaceIndex":{"roots":["D:/Project/Assets"],"excludedSubtrees":["D:/Project/Assets/Generated"],"editableRoots":["D:/Project/Assets"]}}
```

Paths are absolute directories, normalized/deduplicated by the existing scope contract. Exclusions dominate. Editable roots cannot expand included scope; omitted editableRoots means navigation-only. No Unity engine/package locations are inferred or made editable. Explicit null disables and retires state. Omitted workspaceIndex retains configuration during unrelated updates; initial absence disables. Invalid configuration retains previous settings atomically. Roots need not exist at configuration time: inaccessible/missing roots fail optional building with gaps, not the session.

## Ownership and scheduling

The supervisor explicitly approved a dispatch-owned single idle-step slot. JsonRpcConnection prioritizes already admitted wire frames before each optional synchronous step; frame reader, cancellation ingestion and original FIFO/accounting remain intact. No semantic parallel tasks, timers, polling loops or self-await are added. Slot replacement cancels/retires the previous transaction; shutdown/exit retire index state. Connection termination retires the slot. A busy wire stream may starve indexing indefinitely; queries remain incomplete rather than moving index work ahead of admitted requests. Optional-step errors retire the index rather than failing mandatory work; session cancellation propagates.

Index construction yields every 32 enumerated directory entries (including excluded entries), between directories, overlays, files and freshness checks. It limits 4096 entries, 16Mi cumulative source characters, 32Ki UTF-16 per source, and 2048 tokens before standalone parse/bind. Files rejected by these index-specific bounds record BudgetExceeded, never a clipped complete result. Native filesystem individual calls remain synchronous and are not interruptible mid-system-call. Directory enumerators are disposed on retirement. Reparse points are not followed, record Unsupported, and their attributes participate in staged verification; target identity is still not certified.

`SourceDocument` now separates immutable analysis input from `OpenDocument`. Disk sources feed DocumentAnalysis through actual WorkspaceFile snapshots without entering DocumentStore. Open overlays, including new paths absent from disk, participate in the inventory and exact snapshot freshness. Existing open analysis APIs remain compatible. Lifecycle restarts happen after accepted open/change/close, configuration, watched-file notifications, and explicit dependency rescan.

## Actual query path and supported subset

The new internal `LspServer.QueryIndexedReferences` uses the optional coordinator's real retained parse/binder declaration and use postings. It never waits for unfinished idle work. Initially it confirms only directive-free, parse-diagnostic-free standalone `.hlsl`/`.hlsli` local variables and parameters. Symbol keys are actual `HlslSymbol` references owned by a specific source analysis, not text or physical-header identity. Lexical shadowing is inherited from binder bindings; only singleton bindings become postings. Declarations are independently filtered by includeDeclaration. Unknown/unbound and unsupported files preserve gaps, while unrelated gaps do not suppress valid local partial references.

All current query results explicitly retain DiscoveryIncomplete/ContextUnprocessed. Shader Programs, includes, macros, fields, globals, overloads and cross-file symbols are NOT confirmed by this local path. Other shader source extensions are inventoried but marked Unsupported. This is not final stage7 support, nor a semantic consumer-discovery proof. The route validates its exact source and overlay membership before returning results; watched events/rescan govern full-directory lifecycle. Silent external new files after commit cannot create a completeness claim because none is made. Engine/package navigation results carry no edit authorization.

## Evidence

Release build: zero warnings/errors. Nine NEW focused tests in WorkspaceReferenceIndexTests and IdleIndexDispatchTests pass, zero failures/skips. Cases include unopened binder/shadowing, overlay-only exact version freshness and default navigation-only, unsupported macro plus oversized source without suppressing a valid partial result, move/delete/new overlay/close, dense token/cancel bounds, editable-scope rejection, real configured LspServer idle build/disable, scheduler admitted-request priority and replacement/failure recovery, and session cancellation retirement. Build and new-test filter only; no full regressions/editor/native/perf/independent review. Prior batch tests were not rerun in this batch. No commit/staging; user lockfiles/artifacts and parent plan untouched.

## Required next batch

1. Integrate routed Shader Program/include analysis and bounded provenance-preserving semantic confirmation. Prove unopened consumer -> actual shared declaration use, keep dual Programs/compositions/environments distinct, and do not enumerate imaginary macro environments. Existing local path is not a substitute.
2. Replace always-incomplete global status with a checked per-query relevant-context assessment only once source/program/include inventory and missing-context outcomes exist. Add log/progress/UI status contract separately from standard Location arrays, then expose `textDocument/references`.
3. Add precise retained-source/analysis accounting, optional-step cancellation on long token/binder inputs at the remaining inner loops as warranted, and integrated race tests across config/move/delete/reparse replacement and source updates. Individual directory/file IO is synchronous; no hard time-bound claim.
4. Consolidate the original synchronous WorkspaceIndexInventoryStore foundation with the incremental coordinator before declaring one authoritative workspace-generation implementation. Currently the new runtime coordinator owns its own replacement lifetime; original foundation remains separate and is not used by the server.
5. Required independent review and integrated full regression gate, specifically scrutiny of new dispatch-loop termination/wakeup semantics and SourceDocument public type generalization.
