# Stage7 integrated review fixes

Both initial reviews blocked acceptance. This revision addresses their concrete findings; re-review remains required.

- Malformed-frame process regression: preserve original input failure when idle dispatcher cancellation is awaited during cleanup. Real malformed standalone child now exits 1, empty stdout, expected transport-error stderr; original test unchanged.
- Coverage P1: complete coverage now uses a positive syntax-node universe rather than only excluding call/member/index expressions. All raw Annotation/Attribute, unknown/directive, struct/cbuffer shells and generic type argument syntax veto Complete. Structural member compositions are explicitly audited and their not-yet-indexed references set Unsupported. Thus normal and struct field array extents, attribute arguments, and literal array annotations cannot silently certify a complete empty result. Known direct references remain Partial. This deliberately conservative gate awaits real binding for opaque syntax; it does not invent references.
- Transaction P1: both inventory and reference Step methods check initial cancellation inside the disposal-protected try. A canceled staged index cannot resume/publish with a fresh token; canceled inventory advancement throws ObjectDisposedException.
- Retention P1: expected build failure preserves gaps and calls common Dispose, releasing files and routed dependency snapshots as well as postings. Staged Source/SourceCount are cleared.
- Freshness P2: routed query performs one authoritative inventory membership/content pass plus dependency checks, not three source passes. The separate response-commit pass remains.

New/strengthened tests cover nonliteral normal/struct array extents, attribute argument and literal array conservatism, already-canceled step after suspension with attempted resumption, mutation after staging real routed dependencies, empty Source after failure, and existing malformed process stdout/exit assertions.

Final focused Release gate: 45 passed, 0 failed/skipped; build 0 warnings/errors. No full suite rerun, no assertion weakening, no parent plan/personal artifact changes. Re-review scope: JsonRpcConnection.RunAsync finalization, WorkspaceInventoryTransaction.Step, WorkspaceReferenceIndex.Step/QueryRouted/Dispose, RoutedReferencePostings.HasClosedReferenceSyntax and member inspection, and associated tests.
