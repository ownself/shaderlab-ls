"use strict";

// Runs the extension in a real VS Code against a server build:
//   SHADERLAB_SERVER=/absolute/path/to/server npm test
const fs = require("fs");
const os = require("os");
const path = require("path");
const { runTests } = require("@vscode/test-electron");

async function main() {
  const server = process.env.SHADERLAB_SERVER;
  if (!server || !fs.existsSync(server)) { throw new Error("Set SHADERLAB_SERVER to a server executable."); }

  // Kept short: VS Code creates a socket below user-data-dir, and macOS limits its path length.
  const temp = fs.mkdtempSync(path.join(os.tmpdir(), "slls-"));
  try {
    const project = path.join(temp, "project");
    for (const directory of ["Assets", "Packages", "ProjectSettings"]) { fs.mkdirSync(path.join(project, directory), { recursive: true }); }
    fs.writeFileSync(path.join(project, "ProjectSettings", "ProjectVersion.txt"), "m_EditorVersion: 2099.9.9f1\n");
    const shader = path.join(project, "Assets", "Test.shader");
    fs.writeFileSync(shader, "Shader \"Test\"\n{\n    SubShader\n    {\n        Pass { }\n    }\n}\n");

    const userData = path.join(temp, "user");
    fs.mkdirSync(path.join(userData, "User"), { recursive: true });
    fs.writeFileSync(path.join(userData, "User", "settings.json"), JSON.stringify({ "shaderlab.serverPath": server }));

    await runTests({
      extensionDevelopmentPath: path.resolve(__dirname, ".."),
      extensionTestsPath: path.join(__dirname, "suite.js"),
      extensionTestsEnv: { SHADERLAB_TEST_FILE: shader },
      launchArgs: [project, "--user-data-dir", userData, "--extensions-dir", path.join(temp, "extensions"), "--disable-workspace-trust", "--skip-welcome", "--skip-release-notes"],
    });
  } finally {
    fs.rmSync(temp, { recursive: true, force: true, maxRetries: 10, retryDelay: 200 });
  }
}

main().catch((err) => {
  console.error(err);
  process.exitCode = 1;
});
