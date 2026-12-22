# Stage7 finite complete coverage and protocol gate (unreviewed)

This supersedes batch3's always-partial status description. It is not rename authorization or independent acceptance.

## Coverage certificate

A routed original-source reference query may report `Complete` only after all files in the explicit agreed inventory have been processed, every observed source/Program produces no unsupported/unknown/budget gaps, and the selected nonempty target resolves to one original declaration across independently certified actual consumers. Local targets additionally require the same actual context, binder symbol and composition owner. Deduplicating locations does not contribute to this proof. Cross-consumer declaration-location matching is only a projection of independently bound original-source references, not semantic identity interning.

Current complete support is deliberately conservative: direct original-source, well-formed routed name uses with one definitely-active binding; unknown conditional activation, macros with generated/multipart provenance, member/call/index expression syntax and any source/consumer gap veto Complete across the entire agreed scope. Known partial results remain usable. An unresolved or empty target selection is `UnresolvedTarget`, never a complete empty set. Standalone fallback without an explicit include environment remains Partial. Finite complete is tested on two unopened Shader consumers and their common plain header; unrelated same-name and lexically shadowed locals do not join.

Inventory membership (including newly added unopened files), directory attributes, overlays and captured source contents are checked at query and response commit. Dependency readsets are also checked. No silent filesystem mutation is assumed covered by an unchanged opaque generation. Checks are bounded by inventory budgets and cancellable; failure reports Stale or Content modified, not Complete. This is still not an atomic filesystem snapshot: a mutation after final checks is unavoidable external TOCTOU.

## Status protocol

Standard `textDocument/references` remains a bare `Location[]`. A separate request:

```json
{"command":"shaderlab.referenceStatus","arguments":[{"textDocument":{"uri":"file:///project/shared.hlsl"},"position":{"line":0,"character":8},"context":{"includeDeclaration":false}}]}
```

is accepted by `workspace/executeCommand`. Exactly one ordinary reference-parameter object is required. Response:

```json
{"scope":"agreed","state":"Complete","gaps":"None","count":2}
```

States are case-sensitive `Disabled`, `Building`, `UnresolvedTarget`, `Stale`, `Partial`, `Complete`. `count` follows includeDeclaration exactly and counts displayed deduplicated Locations, not contexts. Gaps use IndexCoverageGap names. The existing query log uses the same state/gaps/count; logLevel=off suppresses logs but not status command. Complete status uses the same request-scoped response commit validation as references; changed data before writing yields -32801. No client should treat this advisory status as edit/rename permission. Capability advertises references only when explicitly enabled during initialization; command is listed in executeCommandProvider. Later dynamic enabling does not dynamically register capabilities.

## Validation evidence

Final targeted gate: 23 passed, zero failed/skipped, Release build zero warnings/errors. Includes existing six inventory assertions, existing local and idle scheduling tests, real crossfile reference tests, output-validator guard tests, and new full LSP two-unopened-consumer/shared-header status+references protocol test. Protocol lifecycle includes move (unnotified query Stale), rescan, delete, overlay-only open, change, close, and disable. New tests cover unknown conditional veto, unresolved target, newly created unopened consumer without watcher notification, actual generation replacement/retirement, canceled staged transaction, and mutation between inventory and semantic finalization. Output guard test now covers callback exception, request cancellation, and subsequent unrelated success. A pre-existing newly added scheduler fixture had a timing race (step completion signaled before retirement); fixed by awaiting its actual retirement signal without changing assertions.

## Readiness / gaps against stage7

| Seam | Implemented evidence | Remaining gate |
|---|---|---|
| Explicit scope/generation/inventory | shared transaction; overlay-only files; source+membership freshness; old tests retained | independent review of boundaries and reparse handling |
| Actual consumer identities | distinct Program/guarded owner/binder symbols; shared-header direct reference tests | broader composition/environment stress and budget review |
| Finite complete coverage | whole-scope conservative no-gap certificate, target proof, query+commit freshness | independent proof review; not unrestricted HLSL completeness |
| Serialized background | idle-priority bounded slices, unchanged wire FIFO; retirement/cancel tests | full dispatch regressions/performance gate |
| Standard references/status | Location[] plus separate explicit state command and logs; real crossfile protocol lifecycle | editor/client integration verification later |
| Unsupported cases | unknown/unsupported gaps retain partial results; no fake completeness | advanced conditional/member/call/macro shapes intentionally unconfirmed |
| Safety | original UTF16 provenance, exact owner identity, no rename | output/TOCTOU review, no filesystem atomicity claim |

Recommended next action: independent integrated review of the finite certificate, all reference provenance and scheduler/output lifetime changes, followed by parent-controlled whole regression gate. No editor/native/perf/full suite or independent review was run in this batch.
