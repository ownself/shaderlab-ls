# References modernization M0/M1 checkpoint

Status: partial implementation, not milestone acceptance. Public repository and synthetic fixtures only; no commercial project/report access, editor configuration changes, user process termination, commits or staged files.

## Production changes

- RI-01: existing `shaderlab.referenceStatus` retains its result shape and adds structured `timingsMs`/`rejections`. Guarded postings measure preprocessing, structure+binding, and posting production. The legacy index also accumulates inventory and commit freshness timings. Current-document queries additionally measure selection, projection and freshness. No source bodies are logged. Counters currently identify coverage-gap classes, not individual binder rejection predicates; structure and binding are combined, not independent stages.
- RI-03: opened file documents query request-owned guarded postings without workspace discovery. Parameter and non-root variable targets require one actual selected posting; results match context, symbol object and composition object, never spelling. includeDeclaration, lexical shadowing and original UTF-16 projection are covered. Current-owner results supersede the index, including while the index builds. Unsupported targets preserve disabled/building behavior when indexing is unavailable. Response commit revalidates document identity, dependencies, environment/configuration and cancellation. Rename is unchanged.
- RI-04: when indexing is unavailable, supported current-Program functions can return strictly bound calls. Function results are always Partial because external consumers were not discovered. Completed legacy workspace function queries remain on their existing path. Shared declarations selected through multiple Programs are rejected rather than merged. No Written* or potential-navigation source participates.

## Evidence

New suites: `CurrentDocumentReferencesTests` (9 cases including benchmark), `CurrentReferencesProtocolTests` (1 protocol lifecycle case). Exact tests compare URI/span and deduplicated sets; protocol tests verify both start/end line/UTF-16 columns. Fixtures cover parameter declaration/use, nested shadowing, other functions, other Passes, overload isolation, conditional/macro/missing include rejection, shared multi-Program owner rejection, dependency mutation, cancellation, edit, close/reopen and stale response commit.

Commands:

```sh
dotnet test tests/ShaderLab.Tests --no-restore -v minimal
dotnet test tests/ShaderLab.Tests --no-restore -c Release --filter FullyQualifiedName~CurrentDocumentReferencesTests --logger 'console;verbosity=detailed'
git diff --check
git diff --cached --name-only
```

Final Debug suite: 2603 passed, 0 failed, 0 skipped. Release targeted suite: 9 passed. Diff check passed (existing tools file emits LF/CRLF warning). Staged file list empty. Six preexisting packages.lock.json modifications and all other preexisting changes preserved.

RI-02 harness is an executable synthetic test: warm JIT/parser once, rebuild fresh semantic context 30 times, assert result count, output wall P50/P95/max and process peak/end working set plus runtime/OS/logical CPU. One measured Release run: n=30, P50 0.269ms, P95 0.318ms, max 0.327ms; end working set 102268928 bytes, peak 102273024 bytes; .NET 10.0.14, Windows 10.0.19045, 32 logical CPUs. This is a tiny in-process cold-semantic fixture, not end-to-end LSP or cold-process performance. Memory includes test-host overhead; no P99 claim.

## Remaining acceptance / blockers

- RI-01 not fully accepted: no commercial billboard anchors/hashes or explanation of that specific empty result; no measured large-workspace delay attribution. Existing coarse gap categories do not yet explain each strict binder refusal. Observability toggle equivalence is not independently tested.
- RI-02 not fully accepted: no isolated cold-process/hot-query/edit/dependency benchmark matrix, timeout/cancellation rates, interaction probe or first-result/coverage-completion timings. No fixed hardware identity/build hash and no realistic synthetic scale run. The microbenchmark cannot validate the plan's latency/memory targets.
- RI-03 not fully accepted: current query still constructs all entries in the current document (within existing conservative budgets), not just the selected owner. Missing includes or unrelated unsupported syntax may prevent otherwise useful local results/Complete. Configuration/dependency mutation at commit and cancellation at commit need dedicated new-path protocol barriers; existing full suite remains green but is not a substitute for those tests. Declaration-order and same-line supplementary-character tests should be strengthened.
- RI-04 not fully accepted: no generic overload ranking, macro-origin references, member compositions or unknown-condition closure. Single-consumer shared-region success needs an explicit golden test. Shared multi-owner queries intentionally reject. Conservative syntax closure currently treats call syntax as unsupported for completeness even where strict call binding can yield sites. No external-consumer discovery is added.
- Architecture remains synchronous/request-owned with no semantic cache. Work per request is bounded by existing guarded token/dependency limits, but no scheduling/interactive latency improvement is claimed. Inventory/freshness IO in legacy queries remains unchanged; M2+ is untouched.

Only narrowly evidenced plan subitems were checked. Recommend independent review of strict target ownership and commit guards, then finish missing M0/M1 evidence before advancing milestones.
