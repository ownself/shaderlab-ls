# Explicit Unity editor candidates

In automatic include mode (omit `includes`, or set it to `"auto"`), `unity.editorPaths` accepts up to 32 absolute paths. Each entry is either an installation root containing `Editor/Unity.exe`, or a path whose filename is `Unity.exe`. Custom layouts must supply the executable itself; directories are not searched. `Data/CGIncludes` must exist beside that executable. Equivalent normalized executable paths count as one candidate; multiple distinct exact matches are refused.

`shaderlab.environmentStatus` reports `editorPath` as the normalized executable path, including for installation-root inputs. Candidate watchers use the executable's parent directory, not a file as a watch root.

The full project/editor version must match, including any vendor suffix. Supported metadata syntax is a bounded numeric Unity version with an optional ASCII vendor suffix beginning with a letter and containing letters, digits, dots or hyphens (up to 96 characters). A hexadecimal revision may be supplied as ` (revision)` or `_revision`; revisions must match when both project and executable metadata supply one. This supports exact identification of the tested custom build, not general vendor compatibility or a fallback to its stock Unity version. Executable metadata discovery currently requires Windows.

For the tested custom installation, initialization options are:

```json
{
  "unity": {
    "editorPaths": ["C:/Program Files/Unity/Hub/Editor/2022.3.0f1/Editor/Unity.exe"]
  }
}
```

In Neovim these belong under `init_options`. Remove the **entire** old `includes` object to use automatic discovery: deleting only `includes.projectRoot` leaves an invalid explicit object, and retaining the object keeps explicit mode rather than automatic selection. Do not retain the old explicit Unity include directory. Restart the client and inspect `shaderlab.environmentStatus`. No personal configuration is modified by the server.

Discovery reads bounded project version metadata and configured executable ProductVersion, checks marker/include-directory existence, and does not launch Unity or enumerate installations. Workspace indexing remains separately opt-in; environment status alone does not establish full-project shader correctness.

## Analysis API assumption (not a Unity compiler profile)

`unity.analysisProfile` is exactly one of `"d3d11"`, `"vulkan"`, `"gles3"`, or
`"symbolic"`. The server default is **d3d11** on every OS. This is a documented
analysis assumption, not detected hardware, the editor's selected build API, or
Unity compiler parity. It applies wherever actual include analysis is enabled,
including an explicit `includes` object. It does not create consumer roots or
enable includes when `includes: null` disables them. Existing `auto`/object/null
include contracts and resource budgets are unchanged.

Each non-console profile defines only its canonical `SHADER_API_D3D11`,
`SHADER_API_VULKAN`, or `SHADER_API_GLES3` selector as integer 1, and explicitly
undefines the other names in this bounded list:

```
SHADER_API_D3D11 SHADER_API_VULKAN SHADER_API_GLES3 SHADER_API_XBOXONE
SHADER_API_PSSL SHADER_API_METAL SHADER_API_SWITCH SHADER_API_GLCORE
SHADER_API_GLES SHADER_API_N3DS
```

This list was checked against the custom Core 10.2.2 `Common.hlsl` language-header
selection, `API/{D3D11,Vulkan,GLES3}.hlsl`, and the custom editor's
`HLSLSupport.cginc`. It is not an exhaustive list of Unity compiler inputs or a
claim that console/compiler flags universally exclude one another. These profiles
assume a non-console API alternative. Stock Unity headers were not validated in
this trial. No nearest-profile mapping is made for other APIs.

Unlisted macros remain Unknown under the ordinary open-world policy. In particular,
no `SHADER_TARGET`, shader-feature keywords, compiler, precision, mobile/desktop or
platform-family macros are guessed. `#pragma target` handling is unchanged. An
existing explicit `includes.undefinedMacrosAreZero` option remains independent;
profiles do not turn it on. `symbolic` supplies **no** initial assumptions, restoring
the previous symbolic API behavior (not explicitly undefining all APIs). Physical
source directives can subsequently redefine/undefine any seed normally. Seeds are
versioned macro state, not injected `#define` text, and have no definition location.
Mixed `defined`/arithmetic predicates consult those current bindings. Remaining
unknown macros still have unknown replacement **text**, not assumed scalar numeric
values: `defined(SHADER_API_XBOXONE) && SHADER_TARGET >= 30` can stay symbolic even
with Xbox explicitly undefined, because an unknown target replacement could inject
operators (for example `0 || 45`). No target value or replacement grammar is guessed.

Example Neovim initialization (automatic includes):

```lua
require('shaderlab_ls').setup({
  init_options = {
    unity = {
      editorPaths = { 'C:/Program Files/Unity/Hub/Editor/2022.3.0f1/Editor/Unity.exe' },
      analysisProfile = 'd3d11',
    },
  },
})
```

`workspace/executeCommand` command `shaderlab.setAnalysisProfile` requires exactly
one profile string in `arguments`; invalid/missing/null/additional arguments return
`-32602` without changing state. The successful explicit JSON result includes
`analysisProfile`, `profileSource`, `profileApplied`, `definedMacros` (name-to-1
object), `undefinedMacros` (bounded name array), and `changed`. Changed profiles
invalidate semantic attachments, dependency captures, references/index work and
pending outputs, then republish open documents even at unchanged document versions.
Choosing the same profile is a no-op for rebuilding (`changed: false`), but records
session provenance. No configuration files are written. The next client restart
uses its configured value, or the default.

Later configuration updates that omit the field retain the active choice. An
explicit valid `unity.analysisProfile` update replaces a runtime choice and reports
source `configuration`; invalid or null values reject the entire configuration
update atomically. `profileSource` is `default`, `configuration`, or `session`.
`shaderlab.environmentStatus` includes the same profile fields; when include
analysis is unavailable/disabled (or refused for a queried foreign project),
`profileApplied` is false and both effective macro collections are empty.

Neovim `:ShaderLabPlatform {profile}` offers completion for the four exact choices.
`:ShaderLabPlatform` prints authoritative status for the current buffer. Both
require exactly one attached ShaderLab client for that buffer, reject ambiguity,
and never broadcast to other clients or mutate local configuration. The server RPC
acknowledgement is printed only after success; this is not a promise that a
particular project's functions become navigable. Existing unsupported directives,
unavailable dependencies and analysis budgets still apply.
