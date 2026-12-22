# Stage 6 first slice: host analysis reuse

This slice removes repeated host parser/binder construction on dependency and configuration refresh. It is a bounded allocation/work reuse change, **not a measured latency improvement**. Cold/hot request baselines, memory stability measurements and broader performance gates remain future work.

## Ownership and validity

`DocumentAnalysisStore` retains one completed host base and at most one current attachment view per URI. Reuse requires the exact immutable `OpenDocument` reference, exact `TextSnapshot` reference and ordinal `LanguageId` identity. Equal text, version, path or URI alone is not validity evidence. A different document wrapper is conservatively a miss even if its snapshot were identical. Normal workspace edits create a new snapshot and wrapper and therefore parse/bind again.

The private host base is never returned for capture mutation. `CreateFreshView` shares only completed host results: ShaderLab parse, HLSL parse and binding, embedded analyses and entry plans. Syntax collections and entry plans are read-only; semantic symbol/type setters are internal construction operations in the binder, not dependency capture operations. `EntryDependencies.Capture` reads these host objects and constructs separate routed/guarded/composed analyses. Host source ownership and nested declaration identities remain unchanged.

Every fresh view has new `Composed`, `RoutedEntries` and `GuardedEntries` collections and null `Guarded`/`GuardedConditions`. No routed lazy compatibility cache, presence-condition instance, recovery attachment or optional semantic index is copied. Existing `GuardedView` and `CompatibilityView` behavior remains unchanged. Repeated ordinary queries against a current capture still receive the identical view.

## Invalidation and lifecycle

- Dependency staleness: invalidate the attachment view, keep the completed host base, recapture the environment.
- Configuration changes (including disabling includes): invalidate all views and capture metadata, retain host bases. Disabled includes return clean base-only views rather than stale routed results.
- Capture failure/cancellation: discard the view and capture metadata; a completed base may remain. Retry receives a new view.
- Cancellation during host parsing/binding: no incomplete base is inserted. Already-cancelled tokens throw even on cache hits.
- `didClose`: remove the entire URI entry. `shutdown` and `exit`: clear all analysis entries and dependency metadata.

The serialized dispatch ownership model is unchanged. This is not an environment semantic cache, global content cache, filesystem timestamp shortcut, background scheduler or new query budget. Existing source/projection provenance and public feature support are unchanged.

## Focused evidence

`DocumentAnalysisStoreTests` checks real object-reference reuse, fresh mutable collections and real routed/guarded condition identities, ShaderLab field/arity diagnostics after recapture, equal-text new snapshots, language reopen, full remove/clear, cache-hit cancellation, cancelled base construction and cancelled capture retry. A real protocol test verifies float → int overlay semantics, includes disabled → enabled, and dependency close restoring float while parser/binder callbacks count only actual host and dependency construction.

Selected dependency/configuration protocol tests and `Stage5dDependencyProtocolTests` retain actual header URI/range and diagnostic refresh assertions. The actual wire-cancellation test retains its production binder cancellation and version-order assertions. Full regression, editor, external corpus, native publication and performance measurement are deliberately deferred for the parent integration gate.
