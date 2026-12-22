# Stage7 batch3: real cross-consumer references (unreviewed)

## Runtime contract

`WorkspaceInventoryTransaction` is now the shared source enumeration, generation and freshness owner. Both explicit synchronous `WorkspaceIndexInventoryStore.Rebuild` and incremental runtime reference building drain this same transaction; the runtime never calls synchronous Rebuild. It includes overlays absent from disk, yields directory enumeration in 32-entry slices, bounds total inventory and retains source snapshots. The old wrapper no longer has a separate scanner. Semantic publication requires the inventory to finish and retains its generation. Old synchronous wrapper assertions are unchanged and pass.

With explicit include configuration, runtime builds real guarded entry contexts from actual Shader Program segment plans or standalone HLSL. Every posting retains context identity, actual binder symbol/composition, exact original source declaration and use. Each use is independently confirmed by `GuardedLookup`; singleton target plus proven active condition is required. Unknown SAT outcomes are not true/false. Macro-generated/multipart locations are rejected. Query joins independently confirmed target source locations without interning or merging semantic symbols across Programs. Locals require the same context, symbol and composition. Physical source deduplication is only output projection.

Cross-file tests now demonstrate two unopened Shader consumers referencing one shared header declaration; unrelated same-name declaration and local shadow are excluded. A real two-Program Shader with `#define FIRST` and `#undef FIRST` selects different header declarations. Missing include remains an UnknownDependency gap while other confirmed references survive. Relative includes outside scan roots participate as dependencies/navigation but are not treated as editable or as additional workspace consumers.

## Standard protocol and status

`textDocument/references` returns ordinary LSP `Location[]`; context.includeDeclaration is validated and respected. The endpoint never waits on an unfinished idle index. Initial capability referencesProvider is true only when workspaceIndex is configured at initialization. Dynamic enable after initialization requires the client to initiate requests explicitly or restart for updated capability discovery; no dynamic capability registration is added. Disabled/pending index returns an empty list with incomplete status, not a complete zero-reference claim.

Each query emits a separate existing log-writer line (unless logLevel=off): `Workspace references: scope=agreed; state=partial; gaps=...; locations=N`. No completeness fields are attached to Locations. All results currently remain explicitly partial: discovery/context closure is not certified. No rename authorization.

References capture a request-scoped output validator. It is consumed/cleared on success/error/cancel/notification paths and runs inside the output gate before bytes are written. Changed generation/source/dependencies produce one -32801 Content modified response; request cancellation still wins with -32800. Callback exceptions fail closed. Disk validation is not an atomic filesystem snapshot: modification after the final check remains a filesystem TOCTOU limitation.

## Finite support and limits

Existing 32Ki/source, 2048-token preflight, 4096 inventory entries and 16Mi inventory characters remain. Routed dependency captures are limited to 64 files/32Ki characters per entry, cumulative dependency characters 16Mi, structural parse 2048 tokens, 512 checked use bindings per source, 32768 routed postings, and query join 100000 comparisons. Routed transaction budget exhaustion discards all staged postings; no clipped successful prefix. Individual too-large source admission remains a gap allowing unrelated partial results, consistent with the previous batch test. Individual filesystem calls remain synchronous. A source-sized routed build is bounded by these caps but does not yet yield within one Program's semantic analysis.

Not certified: overloaded/ambiguous targets, unknown-active conditional references, macro-generated source, general fields/computed expressions, complete whole-workspace closure, editable crossfile rename. Unsupported member/call shapes keep gaps. Root/scope excludes unrelated consumers and does not infer Unity macro variants. Retained total inventory/source accounting is bounded; the initial source provider's 4Mi per-file read limit still rejects even larger files rather than indexing them partially.

## Validation

Final Release build: zero warnings/errors. Targeted 19 tests passed: 3 new crossfile tests, 1 new response commit guard test, 1 updated protocol-path test and existing inventory/local/scheduler tests (no assertions weakened). Initial build namespace and xUnit analyzer errors were fixed; extraction initially broke oversized source partial behavior, fixed by separate bounded inventory reading; first external include test used absolute include syntax unsupported by the existing resolver, corrected to real supported relative include syntax. No full suite, independent review, editor, performance or native validation.

## Remaining gate work

Independent review is still required, especially cross-context original-target matching, guarded certainty gates, bounded query revalidation and output-validator lifecycle. Add stronger protocol-level crossfile fixtures (current crossfile tests use real runtime index directly, protocol test is standalone), gated cancellation/non-session callback failure tests, race tests during inventory finalization, per-entry gap/status detail and full agreed-scope closure reasoning. Review whether always-partial is acceptable for the intended stage7 completion contract; current implementation deliberately does not claim completion. The parent owns final stage7 acceptance and integrated regressions.
