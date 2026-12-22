"use strict";

const path = require("path");
const fs = require("fs");
const vscode = require("vscode");
const { LanguageClient, TransportKind } = require("vscode-languageclient/node");

let client = null;
let statusBarItem = null;

function buildInitializationOptions() {
  const cfg = vscode.workspace.getConfiguration("shaderlab");
  const unity = {
    analysisProfile: cfg.get("unity.analysisProfile", "editor"),
    editorPaths: cfg.get("unity.editorPaths", []),
  };
  const variant = cfg.get("unity.analysisVariant", null);
  if (variant && typeof variant === "object") {
    unity.analysisVariant = variant;
  }
  const options = {
    diagnostics: cfg.get("diagnostics", true),
    logLevel: cfg.get("logLevel", "warning"),
    includes: cfg.get("includes", "auto"),
    unity,
  };
  const workspaceIndex = cfg.get("workspaceIndex", null);
  if (workspaceIndex && typeof workspaceIndex === "object") {
    options.workspaceIndex = workspaceIndex;
  }
  return options;
}

function resolveServerCommand(context) {
  const cfg = vscode.workspace.getConfiguration("shaderlab");
  const configured = (cfg.get("serverPath", "") || "").trim();
  if (configured) {
    if (configured.toLowerCase().endsWith(".dll")) {
      return { command: "dotnet", args: [configured], transport: TransportKind.stdio };
    }
    return { command: configured, args: [], transport: TransportKind.stdio };
  }
  // Development fallback relative to repo checkout (clients/vscode -> src/ShaderLab.LanguageServer/bin/Release/net10.0/)
  const exeName = process.platform === "win32" ? "ShaderLab.LanguageServer.exe" : "ShaderLab.LanguageServer";
  const repoRoot = path.resolve(context.extensionPath, "..", "..");
  const candidates = [
    path.join(repoRoot, "artifacts", "publish", process.platform === "win32" ? "win-x64" : process.platform === "darwin" ? "osx-arm64" : "linux-x64", exeName),
    path.join(repoRoot, "src", "ShaderLab.LanguageServer", "bin", "Release", "net10.0", exeName),
    path.join(repoRoot, "src", "ShaderLab.LanguageServer", "bin", "Release", "net10.0", "ShaderLab.LanguageServer.dll"),
  ];
  for (const candidate of candidates) {
    if (fs.existsSync(candidate)) {
      if (candidate.endsWith(".dll")) {
        return { command: "dotnet", args: [candidate], transport: TransportKind.stdio };
      }
      return { command: candidate, args: [], transport: TransportKind.stdio };
    }
  }
  return { command: "shaderlab-ls", args: [], transport: TransportKind.stdio };
}

function updateStatusBar(profile) {
  if (!statusBarItem) { return; }
  statusBarItem.text = `$(symbol-color) ShaderLab: ${profile || "editor"}`;
  statusBarItem.tooltip = "ShaderLab LS — Click to switch Unity analysis profile";
  statusBarItem.show();
}

async function startClient(context) {
  const server = resolveServerCommand(context);
  const initOptions = buildInitializationOptions();
  const clientOptions = {
    documentSelector: [
      { scheme: "file", language: "shaderlab" },
      { scheme: "file", language: "hlsl" },
      { scheme: "untitled", language: "shaderlab" },
      { scheme: "untitled", language: "hlsl" },
    ],
    initializationOptions: initOptions,
    synchronize: {
      configurationSection: "shaderlab",
      fileEvents: vscode.workspace.createFileSystemWatcher("**/*.{shader,hlsl,hlsli,cginc,cg,compute}"),
    },
  };
  client = new LanguageClient("shaderlab-ls", "ShaderLab LS", server, clientOptions);
  await client.start();
  updateStatusBar(initOptions.unity.analysisProfile);
}

async function activate(context) {
  statusBarItem = vscode.window.createStatusBarItem(vscode.StatusBarAlignment.Right, 100);
  statusBarItem.command = "shaderlab.setAnalysisProfile";
  context.subscriptions.push(statusBarItem);

  await startClient(context);

  context.subscriptions.push(
    vscode.commands.registerCommand("shaderlab.rescanDependencies", async () => {
      if (!client) { return; }
      const res = await client.sendRequest("workspace/executeCommand", {
        command: "shaderlab.rescanDependencies",
        arguments: [],
      });
      vscode.window.showInformationMessage(`ShaderLab LS: rescanned dependencies (${res?.publishedDocuments ?? 0} documents).`);
    }),
    vscode.commands.registerCommand("shaderlab.environmentStatus", async () => {
      if (!client) { return; }
      const res = await client.sendRequest("workspace/executeCommand", {
        command: "shaderlab.environmentStatus",
        arguments: [],
      });
      const channel = vscode.window.createOutputChannel("ShaderLab LS Environment");
      channel.clear();
      channel.appendLine(JSON.stringify(res, null, 2));
      channel.show(true);
    }),
    vscode.commands.registerCommand("shaderlab.setAnalysisProfile", async () => {
      if (!client) { return; }
      const picked = await vscode.window.showQuickPick(["editor", "symbolic"], {
        placeHolder: "Select Unity shader analysis profile",
      });
      if (!picked) { return; }
      await client.sendRequest("workspace/executeCommand", {
        command: "shaderlab.setAnalysisProfile",
        arguments: [picked],
      });
      updateStatusBar(picked);
    }),
    vscode.commands.registerCommand("shaderlab.setAnalysisVariant", async () => {
      if (!client) { return; }
      const raw = await vscode.window.showInputBox({
        prompt: "Enter JSON analysis variant object (e.g. {\"mode\":\"editor\",\"keywords\":[\"_MAIN_LIGHT_SHADOWS\"]})",
        value: "{\"mode\":\"editor\"}",
      });
      if (!raw) { return; }
      let parsed;
      try { parsed = JSON.parse(raw); } catch (err) {
        vscode.window.showErrorMessage(`Invalid JSON: ${err.message}`);
        return;
      }
      await client.sendRequest("workspace/executeCommand", {
        command: "shaderlab.setAnalysisVariant",
        arguments: [parsed],
      });
      vscode.window.showInformationMessage("ShaderLab LS: analysis variant updated.");
    }),
    vscode.commands.registerCommand("shaderlab.restartServer", async () => {
      if (client) {
        await client.stop();
        client = null;
      }
      await startClient(context);
      vscode.window.showInformationMessage("ShaderLab LS restarted.");
    })
  );
}

async function deactivate() {
  if (client) {
    const stopping = client;
    client = null;
    await stopping.stop();
  }
}

module.exports = { activate, deactivate };
