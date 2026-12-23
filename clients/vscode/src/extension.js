"use strict";

const path = require("path");
const fs = require("fs");
const vscode = require("vscode");
const { LanguageClient } = require("vscode-languageclient/node");

// Matches the values accepted by the server; anything else makes it reject the whole configuration.
const ANALYSIS_PROFILES = ["d3d11", "vulkan", "gles3", "symbolic"];

let client = null;
let statusBarItem = null;
let environmentChannel = null;

function analysisProfile(cfg) {
  const configured = cfg.get("unity.analysisProfile", ANALYSIS_PROFILES[0]);
  return ANALYSIS_PROFILES.includes(configured) ? configured : ANALYSIS_PROFILES[0];
}

function buildInitializationOptions() {
  const cfg = vscode.workspace.getConfiguration("shaderlab");
  const unity = {
    analysisProfile: analysisProfile(cfg),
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
      return { command: "dotnet", args: [configured] };
    }
    return { command: configured, args: [] };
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
        return { command: "dotnet", args: [candidate] };
      }
      return { command: candidate, args: [] };
    }
  }
  return { command: "shaderlab-ls", args: [] };
}

function updateStatusBar(profile) {
  if (!statusBarItem) { return; }
  statusBarItem.text = `$(symbol-color) ShaderLab: ${profile}`;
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
  const starting = new LanguageClient("shaderlab-ls", "ShaderLab LS", server, clientOptions);
  try {
    await starting.start();
  } catch (err) {
    client = null;
    statusBarItem.hide();
    reportStartFailure(server.command, err);
    return false;
  }
  client = starting;
  updateStatusBar(initOptions.unity.analysisProfile);
  return true;
}

function reportStartFailure(command, err) {
  const openSettings = "Open Settings";
  // Not awaited: activation must finish even if the message stays open.
  vscode.window.showErrorMessage(
    `ShaderLab LS could not start "${command}": ${err.message}`, openSettings,
  ).then((choice) => {
    if (choice === openSettings) {
      vscode.commands.executeCommand("workbench.action.openSettings", "shaderlab.serverPath");
    }
  });
}

async function execute(command, args = []) {
  if (!client) {
    vscode.window.showWarningMessage("ShaderLab LS is not running. Use \"ShaderLab: Restart Language Server\".");
    return undefined;
  }
  return client.sendRequest("workspace/executeCommand", { command, arguments: args });
}

async function activate(context) {
  statusBarItem = vscode.window.createStatusBarItem(vscode.StatusBarAlignment.Right, 100);
  statusBarItem.command = "shaderlabLs.setAnalysisProfile";
  environmentChannel = vscode.window.createOutputChannel("ShaderLab LS Environment");

  // vscode-languageclient registers the server's own "shaderlab.*" command IDs, so UI commands use
  // "shaderlabLs.*". They are registered before starting, so a failed start can still be retried.
  context.subscriptions.push(
    statusBarItem,
    environmentChannel,
    vscode.commands.registerCommand("shaderlabLs.rescanDependencies", async () => {
      const res = await execute("shaderlab.rescanDependencies");
      if (!res) { return; }
      vscode.window.showInformationMessage(`ShaderLab LS: rescanned dependencies (${res.publishedDocuments ?? 0} documents).`);
    }),
    vscode.commands.registerCommand("shaderlabLs.environmentStatus", async () => {
      const editor = vscode.window.activeTextEditor;
      const res = await execute("shaderlab.environmentStatus", editor ? [editor.document.uri.toString()] : []);
      if (!res) { return; }
      environmentChannel.clear();
      environmentChannel.appendLine(JSON.stringify(res, null, 2));
      environmentChannel.show(true);
    }),
    vscode.commands.registerCommand("shaderlabLs.setAnalysisProfile", async () => {
      const picked = await vscode.window.showQuickPick(ANALYSIS_PROFILES, {
        placeHolder: "Select Unity shader analysis profile",
      });
      if (!picked || !await execute("shaderlab.setAnalysisProfile", [picked])) { return; }
      updateStatusBar(picked);
    }),
    vscode.commands.registerCommand("shaderlabLs.setAnalysisVariant", async () => {
      const raw = await vscode.window.showInputBox({
        prompt: "Enter JSON analysis variant object (e.g. {\"mode\":\"editor\",\"definedMacros\":{\"_MAIN_LIGHT_SHADOWS\":1}})",
        value: "{\"mode\":\"editor\"}",
      });
      if (!raw) { return; }
      let parsed;
      try { parsed = JSON.parse(raw); } catch (err) {
        vscode.window.showErrorMessage(`Invalid JSON: ${err.message}`);
        return;
      }
      if (!await execute("shaderlab.setAnalysisVariant", [parsed])) { return; }
      vscode.window.showInformationMessage("ShaderLab LS: analysis variant updated.");
    }),
    vscode.commands.registerCommand("shaderlabLs.restartServer", async () => {
      if (client) {
        const stopping = client;
        client = null;
        await stopping.stop();
      }
      if (await startClient(context)) {
        vscode.window.showInformationMessage("ShaderLab LS restarted.");
      }
    }),
  );

  await startClient(context);
}

async function deactivate() {
  if (client) {
    const stopping = client;
    client = null;
    await stopping.stop();
  }
}

module.exports = { activate, deactivate };
