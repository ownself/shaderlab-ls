# 5D managed dependency lifecycle evidence

Scope: the approved finite `HlslMissingField` / `HlslArgumentCount` closure only. Unknown-name diagnostics remain deferred. This adds no production changes, hooks, header-field diagnostic policy, editor run, or native acceptance claim. Baseline: `04c432b` with parent-owned documentation updates in progress.

## Actual producer and public protocol

`Stage5dDependencyProtocolTests.ForeignDependencyOverlaySuppressesBothRulesAndCloseRestoresUnchangedHost` uses a real temporary directory and an empty `shared.hlsl` on disk. Before the protocol session, `DocumentAnalysis` + `EntryDependencies.Capture` + `WorkspaceFileProvider` + `DiagnosticsProvider.Build` verify that the real entry is Accepted and produces exactly the two host-local error codes. An empty include therefore does not invalidate this fixture's baseline.

The framed JSON-RPC session uses the production connection/server and fixed standard messages, with document-symbol request responses delimiting each publication interval. No fake header provider, injected diagnostic result, production hook, configuration toggle, or host edit is used.

| Action | Host version | Exact host diagnostic array |
|---|---:|---|
| didOpen host, including empty disk header | 7 | Two Error diagnostics: `HlslMissingField`, `HlslArgumentCount` |
| didOpen header overlay: `float external;` | 7 | Empty |
| didChange header overlay v2: `int editedExternal;` | 7 | Empty |
| didClose header overlay, falling back to empty disk | 7 | Same two Error diagnostics with exact original ranges |

There must be exactly four host publications, each in its corresponding response-bounded interval and carrying version 7. First and last arrays contain exactly the two codes, severity 1, and full identifier ranges on zero-based line 4. Their UTF-16 character positions are computed from the literal source line (including the preceding emoji), not UTF-8 bytes. Final assertions verify unchanged host text/version, removed dependency overlay, unchanged empty disk file, no protocol error, and no handler-failed log. The temporary directory is removed in `finally`.

This is **suppression/restoration as foreign dependency context changes**, not diagnosis of fields declared in headers. Both host declarations and erroneous uses remain literal host source. A foreign declaration intentionally suppresses the two-rule transaction under the existing foreign-provenance veto, even when unrelated to those uses. Closing the overlay restores the original host-only proof. The didChange step remains suppressed, so it proves republication at that lifecycle boundary, not a distinct nonempty semantic transition. Existing shared-source query overlay tests separately prove changed header definitions/hover/completion; those are not relabeled semantic diagnostics evidence.

## Cancellation evidence and limit

Existing `OrderedDispatchProtocolTests.WireCancelInterruptsActualHlslAnalysisThenQueuedEditsResolveOnlyVersionThreeWithInputOpen` demonstrates the connection contract: real wire `$/cancelRequest` reaches an active HLSL analysis request while input remains open, before queued edits drain. It is not a cancellation test for this new semantic publication transaction.

Existing `MissingFieldDiagnosticsTests.AggregateBudgetExhaustionDiscardsEarlierConsumerAndCancellationEscapes` and `ArgumentCountDiagnosticsTests.SharedLateConsumerBudgetDropsBothRulesAndCancellationEscapes` / `AggregateBudgetDiscardsFieldsAndStagedArgumentPrefixAndCancellationEscapes` exercise internal mid-work cancellation and cumulative rollback. They do not manufacture a cancellable request id for didChange: notifications do not have request ids. Taken as separate connection and internal-transaction evidence, these support the bounded managed cancellation claim; **wire cancellation of an in-flight new diagnostic publication remains unproved and is not claimed**. No new cancellation hooks were added.

## Targeted execution

```powershell
dotnet test tests/ShaderLab.Tests/ShaderLab.Tests.csproj -c Release --filter 'FullyQualifiedName~Stage5dDependencyProtocolTests|FullyQualifiedName~Stage5dIntegrationTests|FullyQualifiedName~MissingFieldDiagnosticsTests|FullyQualifiedName~ArgumentCountDiagnosticsTests' --logger 'console;verbosity=minimal'
```

Worker result: **88 passed, 0 failed, 0 skipped**, reported test duration **203 ms**. This includes the one new lifecycle test. Optional external-header/corpus integration tests retain their existing unconfigured-return convention; this count is not new external corpus acceptance. No full suite, editor, native build, or performance run was performed. The cancellation wire test is identified from source, not newly rerun by this command. New native/manual gates remain parent/user-owned; see [5D integration](stage5d-integration.md).
