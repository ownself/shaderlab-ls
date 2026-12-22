# Stage 7 batch 1 — explicit scope and inventory foundation

This is not stage 7 completion and does not advertise references or rename.

## Implemented contract

- `WorkspaceIndexScope` copies, normalizes and deduplicates absolute roots and absolute excluded subtrees. Path boundary matching uses the existing platform path comparer. No implicit Unity/package/cache exclusions or glob syntax are invented. Required package sources must be explicitly included by the later configuration adapter.
- `WorkspaceIndexInventoryStore` is a serialized, explicit-rebuild owner. A complete successful rebuild alone publishes a new generation. Cancellation, inaccessible/missing roots, character or enumeration budgets, and changed captured sources throw without publishing a partial inventory. An explicit invalidation clears current inventory and rotates the generation. Configuration/scope replacement invalidates it as well.
- Enumeration includes `.shader`, `.hlsl`, `.hlsli`, `.cginc`, `.compute`, deduplicates overlapping roots, and retains immutable actual `WorkspaceFile`/UTF-16 `TextSnapshot` objects. Existing disk files use open overlays when available. It does not mutate the open-document store or run semantic analysis. Reparse entries are skipped and make `EnumerationComplete` false.
- Directory membership and source contents are captured and rechecked using `DependencySnapshot`. Additions/deletions of unopened consumers therefore stale the inventory, not just modifications of known files. Enumeration and file/character accounting are bounded independently of mandatory interactive analysis.
- Inventory coverage always has `DiscoveryComplete=false`: filesystem enumeration is not discovery of actual semantic consumers. Loaded-only coverage and agreed-workspace coverage are not conflated.
- `AnalysisIndexCoverage` accepts the actual analysis and its matching `EntryDependencies`, uses retained open entry, syntax Program, routed composition, and include configuration owners. Repeated adaptation is identity-stable. Shared physical headers in different Programs are not combined. Unsupported/incomplete, dependency failure and budget states remain gaps; all routes additionally remain `ContextUnprocessed` until semantic reference confirmation is implemented. Dynamic freshness calls the authoritative entry callback and dependency read set.

## Evidence

New `WorkspaceIndexInventoryTests`: six focused tests pass in Release. They exercise unopened disk discovery, excluded-subtree boundaries, later file creation invalidation, overlay snapshot identity/version change, cancellation/budget transactional publication, configuration/generation changes, actual missing-include gaps, and real shared-header dual-Program routed identities with dependency modification. The dual-Program test opens the discovered shader for current analysis APIs; it is **not** an end-to-end unopened semantic consumer test.

`dotnet build -c Release --no-restore`: success, zero warnings/errors. `dotnet test tests/ShaderLab.Tests/ShaderLab.Tests.csproj -c Release --no-build --filter FullyQualifiedName~WorkspaceIndexInventoryTests`: six passed. Initial build caught a missing required test `IncludeConfiguration` root argument, fixed before successful validation. `git diff --check`: passed (line-ending notice only). Full regressions/editor/performance/native and independent review deferred to integrated gate as requested.

## Remaining integration seams and risks

1. Map initialize/workspaceFolders and agreed configuration into explicit roots/exclusions; decide defaults and treatment of outside-root dependencies, generated sources, unsaved/nonexistent disk entries, and reparse roots. Current inventory enumerates disk membership, not overlay-only new paths. Directory metadata/reparse-target retargeting is not a captured freshness identity. Explicit notifications/rebuild remain required; no watcher/polling integration is added.
2. Connect inventory lifetime to serialized FIFO invalidation/configuration/rescan ownership. Existing interactive analysis is untouched. A failed rebuild retains the old snapshot, whose freshness must still be checked; it is never automatically declared current because rebuilding failed.
3. Provide disk-entry semantic analysis without fake open documents, and staged per-entry admission/retention. The adapter requires actual completed routed analyses; absent/unrouted entries must be represented by the future coordinator as gaps rather than silently omitted. No source token/postings index has been added yet.
4. Build bounded declaration/include/potential-reference postings with immutable source spans and source-context provenance. Perform lexical-hiding-aware semantic identity confirmation; no text hit may become a definite reference. Do not coalesce contexts by location/path or infer all macro configurations.
5. Define loaded/agreed-scope status reporting separately from standard LSP `Location[]`, then add the references endpoint and closure tests. No UI/status schema or LSP capability is introduced here.
6. Add end-to-end unopened semantic consumers, overlapping/composed environments, budget/failure reporting and source/version races at the query/publication boundary. Independent review and integrated regression gate are still required.

All pre-existing six lockfile changes, personal config, `.unipi/`, scripts and caches were left untouched. No staged files or commit.
