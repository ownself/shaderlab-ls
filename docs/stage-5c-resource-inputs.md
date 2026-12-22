# Bounded 5C resource inputs — implementation contract

Current status: the finite resource implementation passed the parent 1410-test checkpoint and subsequent 1451-test checkpoint; see the [current bounded 5C matrix and integration gates](validation/stage5c-integration.md). Fresh new-feature editor/native/manual acceptance remains pending; 5C is not closed. The pending validation wording below is historical worker-era evidence, not an outstanding duplicate implementation gate.

## Official declaration evidence

The parent verified the following Microsoft documentation before this implementation (the worker did not independently fetch it):

- [Texture Object](https://learn.microsoft.com/en-us/windows/win32/direct3dhlsl/dx-graphics-hlsl-to-type): syntax `Object1 [<Type>] Name;` and example `Texture2D<float4> MyTex;`. The page describes Type as any scalar/vector type and a default of float4. **This rule does not model that omission default.** The Texture2D object method-list page alone is not the template evidence.
- [Sampler Type](https://learn.microsoft.com/en-us/windows/win32/direct3dhlsl/dx-graphics-hlsl-sampler): the sampler type list includes `SamplerState`, with a plain `SamplerState` declaration example. Only that plain spelling is admitted here, not SamplerComparisonState or generic samplers.
- [Function Parameters](https://learn.microsoft.com/en-us/windows/win32/direct3dhlsl/dx-graphics-hlsl-function-parameters): `in` denotes input/by-value; it is the default direction when no direction is supplied. This implementation admits only absent modifiers or one explicit `in`, not out/inout or other modifiers.

## Finite relation

The only identities are explicit `Texture2D<float4>` and plain `SamplerState`. Equal certified identities are KnownApplicable, and the two different certified identities are NoMatch under this rule, not a compiler-invalidity diagnostic. Distinct variable declarations can have the same identity; binding/symbol IDs do not define resource type equality.

Any uncertified side yields Unknown, including bare Texture2D, other element spellings/families, aliases, nested templates, recovered clauses, arrays, nonresources and source-free types. Unsupported modifiers and read-only/computed evidence yield Unknown before any mismatch can be claimed. No texture indexing, sampling-method result, implicit Unity global, new builtin rule, or resource-return inference was introduced.

## Evidence and budgets

`ContextualResourceIdentity` uses `OwnedDeclaredTypeSyntax.OwnedSlot`. Targets must be actual function signature parameter type references at the actual ordinal. Sources must be actual variable/parameter type references in the owning region/semantic analysis, never function declarations. The resource metadata Type node must be that owned slot. All actual tokens must match the metadata name and entire generic clause by reference and order, with exact spelling and no missing/bad/extra tokens. Resource ElementType remains null.

Complete applicability and balanced-prefix signature checking share this helper, including real prefix sidecar regions. All scans and certificate facts charge the existing caller budget (production defaults 100000 work, 512 facts, 128 candidates); there is no separate resource budget/cache. Existing cancellation and atomic publication paths remain in force.

## Signature representation migration

Only parameter syntax gains the explicit Texture2D<float4> alternative, with no modifiers or one `in`. Returns still use the original generic-rejecting path. Plain omitted resource signatures remain representationally complete but gain no applicability identity. Resource arrays remain incomplete. Existing header diagnostics, recursive missing-token checks, parameter-child/default/annotation guards and trailing-comma checks remain independent. Newly complete signatures use existing exact arity (wrong arity is NoMatch).

Signature labels retain `Texture2D<float4>`, modifiers, names, structured parameter labels and declaration provenance. They remain candidate lists, with no selected-signature DTO or ranking.

## Evidence to validate

Added tests cover binder named/unnamed input migration and independent excluded controls; owned/foreign/wrong-slot/declaration-free certificates; complete/prefix labels and suppression; exact finite matches/mismatches and exclusions; source parameters and secondary declarators; conditional correlation, gaps and Unknown alternatives; public Shader field definition/hover provenance and shared consumer suppression; framed edit/restore and dependency overlay/close; cumulative exact/one-short work, fact exhaustion and cancellation.

Only the previously negative `float f(Texture2D<float4> x);` signature fixture migrated (its negative slot now tests float3); explicit float4 positives were added. Existing generic returns and all resource-array negative expectations remain unchanged. No tests were deleted or executed by this worker. Parent must run focused tests, Release solution tests/build, configured Unity regression, managed smoke and baseline; no runtime/native/performance acceptance is claimed here.
