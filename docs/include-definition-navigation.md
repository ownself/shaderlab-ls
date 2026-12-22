# Include definition navigation and Unity embedded mappings

Literal definition navigation is physical written-dependency navigation, not proof
of active semantic visibility. It works inside opaque HLSL/CG regions identified by
the ShaderLab lexer, or in an HLSL document. It does not require successful program
preprocessing or binding. Comments, strings outside directives, ShaderLab properties,
macro operands, and angled operands are not supported by this navigation provider.
The UTF-16 cursor must be strictly between the quotes of an actual `#include` or
`#include_with_pragmas` directive. A successfully resolved file returns its URI and
range `(0,0)-(0,0)`, not a fabricated declaration.

Written includes under inactive or unknown conditions can navigate. This says only
that the written dependency resolves, not that its declarations are active or that
references/rename have complete coverage. Every request resolves fresh physical
source/metadata/overlays with cancellation. Automatic includes retain the server's
Unity-project ownership isolation; explicit configuration retains its explicit root.

## Package precedence

1. An existing `Packages/<logical-name>` with verified package.json identity wins.
2. Otherwise, a lock entry with `source: embedded` is authoritative over manifest
   dependencies. Its version must be a `file:` relative mapping, resolved against
   the project's Packages directory. The target must be a strict lexical descendant
   of that directory with an exact package.json name. Rooted paths, UNC paths,
   colon-bearing suffixes and escapes are refused. Missing/invalid mappings or
   identities fail closed, never falling back to a disagreeing manifest.
3. Existing local and exact-registry resolution policies are unchanged.

The file mapping is not a numeric version assertion; no numeric version is inferred
from a folder suffix. A numeric-only embedded lock version is not a file mapping and
is refused. There is no package-folder scan or raw stripping/reinterpretation of a
manifest `file://` spelling.

## Guarded pragma allowlist

The guarded processor consumes these metadata pragmas without defining/selecting
variant keywords: `target`, `vertex`, `fragment`, `geometry`, `hull`, `domain`,
`prefer_hlslcc`, `exclude_renderers`, `only_renderers`,
`enable_d3d11_debug_symbols`, `multi_compile_fog`, `multi_compile_instancing`;
plus `shader_feature` and `multi_compile`, optionally suffixed `_local`, then
optionally one of `_vertex`, `_fragment`, `_hull`, `_domain`, `_geometry`,
`_raytracing`. Existing `once` and `warning` handling is unchanged.

Unknown macros remain symbolic. These directives do not synthesize compiler macros,
platform selection, entry programs, or instancing behavior. Effectful options such
as `instancing_options` and unmodeled pragmas such as `require` stay Unsupported.
Budgets remain unchanged. Missing conditional dependencies now retain a separate,
definition-only projection as described below; they do not become accepted semantics.

## Definition-only conditional navigation

Guarded dependency resolution distinguishes unavailable dependencies from resource
limits and terminal I/O/metadata errors. Provider/snapshot caps use the typed
`WorkspaceResourceLimitException`; resolver results carry a failure kind. Cancellation
stays exceptional. Missing files and unsupported package mappings can be unavailable;
malformed JSON, access errors, invalid source paths and unexpected I/O are terminal,
not successful empty includes. Physical reads attempt the bounded open directly;
only FileNotFoundException/DirectoryNotFoundException mean absence. Registry cache
directory enumeration likewise avoids Directory.Exists, preserving access/I/O errors. No error-message matching is used.

For an unavailable include under condition C, the entry accumulates gap domain G and
continues trusted execution only under K = !G. Macro writes/reads, predicates, once
state, stack restoration and later segments are masked by K. Failed alternatives use
the existing include-visit allowance and output-event capacity. Earlier fragments
are also intersected with final K during an explicit clean structural build, whose
initial frontier is K. The ordinary dependency-only entry retains DependencyFailure. A later
Unsupported result prevents projection eligibility; later resource exhaustion is
terminal BudgetExceeded even if gaps were already recorded.

Only nonshared physical host identifier definition requests consume the sidecar.
Its internal result is PartialKnown (or NoCertifiedLocation/BudgetExceeded), requested
domain True, explicit unresolved gap domain, conditional locations and work count.
A candidate needs positive satisfiability and proven containment in K; solver Unknown
is never a certificate. Projection structure must validate before partial function
or direct identifier results are returned. This first slice supports only direct identifier
bindings, not speculative contextual owner/member resolution.

Standard LSP returns ordinary Location arrays with original UTF-16 declaration
ranges and no extra fields. Certified surviving-domain locations remain preferred.
When strict navigation returns no locations, the separately approved exploratory
fallback below may return potential written function, macro or type declarations
instead. Therefore a nonempty array alone no longer certifies binding; consult
`shaderlab.definitionStatus`.
An empty array does not prove NoBinding. References, rename, completion, diagnostics and
accepted semantic attachment gates never consume this sidecar. Shared-source sites
retain their previous all-consumers semantic routing and are excluded from this new
partial path.

### Withdrawn experimental macro-spelling capability

Raw-fragment macro-spelling navigation is disabled and removed from the new provider.
Raw tokens cannot certify that a spelling is actually expanded: earlier macros can
generate invocation openers, and arguments can be discarded, stringified or pasted.
Certification of empty replacement, alias, historical definition/undef, conditional
definition, include-instance and ordinary-call macro-spelling uses remains deferred.
No raw-context heuristic or macro-use ledger replaces actual-expander-certified
invocation provenance. This withdrawal concerns proof of an **expanded use**, not
physical discovery of possible written `#define` declarations. The exploratory
fallback below now supports the latter without asserting expansion or macro history.

Accepted entries return immediately from the new sidecar query without candidates
and retain their existing semantic feature routing unchanged. Existing baseline
macro-expansion/binding behavior is not disabled or rewritten. The retained sidecar
only examines validated clean compositions of dependency- or conditional-failed entries and excludes
macro-generated origins. Its direct identifier traversal, SAT proofs and result
assembly retain the single 100,000-work allowance and 128-candidate cap. Failure is
atomic; physical-location deduplication follows conditional candidate accounting.

### Conditional compiler errors

An active `#error` is a typed `CompilerError` failure event, not an unsupported
pragma or an unavailable dependency. It records the physical directive URI/span,
include instance, condition and a message bounded to 1024 UTF-16 characters. It
removes only its active domain from trusted execution using the same monotone G/K
mechanism and existing output-event capacity. Failed domains never resume after
`#else`, `#endif`, an include return or a later source segment. Earlier output is
projected onto final K before structural validation. No compiler/target macros or
new user configuration are inferred.

The whole entry retains `ConditionalFailure` when any active `#error` was seen,
including mixed dependency/error entries; dependency gaps remain separately
available. Only the isolated definition sidecar may use its validated clean
projection. A later unsupported directive makes that projection ineligible;
resource exhaustion stays terminal BudgetExceeded and cancellation propagates.
An unconditional error leaves K false and certifies no locations. SAT Unknown is
not proof of a surviving candidate. Locations are exploration aids on surviving
conditions, not compilation proof; the errors remain recorded. All ordinary
accepted feature gates and deferred macro-spelling restrictions remain unchanged.

The bounded post-change default-d3d11 HLOD trial returned no locations for
`TransformObjectToWorld`, `ComputeFogFactor`, `VertexLighting`, or
`ComputeFogColorUE4`. A follow-up fixed valid `#ifdef NAME // comment` handling:
raw wrapping previously let the comment swallow a synthetic `defined` close.
The operand is now tokenized and validated as one written identifier, without
macro expansion; malformed operands remain Unsupported. This exposed the next
resource barriers: the first entry exceeds the existing 100,000 output-token
allowance; the second records compiler errors but its clean structure exceeds
local conditional expansion limits. No partial prefix is returned. Importantly,
local `VertexFunction` now also returns empty: the prior Unsupported legacy
fallback is not permitted for terminal BudgetExceeded. Nine literal includes
still navigate. This correctness fix is not an accepted real-host navigation
improvement. No target/macro guesses, fallback relaxation or budget increases
bypass the barriers. Signature help and completion expansion remain follow-up work.

The earlier symbolic HLOD trial stopped at `#error unsupported shader api` after
optional Xbox/PS4 gaps. API-only analysis assumptions are now available through
`unity.analysisProfile` (default `d3d11`); see [Unity environment](unity-environment.md).
They do not quarantine unmodeled directives or infer macros from the OS/editor.
The bounded default/explicit-d3d11/symbolic restoration trial still returned empty
results for the seven tested external functions/macro spellings, while the local
`VertexFunction` and nine literal includes remained navigable. Macro-spelling
expanded-use certification remains withdrawn; an API assumption is not compiler parity or proof
that these definitions are available.

## Bare global vector origins

A single written `global.xy` root identifier can navigate to potential original
ordinary-global or observed-compatible CBUFFER declarations in the actual Program
and its shared/literal dependency graph. A cursor on `xy` instead requests
`PotentialPhysicalReceiverOrigin`: the same original declaration locations, plus
finite written vector-selection hover descriptions, never a declaration of the
selection. Every observed physical type alternative must support the selection.
Local/parameter binding and uncertain lexical shadows take precedence; unsupported
local types cannot fall back to a same-name global. Invalid/mixed selections,
arrays, calls and longer chains are not added to this route.

An observed same-name macro produces a source/site `PotentialMacroAlias` gap.
The physical declaration remains a possible written origin, not a certified or
compiler-effective binding; alias replacements (including stereo arrays) are not
expanded or inferred. Conditional declarations remain unevaluated alternatives,
and missing dependency/history caveats and all existing atomic resource limits
still apply. Other Pass declarations are not pooled.

## Exploratory physical declaration fallback

Ordinary Go to Definition now falls back, **only when the existing strict/baseline
route returns no locations**, to request-local physical declaration discovery.
`workspace/executeCommand` **`shaderlab.definitionStatus`** takes exactly one
argument: the same standard DefinitionParams object (`textDocument`, `position`).
It runs the identical routing and returns `mode` (`Certified` or `Exploratory`),
`coverage: Partial`, `outcome`, `candidateCount`, returned `locations`, the semantic
status when already available, counters, candidates, provenance nodes/edges and gaps.
Existing raw/compatibility baseline locations are explicitly `BaselineLocations`,
not invented certified bindings. Literal include results are also physical navigation.

Candidates carry `kind`: `Function`, `Macro` or `Type`. They identify potential
physical written declarations, **not semantic bindings or actual expanded uses**.
Overloads, potential shadows and same-name function/macro declarations may coexist;
a macro spelling does not suppress otherwise valid physical candidates.

Queries require an exact physical identifier in a call-shaped spelling, a parsed
type slot, or a generated-header type argument. This includes macro syntax recovered
without a parser-recognized call. Member-access names, comments, strings and directive
bodies are excluded; this is not a blind all-name lookup. The actual Program and its
shared segments determine scope, not sibling shader Programs.

- `Function`: complete original function headers with consistent written branches
  and independently established compilation-unit ownership. Unknown owners and
  conditional header pieces remain withheld; no alternative headers are stitched.
- `Macro`: exact names from physical lexer `#define` directives, with validated
  identifier boundaries and supported function-like parameter syntax. Empty
  replacements, object-like aliases, multiline definitions, conditional alternatives,
  definitions after the use, redefinitions and definitions separated by `#undef`
  remain **possible written definitions**. No active-order, include-instance,
  replacement-expansion or historical-binding proof is claimed. A macro candidate
  is not a fabricated declaration of a function/type produced by its replacement.
- `Type`: physically owned top-level `struct` declarations and simple
  `typedef type Alias;` headers. Original names, header delimiters and owner branches
  are validated. Complex/aggregate typedefs, uncertain owners, conditional header
  pieces and aggregate members presented as global types are withheld. No
  macro-generated types or nonphysical API-seed declarations are invented.

The graph starts at the actual Program and its shared segments, follows only
resolver-supported literal include edges, and explores written inactive branches
without asserting they execute. `sources` are shared graph nodes; `edges` preserve
each include site and syntactic `branchPath`. Follow edges from a `root` source to
reconstruct chains without exponentially enumerating diamond paths. Candidate
`source`, `header`, `signature`, `owner` and `branchPath` retain physical evidence.
Branch IDs are source-local syntactic alternatives, **not SAT truth**. Missing,
computed, unsupported, error and unparsed-syntax gaps explain incomplete coverage.
At most 128 gap details and 256 conditional-directive explanations are retained;
`counters.omittedGaps` exposes dropped gap details, and condition-evidence truncation
is reported. Written signatures are capped at 4096 units, condition explanations at
1024 units. These explanation bounds never assert complete coverage.

Independent ceilings: 256 physical sources and snapshot file attempts, 16 Mi UTF-16,
4 Mi per source, 256 edges, depth 32, 100,000 physical tokens, 100,000 charged
extraction/query steps and 128 candidates. Any resource failure discards all staged
candidates. Cancellation publishes nothing. No exploratory cache is retained or
registered as a fake consumer. Complete request-local reads (including missing
probes, package metadata and typed failures), source identity, configuration/profile
and environment are checked **inside the response output gate**; stale output is
`-32801`, cancellation wins with `-32800`. Content, not just timestamps, is checked.
Foreign automatic-project graphs are refused; explicit include configuration keeps
its existing authority. References, rename, diagnostics, signature help, completion,
accepted analysis and all strict semantic budgets remain unchanged.

A bounded production default-d3d11 pilot on the known HLOD host returned all four
external function declarations plus host `VertexFunction` as Exploratory/Partial,
while the strict entry remained BudgetExceeded. The same run retained nine literal
include targets and, at that function-only stage, returned no locations for three
macro queries. That historical result predates the physical macro/type increment.
Each function query visited 62 physical sources/segments, 810,887 UTF-16 units,
78,463 tokens and 98 include edges, below independent ceilings. These are potential
written declarations, not proof of compiler visibility or complete overload coverage.

A subsequent bounded macro/type trial on the same host recovered eleven requested
macro/type spellings, including the host `VertexOutput` struct and the included
`LodLevelInputData` struct. `LOAD_TEXTURE2D` deliberately returned seven physical
API `#define` alternatives: default-d3d11 analysis does not remove inactive API
branches from exploratory discovery. These are possible written definitions, not
seven active bindings or compiler/profile parity. Five earlier function controls
and nine active literal include controls retained their targets; strict analysis
remained BudgetExceeded. The same graph stayed within the unchanged resource caps.

`normalize` still has no physical definition target; this feature does not create a
fake URI or expose a public builtin signature/hover registry. `SubPassOutputColor`
still has no discovered target because its conditional alternative headers share a
body outside those header branches; the existing ownership rule withholds it.
Builtin presentation and conditional-header ownership require separate work, not a
relaxation of semantic status or heuristic branch stitching.
