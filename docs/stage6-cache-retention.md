# Stage 6: bounded host analysis retention

`DocumentAnalysisStore` is dispatch-pump owned. Its public default constructor
retains at most **64 URI entries** and **16 * 1024 * 1024 host UTF-16 code units**
(the sum of `Source.Length`, counting each retained URI once). Both constraints
apply per store. Internal constructors allow deterministic small-budget tests,
including zero-retention operation; there is no new user-facing configuration.

These are conservative, arbitrary cache policy defaults, not measured heap
limits. Host text length is an admission weight/proxy, **not bytes or an estimate
of total object memory**. Parse trees, semantic attachments and dependency graphs
have different amplification factors. This change does not increase or replace
any parser, binder, preprocessing, or query semantic budget.

## Admission and lifetime

A hit promotes the URI to most recently used. A completed miss replaces any old
entry for that URI, then evicts least-recently-used entries until both constraints
are satisfied. Parsing/binding and the final cancellation check happen before any
removal or recency change. Failed/cancelled construction leaves existing entries
alone. Attachment invalidation retains completed host objects and their original
weight; requesting the new view promotes the entry normally.

An analysis too large for cache admission (or any analysis under a zero-entry
budget) is returned complete but uncached. It does not evict unrelated entries.
Cache eviction never mutates an externally held view or abandons an in-flight
result. Same-URI replacement, remove, close, clear, shutdown and exit release
accounting exactly once. No background worker or eviction timer is introduced.

## Server coherence

Store removal synchronously drops optional server capture metadata for that URI.
Capture reuse also requires the exact `DocumentAnalysis` view, not merely the
same text snapshot. Nonadmitted analyses are captured normally but are never
inserted in the optional capture dictionaries. Their dependency snapshot travels
with the local view so diagnostics publication still checks dependency freshness
inside the output gate, alongside document identity and configuration generation.

Mandatory `EntryDependencyStore` registrations intentionally survive cache
eviction. Otherwise changing/opening/closing a dependency or receiving a watched
file event would miss an evicted but still-open actual consumer. Registrations
continue to track lazy dependency reads and are replaced on recapture, removed on
close and cleared on configuration reset/shutdown/exit. These registrations,
open document snapshots, dependency file snapshots and other mandatory workspace
state are **not bounded by this cache policy**. No whole-server memory-bound claim
is made.

## Focused checks

`DocumentAnalysisRetentionTests` checks LRU ordering, weighted eviction, exact
replacement/remove/clear accounting, oversized complete results, zero retention,
held-view stability and cancellation before eviction. `DocumentAnalysisStoreTests`
retains host-base/attachment/cancellation coverage and exercises real protocol
configuration and dependency-overlay refresh with 64, 1 and 0 retained entries,
including three open inputs and same-version host requests. The dependency,
watched invalidation and Stage 5d protocol suites remain focused regression gates.
Full corpus/editor/native/performance gates are deferred; these constants have not
been performance-tuned.
