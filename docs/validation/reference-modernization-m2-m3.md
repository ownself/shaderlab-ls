# References modernization M2/M3 checkpoint

Status: conservative incremental implementation, **not RI-05–09 completion or milestone acceptance**. Supervisor approved this narrower checkpoint after inspection: keep bounded whole-inventory freshness verification rather than weaken guards while generation/event recovery remains unfinished. Independent review required.

Public repository and synthetic fixtures only. No commercial projects/reports, editor configuration changes, user LS termination, commits, staging or cleanup of preexisting changes. Predecessor M0/M1 checkpoint and supplied Rider investigation were read. All six preexisting packages.lock.json modifications remain untouched.

## Production behavior

Explicit initialization/configuration opt-in:

```json
{"workspaceIndex":{"roots":["<absolute synthetic root>"],"strategy":"onDemand"}}
```

Omitting strategy or specifying `legacy` preserves existing behavior. Other strategy values/types reject as invalid parameters. This does not change Rename.

`WorkspaceReferenceIndex` delegates the opt-in strategy to `OnDemandReferenceIndex`; existing `textDocument/references`, `shaderlab.referenceStatus`, lifecycle restarts and response-commit validation use that same facade. This is not an unused utility. Existing current-owner references remain preferential; completed on-demand workspace queries supply nonlocal references.

### RI-05 / RI-06 / RI-07 partial

- Background startup uses existing scoped, normalized inventory with exclusions, overlay priority and reparse-point policy. Limits: 4096 entries, 16 Mi UTF-16 inventory characters; scan admission 32768 characters/file and 8192 lexer tokens/file. Discovery does not construct DocumentAnalysis, HLSL AST, preprocess or bind any unopened source.
- HLSL lexer produces name summaries (identifiers, not comments/ordinary strings) and literal include candidates. Existing IncludeResolver supplies relative/project/package/Unity resolution and captures package metadata and missing reads. Reverse edges retain attempted paths, including missing targets; cycle-safe traversal is bounded at 4096 paths.
- Directives with macro operands, define/undef, lexer diagnostics, continuation/escaped path syntax stay Unknown; these consumers and their reverse closure are considered rather than pruned by missing name hits. Conditional literal edges are over-approximations, never semantic facts. Missing includes and incomplete inventory prevent closure.
- Discovery is file-level, not Program/segment summary-level. Shared regions are handled by the existing strict routed builder only when queried, not by a new lightweight Program parser. No per-Program discovery identity or implicit dependency graph is claimed.

### RI-08 / RI-09 partial

- Query starts from queried file/reverse consumers, selects strictly authenticated source declarations, then follows the target's reverse consumer graph. Name summaries can prune known consumers; Unknown consumers are analyzed regardless of name. Different selected original targets reject instead of returning a mixed set.
- Each consumer creates its own actual DocumentAnalysis and guarded preprocess/bind context. Nonlocal results match URI, original declaration span and source content; lexical targets additionally require context/symbol/composition identity. No spelling-only result or potential Definition source is used. Exact deduplicated sites are projected using original snapshots.
- Requests analyze at most 32 file contexts; semantic input/dependency/token/call-site limits reuse strict builder budgets. All new-path workspace results remain Partial with ContextUnprocessed; there is no all-variant or whole-workspace completeness assertion. Budget failures produce coverage gaps, not certified absence.
- Private cache retains completed read-only posting collections and their independently owned parse/binder graphs; nothing mutable is exposed to feature attachments. Eight-context LRU bound; each entry is revalidated against owning file and all captured dependencies before reuse. Separate strategy instances/configuration restarts cannot share semantic state. Response-commit validation rechecks inventory, discovery dependencies and used semantic dependencies, including overlays/missing dependencies. Existing configuration/environment generation and index instance checks remain intact.
- `referenceStatus.rejections` currently carries cumulative semanticBuilds/cacheHits/cacheEvictions/retainedContexts plus queryContexts; timings include queryMs. These are coarse observation fields, not a stable performance API. Startup build/cache counts are directly asserted zero.

## Validation

Added `OnDemandReferenceIndexTests` (8 tests) and `OnDemandReferencesProtocolTests` (1 test). Exact URI/span sets cover transitive shared include consumers, disconnected cycles and unrelated same-name functions, query-from-use, includeDeclaration=false, overload isolation, comments, unsupported continuation paths, macro include/token paste Unknowns, missing dependency creation, overlay close/disk recovery, new consumer discovery freshness, include-search configuration isolation, dependency mutation, cancellation and eight-context LRU eviction. Protocol test enables the real strategy, checks exact URI/start/end ranges, observes warm cache reuse, and mutates dependency at the response-prepared barrier to assert content-modified (-32801).

Commands/results:

- `dotnet test tests/ShaderLab.Tests --no-restore -v minimal`: **2612 passed**, 0 failed, 0 skipped (full Debug suite).
- `dotnet test tests/ShaderLab.Tests --no-restore -c Release --filter FullyQualifiedName~OnDemand -v minimal`: **9 passed**, 0 failed, 0 skipped.
- `git diff --check`: passed; preexisting tools/check_editor_features.cjs newline warning only.
- `git diff --cached --name-only`: empty.

During development a compile error (TextSnapshot required version) was fixed, and an overly strong cache-hit assertion was corrected from four to three: querying a consumer need not revisit the intermediate header. These initial failed runs are not counted as passing evidence. Full Debug was run before the final guarded-exception catch expansion; final Release targeted run includes that expansion.

Deterministic work evidence: shared/transitive fixture discovers seven files with **zero startup semantic builds**, analyzes exactly four relevant contexts on first header query, and builds no additional contexts on the following use query. LRU fixture builds twelve independent contexts, retains eight, evicts four. Protocol fixture reports two builds and at least two cache hits on subsequent status query. These are work-count evidence, not latency/working-set benchmarks or attainment of plan performance targets.

## Outstanding limitations and next work

1. RI-05 Program/segment summaries and profile/implicit-include metadata are not implemented. Shader files are lexically over-approximated; semantics still builds all entries of a selected file. Scanning continuations/escaped include paths conservatively yields Unknown instead of a resolved edge. External dependency files not inventoried cannot be independent query roots.
2. RI-06 graph is immutable per discovery transaction. Watchers, document edits and configuration changes use existing full index restart, not incremental reverse-closure updates. Deletion/rename safety follows full inventory validation, but dedicated new-strategy rename/delete event protocol tests remain outstanding.
3. RI-09 discovery generation is the existing inventory/instance identity, not a new event-verified graph generation. **Every query and response commit still performs bounded whole-inventory IO**, plus discovery dependency validation. Missing watcher events cannot silently yield Complete or stale results, but return Stale until normal restart/rescan; automatic missed-event recovery is not implemented. Cache reuse does not survive restarts; unrelated edits therefore discard all cache entries. Incremental cache preservation is not claimed.
4. Cache key is owning file within one configuration-owned index instance, with whole-file/dependency equality guards; not independent per-Program/profile/dependency-fingerprint keys. Read-only encapsulation is relied on for cached semantic graphs; underlying existing semantic classes are not redesigned as deeply immutable public models. Eight entries plus per-entry budgets bounds retention, but aggregate retained bytes/AST units are not measured. Current query can retain up to 32 contexts until next query even when eight remain cached.
5. Unknown consumers can force broad query work. Excess candidate contexts produce Partial budget gaps. No dedicated wall-clock budget or scheduler/preemption redesign; large synchronous parser steps and whole-inventory checks can still delay interactions. No cold-process/large-workspace memory/latency benchmark or commercial acceptance.
6. Existing strict binder limitations (macro-generated origins, members, unknown conditions, generic overload ranking, ambiguous shared local ownership) remain conservative. No unsupported/untested task is checked off in the plan. New-path config-at-commit/cancellation-at-commit and event-loss barrier matrix still needs expansion beyond existing full-suite guards and new direct configuration isolation/dependency barrier tests.

No newly discovered major architectural blocker prevents this conservative opt-in checkpoint. The unfinished generation/per-Program work prevents claiming the requested full M2/M3 architecture complete. Recommended next step: independent review of source-target matching and cache/response freshness, then implement Program-aware summaries and event-validated discovery generation with targeted invalidation before relaxing any inventory IO or Complete gates.
