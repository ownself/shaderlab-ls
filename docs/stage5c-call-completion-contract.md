# Stage 5C call-receiver completion: historical implementation checkpoint

Current status: parent Release checkpoint 1451 and independent implementation review passed. See the [current finite matrix and fresh integration gates](validation/stage5c-integration.md). New-feature editor/native/manual acceptance is still pending; 5C is not closed. Pending execution/review statements below describe this historical worker checkpoint, not duplicate current implementation gates.

This implements only existing complete identifiers on directly named complete calls:
`make(args).|field`, `make(args).fi|eld`, and `make(args).field|`.
Empty-dot syntax, missing tokens, EOF recovery, macro completion, and parser/sidecar changes remain deferred.

## Structural map
- `GuardedLookup.CompleteMembers` invokes `GuardedCallMembers.Complete` before direct-name lookup.
- `GuardedCallCompletion.cs` isolates original-source certification, contextual return identity mapping, container enumeration, and completion coverage finalization.
- The existing zero/nonzero applicability stages are reused, with the existing exact-field finalizer retained for definitions/hover.
- `ContextualStructureIdentity.Resolve` resolves the function declaration return slot; completion maps exact owned symbol/composition evidence to canonical aggregate containers. Unmapped local identities never fall back by name.
- Known return containers and NoMatch establish completion coverage before prefix filtering. Unknown and overlap suppress every staged candidate. Empty matches are NoBinding.
- Shared preflight continues to require every actual consumer. Route completion now explicitly terminates on UnknownContext and NoBinding; only UnsupportedContext may use compatibility.
- Public label grouping and conditional Detail unions remain at the existing provider projection.

## Budget and publication
One call budget spans index probes/discovery, AST walks, source-map lookup, whole-member certificates, applicability, identity ownership, SAT, container/field facts and candidate staging (100000 work / 512 facts / 128 candidates). Facts retain function/container/field origin and conditions; no fake field tokens or attachments are introduced. No candidates escape until every staged result passes coverage. Exceptions propagate cancellation; CompleteMembers converts query budget failure to an empty BudgetExceeded result. Legacy direct/missing-member budget limits and exact-field finalization are unchanged.

## Evidence pending parent execution and independent review
New tests cover provider token boundaries/raw+ShaderLab, complete typo/prefix siblings, conditional type union/declaration context, unmapped/unknown return identity, understood empty/mismatch, ordinary overlap, macro provenance, UTF-16, representative argument kinds, dynamic work/fact/candidate boundaries and cancellation. Framed tests cover raw+ShaderLab completion edits/restoration and shared dependency overlay label changes/Unknown/restore.

No build, tests, server, staging, or commit was executed by the implementation worker. Parent must execute Release build/full tests and focused protocol/overlay checks, then obtain independent review. Shared actual Unsupported consumer, multipart-specific and comment/string suppression fixtures, and additional late-failure/status regression evidence still require review against existing coverage; this checkpoint is not acceptance and does not close all Stage 5C.
