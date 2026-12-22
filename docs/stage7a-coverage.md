# Stage 7A — coverage foundation (first slice)

This slice introduces `IndexCoverageSnapshot` in Workspaces. It is a contract building block, **not an index, scanner, references provider, or rename authorization**. No existing feature route uses it yet.

## Identity and freshness

A snapshot owns opaque generation, scope, and configuration tokens. Equality is reference identity. The future owner must replace scope tokens for any root/exclusion change, configuration tokens for semantic settings changes, and generation tokens for inventory updates. There is no content-hash aliasing or path-based context equivalence.

A context identity consists of actual entry, Program, include composition, and semantic environment owners. All four compare by reference. Producers must pass canonical owners: manufacturing new objects per query is not a valid identity implementation. An inventory rejects duplicate context identities and copies its input. Different Programs or environments remain distinct even when they ultimately produce the same source location.

Dependency freshness is checked at assessment time, not frozen in a scan-completed Boolean. Cancellation propagates, including cancellation during the last freshness check. Dependency exceptions propagate; callers must fail closed, not publish partial results or rename edits. Freshness callbacks must obey the session's serialized ownership and cancellation contracts. There is no background task or mutable global registry here.

## Coverage and gaps

`DiscoveryComplete` means enumeration of the **agreed scope and its actual consumers** is complete, not merely that currently open files were analyzed. No current producer asserts this flag. No contexts cannot certify a queried symbol's closure. Contexts explicitly record unprocessed, unsupported, budget-exceeded, or unknown-dependency gaps; assessment also detects stale dependencies, generation, scope and configuration.

The initial assessment is conservative over the whole inventory. It does not yet compute a symbol's relevance closure. A gap in any context therefore blocks closure even if a future proof might show it irrelevant. A gap-free assessment is necessary but **not sufficient** for rename: exact symbol binding, editable provenance, complete reference closure, collision checks and versioned edit validation are separate, unimplemented requirements.

Location deduplication has no input to this assessment. A single displayed location can represent multiple consumers, and deduplicating it cannot discharge an unprocessed consumer.

## Evidence and next slice

`IndexCoverageTests`: 12 focused Release cases passed in the parent session. These are contract unit tests using explicit opaque owners and freshness callbacks; they do **not** constitute real parsed shared-header integration or scanner coverage. They cover separate Program/environment identities, unseen consumer discovery, duplicate context rejection, generation/configuration/scope mismatch, late dependency changes, gap outcomes, copied inputs, cancellation and dependency failures.

Remaining 7A work: concrete immutable root/exclusion and generation owners; canonical identity adapters from actual analysis entry/Program/composition/environment; loaded versus agreed-workspace query coverage reporting; real shared-header two-Program, unopened consumer, unknown include and stale-generation integration. Public LSP Location arrays remain unchanged. Status reporting must be separately specified before a references endpoint is advertised. No claim of completion of 7A or 7B.
