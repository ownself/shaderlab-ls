# Modernization independent-review fixes

This is a corrective checkpoint, **not milestone acceptance**. Public repository and synthetic fixtures only. No commercial files/reports, personal configuration or user LS processes accessed. All preexisting changes, including six package lockfiles, preserved; nothing staged or committed.

## Implemented

- Current-document provider selection is tracked explicitly. Its response commit retains opened-document identity, current dependency validation, configuration/environment and index generation/identity checks, without requiring unrelated workspace semantic completion. Deterministic paused-build protocol tests run both legacy and onDemand plus indexing-disabled mode, exact UTF-16 ranges, edit/close/reopen and mutation-at-commit rejection.
- Per-file discovery token overflow retains an Unknown candidate summary plus BudgetExceeded and continues. A token-dense 24K synthetic file cannot strand discovery; an unrelated supported declaration still returns its exact set. Unknown candidates are analyzed, not negative exclusion evidence.
- Terminal inventory I/O/budget failure retains a reason and DiscoveryIncomplete gap; queries return empty Partial rather than perpetual Building. Only an empty matching terminal failure result can bypass impossible inventory validation; cancellation, live strategy identity, document/configuration/environment/index generation remain guarded. Disposed strategies return Stale. Failed builds are retained until restart rather than immediately disposed by idle retirement. Protocol regressions cover terminal I/O and inventory character-budget failures, client-visible reason/status, generation-change-at-commit rejection and successful restart/recovery. Direct tests cover disposal and failure commit eligibility.
- Bundled Neovim handler renders actual state, maps discoveryReady and legacy finished to coverage-unknown descriptions, and filters obsolete generations both before scheduling and inside scheduled callbacks. Headless Neovim executes a synthetic Lua stub covering rendering, out-of-order receipt, queued suppression, cancellation, errors and disabled notifications; this is not real interactive client acceptance.

## Reproduced validation

- `dotnet test ShaderLab.sln --no-restore -v minimal`: 2620 passed, no failed/skipped (final run).
- `dotnet test tests/ShaderLab.Tests -c Release --no-restore --filter 'FullyQualifiedName~CurrentReferences|FullyQualifiedName~CurrentDocumentReferences|FullyQualifiedName~OnDemand' -v minimal`: 27 passed (final run).
- `dotnet build ShaderLab.sln -c Release --no-restore -v minimal`: success, zero warnings/errors.
- `dotnet publish src/ShaderLab.LanguageServer -c Release -r win-x64 --no-restore -p:PublishAot=true -o artifacts/reference-review-aot -v minimal`: success, native code generated.
- `node tools/test_reference_review_aot.cjs`: published native executable returned exact two local ranges, then owned child shut down. This is a narrow native smoke, not the entire golden matrix under AOT.
- `nvim --headless -u NONE -l tools/test_neovim_index_progress.lua`: passed. Initial stub run lacked nvim_list_bufs; fixed stub and reran successfully.
- `git diff --check`: passed (preexisting CRLF warning only); `git diff --cached --name-only`: empty.

## Remaining acceptance gates / architecture

No RI-01–13 task-wide checkbox is newly completed. M0/M1, M2/M3 and M4 remain partial; M5 remains deferred. Existing synchronous whole-context analysis and whole-inventory query/commit I/O are still major RI-10 acceptance blockers; no safe narrow scheduling/Program-generation rewrite is attempted in this review-fix task. File-level summaries/cache identity, restart invalidation rather than incremental graph generations, missed watcher-event recovery, long supported-context queued interaction/cancellation, repeated lifecycle/aggregate-memory measurements, full new-path profile/configuration/cancellation-at-output and delete/rename matrices remain outstanding. These are not remedied by token-overflow handling or generation checks. Real Neovim interaction, 30 cold samples and broader AOT exact-set matrix remain unverified. No coverage guarantees or existing failed long-file examples were weakened or removed. Independent reviewer gate remains required.


## Subsequent audit correction checkpoint

The production opened-Program fallback, conditional-header repeated selection and dependency retention across same-request LRU eviction were corrected and independently rerun evidence recorded in [Route A audit fixes](reference-modernization-program-audit-fixes.md). Earlier measurements/claims above are historical checkpoint evidence, not final protocol-path acceptance. Final full suite: 2630; focused Release: 37; fresh-directory native AOT publication and exact-set smoke passed. M0–M4 remain partial, M5 deferred, reviewer gate open.
