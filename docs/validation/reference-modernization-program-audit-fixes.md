# Route A audit corrections — final checkpoint

Status: three actionable P1 findings corrected with regressions; **independent reviewer gate remains required**. M0–M4 remain partial/unaccepted; M5 persistence remains deferred. No task-wide RI completion is asserted. Public repository and generated synthetic fixtures only. No commercial/private reports, personal configuration or user LS processes accessed. Preexisting work including six packages.lock.json changes preserved; no staging or commits.

## Corrections and exact regressions

1. **Opened multi-Pass production path (RI-03/04/08):** ReferenceResponse now supplies host-only ShaderLab analysis to CurrentDocumentReferences. The latter selects the containing Program before guarded preprocessing/structural binding; shared-region queries still inspect all actual owners and retain ambiguous local rejection. Current-owner override is preserved. The actual protocol fixture opens a two-Pass shader, queries a parameter (local override) and a function (workspace answer), asserts exact sites and observes zero eagerly parsed embedded analyses and one guarded structure/binding operation in each fallback. This measures fallback work separately from index cache builds. Plain HLSL host analysis remains eager; this change does not claim to eliminate that work.
2. **Conditional independent-header selection (RI-08/09):** the one active aggregate retains its authenticated selection posting, not a name. Repeated selection compares it with any newly resolved targets using existing original URI/span/text identity and ambiguity rejection. Its original consumer dependencies are retained with the aggregate. A conditional `ENABLED` header cannot select standalone but an actual defining consumer can; ten identical queries each assert the exact declaration/call set. Aggregate clear/refresh/dispose also drops selection evidence. Retaining one posting can retain its semantic graph beyond the eight-entry LRU; this is bounded by one active selection, not byte-exact AST accounting.
3. **Same-request LRU eviction dependencies (RI-09):** successfully analyzed contexts are recorded with their Program keys in the response, independent of the LRU. Aggregate processed-program and dependency evidence comes directly from these response records. A 13-context request evicts at least five entries, including an early consumer using a macro-selected include outside inventory. After another query clears transient contexts, mutating that external dependency fails IsCurrent and returns Stale rather than projecting retained output. The fixture also asserts exact 13-site sets across thirty further queries, not merely nonempty/union output.

No name/potential-navigation proof, freshness bypass, completeness relaxation, Rename change, default strategy change or budget increase was introduced in these audit fixes.

## Controlled synthetic work samples (Release)

These are deterministic work-count measurements, **not latency acceptance**:

- Thirty unrelated-file edit/refresh/query cycles: exact header+consumer set every cycle; **zero new semantic builds**, 62 cumulative cache hits after the initial reuse probe and 30 cycles. Subsequent header dependency edit still rebuilds exactly header+consumer.
- Thirty repeated aggregate queries after thirteen contexts were processed: exact thirteen sites every sample, **zero new builds**, eight retained LRU contexts. External dependency mutation then rejects freshness.
- Conditional independent-header repetition: n=10 exact two-site answers; total builds=2, hits=9.
- Retained long-consumer exact sets pass for 50/200/700 declarations. Single Release observations query/context-max ms: 3.936/2.626, 14.344/12.774, 40.364/38.844 respectively. Different execution order/JIT and n=1 prohibit percentile, speedup or latency-target claims.

## Reproduced validation

Final source/test state:

- `dotnet test ShaderLab.sln --no-restore -v minimal`: **2630 passed, 0 failed, 0 skipped**.
- `dotnet test tests/ShaderLab.Tests -c Release --no-restore --filter 'FullyQualifiedName~CurrentReferences|FullyQualifiedName~CurrentDocumentReferences|FullyQualifiedName~OnDemand' --logger 'console;verbosity=detailed'`: **37 passed**.
- `dotnet publish src/ShaderLab.LanguageServer -c Release -r win-x64 --no-restore -p:PublishAot=true -o artifacts/reference-program-audit-aot-20260712 -v minimal`: succeeded, native code generated into a new directory; active publish untouched.
- `node tools/test_reference_review_aot.cjs artifacts/reference-program-audit-aot-20260712/ShaderLab.LanguageServer.exe`: exact two local URI/ranges passed, owned child shut down. Smoke script accepts an explicit executable argument now; default preserved. This is a narrow native smoke, not the full Route A matrix under AOT.
- `nvim --headless -u NONE -l tools/test_neovim_index_progress.lua`: passed synthetic handler stub; handler itself unchanged in this increment. Not real-client acceptance.
- `git diff --check`: passed, newline conversion warnings only. `git diff --cached --name-only`: empty.

Ignored local logs: artifacts/route-a-audit-{full,release,publish,focused}.log. Initial test-edit runs failed compilation because generated escape sequences became literal newlines, then an absolute external include fixture was rejected by the existing relative-path resolver. Fixture corrected to configured external search directory plus macro-selected basename; no production include guarantee weakened. Final runs above supersede exploratory failures.

## Remaining gates

No major architecture blocker prevents these three narrow corrections. Full milestone acceptance still requires event-addressed graph patching, targeted sibling invalidation, replacement of conservative full-inventory/dependency IO with equally sound generation tracking, expanded watcher/configuration/cancellation-at-output protocol matrix, real-client and commercial evidence, cold/hot/edit lifecycle latency samples and peak/retained-memory accounting. Dependency snapshots/read sets retain source texts; eight LRU entries is not a small global memory promise. One active target aggregate is not durable multi-query coverage. Synchronous seconds-long work/preemption and 100ms goals are deferred per authorized Route A priority, not solved; cancellation, bounded work, Partial states and commit freshness guards remain mandatory. RI-01–13 task-wide boxes remain open. Independent review should specifically inspect retained selection/dependency lifetime and production fallback selection before accepting this increment.
