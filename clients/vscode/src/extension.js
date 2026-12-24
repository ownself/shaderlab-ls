"use strict";

const path = require("path");
const fs = require("fs");
const vscode = require("vscode");
const { LanguageClient } = require("vscode-languageclient/node");
const server = require("./server");

// Matches the values accepted by the server; anything else makes it reject the whole configuration.
const ANALYSIS_PROFILES = ["d3d11", "vulkan", "gles3", "symbolic"];

const DOWNLOADED = "download";
const UNITY_EXTENSION_LANGUAGE = "UnityShader";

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

function serverDirectory(context) {
  return path.join(context.globalStorageUri.fsPath, "server");
}

/** The server to start as { command, args, source }, or undefined when none is available. */
function resolveServer(context) {
  const launch = (file, source) => file.toLowerCase().endsWith(".dll")
    ? { command: "dotnet", args: [file], source }
    : { command: file, args: [], source };

  const configured = (vscode.workspace.getConfiguration("shaderlab").get("serverPath", "") || "").trim();
  if (configured) { return launch(configured, "shaderlab.serverPath"); }

  // Running from a repository checkout: use its build output.
  const repoRoot = path.resolve(context.extensionPath, "..", "..");
  if (fs.existsSync(path.join(repoRoot, "ShaderLab.sln"))) {
    const exeName = process.platform === "win32" ? "ShaderLab.LanguageServer.exe" : "ShaderLab.LanguageServer";
    const rid = process.platform === "win32" ? "win-x64" : `${process.platform === "darwin" ? "osx" : "linux"}-${process.arch}`;
    const release = path.join(repoRoot, "src", "ShaderLab.LanguageServer", "bin", "Release", "net10.0");
    const built = [
      path.join(repoRoot, "artifacts", "publish", rid, exeName),
      path.join(release, exeName),
      path.join(release, "ShaderLab.LanguageServer.dll"),
    ].find((candidate) => fs.existsSync(candidate));
    if (built) { return launch(built, "the repository build"); }
  }

  const onPath = server.findOnPath();
  if (onPath) { return launch(onPath, "PATH"); }
  const downloaded = server.installed(serverDirectory(context));
  return downloaded && launch(downloaded.path, DOWNLOADED);
}

/**
 * Microsoft's Unity extension registers .shader, .hlsl, .cginc and .compute files as "UnityShader",
 * which the server does not know. Report such files by the language their extension stands for.
 */
function withServerLanguage(document) {
  if (document.languageId !== UNITY_EXTENSION_LANGUAGE) { return document; }
  const languageId = document.uri.path.toLowerCase().endsWith(".shader") ? "shaderlab" : "hlsl";
  return Object.create(document, { languageId: { value: languageId, enumerable: true } });
}

function updateStatusBar(profile) {
  if (!statusBarItem) { return; }
  statusBarItem.text = `$(symbol-color) ShaderLab: ${profile}`;
  statusBarItem.tooltip = "ShaderLab LS — Click to switch Unity analysis profile";
  statusBarItem.show();
}

/** Downloads or updates the server with a progress notification. */
function download(context, title) {
  return vscode.window.withProgress(
    { location: vscode.ProgressLocation.Notification, title },
    () => server.update(serverDirectory(context)),
  );
}

async function startClient(context) {
  let launch = resolveServer(context);
  if (!launch) {
    if (!vscode.workspace.getConfiguration("shaderlab").get("autoInstallServer", true)) {
      offerInstall(context, "ShaderLab LS: no language server is installed.", "Install");
      return false;
    }
    try {
      await download(context, "ShaderLab LS: downloading the language server...");
    } catch (err) {
      offerInstall(context, `ShaderLab LS could not download the language server: ${err.message}`, "Retry");
      return false;
    }
    launch = resolveServer(context);
  }
  const initOptions = buildInitializationOptions();
  const clientOptions = {
    documentSelector: [
      { scheme: "file", language: "shaderlab" },
      { scheme: "file", language: "hlsl" },
      { scheme: "untitled", language: "shaderlab" },
      { scheme: "untitled", language: "hlsl" },
      // Not every file of this language: it also covers .raytrace, which the server does not support.
      { scheme: "file", language: UNITY_EXTENSION_LANGUAGE, pattern: "**/*.{shader,hlsl,cginc,compute}" },
    ],
    middleware: {
      didOpen: (document, next) => next(withServerLanguage(document)),
    },
    initializationOptions: initOptions,
    synchronize: {
      configurationSection: "shaderlab",
      fileEvents: vscode.workspace.createFileSystemWatcher("**/*.{shader,hlsl,hlsli,cginc,cg,compute}"),
    },
  };
  const starting = new LanguageClient("shaderlab-ls", "ShaderLab LS", { command: launch.command, args: launch.args }, clientOptions);
  try {
    await starting.start();
  } catch (err) {
    client = null;
    statusBarItem.hide();
    reportStartFailure(launch.command, err);
    return false;
  }
  client = starting;
  updateStatusBar(initOptions.unity.analysisProfile);
  return true;
}

async function stopClient() {
  const stopping = client;
  client = null;
  // A server that crashed or does not answer must not prevent starting a new one.
  if (stopping) { await stopping.stop().catch(() => {}); }
}

/** Installs the latest server and restarts it. In the background, only a completed update is reported. Returns true if the check succeeded. */
async function updateServer(context, background = false) {
  const current = resolveServer(context);
  if (current && current.source !== DOWNLOADED) {
    if (!background) { vscode.window.showInformationMessage(`ShaderLab LS: the server comes from ${current.source}; update it there.`); }
    return false;
  }
  let result;
  try {
    result = background
      ? await server.update(serverDirectory(context))
      : await download(context, "ShaderLab LS: checking for a server update...");
  } catch (err) {
    if (!background) { offerInstall(context, `ShaderLab LS could not update the language server: ${err.message}`, "Retry"); }
    return false;
  }
  if (result.changed || !client) {
    await stopClient();
    if (!await startClient(context)) { return false; }
  }
  await server.prune(serverDirectory(context));
  if (result.changed || !background) {
    vscode.window.showInformationMessage(`ShaderLab LS: server ${result.version} ${result.changed ? "installed" : "is up to date"}.`);
  }
  return true;
}

/**
 * Keeps the extension-managed server aligned with extension upgrades. Only records the checked
 * extension version once a managed server is actually in use and up to date, so a temporary
 * shaderlab.serverPath override or offline launch does not permanently suppress the upgrade.
 */
function scheduleAutoUpdate(context) {
  const current = resolveServer(context);
  if (!current || current.source !== DOWNLOADED) { return; }
  const version = context.extension.packageJSON.version;
  const installed = server.installed(serverDirectory(context));
  const previous = context.globalState.get("extensionVersion");
  if (!vscode.workspace.getConfiguration("shaderlab").get("autoInstallServer", true)) { return; }
  if (!server.needsAutoUpdate(version, installed && installed.version, previous)) {
    if (previous !== version) { context.globalState.update("extensionVersion", version); }
    return;
  }
  // Not awaited: the currently installed server stays usable while the newer one downloads.
  enqueue(async () => {
    if (await updateServer(context, true)) {
      await context.globalState.update("extensionVersion", version);
    }
  });
}

// Starting, restarting and updating replace the client, so they run one after another.
let pending = Promise.resolve();
function enqueue(operation) {
  const result = pending.then(operation);
  pending = result.catch(() => {});
  return result;
}

function offerInstall(context, message, action) {
  // Not awaited: activation must finish even if the message stays open.
  vscode.window.showErrorMessage(message, action).then((choice) => {
    if (choice === action) { enqueue(() => updateServer(context)); }
  });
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
    vscode.commands.registerCommand("shaderlabLs.restartServer", () => enqueue(async () => {
      await stopClient();
      if (await startClient(context)) {
        vscode.window.showInformationMessage("ShaderLab LS restarted.");
        scheduleAutoUpdate(context);
      }
    })),
    vscode.commands.registerCommand("shaderlabLs.updateServer", () => enqueue(() => updateServer(context))),
  );

  await enqueue(() => startClient(context));
  scheduleAutoUpdate(context);
}

async function deactivate() {
  await stopClient();
}

module.exports = { activate, deactivate };
