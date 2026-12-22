// Read-only exact-target suite. Commercial manifests/reports belong under artifacts/.
'use strict';
const fs = require('node:fs');
const path = require('node:path');
const cp = require('node:child_process');
const crypto = require('node:crypto');
const { pathToFileURL } = require('node:url');
const hash = value => crypto.createHash('sha256').update(value).digest('hex');
function targetKey(location) {
  if (!location || !location.uri || !location.range) throw new Error('Expected Location, not unvalidated LocationLink');
  const uri = new URL(location.uri).href;
  const r = location.range;
  for (const p of [r.start, r.end]) if (!Number.isInteger(p.line) || !Number.isInteger(p.character) || p.line < 0 || p.character < 0) throw new Error('Invalid target range');
  if (r.end.line < r.start.line || r.end.line === r.start.line && r.end.character < r.start.character) throw new Error('Reversed target range');
  return JSON.stringify([uri, r.start.line, r.start.character, r.end.line, r.end.character]);
}
function compare(actual, expected) {
  const a = actual.map(targetKey).sort(), e = expected.map(targetKey).sort();
  if (new Set(a).size !== a.length) return 'duplicate-target';
  if (JSON.stringify(a) === JSON.stringify(e)) return 'exact-target-match';
  if (!a.length) return 'missing-target';
  return 'wrong-target';
}
function run(configPath, output) {
  const bytes = fs.readFileSync(configPath), config = JSON.parse(bytes);
  if (config.schemaVersion !== 1 || !Array.isArray(config.probes) || !config.probes.length) throw new Error('Expected schemaVersion 1 and nonempty probes');
  fs.mkdirSync(output, { recursive: true });
  const ids = new Set(), results = [];
  const exe = path.resolve(config.serverExe);
  const runInfo = { schemaVersion: 1, started: new Date().toISOString(), configHash: hash(bytes), executableHash: hash(fs.readFileSync(exe)), project: path.resolve(config.project), editor: path.resolve(config.editor), results };
  for (const probe of config.probes) {
    if (!/^[a-zA-Z0-9_-]+$/.test(probe.id) || ids.has(probe.id)) throw new Error('Unsafe or duplicate probe id');
    ids.add(probe.id);
    if (!['manual-golden', 'independent-lexical', 'exploratory', 'consistency'].includes(probe.evidence) || !probe.basis) throw new Error('Missing evidence category/basis');
    if (!Array.isArray(probe.expected) || !probe.expected.length && !probe.expectedEmptyReason) throw new Error('Explicit targets or justified empty expectation required');
    const expected = probe.expected.map(t => ({ uri: pathToFileURL(path.resolve(config.project, t.file)).href, range: t.range }));
    expected.forEach(targetKey);
    const targetHashes = probe.expected.map(t => ({ file: t.file, sha256: hash(fs.readFileSync(path.resolve(config.project, t.file))) }));
    const file = path.resolve(config.project, probe.file), reportPath = path.resolve(output, probe.id + '.json');
    // Remove stale output before launch: an earlier success must not survive a crash.
    fs.rmSync(reportPath, { force: true });
    const row = { id: probe.id, category: probe.category, evidence: probe.evidence, basis: probe.basis, file: probe.file, sourceHash: hash(fs.readFileSync(file)), expected, hostHash: probe.host ? hash(fs.readFileSync(path.resolve(config.project, probe.host))) : undefined };
    const args = [path.join(__dirname, 'probe_macro_interactions.cjs'), config.project, config.editor, file, String(probe.line), probe.identifier, reportPath, '--native-exe', exe];
    const hosts = probe.hosts || (probe.host ? [probe.host] : []);
    row.hostHashes = hosts.map(file => ({ file, sha256: hash(fs.readFileSync(path.resolve(config.project, file))) }));
    if (hosts.length) args.push('--host', JSON.stringify(hosts.map(h => path.resolve(config.project, h))));
    if (probe.position) args.push('--position', JSON.stringify(probe.position));
    const start = performance.now();
    const child = cp.spawnSync(process.execPath, args, { timeout: 75000, maxBuffer: 1024 * 1024, windowsHide: true });
    row.elapsedMs = Math.round(performance.now() - start);
    if (child.error || child.status !== 0 || !fs.existsSync(reportPath)) {
      row.outcome = child.error?.code === 'ETIMEDOUT' ? 'timeout' : 'runner-failure';
      row.error = child.error?.message || `exit ${child.status}`;
    } else {
      const report = JSON.parse(fs.readFileSync(reportPath));
      row.actual = report.results.definition.locations || [];
      row.status = report.definitionStatus;
      row.environment = report.environment;
      row.outcome = report.results.definition.error ? 'request-error' : compare(row.actual, expected);
      if (row.outcome === 'exact-target-match' && !expected.length) row.outcome = 'expected-empty';
      row.expectedEmptyReason = probe.expectedEmptyReason;
      if (probe.expectedStatus && report.definitionStatus?.outcome !== probe.expectedStatus) row.outcome = 'status-mismatch';
      // Target equality alone never certifies compiler-effective binding.
      row.semanticCertification = 'not-established';
      row.targetHashes = targetHashes;
      const changed = row.sourceHash !== hash(fs.readFileSync(file)) || targetHashes.some(t => t.sha256 !== hash(fs.readFileSync(path.resolve(config.project, t.file)))) ||
        probe.host && row.hostHash !== hash(fs.readFileSync(path.resolve(config.project, probe.host)));
      if (changed || row.hostHashes.some(t => t.sha256 !== hash(fs.readFileSync(path.resolve(config.project, t.file))))) row.outcome = 'input-changed';
      if (report.definitionStatusError) row.statusError = report.definitionStatusError;
    }
    results.push(row);
    fs.writeFileSync(path.join(output, 'run.json'), JSON.stringify(runInfo, null, 2));
  }
  runInfo.finished = new Date().toISOString();
  runInfo.counts = {};
  for (const r of results) runInfo.counts[r.outcome] = (runInfo.counts[r.outcome] || 0) + 1;
  fs.writeFileSync(path.join(output, 'run.json'), JSON.stringify(runInfo, null, 2));
  console.log(JSON.stringify(runInfo.counts));
  return results.every(r => ['exact-target-match', 'expected-empty'].includes(r.outcome));
}
module.exports = { compare, targetKey };
if (require.main === module) {
  try { if (process.argv.length !== 4) throw new Error('Usage: node tools/definition_suite.cjs <local-config.json> <output-dir>'); if (!run(process.argv[2], process.argv[3])) process.exitCode = 1; }
  catch (error) { console.error(error.message); process.exitCode = 2; }
}
