# ShaderLab LS — VS Code Extension

VS Code client for `shaderlab-ls` supporting Unity ShaderLab (`.shader`) and HLSL/Cg/Compute (`.hlsl`, `.hlsli`, `.cginc`, `.cg`, `.compute`).

## Features

- Language registration, bracket/comment configuration, and ShaderLab/HLSL TextMate highlighting.
- Full LSP integration over stdio:
  - Diagnostics (`publishDiagnostics`), Document Symbols, Folding Ranges, Document Links (`#include`), Document Highlights, Semantic Tokens, Workspace Symbols.
  - Markdown Hover (including ~100 HLSL intrinsics & struct/macro signatures), Completion (`CompletionList` with `isIncomplete`), Signature Help, Go to Definition, References (single-document out of the box + optional On-Demand Workspace Index), and certified Local Rename.
- Status bar switcher for Unity analysis profiles (`d3d11` / `vulkan` / `gles3` / `symbolic`) and commands for dependency rescanning, variant switching, and Unity environment status inspection.

## Setup

Download `shaderlab-ls-vscode.vsix` from the [latest release](https://github.com/ownself/shaderlab-ls/releases/latest) and run `Extensions: Install from VSIX...` in VS Code.

The first time you open a shader, the extension downloads the latest server (about 8 MB) from GitHub Releases and verifies its SHA-256 checksum. The Unity editor is detected automatically. Prebuilt servers exist for Windows x64, Linux x64, and macOS arm64 and x64.

Run `ShaderLab: Update Language Server` to get the latest server; updating the extension also updates it. Older downloads are removed afterwards.

To use your own server, set `shaderlab.serverPath` or put `shaderlab-ls` on `PATH`; it is then never updated by the extension. Set `shaderlab.autoInstallServer` to `false` to be asked before anything is downloaded. If your Unity editor is not found, add it to `shaderlab.unity.editorPaths`.

## Commands

- `ShaderLab: Rescan Dependencies` (`shaderlabLs.rescanDependencies`)
- `ShaderLab: Show Unity Environment Status` (`shaderlabLs.environmentStatus`)
- `ShaderLab: Switch Analysis Profile` (`shaderlabLs.setAnalysisProfile`)
- `ShaderLab: Configure Analysis Variant` (`shaderlabLs.setAnalysisVariant`)
- `ShaderLab: Restart Language Server` (`shaderlabLs.restartServer`)
- `ShaderLab: Update Language Server` (`shaderlabLs.updateServer`)

## Development

When the extension runs from a repository checkout, it uses the server built there (`artifacts/publish/<rid>` or `bin/Release`). Package it with:

```sh
cd clients/vscode
npm ci
npx vsce package
```

`npm test` runs the extension in a real VS Code (downloaded on first use) against a server build:

```sh
SHADERLAB_SERVER=/absolute/path/to/ShaderLab.LanguageServer npm test
```
