// Local source reads only; reports categories, ranges and hashes, never source fragments.
// node tools/classify_structure_orphans.cjs <run-dir> <root-0> <root-1> [...]
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const [dir, ...roots] = process.argv.slice(2);
if (!dir || !roots.length) throw new Error('Expected run directory and original roots');
const rows = fs.readFileSync(path.join(dir, 'audits.jsonl'), 'utf8').split(/\r?\n/).filter(Boolean).map(JSON.parse);
const counts = {}, details = [];
for (const row of rows) {
    if (!row.audit.orphanBlocks.length) continue;
    const [alias, ...parts] = row.path.split('/');
    const bytes = fs.readFileSync(path.join(roots[Number(alias)], ...parts));
    const hash = crypto.createHash('sha256').update(bytes).digest('hex');
    if (hash !== row.sha256) throw new Error('Input hash changed: ' + row.path);
    // Corpus files are UTF-8; match StreamReader BOM behavior. Other encodings must not be silently classified.
    const source = new TextDecoder('utf-8', { fatal: true }).decode(bytes);
    for (const block of row.audit.orphanBlocks) {
        const prefix = source.slice(row.audit.regionStart, block.start).trimEnd();
        const macro = prefix.match(/([A-Za-z_]\w*)\s*\([^{}]*\)\s*(?:\/\/[^\n]*)?$/);
        const category = macro && /^[A-Z_0-9]+$/.test(macro[1]) ? 'macro-signature' : prefix.lastIndexOf('#endif') > prefix.lastIndexOf('}') ? 'conditional-signature' : 'other';
        counts[category] = (counts[category] || 0) + 1;
        details.push({ path: row.path, sha256: row.sha256, ...block, category });
    }
}
const result = { classification: 'heuristic, not defect confirmation', counts, details };
fs.writeFileSync(path.join(dir, 'orphan-clusters.json'), JSON.stringify(result, null, 2));
console.log(JSON.stringify(counts));
