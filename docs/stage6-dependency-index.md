# Stage 6: registered-entry reverse dependency index

`EntryDependencyStore` maintains normalized dependency path -> registered entry edges. `AffectedBy` normalizes its target once, looks up that path, and orders only the affected entries by registration ordinal. Replacement retains an entry's ordinal; removal followed by registration gives it a new ordinal. This defines stable first-registration order without scanning or sorting all registrations. It intentionally does not reproduce runtime dictionary vacant-slot reuse: registering A then B, removing A, and registering C returns B then C. No public LSP publication-order guarantee is introduced.

## Scope and lifecycle

- Edges come only from actual `DependencySnapshot` read paths, both those present at registration and those added afterward. These are actual file read attempts, including failed include-lookup candidates. No inferred dependencies, workspace discovery, or directory expansion are added. Captured directory observations remain freshness inputs, not file-path edges.
- Registration copies the initial read paths, normalizes and deduplicates them with `WorkspaceFileProvider`'s platform path comparer, then replaces the old edges. An internal per-registration path-added observer synchronously indexes subsequent successful read-set additions, including missing files. Lazy compatibility preprocessing can therefore grow a registered read set without re-registration. Repeated reads do not notify again.
- Snapshot observers are subscribed/unsubscribed under the snapshot gate and invoked under that gate after adding the read. The index callback only updates its registration's path set and reverse edges; it acquires no other locks and does not call back into snapshots. Registered reads, registration, replacement, removal, and Clear remain dispatch-pump serialized: this does not make the store safe for concurrent access. Each registration owns its observer, so sharing one snapshot across entries retains all remaining observers when one entry is removed or replaced.
- Normalization and ordinal overflow checks finish before mutation. Replacement removes all old edges and installs the new ones in the dispatch-pump-owned operation. The store is not thread-safe and does not introduce concurrent mutation or an allocation-failure transaction guarantee.
- Replacement, Remove, and Clear unsubscribe obsolete observers; Remove and Clear remove reverse edges as well as registrations. Empty path sets are pruned. Clear also resets ordinal allocation. A checked `long` ordinal guards against wraparound before changing registrations; no rebasing machinery is introduced for an unreachable-in-practice lifetime count.
- Entry identity remains ordinal string identity; file-path identity uses Windows case-insensitive comparison and case-sensitive comparison elsewhere, as before. Path normalization does not resolve symlinks.

## Bounds and unchanged behavior

Index storage is proportional to registered entries (including one observer each) plus their distinct actual path associations. Each new snapshot read updates only entries registered to that snapshot; queries do not scan registrations or dirty snapshots. Existing snapshot capture budgets bound each read set; this is not a new global entry, graph, or byte budget. Lookup examines only the matching reverse set and sorts its results (`k` affected entries), not every registration. No measured speedup is claimed.

`IsCurrent` and `CaptureStale` are unchanged: configuration identity, cancellation, overlays, missing-file creation, deletion, directory observations, and disk content reads retain their existing checks. There is no timestamp-only fast path, content hash, freshness cache, debounce, or general dependency graph.

## Focused validation

`EntryDependencyStoreIndexTests` exercises shared/private/unrelated edges, replacement, removal, Clear, normalized duplicate paths, platform case behavior, missing candidates through creation/deletion/recapture, freshness cancellation, post-registration existing/missing reads, shared-snapshot observer cleanup, and explicit remove/new ordering. Existing `EntryDependencyTests`, `DocumentAnalysisStoreTests`, and `Stage5dDependencyProtocolTests` cover the surrounding dependency and publication lifecycle. This batch does not run the full/editor/corpus/native/performance suites.
