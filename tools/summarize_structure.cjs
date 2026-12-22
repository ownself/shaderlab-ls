// No source reads: summarize local structure evidence and compare deterministic results.
// node tools/summarize_structure.cjs <run-directory> [comparison-run-directory]
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const dir = process.argv[2];
if (!dir) throw new Error('Expected run directory');
const load = (d, name) => fs.readFileSync(path.join(d, name + '.jsonl'), 'utf8').split(/\r?\n/).filter(Boolean).map(JSON.parse);
const manifest = load(dir, 'manifest'), probes = load(dir, 'probes'), findings = load(dir, 'findings');
const audits = fs.existsSync(path.join(dir, 'audits.jsonl')) ? load(dir, 'audits') : [];
const run = JSON.parse(fs.readFileSync(path.join(dir, 'run.json'), 'utf8'));
const hasAudit = audits.length > 0;
const auditCounts = {}, unknownClusters = {};
for (const { audit } of audits) {
    for (const [key, n] of Object.entries(audit.symbols)) auditCounts[key] = (auditCounts[key] || 0) + n;
    for (const u of audit.unknowns) {
        const key = [u.parent, u.inFunction ? 'function' : 'outside-function', u.form, u.uppercaseFirstWord ? 'uppercase-word' : 'other'].join('/');
        unknownClusters[key] = (unknownClusters[key] || 0) + 1;
    }
}
const count = values => values.reduce((acc, key) => { acc[key] = (acc[key] || 0) + 1; return acc; }, {});
const counts = {};
for (const probe of probes) for (const [key, n] of Object.entries(probe.counts || {})) counts[key] = (counts[key] || 0) + n;
const clusters = [...new Set(findings.map(f => f.category))].sort().map(category => {
    const selected = findings.filter(f => f.category === category);
    return { category, signals: selected.length, files: new Set(selected.map(f => f.path)).size, representatives: selected.slice(0, 4) };
});
const canonical = rows => JSON.stringify(rows.map(({ elapsedMs, ...rest }) => rest));
let comparison = null;
if (process.argv[3]) {
    comparison = {};
    for (const name of ['manifest', 'probes', 'findings']) comparison[name] = canonical(load(dir, name)) === canonical(load(process.argv[3], name));
}
const summary = {
    runStatus: run.status || 'legacy-no-completion-status',
    filesEnumerated: run.filesEnumerated ?? run.files,
    files: manifest.length, actualTested: probes.length,
    audit: hasAudit ? { regions: audits.length, symbols: auditCounts, unknownClusters,
        bindings: audits.reduce((n, x) => n + x.audit.bindings, 0),
        resolvedBindings: audits.reduce((n, x) => n + x.audit.resolvedBindings, 0),
        orphanBlocks: audits.reduce((n, x) => n + x.audit.orphanBlocks.length, 0),
        orphanFiles: new Set(audits.filter(x => x.audit.orphanBlocks.length).map(x => x.path)).size,
        namedParameterMismatches: audits.reduce((n, x) => n + x.audit.functions.filter(f => f.namedParameterNodes !== f.parameterSymbols).length, 0),
        foreignCandidates: audits.reduce((n, x) => n + x.audit.foreignCandidates, 0),
        localScopeEscapes: audits.reduce((n, x) => n + x.audit.localScopeEscapes, 0) } : null,
    statuses: count(probes.map(p => p.status)), roots: count(manifest.map(f => f.path.split('/')[0])),
    extensions: count(manifest.map(f => f.extension)),
    regions: probes.reduce((n, p) => n + (p.regions || 0), 0), counts,
    diagnostics: count(probes.flatMap(p => (p.diagnostics || []).map(d => d.language + '.' + d.code))),
    functionCandidates: probes.reduce((n, p) => n + (p.functionCandidates || 0), 0),
    unmatchedCandidates: probes.reduce((n, p) => n + (p.unmatchedCandidates || 0), 0),
    exactSemanticProbes: 0, clusters, comparison,
    manifestSha256: crypto.createHash('sha256').update(fs.readFileSync(path.join(dir, 'manifest.jsonl'))).digest('hex'),
};
fs.writeFileSync(path.join(dir, 'summary.json'), JSON.stringify(summary, null, 2) + '\n');
const lines = ['# Structure discovery summary', '',
    `Files: ${summary.files}; probe records: ${summary.actualTested}; HLSL regions: ${summary.regions}.`,
    `Statuses: ${JSON.stringify(summary.statuses)}.`,
    `Function-shape candidates: ${summary.functionCandidates}; unmatched: ${summary.unmatchedCandidates}. These are heuristic signals, not confirmed missing functions.`,
    '', '## Clusters', ...clusters.map(c => `- ${c.category}: ${c.signals} signals / ${c.files} files (exploratory unless individually reviewed).`),
    '', '## Coverage limits', '- Structural consistency only; no semantic correctness rate.',
    '- No include resolution, macro expansion, LSP, rename, or workspace edits.',
    hasAudit ? '- Physical-entry binder audited for candidate ownership and local-scope containment only; not a navigation oracle.' : '- No binder audit.',
    hasAudit ? `- Orphan top-level blocks: ${summary.audit.orphanBlocks} / ${summary.audit.orphanFiles} files; exploratory structural signals.` : '- Orphan block audit not executed.',
    run.tool === 'scan_structure_isolated.cjs' ? '- One worker per file; external 15s worker deadline, explicit incomplete status on failure.' : '- Cooperative timeout is not crash isolation; external watchdog required.',
    ...(comparison ? ['', `Deterministic comparison (timing excluded): ${JSON.stringify(comparison)}.`] : [])];
fs.writeFileSync(path.join(dir, 'summary.md'), lines.join('\n') + '\n');
console.log(JSON.stringify(summary, null, 2));
