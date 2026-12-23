"use strict";

const assert = require("assert");
const vscode = require("vscode");

const manifest = require("../package.json");

async function run() {
  const document = await vscode.workspace.openTextDocument(process.env.SHADERLAB_TEST_FILE);
  await vscode.window.showTextDocument(document);
  assert.strictEqual(document.languageId, "shaderlab");
  await vscode.extensions.getExtension(`${manifest.publisher}.${manifest.name}`).activate();

  const contributed = manifest.contributes.commands.map((entry) => entry.command);
  const registered = await vscode.commands.getCommands(true);
  for (const command of contributed) { assert.ok(registered.includes(command), `${command} is not registered`); }

  // "configuration" proves that the server accepted the extension's settings instead of discarding them.
  const status = () => vscode.commands.executeCommand("shaderlab.environmentStatus", document.uri.toString());
  assert.strictEqual((await status()).profileSource, "configuration");

  const profiles = manifest.contributes.configuration.properties["shaderlab.unity.analysisProfile"];
  assert.ok(profiles.enum.includes(profiles.default));
  for (const profile of profiles.enum) {
    const result = await vscode.commands.executeCommand("shaderlab.setAnalysisProfile", profile);
    assert.strictEqual(result.analysisProfile, profile);
  }

  await vscode.commands.executeCommand("shaderlabLs.environmentStatus");
  await vscode.commands.executeCommand("shaderlabLs.restartServer");
  assert.strictEqual((await status()).analysisProfile, profiles.default);
  const symbols = await vscode.commands.executeCommand("vscode.executeDocumentSymbolProvider", document.uri);
  assert.ok(symbols && symbols.length > 0, "no document symbols");

  // A server that cannot start must leave the extension usable, so the path can be fixed and retried.
  const settings = vscode.workspace.getConfiguration("shaderlab");
  const working = settings.get("serverPath");
  await settings.update("serverPath", `${working}.missing`, vscode.ConfigurationTarget.Global);
  await vscode.commands.executeCommand("shaderlabLs.restartServer");
  await settings.update("serverPath", working, vscode.ConfigurationTarget.Global);
  await vscode.commands.executeCommand("shaderlabLs.restartServer");
  assert.strictEqual((await status()).profileSource, "configuration");

  // A configured server is left alone by the updater, and stays connected.
  await vscode.commands.executeCommand("shaderlabLs.updateServer");
  assert.strictEqual((await status()).profileSource, "configuration");
  console.log("ShaderLab LS extension tests passed.");
}

module.exports = { run };
