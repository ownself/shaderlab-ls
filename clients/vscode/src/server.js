"use strict";

// Finds, downloads and updates the language server. Free of VS Code APIs, so it can be tested with plain Node.js.
const crypto = require("crypto");
const fs = require("fs");
const path = require("path");

const RELEASES = "https://github.com/ownself/shaderlab-ls/releases";
const VERSION = /^\d+\.\d+\.\d+$/;

/** Release asset for a machine, or undefined when no prebuilt server exists. */
function assetName(platform = process.platform, arch = process.arch) {
  if (platform === "win32") { return "shaderlab-ls-win-x64.exe"; } // Windows on Arm runs x64 programs.
  if (platform === "darwin") { return arch === "arm64" ? "shaderlab-ls-osx-arm64" : "shaderlab-ls-osx-x64"; }
  if (platform === "linux" && arch === "x64") { return "shaderlab-ls-linux-x64"; }
  return undefined;
}

function executableName(name) {
  return process.platform === "win32" ? `${name}.exe` : name;
}

function compareVersions(a, b) {
  const left = a.split(".").map(Number);
  const right = b.split(".").map(Number);
  return left[0] - right[0] || left[1] - right[1] || left[2] - right[2];
}

/**
 * Downloads are kept as <directory>/<version>/shaderlab-ls: on Windows a running server cannot be
 * replaced, but a new version can be installed next to it.
 */
function serverPath(directory, version) {
  return path.join(directory, version, executableName("shaderlab-ls"));
}

function versionsIn(directory) {
  try {
    return fs.readdirSync(directory).filter((name) => VERSION.test(name));
  } catch {
    return [];
  }
}

/** Newest downloaded server as { version, path }, or undefined. */
function installed(directory) {
  const version = versionsIn(directory)
    .filter((name) => fs.existsSync(serverPath(directory, name)))
    .sort(compareVersions)
    .pop();
  return version && { version, path: serverPath(directory, version) };
}

function findOnPath(environment = process.env) {
  return (environment.PATH || environment.Path || "").split(path.delimiter)
    .filter((directory) => path.isAbsolute(directory))
    .map((directory) => path.join(directory, executableName("shaderlab-ls")))
    .find((candidate) => fs.existsSync(candidate));
}

/**
 * Deletes downloads older than the installed version. A server that is still running, possibly in
 * another window, cannot be deleted on Windows; the next update tries again.
 */
async function prune(directory) {
  const current = installed(directory);
  if (!current) { return; }
  for (const version of versionsIn(directory)) {
    if (compareVersions(version, current.version) < 0) {
      await fs.promises.rm(path.join(directory, version), { recursive: true, force: true }).catch(() => {});
    }
  }
}

function sha256(content) {
  return crypto.createHash("sha256").update(content).digest("hex");
}

async function hasHash(file, hash) {
  try {
    return sha256(await fs.promises.readFile(file)) === hash;
  } catch {
    return false;
  }
}

async function request(url, timeout, method = "GET") {
  let response;
  try {
    response = await fetch(url, { method, signal: AbortSignal.timeout(timeout) });
  } catch (err) {
    throw new Error(`could not reach ${new URL(url).host}: ${err.cause?.message || err.message}`);
  }
  if (!response.ok) { throw new Error(`${url} returned HTTP ${response.status}`); }
  return response;
}

/** Avoids the GitHub API: it allows 60 anonymous requests per hour for everyone behind the same IP address. */
async function latestRelease() {
  const asset = assetName();
  if (!asset) { throw new Error("there is no prebuilt server for this platform; build shaderlab-ls and set shaderlab.serverPath"); }
  // Redirects to .../releases/tag/v<version>; prereleases are never "latest".
  const page = (await request(`${RELEASES}/latest`, 20000, "HEAD")).url;
  const version = page.split("/tag/v")[1] || "";
  if (!VERSION.test(version)) { throw new Error(`could not determine the latest release from ${page}`); }
  const files = `${RELEASES}/download/v${version}`;
  const checksums = await (await request(`${files}/SHA256SUMS`, 20000)).text();
  const line = checksums.split(/\r?\n/).map((entry) => entry.split(/\s+\*?/)).find((entry) => entry[1] === asset);
  if (!line || !/^[0-9a-f]{64}$/.test(line[0])) { throw new Error(`release ${version} has no checksum for ${asset}`); }
  return { version, url: `${files}/${asset}`, sha256: line[0] };
}

async function download(directory, release) {
  const content = Buffer.from(await (await request(release.url, 300000)).arrayBuffer());
  if (sha256(content) !== release.sha256) { throw new Error(`checksum mismatch for ${release.url}`); }
  const target = serverPath(directory, release.version);
  // Unique, so several VS Code windows can install at the same time.
  const partial = `${target}.${crypto.randomUUID()}.partial`;
  await fs.promises.mkdir(path.dirname(target), { recursive: true });
  try {
    await fs.promises.writeFile(partial, content, { mode: 0o755 });
    await fs.promises.rename(partial, target);
  } catch (err) {
    // Another window may have installed, and already be running, the same file.
    if (!await hasHash(target, release.sha256)) { throw err; }
  } finally {
    await fs.promises.rm(partial, { force: true });
  }
}

/** Installs the latest release unless it is already present and intact. Returns { version, changed }. */
async function update(directory) {
  const release = await latestRelease();
  const current = installed(directory);
  const order = current ? compareVersions(release.version, current.version) : 1;
  if (order < 0 || order === 0 && await hasHash(current.path, release.sha256)) {
    return { version: current.version, changed: false };
  }
  await download(directory, release);
  return { version: release.version, changed: true };
}

/**
 * Whether an extension of `extensionVersion` should trigger a background server update when
 * running the extension-managed download `installedVersion`.
 */
function needsAutoUpdate(extensionVersion, installedVersion, lastCheckedExtensionVersion) {
  if (!VERSION.test(extensionVersion || "")) { return false; }
  if (installedVersion && VERSION.test(installedVersion) && compareVersions(installedVersion, extensionVersion) < 0) {
    return true;
  }
  return Boolean(lastCheckedExtensionVersion && lastCheckedExtensionVersion !== extensionVersion);
}

module.exports = { assetName, compareVersions, findOnPath, installed, needsAutoUpdate, prune, serverPath, update };
