# ShaderLab LS — VS Code Extension

VS Code client for `shaderlab-ls` supporting Unity ShaderLab (`.shader`) and HLSL/Cg/Compute (`.hlsl`, `.hlsli`, `.cginc`, `.cg`, `.compute`).

## Features

- Language registration, bracket/comment configuration, and ShaderLab/HLSL TextMate highlighting.
- Full LSP integration over stdio:
  - Diagnostics (`publishDiagnostics`), Document Symbols, Folding Ranges, Document Links (`#include`), Document Highlights, Semantic Tokens, Workspace Symbols.
  - Markdown Hover (including ~100 HLSL intrinsics & struct/macro signatures), Completion (`CompletionList` with `isIncomplete`), Signature Help, Go to Definition, References (single-document out of the box + optional On-Demand Workspace Index), and certified Local Rename.
- Status bar switcher for Unity analysis profiles (`editor` / `symbolic`) and commands for dependency rescanning, variant switching, and Unity environment status inspection.

## Setup & Packaging

1. Build or publish the Native AOT server binary from the repository root:

   ```sh
   dotnet publish src/ShaderLab.LanguageServer -c Release -r win-x64 \
     -p:PublishAot=true -p:NuGetLockFilePath=obj/aot.packages.lock.json \
     -o artifacts/publish/win-x64
   ```

   (Replace `win-x64` with `osx-arm64` / `osx-x64` / `linux-x64` on macOS/Linux.)

2. Install extension dependencies and package `.vsix` (optional):

   ```sh
   cd clients/vscode
   npm install
   npx @vscode/vsce package
   ```

3. Configure `shaderlab.serverPath` in VS Code Settings if the binary is installed outside the repository checkout:

   ```json
   {
     "shaderlab.serverPath": "C:/path/to/ShaderLab.LanguageServer.exe",
     "shaderlab.includes": "auto",
     "shaderlab.unity.analysisProfile": "editor",
     "shaderlab.unity.editorPaths": [
       "C:/Program Files/Unity/Hub/Editor/2022.3.17f1"
     ]
   }
   ```

## Commands

- `ShaderLab: Rescan Dependencies` (`shaderlab.rescanDependencies`)
- `ShaderLab: Show Unity Environment Status` (`shaderlab.environmentStatus`)
- `ShaderLab: Switch Analysis Profile` (`shaderlab.setAnalysisProfile`)
- `ShaderLab: Configure Analysis Variant` (`shaderlab.setAnalysisVariant`)
- `ShaderLab: Restart Language Server` (`shaderlab.restartServer`)
