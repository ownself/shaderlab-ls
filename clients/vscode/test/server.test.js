"use strict";

// Offline tests of src/server.js: node --test test/server.test.js
const assert = require("assert");
const crypto = require("crypto");
const fs = require("fs");
const os = require("os");
const path = require("path");
const { afterEach, beforeEach, test } = require("node:test");

const server = require("../src/server");

const originalFetch = globalThis.fetch;
let directory;
let github;

function publish(version, digest) {
  const content = Buffer.from(`server ${version}\0binary`);
  github = { version, content, digest: digest || crypto.createHash("sha256").update(content).digest("hex"), downloads: 0 };
}

beforeEach(() => {
  directory = path.join(fs.mkdtempSync(path.join(os.tmpdir(), "slls-")), "server");
  const releases = "https://github.com/ownself/shaderlab-ls/releases";
  globalThis.fetch = async (url) => {
    if (github.offline) { throw new TypeError("fetch failed", { cause: new Error("offline") }); }
    const files = `${releases}/download/v${github.version}`;
    if (url === `${releases}/latest`) {
      return Object.defineProperty(new Response(), "url", { value: `${releases}/tag/v${github.version}` });
    }
    if (url === `${files}/SHA256SUMS`) {
      return new Response(`${"1".repeat(64)}  other\n${github.digest}  ${server.assetName()}\n`);
    }
    assert.strictEqual(url, `${files}/${server.assetName()}`);
    github.downloads++;
    return new Response(github.content);
  };
});

afterEach(() => {
  globalThis.fetch = originalFetch;
  fs.rmSync(path.dirname(directory), { recursive: true, force: true });
});

test("installs, updates by version order and removes older downloads", async () => {
  assert.strictEqual(server.installed(directory), undefined);
  publish("1.9.0");
  assert.deepStrictEqual(await server.update(directory), { version: "1.9.0", changed: true });
  assert.deepStrictEqual(await server.update(directory), { version: "1.9.0", changed: false });
  assert.strictEqual(github.downloads, 1);

  publish("1.10.0");
  assert.deepStrictEqual(await server.update(directory), { version: "1.10.0", changed: true });
  const current = server.installed(directory);
  assert.deepStrictEqual(current, { version: "1.10.0", path: server.serverPath(directory, "1.10.0") });
  assert.deepStrictEqual(fs.readFileSync(current.path), github.content);
  if (process.platform !== "win32") { fs.accessSync(current.path, fs.constants.X_OK); }
  await server.prune(directory);
  assert.deepStrictEqual(fs.readdirSync(directory), ["1.10.0"]);

  publish("1.9.5");
  assert.deepStrictEqual(await server.update(directory), { version: "1.10.0", changed: false });
});

test("repairs a damaged download", async () => {
  publish("1.0.0");
  await server.update(directory);
  fs.writeFileSync(server.serverPath(directory, "1.0.0"), "damaged");
  assert.deepStrictEqual(await server.update(directory), { version: "1.0.0", changed: true });
  assert.deepStrictEqual(fs.readFileSync(server.serverPath(directory, "1.0.0")), github.content);
});

test("rejects a corrupted download", async () => {
  publish("1.0.0", "0".repeat(64));
  await assert.rejects(server.update(directory), /checksum mismatch/);
  assert.strictEqual(server.installed(directory), undefined);
});

test("concurrent installs do not disturb each other", async () => {
  publish("1.0.0");
  await Promise.all([server.update(directory), server.update(directory)]);
  assert.deepStrictEqual(fs.readdirSync(path.join(directory, "1.0.0")), [path.basename(server.serverPath(directory, "1.0.0"))]);
});

test("keeps the installed server when GitHub is unreachable", async () => {
  publish("1.0.0");
  await server.update(directory);
  github.offline = true;
  await assert.rejects(server.update(directory), /github\.com: offline/);
  assert.strictEqual(server.installed(directory).version, "1.0.0");
});

test("finds a server on PATH", async () => {
  assert.strictEqual(server.findOnPath({ PATH: directory }), undefined);
  const file = path.join(directory, path.basename(server.serverPath(directory, "1.0.0")));
  fs.mkdirSync(directory, { recursive: true });
  fs.writeFileSync(file, "");
  assert.strictEqual(server.findOnPath({ PATH: ["relative", directory].join(path.delimiter) }), file);
});

test("selects the asset for each platform", () => {
  assert.strictEqual(server.assetName("win32", "arm64"), "shaderlab-ls-win-x64.exe");
  assert.strictEqual(server.assetName("darwin", "arm64"), "shaderlab-ls-osx-arm64");
  assert.strictEqual(server.assetName("darwin", "x64"), "shaderlab-ls-osx-x64");
  assert.strictEqual(server.assetName("linux", "x64"), "shaderlab-ls-linux-x64");
  assert.strictEqual(server.assetName("linux", "arm64"), undefined);
});

test("decides when to auto-update the managed server", () => {
  // Fresh install matching the extension does not trigger a redundant check.
  assert.strictEqual(server.needsAutoUpdate("0.1.5", "0.1.5", undefined), false);
  // Extension upgraded while a downloaded server is older always triggers an update, even if state already recorded 0.1.5.
  assert.strictEqual(server.needsAutoUpdate("0.1.5", "0.1.4", "0.1.4"), true);
  assert.strictEqual(server.needsAutoUpdate("0.1.5", "0.1.3", "0.1.5"), true);
  assert.strictEqual(server.needsAutoUpdate("0.1.5", "0.1.3", undefined), true);
  // Extension upgraded past the last checked version triggers an update even if versions were equal.
  assert.strictEqual(server.needsAutoUpdate("0.1.5", "0.1.5", "0.1.4"), true);
  // Already checked and server is at or ahead of the extension: no update needed.
  assert.strictEqual(server.needsAutoUpdate("0.1.5", "0.1.5", "0.1.5"), false);
  assert.strictEqual(server.needsAutoUpdate("0.1.5", "0.1.6", "0.1.5"), false);
  // Prerelease / invalid extension version string does not trigger.
  assert.strictEqual(server.needsAutoUpdate("0.1.5-beta.1", "0.1.4", "0.1.4"), false);
});
